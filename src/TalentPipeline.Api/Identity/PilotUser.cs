using Microsoft.AspNetCore.Identity;

namespace TalentPipeline.Identity;

public sealed class PilotUser : IdentityUser<Guid>
{
    public Guid InstitutionId { get; init; }
    public string Role { get; init; } = "";
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";

    // Set for an issued temporary password; the account can only change its password until this clears.
    public bool MustChangePassword { get; set; }
}
