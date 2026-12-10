using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace TalentPipeline.Api.Tests;

public sealed class MenteeProfileOpenApiTests
{
    [Fact]
    public async Task Resume_upload_contract_describes_a_binary_multipart_file()
    {
        using var application = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Contract"));
        using var client = application.CreateClient();
        using var contract = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));

        var upload = contract.RootElement.GetProperty("paths").GetProperty("/api/mentee-profile/resumes")
            .GetProperty("post");
        var file = upload.GetProperty("requestBody").GetProperty("content").GetProperty("multipart/form-data")
            .GetProperty("schema").GetProperty("properties").GetProperty("file");
        Assert.Equal("binary", file.GetProperty("format").GetString());
        Assert.True(upload.GetProperty("responses").TryGetProperty("202", out _));
    }
}
