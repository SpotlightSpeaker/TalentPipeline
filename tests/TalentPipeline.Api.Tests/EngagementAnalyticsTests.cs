using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using TalentPipeline.Feedback;
using static TalentPipeline.Api.Tests.OffboardingTests;
using static TalentPipeline.Api.Tests.ParticipationAnalyticsTests;

namespace TalentPipeline.Api.Tests;

// Each test owns a database so the report counts only that test's matches, check-ins, feedback, and cases.
public sealed class EngagementAnalyticsTests
{
    private const string ReportPath = "/api/analytics/participation";

    [Fact]
    public async Task Engagement_figures_count_current_matches_and_participant_reported_check_ins()
    {
        await using var application = new EngagementApplication();
        var matches = await MatchesAsync(application, 6);
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        application.Clock.Now = DateTimeOffset.UtcNow.AddDays(1);
        var heldAt = Minute(application.Clock.Now.AddHours(-3));
        foreach (var match in matches)
            await ReportMeetingAsync(match.Student, heldAt);
        foreach (var match in matches.Take(5))
            await ReportMeetingAsync(match.Mentor, heldAt);

        var report = await ReadSuccessAsync(await admin.PostAsync(ReportPath + "/refresh", null));
        Assert.Equal(6, Metric(report, "activeMatches"));
        Assert.Equal(6, Metric(report, "matchesStarted"));
        Assert.Equal(6, Metric(report, "meetingsReported"));
        Assert.Equal(5, Metric(report, "meetingsConfirmed"));
        Assert.Equal(new[] { "activeMatches", "matchesStarted", "meetingsReported", "meetingsConfirmed" },
            SectionKeys(report, "engagement"));
        Assert.True(MetricElement(report, "activeMatches").GetProperty("asOfRefresh").GetBoolean());
        Assert.False(MetricElement(report, "meetingsReported").GetProperty("asOfRefresh").GetBoolean());

        // A check-in belongs to the participant who reported it; a match belongs to the mentee.
        var mentors = await admin.GetFromJsonAsync<JsonElement>(ReportPath + "?role=Mentor");
        Assert.Equal(0, Metric(mentors, "meetingsReported"));
        Assert.Equal(5, Metric(mentors, "meetingsConfirmed"));
        Assert.Equal(0, Metric(mentors, "activeMatches"));

        // Current figures describe the program at refresh time, so a date range leaves them unchanged.
        var nextWeek = ParticipationAnalyticsTests.WeekStart(DateOnly.FromDateTime(application.Clock.Now.UtcDateTime))
            .AddDays(7).ToString("yyyy-MM-dd");
        var later = await admin.GetFromJsonAsync<JsonElement>($"{ReportPath}?from={nextWeek}");
        Assert.Equal(6, Metric(later, "activeMatches"));
        Assert.Equal(0, Metric(later, "matchesStarted"));
        Assert.DoesNotContain(later.GetProperty("trends").EnumerateArray(),
            trend => trend.GetProperty("key").GetString() == "activeMatches");

        foreach (var match in matches)
            match.Dispose();
    }

    [Fact]
    public async Task Feedback_aggregates_average_survey_ratings_only_for_five_or_more_responses()
    {
        await using var application = new EngagementApplication();
        var matches = await MatchesAsync(application, 6);
        using var admin = await SignInAsync(application, "UniversityAdministrator");
        application.Clock.Now = DateTimeOffset.UtcNow.AddDays(1);
        var heldAt = Minute(application.Clock.Now.AddHours(-3));
        foreach (var match in matches)
            await ReportMeetingAsync(match.Student, heldAt);
        await application.DispatchMeetingFeedbackAsync();
        int[] values = [4, 4, 5, 5, 3];
        foreach (var (match, value) in matches.Zip(values).Take(4))
            await SubmitMeetingFeedbackAsync(match.Student, value);

        var four = await ReadSuccessAsync(await admin.PostAsync(ReportPath + "/refresh", null));
        Assert.Null(RatingResponses(four, "meetingValue"));
        Assert.Equal(JsonValueKind.Null, Rating(four, "meetingValue").GetProperty("average").ValueKind);

        await SubmitMeetingFeedbackAsync(matches[4].Student, values[4]);
        var report = await ReadSuccessAsync(await admin.PostAsync(ReportPath + "/refresh", null));
        Assert.Equal(new[] { "meetingValue", "eventQuality", "programRating" },
            report.GetProperty("ratings").EnumerateArray().Select(item => item.GetProperty("key").GetString()!).ToArray());
        Assert.Equal(5, RatingResponses(report, "meetingValue"));
        Assert.Equal(4.2m, Rating(report, "meetingValue").GetProperty("average").GetDecimal());
        Assert.Equal(0, RatingResponses(report, "programRating"));
        Assert.Equal(JsonValueKind.Null, Rating(report, "programRating").GetProperty("average").ValueKind);

        // Only mentees answer check-in surveys, so a mentor view has no responses and a student view all of them.
        var mentors = await admin.GetFromJsonAsync<JsonElement>(ReportPath + "?role=Mentor");
        Assert.Equal(0, RatingResponses(mentors, "meetingValue"));
        Assert.Equal(JsonValueKind.Null, Rating(mentors, "meetingValue").GetProperty("average").ValueKind);
        Assert.Equal(4.2m, Rating(await admin.GetFromJsonAsync<JsonElement>(ReportPath + "?role=Student"),
            "meetingValue").GetProperty("average").GetDecimal());

        foreach (var match in matches)
            match.Dispose();
    }

