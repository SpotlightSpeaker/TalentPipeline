using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Dapper;
using Hangfire;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using TalentPipeline.Identity;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Feedback;

public sealed record EventFeedbackSurvey(Guid Id, Guid EventId, string EventTitle, DateTimeOffset EventEndedAt,
    DateTimeOffset InvitedAt, DateTimeOffset ClosesAt, string Status, DateTimeOffset? SubmittedAt);

public sealed record EventFeedbackAnswers(
    [property: Range(1, 5)] int EventQuality,
    [property: Range(1, 5)] int SpeakerQuality,
    [property: Range(1, 5)] int Relevance,
    [property: StringLength(1000)] string? MostUseful,
    [property: StringLength(1000)] string? Improvements);

public sealed record EventFeedbackReceipt(Guid InvitationId, DateTimeOffset SubmittedAt);

public static class EventFeedbackEndpoints
{
    public static IServiceCollection AddEventFeedback(this IServiceCollection services)
    {
        services.AddTransient<EventFeedbackDispatcher>();
        services.AddScoped<EventFeedbackStore>();
        return services;
    }

    public static void ScheduleEventFeedback(this WebApplication app) =>
        app.Services.GetRequiredService<IRecurringJobManager>().AddOrUpdate<EventFeedbackDispatcher>(
            "event-feedback-dispatch", job => job.RunAsync(CancellationToken.None), Cron.Minutely());

    public static void MapEventFeedback(this IEndpointRouteBuilder endpoints)
    {
        var surveys = endpoints.MapGroup("/api/feedback/events")
            .WithTags("EventFeedback")
            .RequireAuthorization(PilotClaims.Policy)
            .RequireAuthorization(policy => policy.RequireRole(PilotRoles.Student, PilotRoles.Mentor));

        surveys.MapGet("", async (ClaimsPrincipal principal, EventFeedbackStore store, CancellationToken cancellationToken) =>
            TypedResults.Ok(await store.ListAsync(principal.UserId(), cancellationToken)))
            .WithName("EventFeedback_List");
        surveys.MapPost("/{invitationId:guid}/response", SubmitAsync).WithName("EventFeedback_Submit");
    }

    private static async Task<Results<Ok<EventFeedbackReceipt>, NotFound, Conflict<ProblemDetails>>> SubmitAsync(
        Guid invitationId, EventFeedbackAnswers answers, ClaimsPrincipal principal, EventFeedbackStore store,
        CancellationToken cancellationToken)
    {
        var (outcome, receipt) = await store.SubmitAsync(invitationId, principal.UserId(), answers, cancellationToken);
        return outcome switch
        {
            SubmissionOutcome.Submitted => TypedResults.Ok(receipt!),
            SubmissionOutcome.NotInvited => TypedResults.NotFound(),
            SubmissionOutcome.AlreadySubmitted => Conflict("You already submitted this survey. Submissions are final."),
            SubmissionOutcome.Closed => Conflict("This survey has closed."),
            _ => throw new ArgumentOutOfRangeException(nameof(outcome))
        };
    }

    private static Conflict<ProblemDetails> Conflict(string detail) => TypedResults.Conflict(new ProblemDetails
    {
        Status = StatusCodes.Status409Conflict,
        Detail = detail
    });
}

public sealed class EventFeedbackStore(SqlConnectionFactory connections, TimeProvider clock)
{
    public async Task<EventFeedbackSurvey[]> ListAsync(Guid respondentId, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<SurveyRow>(new CommandDefinition("""
            SELECT i.Id, i.EventId, e.Title AS EventTitle, e.EndsAt AS EventEndedAt, i.SentAt AS InvitedAt, i.ClosesAt,
                i.CompletedAt
            FROM dbo.EventFeedbackInvitations i JOIN dbo.PilotEvents e ON e.Id = i.EventId
            WHERE i.RespondentId = @respondentId
            ORDER BY i.SentAt DESC, i.Id;
            """, new { respondentId }, cancellationToken: cancellationToken));
        var now = clock.GetUtcNow();
        return rows.Select(row => new EventFeedbackSurvey(row.Id, row.EventId, row.EventTitle, row.EventEndedAt,
            row.InvitedAt, row.ClosesAt, Status(row.CompletedAt, row.ClosesAt, now), row.CompletedAt)).ToArray();
    }

    public async Task<(SubmissionOutcome, EventFeedbackReceipt?)> SubmitAsync(Guid invitationId, Guid respondentId,
        EventFeedbackAnswers answers, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var invitation = await connection.QuerySingleOrDefaultAsync<(DateTimeOffset ClosesAt, DateTimeOffset? CompletedAt)?>(
            new CommandDefinition("""
                SELECT ClosesAt, CompletedAt FROM dbo.EventFeedbackInvitations WITH (UPDLOCK, HOLDLOCK)
                WHERE Id = @invitationId AND RespondentId = @respondentId;
                """, new { invitationId, respondentId }, transaction: transaction, cancellationToken: cancellationToken));
        if (invitation is not { } current)
            return (SubmissionOutcome.NotInvited, null);
        if (current.CompletedAt.HasValue)
            return (SubmissionOutcome.AlreadySubmitted, null);
        var now = clock.GetUtcNow();
        if (now >= current.ClosesAt)
            return (SubmissionOutcome.Closed, null);

        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT dbo.EventFeedbackResponses
                (InvitationId, SubmittedAt, EventQuality, SpeakerQuality, Relevance, MostUseful, Improvements)
            VALUES (@invitationId, @now, @EventQuality, @SpeakerQuality, @Relevance, @MostUseful, @Improvements);
            UPDATE dbo.EventFeedbackInvitations SET CompletedAt = @now WHERE Id = @invitationId;
            """, new
        {
            invitationId, now, answers.EventQuality, answers.SpeakerQuality, answers.Relevance,
            MostUseful = Clean(answers.MostUseful), Improvements = Clean(answers.Improvements)
        }, transaction: transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return (SubmissionOutcome.Submitted, new EventFeedbackReceipt(invitationId, now));
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string Status(DateTimeOffset? completedAt, DateTimeOffset closesAt, DateTimeOffset now) =>
        completedAt.HasValue ? "Submitted" : now >= closesAt ? "Expired" : "Open";

    private sealed record SurveyRow(Guid Id, Guid EventId, string EventTitle, DateTimeOffset EventEndedAt,
        DateTimeOffset InvitedAt, DateTimeOffset ClosesAt, DateTimeOffset? CompletedAt);
}

public enum SubmissionOutcome
{
    Submitted,
    NotInvited,
    AlreadySubmitted,
    Closed
}
