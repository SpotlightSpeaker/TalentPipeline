using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace TalentPipeline.Api.Tests;

public sealed class EventAttendanceTests(PilotApplication application) : IClassFixture<PilotApplication>
{
    [Fact]
    public async Task A_staff_scan_accepts_only_the_registered_event_in_its_window_and_records_one_check_in()
    {
        var clock = new TestClock();
        using var host = UseClock(clock);
        using var staff = await SignInAsync(host, "UniversityAdministrator");
        using var attendee = await SignInAsync(host, "Student");
        using var other = await SignInAsync(host, "Mentor");
        var startsAt = clock.GetUtcNow().AddHours(2);
        var id = await PublishAsync(staff, startsAt, "InPerson");
        var otherId = await PublishAsync(staff, startsAt, "InPerson");
        var registrationId = await RegisterAsync(attendee, id);
        var passPath = $"/api/events/{id}/registrations/me/check-in-pass";
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(passPath)).StatusCode);
        var token = (await attendee.GetFromJsonAsync<JsonElement>(passPath)).GetProperty("token").GetString()!;
        Assert.DoesNotContain(registrationId.ToString("N"), token, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.Forbidden, (await ScanAsync(attendee, id, token)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await ScanAsync(staff, id, token)).StatusCode);

        clock.Now = startsAt.AddMinutes(-5);
        Assert.Equal(HttpStatusCode.Conflict, (await ScanAsync(staff, otherId, token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ScanAsync(staff, id, "X" + token[1..])).StatusCode);
        var scans = await Task.WhenAll(ScanAsync(staff, id, token), ScanAsync(staff, id, token));
        var results = await Task.WhenAll(scans.Select(ReadSuccessAsync));
        Assert.Single(results, item => !item.GetProperty("alreadyRecorded").GetBoolean());
        Assert.Single(results, item => item.GetProperty("alreadyRecorded").GetBoolean());
        Assert.All(results, item =>
        {
            Assert.Equal(registrationId, item.GetProperty("registrationId").GetGuid());
            Assert.Equal(clock.Now, item.GetProperty("recordedAt").GetDateTimeOffset());
        });

        var recorded = await ReadSuccessAsync(await RecordManualAsync(staff, id, registrationId));
        Assert.True(recorded.GetProperty("alreadyRecorded").GetBoolean());
        Assert.Equal(clock.Now, recorded.GetProperty("recordedAt").GetDateTimeOffset());

        clock.Now = startsAt.AddHours(2);
        Assert.Equal(HttpStatusCode.Conflict, (await ScanAsync(staff, id, token)).StatusCode);
    }

    [Theory]
    [InlineData("InPerson")]
    [InlineData("Virtual")]
    public async Task Staff_can_record_registered_attendance_manually_without_exposing_recovery_email(string modality)
    {
        var clock = new TestClock();
        using var host = UseClock(clock);
        using var staff = await SignInAsync(host, "IbmProgramAdministrator");
        using var attendee = await SignInAsync(host, "Mentor", emailOnly: true);
        var startsAt = clock.GetUtcNow().AddHours(2);
        var id = await PublishAsync(staff, startsAt, modality);
        var registrationId = await RegisterAsync(attendee, id);
        var rosterPath = $"/api/events/manage/{id}/attendance";

        Assert.Equal(HttpStatusCode.Forbidden, (await attendee.GetAsync(rosterPath)).StatusCode);
        var roster = await staff.GetFromJsonAsync<JsonElement>(rosterPath);
        var participant = Assert.Single(roster.GetProperty("attendees").EnumerateArray());
        Assert.Equal(registrationId, participant.GetProperty("registrationId").GetGuid());
        Assert.Equal(modality, participant.GetProperty("modality").GetString());
        Assert.True(!participant.TryGetProperty("username", out var username) || username.ValueKind == JsonValueKind.Null);
        if (modality == "Virtual")
        {
            Assert.Equal(HttpStatusCode.NotFound,
                (await attendee.GetAsync($"/api/events/{id}/registrations/me/check-in-pass")).StatusCode);
            clock.Now = startsAt.AddHours(2);
        }
        else
        {
            clock.Now = startsAt;
        }

        var result = await ReadSuccessAsync(await RecordManualAsync(staff, id, registrationId));
        Assert.Equal(modality, result.GetProperty("modality").GetString());
        Assert.False(result.GetProperty("alreadyRecorded").GetBoolean());
        roster = await staff.GetFromJsonAsync<JsonElement>(rosterPath);
        participant = Assert.Single(roster.GetProperty("attendees").EnumerateArray());
        Assert.Equal(clock.Now, participant.GetProperty("recordedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task A_check_in_code_from_a_cancelled_registration_is_rejected()
    {
        var clock = new TestClock();
        using var host = UseClock(clock);
        using var staff = await SignInAsync(host, "UniversityAdministrator");
        using var attendee = await SignInAsync(host, "Student");
        var startsAt = clock.GetUtcNow().AddHours(2);
        var id = await PublishAsync(staff, startsAt, "InPerson");
        await RegisterAsync(attendee, id);
        var token = (await attendee.GetFromJsonAsync<JsonElement>($"/api/events/{id}/registrations/me/check-in-pass"))
            .GetProperty("token").GetString()!;
        clock.Now = startsAt.AddMinutes(-20);
        using (var withdraw = await attendee.DeleteAsync($"/api/events/{id}/registrations/me"))
            withdraw.EnsureSuccessStatusCode();

        clock.Now = startsAt;
        Assert.Equal(HttpStatusCode.Conflict, (await ScanAsync(staff, id, token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await attendee.GetAsync($"/api/events/{id}/registrations/me/check-in-pass")).StatusCode);
    }

    [Fact]
    public async Task Manual_in_person_attendance_outside_the_check_in_window_is_rejected()
    {
        var clock = new TestClock();
        using var host = UseClock(clock);
        using var staff = await SignInAsync(host, "UniversityAdministrator");
        using var attendee = await SignInAsync(host, "Student");
        var startsAt = clock.GetUtcNow().AddHours(2);
        var id = await PublishAsync(staff, startsAt, "InPerson");
        var registrationId = await RegisterAsync(attendee, id);

        clock.Now = startsAt.AddMinutes(-31);
        Assert.Equal(HttpStatusCode.Conflict, (await RecordManualAsync(staff, id, registrationId)).StatusCode);
        clock.Now = startsAt.AddHours(1).AddMinutes(1);
        Assert.Equal(HttpStatusCode.Conflict, (await RecordManualAsync(staff, id, registrationId)).StatusCode);
        var roster = await staff.GetFromJsonAsync<JsonElement>($"/api/events/manage/{id}/attendance");
        var participant = Assert.Single(roster.GetProperty("attendees").EnumerateArray());
        Assert.True(!participant.TryGetProperty("recordedAt", out var recordedAt) || recordedAt.ValueKind == JsonValueKind.Null);
    }

    [Fact]
    public async Task Virtual_attendance_closes_a_day_after_the_event_ends()
    {
        var clock = new TestClock();
        using var host = UseClock(clock);
        using var staff = await SignInAsync(host, "IbmProgramAdministrator");
        using var attendee = await SignInAsync(host, "Student");
        var startsAt = clock.GetUtcNow().AddHours(2);
        var id = await PublishAsync(staff, startsAt, "Virtual");
        var registrationId = await RegisterAsync(attendee, id);
        var endsAt = startsAt.AddHours(1);

        var roster = await staff.GetFromJsonAsync<JsonElement>($"/api/events/manage/{id}/attendance");
        Assert.Equal(endsAt.AddHours(24), roster.GetProperty("closesAt").GetDateTimeOffset());
        clock.Now = endsAt.AddHours(24).AddMinutes(1);
        Assert.Equal(HttpStatusCode.Conflict, (await RecordManualAsync(staff, id, registrationId)).StatusCode);
    }

    [Fact]
    public async Task The_event_format_can_change_when_every_registration_was_cancelled()
    {
        var clock = new TestClock();
        using var host = UseClock(clock);
        using var staff = await SignInAsync(host, "UniversityAdministrator");
        using var attendee = await SignInAsync(host, "Student");
        var startsAt = clock.GetUtcNow().AddHours(2);
        var id = await PublishAsync(staff, startsAt, "InPerson");
        await RegisterAsync(attendee, id);
        var details = new
        {
            title = "Pilot event", description = "Attendance is recorded by event staff.", format = "Virtual", startsAt,
            endsAt = startsAt.AddHours(1)
        };
        Assert.Equal(HttpStatusCode.Conflict, (await staff.PutAsJsonAsync($"/api/events/manage/{id}", details)).StatusCode);

        using (var withdraw = await attendee.DeleteAsync($"/api/events/{id}/registrations/me"))
            withdraw.EnsureSuccessStatusCode();
        using var edit = await staff.PutAsJsonAsync($"/api/events/manage/{id}", details);
        edit.EnsureSuccessStatusCode();
        var updated = await staff.GetFromJsonAsync<JsonElement>($"/api/events/manage/{id}");
        Assert.Equal("Virtual", updated.GetProperty("format").GetString());
    }

    // The test clock drives event rules only; sign-in sessions keep real time so they do not expire mid-test.
    private WebApplicationFactory<Program> UseClock(TestClock clock) =>
        application.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme,
                options => options.TimeProvider = TimeProvider.System);
        }));

    private static async Task<HttpClient> SignInAsync(WebApplicationFactory<Program> host, string role, bool emailOnly = false)
    {
        var client = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        var name = "attendee-" + Guid.NewGuid().ToString("N");
        var recoveryEmail = name + "@example.test";
        const string password = "Synthetic!Pilot2026";
        using var registration = await client.PostAsJsonAsync("/api/identity/register", new
        {
            username = emailOnly ? null : name, recoveryEmail, password, confirmPassword = password, role
        });
        registration.EnsureSuccessStatusCode();
        using var login = await client.PostAsJsonAsync("/api/identity/login", new
        {
            login = emailOnly ? recoveryEmail : name, password
        });
        login.EnsureSuccessStatusCode();
        return client;
    }

    private static async Task<Guid> PublishAsync(HttpClient staff, DateTimeOffset startsAt, string format)
    {
        var result = await ReadSuccessAsync(await staff.PostAsJsonAsync("/api/events/manage", new
        {
            title = "Pilot event", description = "Attendance is recorded by event staff.", format, startsAt,
            endsAt = startsAt.AddHours(1)
        }));
        var id = result.GetProperty("id").GetGuid();
        using var publish = await staff.PostAsync($"/api/events/manage/{id}/publish", null);
        publish.EnsureSuccessStatusCode();
        return id;
    }

    private static async Task<Guid> RegisterAsync(HttpClient attendee, Guid id)
    {
        using var register = await attendee.PostAsync($"/api/events/{id}/registrations", null);
        register.EnsureSuccessStatusCode();
        var events = (await attendee.GetFromJsonAsync<JsonElement[]>("/api/events"))!;
        return events.Single(item => item.GetProperty("id").GetGuid() == id).GetProperty("registrationId").GetGuid();
    }

    private static Task<HttpResponseMessage> ScanAsync(HttpClient staff, Guid id, string token) =>
        staff.PostAsJsonAsync($"/api/events/manage/{id}/attendance/scan", new { token });

    private static Task<HttpResponseMessage> RecordManualAsync(HttpClient staff, Guid id, Guid registrationId) =>
        staff.PostAsJsonAsync($"/api/events/manage/{id}/attendance/manual", new { registrationId });

    private static async Task<JsonElement> ReadSuccessAsync(HttpResponseMessage response)
    {
        using (response)
        {
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
    }

    private sealed class TestClock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
