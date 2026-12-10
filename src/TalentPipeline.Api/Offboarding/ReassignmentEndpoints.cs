using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using TalentPipeline.Identity;
using TalentPipeline.Matching;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Offboarding;

internal static class ReassignmentEndpoints
{
    public static void MapPilotReassignment(this IEndpointRouteBuilder endpoints)
    {
        // Cases hold private notes, so only IBM Program Administrators reach them.
        var cases = endpoints.MapGroup("/api/reassignment-cases").WithTags("Reassignment")
            .RequireAuthorization(PilotClaims.Policy)
            .RequireAuthorization(policy => policy.RequireRole(PilotRoles.IbmProgramAdministrator))
            .WithMetadata(new ProducesResponseTypeAttribute(StatusCodes.Status401Unauthorized),
                new ProducesResponseTypeAttribute(StatusCodes.Status403Forbidden));
        cases.MapGet("", ListOpenAsync).WithName("Reassignment_ListOpenCases");
        cases.MapGet("/{caseId:guid}", ReadAsync).WithName("Reassignment_ReadCase");
        cases.MapPost("/{caseId:guid}/ranking", RankAsync).WithName("Reassignment_RankReplacements");
        cases.MapPut("/{caseId:guid}/handover", SaveHandoverAsync).WithName("Reassignment_SaveHandover");
        cases.MapPost("/{caseId:guid}/transfer", TransferAsync).WithName("Reassignment_Transfer");

        var mentee = endpoints.MapGroup("/api/reassignment").WithTags("Reassignment")
            .RequireAuthorization(PilotClaims.Policy)
            .RequireAuthorization(policy => policy.RequireRole(PilotRoles.Student))
            .WithMetadata(new ProducesResponseTypeAttribute(StatusCodes.Status401Unauthorized),
                new ProducesResponseTypeAttribute(StatusCodes.Status403Forbidden));
        mentee.MapGet("", ReadForMenteeAsync).WithName("Reassignment_ReadMine");
        mentee.MapPost("/different-recommendation", RequestDifferentAsync)
            .WithName("Reassignment_RequestDifferentRecommendation");

        // The new mentor's handovers: goals, agreed next actions, and approved notes only.
        endpoints.MapGet("/api/mentor-handovers", ListHandoversAsync).WithTags("Reassignment")
            .WithName("Reassignment_ListHandovers")
            .RequireAuthorization(PilotClaims.Policy)
            .RequireAuthorization(policy => policy.RequireRole(PilotRoles.Mentor))
            .WithMetadata(new ProducesResponseTypeAttribute(StatusCodes.Status401Unauthorized),
                new ProducesResponseTypeAttribute(StatusCodes.Status403Forbidden));
    }

    private static async Task<Results<Ok<ReassignmentCaseDetail>, NotFound, ValidationProblem, Conflict<ProblemDetails>>>
        SaveHandoverAsync(Guid caseId, HandoverDraft draft, ClaimsPrincipal caller, PilotInstitution institution,
            ReassignmentStore store, CancellationToken cancellationToken) =>
        RespondWithValidation(await store.SaveHandoverAsync(caseId, institution.Id, caller.UserId(), draft,
            cancellationToken), "Handover");

    private static async Task<Results<Ok<ReassignmentCaseDetail>, NotFound, ValidationProblem, Conflict<ProblemDetails>>>
        TransferAsync(Guid caseId, TransferRequest transfer, ClaimsPrincipal caller, PilotInstitution institution,
            ReassignmentStore store, ReassignmentNoticeDispatcher dispatcher, ILogger<ReassignmentStore> logger,
            CancellationToken cancellationToken)
    {
        var outcome = await store.TransferAsync(caseId, institution.Id, caller.UserId(), transfer, cancellationToken);
        if (outcome.Result == OffboardingResult.Saved)
        {
            // The transfer is committed; a failed email stays pending for the scheduled retry.
            try
            {
                await dispatcher.RunAsync(CancellationToken.None);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                logger.LogWarning("Transfer notices for case {CaseId} were left for the scheduled retry: {ErrorType}",
                    caseId, error.GetType().Name);
            }
        }

        return RespondWithValidation(outcome, nameof(transfer.MentorId));
    }

    private static async Task<Ok<MenteeReassignment>> ReadForMenteeAsync(ClaimsPrincipal caller,
        PilotInstitution institution, ReassignmentStore store, CancellationToken cancellationToken) =>
        TypedResults.Ok(await store.ReadForMenteeAsync(caller.UserId(), institution.Id, cancellationToken));

    private static async Task<Results<Ok<MenteeReassignment>, NotFound, Conflict<ProblemDetails>>> RequestDifferentAsync(
        DifferentRecommendationRequest request, ClaimsPrincipal caller, PilotInstitution institution,
        ReassignmentStore store, CancellationToken cancellationToken) =>
        Respond(await store.RequestDifferentAsync(caller.UserId(), institution.Id, request, cancellationToken));

    private static async Task<Ok<MenteeHandover[]>> ListHandoversAsync(ClaimsPrincipal caller,
        PilotInstitution institution, ReassignmentStore store, CancellationToken cancellationToken) =>
        TypedResults.Ok(await store.ListHandoversAsync(caller.UserId(), institution.Id, cancellationToken));

    private static Results<Ok<T>, NotFound, ValidationProblem, Conflict<ProblemDetails>> RespondWithValidation<T>(
        OffboardingOutcome<T> outcome, string field) => outcome.Result switch
    {
        OffboardingResult.Saved => TypedResults.Ok(outcome.Value!),
        OffboardingResult.NotFound => TypedResults.NotFound(),
        OffboardingResult.Invalid => TypedResults.ValidationProblem(new Dictionary<string, string[]>
            { [field] = [outcome.Message!] }),
        _ => TypedResults.Conflict(new ProblemDetails { Status = StatusCodes.Status409Conflict, Title = outcome.Message })
    };

    private static async Task<Ok<OpenReassignmentCase[]>> ListOpenAsync(PilotInstitution institution,
        ReassignmentStore store, CancellationToken cancellationToken) =>
        TypedResults.Ok(await store.ListOpenAsync(institution.Id, cancellationToken));

    private static async Task<Results<Ok<ReassignmentCaseDetail>, NotFound>> ReadAsync(Guid caseId,
        PilotInstitution institution, ReassignmentStore store, CancellationToken cancellationToken) =>
        await store.ReadAsync(caseId, institution.Id, cancellationToken) is { } detail
            ? TypedResults.Ok(detail)
            : TypedResults.NotFound();

    private static async Task<Results<Ok<ReassignmentCaseDetail>, NotFound, Conflict<ProblemDetails>>> RankAsync(
        Guid caseId, ClaimsPrincipal caller, PilotInstitution institution, ReassignmentStore store,
        CancellationToken cancellationToken) =>
        Respond(await store.RankAsync(caseId, institution.Id, caller.UserId(), cancellationToken));

    private static Results<Ok<T>, NotFound, Conflict<ProblemDetails>> Respond<T>(OffboardingOutcome<T> outcome) =>
        outcome.Result switch
        {
            OffboardingResult.Saved => TypedResults.Ok(outcome.Value!),
            OffboardingResult.NotFound => TypedResults.NotFound(),
            _ => TypedResults.Conflict(new ProblemDetails { Status = StatusCodes.Status409Conflict, Title = outcome.Message })
        };
}
