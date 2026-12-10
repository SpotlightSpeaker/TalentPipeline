using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static TalentPipeline.Api.Tests.MatchingTests;

namespace TalentPipeline.Api.Tests;

// Each test owns a database so the eligible mentor pool contains only that test's fixed profiles.
public sealed class MentorAssignmentTests
{
    [Fact]
    public async Task Assigning_a_recommended_mentor_updates_both_statuses_and_records_the_decision()
    {
        await using var application = new PilotApplication();
        var (student, requestId) = await ApprovedMenteeRequestAsync(application, FixedMentee);
        using var mentor = application.CreateSession();
        var mentorId = await RegisterAndSignInAsync(mentor, "Mentor");
        await SaveMentorAsync(mentor, Mentor());
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        var rankingId = (await RankAsync(admin, requestId)).GetProperty("ranking").GetProperty("rankingId").GetGuid();

        using var assigned = await admin.PostAsJsonAsync($"/api/matching/requests/{requestId}/assignment",
            new { rankingId, mentorId });

        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        var review = await assigned.Content.ReadFromJsonAsync<JsonElement>();
        var decision = review.GetProperty("decision");
        Assert.Equal("Assigned", decision.GetProperty("outcome").GetString());
        Assert.Equal(mentorId, decision.GetProperty("mentorId").GetGuid());
        Assert.Equal(rankingId, decision.GetProperty("rankingId").GetGuid());
        Assert.Equal("pilot-v1", decision.GetProperty("formulaVersion").GetString());
        Assert.Equal(83.75m, decision.GetProperty("score").GetDecimal());
        Assert.Equal("Matched1", review.GetProperty("request").GetProperty("menteeStatus").GetString());

        var reopened = await admin.GetFromJsonAsync<JsonElement>($"/api/matching/requests/{requestId}/ranking");
        Assert.Equal(decision.GetRawText(), reopened.GetProperty("decision").GetRawText());
        var profile = await mentor.GetFromJsonAsync<JsonElement>("/api/mentor-profile");
        Assert.Equal("Matched1", profile.GetProperty("status").GetString());
        Assert.Equal(1, profile.GetProperty("currentMenteeCount").GetInt32());
        var menteeView = await student.GetFromJsonAsync<JsonElement>("/api/matching/request");
        Assert.Equal("Matched1", menteeView.GetProperty("status").GetString());
        student.Dispose();
    }

    [Fact]
    public async Task Selecting_a_low_scoring_candidate_requires_a_recorded_reason()
    {
        await using var application = new PilotApplication();
        var (student, requestId) = await ApprovedMenteeRequestAsync(application, FixedMentee);
        student.Dispose();
        // Goals 100 and background 75 only: (100*20 + 75*25) / 100 = 38.75.
        var mentorId = await MentorAsync(application, Mentor(skills: ["Java"], interests: null, yearsOfExperience: null));
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        var ranking = (await RankAsync(admin, requestId)).GetProperty("ranking");
        Assert.Equal(50m, ranking.GetProperty("lowScoreThreshold").GetDecimal());
        var rankingId = ranking.GetProperty("rankingId").GetGuid();

        using var missing = await admin.PostAsJsonAsync($"/api/matching/requests/{requestId}/assignment",
            new { rankingId, mentorId, reason = "  " });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        var problem = await missing.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Record a reason for selecting a mentor who scored below 50.",
            problem.GetProperty("errors").GetProperty("Reason")[0].GetString());

