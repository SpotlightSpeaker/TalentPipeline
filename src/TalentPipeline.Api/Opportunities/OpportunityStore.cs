using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Opportunities;

public sealed partial class OpportunityStore(SqlConnectionFactory connections, TimeProvider clock)
{
    private const string PostingColumns = """
        o.Id, o.Title, o.Type, o.PostingUrl, o.BusinessUnit, o.Location, o.WorkMode, o.Term, o.Deadline,
        o.RequisitionId, o.Description, o.InterestTagsJson, o.Source, o.IsExternal, o.Status, o.Version, o.CreatedAt,
        (SELECT q.Label, q.Priority, q.NeedsReview, q.IsConfirmed
         FROM dbo.OpportunityQualifications q WHERE q.OpportunityId = o.Id
         ORDER BY CASE q.Priority WHEN 'required' THEN 0 ELSE 1 END, q.Label FOR JSON PATH) AS QualificationsJson
        """;
    private const string Visibility = """
        o.InstitutionId = @InstitutionId
        AND (o.Source = 'program' OR (@IsAdministrator = 0 AND o.Source = 'private' AND o.CreatedBy = @ParticipantId))
        """;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<OpportunityPosting[]> ListAsync(Guid institutionId, Guid participantId, bool isAdministrator,
        OpportunityBoardQuery query, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<PostingRow>(new CommandDefinition($"""
            SELECT {PostingColumns}
            FROM dbo.Opportunities o
            WHERE {Visibility}
              AND (@IsAdministrator = 1 OR o.Status = 'open')
              AND (@Search IS NULL
                   OR CHARINDEX(@Search, o.Title COLLATE Latin1_General_100_CI_AS_SC) > 0
                   OR CHARINDEX(@Search, o.Description COLLATE Latin1_General_100_CI_AS_SC) > 0
                   OR CHARINDEX(@Search, o.BusinessUnit COLLATE Latin1_General_100_CI_AS_SC) > 0
                   OR CHARINDEX(@Search, o.RequisitionId COLLATE Latin1_General_100_CI_AS_SC) > 0)
              AND (@Type IS NULL OR o.Type = @Type)
              AND (@Location IS NULL OR CHARINDEX(@Location, o.Location COLLATE Latin1_General_100_CI_AS_SC) > 0)
              AND (@WorkMode IS NULL OR o.WorkMode = @WorkMode)
              AND (@Term IS NULL OR CHARINDEX(@Term, o.Term COLLATE Latin1_General_100_CI_AS_SC) > 0)
              AND (@InterestTag IS NULL OR EXISTS (
                  SELECT 1 FROM OPENJSON(o.InterestTagsJson) AS tag
                  WHERE tag.[value] COLLATE Latin1_General_100_CI_AS_SC = @InterestTag))
              AND (@DeadlineBefore IS NULL OR o.Deadline <= CONVERT(date, @DeadlineBefore, 23))
            ORDER BY CASE WHEN @Sort = 'deadline' AND o.Deadline IS NULL THEN 1 ELSE 0 END,
                CASE WHEN @Sort = 'deadline' THEN o.Deadline END, o.CreatedAt DESC, o.Id;
            """, new
        {
            InstitutionId = institutionId, ParticipantId = participantId, IsAdministrator = isAdministrator,
            Search = TrimOptional(query.Search), Type = TrimOptional(query.Type), Location = TrimOptional(query.Location),
            WorkMode = TrimOptional(query.WorkMode), Term = TrimOptional(query.Term), InterestTag = TrimOptional(query.InterestTag),
            DeadlineBefore = DateParameter(query.DeadlineBefore), Sort = query.Sort
        }, cancellationToken: cancellationToken));
        return rows.Select(row => row.ToPosting()).ToArray();
    }

    public async Task<OpportunityPosting?> GetAsync(Guid id, Guid institutionId, Guid participantId, bool isAdministrator,
        CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        return await GetAsync(connection, null, id, institutionId, participantId, isAdministrator, cancellationToken);
    }

