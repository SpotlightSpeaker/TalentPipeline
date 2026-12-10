using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using TalentPipeline.Feedback;
using static TalentPipeline.Api.Tests.MatchingTests;
using static TalentPipeline.Api.Tests.MeetingCheckInTests;

namespace TalentPipeline.Api.Tests;

// Each test owns a database so a mentor's scorecard holds only that test's meetings, surveys, and referrals.
public sealed class MentorScorecardTests
{
    [Fact]
    public async Task Participation_and_satisfaction_need_three_observations_and_low_satisfaction_raises_no_alert()
    {
        await using var application = new ScorecardApplication();
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        using var match = await MatchAsync(application);
        using var otherMentor = await SignInAsync(application, "Mentor");
        var week = NextWeekStart(DateTimeOffset.UtcNow);
        application.Clock.Now = week.AddHours(12);

        // Two answered check-ins are not enough for any metric, and no count reveals who answered.
        await AnswerCheckInAsync(application, match, hoursAgo: 6, meetingValue: 5);
        await AnswerCheckInAsync(application, match, hoursAgo: 5, meetingValue: 4);
        application.Clock.Now = week.AddDays(7).AddHours(1);
        var early = await ScorecardAsync(match.Mentor);
        Assert.Equal(3, early.GetProperty("minimumObservations").GetInt32());
        Assert.Equal(week.AddDays(7), early.GetProperty("asOf").GetDateTimeOffset());
        foreach (var metric in new[] { "participation", "studentSatisfaction", "responseSpeed" })
        {
            Assert.False(early.GetProperty(metric).GetProperty("available").GetBoolean());
            Assert.Equal(JsonValueKind.Null, early.GetProperty(metric).GetProperty("observationBand").ValueKind);
        }
        Assert.Equal(JsonValueKind.Null, early.GetProperty("studentSatisfaction").GetProperty("average").ValueKind);
        Assert.DoesNotContain("\"5", early.GetRawText());

        // Meeting values 5, 4, 2. The third answer arrives this week, so the scorecard waits until next Monday: the
        // mentor cannot tell which answer moved a live figure.
        await AnswerCheckInAsync(application, match, hoursAgo: 0, meetingValue: 2);
        Assert.False((await ScorecardAsync(match.Mentor)).GetProperty("participation").GetProperty("available").GetBoolean());
        application.Clock.Now = week.AddDays(14).AddHours(1);
        var three = await ScorecardAsync(match.Mentor);
        Assert.Equal(week.AddDays(14), three.GetProperty("asOf").GetDateTimeOffset());
        var participation = three.GetProperty("participation");
        Assert.True(participation.GetProperty("available").GetBoolean());
        Assert.Equal("3-9", participation.GetProperty("observationBand").GetString());
        Assert.False(participation.TryGetProperty("observations", out _));
        var satisfaction = three.GetProperty("studentSatisfaction");
        Assert.True(satisfaction.GetProperty("available").GetBoolean());
        Assert.Equal("3-9", satisfaction.GetProperty("observationBand").GetString());
        Assert.Equal(3.7m, satisfaction.GetProperty("average").GetDecimal());
        Assert.Equal(66.7m, satisfaction.GetProperty("favorablePercent").GetDecimal());

        // The mentee's program match rating of 1 joins the satisfaction metric; the mentor's own survey does not.
        using (var completed = await match.Mentor.PostAsJsonAsync("/api/mentor-participation", new { change = "Completion" }))
            completed.EnsureSuccessStatusCode();
        await application.DispatchProgramFeedbackAsync();
        // Completion itself notifies administrators; count from here.
        var adminNotices = (await NotificationsAsync(admin)).Length;
        await SubmitProgramSurveyAsync(match.Mentee, matchSatisfaction: 1);
        await SubmitProgramSurveyAsync(match.Mentor, matchSatisfaction: 5);
        application.Clock.Now = week.AddDays(21).AddHours(1);
        satisfaction = (await ScorecardAsync(match.Mentor)).GetProperty("studentSatisfaction");
        Assert.Equal("3-9", satisfaction.GetProperty("observationBand").GetString());
        Assert.Equal(3.0m, satisfaction.GetProperty("average").GetDecimal());
        Assert.Equal(50.0m, satisfaction.GetProperty("favorablePercent").GetDecimal());

        // Low satisfaction notifies nobody.
        Assert.Equal(adminNotices, (await NotificationsAsync(admin)).Length);
        Assert.DoesNotContain(await NotificationsAsync(match.Mentor),
            item => item.GetProperty("kind").GetString()!.Contains("Scorecard"));

        // Each mentor sees only their own scorecard; other roles have none.
        var other = await ScorecardAsync(otherMentor);
        Assert.False(other.GetProperty("participation").GetProperty("available").GetBoolean());
        Assert.False(other.GetProperty("studentSatisfaction").GetProperty("available").GetBoolean());
        foreach (var client in new[] { match.Mentee, admin })
        {
            using var denied = await client.GetAsync("/api/mentor-scorecard");
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }
    }

