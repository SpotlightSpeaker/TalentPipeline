using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.MenteeProfiles;

internal sealed class MenteeProfileStore(SqlConnectionFactory connections, ITemporaryResumeStorage uploads)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<MenteeProfileResponse> ReadAsync(MenteeProfileOwner owner, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var row = await connection.QuerySingleOrDefaultAsync<ProfileRow>(new CommandDefinition("""
            SELECT profile.Id, profile.ApprovedUploadId, profile.ApprovedAt, profile.ApprovedEvidence,
                   upload.Id AS UploadId, upload.Status, upload.FailureReason, upload.DraftEvidence, upload.DraftRevision
            FROM dbo.MenteeProfiles profile
            LEFT JOIN dbo.MenteeResumeUploads upload ON upload.Id = profile.LatestUploadId
            WHERE profile.UserId = @UserId AND profile.InstitutionId = @InstitutionId;
            """, owner, cancellationToken: cancellationToken));
        return row is null
            ? new(null, null, null)
            : new(row.Id,
                row.ApprovedUploadId is { } approvedId
                    ? new(approvedId, row.ApprovedAt!.Value, Deserialize(row.ApprovedEvidence!)) : null,
                row.UploadId is { } uploadId
                    ? new(uploadId, row.Status!, row.FailureReason, row.DraftRevision ?? 1,
                        row.DraftEvidence is { } draft ? Deserialize(draft) : null,
                        row.DraftEvidence is null ? null : ResumeRedaction.AvailableTerms) : null);
    }

    public async Task<Guid> CreateUploadAsync(MenteeProfileOwner owner, string format, byte[] content,
        CancellationToken cancellationToken)
    {
        var uploadId = Guid.NewGuid();
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var previousUploadId = await connection.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
            DECLARE @ProfileId uniqueidentifier, @PreviousUploadId uniqueidentifier;
            SELECT @ProfileId = Id, @PreviousUploadId = LatestUploadId
            FROM dbo.MenteeProfiles WITH (UPDLOCK, HOLDLOCK)
            WHERE UserId = @UserId AND InstitutionId = @InstitutionId;

            IF @ProfileId IS NULL
            BEGIN
                SET @ProfileId = NEWID();
                INSERT dbo.MenteeProfiles (Id, UserId, InstitutionId)
                VALUES (@ProfileId, @UserId, @InstitutionId);
            END;

            UPDATE dbo.MenteeResumeUploads
            SET Status = 'Superseded', ProcessedAt = SYSUTCDATETIME(), DraftEvidence = NULL
            WHERE Id = @PreviousUploadId AND Status IN ('Processing', 'ReadyForReview');

            INSERT dbo.MenteeResumeUploads (Id, ProfileId, FileFormat, Status)
            VALUES (@UploadId, @ProfileId, @format, 'Processing');

            UPDATE dbo.MenteeProfiles SET LatestUploadId = @UploadId WHERE Id = @ProfileId;
            SELECT @PreviousUploadId;
            """, new { owner.UserId, owner.InstitutionId, uploadId, format }, transaction,
            cancellationToken: cancellationToken));
        if (previousUploadId.HasValue)
            await uploads.DeleteAsync(previousUploadId.Value, transaction, cancellationToken);
        await uploads.StageAsync(uploadId, content, transaction, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return uploadId;
    }

    public async Task<bool> ReviseAsync(MenteeProfileOwner owner, Guid uploadId, int revision, MenteeProfessionalEvidence evidence,
        CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var updated = await connection.ExecuteAsync(new CommandDefinition("""
            DECLARE @LatestUploadId uniqueidentifier;
            SELECT @LatestUploadId = LatestUploadId
            FROM dbo.MenteeProfiles WITH (UPDLOCK)
            WHERE UserId = @UserId AND InstitutionId = @InstitutionId;

            UPDATE dbo.MenteeResumeUploads
            SET DraftEvidence = @Evidence, DraftRevision = DraftRevision + 1
            WHERE Id = @UploadId AND Id = @LatestUploadId AND Status = 'ReadyForReview' AND DraftRevision = @revision;
            """, new { owner.UserId, owner.InstitutionId, uploadId, revision, Evidence = JsonSerializer.Serialize(evidence, Json) },
            transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return updated == 1;
    }

    public async Task<bool> ApproveAsync(MenteeProfileOwner owner, Guid uploadId, int revision, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var approved = await connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
            DECLARE @ProfileId uniqueidentifier, @LatestUploadId uniqueidentifier, @ApprovedUploadId uniqueidentifier;
            SELECT @ProfileId = Id, @LatestUploadId = LatestUploadId, @ApprovedUploadId = ApprovedUploadId
            FROM dbo.MenteeProfiles WITH (UPDLOCK)
            WHERE UserId = @UserId AND InstitutionId = @InstitutionId;

            IF @ApprovedUploadId = @UploadId AND EXISTS (
                SELECT 1 FROM dbo.MenteeResumeUploads WHERE Id = @UploadId AND DraftRevision = @revision
            )
                SELECT CAST(1 AS bit);
            ELSE IF @LatestUploadId = @UploadId
            BEGIN
                DECLARE @Draft nvarchar(max);
                SELECT @Draft = DraftEvidence
                FROM dbo.MenteeResumeUploads WITH (UPDLOCK)
                WHERE Id = @UploadId AND Status = 'ReadyForReview' AND DraftRevision = @revision;
                IF @Draft IS NOT NULL
                BEGIN
                    UPDATE dbo.MenteeProfiles SET ApprovedUploadId = @UploadId, ApprovedEvidence = @Draft,
                        ApprovedAt = SYSUTCDATETIME() WHERE Id = @ProfileId;
                    UPDATE dbo.MenteeResumeUploads SET Status = 'Approved', DraftEvidence = NULL WHERE Id = @UploadId;
                END;
                SELECT CAST(IIF(@Draft IS NOT NULL, 1, 0) AS bit);
            END
            ELSE
                SELECT CAST(0 AS bit);
            """, new { owner.UserId, owner.InstitutionId, uploadId, revision }, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return approved;
    }

    public async Task<ResumeExtraction?> ProcessAsync(Guid uploadId, string engineVersion,
        Func<string, byte[], CancellationToken, Task<ResumeExtraction>> extract, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var format = await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
            SELECT FileFormat FROM dbo.MenteeResumeUploads WITH (UPDLOCK)
            WHERE Id = @UploadId AND Status = 'Processing';
            """, new { uploadId }, transaction, cancellationToken: cancellationToken));
        if (format is null)
            return null;

        byte[]? content = null;
        ResumeExtraction result;
        try
        {
            content = await uploads.ReadAsync(uploadId, transaction, cancellationToken);
            result = content is null ? new(null, "UnreadableResume") : await extract(format, content, cancellationToken);
        }
        catch (CryptographicException)
        {
            result = new(null, "UnreadableResume");
        }
        finally
        {
            if (content is not null)
                CryptographicOperations.ZeroMemory(content);
        }
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.MenteeResumeUploads SET Status = @Status, DraftEvidence = @Draft, FailureReason = @Failure,
                EngineVersion = @engineVersion, ProcessedAt = SYSUTCDATETIME() WHERE Id = @UploadId;
            """, new
        {
            uploadId, engineVersion,
            Status = result.Draft is null ? "NeedsReplacement" : "ReadyForReview",
            Draft = result.Draft is { } draft ? JsonSerializer.Serialize(draft, Json) : null,
            Failure = result.FailureReason
        }, transaction, cancellationToken: cancellationToken));
        await uploads.DeleteAsync(uploadId, transaction, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    /// <summary>
    /// Discards the pending unapproved draft upload for the given owner.
    /// Returns <see cref="DiscardDraftResult.Success"/> (204), <see cref="DiscardDraftResult.NoDraft"/> (404),
    /// or <see cref="DiscardDraftResult.NoApprovedProfile"/> (409).
    /// </summary>
    public async Task<DiscardDraftResult> DiscardDraftAsync(MenteeProfileOwner owner, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var result = await connection.ExecuteScalarAsync<string>(new CommandDefinition("""
            DECLARE @ProfileId uniqueidentifier, @LatestUploadId uniqueidentifier, @ApprovedUploadId uniqueidentifier;
            SELECT @ProfileId = Id, @LatestUploadId = LatestUploadId, @ApprovedUploadId = ApprovedUploadId
            FROM dbo.MenteeProfiles WITH (UPDLOCK)
            WHERE UserId = @UserId AND InstitutionId = @InstitutionId;

            IF @ProfileId IS NULL OR @LatestUploadId IS NULL OR @LatestUploadId = @ApprovedUploadId
                OR NOT EXISTS (SELECT 1 FROM dbo.MenteeResumeUploads WHERE Id = @LatestUploadId AND Status IN ('ReadyForReview', 'NeedsReplacement', 'Processing'))
                SELECT CASE
                    WHEN @ApprovedUploadId IS NULL THEN 'NoApprovedProfile'
                    ELSE 'NoDraft'
                END;
            ELSE
            BEGIN
                UPDATE dbo.MenteeResumeUploads
                SET Status = 'Superseded', ProcessedAt = SYSUTCDATETIME(), DraftEvidence = NULL
                WHERE Id = @LatestUploadId;

                UPDATE dbo.MenteeProfiles
                SET LatestUploadId = @ApprovedUploadId
                WHERE Id = @ProfileId;

                SELECT 'Success';
            END;
            """, new { owner.UserId, owner.InstitutionId }, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return result switch
        {
            "Success" => DiscardDraftResult.Success,
            "NoApprovedProfile" => DiscardDraftResult.NoApprovedProfile,
            _ => DiscardDraftResult.NoDraft,
        };
    }

    public async Task<Guid[]> FindInterruptedUploadsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        return (await connection.QueryAsync<Guid>(new CommandDefinition("""
            SELECT TOP (100) Id FROM dbo.MenteeResumeUploads WITH (READPAST, READCOMMITTEDLOCK)
            WHERE Status = 'Processing' AND SubmittedAt < DATEADD(minute, -1, SYSUTCDATETIME())
            ORDER BY SubmittedAt, Id;
            """, cancellationToken: cancellationToken))).ToArray();
    }

    private static MenteeProfessionalEvidence Deserialize(string json) =>
        JsonSerializer.Deserialize<MenteeProfessionalEvidence>(json, Json)!;

    private sealed class ProfileRow
    {
        public Guid Id { get; init; }
        public Guid? ApprovedUploadId { get; init; }
        public DateTimeOffset? ApprovedAt { get; init; }
        public string? ApprovedEvidence { get; init; }
        public Guid? UploadId { get; init; }
        public string? Status { get; init; }
        public string? FailureReason { get; init; }
        public string? DraftEvidence { get; init; }
        public int? DraftRevision { get; init; }
    }
}
