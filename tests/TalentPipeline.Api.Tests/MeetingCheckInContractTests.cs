using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using System.Net.Http.Json;
using System.Text.Json;

namespace TalentPipeline.Api.Tests;

public sealed class MeetingCheckInContractTests
{
    [Fact]
    public async Task Participants_report_meetings_and_mentees_answer_check_ins_through_the_public_contract()
    {
        using var contract = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Contract"));
        using var client = contract.CreateClient();
        var paths = (await client.GetFromJsonAsync<JsonElement>("/openapi/v1.json")).GetProperty("paths");

        Assert.True(paths.GetProperty("/api/mentorship/matches").TryGetProperty("get", out _));
        var report = paths.GetProperty("/api/mentorship/matches/{assignmentId}/meetings").GetProperty("post")
            .GetProperty("responses");
        Assert.True(report.TryGetProperty("404", out _));
        Assert.True(report.TryGetProperty("400", out _));
        Assert.True(paths.GetProperty("/api/feedback/meetings").TryGetProperty("get", out _));
        var submit = paths.GetProperty("/api/feedback/meetings/{invitationId}/response").GetProperty("post")
            .GetProperty("responses");
        Assert.True(submit.TryGetProperty("404", out _));
        Assert.True(submit.TryGetProperty("409", out _));
    }
}
