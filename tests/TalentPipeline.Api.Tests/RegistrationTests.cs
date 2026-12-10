using System.Net;
using System.Net.Http.Json;

namespace TalentPipeline.Api.Tests;

public sealed class RegistrationTests(PilotApplication application) : IClassFixture<PilotApplication>
{
    [Fact]
    public async Task Student_can_register_and_sign_in_with_username()
    {
        using var client = application.CreateSession();
        var email = $"student-{Guid.NewGuid():N}@example.test";
        const string password = "Synthetic!Pilot2026";
        var username = $"student-{Guid.NewGuid():N}";

        using var registration = await client.PostAsJsonAsync("/api/identity/register",
            new { username, recoveryEmail = email, password, confirmPassword = password, role = "Student" });
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/identity/session")).StatusCode);

        using var login = await client.PostAsJsonAsync("/api/identity/login", new { login = username, password });
        login.EnsureSuccessStatusCode();
        Assert.Contains(login.Headers.GetValues("Set-Cookie"), value =>
            value.Contains("talent-pilot-session=") && value.Contains("httponly", StringComparison.OrdinalIgnoreCase));

        var session = await client.GetFromJsonAsync<Session>("/api/identity/session");
        Assert.Equal("Student", session?.Role);
        Assert.Equal(Guid.Parse("79df10f3-9b06-42df-9eca-05ccb01bea8b"), session?.InstitutionId);
    }

    public sealed record Session(string Role, Guid InstitutionId);
}
