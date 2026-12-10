using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hangfire;
using Hangfire.Storage;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using TalentPipeline.Analytics;

namespace TalentPipeline.Api.Tests;

public sealed class ParticipationAnalyticsTests
{
    private const string ReportPath = "/api/analytics/participation";

    [Theory]
    [InlineData("Student", HttpStatusCode.Forbidden)]
    [InlineData("Mentor", HttpStatusCode.Forbidden)]
    [InlineData("UniversityAdministrator", HttpStatusCode.OK)]
    [InlineData("IbmProgramAdministrator", HttpStatusCode.OK)]
    public async Task Only_administrators_can_open_the_participation_report(string role, HttpStatusCode expected)
    {
        await using var application = new PilotApplication();
        using var anonymous = application.CreateSession();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(ReportPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync(ReportPath + "/refresh", null)).StatusCode);

        using var caller = await SignInAsync(application, role);
        Assert.Equal(expected, (await caller.GetAsync(ReportPath)).StatusCode);
        Assert.Equal(expected, (await caller.GetAsync(ReportPath + "/export")).StatusCode);
        Assert.Equal(expected, (await caller.PostAsync(ReportPath + "/refresh", null)).StatusCode);
    }

    [Fact]
    public async Task A_refresh_captures_participation_and_the_report_holds_it_until_the_next_refresh()
    {
        await using var application = new PilotApplication();
        using var admin = await SignInAsync(application, "UniversityAdministrator");
        var empty = await admin.GetFromJsonAsync<JsonElement>(ReportPath);
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("refreshedAt").ValueKind);
        Assert.Equal("Synthetic Pilot University", empty.GetProperty("scope").GetString());

        await RegisterAsync(application, "Student", 6);
        await RegisterAsync(application, "Mentor", 5);
        var report = await ReadSuccessAsync(await admin.PostAsync(ReportPath + "/refresh", null));
        Assert.NotEqual(JsonValueKind.Null, report.GetProperty("refreshedAt").ValueKind);
        Assert.Equal("Manual", report.GetProperty("refreshTrigger").GetString());
        Assert.Equal(11, Metric(report, "registeredParticipants"));

        await RegisterAsync(application, "Student", 1);
        var held = await admin.GetFromJsonAsync<JsonElement>(ReportPath);
        Assert.Equal(11, Metric(held, "registeredParticipants"));
        Assert.Equal(report.GetProperty("refreshedAt").GetDateTimeOffset(), held.GetProperty("refreshedAt").GetDateTimeOffset());

        using var programAdmin = await SignInAsync(application, "IbmProgramAdministrator");
        var refreshed = await ReadSuccessAsync(await programAdmin.PostAsync(ReportPath + "/refresh", null));
        Assert.Equal(12, Metric(refreshed, "registeredParticipants"));
        Assert.Equal(12, Metric(await admin.GetFromJsonAsync<JsonElement>(ReportPath), "registeredParticipants"));
    }

    [Fact]
    public async Task Counts_from_every_source_module_below_five_are_suppressed()
    {
        await using var application = new PilotApplication();
        var clock = new TestClock();
        await using var host = UseClock(application, clock);
        using var admin = await SignInAsync(host, "UniversityAdministrator");
        var students = await RegisterAsync(host, "Student", 7);
        var mentors = await RegisterAsync(host, "Mentor", 5);
        var startsAt = clock.Now.AddHours(2);
        var eventId = await PublishEventAsync(admin, startsAt);
        var registrations = new List<Guid>();
        foreach (var attendee in students.Take(6).Concat(mentors.Take(2)))
            registrations.Add(await RegisterForEventAsync(attendee, eventId));
        clock.Now = startsAt.AddHours(2);
        foreach (var registrationId in registrations.Take(3))
            await ReadSuccessAsync(await admin.PostAsJsonAsync($"/api/events/manage/{eventId}/attendance/manual",
                new { registrationId }));

        var report = await ReadSuccessAsync(await admin.PostAsync(ReportPath + "/refresh", null));
        Assert.Equal(clock.Now, report.GetProperty("refreshedAt").GetDateTimeOffset());
        Assert.Equal(12, Metric(report, "registeredParticipants"));
        Assert.Equal(8, Metric(report, "eventRegistrations"));
        Assert.Null(Metric(report, "eventAttendance"));
        Assert.Equal(0, Metric(report, "approvedMenteeProfiles"));
        Assert.Equal(0, Metric(report, "matchRequests"));
        Assert.Equal(0, Metric(report, "confirmedApplications"));
        var attendance = report.GetProperty("metrics").EnumerateArray()
            .Single(metric => metric.GetProperty("key").GetString() == "eventAttendance").GetProperty("count");
        Assert.Equal(JsonValueKind.Null, attendance.GetProperty("value").ValueKind);
    }

    [Fact]
    public async Task Filters_narrow_the_figures_without_revealing_a_small_group_by_difference()
    {
        await using var application = new PilotApplication();
        var clock = new TestClock();
        await using var host = UseClock(application, clock);
        using var admin = await SignInAsync(host, "IbmProgramAdministrator");
        var students = await RegisterAsync(host, "Student", 7);
        var mentors = await RegisterAsync(host, "Mentor", 5);
        var eventId = await PublishEventAsync(admin, clock.Now.AddHours(2));
        foreach (var attendee in students.Take(6).Concat(mentors.Take(2)))
            await RegisterForEventAsync(attendee, eventId);
        await ReadSuccessAsync(await admin.PostAsync(ReportPath + "/refresh", null));
        var today = DateOnly.FromDateTime(clock.Now.UtcDateTime).ToString("yyyy-MM-dd");
        var thisMonday = WeekStart(DateOnly.FromDateTime(clock.Now.UtcDateTime)).ToString("yyyy-MM-dd");
        var nextMonday = WeekStart(DateOnly.FromDateTime(clock.Now.UtcDateTime)).AddDays(7).ToString("yyyy-MM-dd");

        var studentsOnly = await admin.GetFromJsonAsync<JsonElement>(ReportPath + "?role=Student");
        Assert.Equal("Student", studentsOnly.GetProperty("filter").GetProperty("role").GetString());
        Assert.Equal(7, Metric(studentsOnly, "registeredParticipants"));
        // Six students registered for the event, but the eight-person total would reveal the two mentors.
        Assert.Null(Metric(studentsOnly, "eventRegistrations"));
        var mentorsOnly = await admin.GetFromJsonAsync<JsonElement>(ReportPath + "?role=Mentor");
        Assert.Equal(5, Metric(mentorsOnly, "registeredParticipants"));
        Assert.Null(Metric(mentorsOnly, "eventRegistrations"));

        var sameDay = await admin.GetFromJsonAsync<JsonElement>($"{ReportPath}?from={today}&to={today}");
        Assert.Equal(12, Metric(sameDay, "registeredParticipants"));
        Assert.Equal(thisMonday, sameDay.GetProperty("filter").GetProperty("from").GetString());
        Assert.Equal(0, Metric(await admin.GetFromJsonAsync<JsonElement>($"{ReportPath}?from={nextMonday}"),
            "registeredParticipants"));

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync(ReportPath + "?role=IbmProgramAdministrator")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync($"{ReportPath}?from={nextMonday}&to={today}")).StatusCode);
    }

    [Fact]
    public async Task Date_filters_cover_whole_weeks_so_ranges_a_day_apart_cannot_isolate_one_day()
    {
        await using var application = new PilotApplication();
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        await ReadSuccessAsync(await admin.PostAsync(ReportPath + "/refresh", null));

        // Wednesday to Thursday widens to Monday through Sunday; a range starting Thursday gives the same week.
        var wednesday = await admin.GetFromJsonAsync<JsonElement>($"{ReportPath}?from=2026-03-04&to=2026-03-05");
        var thursday = await admin.GetFromJsonAsync<JsonElement>($"{ReportPath}?from=2026-03-05&to=2026-03-05");
        foreach (var report in new[] { wednesday, thursday })
        {
            Assert.Equal("2026-03-02", report.GetProperty("filter").GetProperty("from").GetString());
            Assert.Equal("2026-03-08", report.GetProperty("filter").GetProperty("to").GetString());
        }
        Assert.Equal(wednesday.GetProperty("metrics").GetRawText(), thursday.GetProperty("metrics").GetRawText());

        using var export = await admin.GetAsync($"{ReportPath}/export?from=2026-03-05&to=2026-03-05");
        export.EnsureSuccessStatusCode();
        Assert.Contains("2026-03-02", await export.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Weekly_trends_and_event_drilldowns_withhold_a_second_cell_when_one_could_be_derived_from_the_total()
    {
        await using var application = new PilotApplication();
        var clock = new TestClock { Now = new DateTimeOffset(2026, 3, 4, 15, 0, 0, TimeSpan.Zero) };
        await using var host = UseClock(application, clock);
        using var admin = await SignInAsync(host, "UniversityAdministrator");
        var participants = (await RegisterAsync(host, "Student", 7)).Concat(await RegisterAsync(host, "Mentor", 2)).ToList();
        var startsAt = clock.Now.AddDays(20);
        var first = await PublishEventAsync(admin, startsAt);
        var second = await PublishEventAsync(admin, startsAt);
        var third = await PublishEventAsync(admin, startsAt);
        foreach (var participant in participants.Take(7))
            await RegisterForEventAsync(participant, first);
        clock.Now = clock.Now.AddDays(7);
        foreach (var participant in participants.Take(6))
            await RegisterForEventAsync(participant, second);
        clock.Now = clock.Now.AddDays(7);
        foreach (var participant in participants.Take(3))
            await RegisterForEventAsync(participant, third);

        var report = await ReadSuccessAsync(await admin.PostAsync(ReportPath + "/refresh", null));
        Assert.Equal(16, Metric(report, "eventRegistrations"));
        var trend = report.GetProperty("trends").EnumerateArray()
            .Single(item => item.GetProperty("key").GetString() == "eventRegistrations").GetProperty("points")
            .EnumerateArray().ToArray();
        Assert.Equal(["2026-03-02", "2026-03-09", "2026-03-16"],
            trend.Select(point => point.GetProperty("weekStart").GetString()));
        Assert.Equal([7, null, null], trend.Select(point => CountValue(point.GetProperty("count"))));

        var events = report.GetProperty("events").EnumerateArray()
            .ToDictionary(item => item.GetProperty("eventId").GetGuid());
        Assert.Equal(7, CountValue(events[first].GetProperty("registrations")));
        Assert.Null(CountValue(events[second].GetProperty("registrations")));
        Assert.Null(CountValue(events[third].GetProperty("registrations")));
        Assert.Equal(0, CountValue(events[first].GetProperty("attendance")));
    }

    [Fact]
    public async Task The_export_shows_the_dashboard_figures_with_the_same_suppression()
    {
        await using var application = new PilotApplication();
        using var admin = await SignInAsync(application, "UniversityAdministrator");
        var students = await RegisterAsync(application, "Student", 6);
        await RegisterAsync(application, "Mentor", 2);
        var eventId = await PublishEventAsync(admin, DateTimeOffset.UtcNow.AddDays(3), "=HYPERLINK(\"x\")");
        foreach (var student in students.Take(3))
            await RegisterForEventAsync(student, eventId);
        await ReadSuccessAsync(await admin.PostAsync(ReportPath + "/refresh", null));

        var report = await admin.GetFromJsonAsync<JsonElement>(ReportPath + "?role=Student");
        using var export = await admin.GetAsync(ReportPath + "/export?role=Student");
        export.EnsureSuccessStatusCode();
        Assert.Equal("text/csv", export.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", export.Content.Headers.ContentDisposition?.DispositionType);
        var rows = (await export.Content.ReadAsStringAsync()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(',')).ToArray();
        Assert.Equal(["Section", "Key", "Label", "Period", "Value"], rows[0]);
        Assert.Contains(rows, row => row is ["filter", "role", _, _, "Student"]);

        foreach (var metric in report.GetProperty("metrics").EnumerateArray())
        {
            var key = metric.GetProperty("key").GetString();
            var expected = CountValue(metric.GetProperty("count"))?.ToString() ?? "<5";
            Assert.Contains(rows, row => row[0] == "metric" && row[1] == key && row[4] == expected);
        }

        // Six students against eight participants: the two mentors left out make the student count a small group.
        Assert.Contains(rows, row => row is ["metric", "registeredParticipants", _, _, "<5"]);
        var eventRow = Assert.Single(rows, row => row[0] == "event-registrations" && row[1] == eventId.ToString());
        Assert.Equal("<5", eventRow[4]);
        Assert.StartsWith("\"'=HYPERLINK", eventRow[2]);
        // Every count is withheld, zero, or at least five. Rating averages are not counts.
        Assert.All(rows.Skip(1).Where(row => row[0] is not ("filter" or "report" or "rating-average")), row =>
            Assert.True(row[4] == "<5" || int.Parse(row[4]) is 0 or >= 5, string.Join(',', row)));
    }

    [Fact]
    public async Task A_daily_job_refreshes_the_report_and_retries_and_overlapping_refreshes_agree()
    {
        await using var application = new PilotApplication();
        using var admin = await SignInAsync(application, "UniversityAdministrator");
        await RegisterAsync(application, "Student", 5);
        await RegisterAsync(application, "Mentor", 5);

        using (var connection = application.Services.GetRequiredService<JobStorage>().GetConnection())
        {
            var job = Assert.Single(connection.GetRecurringJobs(), item => item.Id == "participation-analytics-daily");
            Assert.Equal(Cron.Daily(), job.Cron);
        }

        foreach (var attempt in Enumerable.Range(0, 2))
        {
            using var scope = application.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ParticipationRefreshJob>().RunScheduledAsync(CancellationToken.None);
        }

        var scheduled = await admin.GetFromJsonAsync<JsonElement>(ReportPath);
        Assert.Equal("Scheduled", scheduled.GetProperty("refreshTrigger").GetString());
        Assert.Equal(10, Metric(scheduled, "registeredParticipants"));

        var overlapping = await Task.WhenAll(Enumerable.Range(0, 3)
            .Select(_ => admin.PostAsync(ReportPath + "/refresh", null)).Select(async response => await ReadSuccessAsync(await response)));
        Assert.All(overlapping, report => Assert.Equal(10, Metric(report, "registeredParticipants")));
        Assert.Equal("Manual", (await admin.GetFromJsonAsync<JsonElement>(ReportPath)).GetProperty("refreshTrigger").GetString());
    }

    internal static int? Metric(JsonElement report, string key)
    {
        var count = report.GetProperty("metrics").EnumerateArray()
            .Single(metric => metric.GetProperty("key").GetString() == key).GetProperty("count");
        return CountValue(count);
    }

    internal static int? CountValue(JsonElement count) =>
        count.GetProperty("suppressed").GetBoolean() ? null : count.GetProperty("value").GetInt32();

    internal static async Task<List<HttpClient>> RegisterAsync(WebApplicationFactory<Program> host, string role, int count)
    {
        var clients = new List<HttpClient>();
        for (var index = 0; index < count; index++)
            clients.Add(await SignInAsync(host, role));
        return clients;
    }

    internal static async Task<HttpClient> SignInAsync(WebApplicationFactory<Program> host, string role)
    {
        var client = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        var name = "analytics-" + Guid.NewGuid().ToString("N");
        const string password = "Synthetic!Pilot2026";
        using var registration = await client.PostAsJsonAsync("/api/identity/register", new
        {
            username = name, recoveryEmail = name + "@example.test", password, confirmPassword = password, role
        });
        registration.EnsureSuccessStatusCode();
        using var login = await client.PostAsJsonAsync("/api/identity/login", new { login = name, password });
        login.EnsureSuccessStatusCode();
        return client;
    }

    internal static DateOnly WeekStart(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    // The test clock drives event rules and refresh times; sign-in sessions keep real time.
    internal static WebApplicationFactory<Program> UseClock(WebApplicationFactory<Program> application, TestClock clock) =>
        application.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme,
                options => options.TimeProvider = TimeProvider.System);
        }));

    internal static async Task<Guid> PublishEventAsync(HttpClient staff, DateTimeOffset startsAt, string? title = null)
    {
        var created = await ReadSuccessAsync(await staff.PostAsJsonAsync("/api/events/manage", new
        {
            title = title ?? "Analytics event " + Guid.NewGuid().ToString("N")[..8], description = "Synthetic pilot event.",
            format = "Virtual", startsAt, endsAt = startsAt.AddHours(1)
        }));
        var id = created.GetProperty("id").GetGuid();
        using var publish = await staff.PostAsync($"/api/events/manage/{id}/publish", null);
        publish.EnsureSuccessStatusCode();
        return id;
    }

    internal static async Task<Guid> RegisterForEventAsync(HttpClient attendee, Guid eventId)
    {
        using var register = await attendee.PostAsync($"/api/events/{eventId}/registrations", null);
        register.EnsureSuccessStatusCode();
        var events = (await attendee.GetFromJsonAsync<JsonElement[]>("/api/events"))!;
        return events.Single(item => item.GetProperty("id").GetGuid() == eventId).GetProperty("registrationId").GetGuid();
    }

    internal sealed class TestClock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    internal static async Task<JsonElement> ReadSuccessAsync(HttpResponseMessage response)
    {
        using (response)
        {
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
    }
}
