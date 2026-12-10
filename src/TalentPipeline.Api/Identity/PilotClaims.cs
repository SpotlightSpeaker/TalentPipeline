using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace TalentPipeline.Identity;

public static class PilotClaims
{
    public const string Institution = "pilot_institution";
    public const string PasswordChangeRequired = "pilot_password_change_required";

    // Signed in to the pilot institution with no pending password change: the default for pilot workflows.
    public const string Policy = "PilotInstitution";

    // Signed in to the pilot institution, possibly still holding a temporary password.
    public const string SignedInPolicy = "PilotSignedIn";
}

public sealed class PilotClaimsPrincipalFactory(UserManager<PilotUser> users, IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<PilotUser>(users, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(PilotUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        identity.AddClaim(new Claim(Options.ClaimsIdentity.RoleClaimType, user.Role));
        identity.AddClaim(new Claim(PilotClaims.Institution, user.InstitutionId.ToString()));
        if (user.MustChangePassword)
            identity.AddClaim(new Claim(PilotClaims.PasswordChangeRequired, "true"));
        return identity;
    }
}
