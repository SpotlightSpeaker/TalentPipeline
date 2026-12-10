using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace TalentPipeline.Api.Tests;

public sealed class RecoveryApplication : PilotApplication
{
    internal TestClock Clock { get; } = new();

    // The clock drives reset-link expiry only; sign-in sessions keep real time so they do not expire mid-test.
    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<TimeProvider>(Clock);
        services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme,
            options => options.TimeProvider = TimeProvider.System);
        services.PostConfigure<SecurityStampValidatorOptions>(options => options.TimeProvider = TimeProvider.System);
    }

    internal sealed class TestClock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}

public sealed partial class PasswordRecoveryTests(RecoveryApplication application) : IClassFixture<RecoveryApplication>
{
    private const string Password = "Synthetic!Pilot2026";
    private const string NewPassword = "Recovered!Pilot2026";

    [Fact]
    public async Task Username_user_recovers_access_through_a_single_use_link_sent_to_the_recovery_email()
    {
        using var client = application.CreateSession();
        var (username, email) = await RegisterAsync(client);

        using (var request = await client.PostAsJsonAsync("/api/identity/password-recovery", new { login = username }))
            Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);
        var link = ReadResetLink(Assert.Single(await application.Mailbox.WaitForAsync(email)));
        Assert.Equal("/reset-password", link.AbsolutePath);

