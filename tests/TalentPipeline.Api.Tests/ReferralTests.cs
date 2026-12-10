using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using TalentPipeline.Referrals;
using static TalentPipeline.Api.Tests.MatchingTests;

namespace TalentPipeline.Api.Tests;

// Each test owns a database so the recommendation list contains only that test's mentors.
public sealed class ReferralTests
{
    private static readonly byte[] PdfResume = Encoding.ASCII.GetBytes("%PDF-1.4\nSynthetic resume for referral tests\n%%EOF\n");

    [Fact]
    public async Task A_matched_mentee_shares_a_saved_private_posting_and_resume_with_the_current_mentor()
    {
        await using var pair = await MatchedPair.CreateAsync();
        var postingId = await pair.SavePrivatePostingAsync(["Python", "Kubernetes"], ["SQL"]);
        await pair.ShortlistAsync(postingId);

        using var sent = await pair.SendReferralAsync(postingId, "I would value a referral to the data platform team.");

        Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
        var request = await sent.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("pending", request.GetProperty("status").GetString());
        var requestId = request.GetProperty("id").GetGuid();

        var inbox = await pair.Mentor.GetFromJsonAsync<JsonElement[]>("/api/referrals/inbox");
        var item = Assert.Single(inbox!);
        Assert.Equal(requestId, item.GetProperty("id").GetGuid());
        Assert.Equal("pending", item.GetProperty("status").GetString());
        Assert.Equal("I would value a referral to the data platform team.", item.GetProperty("note").GetString());
        Assert.Equal("Data Platform Intern", item.GetProperty("posting").GetProperty("title").GetString());
        var factor = item.GetProperty("matchFactor");
        // Python matched (2), Kubernetes missing (0) and SQL matched (1): 3 of 5 points.
        Assert.Equal(60, factor.GetProperty("percentage").GetInt32());
        Assert.Equal(["Python", "SQL"], Strings(factor.GetProperty("matched")));
        Assert.Equal(["Kubernetes"], Strings(factor.GetProperty("missing")));
        Assert.True(item.GetProperty("attachment").GetProperty("isAvailable").GetBoolean());

        using var download = await pair.Mentor.GetAsync($"/api/referrals/{requestId}/attachment");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(PdfResume, await download.Content.ReadAsByteArrayAsync());
        Assert.Equal("application/pdf", download.Content.Headers.ContentType?.MediaType);

        var tracker = await pair.Mentee.GetFromJsonAsync<JsonElement[]>("/api/opportunities/tracker");
        var application = Assert.Single(tracker!);
        Assert.Equal("referral_requested", application.GetProperty("status").GetString());
        Assert.Equal(["saved", "referral_requested"], application.GetProperty("history").EnumerateArray()
            .Select(entry => entry.GetProperty("status").GetString()!).ToArray());

        Assert.Single(pair.Application.Mailbox.To(pair.MentorEmail));
        var notifications = await pair.Mentor.GetFromJsonAsync<JsonElement[]>("/api/notifications");
        Assert.Contains(notifications!, n => n.GetProperty("kind").GetString() == "ReferralRequested");
    }

    [Fact]
    public async Task The_mentor_asks_for_details_approves_and_records_the_external_referral()
    {
        await using var pair = await MatchedPair.CreateAsync();
        var requestId = await pair.SendSavedPrivateReferralAsync();

        using var asked = await pair.Mentor.PostAsJsonAsync($"/api/referrals/{requestId}/request-information",
            new { message = "Which team are you most interested in?" });
        Assert.Equal(HttpStatusCode.OK, asked.StatusCode);
        Assert.Equal("more_info_requested", await StatusAsync(asked));
        // On hold until the mentee replies.
        using var tooEarly = await pair.Mentor.PostAsync($"/api/referrals/{requestId}/approve", null);
        Assert.Equal(HttpStatusCode.Conflict, tooEarly.StatusCode);

        using var replied = await pair.Mentee.PostAsJsonAsync($"/api/referrals/{requestId}/reply",
            new { message = "The data platform team." });
        Assert.Equal("pending", await StatusAsync(replied));
        using var approved = await pair.Mentor.PostAsync($"/api/referrals/{requestId}/approve", null);
        Assert.Equal("approved", await StatusAsync(approved));
        using var submitted = await pair.Mentor.PostAsync($"/api/referrals/{requestId}/record-submission", null);
        Assert.Equal("referral_submitted", await StatusAsync(submitted));
        using var again = await pair.Mentor.PostAsync($"/api/referrals/{requestId}/record-submission", null);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);

