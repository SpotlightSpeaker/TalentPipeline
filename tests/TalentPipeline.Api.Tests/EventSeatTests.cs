using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace TalentPipeline.Api.Tests;

public sealed class EventSeatTests(PilotApplication application) : IClassFixture<PilotApplication>
{
    [Fact]
    public async Task Hybrid_attendees_fill_and_wait_for_the_format_they_choose()
    {
        using var administrator = await SignInAsync("UniversityAdministrator");
        using var first = await SignInAsync("Student");
        using var second = await SignInAsync("Mentor");
        using var online = await SignInAsync("Student");
        var id = await PublishEventAsync(administrator, "Hybrid", inPersonCapacity: 1, virtualCapacity: 1);

        Assert.Equal(("Registered", "InPerson", (int?)null), await RegisterAsync(first, id, "InPerson"));
        Assert.Equal(("Waitlisted", "InPerson", (int?)1), await RegisterAsync(second, id, "InPerson"));
        Assert.Equal(("Registered", "Virtual", (int?)null), await RegisterAsync(online, id, "Virtual"));

        var waiting = (await EventsAsync(second)).Single(item => IsEvent(item, id));
        Assert.Equal("Waitlisted", waiting.GetProperty("registrationStatus").GetString());
        Assert.Equal("InPerson", waiting.GetProperty("attendanceFormat").GetString());
        Assert.Equal(1, waiting.GetProperty("waitlistPosition").GetInt32());
        Assert.Equal(0, waiting.GetProperty("inPersonSeatsLeft").GetInt32());
        Assert.Equal(0, waiting.GetProperty("virtualSeatsLeft").GetInt32());
        Assert.Equal(new[] { "EventWaitlisted" }, await NotificationKindsAsync(second, id));
    }

