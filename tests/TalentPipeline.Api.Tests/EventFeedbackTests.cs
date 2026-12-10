using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using TalentPipeline.Feedback;
using TalentPipeline.Notifications;

namespace TalentPipeline.Api.Tests;

public sealed class EventFeedbackTests(PilotApplication application) : IClassFixture<PilotApplication>
{
    [Fact]
    public async Task Recorded_attendees_are_invited_once_after_the_event_ends_and_no_shows_are_not()
    {
        var clock = new TestClock();
        var mail = new RecordingMail();
        using var host = UseFakes(clock, mail);
        using var staff = await SignInAsync(host, "UniversityAdministrator");
        var (attendee, attendeeEmail) = await SignInWithEmailAsync(host, "Student");
        var (noShow, _) = await SignInWithEmailAsync(host, "Mentor");
        var startsAt = clock.GetUtcNow().AddHours(2);
        var id = await PublishAsync(staff, startsAt, "Pilot feedback event");
        var registrationId = await RegisterAsync(attendee, id);
        await RegisterAsync(noShow, id);
        clock.Now = startsAt;
        await RecordAsync(staff, id, registrationId);

        await DispatchAsync(host);
        Assert.Empty(mail.For(attendeeEmail));
        Assert.Empty(await SurveysAsync(attendee));

        clock.Now = startsAt.AddHours(1).AddMinutes(5);
        await DispatchAsync(host);
        await DispatchAsync(host);

        var survey = Assert.Single(await SurveysAsync(attendee));
        Assert.Equal(id, survey.GetProperty("eventId").GetGuid());
        Assert.Equal("Pilot feedback event", survey.GetProperty("eventTitle").GetString());
        Assert.Equal("Open", survey.GetProperty("status").GetString());
        Assert.Equal(clock.Now.AddDays(7), survey.GetProperty("closesAt").GetDateTimeOffset());
        Assert.Empty(await SurveysAsync(noShow));

        var email = Assert.Single(mail.For(attendeeEmail));
        Assert.Equal(attendeeEmail, email.To);
        Assert.Contains("Pilot feedback event", email.Subject);
        Assert.Contains(survey.GetProperty("id").GetGuid().ToString(), email.Body);
        var notice = Assert.Single(await NotificationsAsync(attendee), item =>
            item.GetProperty("kind").GetString() == "EventFeedbackInvitation");
        Assert.Equal(survey.GetProperty("id").GetGuid(), notice.GetProperty("subjectId").GetGuid());
        Assert.DoesNotContain(await NotificationsAsync(noShow), item =>
            item.GetProperty("kind").GetString()!.StartsWith("EventFeedback", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_submission_is_final_and_only_the_invited_attendee_can_submit_before_the_deadline()
    {
        var clock = new TestClock();
        using var host = UseFakes(clock, new RecordingMail());
        using var staff = await SignInAsync(host, "UniversityAdministrator");
        using var attendee = await SignInAsync(host, "Student");
        using var late = await SignInAsync(host, "Mentor");
        using var noShow = await SignInAsync(host, "Student");
        var startsAt = clock.GetUtcNow().AddHours(2);
        var id = await PublishAsync(staff, startsAt, "Final answers event");
        var attendeeRegistration = await RegisterAsync(attendee, id);
        var lateRegistration = await RegisterAsync(late, id);
        await RegisterAsync(noShow, id);
        clock.Now = startsAt;
        await RecordAsync(staff, id, attendeeRegistration);
        await RecordAsync(staff, id, lateRegistration);
        clock.Now = startsAt.AddHours(1);
        await DispatchAsync(host);
        var invitation = Assert.Single(await SurveysAsync(attendee)).GetProperty("id").GetGuid();
        var lateInvitation = Assert.Single(await SurveysAsync(late)).GetProperty("id").GetGuid();
        var answers = new { eventQuality = 4, speakerQuality = 5, relevance = 3, mostUseful = "The panel.", improvements = (string?)null };

        Assert.Equal(HttpStatusCode.NotFound, (await SubmitAsync(noShow, invitation, answers)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SubmitAsync(staff, invitation, answers)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await SubmitAsync(attendee, invitation, answers with { eventQuality = 6 })).StatusCode);

        clock.Now = clock.Now.AddDays(1);
        var attempts = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => SubmitAsync(attendee, invitation, answers)));
        Assert.Single(attempts, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Equal(2, attempts.Count(response => response.StatusCode == HttpStatusCode.Conflict));
        var survey = Assert.Single(await SurveysAsync(attendee));
        Assert.Equal("Submitted", survey.GetProperty("status").GetString());
        Assert.Equal(clock.Now, survey.GetProperty("submittedAt").GetDateTimeOffset());

        clock.Now = startsAt.AddHours(1).AddDays(7);
        Assert.Equal("Expired", Assert.Single(await SurveysAsync(late)).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await SubmitAsync(late, lateInvitation, answers)).StatusCode);
        Assert.Equal("Expired", Assert.Single(await SurveysAsync(late)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Unanswered_invitations_get_reminders_on_days_two_and_five_and_retries_deliver_each_email_once()
    {
        var clock = new TestClock();
        var mail = new RecordingMail();
        using var host = UseFakes(clock, mail);
        using var staff = await SignInAsync(host, "UniversityAdministrator");
        var (quiet, quietEmail) = await SignInWithEmailAsync(host, "Student");
        var (prompt, promptEmail) = await SignInWithEmailAsync(host, "Mentor");
        var startsAt = clock.GetUtcNow().AddHours(2);
        var id = await PublishAsync(staff, startsAt, "Reminder event");
        var quietRegistration = await RegisterAsync(quiet, id);
        var promptRegistration = await RegisterAsync(prompt, id);
        clock.Now = startsAt;
        await RecordAsync(staff, id, quietRegistration);
        await RecordAsync(staff, id, promptRegistration);
        var invitedAt = startsAt.AddHours(1);
        clock.Now = invitedAt;
        PilotMail[] Ours() => mail.For(quietEmail, promptEmail);
        // The dispatch enqueued by recording attendance may also run now, so assert the outcome of the retry
        // (one failed send, then exactly one delivery) rather than which run made each attempt.
        mail.FailOnceFor = quietEmail;
        await DispatchAsync(host);
        await DispatchAsync(host);
        Assert.Null(mail.FailOnceFor);
        Assert.Single(mail.For(quietEmail));
        Assert.Equal(2, Ours().Length);
        var promptInvitation = Assert.Single(await SurveysAsync(prompt)).GetProperty("id").GetGuid();
        using (var submitted = await SubmitAsync(prompt, promptInvitation,
            new { eventQuality = 5, speakerQuality = 5, relevance = 5 }))
            submitted.EnsureSuccessStatusCode();

        clock.Now = invitedAt.AddDays(2).AddMinutes(-1);
        await DispatchAsync(host);
        Assert.Equal(2, Ours().Length);

        clock.Now = invitedAt.AddDays(2);
        await DispatchAsync(host);
        await DispatchAsync(host);
        var firstReminder = Assert.Single(Ours().Skip(2));
        Assert.Equal(quietEmail, firstReminder.To);
        Assert.StartsWith("Reminder", firstReminder.Subject);

        clock.Now = invitedAt.AddDays(5);
        await DispatchAsync(host);
        await DispatchAsync(host);
        clock.Now = invitedAt.AddDays(8);
        await DispatchAsync(host);

        Assert.Equal(4, Ours().Length);
        Assert.Equal(3, mail.For(quietEmail).Length);
        Assert.Single(mail.For(promptEmail));
        var reminders = (await NotificationsAsync(quiet))
            .Where(item => item.GetProperty("kind").GetString() == "EventFeedbackReminder").ToArray();
        Assert.Equal(2, reminders.Length);
        Assert.DoesNotContain(await NotificationsAsync(prompt), item =>
            item.GetProperty("kind").GetString() == "EventFeedbackReminder");
        Assert.Equal("Expired", Assert.Single(await SurveysAsync(quiet)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Virtual_attendance_recorded_after_the_event_sends_the_invitation_without_waiting_for_the_sweep()
    {
        var clock = new TestClock();
        var mail = new RecordingMail();
        using var host = UseFakes(clock, mail);
        using var staff = await SignInAsync(host, "IbmProgramAdministrator");
        var (attendee, attendeeEmail) = await SignInWithEmailAsync(host, "Student");
        using var _ = attendee;
        var startsAt = clock.GetUtcNow().AddHours(2);
        var id = await PublishAsync(staff, startsAt, "Recorded later", "Virtual");
        var registrationId = await RegisterAsync(attendee, id);
        clock.Now = startsAt.AddHours(3);

        await RecordAsync(staff, id, registrationId);

        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (mail.For(attendeeEmail).Length == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(200);
        Assert.Single(mail.For(attendeeEmail));
        Assert.Equal(clock.Now.AddDays(7), Assert.Single(await SurveysAsync(attendee)).GetProperty("closesAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task Waitlisted_registrants_get_no_survey_and_hybrid_attendees_are_invited_for_either_format()
    {
        var clock = new TestClock();
        var mail = new RecordingMail();
        using var host = UseFakes(clock, mail);
        using var staff = await SignInAsync(host, "UniversityAdministrator");
        var (inPerson, inPersonEmail) = await SignInWithEmailAsync(host, "Student");
        using var _ = inPerson;
        using var waitlisted = await SignInAsync(host, "Student");
        var (online, onlineEmail) = await SignInWithEmailAsync(host, "Mentor");
        using var __ = online;
        var startsAt = clock.GetUtcNow().AddHours(2);
        using (var create = await staff.PostAsJsonAsync("/api/events/manage", new
        {
            title = "Hybrid feedback event", description = "One seat in the room.", format = "Hybrid",
            startsAt, endsAt = startsAt.AddHours(1), inPersonCapacity = 1
        }))
        {
            create.EnsureSuccessStatusCode();
            var id = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            using (var publish = await staff.PostAsync($"/api/events/manage/{id}/publish", null))
                publish.EnsureSuccessStatusCode();
            var inPersonRegistration = await RegisterAsync(inPerson, id, "InPerson");
            using (var full = await waitlisted.PostAsync($"/api/events/{id}/registrations?attendanceFormat=InPerson", null))
                Assert.Equal("Waitlisted", (await full.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
            var onlineRegistration = await RegisterAsync(online, id, "Virtual");
            clock.Now = startsAt;
            await RecordAsync(staff, id, inPersonRegistration);
            await RecordAsync(staff, id, onlineRegistration);
        }

        clock.Now = startsAt.AddHours(1);
        await DispatchAsync(host);

        Assert.Single(await SurveysAsync(inPerson));
        Assert.Single(await SurveysAsync(online));
        Assert.Empty(await SurveysAsync(waitlisted));
        Assert.Single(mail.For(inPersonEmail));
        Assert.Single(mail.For(onlineEmail));
    }

    private static Task<HttpResponseMessage> SubmitAsync(HttpClient client, Guid invitationId, object answers) =>
        client.PostAsJsonAsync($"/api/feedback/events/{invitationId}/response", answers);

    private WebApplicationFactory<Program> UseFakes(TestClock clock, RecordingMail mail) =>
        application.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            services.AddSingleton<IPilotMailSender>(mail);
            services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme,
                options => options.TimeProvider = TimeProvider.System);
        }));

    private static async Task DispatchAsync(WebApplicationFactory<Program> host)
    {
        using var scope = host.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<EventFeedbackDispatcher>().RunAsync(CancellationToken.None);
    }

    private static async Task<JsonElement[]> SurveysAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement[]>("/api/feedback/events"))!;

    private static async Task<JsonElement[]> NotificationsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement[]>("/api/notifications"))!;

    private static async Task<HttpClient> SignInAsync(WebApplicationFactory<Program> host, string role) =>
        (await SignInWithEmailAsync(host, role)).Client;

    private static async Task<(HttpClient Client, string Email)> SignInWithEmailAsync(
        WebApplicationFactory<Program> host, string role)
    {
        var client = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        var name = "feedback-" + Guid.NewGuid().ToString("N");
        var recoveryEmail = name + "@example.test";
        const string password = "Synthetic!Pilot2026";
        using var registration = await client.PostAsJsonAsync("/api/identity/register", new
        {
            username = name, recoveryEmail, password, confirmPassword = password, role
        });
        registration.EnsureSuccessStatusCode();
        using var login = await client.PostAsJsonAsync("/api/identity/login", new { login = name, password });
        login.EnsureSuccessStatusCode();
        return (client, recoveryEmail);
    }

    private static async Task<Guid> PublishAsync(HttpClient staff, DateTimeOffset startsAt, string title,
        string format = "InPerson")
    {
        using var create = await staff.PostAsJsonAsync("/api/events/manage", new
        {
            title, description = "Attendees are asked for feedback afterwards.", format, startsAt,
            endsAt = startsAt.AddHours(1)
        });
        create.EnsureSuccessStatusCode();
        var id = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var publish = await staff.PostAsync($"/api/events/manage/{id}/publish", null);
        publish.EnsureSuccessStatusCode();
        return id;
    }

    private static async Task<Guid> RegisterAsync(HttpClient participant, Guid id, string? attendanceFormat = null)
    {
        using var register = await participant.PostAsync($"/api/events/{id}/registrations"
            + (attendanceFormat is null ? "" : $"?attendanceFormat={attendanceFormat}"), null);
        register.EnsureSuccessStatusCode();
        var events = (await participant.GetFromJsonAsync<JsonElement[]>("/api/events"))!;
        return events.Single(item => item.GetProperty("id").GetGuid() == id).GetProperty("registrationId").GetGuid();
    }

    private static async Task RecordAsync(HttpClient staff, Guid id, Guid registrationId)
    {
        using var record = await staff.PostAsJsonAsync($"/api/events/manage/{id}/attendance/manual", new { registrationId });
        record.EnsureSuccessStatusCode();
    }

    private sealed class RecordingMail : IPilotMailSender
    {
        private readonly ConcurrentQueue<PilotMail> sent = new();
        internal string? FailOnceFor;

        // The class fixture shares one database, so a dispatch also settles other tests' deliveries.
        // Assertions look only at the recipients a test created.
        internal PilotMail[] For(params string[] recipients) =>
            sent.Where(email => recipients.Contains(email.To)).ToArray();

        public Task SendAsync(PilotMail email, CancellationToken cancellationToken)
        {
            if (email.To == FailOnceFor && Interlocked.Exchange(ref FailOnceFor, null) is not null)
                throw new IOException("Synthetic mail transport failure.");
            sent.Enqueue(email);
            return Task.CompletedTask;
        }
    }

    private sealed class TestClock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
