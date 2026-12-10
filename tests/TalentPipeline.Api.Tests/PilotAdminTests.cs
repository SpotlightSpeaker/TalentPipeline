using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;

namespace TalentPipeline.Api.Tests;

public sealed partial class PilotAdminTests(PilotApplication application) : IClassFixture<PilotApplication>
{
    [Fact]
    public async Task Pilot_admin_must_change_the_handed_off_temporary_password_before_using_admin_workflows()
    {
        using var client = application.CreateSession();
        var temporaryPassword = ReadTemporaryPassword(application.AdminHandoffPath);

        using var login = await client.PostAsJsonAsync("/api/identity/login",
            new { login = "pilot-admin", password = temporaryPassword });
        login.EnsureSuccessStatusCode();
        var session = await login.Content.ReadFromJsonAsync<Session>();
        Assert.Equal("IbmProgramAdministrator", session?.Role);
        Assert.True(session?.MustChangePassword);
        Assert.Equal("/change-password", session?.DashboardRoute);

        using (var dashboard = await client.GetAsync("/api/dashboards/ibm-program-administrator"))
            Assert.Equal(HttpStatusCode.Forbidden, dashboard.StatusCode);
        using (var events = await client.GetAsync("/api/events/manage"))
            Assert.Equal(HttpStatusCode.Forbidden, events.StatusCode);

        const string newPassword = "Pilot!Owner-Changed2026";
        using var change = await client.PostAsJsonAsync("/api/identity/change-password",
            new { currentPassword = temporaryPassword, newPassword, confirmPassword = newPassword });
        change.EnsureSuccessStatusCode();
        var changed = await change.Content.ReadFromJsonAsync<Session>();
        Assert.False(changed?.MustChangePassword);
        Assert.Equal("/dashboard/ibm-program-administrator", changed?.DashboardRoute);

        using (var dashboard = await client.GetAsync("/api/dashboards/ibm-program-administrator"))
            Assert.Equal(HttpStatusCode.OK, dashboard.StatusCode);
        Assert.False(File.Exists(application.AdminHandoffPath));

        using var fresh = application.CreateSession();
        using (var old = await fresh.PostAsJsonAsync("/api/identity/login",
            new { login = "pilot-admin", password = temporaryPassword }))
            Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);
        using var again = await fresh.PostAsJsonAsync("/api/identity/login", new { login = "pilot-admin", password = newPassword });
        Assert.False((await again.Content.ReadFromJsonAsync<Session>())?.MustChangePassword);
    }

    [Fact]
    public async Task Password_change_requires_the_current_password_and_a_new_password_that_meets_the_rules()
    {
        using var client = application.CreateSession();
        var email = $"mentor-{Guid.NewGuid():N}@example.test";
        const string password = "Synthetic!Pilot2026";
        using (var registration = await client.PostAsJsonAsync("/api/identity/register",
            new { recoveryEmail = email, password, confirmPassword = password, role = "Mentor" }))
            registration.EnsureSuccessStatusCode();
        using (var login = await client.PostAsJsonAsync("/api/identity/login", new { login = email, password }))
            login.EnsureSuccessStatusCode();

        async Task<string[]> ChangeAsync(string currentPassword, string newPassword)
        {
            using var change = await client.PostAsJsonAsync("/api/identity/change-password",
                new { currentPassword, newPassword, confirmPassword = newPassword });
            Assert.Equal(HttpStatusCode.BadRequest, change.StatusCode);
            var problem = await change.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
            return [.. problem.GetProperty("errors").EnumerateObject().Select(error => error.Name)];
        }

        Assert.Contains("PasswordMismatch", await ChangeAsync("Wrong!Password2026", "Changed!Pilot2026"));
        Assert.Contains("PasswordTooShort", await ChangeAsync(password, "Short!1a"));
        Assert.Contains("PasswordRequiresNonAlphanumeric", await ChangeAsync(password, "NoSymbolsPilot2026"));
        Assert.Contains("NewPassword", await ChangeAsync(password, password));

        using var session = await client.GetAsync("/api/identity/session");
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
    }

    [Fact]
    public async Task Restarting_with_reissue_hands_off_a_new_temporary_password_and_requires_a_change_again()
    {
        await using var first = new PilotApplication();
        using (var client = first.CreateSession())
        {
            var temporary = ReadTemporaryPassword(first.AdminHandoffPath);
            const string owned = "Pilot!Owner-Changed2026";
            using var login = await client.PostAsJsonAsync("/api/identity/login", new { login = "pilot-admin", password = temporary });
            login.EnsureSuccessStatusCode();
            using var change = await client.PostAsJsonAsync("/api/identity/change-password",
                new { currentPassword = temporary, newPassword = owned, confirmPassword = owned });
            change.EnsureSuccessStatusCode();
        }

        await using var restarted = new PilotApplication(first.ConnectionString,
            new() { ["Pilot:AdminHandoff:ReissueOnStartup"] = "true" });
        using var session = restarted.CreateSession();
        var reissued = ReadTemporaryPassword(restarted.AdminHandoffPath);
        using var relogin = await session.PostAsJsonAsync("/api/identity/login", new { login = "pilot-admin", password = reissued });
        relogin.EnsureSuccessStatusCode();
        Assert.True((await relogin.Content.ReadFromJsonAsync<Session>())?.MustChangePassword);
    }

    [Fact]
    public async Task A_handoff_file_that_cannot_be_deleted_does_not_fail_the_password_change()
    {
        await using var locked = new PilotApplication();
        using var client = locked.CreateSession();
        var temporary = ReadTemporaryPassword(locked.AdminHandoffPath);
        using (var login = await client.PostAsJsonAsync("/api/identity/login", new { login = "pilot-admin", password = temporary }))
            login.EnsureSuccessStatusCode();

        const string owned = "Pilot!Owner-Changed2026";
        // Another process (an editor, a backup tool) has the file open.
        using (new FileStream(locked.AdminHandoffPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            using var change = await client.PostAsJsonAsync("/api/identity/change-password",
                new { currentPassword = temporary, newPassword = owned, confirmPassword = owned });
            Assert.Equal(HttpStatusCode.OK, change.StatusCode);
            Assert.False((await change.Content.ReadFromJsonAsync<Session>())?.MustChangePassword);
        }

        using var fresh = locked.CreateSession();
        using var again = await fresh.PostAsJsonAsync("/api/identity/login", new { login = "pilot-admin", password = owned });
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
    }

    internal static string ReadTemporaryPassword(string handoffPath) =>
        TemporaryPassword().Match(File.ReadAllText(handoffPath)).Groups[1].Value;

    [GeneratedRegex(@"Temporary password: (\S+)")]
    private static partial Regex TemporaryPassword();

    public sealed record Session(string Role, bool MustChangePassword, string DashboardRoute);
}
