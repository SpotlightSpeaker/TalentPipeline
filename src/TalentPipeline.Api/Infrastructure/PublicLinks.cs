namespace TalentPipeline.Infrastructure;

/// <summary>
/// Links sent by email point at the configured public address (Pilot:PublicUrl), never at the Host header of the
/// request that caused them, so a caller cannot make the pilot mail out links to another site.
/// </summary>
public static class PublicLinks
{
    public static string To(IConfiguration configuration, string path) =>
        (configuration["Pilot:PublicUrl"] ?? "https://localhost:5180").TrimEnd('/') + path;
}
