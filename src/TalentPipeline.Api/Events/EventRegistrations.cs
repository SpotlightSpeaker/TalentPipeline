using System.Data.Common;
using Dapper;
using TalentPipeline.Notifications;

namespace TalentPipeline.Events;

public sealed record RegistrationOutcome(EventAction Action, EventRegistration? Registration = null);

public sealed partial class EventStore
{
    // The event lock serializes every request for a place, so two requests can never both take the last seat.
    // The request that loses joins the waitlist and gets that status back.
    public async Task<RegistrationOutcome> RegisterAsync(Guid id, Guid participantId, string? attendanceFormat,
        CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var current = await LockEventAsync(connection, transaction, id, cancellationToken);
        if (current is null || current.Status == "Draft")
            return new(EventAction.NotFound);
        if (current.Status == "Cancelled")
            return new(EventAction.EventCancelled);

        var existing = await CurrentRegistrationAsync(connection, transaction, id, participantId, cancellationToken);
        if (existing?.Status == "Cancelled")
            return new(EventAction.RegistrationCancelled);
        if (existing is not null)
            return new(EventAction.Completed, existing);

        var now = clock.GetUtcNow();
        if (current.StartsAt <= now)
            return new(EventAction.Closed);

        var format = string.IsNullOrWhiteSpace(attendanceFormat)
            ? current.Format == EventFormat.Hybrid ? null : current.Format
            : attendanceFormat;
        if (format is null || !EventFormat.Offers(current.Format, format))
            return new(EventAction.AttendanceFormatRequired);

        var capacity = format == EventFormat.InPerson ? current.InPersonCapacity : current.VirtualCapacity;
        var taken = await SeatsTakenAsync(connection, transaction, id, cancellationToken);
        var status = capacity is null || taken.For(format) < capacity ? "Registered" : "Waitlisted";
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT dbo.EventRegistrations (Id, EventId, ParticipantId, Status, RegisteredAt, AttendanceFormat)
            VALUES (@registrationId, @id, @participantId, @status, @now, @format);
            """, new { registrationId = Guid.NewGuid(), id, participantId, status, now, format },
            transaction: transaction, cancellationToken: cancellationToken));

        var registration = (await CurrentRegistrationAsync(connection, transaction, id, participantId, cancellationToken))!;
        if (status == "Registered")
            await notifications.AddAsync(connection, transaction, [participantId], id, "EventRegistrationConfirmed",
                $"You are registered for {current.Title}.", now, cancellationToken);
        else
            await notifications.AddAsync(connection, transaction, [participantId], id, "EventWaitlisted",
                $"{current.Title} is full for {Describe(format)} attendance. You are number {registration.WaitlistPosition} on the waitlist.",
                now, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(EventAction.Completed, registration);
    }

    public async Task<EventAction> WithdrawAsync(Guid id, Guid participantId, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var current = await LockEventAsync(connection, transaction, id, cancellationToken);
        if (current is null || current.Status == "Draft")
            return EventAction.NotFound;

        var registration = await CurrentRegistrationAsync(connection, transaction, id, participantId, cancellationToken);
        if (registration is null)
            return EventAction.NotFound;
        if (registration.Status == "Cancelled")
            return EventAction.Completed;

        var now = clock.GetUtcNow();
        if (current.StartsAt <= now)
            return EventAction.Closed;

        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.EventRegistrations SET Status = 'Cancelled', CancelledAt = @now
            WHERE EventId = @id AND ParticipantId = @participantId;
            """, new { id, participantId, now }, transaction: transaction, cancellationToken: cancellationToken));
        await notifications.AddAsync(connection, transaction, [participantId], id, "EventRegistrationCancelled",
            $"Your registration for {current.Title} was cancelled.", now, cancellationToken);
        PilotMail[] promoted = registration.Status == "Registered"
            ? await PromoteWaitlistAsync(connection, transaction, current, registration.AttendanceFormat, cancellationToken)
            : [];
        await transaction.CommitAsync(cancellationToken);
        await SendPromotionMailAsync(promoted, cancellationToken);
        return EventAction.Completed;
    }

    // Fills open places in one format from its waitlist, earliest request first, and notifies each promoted person
    // in-app. Returns their emails for the caller to send after commit. Callers hold the event lock.
    private async Task<PilotMail[]> PromoteWaitlistAsync(DbConnection connection, DbTransaction transaction,
        PilotEvent current, string format, CancellationToken cancellationToken)
    {
        if (current.Status != "Published")
            return [];

        var capacity = format == EventFormat.InPerson ? current.InPersonCapacity : current.VirtualCapacity;
        var open = capacity is null
            ? int.MaxValue
            : capacity.Value - (await SeatsTakenAsync(connection, transaction, current.Id, cancellationToken)).For(format);
        if (open <= 0)
            return [];

        var promoted = (await connection.QueryAsync<(Guid ParticipantId, string Email)>(new CommandDefinition("""
            DECLARE @promoted TABLE (ParticipantId uniqueidentifier NOT NULL);
            WITH next AS (
                SELECT TOP (@open) * FROM dbo.EventRegistrations
                WHERE EventId = @Id AND AttendanceFormat = @format AND Status = 'Waitlisted'
                ORDER BY RegisteredAt, Id
            )
            UPDATE next SET Status = 'Registered'
            OUTPUT inserted.ParticipantId INTO @promoted;
            SELECT p.ParticipantId, u.Email FROM @promoted p JOIN dbo.PilotUsers u ON u.Id = p.ParticipantId;
            """, new { open, current.Id, format }, transaction: transaction, cancellationToken: cancellationToken))).ToArray();
        if (promoted.Length == 0)
            return [];

        var message = $"A place opened for {current.Title}. You are now registered for {Describe(format)} attendance.";
        await notifications.AddAsync(connection, transaction, promoted.Select(person => person.ParticipantId), current.Id,
            "EventWaitlistPromoted", message, clock.GetUtcNow(), cancellationToken);
        return promoted.Select(person => new PilotMail(person.Email, $"A place opened for {current.Title}", $"""
            {message}

            Sign in to Talent Pipeline and open Events to see the details or cancel if you can no longer attend.
            """)).ToArray();
    }

    // The promotion is committed and each person has an in-app notice, so a mail failure is logged, not undone.
    private async Task SendPromotionMailAsync(PilotMail[] messages, CancellationToken cancellationToken)
    {
        foreach (var message in messages)
        {
            try
            {
                await mail.SendAsync(message, cancellationToken);
            }
            catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
            {
                logger.LogWarning("Waitlist promotion mail failed with {ErrorType}", error.GetType().Name);
            }
        }
    }

    private static Task<EventRegistration?> CurrentRegistrationAsync(DbConnection connection, DbTransaction transaction,
        Guid id, Guid participantId, CancellationToken cancellationToken) =>
        connection.QuerySingleOrDefaultAsync<EventRegistration>(new CommandDefinition("""
            SELECT r.Status, r.AttendanceFormat,
                CASE WHEN r.Status = 'Waitlisted' THEN (
                    SELECT COUNT(*) FROM dbo.EventRegistrations w
                    WHERE w.EventId = r.EventId AND w.AttendanceFormat = r.AttendanceFormat AND w.Status = 'Waitlisted'
                        AND (w.RegisteredAt < r.RegisteredAt OR (w.RegisteredAt = r.RegisteredAt AND w.Id <= r.Id))
                ) END AS WaitlistPosition
            FROM dbo.EventRegistrations r
            WHERE r.EventId = @id AND r.ParticipantId = @participantId;
            """, new { id, participantId }, transaction: transaction, cancellationToken: cancellationToken));

    private static async Task<SeatsTaken> SeatsTakenAsync(DbConnection connection, DbTransaction transaction, Guid id,
        CancellationToken cancellationToken) =>
        await connection.QuerySingleAsync<SeatsTaken>(new CommandDefinition("""
            SELECT COUNT(CASE WHEN AttendanceFormat = 'InPerson' THEN 1 END) AS InPerson,
                COUNT(CASE WHEN AttendanceFormat = 'Virtual' THEN 1 END) AS Virtual
            FROM dbo.EventRegistrations WHERE EventId = @id AND Status = 'Registered';
            """, new { id }, transaction: transaction, cancellationToken: cancellationToken));

    private static string Describe(string format) => format == EventFormat.InPerson ? "in-person" : "virtual";

    internal sealed record SeatsTaken(int InPerson, int Virtual)
    {
        public int For(string format) => format == EventFormat.InPerson ? InPerson : Virtual;
    }
}
