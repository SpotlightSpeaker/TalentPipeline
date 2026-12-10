using System.Data;
using Dapper;
using Microsoft.AspNetCore.DataProtection;

namespace TalentPipeline.MenteeProfiles;

internal interface ITemporaryResumeStorage
{
    Task StageAsync(Guid uploadId, byte[] content, IDbTransaction transaction, CancellationToken cancellationToken);
    Task<byte[]?> ReadAsync(Guid uploadId, IDbTransaction transaction, CancellationToken cancellationToken);
    Task DeleteAsync(Guid uploadId, IDbTransaction transaction, CancellationToken cancellationToken);
}

internal sealed class EncryptedSqlResumeStorage(IDataProtectionProvider protection) : ITemporaryResumeStorage
{
    private readonly IDataProtector protector = protection.CreateProtector("TalentPipeline.MenteeResumeUploads.v1");

    public Task StageAsync(Guid uploadId, byte[] content, IDbTransaction transaction, CancellationToken cancellationToken) =>
        transaction.Connection!.ExecuteAsync(new CommandDefinition("""
            INSERT dbo.MenteeResumeUploadPayloads (UploadId, Ciphertext) VALUES (@uploadId, @ciphertext);
            """, new { uploadId, ciphertext = protector.Protect(content) }, transaction, cancellationToken: cancellationToken));

    public async Task<byte[]?> ReadAsync(Guid uploadId, IDbTransaction transaction, CancellationToken cancellationToken)
    {
        var ciphertext = await transaction.Connection!.ExecuteScalarAsync<byte[]>(new CommandDefinition("""
            SELECT Ciphertext FROM dbo.MenteeResumeUploadPayloads WHERE UploadId = @uploadId;
            """, new { uploadId }, transaction, cancellationToken: cancellationToken));
        return ciphertext is null ? null : protector.Unprotect(ciphertext);
    }

    public Task DeleteAsync(Guid uploadId, IDbTransaction transaction, CancellationToken cancellationToken) =>
        transaction.Connection!.ExecuteAsync(new CommandDefinition("""
            DELETE dbo.MenteeResumeUploadPayloads WHERE UploadId = @uploadId;
            """, new { uploadId }, transaction, cancellationToken: cancellationToken));
}
