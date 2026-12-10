using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Dapper;
using Hangfire;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using TalentPipeline.Identity;
using TalentPipeline.Infrastructure;
using TalentPipeline.Notifications;

namespace TalentPipeline.Feedback;

public sealed record MeetingFeedbackSurvey(Guid Id, Guid MeetingId, Guid AssignmentId, string MentorName,
    DateTimeOffset MeetingHeldAt, DateTimeOffset InvitedAt, DateTimeOffset ClosesAt, string Status,
    DateTimeOffset? SubmittedAt);

// Mentee check-in questions: meeting value (1-5), goals achieved (Yes/Partly/No), next actions defined, notes.
public sealed record MeetingFeedbackAnswers(
    [property: Range(1, 5)] int MeetingValue,
    [property: Required, AllowedValues("Yes", "Partly", "No")] string? GoalsAchieved,
    [property: Required] bool? NextActionsDefined,
    [property: StringLength(1000)] string? Notes);

public sealed record MeetingFeedbackReceipt(Guid InvitationId, DateTimeOffset SubmittedAt);

public static class MeetingFeedbackPolicy
{
    public const string PrivacyNotice =
        "Your mentor sees only combined results from several check-ins, never your individual answers. Program " +
        "administrators can see individual answers only when they review a serious concern, and each such access " +
        "is recorded.";
}

public static class MeetingFeedbackEndpoints
{
    public static IServiceCollection AddMeetingFeedback(this IServiceCollection services)
    {
        services.AddTransient<MeetingFeedbackDispatcher>();
        services.AddScoped<MeetingFeedbackStore>();
        services.AddScoped<MentorshipMeetingStore>();
        return services;
    }

    public static void ScheduleMeetingFeedback(this WebApplication app) =>
        app.Services.GetRequiredService<IRecurringJobManager>().AddOrUpdate<MeetingFeedbackDispatcher>(
            "meeting-feedback-dispatch", job => job.RunAsync(CancellationToken.None), Cron.Minutely());

    // Meeting check-in surveys go to mentees only; mentors record meetings without receiving one.
    public static void MapMeetingFeedback(this IEndpointRouteBuilder endpoints)
    {
        var surveys = endpoints.MapGroup("/api/feedback/meetings")
            .WithTags("MeetingFeedback")
            .RequireAuthorization(PilotClaims.Policy)
            .RequireAuthorization(policy => policy.RequireRole(PilotRoles.Student));

        surveys.MapGet("", async (ClaimsPrincipal principal, MeetingFeedbackStore store, CancellationToken cancellationToken) =>
            TypedResults.Ok(await store.ListAsync(principal.UserId(), cancellationToken)))
            .WithName("MeetingFeedback_List");
        surveys.MapPost("/{invitationId:guid}/response", SubmitAsync).WithName("MeetingFeedback_Submit");
    }