    [Fact]
    public async Task Hybrid_registration_requires_an_attendance_format()
    {
        using var administrator = await SignInAsync("IbmProgramAdministrator");
        using var student = await SignInAsync("Student");
        var id = await PublishEventAsync(administrator, "Hybrid", inPersonCapacity: 5, virtualCapacity: null);

        using var response = await student.PostAsync($"/api/events/{id}/registrations", null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null((await EventsAsync(student)).Single(item => IsEvent(item, id)).GetProperty("registrationStatus").GetString());
    }

    [Fact]
    public async Task A_cancellation_promotes_the_next_person_waiting_for_that_format()
    {
        using var administrator = await SignInAsync("UniversityAdministrator");
        using var seated = await SignInAsync("Student");
        using var online = await SignInAsync("Mentor");
        using var waitingOnline = await SignInAsync("Student");
        using var firstWaiting = await SignInAsync("Student");
        using var secondWaiting = await SignInAsync("Mentor");
        var id = await PublishEventAsync(administrator, "Hybrid", inPersonCapacity: 1, virtualCapacity: 1);
        await RegisterAsync(seated, id, "InPerson");
        await RegisterAsync(online, id, "Virtual");
        await RegisterAsync(waitingOnline, id, "Virtual");
        await RegisterAsync(firstWaiting, id, "InPerson");
        Assert.Equal(("Waitlisted", "InPerson", (int?)2), await RegisterAsync(secondWaiting, id, "InPerson"));

        Assert.Equal(HttpStatusCode.NoContent, (await seated.DeleteAsync($"/api/events/{id}/registrations/me")).StatusCode);

        var promoted = (await EventsAsync(firstWaiting)).Single(item => IsEvent(item, id));
        Assert.Equal("Registered", promoted.GetProperty("registrationStatus").GetString());
        Assert.Equal(JsonValueKind.Null, promoted.GetProperty("waitlistPosition").ValueKind);
        Assert.Equal(new[] { "EventWaitlistPromoted", "EventWaitlisted" }, await NotificationKindsAsync(firstWaiting, id));
        Assert.Equal(1, (await EventsAsync(secondWaiting)).Single(item => IsEvent(item, id)).GetProperty("waitlistPosition").GetInt32());
        Assert.Equal("Waitlisted", (await EventsAsync(waitingOnline)).Single(item => IsEvent(item, id))
            .GetProperty("registrationStatus").GetString());
        Assert.DoesNotContain("EventWaitlistPromoted", await NotificationKindsAsync(waitingOnline, id));

        // The promoted person is also emailed, once the promotion is saved.
        var email = Assert.Single(application.Mailbox.To(await EmailAsync(firstWaiting)));
        Assert.Equal("A place opened for Hybrid careers panel", email.Subject);
        Assert.Contains("You are now registered for in-person attendance", email.Body);
        Assert.Empty(application.Mailbox.To(await EmailAsync(waitingOnline)));
        Assert.Empty(application.Mailbox.To(await EmailAsync(secondWaiting)));
    }

    private static async Task<string> EmailAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/identity/session")).GetProperty("username").GetString()
        + "@example.test";

    [Fact]
    public async Task Leaving_the_waitlist_frees_no_seat_and_moves_others_up()
    {
        using var administrator = await SignInAsync("UniversityAdministrator");
        using var seated = await SignInAsync("Student");
        using var leaving = await SignInAsync("Mentor");
        using var staying = await SignInAsync("Student");
        var id = await PublishEventAsync(administrator, "InPerson", inPersonCapacity: 1, virtualCapacity: null);
        Assert.Equal(("Registered", "InPerson", (int?)null), await RegisterAsync(seated, id, null));
        await RegisterAsync(leaving, id, null);
        await RegisterAsync(staying, id, null);

        Assert.Equal(HttpStatusCode.NoContent, (await leaving.DeleteAsync($"/api/events/{id}/registrations/me")).StatusCode);

        var waiting = (await EventsAsync(staying)).Single(item => IsEvent(item, id));
        Assert.Equal("Waitlisted", waiting.GetProperty("registrationStatus").GetString());
        Assert.Equal(1, waiting.GetProperty("waitlistPosition").GetInt32());
        Assert.Equal("Cancelled", (await EventsAsync(leaving)).Single(item => IsEvent(item, id))
            .GetProperty("registrationStatus").GetString());
    }

    [Fact]
    public async Task Simultaneous_requests_for_the_last_seat_seat_one_and_waitlist_the_rest()
    {
        using var administrator = await SignInAsync("IbmProgramAdministrator");
        var participants = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => SignInAsync("Student")));
        var id = await PublishEventAsync(administrator, "Virtual", inPersonCapacity: null, virtualCapacity: 1);

        var outcomes = await Task.WhenAll(participants.Select(participant => RegisterAsync(participant, id, "Virtual")));

