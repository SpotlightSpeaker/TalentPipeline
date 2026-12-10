using System.Data.Common;
using System.Text.Json;
using Dapper;

namespace TalentPipeline.Opportunities;

public sealed partial class OpportunityStore
{
    public async Task<OpportunityApplication[]> GetTrackerAsync(Guid institutionId, Guid menteeId,
        CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        return (await ReadApplicationsAsync(connection, null, institutionId, menteeId, null, cancellationToken)).ToArray();
    }

    internal async Task<(OpportunityApplication? Application, TrackingFailure? Failure)> TrackAsync(Guid id,
        Guid institutionId, Guid menteeId, bool submitted, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var scope = new { OpportunityId = id, InstitutionId = institutionId, ParticipantId = menteeId, IsAdministrator = false };
        var posting = await connection.QuerySingleOrDefaultAsync<TrackablePosting>(new CommandDefinition($"""
            SELECT o.Status, o.Deadline FROM dbo.Opportunities o WITH (UPDLOCK, HOLDLOCK)
            WHERE o.Id = @OpportunityId AND {Visibility};
            """, scope, transaction, cancellationToken: cancellationToken));
        if (posting is null)
            return (null, TrackingFailure.Missing);

        var current = await connection.QuerySingleOrDefaultAsync<TrackedApplication>(new CommandDefinition("""
            SELECT Id, AppliedAt FROM dbo.OpportunityApplications
            WHERE OpportunityId = @OpportunityId AND MenteeId = @ParticipantId AND InstitutionId = @InstitutionId;
            """, scope, transaction, cancellationToken: cancellationToken));
        var now = clock.GetUtcNow();
        if (current is null &&
            (posting.Status != "open" || (posting.Deadline is { } deadline && deadline.Date < now.UtcDateTime.Date)))
            return (null, TrackingFailure.Closed);

        if (current is null || (submitted && current.AppliedAt is null))
        {
            var applicationId = current?.Id ?? Guid.NewGuid();
            var status = submitted ? "applied" : "saved";
            var saveApplication = current is null
                ? """
                    INSERT dbo.OpportunityApplications (Id, InstitutionId, MenteeId, OpportunityId, Status, AppliedAt, UpdatedAt)
                    VALUES (@ApplicationId, @InstitutionId, @MenteeId, @OpportunityId, @Status, @AppliedAt, @OccurredAt);
                    """
                // A referral stage stays current: the history records the confirmed submission, and the application
                // returns to applied if the referral closes without a referral.
                : """
                    UPDATE dbo.OpportunityApplications
                    SET Status = CASE WHEN Status IN ('referral_requested', 'referral_received') THEN Status ELSE @Status END,
                        AppliedAt = @AppliedAt, UpdatedAt = @OccurredAt
                    WHERE Id = @ApplicationId;
                    """;
            await connection.ExecuteAsync(new CommandDefinition(saveApplication + """

                INSERT dbo.OpportunityApplicationHistory (ApplicationId, Status, OccurredAt)
                VALUES (@ApplicationId, @Status, @OccurredAt);
                """, new
            {
                ApplicationId = applicationId, InstitutionId = institutionId, MenteeId = menteeId, OpportunityId = id,
                Status = status, AppliedAt = submitted ? now : (DateTimeOffset?)null, OccurredAt = now
            }, transaction, cancellationToken: cancellationToken));
        }

        var application = (await ReadApplicationsAsync(connection, transaction, institutionId, menteeId, id, cancellationToken)).Single();
        await transaction.CommitAsync(cancellationToken);
        return (application, null);
    }

    /// <summary>
    /// Adds a step to an application's history without changing its current status, such as a mentor's decision on
    /// the referral request for it. Runs in the caller's transaction.
    /// </summary>
    internal static Task RecordApplicationStepAsync(DbConnection connection, DbTransaction transaction, Guid applicationId,
        string step, DateTimeOffset occurredAt, CancellationToken cancellationToken) =>
        connection.ExecuteAsync(new CommandDefinition("""
            INSERT dbo.OpportunityApplicationHistory (ApplicationId, Status, OccurredAt)
            VALUES (@ApplicationId, @Step, @OccurredAt);
            """, new { ApplicationId = applicationId, Step = step, OccurredAt = occurredAt }, transaction,
            cancellationToken: cancellationToken));

    private static Task<IEnumerable<OpportunityApplication>> ReadApplicationsAsync(DbConnection connection,
        DbTransaction? transaction, Guid institutionId, Guid menteeId, Guid? opportunityId, CancellationToken cancellationToken) =>
        connection.QueryAsync<ApplicationRow, PostingRow, OpportunityApplication>(new CommandDefinition($"""
            SELECT a.Id, a.Status, a.AppliedAt, a.UpdatedAt,
                (SELECT h.Status, h.OccurredAt FROM dbo.OpportunityApplicationHistory h
                 WHERE h.ApplicationId = a.Id ORDER BY h.Id FOR JSON PATH) AS HistoryJson,
                {PostingColumns}
            FROM dbo.OpportunityApplications a
            JOIN dbo.Opportunities o ON o.Id = a.OpportunityId
            WHERE a.MenteeId = @ParticipantId AND a.InstitutionId = @InstitutionId
              AND (@OpportunityId IS NULL OR a.OpportunityId = @OpportunityId) AND {Visibility}
            ORDER BY a.UpdatedAt DESC, a.Id;
            """, new { ParticipantId = menteeId, InstitutionId = institutionId, OpportunityId = opportunityId, IsAdministrator = false },
            transaction, cancellationToken: cancellationToken),
            (row, posting) => new OpportunityApplication(row.Id, posting.ToPosting(), row.Status, row.AppliedAt, row.UpdatedAt,
                JsonSerializer.Deserialize<OpportunityApplicationHistoryEntry[]>(row.HistoryJson ?? "[]", Json) ?? []));

    private sealed record TrackablePosting(string Status, DateTime? Deadline);
    private sealed record TrackedApplication(Guid Id, DateTimeOffset? AppliedAt);
    private sealed record ApplicationRow(Guid Id, string Status, DateTimeOffset? AppliedAt, DateTimeOffset UpdatedAt,
        string? HistoryJson);
}

internal enum TrackingFailure
{
    Missing,
    Closed
}
