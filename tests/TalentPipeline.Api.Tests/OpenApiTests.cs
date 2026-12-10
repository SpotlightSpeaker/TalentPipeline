using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace TalentPipeline.Api.Tests;

public sealed class OpenApiTests
{
    [Fact]
    public async Task Contract_exposes_registration()
    {
        using var application = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Contract"));
        using var client = application.CreateClient();
        var json = await client.GetStringAsync("/openapi/v1.json");
        using var contract = JsonDocument.Parse(json);

        Assert.True(contract.RootElement.GetProperty("paths")
            .TryGetProperty("/api/identity/register", out var registration));
        Assert.True(registration.TryGetProperty("post", out _));

        if (Environment.GetEnvironmentVariable("TALENT_CONTRACT_OUTPUT") is { } output)
            await File.WriteAllTextAsync(output, json);
    }
}
