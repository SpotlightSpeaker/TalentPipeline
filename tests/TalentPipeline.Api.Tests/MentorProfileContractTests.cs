using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace TalentPipeline.Api.Tests;

public sealed class MentorProfileContractTests
{
    [Fact]
    public async Task Contract_exposes_profile_edits_and_the_candidate_pool()
    {
        using var application = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Contract"));
        using var client = application.CreateClient();
        using var contract = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));

        var paths = contract.RootElement.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/mentor-profile", out var mentorProfile));
        Assert.True(mentorProfile.TryGetProperty("get", out _));
        Assert.True(mentorProfile.TryGetProperty("put", out _));
        Assert.True(paths.TryGetProperty("/api/mentor-profiles/available", out var candidates));
        Assert.True(candidates.TryGetProperty("get", out _));
    }
}
