using System.Data;
using Dapper;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Analytics;

public sealed class ParticipationStore(SqlConnectionFactory connections, TimeProvider clock)
{
    private const int RetainedSnapshots = 30;

    /// <summary>
    /// Counts every source module in one serializable transaction and stores the result as a new snapshot. A failed or
    /// retried refresh leaves the previous snapshot in place, and concurrent refreshes run one after another.
    /// </summary>
    internal async Task RefreshAsync(Guid institutionId, string trigger, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var snapshotId = Guid.NewGuid();
        var refreshedAt = clock.GetUtcNow();
        await connection.ExecuteAsync(new CommandDefinition("""
            DECLARE @lockResult int;
            EXEC @lockResult = sys.sp_getapplock @Resource = @Resource, @LockMode = 'Exclusive',
                @LockOwner = 'Transaction', @LockTimeout = 30000;
            IF @lockResult < 0 THROW 51000, 'Another participation refresh is still running.', 1;

            INSERT dbo.AnalyticsSnapshots (Id, InstitutionId, RefreshedAt, [Trigger])
            VALUES (@SnapshotId, @InstitutionId, @RefreshedAt, @Trigger);

            INSERT dbo.AnalyticsSnapshotEvents (SnapshotId, EventId, Title, StartsAt)
            SELECT @SnapshotId, Id, Title, StartsAt FROM dbo.PilotEvents
            WHERE InstitutionId = @InstitutionId AND Status = 'Published';

            WITH Facts (Metric, Role, OccurredAt, EventId) AS (
                SELECT 'registeredParticipants', u.Role, u.RegisteredAt, NULL
                FROM dbo.PilotUsers u WHERE u.InstitutionId = @InstitutionId
                UNION ALL
                SELECT 'approvedMenteeProfiles', u.Role, p.ApprovedAt, NULL
                FROM dbo.MenteeProfiles p JOIN dbo.PilotUsers u ON u.Id = p.UserId
                WHERE p.InstitutionId = @InstitutionId AND p.ApprovedAt IS NOT NULL
                UNION ALL
                SELECT 'matchRequests', u.Role, r.RequestedAt, NULL
                FROM dbo.MatchRequests r JOIN dbo.MenteeProfiles p ON p.Id = r.MenteeProfileId
                JOIN dbo.PilotUsers u ON u.Id = p.UserId
                WHERE r.InstitutionId = @InstitutionId
                UNION ALL
                SELECT 'eventRegistrations', u.Role, r.RegisteredAt, e.Id
                FROM dbo.EventRegistrations r JOIN dbo.PilotEvents e ON e.Id = r.EventId
                JOIN dbo.PilotUsers u ON u.Id = r.ParticipantId
                WHERE e.InstitutionId = @InstitutionId AND e.Status = 'Published' AND r.Status = 'Registered'
                UNION ALL
                SELECT 'eventAttendance', u.Role, a.RecordedAt, e.Id
                FROM dbo.EventAttendance a JOIN dbo.EventRegistrations r ON r.Id = a.RegistrationId
                JOIN dbo.PilotEvents e ON e.Id = r.EventId JOIN dbo.PilotUsers u ON u.Id = r.ParticipantId
                WHERE e.InstitutionId = @InstitutionId AND e.Status = 'Published'
                UNION ALL
                SELECT 'confirmedApplications', u.Role, a.AppliedAt, NULL
                FROM dbo.OpportunityApplications a JOIN dbo.PilotUsers u ON u.Id = a.MenteeId
                WHERE a.InstitutionId = @InstitutionId AND a.AppliedAt IS NOT NULL
                UNION ALL
                -- Referral stages belong to the mentee and are dated when each stage happened.
                SELECT 'referralRequests', u.Role, r.CreatedAt, NULL
                FROM dbo.ReferralRequests r JOIN dbo.PilotUsers u ON u.Id = r.MenteeId
                WHERE r.InstitutionId = @InstitutionId
                UNION ALL
                -- A request approved again after a question counts once, at its first approval.
                SELECT 'referralApprovals', u.Role, MIN(h.OccurredAt), NULL
                FROM dbo.ReferralRequestHistory h JOIN dbo.ReferralRequests r ON r.Id = h.RequestId
                JOIN dbo.PilotUsers u ON u.Id = r.MenteeId
                WHERE r.InstitutionId = @InstitutionId AND h.Event = 'approved'
                GROUP BY r.Id, u.Role
                UNION ALL
                SELECT 'referralSubmissions', u.Role, h.OccurredAt, NULL
                FROM dbo.ReferralRequestHistory h JOIN dbo.ReferralRequests r ON r.Id = h.RequestId
                JOIN dbo.PilotUsers u ON u.Id = r.MenteeId
                WHERE r.InstitutionId = @InstitutionId AND h.Event = 'referral_submitted'
            )
            INSERT dbo.AnalyticsSnapshotCounts (SnapshotId, Metric, Role, [Day], EventId, [Count])
            SELECT @SnapshotId, Metric, Role, CAST(SWITCHOFFSET(OccurredAt, '+00:00') AS date), EventId, COUNT(*)
            FROM Facts WHERE Role IN ('Student', 'Mentor')
            GROUP BY Metric, Role, CAST(SWITCHOFFSET(OccurredAt, '+00:00') AS date), EventId;

            DELETE FROM dbo.AnalyticsSnapshots
            WHERE InstitutionId = @InstitutionId AND Sequence <= (
                SELECT MIN(Sequence) FROM (
                    SELECT TOP (@Retained) Sequence FROM dbo.AnalyticsSnapshots
                    WHERE InstitutionId = @InstitutionId ORDER BY Sequence DESC) retained) - 1;
            """, new
        {
            Resource = "TalentPipeline.Analytics." + institutionId.ToString("N"), InstitutionId = institutionId,
            SnapshotId = snapshotId, RefreshedAt = refreshedAt, Trigger = trigger, Retained = RetainedSnapshots
        }, transaction, cancellationToken: cancellationToken));
        await EngagementFacts.CaptureAsync(transaction, snapshotId, institutionId, refreshedAt, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    internal async Task<ParticipationSnapshot?> ReadLatestAsync(Guid institutionId, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var snapshot = await connection.QuerySingleOrDefaultAsync<SnapshotRow>(new CommandDefinition("""
            SELECT TOP (1) Id, RefreshedAt, [Trigger] FROM dbo.AnalyticsSnapshots
            WHERE InstitutionId = @institutionId ORDER BY Sequence DESC
            """, new { institutionId }, cancellationToken: cancellationToken));
        if (snapshot is null)
            return null;

        var counts = await connection.QueryAsync<CountRow>(new CommandDefinition("""
            SELECT Metric, Role, [Day], EventId, [Count] FROM dbo.AnalyticsSnapshotCounts WHERE SnapshotId = @Id
            """, new { snapshot.Id }, cancellationToken: cancellationToken));
        var events = await connection.QueryAsync<SnapshotEvent>(new CommandDefinition("""
            SELECT EventId, Title, StartsAt FROM dbo.AnalyticsSnapshotEvents WHERE SnapshotId = @Id
            ORDER BY StartsAt, Title, EventId
            """, new { snapshot.Id }, cancellationToken: cancellationToken));
        var (status, ratings) = await EngagementFacts.ReadAsync(connection, snapshot.Id, cancellationToken);
        return new ParticipationSnapshot(snapshot.RefreshedAt, snapshot.Trigger,
            counts.Select(row => new SnapshotCount(row.Metric, row.Role, DateOnly.FromDateTime(row.Day), row.EventId,
                row.Count)).ToArray(), events.ToArray(), status, ratings);
    }

    private sealed record SnapshotRow(Guid Id, DateTimeOffset RefreshedAt, string Trigger);

    private sealed record CountRow(string Metric, string Role, DateTime Day, Guid? EventId, int Count);
}