        using (var reset = await ResetAsync(client, link, NewPassword))
            Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        using (var reused = await ResetAsync(client, link, "Another!Pilot2026"))
            Assert.Equal(HttpStatusCode.BadRequest, reused.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(client, username, Password)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(client, username, NewPassword)).StatusCode);
    }

    [Fact]
    public async Task Unknown_accounts_get_the_same_answer_and_no_mail()
    {
        using var client = application.CreateSession();
        var email = $"nobody-{Guid.NewGuid():N}@example.test";
        var unknownBefore = await CountUnknownRecoveryRequestsAsync();

        using var request = await client.PostAsJsonAsync("/api/identity/password-recovery", new { login = email });

        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (await CountUnknownRecoveryRequestsAsync() == unknownBefore)
            await Task.Delay(100, timeout.Token);
        Assert.Empty(application.Mailbox.To(email));
    }

    // Token generation and mail delivery run after the response, so the answer takes the same path, and about the
    // same time, whether or not the account exists.
    [Fact]
    public async Task The_recovery_answer_does_not_wait_for_the_reset_email()
    {
        using var client = application.CreateSession();
        var (username, email) = await RegisterAsync(client);
        var release = application.Mailbox.Hold();
        try
        {
            using var answered = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var request = await client.PostAsJsonAsync("/api/identity/password-recovery", new { login = username },
                answered.Token);
            Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);
            Assert.Empty(application.Mailbox.To(email));
        }
        finally
        {
            release();
        }

        Assert.Single(await application.Mailbox.WaitForAsync(email));
    }

    // The link points at the configured public address, never at the Host header a caller sent.
    [Fact]
    public async Task Reset_links_use_the_public_address_whatever_host_the_request_names()
    {
        using var client = application.CreateSession();
        var (_, email) = await RegisterAsync(client);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/identity/password-recovery")
        {
            Content = JsonContent.Create(new { login = email })
        };
        // AllowedHosts admits only localhost names, but any port passes.
        request.Headers.Host = "127.0.0.1:4444";

        using (var response = await client.SendAsync(request))
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        var link = ReadResetLink(Assert.Single(await application.Mailbox.WaitForAsync(email)));
        Assert.Equal("https://localhost:5180/reset-password", link.GetLeftPart(UriPartial.Path));
    }

    [Fact]
    public async Task Reset_links_expire_after_30_minutes()
    {
        using var client = application.CreateSession();
        var (_, email) = await RegisterAsync(client);
        var link = await RequestLinkAsync(client, email);

        application.Clock.Now = DateTimeOffset.UtcNow.AddMinutes(31);
        try
        {
            using var reset = await ResetAsync(client, link, NewPassword);
            Assert.Equal(HttpStatusCode.BadRequest, reset.StatusCode);
        }
        finally
        {
            application.Clock.Now = DateTimeOffset.UtcNow;
        }

        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(client, email, Password)).StatusCode);
    }

    [Fact]
    public async Task Reset_applies_the_password_rules_and_keeps_the_link_usable_after_a_rejected_password()
    {
        using var client = application.CreateSession();
        var (_, email) = await RegisterAsync(client);
        var link = await RequestLinkAsync(client, email);

        using (var weak = await ResetAsync(client, link, "short"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
            var errors = (await weak.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
            Assert.True(errors.TryGetProperty("PasswordTooShort", out _));
        }

        using var reset = await ResetAsync(client, link, NewPassword);
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
    }

    [Fact]
    public async Task Recovery_ends_existing_sessions_but_a_sign_in_lockout_still_applies_with_each_step_audited()
    {
        using var signedIn = application.CreateSession();
        var (username, email) = await RegisterAsync(signedIn);
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(signedIn, username, Password)).StatusCode);

        using var attacker = application.CreateSession();
        for (var attempt = 0; attempt < 5; attempt++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(attacker, username, "Wrong!Password2026")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(attacker, username, Password)).StatusCode);

        var link = await RequestLinkAsync(attacker, email);
        var userId = Guid.Parse(HttpUtility.ParseQueryString(link.Query)["user"]!);
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
            while (!(await ReadAuditAsync(userId)).Contains("PasswordRecoveryRequested:Sent"))
                await Task.Delay(100, timeout.Token);
        using (var reset = await ResetAsync(attacker, link, NewPassword))
            Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);

        // The reset ends existing sessions, but whoever holds the new password still waits out the lockout.
        Assert.Equal(HttpStatusCode.Unauthorized, (await signedIn.GetAsync("/api/identity/session")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(attacker, username, NewPassword)).StatusCode);

        Assert.Equal(
        [
            "SignIn:Succeeded", "SignIn:Failed", "SignIn:Failed", "SignIn:Failed", "SignIn:Failed", "SignIn:LockedOut",
            "SignIn:LockedOut", "PasswordRecoveryRequested:Sent", "PasswordReset:Succeeded", "SignIn:LockedOut"
        ], await ReadAuditAsync(userId));
    }

    private async Task<int> CountUnknownRecoveryRequestsAsync()
    {
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(application.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM dbo.IdentityAudit WHERE UserId IS NULL "
            + "AND Action = 'PasswordRecoveryRequested' AND Outcome = 'UnknownAccount'";
        return (int)(await command.ExecuteScalarAsync())!;
    }

    private async Task<string[]> ReadAuditAsync(Guid userId)
    {
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(application.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Action + ':' + Outcome FROM dbo.IdentityAudit WHERE UserId = @userId ORDER BY Id";
        command.Parameters.AddWithValue("@userId", userId);
        var entries = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            entries.Add(reader.GetString(0));
        return [.. entries];
    }

    private static async Task<(string Username, string Email)> RegisterAsync(HttpClient client)
    {
        var username = $"recover-{Guid.NewGuid():N}";
        var email = $"{username}@example.test";
        using var registration = await client.PostAsJsonAsync("/api/identity/register",
            new { username, recoveryEmail = email, password = Password, confirmPassword = Password, role = "Mentor" });
        registration.EnsureSuccessStatusCode();
        return (username, email);
    }

    private async Task<Uri> RequestLinkAsync(HttpClient client, string login)
    {
        using var request = await client.PostAsJsonAsync("/api/identity/password-recovery", new { login });
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);
        return ReadResetLink((await application.Mailbox.WaitForAsync(login)).Last());
    }

    private static Task<HttpResponseMessage> SignInAsync(HttpClient client, string login, string password) =>
        client.PostAsJsonAsync("/api/identity/login", new { login, password });

    private static Task<HttpResponseMessage> ResetAsync(HttpClient client, Uri link, string newPassword)
    {
        var query = HttpUtility.ParseQueryString(link.Query);
        return client.PostAsJsonAsync("/api/identity/password-reset", new
        {
            userId = query["user"], token = query["token"], newPassword, confirmPassword = newPassword
        });
    }

    private static Uri ReadResetLink(TalentPipeline.Notifications.PilotMail mail) =>
        new(ResetLink().Match(mail.Body).Value);

    [GeneratedRegex(@"https://\S+/reset-password\?\S+")]
    private static partial Regex ResetLink();
}