        Assert.Single(outcomes, outcome => outcome.Status == "Registered");
        Assert.Equal(new int?[] { 1, 2, 3 }, outcomes.Where(outcome => outcome.Status == "Waitlisted")
            .Select(outcome => outcome.WaitlistPosition).Order());
        Assert.Equal(0, (await administrator.GetFromJsonAsync<JsonElement>($"/api/events/manage/{id}"))
            .GetProperty("virtualSeatsLeft").GetInt32());
        foreach (var participant in participants)
            participant.Dispose();
    }

    [Fact]
    public async Task Raising_capacity_promotes_waiting_people_and_capacity_cannot_drop_below_registrations()
    {
        using var administrator = await SignInAsync("UniversityAdministrator");
        using var seated = await SignInAsync("Student");
        using var waiting = await SignInAsync("Mentor");
        var id = await PublishEventAsync(administrator, "InPerson", inPersonCapacity: 1, virtualCapacity: null);
        await RegisterAsync(seated, id, "InPerson");
        await RegisterAsync(waiting, id, "InPerson");
        var manage = $"/api/events/manage/{id}";
        var startsAt = DateTimeOffset.UtcNow.AddDays(3);
        object Details(int capacity) => new
        {
            title = "Hybrid careers panel", description = "Join the panel on campus or online.",
            startsAt, endsAt = startsAt.AddHours(1), format = "InPerson", inPersonCapacity = capacity
        };

        Assert.Equal(HttpStatusCode.NoContent, (await administrator.PutAsJsonAsync(manage, Details(2))).StatusCode);
        Assert.Equal("Registered", (await EventsAsync(waiting)).Single(item => IsEvent(item, id))
            .GetProperty("registrationStatus").GetString());
        Assert.Contains("EventWaitlistPromoted", await NotificationKindsAsync(waiting, id));

        Assert.Equal(HttpStatusCode.Conflict, (await administrator.PutAsJsonAsync(manage, Details(1))).StatusCode);
    }

    [Fact]
    public async Task Hybrid_attendees_check_in_by_the_format_they_hold_and_waitlisted_people_do_not()
    {
        using var administrator = await SignInAsync("UniversityAdministrator");
        using var onSite = await SignInAsync("Student");
        using var online = await SignInAsync("Mentor");
        using var waiting = await SignInAsync("Student");
        var id = await PublishEventAsync(administrator, "Hybrid", inPersonCapacity: 1, virtualCapacity: null);
        await RegisterAsync(onSite, id, "InPerson");
        await RegisterAsync(online, id, "Virtual");
        await RegisterAsync(waiting, id, "InPerson");
        var pass = $"/api/events/{id}/registrations/me/check-in-pass";

        Assert.Equal(HttpStatusCode.OK, (await onSite.GetAsync(pass)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await online.GetAsync(pass)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await waiting.GetAsync(pass)).StatusCode);

        var roster = await administrator.GetFromJsonAsync<JsonElement>($"/api/events/manage/{id}/attendance");
        Assert.Equal(new[] { "InPerson", "Virtual" }, roster.GetProperty("attendees").EnumerateArray()
            .Select(attendee => attendee.GetProperty("modality").GetString()).Order());
    }

    private async Task<(string Status, string AttendanceFormat, int? WaitlistPosition)> RegisterAsync(
        HttpClient client, Guid id, string? attendanceFormat)
    {
        using var response = await client.PostAsync($"/api/events/{id}/registrations?attendanceFormat={attendanceFormat}", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var position = body.GetProperty("waitlistPosition");
        return (body.GetProperty("status").GetString()!, body.GetProperty("attendanceFormat").GetString()!,
            position.ValueKind == JsonValueKind.Null ? null : position.GetInt32());
    }

    private static async Task<Guid> PublishEventAsync(HttpClient administrator, string format,
        int? inPersonCapacity, int? virtualCapacity)
    {
        var startsAt = DateTimeOffset.UtcNow.AddDays(3);
        using var create = await administrator.PostAsJsonAsync("/api/events/manage", new
        {
            title = "Hybrid careers panel",
            description = "Join the panel on campus or online.",
            startsAt,
            endsAt = startsAt.AddHours(1),
            format,
            inPersonCapacity,
            virtualCapacity
        });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var id = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var publish = await administrator.PostAsync($"/api/events/manage/{id}/publish", null);
        publish.EnsureSuccessStatusCode();
        return id;
    }

    private static async Task<string[]> NotificationKindsAsync(HttpClient client, Guid eventId) =>
        (await client.GetFromJsonAsync<JsonElement[]>("/api/notifications"))!
        .Where(item => item.GetProperty("subjectId").GetGuid() == eventId)
        .Select(item => item.GetProperty("kind").GetString()!)
        .ToArray();

    private async Task<HttpClient> SignInAsync(string role)
    {
        var client = application.CreateSession();
        var login = $"{role}-{Guid.NewGuid():N}";
        const string password = "Synthetic!Pilot2026";
        using var registration = await client.PostAsJsonAsync("/api/identity/register",
            new { username = login, recoveryEmail = login + "@example.test", password, confirmPassword = password, role });
        registration.EnsureSuccessStatusCode();
        using var session = await client.PostAsJsonAsync("/api/identity/login", new { login, password });
        session.EnsureSuccessStatusCode();
        return client;
    }

    private static async Task<JsonElement[]> EventsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement[]>("/api/events"))!;

    private static bool IsEvent(JsonElement item, Guid id) => item.GetProperty("id").GetGuid() == id;
}
