using System.Data.Common;
using Dapper;

namespace TalentPipeline.Opportunities;

public sealed partial class OpportunityStore
{
    public const int PrivatePostingLimit = 3;

    public async Task<bool> HasPrivatePostingRoomAsync(Guid institutionId, Guid ownerId, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        return await CountPrivatePostingsAsync(connection, null, institutionId, ownerId, cancellationToken) < PrivatePostingLimit;
    }

    /// <summary>Finds a posting the mentee can already see that has the same link (or requisition ID).</summary>
    public async Task<Guid?> FindPrivateDuplicateAsync(Guid institutionId, Guid ownerId, Uri url, string? requisitionId,
        bool isExternal, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        return await FindPrivateDuplicateAsync(connection, null, institutionId, ownerId, url, requisitionId, isExternal,
            cancellationToken);
    }

    /// <summary>Saves a mentee's own posting with the qualifications they confirmed. Only the owner can see it.</summary>
    public async Task<OpportunityPosting> SavePrivatePostingAsync(Guid institutionId, Guid ownerId,
        SavePrivatePostingRequest request, Uri url, bool isExternal, CancellationToken cancellationToken)
    {
        var postingId = Guid.NewGuid();
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Serialize one owner's saves so simultaneous requests cannot exceed the limit.
        await connection.ExecuteAsync(new CommandDefinition("""
            DECLARE @lockResult int;
            EXEC @lockResult = sys.sp_getapplock @Resource = @Resource, @LockMode = 'Exclusive',
                @LockOwner = 'Transaction', @LockTimeout = 10000;
            IF @lockResult < 0 THROW 51000, 'Unable to lock the mentee''s private postings.', 1;
            """, new { Resource = "TalentPipeline.PrivatePostings." + ownerId.ToString("N") }, transaction,
            cancellationToken: cancellationToken));
        if (await CountPrivatePostingsAsync(connection, transaction, institutionId, ownerId, cancellationToken)
            >= PrivatePostingLimit)
            throw new PrivatePostingLimitException();
        if (await FindPrivateDuplicateAsync(connection, transaction, institutionId, ownerId, url, request.RequisitionId,
                isExternal, cancellationToken) is { } existing)
            throw new DuplicateOpportunityException(existing);

        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT dbo.Opportunities (Id, InstitutionId, CreatedBy, Source, IsExternal, Status, Title, Type,
                PostingUrl, NormalizedUrlHash, BusinessUnit, Location, WorkMode, Term, Deadline,
                RequisitionId, Description, InterestTagsJson)
            VALUES (@Id, @InstitutionId, @CreatedBy, 'private', @IsExternal, 'open', @Title, @Type,
                @PostingUrl, @NormalizedUrlHash, @BusinessUnit, @Location, @WorkMode, @Term,
                CONVERT(date, @Deadline, 23), @RequisitionId, @Description, '[]');
            """, new
        {
            Id = postingId, InstitutionId = institutionId, CreatedBy = ownerId, IsExternal = isExternal,
            Title = request.Title.Trim(), request.Type, PostingUrl = url.AbsoluteUri,
            NormalizedUrlHash = OpportunityRules.NormalizeUrlHash(url),
            BusinessUnit = request.BusinessUnit?.Trim() ?? "", Location = request.Location?.Trim() ?? "",
            WorkMode = TrimOptional(request.WorkMode), Term = request.Term?.Trim() ?? "",
            Deadline = DateParameter(request.Deadline), RequisitionId = TrimOptional(request.RequisitionId),
            Description = request.Description.Trim()
        }, transaction, cancellationToken: cancellationToken));
        await InsertQualificationsAsync(connection, transaction, postingId,
            OpportunityRules.ConfirmedQualifications(OpportunityRules.AsPostingFields(request)), cancellationToken);

        var posting = (await GetAsync(connection, transaction, postingId, institutionId, ownerId, false, cancellationToken))!;
        await transaction.CommitAsync(cancellationToken);
        return posting;
    }

    // Requisition IDs are compared with program postings only for links on the program's own careers domains,
    // because another employer's requisition numbers can coincide with the program's.
    private static Task<Guid?> FindPrivateDuplicateAsync(DbConnection connection, DbTransaction? transaction,
        Guid institutionId, Guid ownerId, Uri url, string? requisitionId, bool isExternal,
        CancellationToken cancellationToken) =>
        connection.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
            SELECT TOP (1) Id FROM dbo.Opportunities
            WHERE InstitutionId = @InstitutionId
              AND (Source = 'program' OR CreatedBy = @OwnerId)
              AND (NormalizedUrlHash = @NormalizedUrlHash
                   OR (@RequisitionId IS NOT NULL AND RequisitionId = @RequisitionId
                       AND (Source = 'private' OR @IsExternal = 0)))
            ORDER BY CASE Source WHEN 'program' THEN 0 ELSE 1 END, CreatedAt;
            """, new
        {
            InstitutionId = institutionId, OwnerId = ownerId, NormalizedUrlHash = OpportunityRules.NormalizeUrlHash(url),
            RequisitionId = TrimOptional(requisitionId), IsExternal = isExternal
        }, transaction, cancellationToken: cancellationToken));

    private static Task<int> CountPrivatePostingsAsync(DbConnection connection, DbTransaction? transaction,
        Guid institutionId, Guid ownerId, CancellationToken cancellationToken) =>
        connection.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT COUNT(*) FROM dbo.Opportunities
            WHERE InstitutionId = @InstitutionId AND CreatedBy = @OwnerId AND Source = 'private';
            """, new { InstitutionId = institutionId, OwnerId = ownerId }, transaction, cancellationToken: cancellationToken));
}

public sealed class PrivatePostingLimitException : Exception;