    public async Task<OpportunityPosting?> SaveProgramPostingAsync(Guid? id, Guid institutionId, Guid actorId,
        PublishOpportunityRequest request, Uri url, CancellationToken cancellationToken)
    {
        var postingId = id ?? Guid.NewGuid();
        var fields = new
        {
            Id = postingId, InstitutionId = institutionId, CreatedBy = actorId,
            Title = request.Title.Trim(), request.Type, PostingUrl = url.AbsoluteUri,
            BusinessUnit = request.BusinessUnit?.Trim() ?? "", Location = request.Location?.Trim() ?? "",
            WorkMode = TrimOptional(request.WorkMode), Term = request.Term?.Trim() ?? "",
            Deadline = DateParameter(request.Deadline), RequisitionId = TrimOptional(request.RequisitionId),
            Description = request.Description?.Trim() ?? "",
            InterestTagsJson = JsonSerializer.Serialize(OpportunityRules.InterestTags(request), Json),
            NormalizedUrlHash = OpportunityRules.NormalizeUrlHash(url)
        };

        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var savePosting = id.HasValue
            ? """
                UPDATE dbo.Opportunities SET Title = @Title, Type = @Type, PostingUrl = @PostingUrl,
                    NormalizedUrlHash = @NormalizedUrlHash, BusinessUnit = @BusinessUnit, Location = @Location,
                    WorkMode = @WorkMode, Term = @Term, Deadline = CONVERT(date, @Deadline, 23),
                    RequisitionId = @RequisitionId, Description = @Description, InterestTagsJson = @InterestTagsJson,
                    Version = Version + 1, UpdatedAt = SYSUTCDATETIME()
                WHERE Id = @Id AND InstitutionId = @InstitutionId AND Source = 'program' AND Status = 'open';
                """
            : """
                INSERT dbo.Opportunities (Id, InstitutionId, CreatedBy, Source, Status, Title, Type,
                    PostingUrl, NormalizedUrlHash, BusinessUnit, Location, WorkMode, Term, Deadline,
                    RequisitionId, Description, InterestTagsJson)
                VALUES (@Id, @InstitutionId, @CreatedBy, 'program', 'open', @Title, @Type,
                    @PostingUrl, @NormalizedUrlHash, @BusinessUnit, @Location, @WorkMode, @Term,
                    CONVERT(date, @Deadline, 23), @RequisitionId, @Description, @InterestTagsJson);
                """;
        try
        {
            if (await connection.ExecuteAsync(new CommandDefinition(savePosting, fields, transaction,
                    cancellationToken: cancellationToken)) == 0)
            {
                // Closed postings are archived: report them as read-only rather than missing.
                if (id.HasValue && await connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
                        SELECT CAST(COUNT(*) AS bit) FROM dbo.Opportunities
                        WHERE Id = @Id AND InstitutionId = @InstitutionId AND Source = 'program' AND Status = 'closed';
                        """, fields, transaction, cancellationToken: cancellationToken)))
                    throw new ClosedOpportunityException();
                return null;
            }
        }
        catch (SqlException error) when (error.Number is 2601 or 2627)
        {
            throw new DuplicateOpportunityException();
        }

        if (id.HasValue)
            await connection.ExecuteAsync(new CommandDefinition(
                "DELETE dbo.OpportunityQualifications WHERE OpportunityId = @Id;", new { Id = postingId }, transaction,
                cancellationToken: cancellationToken));
        await InsertQualificationsAsync(connection, transaction, postingId, OpportunityRules.ConfirmedQualifications(request),
            cancellationToken);
        await RecordAdministrativeChangeAsync(connection, transaction, actorId,
            id.HasValue ? "Opportunity.Edit" : "Opportunity.Publish", cancellationToken);

        var posting = await GetAsync(connection, transaction, postingId, institutionId, actorId, true, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return posting;
    }

    public async Task<bool> CloseAsync(Guid id, Guid institutionId, Guid actorId, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var scope = new { Id = id, InstitutionId = institutionId };
        var updated = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.Opportunities SET Status = 'closed', UpdatedAt = SYSUTCDATETIME()
            WHERE Id = @Id AND InstitutionId = @InstitutionId AND Source = 'program' AND Status = 'open';
            """, scope, transaction, cancellationToken: cancellationToken));
        if (updated != 0)
            await RecordAdministrativeChangeAsync(connection, transaction, actorId, "Opportunity.Close", cancellationToken);
        var exists = updated != 0 || await connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT CONVERT(bit, CASE WHEN EXISTS (
                SELECT 1 FROM dbo.Opportunities WHERE Id = @Id AND InstitutionId = @InstitutionId AND Source = 'program'
            ) THEN 1 ELSE 0 END);
            """, scope, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return exists;
    }

    private static async Task<OpportunityPosting?> GetAsync(DbConnection connection, DbTransaction? transaction, Guid id,
        Guid institutionId, Guid participantId, bool isAdministrator, CancellationToken cancellationToken)
    {
        var row = await connection.QuerySingleOrDefaultAsync<PostingRow>(new CommandDefinition($"""
            SELECT {PostingColumns} FROM dbo.Opportunities o WHERE o.Id = @Id AND {Visibility};
            """, new { Id = id, InstitutionId = institutionId, ParticipantId = participantId, IsAdministrator = isAdministrator },
            transaction, cancellationToken: cancellationToken));
        return row?.ToPosting();
    }

    private static async Task InsertQualificationsAsync(DbConnection connection, DbTransaction transaction, Guid postingId,
        IEnumerable<OpportunityQualification> qualifications, CancellationToken cancellationToken)
    {
        foreach (var skill in qualifications)
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT dbo.OpportunityQualifications (OpportunityId, Label, Priority, NeedsReview, IsConfirmed)
                VALUES (@OpportunityId, @Label, @Priority, @NeedsReview, @IsConfirmed);
                """, new { OpportunityId = postingId, skill.Label, skill.Priority, skill.NeedsReview, skill.IsConfirmed },
                transaction, cancellationToken: cancellationToken));
    }

    private static Task<int> RecordAdministrativeChangeAsync(DbConnection connection, DbTransaction transaction, Guid actorId,
        string action, CancellationToken cancellationToken) => connection.ExecuteAsync(new CommandDefinition("""
            INSERT dbo.IdentityAudit (UserId, Action, Outcome) VALUES (@ActorId, @Action, 'Succeeded');
            """, new { ActorId = actorId, Action = action }, transaction, cancellationToken: cancellationToken));

    private static string? TrimOptional(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    private static string? DateParameter(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private sealed record PostingRow(Guid Id, string Title, string Type, string PostingUrl, string BusinessUnit,
        string Location, string? WorkMode, string Term, DateTime? Deadline, string? RequisitionId, string Description,
        string InterestTagsJson, string Source, bool IsExternal, string Status, long Version, DateTimeOffset CreatedAt, string? QualificationsJson)
    {
        public OpportunityPosting ToPosting() => new(Id, Title, Type, PostingUrl, BusinessUnit, Location, WorkMode, Term,
            Deadline is { } deadline ? DateOnly.FromDateTime(deadline) : null, RequisitionId, Description,
            JsonSerializer.Deserialize<string[]>(InterestTagsJson, Json) ?? [],
            QualificationsJson is null ? [] : JsonSerializer.Deserialize<OpportunityQualification[]>(QualificationsJson, Json) ?? [],
            Source, IsExternal, Status, Version, CreatedAt);
    }
}

public sealed class DuplicateOpportunityException(Guid? existingId = null) : Exception
{
    public Guid? ExistingId { get; } = existingId;
}

public sealed class ClosedOpportunityException : Exception;