        var request = Assert.Single((await pair.Mentee.GetFromJsonAsync<JsonElement>("/api/referrals"))
            .GetProperty("requests").EnumerateArray());
        Assert.Equal(["requested", "more_info_requested", "info_provided", "approved", "referral_submitted"],
            request.GetProperty("history").EnumerateArray().Select(e => e.GetProperty("event").GetString()!).ToArray());
        Assert.Equal(["Which team are you most interested in?", "The data platform team."], request.GetProperty("history")
            .EnumerateArray().Where(e => e.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String)
            .Select(e => e.GetProperty("message").GetString()!).ToArray());
        Assert.False(request.GetProperty("mentorHasAccess").GetBoolean());

        var application = Assert.Single((await pair.Mentee.GetFromJsonAsync<JsonElement[]>("/api/opportunities/tracker"))!);
        Assert.Equal("referral_received", application.GetProperty("status").GetString());
        // The mentor's question and approval are part of the application's history too.
        Assert.Equal(["saved", "referral_requested", "referral_more_info_requested", "referral_approved", "referral_received"],
            ApplicationHistory(application));
        var notices = await pair.Mentee.GetFromJsonAsync<JsonElement[]>("/api/notifications");
        Assert.Equal(3, notices!.Count(n => n.GetProperty("kind").GetString() == "ReferralUpdated"));
    }

    [Fact]
    public async Task Recording_a_submission_straight_from_pending_also_records_the_approval()
    {
        await using var pair = await MatchedPair.CreateAsync();
        var requestId = await pair.SendSavedPrivateReferralAsync();

        using var submitted = await pair.Mentor.PostAsync($"/api/referrals/{requestId}/record-submission", null);

        Assert.Equal("referral_submitted", await StatusAsync(submitted));
        var request = Assert.Single((await pair.Mentee.GetFromJsonAsync<JsonElement>("/api/referrals"))
            .GetProperty("requests").EnumerateArray());
        Assert.Equal(["requested", "approved", "referral_submitted"],
            request.GetProperty("history").EnumerateArray().Select(e => e.GetProperty("event").GetString()!).ToArray());
        var application = Assert.Single((await pair.Mentee.GetFromJsonAsync<JsonElement[]>("/api/opportunities/tracker"))!);
        Assert.Equal(["saved", "referral_requested", "referral_approved", "referral_received"],
            ApplicationHistory(application));
    }

    [Fact]
    public async Task A_declined_request_keeps_the_reason_and_returns_the_application_to_its_earlier_status()
    {
        await using var pair = await MatchedPair.CreateAsync();
        var postingId = await pair.SavePrivatePostingAsync(["Python"], []);
        await pair.ShortlistAsync(postingId);
        using var confirmed = await pair.Mentee.PostAsJsonAsync($"/api/opportunities/{postingId}/confirm-submission",
            new { submitted = true });
        confirmed.EnsureSuccessStatusCode();
        using var sent = await pair.SendReferralAsync(postingId, "Could you refer me?");
        var requestId = (await sent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using var badReason = await pair.Mentor.PostAsJsonAsync($"/api/referrals/{requestId}/decline",
            new { reason = "no_thanks" });
        Assert.Equal(HttpStatusCode.BadRequest, badReason.StatusCode);
        using var declined = await pair.Mentor.PostAsJsonAsync($"/api/referrals/{requestId}/decline",
            new { reason = "outside_my_area", message = "Ask me again for a data role next term." });
        Assert.Equal("declined", await StatusAsync(declined));

        var request = Assert.Single((await pair.Mentee.GetFromJsonAsync<JsonElement>("/api/referrals"))
            .GetProperty("requests").EnumerateArray());
        Assert.Equal("outside_my_area", request.GetProperty("declineReason").GetString());
        Assert.Equal("Ask me again for a data role next term.",
            request.GetProperty("history")[1].GetProperty("message").GetString());
        var application = Assert.Single((await pair.Mentee.GetFromJsonAsync<JsonElement[]>("/api/opportunities/tracker"))!);
        Assert.Equal("applied", application.GetProperty("status").GetString());
        Assert.Equal(["saved", "applied", "referral_requested", "applied"], ApplicationHistory(application));

        // A closed request no longer blocks a new request for the same opportunity.
        using var resent = await pair.SendReferralAsync(postingId, "I added the data role you suggested.");
        Assert.Equal(HttpStatusCode.Created, resent.StatusCode);
    }

    [Fact]
    public async Task Requests_need_a_current_mentor_and_a_tracked_opportunity()
    {
        await using var application = new PilotApplication();
        using var unmatched = await SignInAsync(application, "Student");
        var postingId = await SavePrivatePostingAsync(unmatched);
        using var shortlisted = await unmatched.PostAsync($"/api/opportunities/{postingId}/shortlist", null);
        shortlisted.EnsureSuccessStatusCode();

        using var noMentor = await MatchedPair.SendReferralAsync(unmatched, postingId, "Please refer me.", PdfResume, "resume.pdf");
        Assert.Equal(HttpStatusCode.Conflict, noMentor.StatusCode);
        var overview = await unmatched.GetFromJsonAsync<JsonElement>("/api/referrals");
        Assert.False(overview.GetProperty("hasCurrentMentor").GetBoolean());

        await using var pair = await MatchedPair.CreateAsync();
        var untracked = await pair.SavePrivatePostingAsync(["Python"], []);
        using var notTracked = await pair.SendReferralAsync(untracked, "Please refer me.");
        Assert.Equal(HttpStatusCode.Conflict, notTracked.StatusCode);
        Assert.Equal("Save this opportunity or confirm your application before requesting a referral.",
            (await notTracked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
        using var unknown = await pair.SendReferralAsync(Guid.NewGuid(), "Please refer me.");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        // Another mentee's private posting is not visible to this mentee.
        using var someoneElses = await pair.SendReferralAsync(postingId, "Please refer me.");
        Assert.Equal(HttpStatusCode.NotFound, someoneElses.StatusCode);
    }

    [Fact]
    public async Task Mentees_keep_one_open_request_per_opportunity_within_the_configured_limit()
    {
        await using var pair = await MatchedPair.CreateAsync(new() { ["Pilot:Referrals:MaxOpenRequests"] = "2" });
        var first = await pair.SavePrivatePostingAsync(["Python"], []);
        var second = await pair.SavePrivatePostingAsync(["SQL"], []);
        var third = await pair.SavePrivatePostingAsync(["AWS"], []);
        foreach (var posting in new[] { first, second, third })
            await pair.ShortlistAsync(posting);

        using var sent = await pair.SendReferralAsync(first, "First request.");
        Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
        using var duplicate = await pair.SendReferralAsync(first, "Again.");
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("You already have an open referral request for this opportunity.",
            (await duplicate.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
        using var secondSent = await pair.SendReferralAsync(second, "Second request.");
        Assert.Equal(HttpStatusCode.Created, secondSent.StatusCode);
        using var overLimit = await pair.SendReferralAsync(third, "Third request.");
        Assert.Equal(HttpStatusCode.Conflict, overLimit.StatusCode);

        var overview = await pair.Mentee.GetFromJsonAsync<JsonElement>("/api/referrals");
        Assert.Equal(2, overview.GetProperty("openLimit").GetInt32());
        Assert.Equal(2, overview.GetProperty("openCount").GetInt32());

        var firstId = (await sent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var withdrawn = await pair.Mentee.PostAsync($"/api/referrals/{firstId}/withdraw", null);
        Assert.Equal("withdrawn", await StatusAsync(withdrawn));
        using var afterWithdrawal = await pair.SendReferralAsync(third, "Third request.");
        Assert.Equal(HttpStatusCode.Created, afterWithdrawal.StatusCode);
    }

    [Fact]
    public async Task Only_pdf_or_docx_resumes_and_a_short_note_are_accepted()
    {
        await using var pair = await MatchedPair.CreateAsync();
        var postingId = await pair.SavePrivatePostingAsync(["Python"], []);
        await pair.ShortlistAsync(postingId);

        using var text = await pair.SendReferralAsync(postingId, "Note.", Encoding.UTF8.GetBytes("Skills: Python"), "resume.txt");
        Assert.Equal(HttpStatusCode.BadRequest, text.StatusCode);
        using var disguised = await pair.SendReferralAsync(postingId, "Note.", Encoding.UTF8.GetBytes("not a pdf"), "resume.pdf");
        Assert.Equal(HttpStatusCode.BadRequest, disguised.StatusCode);
        using var longNote = await pair.SendReferralAsync(postingId, new string('a', 1001));
        Assert.Equal(HttpStatusCode.BadRequest, longNote.StatusCode);
        using var docx = await pair.SendReferralAsync(postingId, "Note.", [0x50, 0x4B, 0x03, 0x04, 0x14, 0x00], "resume.docx");
        Assert.Equal(HttpStatusCode.Created, docx.StatusCode);
    }

    [Fact]
    public async Task Only_the_current_mentor_sees_an_open_request_and_its_resume()
    {
        await using var pair = await MatchedPair.CreateAsync();
        var requestId = await pair.SendSavedPrivateReferralAsync();
        var (other, _, _) = await MatchedPair.NewMentorAsync(pair.Application);
        using var admin = await SignInAsync(pair.Application, "IbmProgramAdministrator");

        Assert.Empty((await other.GetFromJsonAsync<JsonElement[]>("/api/referrals/inbox"))!);
        using var otherDownload = await other.GetAsync($"/api/referrals/{requestId}/attachment");
        Assert.Equal(HttpStatusCode.NotFound, otherDownload.StatusCode);
        using var otherApprove = await other.PostAsync($"/api/referrals/{requestId}/approve", null);
        Assert.Equal(HttpStatusCode.NotFound, otherApprove.StatusCode);
        using var adminDownload = await admin.GetAsync($"/api/referrals/{requestId}/attachment");
        Assert.Equal(HttpStatusCode.Forbidden, adminDownload.StatusCode);
        using var mentorBoard = await pair.Mentor.GetAsync("/api/opportunities");
        Assert.Equal(HttpStatusCode.Forbidden, mentorBoard.StatusCode);
        using var ownDownload = await pair.Mentee.GetAsync($"/api/referrals/{requestId}/attachment");
        Assert.Equal(HttpStatusCode.OK, ownDownload.StatusCode);

        // Once the request closes the mentor keeps its status history but loses the posting, note, and resume.
        using var submitted = await pair.Mentor.PostAsync($"/api/referrals/{requestId}/record-submission", null);
        submitted.EnsureSuccessStatusCode();
        var closed = Assert.Single((await pair.Mentor.GetFromJsonAsync<JsonElement[]>("/api/referrals/inbox"))!);
        Assert.Equal("referral_submitted", closed.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, closed.GetProperty("posting").ValueKind);
        Assert.Equal(JsonValueKind.Null, closed.GetProperty("note").ValueKind);
        Assert.Equal(JsonValueKind.Null, closed.GetProperty("attachment").ValueKind);
        // Requested, the approval implied by recording the submission, and the submission.
        Assert.Equal(3, closed.GetProperty("history").GetArrayLength());
        using var closedDownload = await pair.Mentor.GetAsync($"/api/referrals/{requestId}/attachment");
        Assert.Equal(HttpStatusCode.NotFound, closedDownload.StatusCode);
        other.Dispose();
    }

    [Fact]
    public async Task Ending_the_assignment_revokes_the_departing_mentor_and_leaves_a_new_request_to_the_mentee()
    {
        await using var pair = await MatchedPair.CreateAsync();
        var postingId = await pair.SavePrivatePostingAsync(["Python"], []);
        await pair.ShortlistAsync(postingId);
        using var sent = await pair.SendReferralAsync(postingId, "Could you refer me?");
        var requestId = (await sent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        await pair.EndAssignmentAsync();

        Assert.Empty((await pair.Mentor.GetFromJsonAsync<JsonElement[]>("/api/referrals/inbox"))!);
        using var download = await pair.Mentor.GetAsync($"/api/referrals/{requestId}/attachment");
        Assert.Equal(HttpStatusCode.NotFound, download.StatusCode);
        using var approve = await pair.Mentor.PostAsync($"/api/referrals/{requestId}/approve", null);
        Assert.Equal(HttpStatusCode.NotFound, approve.StatusCode);

        var overview = await pair.Mentee.GetFromJsonAsync<JsonElement>("/api/referrals");
        Assert.False(overview.GetProperty("hasCurrentMentor").GetBoolean());
        var expired = Assert.Single(overview.GetProperty("requests").EnumerateArray());
        Assert.Equal("expired", expired.GetProperty("status").GetString());
        Assert.False(expired.GetProperty("mentorHasAccess").GetBoolean());
        Assert.Equal("mentor_access_ended", Events(expired).Last());
        var application = Assert.Single((await pair.Mentee.GetFromJsonAsync<JsonElement[]>("/api/opportunities/tracker"))!);
        Assert.Equal(["saved", "referral_requested", "saved"], ApplicationHistory(application));

        // The replacement mentor sees nothing until the mentee chooses to send a new request.
        var (replacement, replacementId, _) = await MatchedPair.NewMentorAsync(pair.Application);
        await MatchedPair.AssignAsync(pair.Application, pair.MatchRequestId, replacementId);
        Assert.Empty((await replacement.GetFromJsonAsync<JsonElement[]>("/api/referrals/inbox"))!);
        using var oldForReplacement = await replacement.GetAsync($"/api/referrals/{requestId}/attachment");
        Assert.Equal(HttpStatusCode.NotFound, oldForReplacement.StatusCode);

        using var resent = await pair.SendReferralAsync(postingId, "Could you refer me instead?");
        Assert.Equal(HttpStatusCode.Created, resent.StatusCode);
        var item = Assert.Single((await replacement.GetFromJsonAsync<JsonElement[]>("/api/referrals/inbox"))!);
        Assert.Equal("Could you refer me instead?", item.GetProperty("note").GetString());
        Assert.Empty((await pair.Mentor.GetFromJsonAsync<JsonElement[]>("/api/referrals/inbox"))!);
        replacement.Dispose();
    }

    [Fact]
    public async Task The_mentee_can_remove_the_encrypted_resume_and_keep_the_request_history()
    {
        await using var pair = await MatchedPair.CreateAsync();
        var requestId = await pair.SendSavedPrivateReferralAsync();
        // Encryption at rest is only observable in storage.
        var stored = await pair.QueryAsync<byte[]>(
            "SELECT Ciphertext FROM dbo.ReferralAttachmentPayloads WHERE RequestId = @id", requestId);
        Assert.NotNull(stored);
        Assert.DoesNotContain("Synthetic resume", Encoding.ASCII.GetString(stored!));

        using var removed = await pair.Mentee.DeleteAsync($"/api/referrals/{requestId}/attachment");
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        var request = await removed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("pending", request.GetProperty("status").GetString());
        Assert.False(request.GetProperty("attachment").GetProperty("isAvailable").GetBoolean());
        Assert.Equal("mentee", request.GetProperty("attachment").GetProperty("deletionReason").GetString());
        Assert.Equal(["requested", "attachment_deleted"], Events(request));
        Assert.Null(await pair.QueryAsync<byte[]>(
            "SELECT Ciphertext FROM dbo.ReferralAttachmentPayloads WHERE RequestId = @id", requestId));

        using var repeated = await pair.Mentee.DeleteAsync($"/api/referrals/{requestId}/attachment");
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(["requested", "attachment_deleted"], Events(await repeated.Content.ReadFromJsonAsync<JsonElement>()));
        using var mentorDownload = await pair.Mentor.GetAsync($"/api/referrals/{requestId}/attachment");
        Assert.Equal(HttpStatusCode.NotFound, mentorDownload.StatusCode);
        var item = Assert.Single((await pair.Mentor.GetFromJsonAsync<JsonElement[]>("/api/referrals/inbox"))!);
        Assert.False(item.GetProperty("attachment").GetProperty("isAvailable").GetBoolean());
        using var approved = await pair.Mentor.PostAsync($"/api/referrals/{requestId}/approve", null);
        Assert.Equal("approved", await StatusAsync(approved));
    }

    [Fact]
    public async Task Resumes_are_deleted_90_days_after_the_request_closes_and_the_job_is_safe_to_rerun()
    {
        await using var pair = await MatchedPair.CreateAsync();
        var oldRequest = await pair.SendSavedPrivateReferralAsync();
        var recentRequest = await pair.SendSavedPrivateReferralAsync();
        var openRequest = await pair.SendSavedPrivateReferralAsync();
        foreach (var id in new[] { oldRequest, recentRequest })
        {
            using var withdrawn = await pair.Mentee.PostAsync($"/api/referrals/{id}/withdraw", null);
            withdrawn.EnsureSuccessStatusCode();
        }
        await pair.QueryAsync<int>(
            "UPDATE dbo.ReferralRequests SET ClosedAt = DATEADD(day, -91, SYSDATETIMEOFFSET()) WHERE Id = @id; SELECT 0;",
            oldRequest);

        for (var run = 0; run < 2; run++)
        {
            await using var scope = pair.Application.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ReferralRetentionJob>().RunAsync(CancellationToken.None);
        }

        var requests = (await pair.Mentee.GetFromJsonAsync<JsonElement>("/api/referrals")).GetProperty("requests")
            .EnumerateArray().ToDictionary(r => r.GetProperty("id").GetGuid());
        var deleted = requests[oldRequest];
        Assert.Equal("withdrawn", deleted.GetProperty("status").GetString());
        Assert.Equal("retention", deleted.GetProperty("attachment").GetProperty("deletionReason").GetString());
        Assert.Equal(["requested", "withdrawn", "attachment_deleted"], Events(deleted));
        var recent = requests[recentRequest];
        Assert.True(recent.GetProperty("attachment").GetProperty("isAvailable").GetBoolean());
        Assert.Equal(recent.GetProperty("closedAt").GetDateTimeOffset().AddDays(90),
            recent.GetProperty("attachment").GetProperty("deleteAfter").GetDateTimeOffset());
        Assert.True(requests[openRequest].GetProperty("attachment").GetProperty("isAvailable").GetBoolean());
        Assert.Equal(2, await pair.QueryAsync<int>(
            "SELECT COUNT(*) FROM dbo.ReferralAttachmentPayloads WHERE RequestId <> @id", oldRequest));
    }

    [Fact]
    public async Task Confirming_submission_during_a_referral_keeps_the_referral_stage()
    {
        await using var pair = await MatchedPair.CreateAsync();
        var postingId = await pair.SavePrivatePostingAsync(["Python"], []);
        await pair.ShortlistAsync(postingId);
        using var sent = await pair.SendReferralAsync(postingId, "Could you refer me?");
        var requestId = (await sent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using var confirmed = await pair.Mentee.PostAsJsonAsync($"/api/opportunities/{postingId}/confirm-submission",
            new { submitted = true });
        Assert.Equal("referral_requested", await StatusAsync(confirmed));

        using var declined = await pair.Mentor.PostAsJsonAsync($"/api/referrals/{requestId}/decline", new { });
        declined.EnsureSuccessStatusCode();
        var application = Assert.Single((await pair.Mentee.GetFromJsonAsync<JsonElement[]>("/api/opportunities/tracker"))!);
        Assert.Equal("applied", application.GetProperty("status").GetString());
        Assert.Equal(["saved", "referral_requested", "applied", "applied"], ApplicationHistory(application));
    }

    private static string[] Events(JsonElement request) => request.GetProperty("history").EnumerateArray()
        .Select(entry => entry.GetProperty("event").GetString()!).ToArray();

    private static async Task<string> StatusAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString()!;
    }

    private static string[] ApplicationHistory(JsonElement application) => application.GetProperty("history")
        .EnumerateArray().Select(entry => entry.GetProperty("status").GetString()!).ToArray();

    private static async Task<Guid> SavePrivatePostingAsync(HttpClient mentee)
    {
        using var created = await mentee.PostAsJsonAsync("/api/opportunities/private", new
        {
            title = "Data Platform Intern", type = "internship",
            postingUrl = "https://jobs.example.com/" + Guid.NewGuid().ToString("N"),
            description = "Build data tooling.", requiredQualifications = new[] { "Python" }
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static string[] Strings(JsonElement array) => array.EnumerateArray().Select(e => e.GetString()!).ToArray();

    /// <summary>A mentee with an approved profile assigned through the matching workflow to one mentor.</summary>
    private sealed class MatchedPair : IAsyncDisposable
    {
        private MatchedPair(PilotApplication application, HttpClient mentee, HttpClient mentor, Guid mentorId,
            string mentorEmail, Guid matchRequestId)
        {
            Application = application;
            Mentee = mentee;
            Mentor = mentor;
            MentorId = mentorId;
            MentorEmail = mentorEmail;
            MatchRequestId = matchRequestId;
        }

        public PilotApplication Application { get; }
        public HttpClient Mentee { get; }
        public HttpClient Mentor { get; }
        public Guid MentorId { get; }
        public string MentorEmail { get; }
        public Guid MatchRequestId { get; }

        public static async Task<MatchedPair> CreateAsync(Dictionary<string, string?>? settings = null)
        {
            var application = new PilotApplication(null, settings ?? []);
            var (mentee, requestId) = await ApprovedMenteeRequestAsync(application, FixedMentee);
            var (mentor, mentorId, email) = await NewMentorAsync(application);
            await AssignAsync(application, requestId, mentorId);
            return new MatchedPair(application, mentee, mentor, mentorId, email, requestId);
        }

        public static async Task<(HttpClient Client, Guid Id, string Email)> NewMentorAsync(PilotApplication application)
        {
            var mentor = application.CreateSession();
            var email = $"mentor-{Guid.NewGuid():N}@example.test";
            using var registered = await mentor.PostAsJsonAsync("/api/identity/register",
                new { recoveryEmail = email, password = "Synthetic!Pilot2026", confirmPassword = "Synthetic!Pilot2026", role = "Mentor" });
            registered.EnsureSuccessStatusCode();
            var mentorId = (await registered.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("userId").GetGuid();
            using var login = await mentor.PostAsJsonAsync("/api/identity/login",
                new { login = email, password = "Synthetic!Pilot2026" });
            login.EnsureSuccessStatusCode();
            await SaveMentorAsync(mentor, Mentor());
            return (mentor, mentorId, email);
        }

        public static async Task AssignAsync(PilotApplication application, Guid requestId, Guid mentorId)
        {
            using var admin = await SignInAsync(application, "IbmProgramAdministrator");
            var rankingId = (await RankAsync(admin, requestId)).GetProperty("ranking").GetProperty("rankingId").GetGuid();
            using var assigned = await admin.PostAsJsonAsync($"/api/matching/requests/{requestId}/assignment",
                new { rankingId, mentorId, reason = "Referral test pairing." });
            assigned.EnsureSuccessStatusCode();
        }

        public async Task<Guid> SavePrivatePostingAsync(string[] required, string[] preferred)
        {
            using var created = await Mentee.PostAsJsonAsync("/api/opportunities/private", new
            {
                title = "Data Platform Intern",
                type = "internship",
                postingUrl = "https://jobs.example.com/" + Guid.NewGuid().ToString("N"),
                description = "Build data tooling for retail analytics.",
                requiredQualifications = required,
                preferredQualifications = preferred
            });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }

        public async Task ShortlistAsync(Guid postingId)
        {
            using var saved = await Mentee.PostAsync($"/api/opportunities/{postingId}/shortlist", null);
            saved.EnsureSuccessStatusCode();
        }

        public async Task<Guid> SendSavedPrivateReferralAsync()
        {
            var postingId = await SavePrivatePostingAsync(["Python"], []);
            await ShortlistAsync(postingId);
            using var sent = await SendReferralAsync(postingId, "Could you refer me?");
            Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
            return (await sent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }

        public Task<HttpResponseMessage> SendReferralAsync(Guid opportunityId, string note, byte[]? resume = null,
            string fileName = "resume.pdf") => SendReferralAsync(Mentee, opportunityId, note, resume ?? PdfResume, fileName);

        public static async Task<HttpResponseMessage> SendReferralAsync(HttpClient client, Guid opportunityId, string note,
            byte[] resume, string fileName)
        {
            using var body = new MultipartFormDataContent();
            body.Add(new StringContent(opportunityId.ToString()), "opportunityId");
            body.Add(new StringContent(note), "note");
            var file = new ByteArrayContent(resume);
            file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            body.Add(file, "file", fileName);
            return await client.PostAsync("/api/referrals", body);
        }

        /// <summary>
        /// Ends the current assignment the way offboarding will. No public workflow ends one yet (tickets 18 and 19).
        /// </summary>
        public async Task EndAssignmentAsync() => await QueryAsync<int>("""
            DECLARE @Ended TABLE (MenteeProfileId uniqueidentifier);
            UPDATE dbo.MentorAssignments SET EndedAt = SYSDATETIMEOFFSET()
            OUTPUT inserted.MenteeProfileId INTO @Ended
            WHERE MentorId = @id AND EndedAt IS NULL;
            UPDATE dbo.MenteeProfiles SET MatchStatus = 'UnMatched' WHERE Id IN (SELECT MenteeProfileId FROM @Ended);
            UPDATE dbo.MentorProfiles SET CurrentMenteeCount = CurrentMenteeCount - 1 WHERE MentorId = @id;
            SELECT 0;
            """, MentorId);

        public async Task<T?> QueryAsync<T>(string sql, Guid id)
        {
            await using var connection = new SqlConnection(Application.ConnectionString);
            await connection.OpenAsync();
            await using var command = new SqlCommand(sql, connection);
            command.Parameters.AddWithValue("@id", id);
            var value = await command.ExecuteScalarAsync();
            return value is null or DBNull ? default : (T)value;
        }

        public async ValueTask DisposeAsync()
        {
            Mentee.Dispose();
            Mentor.Dispose();
            await Application.DisposeAsync();
        }
    }
}
