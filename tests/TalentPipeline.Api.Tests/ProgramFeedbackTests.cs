using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using TalentPipeline.Feedback;
using static TalentPipeline.Api.Tests.MatchingTests;
using static TalentPipeline.Api.Tests.OffboardingTests;

namespace TalentPipeline.Api.Tests;

// Each test owns a database so flags, summaries, and results contain only that test's responses.
public sealed class ProgramFeedbackTests
{
    [Fact]
    public async Task A_mentor_completing_the_program_invites_the_mentor_and_each_current_mentee_once()
    {
        await using var application = new ProgramFeedbackApplication();
        using var match = await AssignedMatchAsync(application);
        using var onLeave = await AssignedMatchAsync(application);
        var mentorEmail = await UserNameAsync(match.Mentor);
        var menteeEmail = await UserNameAsync(match.Student);
        await ReportAsync(onLeave.Mentor, "Leave");

        await ReportAsync(match.Mentor, "Completion");
        await application.DispatchAsync();
        await application.DispatchAsync();

        var menteeSurvey = Assert.Single(await SurveysAsync(match.Student));
        Assert.Equal("Mentee", menteeSurvey.GetProperty("respondentRole").GetString());
        Assert.Equal(mentorEmail, menteeSurvey.GetProperty("matchPartnerName").GetString());
        Assert.True(menteeSurvey.GetProperty("asksMatchSatisfaction").GetBoolean());
        Assert.Equal("Open", menteeSurvey.GetProperty("status").GetString());
        Assert.Equal(application.Clock.Now.AddDays(7), menteeSurvey.GetProperty("closesAt").GetDateTimeOffset());
        var mentorSurvey = Assert.Single(await SurveysAsync(match.Mentor));
        Assert.Equal("Mentor", mentorSurvey.GetProperty("respondentRole").GetString());
        Assert.Equal(menteeEmail, mentorSurvey.GetProperty("matchPartnerName").GetString());

        var email = Assert.Single(application.Mailbox.To(menteeEmail));
        Assert.Equal("Share your feedback on the mentorship program", email.Subject);
        Assert.Contains($"/program-feedback/{menteeSurvey.GetProperty("id").GetGuid()}", email.Body);
        Assert.Contains("Mentors see only combined results", email.Body);
        Assert.Single(application.Mailbox.To(mentorEmail));
        var notice = Assert.Single(await NotificationsAsync(match.Student),
            item => item.GetProperty("kind").GetString() == "ProgramFeedbackInvitation");
        Assert.Equal(menteeSurvey.GetProperty("id").GetGuid(), notice.GetProperty("subjectId").GetGuid());

        // Leave is not program completion.
        Assert.Empty(await SurveysAsync(onLeave.Mentor));
        Assert.Empty(await SurveysAsync(onLeave.Student));
    }