    [Fact]
    public async Task Reassignment_activity_follows_cases_from_opening_through_transfer_and_overdue_follow_up()
    {
        await using var application = new EngagementApplication();
        var matches = await MatchesAsync(application, 7);
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        var departing = matches.Take(6).ToArray();
        foreach (var match in departing)
            await ReportChangeAsync(match.Mentor, "Completion");
        await application.DispatchProgramFeedbackAsync();
        int[] menteeRatings = [5, 4, 4, 3, 4];
        foreach (var (match, rating) in departing.Zip(menteeRatings))
            await SubmitProgramFeedbackAsync(match.Student, rating);
        await SubmitProgramFeedbackAsync(departing[0].Mentor, 2);

        var cases = new List<Guid>();
        foreach (var match in departing)
            cases.Add(await OpenCaseAsync(admin, match.Student));
        var replacement = await MatchingTests.MentorAsync(application, MatchingTests.Mentor(capacity: 1));
        var declined = (await ReassignmentTransferTests.RankCaseAsync(admin, cases[1])).GetProperty("ranking");
        Assert.Equal(replacement, Assert.Single(declined.GetProperty("candidates").EnumerateArray())
            .GetProperty("mentorId").GetGuid());
        using (var asked = await departing[1].Student.PostAsJsonAsync("/api/reassignment/different-recommendation",
                   new { mentorId = replacement, concern = "We have worked together before." }))
            Assert.Equal(HttpStatusCode.OK, asked.StatusCode);
        var rankingId = (await ReassignmentTransferTests.RankCaseAsync(admin, cases[0])).GetProperty("ranking")
            .GetProperty("rankingId").GetGuid();
        await ReassignmentTransferTests.ApproveHandoverAsync(admin, $"/api/reassignment-cases/{cases[0]}");
        using (var transferred = await admin.PostAsJsonAsync($"/api/reassignment-cases/{cases[0]}/transfer",
                   new { rankingId, mentorId = replacement, copyStaffIds = Array.Empty<Guid>() }))
            Assert.Equal(HttpStatusCode.OK, transferred.StatusCode);

        var fresh = await ReadSuccessAsync(await admin.PostAsync(ReportPath + "/refresh", null));
        Assert.Equal(5, Metric(fresh, "openReassignments"));
        Assert.Equal(0, Metric(fresh, "overdueReassignments"));

        // Seven days after opening, the open cases are overdue for follow-up.
        application.Clock.Now = application.Clock.Now.Add(TimeSpan.FromDays(7));
        var report = await ReadSuccessAsync(await admin.PostAsync(ReportPath + "/refresh", null));
        Assert.Equal(new[]
            {
                "reassignmentsOpened", "differentRecommendations", "reassignmentsCompleted", "openReassignments",
                "overdueReassignments"
            }, SectionKeys(report, "reassignment"));
        Assert.Equal(6, Metric(report, "reassignmentsOpened"));
        Assert.Null(Metric(report, "differentRecommendations"));
        Assert.Null(Metric(report, "reassignmentsCompleted"));
        Assert.Equal(5, Metric(report, "openReassignments"));
        Assert.Equal(5, Metric(report, "overdueReassignments"));
        // The transfer ended one match and started its replacement.
        Assert.Equal(7, Metric(report, "activeMatches"));
        Assert.Equal(8, Metric(report, "matchesStarted"));

        // Program ratings from five mentees and one mentor: a student-only view would reveal the mentor by difference.
        Assert.Equal(6, RatingResponses(report, "programRating"));
        Assert.Equal(3.7m, Rating(report, "programRating").GetProperty("average").GetDecimal());
        var students = await admin.GetFromJsonAsync<JsonElement>(ReportPath + "?role=Student");
        Assert.Null(RatingResponses(students, "programRating"));
        Assert.Equal(JsonValueKind.Null, Rating(students, "programRating").GetProperty("average").ValueKind);
        Assert.Equal(5, Metric(students, "overdueReassignments"));

        var rows = await ExportAsync(admin, "");
        Assert.Contains(rows, row => row is ["metric", "overdueReassignments", _, "as of refresh", "5"]);
        Assert.Contains(rows, row => row is ["metric", "reassignmentsCompleted", _, "", "<5"]);
        Assert.Contains(rows, row => row is ["rating-responses", "programRating", _, "", "6"]);
        Assert.Contains(rows, row => row is ["rating-average", "programRating", _, "", "3.7"]);
        Assert.Contains(rows, row => row is ["rating-average", "eventQuality", _, "", ""]);
        var studentRows = await ExportAsync(admin, "?role=Student");
        Assert.Contains(studentRows, row => row is ["rating-responses", "programRating", _, "", "<5"]);
        Assert.Contains(studentRows, row => row is ["rating-average", "programRating", _, "", "<5"]);

        foreach (var match in matches)
            match.Dispose();
    }

