using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using System.Net.Http.Json;
using System.Text.Json;

namespace TalentPipeline.Api.Tests;

public sealed class EventAttendanceContractTests
{
    [Fact]
    public async Task Event_staff_can_find_the_roster_and_record_manual_attendance_through_the_public_contract()
    {
        using var contract = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Contract"));
        using var client = contract.CreateClient();
        var paths = (await client.GetFromJsonAsync<JsonElement>("/openapi/v1.json")).GetProperty("paths");

        Assert.True(paths.TryGetProperty("/api/events/manage/{id}/attendance", out var roster));
        Assert.True(roster.TryGetProperty("get", out _));
        Assert.True(paths.TryGetProperty("/api/events/manage/{id}/attendance/manual", out var manual));
        Assert.True(manual.TryGetProperty("post", out _));
    }

    [Fact]
    public async Task Attendees_can_get_a_check_in_pass_and_staff_can_scan_it_through_the_public_contract()
    {
        using var contract = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Contract"));
        using var client = contract.CreateClient();
        var paths = (await client.GetFromJsonAsync<JsonElement>("/openapi/v1.json")).GetProperty("paths");

        Assert.True(paths.TryGetProperty("/api/events/{id}/registrations/me/check-in-pass", out var pass));
        Assert.True(pass.TryGetProperty("get", out _));
        Assert.True(paths.TryGetProperty("/api/events/manage/{id}/attendance/scan", out var scan));
        Assert.True(scan.TryGetProperty("post", out _));
    }
}
