using System.Data;
using Dapper;
using Microsoft.AspNetCore.DataProtection;

namespace TalentPipeline.Referrals;

/// <summary>
/// Retained referral resumes. Separate from the temporary resume-extraction uploads: these files are shared with a
/// mentor and kept until the mentee removes them or the retention period ends.
/// </summary>
public interface IReferralAttachmentStorage
{
    Task StoreAsync(Guid requestId, byte[] content, IDbTransaction transaction, CancellationToken cancellationToken);
    Task<byte[]?> ReadAsync(Guid requestId, IDbTransaction transaction, CancellationToken cancellationToken);

    /// <summary>Deletes the file if it is still stored. Deleting an already deleted file does nothing.</summary>
    Task DeleteAsync(Guid requestId, IDbTransaction transaction, CancellationToken cancellationToken);
}

internal sealed class EncryptedSqlReferralAttachmentStorage(IDataProtectionProvider protection) : IReferralAttachmentStorage
{
    private readonly IDataProtector protector = protection.CreateProtector("TalentPipeline.ReferralAttachments.v1");

    public Task StoreAsync(Guid requestId, byte[] content, IDbTransaction transaction, CancellationToken cancellationToken) =>
        transaction.Connection!.ExecuteAsync(new CommandDefinition("""
            INSERT dbo.ReferralAttachmentPayloads (RequestId, Ciphertext) VALUES (@requestId, @ciphertext);
            """, new { requestId, ciphertext = protector.Protect(content) }, transaction, cancellationToken: cancellationToken));

    public async Task<byte[]?> ReadAsync(Guid requestId, IDbTransaction transaction, CancellationToken cancellationToken)
    {
        var ciphertext = await transaction.Connection!.ExecuteScalarAsync<byte[]>(new CommandDefinition("""
            SELECT Ciphertext FROM dbo.ReferralAttachmentPayloads WHERE RequestId = @requestId;
            """, new { requestId }, transaction, cancellationToken: cancellationToken));
        return ciphertext is null ? null : protector.Unprotect(ciphertext);
    }

    public Task DeleteAsync(Guid requestId, IDbTransaction transaction, CancellationToken cancellationToken) =>
        transaction.Connection!.ExecuteAsync(new CommandDefinition("""
            DELETE dbo.ReferralAttachmentPayloads WHERE RequestId = @requestId;
            """, new { requestId }, transaction, cancellationToken: cancellationToken));
}
