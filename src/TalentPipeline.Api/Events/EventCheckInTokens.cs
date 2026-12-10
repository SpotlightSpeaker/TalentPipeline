using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;

namespace TalentPipeline.Events;

internal sealed class EventCheckInTokens(IDataProtectionProvider dataProtection)
{
    private readonly IDataProtector protector = dataProtection.CreateProtector("TalentPipeline.EventCheckIn.v1");

    internal string Issue(Guid registrationId) =>
        WebEncoders.Base64UrlEncode(protector.Protect(registrationId.ToByteArray()));

    internal bool TryRead(string token, out Guid registrationId)
    {
        registrationId = Guid.Empty;
        try
        {
            var payload = protector.Unprotect(WebEncoders.Base64UrlDecode(token));
            if (payload.Length != 16)
                return false;

            registrationId = new Guid(payload);
            return true;
        }
        catch (Exception error) when (error is FormatException or CryptographicException)
        {
            return false;
        }
    }
}
