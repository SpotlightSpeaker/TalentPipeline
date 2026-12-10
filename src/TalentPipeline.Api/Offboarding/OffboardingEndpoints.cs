using System.Security.Claims;
using Hangfire;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using TalentPipeline.Feedback;
using TalentPipeline.Identity;
using TalentPipeline.Matching;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Offboarding;

internal static class OffboardingEndpoints
{
    public static void MapPilotOffboarding(this IEndpointRouteBuilder endpoints)
    {
        var participation = endpoints.MapGroup("/api/mentor-participation").WithTags("Offboarding")
            .RequireAuthorization(PilotClaims.Policy)
            .RequireAuthorization(policy => policy.RequireRole(PilotRoles.Mentor))
            .WithMetadata(new ProducesResponseTypeAttribute(StatusCodes.Status401Unauthorized),
                new ProducesResponseTypeAttribute(StatusCodes.Status403Forbidden));
        participation.MapGet("", ReadParticipationAsync).WithName("Offboarding_ReadParticipation");
        participation.MapPost("", ReportAsync).WithName("Offboarding_ReportParticipationChange");

        // Participation reasons are private: only IBM Program Administrators reach the offboarding view.
        var admin = endpoints.MapGroup("/api/offboarding").WithTags("Offboarding")
            .RequireAuthorization(PilotClaims.Policy)
            .RequireAuthorization(policy => policy.RequireRole(PilotRoles.IbmProgramAdministrator))
            .WithMetadata(new ProducesResponseTypeAttribute(StatusCodes.Status401Unauthorized),
                new ProducesResponseTypeAttribute(StatusCodes.Status403Forbidden));
        admin.MapGet("/mentors", ListMentorsAsync).WithName("Offboarding_ListMentors");
        admin.MapPost("/assignments/{assignmentId:guid}/pause", PauseAsync).WithName("Offboarding_PauseAssignment");
        admin.MapPost("/assignments/{assignmentId:guid}/reassignment-case", OpenCaseAsync)
            .WithName("Offboarding_OpenReassignmentCase");
    }

    private static async Task<Results<Ok<MentorParticipation>, NotFound>> ReadParticipationAsync(ClaimsPrincipal caller,
        PilotInstitution institution, OffboardingStore store, CancellationToken cancellationToken) =>
        await store.ReadParticipationAsync(caller.UserId(), institution.Id, cancellationToken) is { } participation
            ? TypedResults.Ok(participation)
            : TypedResults.NotFound();

    private static async Task<Results<Ok<MentorParticipation>, ValidationProblem, Conflict<ProblemDetails>>> ReportAsync(
        ParticipationChangeRequest request, ClaimsPrincipal caller, PilotInstitution institution, OffboardingStore store,
        IBackgroundJobClient jobs, CancellationToken cancellationToken)
    {
        var outcome = await store.ReportAsync(caller.UserId(), institution.Id, request, cancellationToken);
        // Program completion invites the mentor and current mentees now rather than on the next minutely sweep.
        if (outcome is { Result: OffboardingResult.Saved, Value.Change: ParticipationChanges.Completion })
            jobs.Enqueue<ProgramFeedbackDispatcher>(job => job.RunAsync(CancellationToken.None));
        return outcome.Result switch
        {
            OffboardingResult.Saved => TypedResults.Ok(outcome.Value!),
            OffboardingResult.Invalid => TypedResults.ValidationProblem(new Dictionary<string, string[]>
                { [nameof(request.Change)] = [outcome.Message!] }),
            _ => TypedResults.Conflict(new ProblemDetails { Status = StatusCodes.Status409Conflict, Title = outcome.Message })
        };
    }

    private static async Task<Ok<OffboardingMentor[]>> ListMentorsAsync(PilotInstitution institution,
        OffboardingStore store, CancellationToken cancellationToken) =>
        TypedResults.Ok(await store.ListMentorsAsync(institution.Id, cancellationToken));

    private static async Task<Results<Ok<AffectedMentee>, NotFound, Conflict<ProblemDetails>>> PauseAsync(
        Guid assignmentId, ClaimsPrincipal caller, PilotInstitution institution, OffboardingStore store,
        CancellationToken cancellationToken) =>
        Respond(await store.PauseAsync(assignmentId, institution.Id, caller.UserId(), cancellationToken));

    private static async Task<Results<Ok<AffectedMentee>, NotFound, Conflict<ProblemDetails>>> OpenCaseAsync(
        Guid assignmentId, ClaimsPrincipal caller, PilotInstitution institution, OffboardingStore store,
        CancellationToken cancellationToken) =>
        Respond(await store.OpenCaseAsync(assignmentId, institution.Id, caller.UserId(), cancellationToken));

    private static Results<Ok<AffectedMentee>, NotFound, Conflict<ProblemDetails>> Respond(
        OffboardingOutcome<AffectedMentee> outcome) => outcome.Result switch
    {
        OffboardingResult.Saved => TypedResults.Ok(outcome.Value!),
        OffboardingResult.NotFound => TypedResults.NotFound(),
        _ => TypedResults.Conflict(new ProblemDetails { Status = StatusCodes.Status409Conflict, Title = outcome.Message })
    };
}
