using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using static TalentPipeline.Api.Tests.ParticipationAnalyticsTests;

namespace TalentPipeline.Api.Tests;

public sealed class ApplicationReferralAnalyticsTests
{
    private const string ReportPath = "/api/analytics/participation";
    private static readonly byte[] PdfResume = Encoding.ASCII.GetBytes("%PDF-1.4\nSynthetic resume for analytics\n%%EOF\n");

    [Fact]
    public async Task Pipeline_counts_confirmed_applications_and_each_referral_stage_from_its_source_records()
    {
        await using var application = NewApplication();
        var clock = new TestClock();
        await using var host = UseClock(application, clock);
        using var admin = await SignInAsync(host, "IbmProgramAdministrator");
        var (mentee, mentor) = await MatchedPairAsync(host, admin);
        var postings = new List<Guid>();
        for (var index = 0; index < 7; index++)
            postings.Add(await PublishPostingAsync(admin));

        // Shortlists and a visit without confirmation are not applications.
        using (var visitor = await SignInAsync(host, "Student"))
        foreach (var posting in postings)
            await ShortlistAsync(visitor, posting);
        foreach (var posting in postings)
            await ShortlistAsync(mentee, posting);
        foreach (var posting in postings.Take(6))
            await ReadSuccessAsync(await mentee.PostAsJsonAsync($"/api/opportunities/{posting}/confirm-submission",
                new { submitted = true }));

        var requests = new List<Guid>();
        foreach (var posting in postings)
            requests.Add(await SendReferralAsync(mentee, posting));
        clock.Now = clock.Now.AddDays(7);
        foreach (var request in requests.Take(6))
            await ReadSuccessAsync(await mentor.PostAsync($"/api/referrals/{request}/approve", null));
        // A second approval after a question is the same request reaching the same stage.
        await ReadSuccessAsync(await mentor.PostAsJsonAsync($"/api/referrals/{requests[5]}/request-information",
            new { message = "Which team?" }));
        await ReadSuccessAsync(await mentee.PostAsJsonAsync($"/api/referrals/{requests[5]}/reply",
            new { message = "Data platform." }));
        await ReadSuccessAsync(await mentor.PostAsync($"/api/referrals/{requests[5]}/approve", null));
        foreach (var request in requests.Take(5))
            await ReadSuccessAsync(await mentor.PostAsync($"/api/referrals/{request}/record-submission", null));
        await ReadSuccessAsync(await mentor.PostAsJsonAsync($"/api/referrals/{requests[6]}/decline", new { }));

        var report = await ReadSuccessAsync(await admin.PostAsync(ReportPath + "/refresh", null));
        Assert.Equal(6, Metric(report, "confirmedApplications"));
        Assert.Equal(7, Metric(report, "referralRequests"));
        Assert.Equal(6, Metric(report, "referralApprovals"));
        Assert.Equal(5, Metric(report, "referralSubmissions"));
        Assert.Equal(["confirmedApplications", "referralRequests", "referralApprovals", "referralSubmissions"],
            report.GetProperty("metrics").EnumerateArray()
                .Where(metric => metric.GetProperty("section").GetString() == "pipeline")
                .Select(metric => metric.GetProperty("key").GetString()));

        // Each stage is dated when it happened, so a date filter separates requests from later decisions.
        var secondWeek = DateOnly.FromDateTime(clock.Now.UtcDateTime).ToString("yyyy-MM-dd");
        var later = await admin.GetFromJsonAsync<JsonElement>($"{ReportPath}?from={secondWeek}");
        Assert.Equal(0, Metric(later, "referralRequests"));
        Assert.Equal(6, Metric(later, "referralApprovals"));
        Assert.Equal(5, Metric(later, "referralSubmissions"));
        var trend = later.GetProperty("trends").EnumerateArray()
            .Single(item => item.GetProperty("key").GetString() == "referralApprovals").GetProperty("points");
        Assert.Equal([6], trend.EnumerateArray().Select(point => CountValue(point.GetProperty("count"))));

        // Referral stages belong to the mentee, so a mentor-only view has none and reveals nothing by difference.
        var mentorsOnly = await admin.GetFromJsonAsync<JsonElement>(ReportPath + "?role=Mentor");
        Assert.Equal(0, Metric(mentorsOnly, "referralRequests"));
        Assert.Equal(0, Metric(mentorsOnly, "referralSubmissions"));
    }

