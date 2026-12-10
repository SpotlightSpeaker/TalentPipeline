using Dapper;
using Hangfire;
using TalentPipeline.Infrastructure;
using TalentPipeline.Notifications;

namespace TalentPipeline.Offboarding;

/// <summary>
/// Emails transfer notices recorded with a transfer. The transfer request runs it straight after committing, and
/// Hangfire runs it every minute to retry notices whose email failed. Runs never overlap and a notice is marked sent
/// once, so each recipient gets one email.
/// </summary>
public sealed class ReassignmentNoticeDispatcher(SqlConnectionFactory connections, TimeProvider clock,
    IPilotMailSender mail, ILogger<ReassignmentNoticeDispatcher> logger)
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var acquired = await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource = 'TalentPipeline.ReassignmentNoticeDispatch',
                @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 60000;
            SELECT @result;
            """, cancellationToken: cancellationToken));
        if (acquired < 0)
            throw new TimeoutException("Another reassignment notice dispatch is still running.");

        try
        {
            var pending = await connection.QueryAsync<PendingNotice>(new CommandDefinition("""
                SELECT delivery.Id, recipient.Email, delivery.Subject, delivery.Body
                FROM dbo.ReassignmentNoticeDeliveries delivery
                JOIN dbo.PilotUsers recipient ON recipient.Id = delivery.RecipientId
                WHERE delivery.SettledAt IS NULL
                ORDER BY delivery.CreatedAt, delivery.Id;
                """, cancellationToken: cancellationToken));
            foreach (var notice in pending)
            {
                try
                {
                    await mail.SendAsync(new PilotMail(notice.Email, notice.Subject, notice.Body), cancellationToken);
                }
                catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is not OutOfMemoryException)
                {
                    // Leave the notice pending for the next run. Log only identifiers: messages may echo addresses.
                    logger.LogWarning("Reassignment notice {DeliveryId} failed with {ErrorType}", notice.Id,
                        error.GetType().Name);
                    continue;
                }

                await connection.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.ReassignmentNoticeDeliveries SET SettledAt = @Now WHERE Id = @Id AND SettledAt IS NULL;
                    """, new { notice.Id, now = clock.GetUtcNow() }, cancellationToken: cancellationToken));
            }
        }
        finally
        {
            await connection.ExecuteAsync(new CommandDefinition(
                "EXEC sys.sp_releaseapplock @Resource = 'TalentPipeline.ReassignmentNoticeDispatch', @LockOwner = 'Session';",
                cancellationToken: CancellationToken.None));
        }
    }

    private sealed record PendingNotice(Guid Id, string Email, string Subject, string Body);
}

internal static class ReassignmentNoticeSchedule
{
    public static void ScheduleReassignmentNotices(this WebApplication app) =>
        app.Services.GetRequiredService<IRecurringJobManager>().AddOrUpdate<ReassignmentNoticeDispatcher>(
            "reassignment-notice-dispatch", job => job.RunAsync(CancellationToken.None), Cron.Minutely());
}
