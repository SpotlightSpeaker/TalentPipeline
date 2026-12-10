using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static TalentPipeline.Api.Tests.MatchingTests;

namespace TalentPipeline.Api.Tests;

// Each test owns a database so the offboarding list contains only that test's mentors.
public sealed class OffboardingTests
{
    [Fact]
    public async Task A_mentor_reporting_leave_becomes_inactive_and_the_administrator_sees_the_affected_mentee_and_reason()
    {
        await using var application = new PilotApplication();
        using var match = await AssignedMatchAsync(application);
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");

        using var reported = await match.Mentor.PostAsJsonAsync("/api/mentor-participation",
            new { change = "Leave", reason = "Medical leave until March." });

        Assert.Equal(HttpStatusCode.OK, reported.StatusCode);
        var participation = await reported.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Leave", participation.GetProperty("change").GetString());
        Assert.Equal("InActive", participation.GetProperty("status").GetString());
        Assert.Equal("InActive", (await match.Mentor.GetFromJsonAsync<JsonElement>("/api/mentor-profile"))
            .GetProperty("status").GetString());

        var mentors = await admin.GetFromJsonAsync<JsonElement[]>("/api/offboarding/mentors");
        var mentor = Assert.Single(mentors!);
        Assert.Equal(match.MentorId, mentor.GetProperty("mentorId").GetGuid());
        Assert.Equal("InActive", mentor.GetProperty("status").GetString());
        Assert.Equal("Leave", mentor.GetProperty("change").GetString());
        Assert.Equal("Medical leave until March.", mentor.GetProperty("reason").GetString());
        var affected = Assert.Single(mentor.GetProperty("affectedMentees").EnumerateArray());
        Assert.NotEqual(Guid.Empty, affected.GetProperty("assignmentId").GetGuid());
        Assert.Equal(await UserNameAsync(match.Student), affected.GetProperty("menteeName").GetString());
        Assert.Equal(JsonValueKind.Null, affected.GetProperty("pausedAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, affected.GetProperty("reassignmentCase").ValueKind);
    }

    [Fact]
    public async Task Participation_reasons_reach_only_the_ibm_program_administrator()
    {
        await using var application = new PilotApplication();
        using var match = await AssignedMatchAsync(application);
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        using var university = await SignInAsync(application, "UniversityAdministrator");
        using var otherMentor = await SignInAsync(application, "Mentor");
        const string reason = "Family emergency overseas.";

        using var reported = await match.Mentor.PostAsJsonAsync("/api/mentor-participation",
            new { change = "Withdrawal", reason });
        reported.EnsureSuccessStatusCode();

        foreach (var client in new[] { university, otherMentor, match.Student, match.Mentor })
        {
            using var denied = await client.GetAsync("/api/offboarding/mentors");
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }

        var adminNotice = Assert.Single(await admin.GetFromJsonAsync<JsonElement[]>("/api/notifications") ?? []);
        Assert.Equal("MentorParticipationChanged", adminNotice.GetProperty("kind").GetString());
        Assert.Equal($"{await UserNameAsync(match.Mentor)} withdrew from the program.",
            adminNotice.GetProperty("message").GetString());
        foreach (var client in new[] { admin, university, otherMentor, match.Student, match.Mentor })
        {
            var notices = await client.GetStringAsync("/api/notifications");
            Assert.DoesNotContain(reason, notices);
        }

        var mentor = Assert.Single(await admin.GetFromJsonAsync<JsonElement[]>("/api/offboarding/mentors") ?? []);
        Assert.Equal(reason, mentor.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Reassignment_starts_only_for_an_inactive_mentor_and_the_administrator_can_pause_or_open_a_case()
    {
        await using var application = new PilotApplication();
        using var match = await AssignedMatchAsync(application);
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        await ReportAsync(match.Mentor, "Leave");
        var assignmentId = (await AffectedAsync(admin)).GetProperty("assignmentId").GetGuid();
        await ReportAsync(match.Mentor, "Return");

        using var active = await admin.PostAsync($"/api/offboarding/assignments/{assignmentId}/reassignment-case", null);
        Assert.Equal(HttpStatusCode.Conflict, active.StatusCode);
        Assert.Equal("Reassignment can start only when the mentor is InActive.",
            (await active.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
        using var activePause = await admin.PostAsync($"/api/offboarding/assignments/{assignmentId}/pause", null);
        Assert.Equal(HttpStatusCode.Conflict, activePause.StatusCode);
        Assert.Empty(await admin.GetFromJsonAsync<JsonElement[]>("/api/offboarding/mentors") ?? []);

        await ReportAsync(match.Mentor, "Leave");
        using var paused = await admin.PostAsync($"/api/offboarding/assignments/{assignmentId}/pause", null);
        Assert.Equal(HttpStatusCode.OK, paused.StatusCode);
        Assert.NotEqual(JsonValueKind.Null, (await paused.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("pausedAt").ValueKind);
        using var pausedAgain = await admin.PostAsync($"/api/offboarding/assignments/{assignmentId}/pause", null);
        Assert.Equal(HttpStatusCode.Conflict, pausedAgain.StatusCode);

        using var opened = await admin.PostAsync($"/api/offboarding/assignments/{assignmentId}/reassignment-case", null);
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        var caseId = (await opened.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reassignmentCase")
            .GetProperty("caseId").GetGuid();
        using var openedAgain = await admin.PostAsync($"/api/offboarding/assignments/{assignmentId}/reassignment-case", null);
        Assert.Equal(HttpStatusCode.Conflict, openedAgain.StatusCode);
        using var unknown = await admin.PostAsync($"/api/offboarding/assignments/{Guid.NewGuid()}/reassignment-case", null);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        using var forbidden = await match.Mentor.PostAsync($"/api/offboarding/assignments/{assignmentId}/pause", null);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        var affected = await AffectedAsync(admin);
        Assert.Equal(caseId, affected.GetProperty("reassignmentCase").GetProperty("caseId").GetGuid());
        // The previous assignment stays current while the case is open.
        Assert.Equal("Matched1", (await match.Student.GetFromJsonAsync<JsonElement>("/api/matching/request"))
            .GetProperty("status").GetString());
        var menteeNotices = (await match.Student.GetFromJsonAsync<JsonElement[]>("/api/notifications") ?? [])
            .Select(notice => notice.GetProperty("kind").GetString()!).ToArray();
        Assert.Equal(["ReassignmentCaseOpened", "MentorAssignmentPaused"], menteeNotices);
    }

    [Fact]
    public async Task A_mentor_on_leave_gets_no_new_assignments_and_on_return_status_and_capacity_follow_current_assignments()
    {
        await using var application = new PilotApplication();
        using var match = await AssignedMatchAsync(application);
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        var (second, secondRequest) = await ApprovedMenteeRequestAsync(application, FixedMentee);
        second.Dispose();
        await ReportAsync(match.Mentor, "Leave");
        var assignmentId = (await AffectedAsync(admin)).GetProperty("assignmentId").GetGuid();
        using (var paused = await admin.PostAsync($"/api/offboarding/assignments/{assignmentId}/pause", null))
            paused.EnsureSuccessStatusCode();

        var onLeave = await match.Mentor.GetFromJsonAsync<JsonElement>("/api/mentor-profile");
        Assert.Equal("InActive", onLeave.GetProperty("status").GetString());
        Assert.Equal(0, onLeave.GetProperty("availableSlots").GetInt32());
        Assert.Empty((await RankAsync(admin, secondRequest)).GetProperty("ranking").GetProperty("candidates").EnumerateArray());
        // Saving the profile cannot end the leave; the mentor reports a return instead.
        using var rejoin = await match.Mentor.PutAsJsonAsync("/api/mentor-profile", Mentor());
        Assert.Equal(HttpStatusCode.BadRequest, rejoin.StatusCode);
        Assert.Equal("Report your return from leave before participating again.",
            (await rejoin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").GetProperty("IsParticipating")[0]
            .GetString());

        using var returned = await match.Mentor.PostAsJsonAsync("/api/mentor-participation", new { change = "Return" });
        Assert.Equal(HttpStatusCode.OK, returned.StatusCode);
        var participation = await returned.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Matched1", participation.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, participation.GetProperty("change").ValueKind);
        var back = await match.Mentor.GetFromJsonAsync<JsonElement>("/api/mentor-profile");
        Assert.Equal("Matched1", back.GetProperty("status").GetString());
        Assert.Equal(1, back.GetProperty("currentMenteeCount").GetInt32());
        Assert.Equal(1, back.GetProperty("availableSlots").GetInt32());
        Assert.True(back.GetProperty("isParticipating").GetBoolean());
        var candidate = Assert.Single((await RankAsync(admin, secondRequest)).GetProperty("ranking")
            .GetProperty("candidates").EnumerateArray());
        Assert.Equal(match.MentorId, candidate.GetProperty("mentorId").GetGuid());

        // Returning resumes the paused assignment.
        await ReportAsync(match.Mentor, "Leave");
        Assert.Equal(JsonValueKind.Null, (await AffectedAsync(admin)).GetProperty("pausedAt").ValueKind);
    }

    [Fact]
    public async Task Leave_can_end_with_a_return_while_withdrawal_and_completion_are_final()
    {
        await using var application = new PilotApplication();
        using var mentor = await SignInAsync(application, "Mentor");

        using var noProfile = await mentor.PostAsJsonAsync("/api/mentor-participation", new { change = "Leave" });
        Assert.Equal(HttpStatusCode.Conflict, noProfile.StatusCode);
        await SaveMentorAsync(mentor, Mentor());
        var active = await mentor.GetFromJsonAsync<JsonElement>("/api/mentor-participation");
        Assert.Equal("UnMatched", active.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, active.GetProperty("change").ValueKind);

        await ExpectRefusalAsync(mentor, "Return", HttpStatusCode.Conflict, "You are not on leave.");
        await ExpectRefusalAsync(mentor, "Sabbatical", HttpStatusCode.BadRequest, null);
        await ReportAsync(mentor, "Leave");
        await ExpectRefusalAsync(mentor, "Leave", HttpStatusCode.Conflict, "You are already on leave.");
        await ReportAsync(mentor, "Completion");
        await ExpectRefusalAsync(mentor, "Return", HttpStatusCode.Conflict,
            "Your participation has ended. Contact an IBM Program Administrator to rejoin.");
        var ended = await mentor.GetFromJsonAsync<JsonElement>("/api/mentor-participation");
        Assert.Equal("Completion", ended.GetProperty("change").GetString());
        Assert.Equal("InActive", ended.GetProperty("status").GetString());
    }

    private static async Task ExpectRefusalAsync(HttpClient mentor, string change, HttpStatusCode status, string? title)
    {
        using var refused = await mentor.PostAsJsonAsync("/api/mentor-participation", new { change });
        Assert.Equal(status, refused.StatusCode);
        if (title is not null)
            Assert.Equal(title, (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
    }

    private static async Task ReportAsync(HttpClient mentor, string change, string? reason = null)
    {
        using var reported = await mentor.PostAsJsonAsync("/api/mentor-participation", new { change, reason });
        reported.EnsureSuccessStatusCode();
    }

    private static async Task<JsonElement> AffectedAsync(HttpClient admin) =>
        Assert.Single(Assert.Single(await admin.GetFromJsonAsync<JsonElement[]>("/api/offboarding/mentors") ?? [])
            .GetProperty("affectedMentees").EnumerateArray());

    internal static async Task<string> UserNameAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/identity/session")).GetProperty("username").GetString()!;

    internal sealed record AssignedMatch(HttpClient Mentor, Guid MentorId, HttpClient Student, Guid RequestId) : IDisposable
    {
        public void Dispose()
        {
            Mentor.Dispose();
            Student.Dispose();
        }
    }

    internal static async Task<AssignedMatch> AssignedMatchAsync(PilotApplication application, int capacity = 2)
    {
        var (student, requestId) = await ApprovedMenteeRequestAsync(application, FixedMentee);
        var mentor = application.CreateSession();
        var mentorId = await RegisterAndSignInAsync(mentor, "Mentor");
        await SaveMentorAsync(mentor, Mentor(capacity: capacity));
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        var rankingId = (await RankAsync(admin, requestId)).GetProperty("ranking").GetProperty("rankingId").GetGuid();
        using var assigned = await admin.PostAsJsonAsync($"/api/matching/requests/{requestId}/assignment",
            new { rankingId, mentorId });
        assigned.EnsureSuccessStatusCode();
        return new(mentor, mentorId, student, requestId);
    }
}
