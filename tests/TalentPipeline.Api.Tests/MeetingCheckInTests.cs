using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using TalentPipeline.Feedback;
using static TalentPipeline.Api.Tests.MatchingTests;

namespace TalentPipeline.Api.Tests;

// Each test owns a database so the recommendation list holds only that test's mentors.
public sealed class MeetingCheckInTests
{
    private const string Password = "Synthetic!Pilot2026";

    [Fact]
    public async Task Reports_from_both_participants_for_the_same_meeting_record_one_meeting_and_one_mentee_survey()
    {
        await using var application = new MeetingApplication();
        var match = await MatchAsync(application);
        var clock = application.Clock;
        clock.Now = DateTimeOffset.UtcNow.AddDays(1);
        var heldAt = clock.Now.AddHours(-3);
        heldAt = heldAt.AddTicks(-(heldAt.Ticks % TimeSpan.TicksPerMinute)).AddSeconds(5);

        var reported = await ReportAsync(match.Mentor, match.AssignmentId, heldAt);
        Assert.Equal("Reported", reported.GetProperty("status").GetString());
        Assert.Equal("Mentor", reported.GetProperty("reportedBy").GetString());
        var menteeView = Assert.Single(await MeetingsAsync(match.Mentee, match.AssignmentId));
        Assert.True(menteeView.GetProperty("awaitingMyConfirmation").GetBoolean());
        Assert.Single(await NotificationsAsync(match.Mentee, "MentorshipMeetingReported"));

        // The mentee confirms by reporting the same meeting time; seconds within the minute are ignored.
        var confirmed = await ReportAsync(match.Mentee, match.AssignmentId, heldAt.AddSeconds(20));
        Assert.Equal(reported.GetProperty("id").GetGuid(), confirmed.GetProperty("id").GetGuid());
        Assert.Equal("Confirmed", confirmed.GetProperty("status").GetString());
        await ReportAsync(match.Mentor, match.AssignmentId, heldAt);

        var meeting = Assert.Single(await MeetingsAsync(match.Mentor, match.AssignmentId));
        Assert.Equal("Confirmed", meeting.GetProperty("status").GetString());
        Assert.False(meeting.GetProperty("awaitingMyConfirmation").GetBoolean());

        await DispatchAsync(application);
        await DispatchAsync(application);
        var survey = Assert.Single(await SurveysAsync(match.Mentee));
        Assert.Equal(meeting.GetProperty("id").GetGuid(), survey.GetProperty("meetingId").GetGuid());
        Assert.Equal(match.AssignmentId, survey.GetProperty("assignmentId").GetGuid());
        Assert.Equal("Open", survey.GetProperty("status").GetString());
        Assert.Equal(clock.Now.AddDays(7), survey.GetProperty("closesAt").GetDateTimeOffset());
        var email = Assert.Single(application.Mailbox.To(match.MenteeEmail));
        Assert.Contains($"/feedback/meetings/{survey.GetProperty("id").GetGuid()}", email.Body);
        Assert.Single(await NotificationsAsync(match.Mentee, "MeetingFeedbackInvitation"));

        // The mentor's report records attendance only: no survey, email, or survey notice.
        using (var mentorSurveys = await match.Mentor.GetAsync("/api/feedback/meetings"))
            Assert.Equal(HttpStatusCode.Forbidden, mentorSurveys.StatusCode);
        Assert.Empty(application.Mailbox.To(match.MentorEmail));
        Assert.Empty(await NotificationsAsync(match.Mentor, "MeetingFeedbackInvitation"));
        Assert.Empty(await NotificationsAsync(match.Mentor, "MentorshipMeetingReported"));
    }

    [Fact]
    public async Task Distinct_meetings_on_the_same_day_are_recorded_separately_and_each_invites_the_mentee()
    {
        await using var application = new MeetingApplication();
        var match = await MatchAsync(application);
        application.Clock.Now = DateTimeOffset.UtcNow.AddDays(1);
        var morning = application.Clock.Now.AddHours(-6);

        var first = await ReportAsync(match.Mentee, match.AssignmentId, morning);
        var second = await ReportAsync(match.Mentor, match.AssignmentId, morning.AddHours(2));

        Assert.NotEqual(first.GetProperty("id").GetGuid(), second.GetProperty("id").GetGuid());
        Assert.Equal(2, (await MeetingsAsync(match.Mentee, match.AssignmentId)).Length);
        await DispatchAsync(application);
        Assert.Equal(2, (await SurveysAsync(match.Mentee)).Length);
        Assert.Equal(2, application.Mailbox.To(match.MenteeEmail).Count);
    }