    private static async Task<Results<Ok<MeetingFeedbackReceipt>, NotFound, Conflict<ProblemDetails>>> SubmitAsync(
        Guid invitationId, MeetingFeedbackAnswers answers, ClaimsPrincipal principal, MeetingFeedbackStore store,
        CancellationToken cancellationToken)
    {
        var (outcome, receipt) = await store.SubmitAsync(invitationId, principal.UserId(),
            answers, cancellationToken);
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

public sealed class MeetingFeedbackStore(SqlConnectionFactory connections, TimeProvider clock)
{
    public async Task<MeetingFeedbackSurvey[]> ListAsync(Guid respondentId, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<SurveyRow>(new CommandDefinition("""
            SELECT i.Id, i.MeetingId, i.AssignmentId, mentor.UserName AS MentorName, m.HeldAt AS MeetingHeldAt,
                i.SentAt AS InvitedAt, i.ClosesAt, i.CompletedAt
            FROM dbo.MeetingFeedbackInvitations i
            JOIN dbo.MentorshipMeetings m ON m.Id = i.MeetingId
            JOIN dbo.MentorAssignments a ON a.Id = i.AssignmentId
            JOIN dbo.PilotUsers mentor ON mentor.Id = a.MentorId
            WHERE i.RespondentId = @respondentId
            ORDER BY i.SentAt DESC, m.HeldAt DESC, i.Id;
            """, new { respondentId }, cancellationToken: cancellationToken));
        var now = clock.GetUtcNow();
        return rows.Select(row => new MeetingFeedbackSurvey(row.Id, row.MeetingId, row.AssignmentId, row.MentorName,
            row.MeetingHeldAt, row.InvitedAt, row.ClosesAt,
            row.CompletedAt.HasValue ? "Submitted" : now >= row.ClosesAt ? "Expired" : "Open", row.CompletedAt)).ToArray();
    }

    public async Task<(SubmissionOutcome, MeetingFeedbackReceipt?)> SubmitAsync(Guid invitationId, Guid respondentId,
        MeetingFeedbackAnswers answers, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var invitation = await connection.QuerySingleOrDefaultAsync<(DateTimeOffset ClosesAt, DateTimeOffset? CompletedAt)?>(
            new CommandDefinition("""
                SELECT ClosesAt, CompletedAt FROM dbo.MeetingFeedbackInvitations WITH (UPDLOCK, HOLDLOCK)
                WHERE Id = @invitationId AND RespondentId = @respondentId;
                """, new { invitationId, respondentId }, transaction, cancellationToken: cancellationToken));
        if (invitation is not { } current)
            return (SubmissionOutcome.NotInvited, null);
        if (current.CompletedAt.HasValue)
            return (SubmissionOutcome.AlreadySubmitted, null);
        var now = clock.GetUtcNow();
        if (now >= current.ClosesAt)
            return (SubmissionOutcome.Closed, null);

        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT dbo.MeetingFeedbackResponses
                (InvitationId, SubmittedAt, MeetingValue, GoalsAchieved, NextActionsDefined, Notes)
            VALUES (@invitationId, @now, @MeetingValue, @GoalsAchieved, @NextActionsDefined, @Notes);
            UPDATE dbo.MeetingFeedbackInvitations SET CompletedAt = @now WHERE Id = @invitationId;
            """, new
        {
            invitationId, now, answers.MeetingValue, answers.GoalsAchieved, answers.NextActionsDefined,
            Notes = string.IsNullOrWhiteSpace(answers.Notes) ? null : answers.Notes.Trim()
        }, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return (SubmissionOutcome.Submitted, new MeetingFeedbackReceipt(invitationId, now));
    }

    private sealed record SurveyRow(Guid Id, Guid MeetingId, Guid AssignmentId, string MentorName,
        DateTimeOffset MeetingHeldAt, DateTimeOffset InvitedAt, DateTimeOffset ClosesAt, DateTimeOffset? CompletedAt);
}

/// <summary>
/// Sends day-two and day-five reminders for unanswered meeting check-ins and delivers the invitation and reminder
/// emails. Invitations are created with the meeting report. Hangfire runs it every minute and after each new
/// meeting; every step is safe to repeat.
/// </summary>
public sealed class MeetingFeedbackDispatcher(SqlConnectionFactory connections, TimeProvider clock,
    IPilotMailSender mail, IConfiguration configuration, InAppNotificationStore notifications,
    ILogger<MeetingFeedbackDispatcher> logger)
{
    public Task RunAsync(CancellationToken cancellationToken) =>
        SurveyDispatch.RunExclusiveAsync(connections, "TalentPipeline.MeetingFeedbackDispatch", async () =>
        {
            var now = clock.GetUtcNow();
            await SurveyDispatch.RemindAsync(connections, now, "dbo.MeetingFeedbackInvitations",
                "dbo.MeetingFeedbackDeliveries", (connection, transaction, due) => notifications.AddAsync(connection,
                    transaction, due.Select(reminder => new InAppNotice(reminder.RespondentId, reminder.Id,
                        "MeetingFeedbackReminder",
                        $"Reminder: share feedback on your mentorship meeting. The survey closes in {reminder.DaysLeft} days.")),
                    now, cancellationToken), cancellationToken);
            await SurveyDispatch.DeliverAsync<PendingDelivery>(connections, clock, mail, logger, now, """
                SELECT d.Id, d.InvitationId, d.Kind, u.Email, m.HeldAt, i.ClosesAt, i.CompletedAt
                FROM dbo.MeetingFeedbackDeliveries d
                JOIN dbo.MeetingFeedbackInvitations i ON i.Id = d.InvitationId
                JOIN dbo.MentorshipMeetings m ON m.Id = i.MeetingId
                JOIN dbo.PilotUsers u ON u.Id = i.RespondentId
                WHERE d.SettledAt IS NULL
                ORDER BY d.CreatedAt, d.Id;
                """, "dbo.MeetingFeedbackDeliveries", Compose, cancellationToken);
        }, cancellationToken);

    private PilotMail Compose(PendingDelivery delivery)
    {
        var reminder = SurveyDispatch.IsReminder(delivery);
        var subject = (reminder ? "Reminder: share" : "Share") + " feedback on your mentorship meeting";
        var body = $"""
            {(reminder ? "You have not yet shared feedback on" : "Tell us how it went:")} your mentorship meeting held {MentorshipMeetingStore.Describe(delivery.HeldAt)}.

            The check-in takes under two minutes and closes on {SurveyDispatch.Deadline(delivery.ClosesAt)}. You can submit it once.
            {SurveyDispatch.Link(configuration, $"/feedback/meetings/{delivery.InvitationId}")}

            {MeetingFeedbackPolicy.PrivacyNotice}
            """;
        return new PilotMail(delivery.Email, subject, body);
    }

    private sealed record PendingDelivery(Guid Id, Guid InvitationId, string Kind, string Email, DateTimeOffset HeldAt,
        DateTimeOffset ClosesAt, DateTimeOffset? CompletedAt) : ISurveyDelivery;
}
