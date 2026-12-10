using Hangfire;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using TalentPipeline.Identity;
using TalentPipeline.Matching;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Feedback;

public static class ProgramFeedbackPolicy
{
    public const string PrivacyNotice =
        "Mentors see only combined results. Program administrators can see individual answers only when they " +
        "review a serious concern, and each such access is recorded.";
}

public static class ProgramFeedbackEndpoints
{
    public static IServiceCollection AddProgramFeedback(this IServiceCollection services)
    {
        services.AddTransient<ProgramFeedbackDispatcher>();
        services.AddScoped<ProgramFeedbackStore>();
        services.AddScoped<ProgramFeedbackReports>();
        services.AddScoped<ProgramFeedbackFlags>();
        services.AddScoped<ProgramCommentSummaries>();
        services.AddSingleton<IBobCommentSummaryProvider, DeterministicBobCommentSummaryProvider>();
        return services;
    }

    public static void ScheduleProgramFeedback(this WebApplication app) =>
        app.Services.GetRequiredService<IRecurringJobManager>().AddOrUpdate<ProgramFeedbackDispatcher>(
            "program-feedback-dispatch", job => job.RunAsync(CancellationToken.None), Cron.Minutely());

    public static void MapProgramFeedback(this IEndpointRouteBuilder endpoints)
    {
        var surveys = endpoints.MapGroup("/api/feedback/program")
            .WithTags("ProgramFeedback")
            .RequireAuthorization(PilotClaims.Policy)
            .RequireAuthorization(policy => policy.RequireRole(PilotRoles.Student, PilotRoles.Mentor))
            .WithMetadata(new ProducesResponseTypeAttribute(StatusCodes.Status401Unauthorized),
                new ProducesResponseTypeAttribute(StatusCodes.Status403Forbidden));
        surveys.MapGet("", ListAsync).WithName("ProgramFeedback_List");
        surveys.MapPost("/{invitationId:guid}/response", SubmitAsync).WithName("ProgramFeedback_Submit");

        // Individual answers and flagged comments are restricted to IBM Program Administrators.
        var admin = endpoints.MapGroup("/api/feedback/program")
            .WithTags("ProgramFeedback")
            .RequireAuthorization(PilotClaims.Policy)
            .RequireAuthorization(policy => policy.RequireRole(PilotRoles.IbmProgramAdministrator))
            .WithMetadata(new ProducesResponseTypeAttribute(StatusCodes.Status401Unauthorized),
                new ProducesResponseTypeAttribute(StatusCodes.Status403Forbidden));
        admin.MapGet("/results", async (ProgramFeedbackReports reports, CancellationToken cancellationToken) =>
            TypedResults.Ok(await reports.ResultsAsync(cancellationToken))).WithName("ProgramFeedback_Results");
        admin.MapGet("/flags", async (ProgramFeedbackFlags flags, CancellationToken cancellationToken) =>
            TypedResults.Ok(await flags.ListAsync(cancellationToken))).WithName("ProgramFeedback_ListFlags");
        admin.MapGet("/flags/{flagId:guid}", OpenFlagAsync).WithName("ProgramFeedback_OpenFlag");
        admin.MapPost("/flags/{flagId:guid}/review", ReviewFlagAsync).WithName("ProgramFeedback_ReviewFlag");
        admin.MapPost("/summary", SummarizeAsync).WithName("ProgramFeedback_Summarize");
    }

    private static async Task<Results<Ok<ProgramCommentSummary>, Conflict<ProblemDetails>>> SummarizeAsync(
        System.Security.Claims.ClaimsPrincipal principal, ProgramCommentSummaries summaries,
        CancellationToken cancellationToken) =>
        await summaries.CreateAsync(principal.UserId(), cancellationToken) is { } summary
            ? TypedResults.Ok(summary)
            : Conflict("A summary needs at least five comments, so no respondent can be singled out.");

    private static async Task<Results<Ok<FlaggedCommentDetail>, NotFound>> OpenFlagAsync(Guid flagId,
        System.Security.Claims.ClaimsPrincipal principal, ProgramFeedbackFlags flags, CancellationToken cancellationToken) =>
        await flags.OpenAsync(flagId, principal.UserId(), cancellationToken) is { } detail
            ? TypedResults.Ok(detail)
            : TypedResults.NotFound();

    private static async Task<Results<Ok<FlaggedCommentDetail>, NotFound, Conflict<ProblemDetails>>> ReviewFlagAsync(
        Guid flagId, FlagReviewRequest request, System.Security.Claims.ClaimsPrincipal principal,
        ProgramFeedbackFlags flags, CancellationToken cancellationToken)
    {
        var (outcome, detail) = await flags.ReviewAsync(flagId, principal.UserId(), request,
            cancellationToken);
        return outcome switch
        {
            FlagReviewOutcome.Reviewed => TypedResults.Ok(detail!),
            FlagReviewOutcome.NotFound => TypedResults.NotFound(),
            _ => Conflict("This flagged comment was already reviewed.")
        };
    }

    private static async Task<Results<Ok<ProgramFeedbackReceipt>, NotFound, ValidationProblem, Conflict<ProblemDetails>>>
        SubmitAsync(Guid invitationId, ProgramFeedbackAnswers answers, System.Security.Claims.ClaimsPrincipal principal,
            ProgramFeedbackStore store, CancellationToken cancellationToken)
    {
        var (outcome, receipt) = await store.SubmitAsync(invitationId, principal.UserId(), answers,
            cancellationToken);
        return outcome switch
        {
            ProgramSubmissionOutcome.Submitted => TypedResults.Ok(receipt!),
            ProgramSubmissionOutcome.NotInvited => TypedResults.NotFound(),
            ProgramSubmissionOutcome.MatchSatisfactionRequired => TypedResults.ValidationProblem(
                new Dictionary<string, string[]> { [nameof(answers.MatchSatisfaction)] = ["Rate your match."] }),
            ProgramSubmissionOutcome.MatchSatisfactionNotAsked => TypedResults.ValidationProblem(
                new Dictionary<string, string[]>
                    { [nameof(answers.MatchSatisfaction)] = ["This survey does not ask about a match."] }),
            ProgramSubmissionOutcome.AlreadySubmitted => Conflict("You already submitted this survey. Submissions are final."),
            ProgramSubmissionOutcome.Closed => Conflict("This survey has closed."),
            _ => throw new ArgumentOutOfRangeException(nameof(outcome))
        };
    }

    private static Conflict<ProblemDetails> Conflict(string detail) => TypedResults.Conflict(new ProblemDetails
    {
        Status = StatusCodes.Status409Conflict,
        Detail = detail
    });

    private static async Task<Ok<ProgramFeedbackSurvey[]>> ListAsync(System.Security.Claims.ClaimsPrincipal principal,
        ProgramFeedbackStore store, CancellationToken cancellationToken) =>
        TypedResults.Ok(await store.ListAsync(principal.UserId(), cancellationToken));
}
