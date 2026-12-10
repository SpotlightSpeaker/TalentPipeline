using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using System.Net.Http.Json;
using System.Text.Json;

namespace TalentPipeline.Api.Tests;

public sealed class ProgramFeedbackContractTests
{
    [Theory]
    [InlineData("/api/feedback/program", "get", new[] { "200", "401", "403" })]
    [InlineData("/api/feedback/program/{invitationId}/response", "post", new[] { "200", "400", "404", "409" })]
    [InlineData("/api/feedback/program/results", "get", new[] { "200", "403" })]
    [InlineData("/api/feedback/program/flags", "get", new[] { "200", "403" })]
    [InlineData("/api/feedback/program/flags/{flagId}", "get", new[] { "200", "404" })]
    [InlineData("/api/feedback/program/flags/{flagId}/review", "post", new[] { "200", "404", "409" })]
    [InlineData("/api/feedback/program/summary", "post", new[] { "200", "409" })]
    public async Task Program_feedback_operations_are_published_with_their_outcomes(string path, string method,
        string[] statuses)
    {
        using var contract = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Contract"));
        using var client = contract.CreateClient();
        var paths = (await client.GetFromJsonAsync<JsonElement>("/openapi/v1.json")).GetProperty("paths");

        Assert.True(paths.TryGetProperty(path, out var operations), path);
        var responses = operations.GetProperty(method).GetProperty("responses");
        foreach (var status in statuses)
            Assert.True(responses.TryGetProperty(status, out _), $"{method} {path} {status}");
    }
}