        using var assigned = await admin.PostAsJsonAsync($"/api/matching/requests/{requestId}/assignment",
            new { rankingId, mentorId, reason = "Only mentor in the cloud discipline this term." });
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        var decision = (await assigned.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("decision");
        Assert.Equal(38.75m, decision.GetProperty("score").GetDecimal());
        Assert.Equal("Only mentor in the cloud discipline this term.", decision.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Only_candidates_from_the_current_recommendation_list_can_be_assigned()
    {
        await using var application = new PilotApplication();
        var (student, requestId) = await ApprovedMenteeRequestAsync(application, FixedMentee);
        student.Dispose();
        var ranked = await MentorAsync(application, Mentor());
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        var olderRankingId = (await RankAsync(admin, requestId)).GetProperty("ranking").GetProperty("rankingId").GetGuid();
        var currentRankingId = (await RankAsync(admin, requestId)).GetProperty("ranking").GetProperty("rankingId").GetGuid();

        using var outdated = await admin.PostAsJsonAsync($"/api/matching/requests/{requestId}/assignment",
            new { rankingId = olderRankingId, mentorId = ranked });
        Assert.Equal(HttpStatusCode.Conflict, outdated.StatusCode);

        using var stranger = await admin.PostAsJsonAsync($"/api/matching/requests/{requestId}/assignment",
            new { rankingId = currentRankingId, mentorId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, stranger.StatusCode);

        using var unknownRequest = await admin.PostAsJsonAsync($"/api/matching/requests/{Guid.NewGuid()}/assignment",
            new { rankingId = currentRankingId, mentorId = ranked });
        Assert.Equal(HttpStatusCode.NotFound, unknownRequest.StatusCode);

        using var mentor = await SignInAsync(application, "Mentor");
        using var forbidden = await mentor.PostAsJsonAsync($"/api/matching/requests/{requestId}/assignment",
            new { rankingId = currentRankingId, mentorId = ranked });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        var review = await admin.GetFromJsonAsync<JsonElement>($"/api/matching/requests/{requestId}/ranking");
        Assert.Equal(JsonValueKind.Null, review.GetProperty("decision").ValueKind);
        Assert.Equal("UnMatched", review.GetProperty("request").GetProperty("menteeStatus").GetString());
    }

    [Fact]
    public async Task Two_requests_for_the_last_slot_create_one_assignment_and_the_other_sees_changed_availability()
    {
        await using var application = new PilotApplication();
        var (first, firstRequest) = await ApprovedMenteeRequestAsync(application, FixedMentee);
        var (second, secondRequest) = await ApprovedMenteeRequestAsync(application, FixedMentee);
        first.Dispose();
        second.Dispose();
        using var mentor = application.CreateSession();
        var mentorId = await RegisterAndSignInAsync(mentor, "Mentor");
        await SaveMentorAsync(mentor, Mentor(capacity: 1));
        using var firstAdmin = await SignInAsync(application, "IbmProgramAdministrator");
        using var secondAdmin = await SignInAsync(application, "IbmProgramAdministrator");
        var firstRanking = (await RankAsync(firstAdmin, firstRequest)).GetProperty("ranking").GetProperty("rankingId").GetGuid();
        var secondRanking = (await RankAsync(secondAdmin, secondRequest)).GetProperty("ranking").GetProperty("rankingId").GetGuid();

        var responses = await Task.WhenAll(
            firstAdmin.PostAsJsonAsync($"/api/matching/requests/{firstRequest}/assignment",
                new { rankingId = firstRanking, mentorId }),
            secondAdmin.PostAsJsonAsync($"/api/matching/requests/{secondRequest}/assignment",
                new { rankingId = secondRanking, mentorId }));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict],
            responses.Select(response => response.StatusCode).OrderBy(status => (int)status));
        var losingIndex = Array.FindIndex(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        var problem = await responses[losingIndex].Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("This mentor is no longer participating or has no open slot. Rerank to see current availability.",
            problem.GetProperty("title").GetString());
        foreach (var response in responses)
            response.Dispose();

        var profile = await mentor.GetFromJsonAsync<JsonElement>("/api/mentor-profile");
        Assert.Equal(1, profile.GetProperty("currentMenteeCount").GetInt32());
        Assert.Equal("Matched1", profile.GetProperty("status").GetString());

        var (losingAdmin, losingRequest) = losingIndex == 0 ? (firstAdmin, firstRequest) : (secondAdmin, secondRequest);
        var losing = await losingAdmin.GetFromJsonAsync<JsonElement>($"/api/matching/requests/{losingRequest}/ranking");
        Assert.True(losing.GetProperty("isStale").GetBoolean());
        Assert.Equal("UnMatched", losing.GetProperty("request").GetProperty("menteeStatus").GetString());
        var refreshed = await RankAsync(losingAdmin, losingRequest);
        Assert.Empty(refreshed.GetProperty("ranking").GetProperty("candidates").EnumerateArray());
    }

    [Fact]
    public async Task A_mentee_keeps_one_current_mentor()
    {
        await using var application = new PilotApplication();
        var (student, requestId) = await ApprovedMenteeRequestAsync(application, FixedMentee);
        var mentorId = await MentorAsync(application, Mentor());
        var other = await MentorAsync(application, Mentor());
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        var rankingId = (await RankAsync(admin, requestId)).GetProperty("ranking").GetProperty("rankingId").GetGuid();
        using var assigned = await admin.PostAsJsonAsync($"/api/matching/requests/{requestId}/assignment",
            new { rankingId, mentorId });
        assigned.EnsureSuccessStatusCode();

        using var again = await admin.PostAsJsonAsync($"/api/matching/requests/{requestId}/assignment",
            new { rankingId, mentorId = other });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("This mentee already has a current mentor.",
            (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
        using var rerank = await admin.PostAsync($"/api/matching/requests/{requestId}/ranking", null);
        Assert.Equal(HttpStatusCode.Conflict, rerank.StatusCode);
        using var leave = await admin.PostAsJsonAsync($"/api/matching/requests/{requestId}/leave-unmatched",
            new { rankingId });
        Assert.Equal(HttpStatusCode.Conflict, leave.StatusCode);

        var review = await admin.GetFromJsonAsync<JsonElement>($"/api/matching/requests/{requestId}/ranking");
        Assert.False(review.GetProperty("isStale").GetBoolean());
        Assert.Equal(mentorId, review.GetProperty("decision").GetProperty("mentorId").GetGuid());
        var menteeView = await student.GetFromJsonAsync<JsonElement>("/api/matching/request");
        Assert.False(menteeView.GetProperty("canRequest").GetBoolean());
        student.Dispose();
    }

    [Fact]
    public async Task The_administrator_can_leave_a_mentee_unmatched_and_assign_from_a_later_ranking()
    {
        await using var application = new PilotApplication();
        var (student, requestId) = await ApprovedMenteeRequestAsync(application, FixedMentee);
        await MentorAsync(application, Mentor(skills: ["Java"], interests: null, yearsOfExperience: null));
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        var rankingId = (await RankAsync(admin, requestId)).GetProperty("ranking").GetProperty("rankingId").GetGuid();

        using var left = await admin.PostAsJsonAsync($"/api/matching/requests/{requestId}/leave-unmatched",
            new { rankingId, reason = "No candidate shares the mentee's skills." });

        Assert.Equal(HttpStatusCode.OK, left.StatusCode);
        var review = await left.Content.ReadFromJsonAsync<JsonElement>();
        var decision = review.GetProperty("decision");
        Assert.Equal("LeftUnmatched", decision.GetProperty("outcome").GetString());
        Assert.Equal(rankingId, decision.GetProperty("rankingId").GetGuid());
        Assert.Equal("No candidate shares the mentee's skills.", decision.GetProperty("reason").GetString());
        Assert.Equal(JsonValueKind.Null, decision.GetProperty("mentorId").ValueKind);
        Assert.Equal("UnMatched", review.GetProperty("request").GetProperty("menteeStatus").GetString());
        Assert.Equal("UnMatched", (await student.GetFromJsonAsync<JsonElement>("/api/matching/request"))
            .GetProperty("status").GetString());

        var better = await MentorAsync(application, Mentor());
        var later = (await RankAsync(admin, requestId)).GetProperty("ranking").GetProperty("rankingId").GetGuid();
        using var assigned = await admin.PostAsJsonAsync($"/api/matching/requests/{requestId}/assignment",
            new { rankingId = later, mentorId = better });
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        Assert.Equal("Assigned", (await assigned.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("decision").GetProperty("outcome").GetString());
        student.Dispose();
    }
}
