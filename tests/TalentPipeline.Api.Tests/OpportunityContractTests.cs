using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace TalentPipeline.Api.Tests;

public sealed class OpportunityContractTests
{
    [Fact]
    public async Task Contract_exposes_program_publication_and_discovery()
    {
        using var application = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Contract"));
        using var client = application.CreateClient();
        using var contract = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));

        var paths = contract.RootElement.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/opportunities", out var opportunities));
        Assert.True(opportunities.TryGetProperty("get", out _));
        Assert.True(opportunities.TryGetProperty("post", out _));
        Assert.True(paths.GetProperty("/api/opportunities/{id}/close").TryGetProperty("post", out _));
    }

    [Fact]
    public async Task Contract_exposes_independent_shortlist_and_confirmation_actions()
    {
        using var application = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Contract"));
        using var client = application.CreateClient();
        using var contract = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));

        var paths = contract.RootElement.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/opportunities/tracker", out var tracker));
        Assert.True(tracker.TryGetProperty("get", out _));
        Assert.True(paths.GetProperty("/api/opportunities/{id}/shortlist").TryGetProperty("post", out _));
        Assert.True(paths.GetProperty("/api/opportunities/{id}/confirm-submission").TryGetProperty("post", out _));
    }

    [Fact]
    public async Task Contract_exposes_private_posting_review_and_save()
    {
        using var application = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Contract"));
        using var client = application.CreateClient();
        using var contract = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));

        var paths = contract.RootElement.GetProperty("paths");
        Assert.True(paths.GetProperty("/api/opportunities/private/draft").TryGetProperty("post", out _));
        Assert.True(paths.GetProperty("/api/opportunities/private").TryGetProperty("post", out _));
        var schemas = contract.RootElement.GetProperty("components").GetProperty("schemas");
        Assert.True(schemas.GetProperty("OpportunityPosting").GetProperty("properties").TryGetProperty("isExternal", out _));
        Assert.True(schemas.GetProperty("OpportunityError").GetProperty("properties")
            .TryGetProperty("existingOpportunityId", out _));
    }

    [Fact]
    public async Task Contract_exposes_the_match_factor_and_its_explanation()
    {
        using var application = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Contract"));
        using var client = application.CreateClient();
        using var contract = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));

        var paths = contract.RootElement.GetProperty("paths");
        Assert.True(paths.GetProperty("/api/opportunities/{id}/match-factor").TryGetProperty("get", out _));
        var schemas = contract.RootElement.GetProperty("components").GetProperty("schemas");
        Assert.True(schemas.GetProperty("MatchFactor").GetProperty("properties").TryGetProperty("percentage", out _));
        Assert.True(schemas.GetProperty("MatchFactorQualification").GetProperty("properties").TryGetProperty("outcome", out _));
    }
}
