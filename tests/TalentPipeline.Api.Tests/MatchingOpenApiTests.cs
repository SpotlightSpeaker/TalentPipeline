using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace TalentPipeline.Api.Tests;

public sealed class MatchingOpenApiTests
{
    [Fact]
    public async Task Contract_exposes_match_requests_and_admin_ranking_refresh()
    {
        using var application = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Contract"));
        using var client = application.CreateClient();
        using var contract = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));

        var paths = contract.RootElement.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/matching/request", out var request));
        Assert.True(request.TryGetProperty("get", out _));
        Assert.True(request.TryGetProperty("post", out _));
        Assert.True(paths.GetProperty("/api/matching/requests").TryGetProperty("get", out _));
        var ranking = paths.GetProperty("/api/matching/requests/{requestId}/ranking");
        Assert.True(ranking.TryGetProperty("get", out _));
        Assert.True(ranking.TryGetProperty("post", out _));
        Assert.True(paths.GetProperty("/api/matching/requests/{requestId}/assignment").TryGetProperty("post", out _));
        Assert.True(paths.GetProperty("/api/matching/requests/{requestId}/leave-unmatched").TryGetProperty("post", out _));
    }
}
