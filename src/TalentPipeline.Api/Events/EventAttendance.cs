using Dapper;

namespace TalentPipeline.Events;

public sealed partial class EventStore
{
    private const string AttendanceRegistrants = """
        SELECT r.Id AS RegistrationId, NULLIF(u.UserName, u.Email) AS Username, r.AttendanceFormat AS Modality, a.RecordedAt
        FROM dbo.EventRegistrations r
        JOIN dbo.PilotUsers u ON u.Id = r.ParticipantId
        LEFT JOIN dbo.EventAttendance a ON a.RegistrationId = r.Id
        WHERE r.Status = 'Registered'
        """;

    internal async Task<Guid?> FindInPersonRegistrationAsync(Guid id, Guid participantId,
        CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        return await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT r.Id FROM dbo.EventRegistrations r JOIN dbo.PilotEvents e ON e.Id = r.EventId
            WHERE r.EventId = @id AND r.ParticipantId = @participantId AND r.Status = 'Registered'
                AND e.InstitutionId = @InstitutionId AND e.Status = 'Published'
                AND r.AttendanceFormat = 'InPerson' AND e.EndsAt >= @now;
            """, new { id, participantId, InstitutionId = institution.Id, now = clock.GetUtcNow() },
            cancellationToken: cancellationToken));
    }

    internal async Task<AttendanceRoster?> AttendanceRosterAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var current = await LockEventAsync(connection, transaction, id, cancellationToken);
        if (current is null || current.Status != "Published")
            return null;

        var attendees = await connection.QueryAsync<AttendanceRegistrant>(new CommandDefinition(AttendanceRegistrants + """

            AND r.EventId = @id
            ORDER BY Username, r.Id;
            """, new { id }, transaction: transaction, cancellationToken: cancellationToken));
        var (opensAt, closesAt) = CheckInWindow(current, current.Format);
        return new AttendanceRoster(current.Title, opensAt, closesAt, attendees.ToArray());
    }

    internal async Task<AttendanceAction> RecordAttendanceAsync(Guid id, Guid registrationId, Guid staffId, bool scanned,
        CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var current = await LockEventAsync(connection, transaction, id, cancellationToken);
        if (current is null || current.Status != "Published")
            return new AttendanceAction(AttendanceStatus.EventUnavailable);

        var attendee = await connection.QuerySingleOrDefaultAsync<AttendanceRegistrant>(new CommandDefinition(AttendanceRegistrants + """

            AND r.Id = @registrationId AND r.EventId = @id;
            """, new { id, registrationId }, transaction: transaction, cancellationToken: cancellationToken));
        if (attendee is null || (scanned && attendee.Modality != EventFormat.InPerson))
            return new AttendanceAction(AttendanceStatus.RegistrationUnavailable);

        var now = clock.GetUtcNow();
        var (opensAt, closesAt) = CheckInWindow(current, attendee.Modality);
        if (now < opensAt || now > closesAt)
            return new AttendanceAction(AttendanceStatus.WindowClosed);

        var alreadyRecorded = attendee.RecordedAt.HasValue;
        if (!alreadyRecorded)
        {
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT dbo.EventAttendance (RegistrationId, RecordedAt, RecordedBy, Modality, [Method])
                VALUES (@registrationId, @now, @staffId, @Modality, @method);
                """, new { registrationId, now, staffId, attendee.Modality, method = scanned ? "Qr" : "Manual" },
                transaction: transaction, cancellationToken: cancellationToken));
            await transaction.CommitAsync(cancellationToken);
        }

        return new AttendanceAction(
            AttendanceStatus.Recorded,
            new AttendanceResult(registrationId, attendee.Username, attendee.Modality, attendee.RecordedAt ?? now, alreadyRecorded));
    }

    // In-person check-in opens 30 minutes before the start for doors and closes when the event ends.
    // Virtual attendance is recorded manually from the session's participant list, so staff get a day
    // after the event ends to reconcile it.
    private static readonly TimeSpan InPersonEarlyArrival = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan VirtualRecordingGrace = TimeSpan.FromHours(24);

    private static (DateTimeOffset OpensAt, DateTimeOffset ClosesAt) CheckInWindow(PilotEvent item, string modality) =>
        modality == EventFormat.InPerson
            ? (item.StartsAt - InPersonEarlyArrival, item.EndsAt)
            : (item.StartsAt, item.EndsAt + VirtualRecordingGrace);
}