    [Fact]
    public async Task A_submission_is_final_asks_match_satisfaction_only_about_a_match_and_closes_after_seven_days()
    {
        await using var application = new ProgramFeedbackApplication();
        using var match = await AssignedMatchAsync(application);
        using var unmatched = await SignInAsync(application, "Mentor");
        await SaveMentorAsync(unmatched, Mentor());
        using var outsider = await SignInAsync(application, "Student");
        await ReportAsync(match.Mentor, "Completion");
        await ReportAsync(unmatched, "Completion");
        await application.DispatchAsync();
        var invitation = Assert.Single(await SurveysAsync(match.Student)).GetProperty("id").GetGuid();
        var mentorInvitation = Assert.Single(await SurveysAsync(match.Mentor)).GetProperty("id").GetGuid();
        var solo = Assert.Single(await SurveysAsync(unmatched));
        Assert.False(solo.GetProperty("asksMatchSatisfaction").GetBoolean());
        Assert.Equal(JsonValueKind.Null, solo.GetProperty("matchPartnerName").ValueKind);
        var answers = new ProgramAnswers(4, 5, 3, true, "A helpful year.");

        Assert.Equal(HttpStatusCode.NotFound, (await SubmitAsync(outsider, invitation, answers)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SubmitAsync(match.Mentor, invitation, answers)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await SubmitAsync(match.Student, invitation, answers with { ProgramRating = 6 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await SubmitAsync(match.Student, invitation, answers with { MatchSatisfaction = null })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SubmitAsync(unmatched,
            solo.GetProperty("id").GetGuid(), answers)).StatusCode);

        application.Clock.Now = application.Clock.Now.AddDays(1);
        var attempts = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => SubmitAsync(match.Student, invitation, answers)));
        Assert.Single(attempts, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Equal(2, attempts.Count(response => response.StatusCode == HttpStatusCode.Conflict));
        var submitted = Assert.Single(await SurveysAsync(match.Student));
        Assert.Equal("Submitted", submitted.GetProperty("status").GetString());
        Assert.Equal(application.Clock.Now, submitted.GetProperty("submittedAt").GetDateTimeOffset());
        using (var soloSubmitted = await SubmitAsync(unmatched, solo.GetProperty("id").GetGuid(),
            answers with { MatchSatisfaction = null }))
            Assert.Equal(HttpStatusCode.OK, soloSubmitted.StatusCode);

        application.Clock.Now = application.Clock.Now.AddDays(6);
        Assert.Equal("Expired", Assert.Single(await SurveysAsync(match.Mentor)).GetProperty("status").GetString());
        using var late = await SubmitAsync(match.Mentor, mentorInvitation, answers);
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Equal("This survey has closed.", (await late.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Unanswered_invitations_get_reminders_on_days_two_and_five_and_each_email_is_sent_once()
    {
        await using var application = new ProgramFeedbackApplication();
        using var match = await AssignedMatchAsync(application);
        var mentorEmail = await UserNameAsync(match.Mentor);
        var menteeEmail = await UserNameAsync(match.Student);
        await ReportAsync(match.Mentor, "Completion");
        var invitedAt = application.Clock.Now;
        await application.DispatchAsync();
        var invitation = Assert.Single(await SurveysAsync(match.Student)).GetProperty("id").GetGuid();
        using (var submitted = await SubmitAsync(match.Student, invitation, new ProgramAnswers(5, 5, 5, true, null)))
            submitted.EnsureSuccessStatusCode();

        application.Clock.Now = invitedAt.AddDays(2);
        await application.DispatchAsync();
        await application.DispatchAsync();
        application.Clock.Now = invitedAt.AddDays(5);
        await application.DispatchAsync();
        application.Clock.Now = invitedAt.AddDays(8);
        await application.DispatchAsync();

        var mentorMail = application.Mailbox.To(mentorEmail);
        Assert.Equal(3, mentorMail.Count);
        Assert.All(mentorMail.Skip(1), email => Assert.StartsWith("Reminder", email.Subject));
        Assert.Single(application.Mailbox.To(menteeEmail));
        Assert.Equal(2, (await NotificationsAsync(match.Mentor))
            .Count(item => item.GetProperty("kind").GetString() == "ProgramFeedbackReminder"));
        Assert.DoesNotContain(await NotificationsAsync(match.Student),
            item => item.GetProperty("kind").GetString() == "ProgramFeedbackReminder");
    }

    [Fact]
    public async Task Program_and_match_satisfaction_results_are_reported_without_exposing_small_groups()
    {
        await using var application = new ProgramFeedbackApplication();
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        using var university = await SignInAsync(application, "UniversityAdministrator");
        var matches = new List<AssignedMatch>();
        for (var index = 0; index < 3; index++)
            matches.Add(await AssignedMatchAsync(application));
        foreach (var match in matches)
            await ReportAsync(match.Mentor, "Completion");
        await application.DispatchAsync();

        var empty = await admin.GetFromJsonAsync<JsonElement>("/api/feedback/program/results");
        Assert.Equal(6, empty.GetProperty("invited").GetInt32());
        Assert.True(empty.GetProperty("overall").GetProperty("suppressed").GetBoolean());

        // Mentees rate their match 5, 4, 2 and mentors 4, 4, 3: four of six ratings are satisfied (4 or 5).
        int[] menteeMatch = [5, 4, 2], mentorMatch = [4, 4, 3];
        for (var index = 0; index < 3; index++)
        {
            await SubmitOnlySurveyAsync(matches[index].Student, new ProgramAnswers(5, menteeMatch[index], 4, true, null));
            await SubmitOnlySurveyAsync(matches[index].Mentor, new ProgramAnswers(3, mentorMatch[index], 2, index > 0, null));
        }

        var results = await admin.GetFromJsonAsync<JsonElement>("/api/feedback/program/results");
        var overall = results.GetProperty("overall");
        Assert.False(overall.GetProperty("suppressed").GetBoolean());
        Assert.Equal(6, overall.GetProperty("responses").GetInt32());
        Assert.Equal(4.0m, overall.GetProperty("averageProgramRating").GetDecimal());
        Assert.Equal(6, overall.GetProperty("matchRatings").GetInt32());
        Assert.Equal(3.7m, overall.GetProperty("averageMatchSatisfaction").GetDecimal());
        Assert.Equal(66.7m, overall.GetProperty("matchSatisfiedPercent").GetDecimal());
        Assert.Equal(3.0m, overall.GetProperty("averageCareerGoals").GetDecimal());
        Assert.Equal(83.3m, overall.GetProperty("recommendPercent").GetDecimal());
        foreach (var role in new[] { "mentees", "mentors" })
        {
            var group = results.GetProperty(role);
            Assert.True(group.GetProperty("suppressed").GetBoolean());
            Assert.Equal(JsonValueKind.Null, group.GetProperty("responses").ValueKind);
            Assert.Equal(JsonValueKind.Null, group.GetProperty("averageMatchSatisfaction").ValueKind);
        }

        foreach (var client in new[] { university, matches[0].Mentor, matches[0].Student })
        {
            using var denied = await client.GetAsync("/api/feedback/program/results");
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }

        foreach (var match in matches)
            match.Dispose();
    }

    [Fact]
    public async Task Match_satisfaction_is_withheld_when_fewer_than_five_match_ratings_back_a_shown_group()
    {
        await using var application = new ProgramFeedbackApplication();
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        using var first = await AssignedMatchAsync(application);
        using var second = await AssignedMatchAsync(application);
        using var unmatched = await SignInAsync(application, "Mentor");
        await SaveMentorAsync(unmatched, Mentor());
        foreach (var mentor in new[] { first.Mentor, second.Mentor, unmatched })
            await ReportAsync(mentor, "Completion");
        await application.DispatchAsync();

        // Five respondents, but only the four in a match rate it.
        foreach (var client in new[] { first.Mentor, first.Student, second.Mentor, second.Student })
            await SubmitOnlySurveyAsync(client, new ProgramAnswers(4, 5, 4, true, null));
        await SubmitOnlySurveyAsync(unmatched, new ProgramAnswers(4, null, 4, true, null));

        var overall = (await admin.GetFromJsonAsync<JsonElement>("/api/feedback/program/results")).GetProperty("overall");
        Assert.False(overall.GetProperty("suppressed").GetBoolean());
        Assert.Equal(5, overall.GetProperty("responses").GetInt32());
        Assert.Equal(4.0m, overall.GetProperty("averageProgramRating").GetDecimal());
        Assert.Equal(JsonValueKind.Null, overall.GetProperty("matchRatings").ValueKind);
        Assert.Equal(JsonValueKind.Null, overall.GetProperty("averageMatchSatisfaction").ValueKind);
        Assert.Equal(JsonValueKind.Null, overall.GetProperty("matchSatisfiedPercent").ValueKind);
    }

    [Fact]
    public async Task A_mentor_with_two_matches_counts_once_in_program_figures_and_once_per_match_in_match_satisfaction()
    {
        await using var application = new ProgramFeedbackApplication();
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        using var shared = await AssignedMatchAsync(application);
        var (secondMentee, requestId) = await ApprovedMenteeRequestAsync(application, FixedMentee);
        using (secondMentee)
        {
            var rankingId = (await RankAsync(admin, requestId)).GetProperty("ranking").GetProperty("rankingId").GetGuid();
            using (var assigned = await admin.PostAsJsonAsync($"/api/matching/requests/{requestId}/assignment",
                new { rankingId, mentorId = shared.MentorId }))
                assigned.EnsureSuccessStatusCode();
            using var other = await AssignedMatchAsync(application);
            await ReportAsync(shared.Mentor, "Completion");
            await ReportAsync(other.Mentor, "Completion");
            await application.DispatchAsync();

            var mentorSurveys = await SurveysAsync(shared.Mentor);
            Assert.Equal(2, mentorSurveys.Length);
            foreach (var survey in mentorSurveys)
                using (var submitted = await SubmitAsync(shared.Mentor, survey.GetProperty("id").GetGuid(),
                    new ProgramAnswers(1, 2, 1, false, null)))
                    submitted.EnsureSuccessStatusCode();
            foreach (var client in new[] { shared.Student, secondMentee, other.Mentor, other.Student })
                await SubmitOnlySurveyAsync(client, new ProgramAnswers(5, 5, 5, true, null));
        }

        // Five people answered six surveys: the shared mentor's program answers count once, each match rating counts.
        var overall = (await admin.GetFromJsonAsync<JsonElement>("/api/feedback/program/results")).GetProperty("overall");
        Assert.Equal(5, overall.GetProperty("responses").GetInt32());
        Assert.Equal(4.2m, overall.GetProperty("averageProgramRating").GetDecimal());
        Assert.Equal(4.2m, overall.GetProperty("averageCareerGoals").GetDecimal());
        Assert.Equal(80.0m, overall.GetProperty("recommendPercent").GetDecimal());
        Assert.Equal(6, overall.GetProperty("matchRatings").GetInt32());
        Assert.Equal(4.0m, overall.GetProperty("averageMatchSatisfaction").GetDecimal());
        Assert.Equal(66.7m, overall.GetProperty("matchSatisfiedPercent").GetDecimal());
    }

    [Fact]
    public async Task A_serious_comment_is_flagged_and_only_an_ibm_program_administrator_can_review_it_with_each_access_audited()
    {
        await using var application = new ProgramFeedbackApplication();
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        using var university = await SignInAsync(application, "UniversityAdministrator");
        using var match = await AssignedMatchAsync(application);
        await ReportAsync(match.Mentor, "Completion");
        await application.DispatchAsync();
        const string comment = "My mentor harassed me after our last session and I felt unsafe.";
        await SubmitOnlySurveyAsync(match.Mentor, new ProgramAnswers(4, 4, 4, true, "Great energy, would do it again."));
        var invitation = await SubmitOnlySurveyAsync(match.Student, new ProgramAnswers(1, 1, 2, false, comment));

        var flag = Assert.Single(await admin.GetFromJsonAsync<JsonElement[]>("/api/feedback/program/flags") ?? []);
        Assert.Equal(["Safety", "Harassment"], flag.GetProperty("categories").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal("Open", flag.GetProperty("status").GetString());
        Assert.Equal("Mentee", flag.GetProperty("respondentRole").GetString());
        Assert.DoesNotContain("harassed", flag.GetRawText());
        var flagId = flag.GetProperty("id").GetGuid();
        var notice = Assert.Single(await NotificationsAsync(admin),
            item => item.GetProperty("kind").GetString() == "ProgramFeedbackCommentFlagged");
        Assert.Equal(flagId, notice.GetProperty("subjectId").GetGuid());
        foreach (var client in new[] { admin, university, match.Mentor, match.Student })
            Assert.DoesNotContain("harassed", await client.GetStringAsync("/api/notifications"));

        foreach (var client in new[] { university, match.Mentor, match.Student })
        {
            using var list = await client.GetAsync("/api/feedback/program/flags");
            Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
            using var detail = await client.GetAsync($"/api/feedback/program/flags/{flagId}");
            Assert.Equal(HttpStatusCode.Forbidden, detail.StatusCode);
        }

        var adminName = await UserNameAsync(admin);
        var opened = await admin.GetFromJsonAsync<JsonElement>($"/api/feedback/program/flags/{flagId}");
        Assert.Equal(comment, opened.GetProperty("comment").GetString());
        Assert.Equal(invitation, opened.GetProperty("invitationId").GetGuid());
        Assert.Equal(await UserNameAsync(match.Student), opened.GetProperty("menteeName").GetString());
        Assert.Equal(await UserNameAsync(match.Mentor), opened.GetProperty("mentorName").GetString());
        var viewed = Assert.Single(opened.GetProperty("accessLog").EnumerateArray());
        Assert.Equal(adminName, viewed.GetProperty("administratorName").GetString());
        Assert.Equal("FlaggedCommentViewed", viewed.GetProperty("action").GetString());

        // A flag stays open until an administrator reviews it.
        application.Clock.Now = application.Clock.Now.AddDays(30);
        await application.DispatchAsync();
        using var reviewed = await admin.PostAsJsonAsync($"/api/feedback/program/flags/{flagId}/review",
            new { note = "Called the mentee and opened a conduct case." });
        Assert.Equal(HttpStatusCode.OK, reviewed.StatusCode);
        var review = await reviewed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Reviewed", review.GetProperty("status").GetString());
        Assert.Equal(adminName, review.GetProperty("reviewedBy").GetString());
        Assert.Equal("Called the mentee and opened a conduct case.", review.GetProperty("reviewNote").GetString());
        Assert.Equal(["FlaggedCommentViewed", "FlaggedCommentReviewed"],
            review.GetProperty("accessLog").EnumerateArray().Select(entry => entry.GetProperty("action").GetString()));
        using var again = await admin.PostAsJsonAsync($"/api/feedback/program/flags/{flagId}/review", new { note = "Twice." });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        using var unknown = await admin.GetAsync($"/api/feedback/program/flags/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("Reviewed", Assert.Single(await admin.GetFromJsonAsync<JsonElement[]>("/api/feedback/program/flags") ?? [])
            .GetProperty("status").GetString());
    }

    [Fact]
    public async Task The_comment_summary_sends_the_model_only_redacted_comment_text_and_is_labelled_ai_generated()
    {
        await using var application = new ProgramFeedbackApplication();
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        using var named = application.CreateSession();
        using (var registered = await named.PostAsJsonAsync("/api/identity/register", new
        {
            username = "jordanlee42", recoveryEmail = $"named-{Guid.NewGuid():N}@example.test",
            password = "Synthetic!Pilot2026", confirmPassword = "Synthetic!Pilot2026", role = "Mentor"
        }))
            registered.EnsureSuccessStatusCode();
        var matches = new List<AssignedMatch>();
        for (var index = 0; index < 3; index++)
            matches.Add(await AssignedMatchAsync(application));
        foreach (var match in matches)
            await ReportAsync(match.Mentor, "Completion");
        await application.DispatchAsync();
        var mentorEmail = await UserNameAsync(matches[0].Mentor);
        string[] comments =
        [
            "Call me on 919-555-0142 if you want more detail.",
            $"Email me at {mentorEmail} about scheduling.",
            "jordanlee42 gave great career guidance.",
            "More hands-on practice would help.",
        ];
        for (var index = 0; index < comments.Length; index++)
            await SubmitOnlySurveyAsync(index % 2 == 0 ? matches[index / 2].Student : matches[index / 2].Mentor,
                new ProgramAnswers(4, 4, 4, true, comments[index]));

        using var tooFew = await admin.PostAsync("/api/feedback/program/summary", null);
        Assert.Equal(HttpStatusCode.Conflict, tooFew.StatusCode);
        Assert.Empty(application.Summaries.Received);

        await SubmitOnlySurveyAsync(matches[2].Student, new ProgramAnswers(5, 5, 5, true, "Scheduling was easy."));
        await SubmitOnlySurveyAsync(matches[2].Mentor, new ProgramAnswers(5, 5, 5, true, null));
        using var created = await admin.PostAsync("/api/feedback/program/summary", null);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var summary = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(summary.GetProperty("aiGenerated").GetBoolean());
        Assert.Equal("recording-summary-v1", summary.GetProperty("modelVersion").GetString());
        Assert.Equal(5, summary.GetProperty("commentCount").GetInt32());
        Assert.Equal(3, summary.GetProperty("redactionCount").GetInt32());
        Assert.Equal(["Recorded theme"], summary.GetProperty("themes").EnumerateArray().Select(theme => theme.GetString()));

        var sent = Assert.Single(application.Summaries.Received);
        Assert.Equal(5, sent.Count);
        var text = string.Join("\n", sent);
        Assert.DoesNotContain("919-555-0142", text);
        Assert.DoesNotContain(mentorEmail, text);
        Assert.DoesNotContain("jordanlee42", text);
        Assert.Contains("Call me on [phone removed] if you want more detail.", sent);
        Assert.Contains("Email me at [email removed] about scheduling.", sent);
        Assert.Contains("[name removed] gave great career guidance.", sent);
        Assert.Contains("More hands-on practice would help.", sent);

        foreach (var client in new[] { matches[0].Mentor, matches[0].Student })
        {
            using var denied = await client.PostAsync("/api/feedback/program/summary", null);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }

        foreach (var match in matches)
            match.Dispose();
    }

    private static async Task<Guid> SubmitOnlySurveyAsync(HttpClient client, ProgramAnswers answers)
    {
        var invitation = Assert.Single(await SurveysAsync(client)).GetProperty("id").GetGuid();
        using var submitted = await SubmitAsync(client, invitation, answers);
        submitted.EnsureSuccessStatusCode();
        return invitation;
    }

    internal sealed record ProgramAnswers(int ProgramRating, int? MatchSatisfaction, int CareerGoals,
        bool WouldRecommend, string? Comments);

    private static Task<HttpResponseMessage> SubmitAsync(HttpClient client, Guid invitationId, ProgramAnswers answers) =>
        client.PostAsJsonAsync($"/api/feedback/program/{invitationId}/response", answers);

    private static async Task ReportAsync(HttpClient mentor, string change)
    {
        using var reported = await mentor.PostAsJsonAsync("/api/mentor-participation", new { change });
        reported.EnsureSuccessStatusCode();
    }

    private static async Task<JsonElement[]> SurveysAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement[]>("/api/feedback/program"))!;

    private static async Task<JsonElement[]> NotificationsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement[]>("/api/notifications"))!;

    private sealed class ProgramFeedbackApplication : PilotApplication
    {
        internal TestClock Clock { get; } = new();

        internal RecordingSummaryProvider Summaries { get; } = new();

        protected override void ConfigureServices(IServiceCollection services)
        {
            services.AddSingleton<TimeProvider>(Clock);
            services.AddSingleton<IBobCommentSummaryProvider>(Summaries);
            services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme,
                options => options.TimeProvider = TimeProvider.System);
        }

        internal async Task DispatchAsync()
        {
            using var scope = Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ProgramFeedbackDispatcher>().RunAsync(CancellationToken.None);
        }
    }

    // Stands in for Bob's configured model and records exactly what would leave the application.
    internal sealed class RecordingSummaryProvider : IBobCommentSummaryProvider
    {
        internal System.Collections.Concurrent.ConcurrentQueue<IReadOnlyList<string>> Received { get; } = new();

        public string Version => "recording-summary-v1";

        public Task<CommentSummaryDraft> SummarizeAsync(IReadOnlyList<string> redactedComments,
            CancellationToken cancellationToken)
        {
            Received.Enqueue(redactedComments.ToArray());
            return Task.FromResult(new CommentSummaryDraft(["Recorded theme"], redactedComments.Count, 0, 0));
        }
    }

    internal sealed class TestClock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