    private static async Task<string[][]> ExportAsync(HttpClient admin, string query)
    {
        using var export = await admin.GetAsync(ReportPath + "/export" + query);
        export.EnsureSuccessStatusCode();
        return (await export.Content.ReadAsStringAsync()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(',')).ToArray();
    }

    private static async Task ReportChangeAsync(HttpClient mentor, string change)
    {
        using var reported = await mentor.PostAsJsonAsync("/api/mentor-participation", new { change });
        reported.EnsureSuccessStatusCode();
    }

    private static async Task SubmitProgramFeedbackAsync(HttpClient respondent, int programRating)
    {
        var invitation = Assert.Single((await respondent.GetFromJsonAsync<JsonElement[]>("/api/feedback/program"))!)
            .GetProperty("id").GetGuid();
        using var submitted = await respondent.PostAsJsonAsync($"/api/feedback/program/{invitation}/response", new
        {
            programRating, matchSatisfaction = 4, careerGoals = 4, wouldRecommend = true, comments = (string?)null
        });
        submitted.EnsureSuccessStatusCode();
    }

    private static async Task<Guid> OpenCaseAsync(HttpClient admin, HttpClient mentee)
    {
        var assignmentId = Assert.Single((await mentee.GetFromJsonAsync<JsonElement[]>("/api/mentorship/matches"))!)
            .GetProperty("assignmentId").GetGuid();
        var opened = await ReadSuccessAsync(
            await admin.PostAsync($"/api/offboarding/assignments/{assignmentId}/reassignment-case", null));
        return opened.GetProperty("reassignmentCase").GetProperty("caseId").GetGuid();
    }

    internal static JsonElement Rating(JsonElement report, string key) =>
        report.GetProperty("ratings").EnumerateArray().Single(item => item.GetProperty("key").GetString() == key);

    internal static int? RatingResponses(JsonElement report, string key) =>
        CountValue(Rating(report, key).GetProperty("responses"));

    private static async Task SubmitMeetingFeedbackAsync(HttpClient mentee, int meetingValue)
    {
        var invitation = Assert.Single((await mentee.GetFromJsonAsync<JsonElement[]>("/api/feedback/meetings"))!)
            .GetProperty("id").GetGuid();
        using var submitted = await mentee.PostAsJsonAsync($"/api/feedback/meetings/{invitation}/response",
            new { meetingValue, goalsAchieved = "Yes", nextActionsDefined = true, notes = (string?)null });
        submitted.EnsureSuccessStatusCode();
    }

    internal static JsonElement MetricElement(JsonElement report, string key) =>
        report.GetProperty("metrics").EnumerateArray().Single(metric => metric.GetProperty("key").GetString() == key);

    internal static string[] SectionKeys(JsonElement report, string section) =>
        report.GetProperty("metrics").EnumerateArray()
            .Where(metric => metric.GetProperty("section").GetString() == section)
            .Select(metric => metric.GetProperty("key").GetString()!).ToArray();

    private static DateTimeOffset Minute(DateTimeOffset time) => time.AddTicks(-(time.Ticks % TimeSpan.TicksPerMinute));

    // Mentors take one mentee each, so every new mentor is the only eligible candidate for the next mentee.
    private static async Task<List<AssignedMatch>> MatchesAsync(PilotApplication application, int count)
    {
        var matches = new List<AssignedMatch>();
        for (var index = 0; index < count; index++)
            matches.Add(await AssignedMatchAsync(application, capacity: 1));
        return matches;
    }

    private static async Task ReportMeetingAsync(HttpClient participant, DateTimeOffset heldAt)
    {
        var assignmentId = Assert.Single((await participant.GetFromJsonAsync<JsonElement[]>("/api/mentorship/matches"))!)
            .GetProperty("assignmentId").GetGuid();
        using var reported = await participant.PostAsJsonAsync($"/api/mentorship/matches/{assignmentId}/meetings",
            new { heldAt });
        Assert.Equal(HttpStatusCode.OK, reported.StatusCode);
    }

    private sealed class EngagementApplication : PilotApplication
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

        internal async Task DispatchMeetingFeedbackAsync()
        {
            using var scope = Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<MeetingFeedbackDispatcher>().RunAsync(CancellationToken.None);
        }
    }
}
