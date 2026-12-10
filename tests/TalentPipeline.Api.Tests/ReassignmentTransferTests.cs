using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using static TalentPipeline.Api.Tests.MatchingTests;
using static TalentPipeline.Api.Tests.OffboardingTests;

namespace TalentPipeline.Api.Tests;

// Each test owns a database so the replacement pool contains only that test's mentors.
public sealed class ReassignmentTransferTests
{
    [Fact]
    public async Task Replacements_are_ranked_in_the_case_with_the_current_formula_while_the_previous_assignment_stays_current()
    {
        await using var application = new PilotApplication();
        using var reassignment = await OpenCaseAsync(application);
        var replacementId = await MentorAsync(application, Mentor());

        var detail = await RankCaseAsync(reassignment.Admin, reassignment.CaseId);

        var ranking = detail.GetProperty("ranking");
        Assert.Equal("pilot-v1", ranking.GetProperty("formulaVersion").GetString());
        var candidate = Assert.Single(ranking.GetProperty("candidates").EnumerateArray());
        Assert.Equal(replacementId, candidate.GetProperty("mentorId").GetGuid());
        // The same fixed profiles score the same as in initial matching.
        Assert.Equal(83.75m, candidate.GetProperty("score").GetDecimal());
        Assert.Equal(reassignment.Match.MentorId, detail.GetProperty("departingMentorId").GetGuid());
        Assert.Equal(await UserNameAsync(reassignment.Match.Student), detail.GetProperty("menteeName").GetString());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("closedAt").ValueKind);

