using System.Security.Claims;

namespace TalentPipeline.Infrastructure;

public static class PilotPrincipal
{
    /// <summary>The signed-in pilot account's ID, from its name-identifier claim.</summary>
    public static Guid UserId(this ClaimsPrincipal principal) =>
        Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!);
}
