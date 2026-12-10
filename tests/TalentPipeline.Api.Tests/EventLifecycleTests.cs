using Microsoft.AspNetCore.Hosting;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace TalentPipeline.Api.Tests;

public sealed class EventLifecycleTests(PilotApplication application) : IClassFixture<PilotApplication>
{
    [Fact]
    public async Task Event_publishing_is_exposed_in_the_public_contract()
    {
        using var contract = new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Contract"));
        using var client = contract.CreateClient();
        var openApi = await client.GetFromJsonAsync<JsonElement>("/openapi/v1.json");

        Assert.True(openApi.GetProperty("paths").TryGetProperty("/api/events/manage/{id}/publish", out var publication));
        Assert.True(publication.TryGetProperty("post", out _));
    }

    [Theory]
    [InlineData("IbmProgramAdministrator")]
    [InlineData("UniversityAdministrator")]
    public async Task Drafts_are_hidden_until_a_pilot_administrator_publishes(string administratorRole)
    {
        using var administrator = await SignInAsync(administratorRole);
        using var student = await SignInAsync("Student");
        var title = "University career fair " + Guid.NewGuid().ToString("N");
        using var create = await administrator.PostAsJsonAsync("/api/events/manage", EventDetails(title));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var id = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.DoesNotContain(await EventsAsync(student), item => IsEvent(item, id));
        Assert.Equal(HttpStatusCode.Forbidden, (await student.PostAsync($"/api/events/manage/{id}/publish", null)).StatusCode);

        using var publish = await administrator.PostAsync($"/api/events/manage/{id}/publish", null);
        publish.EnsureSuccessStatusCode();
        Assert.Contains(await EventsAsync(student), item =>
            IsEvent(item, id) && item.GetProperty("title").GetString() == title);
    }

    [Fact]
    public async Task Simultaneous_registration_retries_confirm_once_and_a_participant_can_cancel()
    {
        using var administrator = await SignInAsync("UniversityAdministrator");
        using var mentor = await SignInAsync("Mentor");
        using var other = await SignInAsync("Student");
        var id = await PublishEventAsync(administrator);
        var registration = $"/api/events/{id}/registrations";

        var responses = await Task.WhenAll(mentor.PostAsync(registration, null), mentor.PostAsync(registration, null));
        foreach (var response in responses)
        {
            using (response)
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.Equal("Registered", (await EventsAsync(mentor)).Single(item => IsEvent(item, id))
            .GetProperty("registrationStatus").GetString());
        Assert.Equal(new[] { "EventRegistrationConfirmed" }, await NotificationKindsAsync(mentor, id));
        Assert.Empty(await NotificationKindsAsync(other, id));
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync(registration + "/me")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await mentor.DeleteAsync(registration + "/me")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await mentor.DeleteAsync(registration + "/me")).StatusCode);
        Assert.Equal("Cancelled", (await EventsAsync(mentor)).Single(item => IsEvent(item, id))
            .GetProperty("registrationStatus").GetString());
        Assert.Equal(new[] { "EventRegistrationCancelled", "EventRegistrationConfirmed" }, await NotificationKindsAsync(mentor, id));
        Assert.Equal(HttpStatusCode.Conflict, (await mentor.PostAsync(registration, null)).StatusCode);
    }

    [Fact]
    public async Task Administrators_can_edit_and_cancel_a_published_event_and_only_registrants_see_the_notice()
    {
        using var administrator = await SignInAsync("IbmProgramAdministrator");
        using var student = await SignInAsync("Student");
        using var other = await SignInAsync("Mentor");
        var id = await PublishEventAsync(administrator);
        var manage = $"/api/events/manage/{id}";
        var registration = $"/api/events/{id}/registrations";
        Assert.Equal(HttpStatusCode.OK, (await student.PostAsync(registration, null)).StatusCode);

        var title = "Rescheduled networking evening";
        Assert.Equal(HttpStatusCode.NoContent, (await administrator.PutAsJsonAsync(manage, EventDetails(title))).StatusCode);
        Assert.Equal(title, (await EventsAsync(student)).Single(item => IsEvent(item, id)).GetProperty("title").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await administrator.PostAsync(manage + "/cancel", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await administrator.PostAsync(manage + "/cancel", null)).StatusCode);
        Assert.DoesNotContain(await EventsAsync(student), item => IsEvent(item, id));
        Assert.Equal(HttpStatusCode.Conflict, (await other.PostAsync(registration, null)).StatusCode);
        Assert.Equal("Cancelled", (await administrator.GetFromJsonAsync<JsonElement>(manage)).GetProperty("status").GetString());
        Assert.Single(await NotificationKindsAsync(student, id), kind => kind == "EventCancelled");
        Assert.Empty(await NotificationKindsAsync(other, id));
    }

    private static async Task<Guid> PublishEventAsync(HttpClient administrator)
    {
        using var create = await administrator.PostAsJsonAsync("/api/events/manage", EventDetails("Pilot networking evening"));
        create.EnsureSuccessStatusCode();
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

    private static object EventDetails(string title)
    {
        var startsAt = DateTimeOffset.UtcNow.AddDays(3);
        return new { title, description = "Meet employers at the pilot university.", startsAt, endsAt = startsAt.AddHours(1) };
    }

    private static async Task<JsonElement[]> EventsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement[]>("/api/events"))!;

    private static bool IsEvent(JsonElement item, Guid id) => item.GetProperty("id").GetGuid() == id;
}