        // The previous assignment stays current until the transfer.
        Assert.Equal(reassignment.AssignmentId, (await AffectedAsync(reassignment.Admin)).GetProperty("assignmentId").GetGuid());
        Assert.Equal("Matched1", (await reassignment.Match.Student.GetFromJsonAsync<JsonElement>("/api/matching/request"))
            .GetProperty("status").GetString());
        var stored = await reassignment.Admin.GetFromJsonAsync<JsonElement>($"/api/reassignment-cases/{reassignment.CaseId}");
        Assert.Equal(ranking.GetProperty("rankingId").GetGuid(), stored.GetProperty("ranking").GetProperty("rankingId").GetGuid());
    }

    [Fact]
    public async Task The_mentee_can_ask_for_another_recommendation_and_the_administrator_still_makes_the_final_choice()
    {
        await using var application = new PilotApplication();
        using var reassignment = await OpenCaseAsync(application);
        var student = reassignment.Match.Student;
        var waiting = await student.GetFromJsonAsync<JsonElement>("/api/reassignment");
        Assert.True(waiting.GetProperty("isOpen").GetBoolean());
        Assert.Equal(JsonValueKind.Null, waiting.GetProperty("recommendation").ValueKind);
        var best = await MentorAsync(application, Mentor());
        var second = await MentorAsync(application, Mentor(interests: null));
        var first = await RankCaseAsync(reassignment.Admin, reassignment.CaseId);
        var firstRankingId = first.GetProperty("ranking").GetProperty("rankingId").GetGuid();

        var shown = (await student.GetFromJsonAsync<JsonElement>("/api/reassignment")).GetProperty("recommendation");
        Assert.Equal(best, shown.GetProperty("mentorId").GetGuid());

        using var stale = await student.PostAsJsonAsync("/api/reassignment/different-recommendation",
            new { mentorId = second, concern = "Wrong one" });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var asked = await student.PostAsJsonAsync("/api/reassignment/different-recommendation",
            new { mentorId = best, concern = "We worked together before and it did not go well." });
        Assert.Equal(HttpStatusCode.OK, asked.StatusCode);
        // The mentee sees the next recommendation straight away.
        Assert.Equal(second, (await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("recommendation")
            .GetProperty("mentorId").GetGuid());

        var adminNotice = (await reassignment.Admin.GetFromJsonAsync<JsonElement[]>("/api/notifications"))![0];
        Assert.Equal("ReplacementRecommendationDeclined", adminNotice.GetProperty("kind").GetString());
        var detail = await reassignment.Admin.GetFromJsonAsync<JsonElement>($"/api/reassignment-cases/{reassignment.CaseId}");
        var request = Assert.Single(detail.GetProperty("recommendationRequests").EnumerateArray());
        Assert.Equal(best, request.GetProperty("mentorId").GetGuid());
        Assert.Equal("We worked together before and it did not go well.", request.GetProperty("concern").GetString());
        var open = Assert.Single(await reassignment.Admin.GetFromJsonAsync<JsonElement[]>("/api/reassignment-cases") ?? []);
        Assert.Equal(1, open.GetProperty("recommendationRequests").GetInt32());

        // A new ranking keeps the mentor the mentee asked to replace, listed with that request, while the mentee keeps
        // seeing the next recommendation.
        var reranked = await RankCaseAsync(reassignment.Admin, reassignment.CaseId);
        var rerankedId = reranked.GetProperty("ranking").GetProperty("rankingId").GetGuid();
        Assert.NotEqual(firstRankingId, rerankedId);
        Assert.Equal([best, second], reranked.GetProperty("ranking").GetProperty("candidates").EnumerateArray()
            .Select(candidate => candidate.GetProperty("mentorId").GetGuid()));
        Assert.Equal(best, Assert.Single(reranked.GetProperty("recommendationRequests").EnumerateArray())
            .GetProperty("mentorId").GetGuid());
        Assert.Equal(second, (await student.GetFromJsonAsync<JsonElement>("/api/reassignment"))
            .GetProperty("recommendation").GetProperty("mentorId").GetGuid());

        // The administrator makes the final selection and may still choose that mentor.
        await ApproveHandoverAsync(reassignment.Admin, $"/api/reassignment-cases/{reassignment.CaseId}");
        using (var chosen = await reassignment.Admin.PostAsJsonAsync(
            $"/api/reassignment-cases/{reassignment.CaseId}/transfer", new { rankingId = rerankedId, mentorId = best }))
            Assert.Equal(HttpStatusCode.OK, chosen.StatusCode);

        // Only the mentee in the case can ask, and only students reach the endpoint.
        using var mentor = await reassignment.Match.Mentor.GetAsync("/api/reassignment");
        Assert.Equal(HttpStatusCode.Forbidden, mentor.StatusCode);
        using var unrelated = await SignInAsync(application, "Student");
        Assert.False((await unrelated.GetFromJsonAsync<JsonElement>("/api/reassignment")).GetProperty("isOpen").GetBoolean());
        using var unrelatedAsk = await unrelated.PostAsJsonAsync("/api/reassignment/different-recommendation",
            new { mentorId = second });
        Assert.Equal(HttpStatusCode.NotFound, unrelatedAsk.StatusCode);
    }

    // The mentee always has up to three fresh recommendations: mentors they asked to replace stay in the ranking but
    // do not take the places of the three best mentors they have not seen.
    [Fact]
    public async Task Rankings_keep_three_recommendations_the_mentee_has_not_asked_to_replace()
    {
        await using var application = new PilotApplication();
        using var reassignment = await OpenCaseAsync(application);
        var student = reassignment.Match.Student;
        var mentors = new List<Guid>();
        for (var index = 0; index < 4; index++)
            mentors.Add(await MentorAsync(application, Mentor(yearsOfExperience: 9 - index)));
        await RankCaseAsync(reassignment.Admin, reassignment.CaseId);
        var shown = (await student.GetFromJsonAsync<JsonElement>("/api/reassignment")).GetProperty("recommendation")
            .GetProperty("mentorId").GetGuid();
        using (var asked = await student.PostAsJsonAsync("/api/reassignment/different-recommendation", new { mentorId = shown }))
            asked.EnsureSuccessStatusCode();

        var reranked = await RankCaseAsync(reassignment.Admin, reassignment.CaseId);
        var candidates = reranked.GetProperty("ranking").GetProperty("candidates").EnumerateArray()
            .Select(candidate => candidate.GetProperty("mentorId").GetGuid()).ToArray();
        Assert.Equal(4, candidates.Length);
        Assert.Contains(shown, candidates);
        Assert.Equal(3, candidates.Count(mentor => mentor != shown));
    }

    [Fact]
    public async Task A_transfer_ends_the_old_assignment_creates_the_new_one_and_shares_only_the_approved_handover()
    {
        await using var application = new PilotApplication();
        const string leaveReason = "Confidential health matter.";
        const string privateNote = "Departing mentor missed three sessions.";
        using var reassignment = await OpenCaseAsync(application, leaveReason);
        var (replacement, replacementId, replacementEmail) = await RegisterWithEmailAsync(application, "Mentor");
        using var replacementSession = replacement;
        await SaveMentorAsync(replacement, Mentor());
        var (university, _, universityEmail) = await RegisterWithEmailAsync(application, "UniversityAdministrator");
        using var universitySession = university;
        var (otherAdmin, _, otherAdminEmail) = await RegisterWithEmailAsync(application, "IbmProgramAdministrator");
        using var otherAdminSession = otherAdmin;
        var caseUrl = $"/api/reassignment-cases/{reassignment.CaseId}";
        var rankingId = (await RankCaseAsync(reassignment.Admin, reassignment.CaseId)).GetProperty("ranking")
            .GetProperty("rankingId").GetGuid();
        var universityId = (await reassignment.Admin.GetFromJsonAsync<JsonElement>(caseUrl)).GetProperty("staffRecipients")
            .EnumerateArray().Single(staff => staff.GetProperty("role").GetString() == "UniversityAdministrator")
            .GetProperty("userId").GetGuid();
        var transfer = new { rankingId, mentorId = replacementId, copyStaffIds = new[] { universityId } };

        // Goals start from the mentee's approved career goals.
        var drafted = await reassignment.Admin.GetFromJsonAsync<JsonElement>(caseUrl);
        Assert.Equal("Data engineering\nCloud engineering",
            drafted.GetProperty("handover").GetProperty("goals").GetString());
        using (var saved = await reassignment.Admin.PutAsJsonAsync($"{caseUrl}/handover", new
               {
                   goals = "Land a data engineering internship.", agreedNextActions = "Finish the SQL portfolio project.",
                   notes = "Prefers evening meetings.", privateNotes = privateNote, approve = false
               }))
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        using (var unapproved = await reassignment.Admin.PostAsJsonAsync($"{caseUrl}/transfer", transfer))
        {
            Assert.Equal(HttpStatusCode.Conflict, unapproved.StatusCode);
            Assert.Equal("Approve the handover before completing the transfer.",
                (await unapproved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
        }

        using (var incomplete = await reassignment.Admin.PutAsJsonAsync($"{caseUrl}/handover",
                   new { goals = "Land a data engineering internship.", approve = true }))
            Assert.Equal(HttpStatusCode.BadRequest, incomplete.StatusCode);
        using (var approved = await reassignment.Admin.PutAsJsonAsync($"{caseUrl}/handover", new
               {
                   goals = "Land a data engineering internship.", agreedNextActions = "Finish the SQL portfolio project.",
                   notes = "Prefers evening meetings.", privateNotes = privateNote, approve = true
               }))
        {
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
            var handover = (await approved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("handover");
            Assert.NotEqual(JsonValueKind.Null, handover.GetProperty("approvedAt").ValueKind);
            Assert.Equal(privateNote, handover.GetProperty("privateNotes").GetString());
        }

        var menteeId = (await reassignment.Match.Student.GetFromJsonAsync<JsonElement>("/api/identity/session"))
            .GetProperty("userId").GetGuid();
        Assert.Equal([menteeId], await DirectoryAsync(reassignment.Match.Mentor));
        Assert.Empty(await DirectoryAsync(replacement));

        using var transferred = await reassignment.Admin.PostAsJsonAsync($"{caseUrl}/transfer", transfer);

        Assert.Equal(HttpStatusCode.OK, transferred.StatusCode);
        var closed = await transferred.Content.ReadFromJsonAsync<JsonElement>();
        Assert.NotEqual(JsonValueKind.Null, closed.GetProperty("closedAt").ValueKind);
        Assert.Equal(replacementId, closed.GetProperty("transfer").GetProperty("mentorId").GetGuid());
        // History: the case still names the previous assignment and mentor.
        Assert.Equal(reassignment.AssignmentId, closed.GetProperty("assignmentId").GetGuid());
        Assert.Equal(await UserNameAsync(reassignment.Match.Mentor), closed.GetProperty("departingMentorName").GetString());
        using (var again = await reassignment.Admin.PostAsJsonAsync($"{caseUrl}/transfer", transfer))
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);

        // Statuses and capacity move with the mentee.
        Assert.Equal("Matched1", (await reassignment.Match.Student.GetFromJsonAsync<JsonElement>("/api/matching/request"))
            .GetProperty("status").GetString());
        var newProfile = await replacement.GetFromJsonAsync<JsonElement>("/api/mentor-profile");
        Assert.Equal(1, newProfile.GetProperty("currentMenteeCount").GetInt32());
        Assert.Equal("Matched1", newProfile.GetProperty("status").GetString());
        var oldProfile = await reassignment.Match.Mentor.GetFromJsonAsync<JsonElement>("/api/mentor-profile");
        Assert.Equal(0, oldProfile.GetProperty("currentMenteeCount").GetInt32());
        // Contact access follows the current assignment: the departing mentor loses the mentee and the new one gains them.
        Assert.Empty(await DirectoryAsync(reassignment.Match.Mentor));
        using (var oldMentorAsks = await reassignment.Match.Mentor.GetAsync($"/api/directory/{menteeId}"))
            Assert.Equal(HttpStatusCode.NotFound, oldMentorAsks.StatusCode);
        Assert.Equal([menteeId], await DirectoryAsync(replacement));
        Assert.Equal([replacementId], await DirectoryAsync(reassignment.Match.Student));
        var departing = Assert.Single(await reassignment.Admin.GetFromJsonAsync<JsonElement[]>("/api/offboarding/mentors") ?? []);
        Assert.Empty(departing.GetProperty("affectedMentees").EnumerateArray());
        Assert.Empty(await reassignment.Admin.GetFromJsonAsync<JsonElement[]>("/api/reassignment-cases") ?? []);
        var decision = (await reassignment.Admin.GetFromJsonAsync<JsonElement>(
            $"/api/matching/requests/{reassignment.Match.RequestId}/ranking")).GetProperty("decision");
        Assert.Equal(replacementId, decision.GetProperty("mentorId").GetGuid());

        // The new mentor receives the approved handover without private notes or the leave reason.
        var handovers = await replacement.GetStringAsync("/api/mentor-handovers");
        var received = Assert.Single(JsonSerializer.Deserialize<JsonElement[]>(handovers)!);
        Assert.Equal(await UserNameAsync(reassignment.Match.Student), received.GetProperty("menteeName").GetString());
        Assert.Equal("Land a data engineering internship.", received.GetProperty("goals").GetString());
        Assert.Equal("Finish the SQL portfolio project.", received.GetProperty("agreedNextActions").GetString());
        Assert.Equal("Prefers evening meetings.", received.GetProperty("notes").GetString());
        Assert.Empty(await reassignment.Match.Mentor.GetFromJsonAsync<JsonElement[]>("/api/mentor-handovers") ?? []);
        using (var studentHandover = await reassignment.Match.Student.GetAsync("/api/mentor-handovers"))
            Assert.Equal(HttpStatusCode.Forbidden, studentHandover.StatusCode);
        using (var universityCase = await university.GetAsync(caseUrl))
            Assert.Equal(HttpStatusCode.Forbidden, universityCase.StatusCode);

        // The mentee and both mentors are notified; only the selected staff member gets a copy.
        foreach (var participant in new[] { reassignment.Match.Student, reassignment.Match.Mentor, replacement, university })
        {
            var notices = await participant.GetStringAsync("/api/notifications");
            Assert.Contains("\"kind\":\"MenteeTransferred\"", notices);
            Assert.DoesNotContain(leaveReason, notices);
            Assert.DoesNotContain(privateNote, notices);
        }

        Assert.DoesNotContain("MenteeTransferred", await otherAdmin.GetStringAsync("/api/notifications"));
        Assert.DoesNotContain(leaveReason, handovers);
        Assert.DoesNotContain(privateNote, handovers);
        var menteeName = await UserNameAsync(reassignment.Match.Student);
        var mail = application.Mailbox.All.Where(message => message.Body.Contains(menteeName)).ToArray();
        Assert.Equal(4, mail.Select(message => message.To).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Single(application.Mailbox.To(replacementEmail));
        Assert.Single(application.Mailbox.To(universityEmail));
        Assert.Empty(application.Mailbox.To(otherAdminEmail));
        Assert.All(mail, message => Assert.DoesNotContain(leaveReason, message.Body));
        Assert.All(mail, message => Assert.DoesNotContain(privateNote, message.Body));
    }

    [Fact]
    public async Task A_conflicting_or_failed_transfer_leaves_the_original_assignment_intact()
    {
        await using var application = new PilotApplication();
        using var reassignment = await OpenCaseAsync(application);
        using var replacement = application.CreateSession();
        var replacementId = await RegisterAndSignInAsync(replacement, "Mentor");
        await SaveMentorAsync(replacement, Mentor(capacity: 1));
        var caseUrl = $"/api/reassignment-cases/{reassignment.CaseId}";
        var rankingId = (await RankCaseAsync(reassignment.Admin, reassignment.CaseId)).GetProperty("ranking")
            .GetProperty("rankingId").GetGuid();
        await ApproveHandoverAsync(reassignment.Admin, caseUrl);

        // The database rejects the new assignment part-way through the transfer.
        await ExecuteSqlAsync(application, """
            CREATE TRIGGER dbo.TR_Test_RejectAssignments ON dbo.MentorAssignments AFTER INSERT
            AS THROW 50000, 'Simulated failure while saving the replacement assignment.', 1;
            """);
        try
        {
            await Assert.ThrowsAnyAsync<Exception>(async () =>
            {
                using var failed = await reassignment.Admin.PostAsJsonAsync($"{caseUrl}/transfer",
                    new { rankingId, mentorId = replacementId });
                if (failed.IsSuccessStatusCode)
                    return;
                throw new HttpRequestException(failed.StatusCode.ToString());
            });
        }
        finally
        {
            await ExecuteSqlAsync(application, "DROP TRIGGER dbo.TR_Test_RejectAssignments;");
        }

        await AssertOriginalIntactAsync(reassignment, replacement);

        // Another mentee takes the replacement's last slot first, so the transfer sees the changed availability.
        var (other, otherRequest) = await ApprovedMenteeRequestAsync(application, FixedMentee);
        other.Dispose();
        var otherRanking = (await RankAsync(reassignment.Admin, otherRequest)).GetProperty("ranking")
            .GetProperty("rankingId").GetGuid();
        using (var taken = await reassignment.Admin.PostAsJsonAsync($"/api/matching/requests/{otherRequest}/assignment",
                   new { rankingId = otherRanking, mentorId = replacementId }))
            taken.EnsureSuccessStatusCode();
        using var conflict = await reassignment.Admin.PostAsJsonAsync($"{caseUrl}/transfer",
            new { rankingId, mentorId = replacementId });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("This mentor is no longer participating or has no open slot. Rerank to see current availability.",
            (await conflict.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
        Assert.Equal(reassignment.AssignmentId, (await AffectedAsync(reassignment.Admin)).GetProperty("assignmentId").GetGuid());
        Assert.Equal(1, (await reassignment.Match.Mentor.GetFromJsonAsync<JsonElement>("/api/mentor-profile"))
            .GetProperty("currentMenteeCount").GetInt32());
        Assert.Single(await reassignment.Admin.GetFromJsonAsync<JsonElement[]>("/api/reassignment-cases") ?? []);
    }

    [Fact]
    public async Task A_transfer_of_an_assignment_that_already_ended_is_refused_without_freeing_a_slot()
    {
        await using var application = new PilotApplication();
        using var reassignment = await OpenCaseAsync(application);
        var replacementId = await MentorAsync(application, Mentor());
        var caseUrl = $"/api/reassignment-cases/{reassignment.CaseId}";
        var rankingId = (await RankCaseAsync(reassignment.Admin, reassignment.CaseId)).GetProperty("ranking")
            .GetProperty("rankingId").GetGuid();
        await ApproveHandoverAsync(reassignment.Admin, caseUrl);
        // No endpoint ends an assignment outside a transfer yet; this stands in for one that did.
        await ExecuteSqlAsync(application,
            $"UPDATE dbo.MentorAssignments SET EndedAt = SYSUTCDATETIME() WHERE Id = '{reassignment.AssignmentId}';");

        using var refused = await reassignment.Admin.PostAsJsonAsync($"{caseUrl}/transfer",
            new { rankingId, mentorId = replacementId });

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(1, (await reassignment.Match.Mentor.GetFromJsonAsync<JsonElement>("/api/mentor-profile"))
            .GetProperty("currentMenteeCount").GetInt32());
        Assert.Single(await reassignment.Admin.GetFromJsonAsync<JsonElement[]>("/api/reassignment-cases") ?? []);
    }

    [Fact]
    public async Task Open_cases_show_when_they_pass_seven_days()
    {
        var clock = new ParticipationAnalyticsTests.TestClock();
        await using var application = new ClockedApplication(clock);
        using var reassignment = await OpenCaseAsync(application);
        var caseUrl = $"/api/reassignment-cases/{reassignment.CaseId}";

        clock.Now = clock.Now.AddDays(7).AddMinutes(-1);
        var early = Assert.Single(await reassignment.Admin.GetFromJsonAsync<JsonElement[]>("/api/reassignment-cases") ?? []);
        Assert.False(early.GetProperty("isOverdue").GetBoolean());
        Assert.False((await AffectedAsync(reassignment.Admin)).GetProperty("reassignmentCase").GetProperty("isOverdue")
            .GetBoolean());

        clock.Now = clock.Now.AddMinutes(2);
        var overdue = Assert.Single(await reassignment.Admin.GetFromJsonAsync<JsonElement[]>("/api/reassignment-cases") ?? []);
        Assert.True(overdue.GetProperty("isOverdue").GetBoolean());
        Assert.Equal(overdue.GetProperty("openedAt").GetDateTimeOffset().AddDays(7),
            overdue.GetProperty("dueAt").GetDateTimeOffset());
        Assert.True((await reassignment.Admin.GetFromJsonAsync<JsonElement>(caseUrl)).GetProperty("isOverdue").GetBoolean());
        Assert.True((await AffectedAsync(reassignment.Admin)).GetProperty("reassignmentCase").GetProperty("isOverdue")
            .GetBoolean());
    }

    // The test clock drives case dates; sign-in sessions keep real time.
    private sealed class ClockedApplication(TimeProvider clock) : PilotApplication
    {
        protected override void ConfigureServices(IServiceCollection services)
        {
            services.AddSingleton(clock);
            services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme,
                options => options.TimeProvider = TimeProvider.System);
        }
    }

    private static async Task AssertOriginalIntactAsync(OpenCase reassignment, HttpClient replacement)
    {
        Assert.Equal(reassignment.AssignmentId, (await AffectedAsync(reassignment.Admin)).GetProperty("assignmentId").GetGuid());
        Assert.Equal(1, (await reassignment.Match.Mentor.GetFromJsonAsync<JsonElement>("/api/mentor-profile"))
            .GetProperty("currentMenteeCount").GetInt32());
        Assert.Equal(0, (await replacement.GetFromJsonAsync<JsonElement>("/api/mentor-profile"))
            .GetProperty("currentMenteeCount").GetInt32());
        Assert.Equal("Matched1", (await reassignment.Match.Student.GetFromJsonAsync<JsonElement>("/api/matching/request"))
            .GetProperty("status").GetString());
        var open = Assert.Single(await reassignment.Admin.GetFromJsonAsync<JsonElement[]>("/api/reassignment-cases") ?? []);
        Assert.Equal(reassignment.CaseId, open.GetProperty("caseId").GetGuid());
        Assert.Empty(await replacement.GetFromJsonAsync<JsonElement[]>("/api/mentor-handovers") ?? []);
        Assert.DoesNotContain("MenteeTransferred", await reassignment.Match.Student.GetStringAsync("/api/notifications"));
    }

    private static async Task<Guid[]> DirectoryAsync(HttpClient participant) =>
        (await participant.GetFromJsonAsync<JsonElement[]>("/api/directory") ?? [])
            .Select(contact => contact.GetProperty("userId").GetGuid()).ToArray();

    internal static async Task ApproveHandoverAsync(HttpClient admin, string caseUrl)
    {
        using var approved = await admin.PutAsJsonAsync($"{caseUrl}/handover", new
        {
            goals = "Land a data engineering internship.", agreedNextActions = "Finish the SQL portfolio project.",
            notes = "Prefers evening meetings.", approve = true
        });
        approved.EnsureSuccessStatusCode();
    }

    private static async Task ExecuteSqlAsync(PilotApplication application, string sql)
    {
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(application.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    internal static async Task<(HttpClient Client, Guid UserId, string Email)> RegisterWithEmailAsync(
        PilotApplication application, string role)
    {
        const string password = "Synthetic!Pilot2026";
        var client = application.CreateSession();
        var email = $"transfer-{Guid.NewGuid():N}@example.test";
        using var registered = await client.PostAsJsonAsync("/api/identity/register",
            new { recoveryEmail = email, password, confirmPassword = password, role });
        registered.EnsureSuccessStatusCode();
        var userId = (await registered.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("userId").GetGuid();
        using var login = await client.PostAsJsonAsync("/api/identity/login", new { login = email, password });
        login.EnsureSuccessStatusCode();
        return (client, userId, email);
    }

    internal sealed record OpenCase(AssignedMatch Match, HttpClient Admin, Guid AssignmentId, Guid CaseId) : IDisposable
    {
        public void Dispose()
        {
            Match.Dispose();
            Admin.Dispose();
        }
    }

    // A matched mentee whose mentor withdrew, with a reassignment case open.
    internal static async Task<OpenCase> OpenCaseAsync(PilotApplication application, string reason = "Moving abroad.")
    {
        var match = await AssignedMatchAsync(application, capacity: 1);
        var admin = await SignInAsync(application, "IbmProgramAdministrator");
        using (var reported = await match.Mentor.PostAsJsonAsync("/api/mentor-participation",
                   new { change = "Withdrawal", reason }))
            reported.EnsureSuccessStatusCode();
        var assignmentId = (await AffectedAsync(admin)).GetProperty("assignmentId").GetGuid();
        using var opened = await admin.PostAsync($"/api/offboarding/assignments/{assignmentId}/reassignment-case", null);
        opened.EnsureSuccessStatusCode();
        var caseId = (await opened.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reassignmentCase")
            .GetProperty("caseId").GetGuid();
        return new(match, admin, assignmentId, caseId);
    }

    internal static async Task<JsonElement> RankCaseAsync(HttpClient admin, Guid caseId)
    {
        using var ranked = await admin.PostAsync($"/api/reassignment-cases/{caseId}/ranking", null);
        Assert.Equal(HttpStatusCode.OK, ranked.StatusCode);
        return await ranked.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> AffectedAsync(HttpClient admin) =>
        Assert.Single(Assert.Single(await admin.GetFromJsonAsync<JsonElement[]>("/api/offboarding/mentors") ?? [])
            .GetProperty("affectedMentees").EnumerateArray());
}