    [Fact]
    public async Task Simultaneous_reports_of_one_meeting_resolve_to_one_meeting_and_one_invitation()
    {
        await using var application = new MeetingApplication();
        var match = await MatchAsync(application);
        application.Clock.Now = DateTimeOffset.UtcNow.AddDays(1);
        var heldAt = application.Clock.Now.AddHours(-1);

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(index =>
            (index % 2 == 0 ? match.Mentor : match.Mentee).PostAsJsonAsync(
                $"/api/mentorship/matches/{match.AssignmentId}/meetings", new { heldAt })));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        var ids = await Task.WhenAll(responses.Select(async response =>
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid()));
        Assert.Single(ids.Distinct());
        foreach (var response in responses)
            response.Dispose();
        Assert.Equal("Confirmed", Assert.Single(await MeetingsAsync(match.Mentor, match.AssignmentId))
            .GetProperty("status").GetString());
        await DispatchAsync(application);
        Assert.Single(await SurveysAsync(match.Mentee));
        Assert.Single(application.Mailbox.To(match.MenteeEmail));
    }

    [Fact]
    public async Task Only_the_current_mentor_or_mentee_can_report_a_held_meeting_for_their_match()
    {
        await using var application = new MeetingApplication();
        var match = await MatchAsync(application);
        application.Clock.Now = DateTimeOffset.UtcNow.AddDays(1);
        var heldAt = application.Clock.Now.AddHours(-1);
        using var otherMentor = await SignInAsync(application, "Mentor");
        using var otherStudent = await SignInAsync(application, "Student");
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        var path = $"/api/mentorship/matches/{match.AssignmentId}/meetings";

        using (var response = await otherMentor.PostAsJsonAsync(path, new { heldAt }))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await otherStudent.PostAsJsonAsync(path, new { heldAt }))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await admin.PostAsJsonAsync(path, new { heldAt }))
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using (var response = await match.Mentor.PostAsJsonAsync(
            $"/api/mentorship/matches/{Guid.NewGuid()}/meetings", new { heldAt }))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty((await otherMentor.GetFromJsonAsync<JsonElement[]>("/api/mentorship/matches"))!);

        using (var future = await match.Mentor.PostAsJsonAsync(path, new { heldAt = application.Clock.Now.AddHours(1) }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, future.StatusCode);
            Assert.Equal("Report a meeting that has already taken place.",
                (await future.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").GetProperty("HeldAt")[0].GetString());
        }
        using (var early = await match.Mentee.PostAsJsonAsync(path, new { heldAt = DateTimeOffset.UtcNow.AddDays(-3) }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, early.StatusCode);
            Assert.Equal("Report a meeting held after your match started.",
                (await early.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").GetProperty("HeldAt")[0].GetString());
        }

        Assert.Empty(await MeetingsAsync(match.Mentor, match.AssignmentId));
        await DispatchAsync(application);
        Assert.Empty(await SurveysAsync(match.Mentee));
        Assert.Empty(await SurveysAsync(otherStudent));
    }

    [Fact]
    public async Task A_paused_match_records_only_meetings_held_before_the_pause()
    {
        await using var application = new MeetingApplication();
        var match = await MatchAsync(application);
        var clock = application.Clock;
        clock.Now = DateTimeOffset.UtcNow.AddDays(1);
        using (var leave = await match.Mentor.PostAsJsonAsync("/api/mentor-participation", new { change = "Leave" }))
            leave.EnsureSuccessStatusCode();
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        using (var pause = await admin.PostAsync($"/api/offboarding/assignments/{match.AssignmentId}/pause", null))
            pause.EnsureSuccessStatusCode();
        var pausedAt = clock.Now;
        clock.Now = pausedAt.AddHours(3);

        await ReportAsync(match.Mentee, match.AssignmentId, pausedAt.AddHours(-2));
        using (var during = await match.Mentor.PostAsJsonAsync($"/api/mentorship/matches/{match.AssignmentId}/meetings",
            new { heldAt = pausedAt.AddHours(1) }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, during.StatusCode);
            Assert.Equal("Your match is paused. Report only meetings held before the pause.",
                (await during.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").GetProperty("HeldAt")[0].GetString());
        }

        Assert.Single(await MeetingsAsync(match.Mentor, match.AssignmentId));
        Assert.Single(await SurveysAsync(match.Mentee));
    }

    [Fact]
    public async Task The_mentee_submits_a_meeting_survey_once_within_the_window()
    {
        await using var application = new MeetingApplication();
        var match = await MatchAsync(application);
        var clock = application.Clock;
        clock.Now = DateTimeOffset.UtcNow.AddDays(1);
        using var stranger = await SignInAsync(application, "Student");
        await ReportAsync(match.Mentor, match.AssignmentId, clock.Now.AddHours(-4));
        await ReportAsync(match.Mentor, match.AssignmentId, clock.Now.AddHours(-2));
        var surveys = await SurveysAsync(match.Mentee);
        var (answered, unanswered) = (surveys[0].GetProperty("id").GetGuid(), surveys[1].GetProperty("id").GetGuid());
        var answers = new { meetingValue = 4, goalsAchieved = "Partly", nextActionsDefined = true, notes = "Agreed next steps." };

        Assert.Equal(HttpStatusCode.NotFound, (await SubmitAsync(stranger, answered, answers)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SubmitAsync(match.Mentor, answered, answers)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await SubmitAsync(match.Mentee, answered, answers with { meetingValue = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await SubmitAsync(match.Mentee, answered, answers with { goalsAchieved = "Maybe" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await SubmitAsync(match.Mentee, answered, new { meetingValue = 4, goalsAchieved = "Yes" })).StatusCode);

        clock.Now = clock.Now.AddDays(1);
        var attempts = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => SubmitAsync(match.Mentee, answered, answers)));
        Assert.Single(attempts, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Equal(2, attempts.Count(response => response.StatusCode == HttpStatusCode.Conflict));
        var submitted = (await SurveysAsync(match.Mentee)).Single(survey => survey.GetProperty("id").GetGuid() == answered);
        Assert.Equal("Submitted", submitted.GetProperty("status").GetString());
        Assert.Equal(clock.Now, submitted.GetProperty("submittedAt").GetDateTimeOffset());

        clock.Now = clock.Now.AddDays(6);
        Assert.Equal(HttpStatusCode.Conflict, (await SubmitAsync(match.Mentee, unanswered, answers)).StatusCode);
        Assert.Equal("Expired", (await SurveysAsync(match.Mentee))
            .Single(survey => survey.GetProperty("id").GetGuid() == unanswered).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Unanswered_meeting_surveys_get_reminders_on_days_two_and_five_and_each_email_is_sent_once()
    {
        await using var application = new MeetingApplication();
        var match = await MatchAsync(application);
        var clock = application.Clock;
        var invitedAt = DateTimeOffset.UtcNow.AddDays(1);
        clock.Now = invitedAt;
        await ReportAsync(match.Mentee, match.AssignmentId, invitedAt.AddHours(-1));
        await DispatchAsync(application);
        Assert.Single(application.Mailbox.To(match.MenteeEmail));

        clock.Now = invitedAt.AddDays(2).AddMinutes(-1);
        await DispatchAsync(application);
        Assert.Single(application.Mailbox.To(match.MenteeEmail));

        clock.Now = invitedAt.AddDays(2);
        await DispatchAsync(application);
        await DispatchAsync(application);
        clock.Now = invitedAt.AddDays(5);
        await DispatchAsync(application);
        await DispatchAsync(application);
        clock.Now = invitedAt.AddDays(8);
        await DispatchAsync(application);

        var emails = application.Mailbox.To(match.MenteeEmail);
        Assert.Equal(3, emails.Count);
        Assert.All(emails.Skip(1), email => Assert.StartsWith("Reminder", email.Subject));
        Assert.Equal(2, (await NotificationsAsync(match.Mentee, "MeetingFeedbackReminder")).Length);
        Assert.Equal("Expired", Assert.Single(await SurveysAsync(match.Mentee)).GetProperty("status").GetString());
        Assert.Empty(application.Mailbox.To(match.MentorEmail));
    }

    internal sealed record Match(HttpClient Mentor, string MentorEmail, HttpClient Mentee, string MenteeEmail,
        Guid AssignmentId) : IDisposable
    {
        public void Dispose()
        {
            Mentor.Dispose();
            Mentee.Dispose();
        }
    }

    // Creates a current assignment through the public matching workflow.
    internal static async Task<Match> MatchAsync(PilotApplication application)
    {
        var mentee = application.CreateSession();
        var menteeEmail = await RegisterAsync(mentee, "Student");
        await ApproveProfileAsync(mentee, FixedMentee);
        using var requested = await mentee.PostAsync("/api/matching/request", null);
        requested.EnsureSuccessStatusCode();
        var requestId = (await requested.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("requestId").GetGuid();

        var mentor = application.CreateSession();
        var mentorEmail = await RegisterAsync(mentor, "Mentor");
        await SaveMentorAsync(mentor, MatchingTests.Mentor());
        var mentorId = (await mentor.GetFromJsonAsync<JsonElement>("/api/identity/session")).GetProperty("userId").GetGuid();

        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        var rankingId = (await RankAsync(admin, requestId)).GetProperty("ranking").GetProperty("rankingId").GetGuid();
        using var assigned = await admin.PostAsJsonAsync($"/api/matching/requests/{requestId}/assignment",
            new { rankingId, mentorId });
        assigned.EnsureSuccessStatusCode();

        var current = Assert.Single((await mentee.GetFromJsonAsync<JsonElement[]>("/api/mentorship/matches"))!);
        Assert.Equal("Mentee", current.GetProperty("myRole").GetString());
        var assignmentId = current.GetProperty("assignmentId").GetGuid();
        var mentorView = Assert.Single((await mentor.GetFromJsonAsync<JsonElement[]>("/api/mentorship/matches"))!);
        Assert.Equal(assignmentId, mentorView.GetProperty("assignmentId").GetGuid());
        Assert.Equal("Mentor", mentorView.GetProperty("myRole").GetString());
        return new Match(mentor, mentorEmail, mentee, menteeEmail, assignmentId);
    }

    private static async Task<string> RegisterAsync(HttpClient client, string role)
    {
        var recoveryEmail = $"meeting-{Guid.NewGuid():N}@example.test";
        using var registered = await client.PostAsJsonAsync("/api/identity/register",
            new { recoveryEmail, password = Password, confirmPassword = Password, role });
        registered.EnsureSuccessStatusCode();
        using var login = await client.PostAsJsonAsync("/api/identity/login", new { login = recoveryEmail, password = Password });
        login.EnsureSuccessStatusCode();
        return recoveryEmail;
    }

    private static async Task<JsonElement> ReportAsync(HttpClient participant, Guid assignmentId, DateTimeOffset heldAt)
    {
        using var response = await participant.PostAsJsonAsync($"/api/mentorship/matches/{assignmentId}/meetings",
            new { heldAt });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement[]> MeetingsAsync(HttpClient participant, Guid assignmentId) =>
        (await participant.GetFromJsonAsync<JsonElement[]>("/api/mentorship/matches"))!
            .Single(match => match.GetProperty("assignmentId").GetGuid() == assignmentId)
            .GetProperty("meetings").EnumerateArray().ToArray();

    private static async Task<JsonElement[]> SurveysAsync(HttpClient participant) =>
        (await participant.GetFromJsonAsync<JsonElement[]>("/api/feedback/meetings"))!
            .OrderBy(survey => survey.GetProperty("meetingHeldAt").GetDateTimeOffset()).ToArray();

    private static async Task<JsonElement[]> NotificationsAsync(HttpClient participant, string kind) =>
        (await participant.GetFromJsonAsync<JsonElement[]>("/api/notifications"))!
            .Where(item => item.GetProperty("kind").GetString() == kind).ToArray();

    private static Task<HttpResponseMessage> SubmitAsync(HttpClient participant, Guid invitationId, object answers) =>
        participant.PostAsJsonAsync($"/api/feedback/meetings/{invitationId}/response", answers);

    private static async Task DispatchAsync(PilotApplication application)
    {
        using var scope = application.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<MeetingFeedbackDispatcher>().RunAsync(CancellationToken.None);
    }

    internal sealed class MeetingApplication : PilotApplication
    {
        internal TestClock Clock { get; } = new();

        protected override void ConfigureServices(IServiceCollection services)
        {
            services.AddSingleton<TimeProvider>(Clock);
            services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme,
                options => options.TimeProvider = TimeProvider.System);
        }
    }

    internal sealed class TestClock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
