using System.Data.Common;
using Dapper;
using TalentPipeline.Infrastructure;
using TalentPipeline.Notifications;

namespace TalentPipeline.Feedback;

/// <summary>A pending survey email from a delivery outbox.</summary>
public interface ISurveyDelivery
{
    Guid Id { get; }
    string Kind { get; }
    DateTimeOffset ClosesAt { get; }
    DateTimeOffset? CompletedAt { get; }
}

/// <summary>A reminder that came due: its invitation, respondent, and reminder number (1 or 2).</summary>
public sealed record DueReminder(Guid Id, Guid RespondentId, byte Reminder)
{
    /// <summary>Whole days left to answer when this reminder goes out.</summary>
    public int DaysLeft => (SurveyPolicy.Window - (Reminder == 1 ? SurveyPolicy.FirstReminder : SurveyPolicy.SecondReminder)).Days;
}

/// <summary>
/// The steps every survey dispatcher shares: one run at a time, day-two and day-five reminders, and an email outbox
/// that sends each delivery once. Each survey type keeps its own invitation and delivery tables, named here by the
/// dispatcher (never by user input), and its own invitation trigger and message wording.
/// </summary>
public static class SurveyDispatch
{
    // Runs never overlap, so each step can read what still needs doing without racing another run.
    public static async Task RunExclusiveAsync(SqlConnectionFactory connections, string resource, Func<Task> run,
        CancellationToken cancellationToken)
    {
        await using var gate = await connections.OpenAsync(cancellationToken);
        var acquired = await gate.ExecuteScalarAsync<int>(new CommandDefinition("""
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource = @resource,
                @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 60000;
            SELECT @result;
            """, new { resource }, cancellationToken: cancellationToken));
        if (acquired < 0)
            throw new TimeoutException($"Another {resource} run is still running.");

        try
        {
            await run();
        }
        finally
        {
            await gate.ExecuteAsync(new CommandDefinition(
                "EXEC sys.sp_releaseapplock @Resource = @resource, @LockOwner = 'Session';", new { resource },
                cancellationToken: CancellationToken.None));
        }
    }

    /// <summary>
    /// Records due reminders for unanswered open invitations and queues their emails. A run that misses day two but
    /// finds day five due sends only the day-five reminder. <paramref name="notifyDue"/> adds the in-app notices for
    /// the due reminders in the same transaction.
    /// </summary>
    public static async Task RemindAsync(SqlConnectionFactory connections, DateTimeOffset now, string invitations,
        string deliveries, Func<DbConnection, DbTransaction, DueReminder[], Task> notifyDue,
        CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var due = (await connection.QueryAsync<DueReminder>(new CommandDefinition($"""
            DECLARE @due TABLE (Id uniqueidentifier NOT NULL, RespondentId uniqueidentifier NOT NULL,
                Reminder tinyint NOT NULL);
            UPDATE i SET RemindersSent = CASE WHEN @now >= DATEADD(second, @second, i.SentAt) THEN 2 ELSE 1 END
            OUTPUT inserted.Id, inserted.RespondentId, inserted.RemindersSent INTO @due
            FROM {invitations} i
            WHERE i.CompletedAt IS NULL AND @now < i.ClosesAt AND (
                (i.RemindersSent < 2 AND @now >= DATEADD(second, @second, i.SentAt))
                OR (i.RemindersSent < 1 AND @now >= DATEADD(second, @first, i.SentAt)));

            INSERT {deliveries} (Id, InvitationId, Kind, CreatedAt)
            SELECT NEWID(), Id, CONCAT('Reminder', Reminder), @now FROM @due;
            SELECT Id, RespondentId, Reminder FROM @due;
            """, new
        {
            now,
            first = (int)SurveyPolicy.FirstReminder.TotalSeconds,
            second = (int)SurveyPolicy.SecondReminder.TotalSeconds
        }, transaction, cancellationToken: cancellationToken))).ToArray();
        if (due.Length > 0)
            await notifyDue(connection, transaction, due);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// Sends each pending delivery once and settles it. Deliveries for answered or closed invitations are skipped.
    /// A failed send stays pending for the next run.
    /// </summary>
    public static async Task DeliverAsync<TDelivery>(SqlConnectionFactory connections, TimeProvider clock,
        IPilotMailSender mail, ILogger logger, DateTimeOffset now, string pendingSql, string deliveries,
        Func<TDelivery, PilotMail> compose, CancellationToken cancellationToken)
        where TDelivery : ISurveyDelivery
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var pending = await connection.QueryAsync<TDelivery>(new CommandDefinition(pendingSql,
            cancellationToken: cancellationToken));
        foreach (var delivery in pending)
        {
            var outcome = "Skipped";
            if (delivery.CompletedAt is null && now < delivery.ClosesAt)
            {
                try
                {
                    await mail.SendAsync(compose(delivery), cancellationToken);
                    outcome = "Sent";
                }
                catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is not OutOfMemoryException)
                {
                    // Log only identifiers: messages may echo addresses.
                    logger.LogWarning("Survey email {DeliveryId} failed with {ErrorType}", delivery.Id,
                        error.GetType().Name);
                    continue;
                }
            }

            await SettleAsync(connection, deliveries, delivery.Id, clock.GetUtcNow(), outcome, cancellationToken);
        }
    }

    private static Task SettleAsync(DbConnection connection, string deliveries, Guid id, DateTimeOffset now,
        string outcome, CancellationToken cancellationToken) =>
        connection.ExecuteAsync(new CommandDefinition($"""
            UPDATE {deliveries} SET SettledAt = @now, Outcome = @outcome WHERE Id = @id AND SettledAt IS NULL;
            """, new { id, now, outcome }, cancellationToken: cancellationToken));

    public static bool IsReminder(ISurveyDelivery delivery) => delivery.Kind != "Invitation";

    public static string Link(IConfiguration configuration, string path) => PublicLinks.To(configuration, path);

    public static string Deadline(DateTimeOffset closesAt) =>
        closesAt.UtcDateTime.ToString("dddd d MMMM yyyy 'at' HH:mm 'UTC'", System.Globalization.CultureInfo.InvariantCulture);
}
