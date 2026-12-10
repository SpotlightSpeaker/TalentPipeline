using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;

namespace TalentPipeline.Identity;

// Reset tokens expire 30 minutes after issue on the application clock. They carry the security stamp, which a
// successful reset rotates, so each link works once.
public sealed class PasswordResetTokenProvider(IDataProtectionProvider protection, TimeProvider time)
    : IUserTwoFactorTokenProvider<PilotUser>
{
    public const string Name = "PilotPasswordReset";
    public static readonly TimeSpan Lifespan = TimeSpan.FromMinutes(30);

    private readonly IDataProtector protector = protection.CreateProtector("TalentPipeline.Identity.PasswordReset");

    public async Task<string> GenerateAsync(string purpose, UserManager<PilotUser> manager, PilotUser user)
    {
        var payload = string.Join('|', time.GetUtcNow().UtcTicks, user.Id, purpose,
            await manager.GetSecurityStampAsync(user));
        return WebEncoders.Base64UrlEncode(protector.Protect(Encoding.UTF8.GetBytes(payload)));
    }

    public async Task<bool> ValidateAsync(string purpose, string token, UserManager<PilotUser> manager, PilotUser user)
    {
        string[] parts;
        try
        {
            parts = Encoding.UTF8.GetString(protector.Unprotect(WebEncoders.Base64UrlDecode(token))).Split('|');
        }
        catch (Exception error) when (error is CryptographicException or FormatException)
        {
            return false;
        }

        return parts.Length == 4
            && long.TryParse(parts[0], out var issuedTicks)
            && time.GetUtcNow() < new DateTimeOffset(issuedTicks, TimeSpan.Zero) + Lifespan
            && parts[1] == user.Id.ToString()
            && parts[2] == purpose
            && parts[3] == await manager.GetSecurityStampAsync(user);
    }

    public Task<bool> CanGenerateTwoFactorTokenAsync(UserManager<PilotUser> manager, PilotUser user) =>
        Task.FromResult(false);
}