    [Fact]
    public async Task Response_speed_is_the_median_time_to_a_first_referral_response_once_three_requests_are_answered()
    {
        await using var application = new ScorecardApplication();
        using var match = await MatchAsync(application);
        var start = NextWeekStart(DateTimeOffset.UtcNow).AddHours(1);
        var requests = new List<Guid>();
        for (var index = 0; index < 3; index++)
        {
            application.Clock.Now = start;
            requests.Add(await SendReferralAsync(match.Mentee, index));
        }

        // First responses after 2, 10, and 4 hours; a later step on an answered request does not change its time.
        application.Clock.Now = start.AddHours(2);
        await MentorActsAsync(match.Mentor, requests[0], "approve");
        application.Clock.Now = start.AddHours(4);
        await MentorActsAsync(match.Mentor, requests[2], "approve");
        application.Clock.Now = start.AddHours(10);
        await MentorActsAsync(match.Mentor, requests[1], "approve");
        application.Clock.Now = start.AddHours(11);
        await MentorActsAsync(match.Mentor, requests[0], "record-submission");

        // Responses from the current week are not counted until it ends.
        var thisWeek = (await ScorecardAsync(match.Mentor)).GetProperty("responseSpeed");
        Assert.False(thisWeek.GetProperty("available").GetBoolean());
        Assert.Equal(JsonValueKind.Null, thisWeek.GetProperty("medianHours").ValueKind);

        application.Clock.Now = start.AddDays(7);
        var speed = (await ScorecardAsync(match.Mentor)).GetProperty("responseSpeed");
        Assert.True(speed.GetProperty("available").GetBoolean());
        Assert.Equal("3-9", speed.GetProperty("observationBand").GetString());
        Assert.Equal(4.0m, speed.GetProperty("medianHours").GetDecimal());
    }

    [Theory]
    [InlineData(2, null)]
    [InlineData(3, "3-9")]
    [InlineData(9, "3-9")]
    [InlineData(10, "10+")]
    public void Observation_counts_are_shown_only_as_bands(int observations, string? band) =>
        Assert.Equal(band, MentorScorecards.Band(observations));

    // Monday 00:00 UTC after the given moment.
    private static DateTimeOffset NextWeekStart(DateTimeOffset now)
    {
        var day = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        return day.AddDays(7 - ((int)day.DayOfWeek + 6) % 7);
    }

    private static readonly byte[] PdfResume = Encoding.ASCII.GetBytes("%PDF-1.4\nSynthetic scorecard resume\n%%EOF\n");

    private static async Task<Guid> SendReferralAsync(HttpClient mentee, int index)
    {
        using var created = await mentee.PostAsJsonAsync("/api/opportunities/private", new
        {
            title = $"Scorecard Intern {index}",
            type = "internship",
            postingUrl = "https://jobs.example.com/" + Guid.NewGuid().ToString("N"),
            description = "Build data tooling.",
            requiredQualifications = new[] { "Python" },
            preferredQualifications = Array.Empty<string>()
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var postingId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using (var saved = await mentee.PostAsync($"/api/opportunities/{postingId}/shortlist", null))
            saved.EnsureSuccessStatusCode();
        using var body = new MultipartFormDataContent();
        body.Add(new StringContent(postingId.ToString()), "opportunityId");
        body.Add(new StringContent("Could you refer me?"), "note");
        var file = new ByteArrayContent(PdfResume);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        body.Add(file, "file", "resume.pdf");
        using var sent = await mentee.PostAsync("/api/referrals", body);
        Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
        return (await sent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task MentorActsAsync(HttpClient mentor, Guid requestId, string action)
    {
        using var response = await mentor.PostAsync($"/api/referrals/{requestId}/{action}", null);
        response.EnsureSuccessStatusCode();
    }

    private static async Task AnswerCheckInAsync(ScorecardApplication application, Match match, int hoursAgo,
        int meetingValue)
    {
        var heldAt = application.Clock.Now.AddHours(-hoursAgo);
        heldAt = heldAt.AddTicks(-(heldAt.Ticks % TimeSpan.TicksPerMinute));
        using (var reported = await match.Mentor.PostAsJsonAsync($"/api/mentorship/matches/{match.AssignmentId}/meetings",
            new { heldAt }))
            reported.EnsureSuccessStatusCode();
        var survey = (await match.Mentee.GetFromJsonAsync<JsonElement[]>("/api/feedback/meetings"))!
            .Single(item => item.GetProperty("status").GetString() == "Open");
        using var submitted = await match.Mentee.PostAsJsonAsync(
            $"/api/feedback/meetings/{survey.GetProperty("id").GetGuid()}/response",
            new { meetingValue, goalsAchieved = "Partly", nextActionsDefined = true, notes = "Synthetic notes." });
        submitted.EnsureSuccessStatusCode();
    }

    private static async Task SubmitProgramSurveyAsync(HttpClient client, int matchSatisfaction)
    {
        var invitation = Assert.Single((await client.GetFromJsonAsync<JsonElement[]>("/api/feedback/program"))!)
            .GetProperty("id").GetGuid();
        using var submitted = await client.PostAsJsonAsync($"/api/feedback/program/{invitation}/response", new
        {
            programRating = 3, matchSatisfaction, careerGoals = 3, wouldRecommend = false, comments = (string?)null
        });
        submitted.EnsureSuccessStatusCode();
    }

    private static async Task<JsonElement> ScorecardAsync(HttpClient mentor)
    {
        using var response = await mentor.GetAsync("/api/mentor-scorecard");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement[]> NotificationsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement[]>("/api/notifications"))!;

    private sealed class ScorecardApplication : PilotApplication
    {
        internal TestClock Clock { get; } = new();

        protected override void ConfigureServices(IServiceCollection services)
        {
            services.AddSingleton<TimeProvider>(Clock);
            services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme,
                options => options.TimeProvider = TimeProvider.System);
        }

        internal async Task DispatchProgramFeedbackAsync()
        {
            using var scope = Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ProgramFeedbackDispatcher>().RunAsync(CancellationToken.None);
        }
    }
}
