using System.Net;
using System.Net.Http.Json;

namespace TalentPipeline.Api.Tests;

public sealed class DashboardAuthorizationTests(PilotApplication application) : IClassFixture<PilotApplication>
{
    private static readonly string[] Dashboards =
        ["student", "mentor", "ibm-program-administrator", "university-administrator"];

    [Theory]
    [InlineData("Student", "student")]
    [InlineData("Mentor", "mentor")]
    [InlineData("IbmProgramAdministrator", "ibm-program-administrator")]
    [InlineData("UniversityAdministrator", "university-administrator")]
    public async Task Only_the_registered_role_can_access_its_dashboard(string role, string dashboard)
    {
        using var client = application.CreateSession();
        var recoveryEmail = $"account-{Guid.NewGuid():N}@example.test";
        const string password = "Synthetic!Pilot2026";

        foreach (var route in Dashboards)
        {
            using var response = await client.GetAsync($"/api/dashboards/{route}");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        using var registration = await client.PostAsJsonAsync("/api/identity/register",
            new { recoveryEmail, password, confirmPassword = password, role, institutionId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);

        using var login = await client.PostAsJsonAsync("/api/identity/login",
            new { login = recoveryEmail.ToUpperInvariant(), password });
        login.EnsureSuccessStatusCode();
        var session = await login.Content.ReadFromJsonAsync<Session>();
        Assert.Equal($"/dashboard/{dashboard}", session?.DashboardRoute);
        Assert.Equal("Synthetic Pilot University", session?.InstitutionName);

        foreach (var route in Dashboards)
        {
            using var response = await client.GetAsync($"/api/dashboards/{route}");
            Assert.Equal(route == dashboard ? HttpStatusCode.OK : HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    public sealed record Session(string DashboardRoute, string InstitutionName);
}
