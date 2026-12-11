using System.Data.Common;
using Dapper;
using TalentPipeline.Identity;
using TalentPipeline.Infrastructure;
using TalentPipeline.Notifications;

namespace TalentPipeline.Events;

public sealed partial class EventStore(SqlConnectionFactory connections, PilotInstitution institution,
    TimeProvider clock, InAppNotificationStore notifications, IPilotMailSender mail, ILogger<EventStore> logger)
{
    // Seats left are reported only for formats with a limit. Waitlist position counts earlier requests in the same format.
    private const string EventView = """
        SELECT e.Id, e.Title, e.Description, e.StartsAt, e.EndsAt, e.Status,
            r.Status AS RegistrationStatus, e.[Format],
            CASE WHEN r.Status = 'Registered' THEN r.Id END AS RegistrationId,
            e.InPersonCapacity, e.VirtualCapacity,
            e.InPersonCapacity - taken.InPerson AS InPersonSeatsLeft,
            e.VirtualCapacity - taken.Virtual AS VirtualSeatsLeft,
            CASE WHEN r.Status <> 'Cancelled' THEN r.AttendanceFormat END AS AttendanceFormat,
            CASE WHEN r.Status = 'Waitlisted' THEN (
                SELECT COUNT(*) FROM dbo.EventRegistrations w
                WHERE w.EventId = e.Id AND w.AttendanceFormat = r.AttendanceFormat AND w.Status = 'Waitlisted'
                    AND (w.RegisteredAt < r.RegisteredAt OR (w.RegisteredAt = r.RegisteredAt AND w.Id <= r.Id))
            ) END AS WaitlistPosition
        FROM dbo.PilotEvents e
        OUTER APPLY (
            SELECT COUNT(CASE WHEN x.AttendanceFormat = 'InPerson' THEN 1 END) AS InPerson,
                COUNT(CASE WHEN x.AttendanceFormat = 'Virtual' THEN 1 END) AS Virtual
            FROM dbo.EventRegistrations x WHERE x.EventId = e.Id AND x.Status = 'Registered'
        ) taken
        LEFT JOIN dbo.EventRegistrations r ON r.EventId = e.Id AND r.ParticipantId = @participantId
        """;

    public async Task<PilotEvent[]> BrowseAsync(Guid participantId, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var events = await connection.QueryAsync<PilotEvent>(new CommandDefinition(EventView + """

            WHERE e.InstitutionId = @InstitutionId AND e.Status = 'Published' AND e.EndsAt > @Now
            ORDER BY e.StartsAt, e.Id;
            """, new { InstitutionId = institution.Id, participantId, Now = clock.GetUtcNow() },
            cancellationToken: cancellationToken));
        return events.ToArray();
    }

    public async Task<PilotEvent[]> ListManagedAsync(CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var events = await connection.QueryAsync<PilotEvent>(new CommandDefinition(EventView + """

            WHERE e.InstitutionId = @InstitutionId
            ORDER BY e.StartsAt, e.Id;
            """, new { InstitutionId = institution.Id, participantId = Guid.Empty }, cancellationToken: cancellationToken));
        return events.ToArray();
    }

    public async Task<PilotEvent?> GetManagedAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        return await connection.QuerySingleOrDefaultAsync<PilotEvent>(new CommandDefinition(EventView + """

            WHERE e.Id = @id AND e.InstitutionId = @InstitutionId;
            """, new { id, InstitutionId = institution.Id, participantId = Guid.Empty }, cancellationToken: cancellationToken));
    }

    public async Task<PilotEvent> CreateAsync(EventDetails details, Guid administratorId, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var format = details.Format ?? EventFormat.InPerson;
        var (inPersonCapacity, virtualCapacity) = Capacities(format, details);
        var created = new PilotEvent(Guid.NewGuid(), details.Title.Trim(), details.Description.Trim(),
            details.StartsAt.ToUniversalTime(), details.EndsAt.ToUniversalTime(), "Draft", null,
            format, null, inPersonCapacity, virtualCapacity, inPersonCapacity, virtualCapacity, null, null);
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT dbo.PilotEvents (Id, InstitutionId, CreatedBy, Title, Description, StartsAt, EndsAt, Status, [Format],
                InPersonCapacity, VirtualCapacity)
            VALUES (@Id, @InstitutionId, @administratorId, @Title, @Description, @StartsAt, @EndsAt, @Status, @Format,
                @InPersonCapacity, @VirtualCapacity);
            """, new
        {
            created.Id, InstitutionId = institution.Id, administratorId, created.Title, created.Description,
            created.StartsAt, created.EndsAt, created.Status, created.Format, created.InPersonCapacity, created.VirtualCapacity
        }, cancellationToken: cancellationToken));
        return created;
    }

    public async Task<EventAction> EditAsync(Guid id, EventDetails details, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var current = await LockEventAsync(connection, transaction, id, cancellationToken);
        if (current is null)
            return EventAction.NotFound;
        if (current.Status == "Cancelled")
            return EventAction.EventCancelled;

        var format = details.Format ?? current.Format;
        if (format != current.Format && await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT TOP (1) 1 FROM dbo.EventRegistrations r
            WHERE r.EventId = @id
                AND (r.Status IN ('Registered', 'Waitlisted') OR EXISTS (SELECT 1 FROM dbo.EventAttendance a WHERE a.RegistrationId = r.Id));
            """, new { id }, transaction: transaction, cancellationToken: cancellationToken)) == 1)
            return EventAction.FormatLocked;

        var (inPersonCapacity, virtualCapacity) = Capacities(format, details);
        var taken = await SeatsTakenAsync(connection, transaction, id, cancellationToken);
        if (inPersonCapacity < taken.InPerson || virtualCapacity < taken.Virtual)
            return EventAction.CapacityBelowRegistrations;

        var newStartsAt = details.StartsAt.ToUniversalTime();
        var newEndsAt = details.EndsAt.ToUniversalTime();
        var timeChanged = newStartsAt != current.StartsAt || newEndsAt != current.EndsAt;

        var title = details.Title.Trim();
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.PilotEvents
            SET Title = @title, Description = @Description, StartsAt = @StartsAt, EndsAt = @EndsAt, [Format] = @format,
                InPersonCapacity = @inPersonCapacity, VirtualCapacity = @virtualCapacity
            WHERE Id = @id AND InstitutionId = @InstitutionId;
            """, new
        {
            id, InstitutionId = institution.Id, title, Description = details.Description.Trim(),
            StartsAt = newStartsAt, EndsAt = newEndsAt, format,
            inPersonCapacity, virtualCapacity
        }, transaction: transaction, cancellationToken: cancellationToken));

        // Notify registered and waitlisted participants when the event time changes.
        if (timeChanged)
        {
            var now = clock.GetUtcNow();
            var participants = await connection.QueryAsync<Guid>(new CommandDefinition("""
                SELECT ParticipantId FROM dbo.EventRegistrations
                WHERE EventId = @id AND Status IN ('Registered', 'Waitlisted');
                """, new { id }, transaction: transaction, cancellationToken: cancellationToken));
            await notifications.AddAsync(connection, transaction, participants, id, "EventTimeChanged",
                $"The time of {title} has changed.", now, cancellationToken);
        }

        // Added places go to the waitlist first.
        var edited = current with { Title = title, InPersonCapacity = inPersonCapacity, VirtualCapacity = virtualCapacity };
        PilotMail[] promoted =
        [
            .. await PromoteWaitlistAsync(connection, transaction, edited, EventFormat.InPerson, cancellationToken),
            .. await PromoteWaitlistAsync(connection, transaction, edited, EventFormat.Virtual, cancellationToken)
        ];
        await transaction.CommitAsync(cancellationToken);
        await SendPromotionMailAsync(promoted, cancellationToken);
        return EventAction.Completed;
    }

    public async Task<EventAction> PublishAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var current = await LockEventAsync(connection, transaction, id, cancellationToken);
        if (current is null)
            return EventAction.NotFound;
        if (current.Status == "Cancelled")
            return EventAction.EventCancelled;
        if (current.Status == "Published")
            return EventAction.Completed;
        if (current.StartsAt <= clock.GetUtcNow())
            return EventAction.Closed;

        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.PilotEvents SET Status = 'Published' WHERE Id = @id AND InstitutionId = @InstitutionId;
            """, new { id, InstitutionId = institution.Id }, transaction: transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return EventAction.Completed;
    }

    public async Task<EventAction> CancelAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var current = await LockEventAsync(connection, transaction, id, cancellationToken);
        if (current is null)
            return EventAction.NotFound;
        if (current.Status == "Cancelled")
            return EventAction.Completed;

        var now = clock.GetUtcNow();
        var recipients = await connection.QueryAsync<Guid>(new CommandDefinition("""
            UPDATE dbo.PilotEvents SET Status = 'Cancelled' WHERE Id = @id AND InstitutionId = @InstitutionId;
            UPDATE dbo.EventRegistrations SET Status = 'Cancelled', CancelledAt = @now
            OUTPUT inserted.ParticipantId
            WHERE EventId = @id AND Status IN ('Registered', 'Waitlisted');
            """, new { id, InstitutionId = institution.Id, now }, transaction: transaction, cancellationToken: cancellationToken));
        await notifications.AddAsync(connection, transaction, recipients, id, "EventCancelled",
            $"{current.Title} was cancelled.", now, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return EventAction.Completed;
    }

    // A format the event does not offer has no capacity.
    private static (int? InPerson, int? Virtual) Capacities(string format, EventDetails details) =>
        (format == EventFormat.Virtual ? null : details.InPersonCapacity,
            format == EventFormat.InPerson ? null : details.VirtualCapacity);

    // All event and registration writes for an existing event take this lock first.
    private Task<PilotEvent?> LockEventAsync(DbConnection connection, DbTransaction transaction, Guid id,
        CancellationToken cancellationToken) =>
        connection.QuerySingleOrDefaultAsync<PilotEvent>(new CommandDefinition("""
            SELECT Id, Title, Description, StartsAt, EndsAt, Status,
                CAST(NULL AS nvarchar(20)) AS RegistrationStatus, [Format], CAST(NULL AS uniqueidentifier) AS RegistrationId,
                InPersonCapacity, VirtualCapacity, CAST(NULL AS int) AS InPersonSeatsLeft, CAST(NULL AS int) AS VirtualSeatsLeft,
                CAST(NULL AS nvarchar(12)) AS AttendanceFormat, CAST(NULL AS int) AS WaitlistPosition
            FROM dbo.PilotEvents WITH (UPDLOCK, HOLDLOCK)
            WHERE Id = @id AND InstitutionId = @InstitutionId;
            """, new { id, InstitutionId = institution.Id }, transaction: transaction, cancellationToken: cancellationToken));
}

public enum EventAction
{
    Completed,
    NotFound,
    EventCancelled,
    RegistrationCancelled,
    Closed,
    FormatLocked,
    AttendanceFormatRequired,
    CapacityBelowRegistrations,
}