    [Fact]
    public async Task Small_referral_stages_are_withheld_in_the_report_and_the_export()
    {
        await using var application = NewApplication();
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        var (mentee, mentor) = await MatchedPairAsync(application, admin);
        var requests = new List<Guid>();
        for (var index = 0; index < 5; index++)
        {
            var posting = await PublishPostingAsync(admin);
            await ShortlistAsync(mentee, posting);
            requests.Add(await SendReferralAsync(mentee, posting));
        }

        foreach (var request in requests.Take(2))
            await ReadSuccessAsync(await mentor.PostAsync($"/api/referrals/{request}/approve", null));
        await ReadSuccessAsync(await mentor.PostAsync($"/api/referrals/{requests[0]}/record-submission", null));

        var report = await ReadSuccessAsync(await admin.PostAsync(ReportPath + "/refresh", null));
        Assert.Equal(5, Metric(report, "referralRequests"));
        Assert.Null(Metric(report, "referralApprovals"));
        Assert.Null(Metric(report, "referralSubmissions"));
        Assert.Equal(0, Metric(report, "confirmedApplications"));

        using var export = await admin.GetAsync(ReportPath + "/export");
        export.EnsureSuccessStatusCode();
        var rows = (await export.Content.ReadAsStringAsync()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(',')).ToArray();
        Assert.Contains(rows, row => row is ["metric", "referralRequests", _, _, "5"]);
        Assert.Contains(rows, row => row is ["metric", "referralApprovals", _, _, "<5"]);
        Assert.Contains(rows, row => row is ["metric", "referralSubmissions", _, _, "<5"]);
        Assert.Contains(rows, row => row[0] == "trend" && row[1] == "referralSubmissions" && row[4] == "<5");
    }

    [Fact]
    public async Task Submissions_recorded_without_a_separate_approval_still_count_as_approved()
    {
        await using var application = NewApplication();
        var clock = new TestClock();
        await using var host = UseClock(application, clock);
        using var admin = await SignInAsync(host, "IbmProgramAdministrator");
        var (mentee, mentor) = await MatchedPairAsync(host, admin);
        var requests = new List<Guid>();
        for (var index = 0; index < 5; index++)
        {
            var posting = await PublishPostingAsync(admin);
            await ShortlistAsync(mentee, posting);
            requests.Add(await SendReferralAsync(mentee, posting));
        }

        foreach (var request in requests)
            await ReadSuccessAsync(await mentor.PostAsync($"/api/referrals/{request}/record-submission", null));

        // The funnel never narrows the wrong way: every submitted referral was approved first.
        var report = await ReadSuccessAsync(await admin.PostAsync(ReportPath + "/refresh", null));
        Assert.Equal(5, Metric(report, "referralRequests"));
        Assert.Equal(5, Metric(report, "referralApprovals"));
        Assert.Equal(5, Metric(report, "referralSubmissions"));
        mentee.Dispose();
        mentor.Dispose();
    }

    private static PilotApplication NewApplication() =>
        new(null, new Dictionary<string, string?> { ["Pilot:Referrals:MaxOpenRequests"] = "10" });

    /// <summary>A mentee with an approved profile assigned to one mentor through the matching workflow.</summary>
    private static async Task<(HttpClient Mentee, HttpClient Mentor)> MatchedPairAsync(
        WebApplicationFactory<Program> host, HttpClient admin)
    {
        var mentee = await SignInAsync(host, "Student");
        await MatchingTests.ApproveProfileAsync(mentee, MatchingTests.FixedMentee);
        var requestId = (await ReadSuccessAsync(await mentee.PostAsync("/api/matching/request", null)))
            .GetProperty("requestId").GetGuid();
        var mentor = await SignInAsync(host, "Mentor");
        await MatchingTests.SaveMentorAsync(mentor, MatchingTests.Mentor());
        var ranking = (await MatchingTests.RankAsync(admin, requestId)).GetProperty("ranking");
        var candidate = Assert.Single(ranking.GetProperty("candidates").EnumerateArray());
        await ReadSuccessAsync(await admin.PostAsJsonAsync($"/api/matching/requests/{requestId}/assignment", new
        {
            rankingId = ranking.GetProperty("rankingId").GetGuid(),
            mentorId = candidate.GetProperty("mentorId").GetGuid(),
            reason = "Analytics test pairing."
        }));
        return (mentee, mentor);
    }

    private static async Task<Guid> PublishPostingAsync(HttpClient admin)
    {
        var created = await ReadSuccessAsync(await admin.PostAsJsonAsync("/api/opportunities", new
        {
            title = "Research Intern",
            type = "internship",
            businessUnit = "Research",
            location = "Raleigh",
            workMode = "remote",
            term = "Summer 2027",
            deadline = DateTime.UtcNow.AddDays(60).ToString("yyyy-MM-dd"),
            postingUrl = "https://www.ibm.com/careers/" + Guid.NewGuid().ToString("N"),
            description = "Work with the research team on learning models.",
            interestTags = new[] { "Research" },
            requiredQualifications = new[] { "Python" },
            preferredQualifications = Array.Empty<string>()
        }));
        return created.GetProperty("id").GetGuid();
    }

    private static async Task ShortlistAsync(HttpClient mentee, Guid posting)
    {
        using var saved = await mentee.PostAsync($"/api/opportunities/{posting}/shortlist", null);
        saved.EnsureSuccessStatusCode();
    }

    private static async Task<Guid> SendReferralAsync(HttpClient mentee, Guid posting)
    {
        using var body = new MultipartFormDataContent();
        body.Add(new StringContent(posting.ToString()), "opportunityId");
        body.Add(new StringContent("Could you refer me?"), "note");
        var file = new ByteArrayContent(PdfResume);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        body.Add(file, "file", "resume.pdf");
        using var sent = await mentee.PostAsync("/api/referrals", body);
        Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
        return (await sent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }
}
