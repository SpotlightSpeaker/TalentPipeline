using Dapper;
using TalentPipeline.Infrastructure;
using TalentPipeline.Notifications;

namespace TalentPipeline.Feedback;

/// <summary>
/// Invites recorded attendees of ended events, sends day-two and day-five reminders for unanswered invitations, and
/// delivers the matching emails. Hangfire runs it every minute and after attendance is recorded; every step is safe
/// to repeat.
/// </summary>
public sealed class EventFeedbackDispatcher(SqlConnectionFactory connections, TimeProvider clock,
    IPilotMailSender mail, IConfiguration configuration, InAppNotificationStore notifications,
    ILogger<EventFeedbackDispatcher> logger)
{
    private const string QuestionSetVersion = "event-v1";

    public Task RunAsync(CancellationToken cancellationToken) =>
        SurveyDispatch.RunExclusiveAsync(connections, "TalentPipeline.EventFeedbackDispatch", async () =>
        {
            var now = clock.GetUtcNow();
            await InviteAsync(now, cancellationToken);
            await SurveyDispatch.RemindAsync(connections, now, "dbo.EventFeedbackInvitations",
                "dbo.EventFeedbackDeliveries", async (connection, transaction, due) =>
                {
                    var titles = (await connection.QueryAsync<(Guid Id, string Title)>(new CommandDefinition("""
                        SELECT i.Id, e.Title FROM dbo.EventFeedbackInvitations i
                        JOIN dbo.PilotEvents e ON e.Id = i.EventId
                        WHERE i.Id IN @Ids;
                        """, new { Ids = due.Select(reminder => reminder.Id).ToArray() }, transaction,
                        cancellationToken: cancellationToken))).ToDictionary(row => row.Id, row => row.Title);
                    await notifications.AddAsync(connection, transaction, due.Select(reminder => new InAppNotice(
                        reminder.RespondentId, reminder.Id, "EventFeedbackReminder",
                        $"Reminder: share your feedback on {titles[reminder.Id]}. The survey closes in {reminder.DaysLeft} days.")),
                        now, cancellationToken);
                }, cancellationToken);
            await SurveyDispatch.DeliverAsync<PendingDelivery>(connections, clock, mail, logger, now, """
                SELECT d.Id, d.InvitationId, d.Kind, u.Email, e.Title AS EventTitle, i.ClosesAt, i.CompletedAt
                FROM dbo.EventFeedbackDeliveries d
                JOIN dbo.EventFeedbackInvitations i ON i.Id = d.InvitationId
                JOIN dbo.PilotUsers u ON u.Id = i.RespondentId
                JOIN dbo.PilotEvents e ON e.Id = i.EventId
                WHERE d.SettledAt IS NULL
                ORDER BY d.CreatedAt, d.Id;
                """, "dbo.EventFeedbackDeliveries", Compose, cancellationToken);
        }, cancellationToken);

    private async Task InviteAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var created = (await connection.QueryAsync<(Guid Id, Guid RespondentId, string Title)>(new CommandDefinition("""
            DECLARE @created TABLE (Id uniqueidentifier NOT NULL, RespondentId uniqueidentifier NOT NULL,
                EventId uniqueidentifier NOT NULL);
            INSERT dbo.EventFeedbackInvitations
                (Id, RegistrationId, EventId, RespondentId, QuestionSetVersion, SentAt, ClosesAt)
            OUTPUT inserted.Id, inserted.RespondentId, inserted.EventId INTO @created
            SELECT NEWID(), a.RegistrationId, r.EventId, r.ParticipantId, @QuestionSetVersion, @now, @closesAt
            FROM dbo.EventAttendance a
            JOIN dbo.EventRegistrations r ON r.Id = a.RegistrationId
            JOIN dbo.PilotEvents e ON e.Id = r.EventId
            WHERE e.Status = 'Published' AND e.EndsAt <= @now
                AND NOT EXISTS (SELECT 1 FROM dbo.EventFeedbackInvitations i WHERE i.RegistrationId = a.RegistrationId);

            INSERT dbo.EventFeedbackDeliveries (Id, InvitationId, Kind, CreatedAt)
            SELECT NEWID(), Id, 'Invitation', @now FROM @created;
            SELECT c.Id, c.RespondentId, e.Title FROM @created c JOIN dbo.PilotEvents e ON e.Id = c.EventId;
            """, new { QuestionSetVersion, now, closesAt = now + SurveyPolicy.Window },
            transaction: transaction, cancellationToken: cancellationToken))).ToArray();
        await notifications.AddAsync(connection, transaction, created.Select(invitation => new InAppNotice(
            invitation.RespondentId, invitation.Id, "EventFeedbackInvitation",
            $"Share your feedback on {invitation.Title}. The survey closes in {SurveyPolicy.Window.Days} days.")),
            now, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private PilotMail Compose(PendingDelivery delivery)
    {
        var reminder = SurveyDispatch.IsReminder(delivery);
        var subject = (reminder ? "Reminder: share" : "Share") + $" your feedback on {delivery.EventTitle}";
        var body = $"""
            {(reminder ? "You have not yet shared feedback on" : "Thank you for attending")} {delivery.EventTitle}.

            The survey takes about two minutes and closes on {SurveyDispatch.Deadline(delivery.ClosesAt)}. You can submit it once.
            {SurveyDispatch.Link(configuration, $"/feedback/{delivery.InvitationId}")}

            {EventFeedbackPolicy.PrivacyNotice}
            """;
        return new PilotMail(delivery.Email, subject, body);
    }

    private sealed record PendingDelivery(Guid Id, Guid InvitationId, string Kind, string Email, string EventTitle,
        DateTimeOffset ClosesAt, DateTimeOffset? CompletedAt) : ISurveyDelivery;
}
