using Dapper;
using TalentPipeline.Infrastructure;
using TalentPipeline.Notifications;

namespace TalentPipeline.Feedback;

/// <summary>
/// Invites the mentor and current mentees when a mentor reports program completion, sends day-two and day-five
/// reminders for unanswered invitations, and delivers the matching emails. Hangfire runs it every minute and after a
/// completion is reported; every step is safe to repeat.
/// </summary>
public sealed class ProgramFeedbackDispatcher(SqlConnectionFactory connections, TimeProvider clock,
    IPilotMailSender mail, IConfiguration configuration, InAppNotificationStore notifications,
    ILogger<ProgramFeedbackDispatcher> logger)
{
    public const string QuestionSetVersion = "program-v1";

    public Task RunAsync(CancellationToken cancellationToken) =>
        SurveyDispatch.RunExclusiveAsync(connections, "TalentPipeline.ProgramFeedbackDispatch", async () =>
        {
            var now = clock.GetUtcNow();
            await InviteAsync(now, cancellationToken);
            await SurveyDispatch.RemindAsync(connections, now, "dbo.ProgramFeedbackInvitations",
                "dbo.ProgramFeedbackDeliveries", (connection, transaction, due) => notifications.AddAsync(connection,
                    transaction, due.Select(reminder => new InAppNotice(reminder.RespondentId, reminder.Id,
                        "ProgramFeedbackReminder",
                        $"Reminder: share your feedback on the mentorship program. The survey closes in {reminder.DaysLeft} days.")),
                    now, cancellationToken), cancellationToken);
            await SurveyDispatch.DeliverAsync<PendingDelivery>(connections, clock, mail, logger, now, """
                SELECT d.Id, d.InvitationId, d.Kind, u.Email, i.ClosesAt, i.CompletedAt
                FROM dbo.ProgramFeedbackDeliveries d
                JOIN dbo.ProgramFeedbackInvitations i ON i.Id = d.InvitationId
                JOIN dbo.PilotUsers u ON u.Id = i.RespondentId
                WHERE d.SettledAt IS NULL
                ORDER BY d.CreatedAt, d.Id;
                """, "dbo.ProgramFeedbackDeliveries", Compose, cancellationToken);
        }, cancellationToken);

    // Eligible respondents are the completing mentor and the mentee of every match that was still current when the
    // mentor reported completion. All invitations for one completion are created together.
    private async Task InviteAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var created = (await connection.QueryAsync<(Guid Id, Guid RespondentId)>(new CommandDefinition("""
            DECLARE @completions TABLE (ChangeId uniqueidentifier NOT NULL PRIMARY KEY, MentorId uniqueidentifier NOT NULL);
            INSERT @completions (ChangeId, MentorId)
            SELECT change.Id, change.MentorId FROM dbo.MentorParticipationChanges change
            WHERE change.Change = 'Completion'
                AND NOT EXISTS (SELECT 1 FROM dbo.ProgramFeedbackInvitations i WHERE i.ParticipationChangeId = change.Id);

            DECLARE @matches TABLE (ChangeId uniqueidentifier NOT NULL, MentorId uniqueidentifier NOT NULL,
                AssignmentId uniqueidentifier NOT NULL, MenteeId uniqueidentifier NOT NULL);
            INSERT @matches (ChangeId, MentorId, AssignmentId, MenteeId)
            SELECT c.ChangeId, c.MentorId, assignment.Id, menteeProfile.UserId
            FROM @completions c
            JOIN dbo.MentorParticipationChanges change ON change.Id = c.ChangeId
            JOIN dbo.MentorAssignments assignment ON assignment.MentorId = c.MentorId
                AND (assignment.EndedAt IS NULL OR assignment.EndedAt >= change.ReportedAt)
            JOIN dbo.MenteeProfiles menteeProfile ON menteeProfile.Id = assignment.MenteeProfileId;

            DECLARE @created TABLE (Id uniqueidentifier NOT NULL, RespondentId uniqueidentifier NOT NULL);
            INSERT dbo.ProgramFeedbackInvitations (Id, ParticipationChangeId, MentorId, AssignmentId, RespondentId,
                RespondentRole, QuestionSetVersion, SentAt, ClosesAt)
            OUTPUT inserted.Id, inserted.RespondentId INTO @created
            SELECT NEWID(), ChangeId, MentorId, AssignmentId, RespondentId, RespondentRole, @QuestionSetVersion,
                @now, @closesAt
            FROM (
                SELECT ChangeId, MentorId, AssignmentId, MentorId AS RespondentId, N'Mentor' AS RespondentRole FROM @matches
                UNION ALL
                SELECT ChangeId, MentorId, AssignmentId, MenteeId, N'Mentee' FROM @matches
                UNION ALL
                SELECT c.ChangeId, c.MentorId, NULL, c.MentorId, N'Mentor' FROM @completions c
                WHERE NOT EXISTS (SELECT 1 FROM @matches m WHERE m.ChangeId = c.ChangeId)
            ) eligible;

            INSERT dbo.ProgramFeedbackDeliveries (Id, InvitationId, Kind, CreatedAt)
            SELECT NEWID(), Id, 'Invitation', @now FROM @created;
            SELECT Id, RespondentId FROM @created;
            """, new { QuestionSetVersion, now, closesAt = now + SurveyPolicy.Window },
            transaction: transaction, cancellationToken: cancellationToken))).ToArray();
        await notifications.AddAsync(connection, transaction, created.Select(invitation => new InAppNotice(
            invitation.RespondentId, invitation.Id, "ProgramFeedbackInvitation",
            $"Share your feedback on the mentorship program. The survey closes in {SurveyPolicy.Window.Days} days.")),
            now, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private PilotMail Compose(PendingDelivery delivery)
    {
        var reminder = SurveyDispatch.IsReminder(delivery);
        var subject = (reminder ? "Reminder: share" : "Share") + " your feedback on the mentorship program";
        var body = $"""
            {(reminder ? "You have not yet shared feedback on the mentorship program." : "Thank you for taking part in the mentorship program.")}

            The survey takes about two minutes and closes on {SurveyDispatch.Deadline(delivery.ClosesAt)}. You can submit it once.
            {SurveyDispatch.Link(configuration, $"/program-feedback/{delivery.InvitationId}")}

            {ProgramFeedbackPolicy.PrivacyNotice}
            """;
        return new PilotMail(delivery.Email, subject, body);
    }

    private sealed record PendingDelivery(Guid Id, Guid InvitationId, string Kind, string Email,
        DateTimeOffset ClosesAt, DateTimeOffset? CompletedAt) : ISurveyDelivery;
}
