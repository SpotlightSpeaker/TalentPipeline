using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace TalentPipeline.Api.Tests;

// Each test owns a database so the eligible mentor pool contains only that test's fixed profiles.
public sealed class MatchingTests
{
    private const string Password = "Synthetic!Pilot2026";

    // Fixed mentee: 4 skills, 3 goal terms (data, engineering, cloud),
    // 4 background terms (data, analyst, computer, science), 2 interests, 2 years.
    internal static readonly object FixedMentee = new
    {
        skills = new[] { "AWS", "Machine learning", "Python", "SQL" },
        careerGoals = new[] { "Data engineering", "Cloud engineering" },
        professionalBackground = new[] { "Data analyst" },
        education = new[] { "Computer science" },
        interests = new[] { "Sustainability", "Robotics" },
        yearsExperience = 2
    };

    [Fact]
    public async Task Fixed_profiles_produce_the_exact_weighted_score_and_store_the_formula_version()
    {
        await using var application = new PilotApplication();
        var (_, requestId) = await ApprovedMenteeRequestAsync(application, FixedMentee);
        var mentorId = await MentorAsync(application, Mentor());
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");

        var review = await RankAsync(admin, requestId);

        var ranking = review.GetProperty("ranking");
        Assert.Equal("pilot-v1", ranking.GetProperty("formulaVersion").GetString());
        var weights = ranking.GetProperty("weights");
        Assert.Equal(20, weights.GetProperty("skillsAlignment").GetInt32());
        Assert.Equal(20, weights.GetProperty("careerAndMentoringGoals").GetInt32());
        Assert.Equal(25, weights.GetProperty("professionalBackground").GetInt32());
        Assert.Equal(25, weights.GetProperty("experience").GetInt32());
        Assert.Equal(10, weights.GetProperty("interests").GetInt32());

        var candidate = Assert.Single(ranking.GetProperty("candidates").EnumerateArray());
        Assert.Equal(mentorId, candidate.GetProperty("mentorId").GetGuid());
        Assert.Equal(1, candidate.GetProperty("rank").GetInt32());
        // (75*20 + 100*20 + 75*25 + 100*25 + 50*10) / 100
        Assert.Equal(83.75m, candidate.GetProperty("score").GetDecimal());
        var factors = Factors(candidate);
        Assert.Equal(75m, factors["skillsAlignment"].GetProperty("score").GetDecimal());
        Assert.Equal(100m, factors["careerAndMentoringGoals"].GetProperty("score").GetDecimal());
        Assert.Equal(75m, factors["professionalBackground"].GetProperty("score").GetDecimal());
        Assert.Equal(100m, factors["experience"].GetProperty("score").GetDecimal());
        Assert.Equal(50m, factors["interests"].GetProperty("score").GetDecimal());

        // The stored ranking returns the same version and factor scores when reopened.
        var stored = await admin.GetFromJsonAsync<JsonElement>($"/api/matching/requests/{requestId}/ranking");
        Assert.False(stored.GetProperty("isStale").GetBoolean());
        Assert.Equal("pilot-v1", stored.GetProperty("ranking").GetProperty("formulaVersion").GetString());
        Assert.Equal(candidate.GetRawText(), stored.GetProperty("ranking").GetProperty("candidates")[0].GetRawText());
    }

    [Fact]
    public async Task Skill_aliases_count_as_shared_skills()
    {
        await using var application = new PilotApplication();
        var (_, requestId) = await ApprovedMenteeRequestAsync(application, new
        {
            skills = new[] { "AWS", "Machine learning" }, yearsExperience = 2
        });
        await MentorAsync(application, Mentor(skills: ["Amazon Web Services", "Machine Learning"]));
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");

        var candidate = (await RankAsync(admin, requestId)).GetProperty("ranking").GetProperty("candidates")[0];

        var skills = Factors(candidate)["skillsAlignment"];
        Assert.Equal(100m, skills.GetProperty("score").GetDecimal());
        Assert.Contains("Amazon Web Services", skills.GetProperty("explanation").GetString());
        Assert.Contains("Machine Learning", skills.GetProperty("explanation").GetString());
    }

    [Fact]
    public async Task Missing_evidence_gets_zero_credit_and_is_explained()
    {
        await using var application = new PilotApplication();
        var (_, requestId) = await ApprovedMenteeRequestAsync(application, FixedMentee);
        await MentorAsync(application, Mentor(interests: null, yearsOfExperience: null));
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");

        var candidate = (await RankAsync(admin, requestId)).GetProperty("ranking").GetProperty("candidates")[0];

        var factors = Factors(candidate);
        Assert.Equal(0m, factors["interests"].GetProperty("score").GetDecimal());
        Assert.Equal("Missing interests in the mentor profile.", factors["interests"].GetProperty("explanation").GetString());
        Assert.Equal(0m, factors["experience"].GetProperty("score").GetDecimal());
        Assert.Equal("Missing documented years of experience in the mentor profile.",
            factors["experience"].GetProperty("explanation").GetString());
        Assert.Equal(53.75m, candidate.GetProperty("score").GetDecimal());
    }

    [Fact]
    public async Task Experience_credits_a_lead_over_the_mentee_so_zero_documented_years_is_not_full_credit()
    {
        await using var application = new PilotApplication();
        var (_, requestId) = await ApprovedMenteeRequestAsync(application, new
        {
            skills = new[] { "Python" }, yearsExperience = 0
        });
        var none = await MentorAsync(application, Mentor(yearsOfExperience: 0));
        var some = await MentorAsync(application, Mentor(yearsOfExperience: 3));
        var lead = await MentorAsync(application, Mentor(yearsOfExperience: 12));
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");

        var candidates = (await RankAsync(admin, requestId)).GetProperty("ranking").GetProperty("candidates")
            .EnumerateArray().ToDictionary(candidate => candidate.GetProperty("mentorId").GetGuid(),
                candidate => Factors(candidate)["experience"]);

        Assert.Equal(0m, candidates[none].GetProperty("score").GetDecimal());
        Assert.Equal(60m, candidates[some].GetProperty("score").GetDecimal());
        Assert.Equal(100m, candidates[lead].GetProperty("score").GetDecimal());
        Assert.Equal("The mentor documents 3 years of experience; full credit needs 5 (the mentee's 0 plus a 5-year lead).",
            candidates[some].GetProperty("explanation").GetString());
    }

    [Fact]
    public async Task Equal_scores_are_ordered_by_mentor_id_and_only_three_candidates_return()
    {
        await using var application = new PilotApplication();
        var (_, requestId) = await ApprovedMenteeRequestAsync(application, FixedMentee);
        var tied = new[]
        {
            await MentorAsync(application, Mentor()), await MentorAsync(application, Mentor()),
            await MentorAsync(application, Mentor())
        };
        var weaker = await MentorAsync(application, Mentor(interests: "Robotics and astronomy", skills: ["Python"]));
        var strongest = await MentorAsync(application, Mentor(interests: "Sustainability and robotics"));
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");

        var candidates = (await RankAsync(admin, requestId)).GetProperty("ranking").GetProperty("candidates")
            .EnumerateArray().ToArray();

        Assert.Equal(3, candidates.Length);
        Assert.Equal([1, 2, 3], candidates.Select(candidate => candidate.GetProperty("rank").GetInt32()));
        Assert.Equal(strongest, candidates[0].GetProperty("mentorId").GetGuid());
        var expectedTies = tied.Order().Take(2).ToArray();
        Assert.Equal(expectedTies, candidates.Skip(1).Select(candidate => candidate.GetProperty("mentorId").GetGuid()));
        Assert.Equal(candidates[1].GetProperty("score").GetDecimal(), candidates[2].GetProperty("score").GetDecimal());
        Assert.DoesNotContain(weaker, candidates.Select(candidate => candidate.GetProperty("mentorId").GetGuid()));
    }

    [Fact]
    public async Task Mentors_who_are_not_participating_or_have_no_open_capacity_are_excluded()
    {
        await using var application = new PilotApplication();
        var (_, requestId) = await ApprovedMenteeRequestAsync(application, FixedMentee);
        var eligible = await MentorAsync(application, Mentor(interests: null));
        await MentorAsync(application, Mentor(isParticipating: false));
        var full = await MentorAsync(application, Mentor(capacity: 1));
        // No public workflow assigns mentees until ticket 06; arrange a full mentor directly.
        await using (var connection = new SqlConnection(application.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE dbo.MentorProfiles SET CurrentMenteeCount = 1 WHERE MentorId = @MentorId";
            command.Parameters.AddWithValue("@MentorId", full);
            await command.ExecuteNonQueryAsync();
        }
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");

        var candidates = (await RankAsync(admin, requestId)).GetProperty("ranking").GetProperty("candidates");

        var candidate = Assert.Single(candidates.EnumerateArray());
        Assert.Equal(eligible, candidate.GetProperty("mentorId").GetGuid());
    }

    [Fact]
    public async Task Location_and_scheduling_availability_do_not_change_the_ranking_or_freshness()
    {
        await using var application = new PilotApplication();
        var (_, requestId) = await ApprovedMenteeRequestAsync(application, FixedMentee);
        using var first = application.CreateSession();
        await RegisterAndSignInAsync(first, "Mentor");
        await SaveMentorAsync(first, Mentor(location: "Austin", schedulingAvailability: "Weekday mornings"));
        await MentorAsync(application, Mentor(interests: "Sustainability and robotics", location: "Raleigh"));
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        var before = (await RankAsync(admin, requestId)).GetProperty("ranking").GetProperty("candidates").GetRawText();

        await SaveMentorAsync(first, Mentor(location: "Remote", schedulingAvailability: "Weekend evenings"));

        var review = await admin.GetFromJsonAsync<JsonElement>($"/api/matching/requests/{requestId}/ranking");
        Assert.False(review.GetProperty("isStale").GetBoolean());
        var after = (await RankAsync(admin, requestId)).GetProperty("ranking").GetProperty("candidates").GetRawText();
        Assert.Equal(before, after);
    }

    [Fact]
    public async Task Profile_or_capacity_changes_mark_the_list_stale_until_the_administrator_reranks()
    {
        await using var application = new PilotApplication();
        var (_, requestId) = await ApprovedMenteeRequestAsync(application, FixedMentee);
        using var mentor = application.CreateSession();
        var mentorId = await RegisterAndSignInAsync(mentor, "Mentor");
        await SaveMentorAsync(mentor, Mentor());
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        var original = await RankAsync(admin, requestId);
        Assert.False(original.GetProperty("isStale").GetBoolean());

        await SaveMentorAsync(mentor, Mentor(interests: "Sustainability and robotics"));
        var stale = await admin.GetFromJsonAsync<JsonElement>($"/api/matching/requests/{requestId}/ranking");
        Assert.True(stale.GetProperty("isStale").GetBoolean());
        Assert.Equal(83.75m, stale.GetProperty("ranking").GetProperty("candidates")[0].GetProperty("score").GetDecimal());

        var refreshed = await RankAsync(admin, requestId);
        Assert.False(refreshed.GetProperty("isStale").GetBoolean());
        Assert.NotEqual(original.GetProperty("ranking").GetProperty("rankingId").GetGuid(),
            refreshed.GetProperty("ranking").GetProperty("rankingId").GetGuid());
        var candidate = refreshed.GetProperty("ranking").GetProperty("candidates")[0];
        Assert.Equal(mentorId, candidate.GetProperty("mentorId").GetGuid());
        Assert.Equal(88.75m, candidate.GetProperty("score").GetDecimal());

        await SaveMentorAsync(mentor, Mentor(interests: "Sustainability and robotics", capacity: 1));
        var capacityChanged = await admin.GetFromJsonAsync<JsonElement>($"/api/matching/requests/{requestId}/ranking");
        Assert.True(capacityChanged.GetProperty("isStale").GetBoolean());
    }

    [Fact]
    public async Task A_mentee_needs_an_approved_profile_to_request_matching_and_requests_once()
    {
        await using var application = new PilotApplication();
        using var student = await SignInAsync(application, "Student");
        var initial = await student.GetFromJsonAsync<JsonElement>("/api/matching/request");
        Assert.False(initial.GetProperty("canRequest").GetBoolean());
        using var early = await student.PostAsync("/api/matching/request", null);
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);

        await ApproveProfileAsync(student, FixedMentee);
        var ready = await student.GetFromJsonAsync<JsonElement>("/api/matching/request");
        Assert.True(ready.GetProperty("canRequest").GetBoolean());
        using var first = await student.PostAsync("/api/matching/request", null);
        first.EnsureSuccessStatusCode();
        using var second = await student.PostAsync("/api/matching/request", null);
        second.EnsureSuccessStatusCode();
        Assert.Equal((await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("requestId").GetGuid(),
            (await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("requestId").GetGuid());
        var requested = await student.GetFromJsonAsync<JsonElement>("/api/matching/request");
        Assert.False(requested.GetProperty("canRequest").GetBoolean());

        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        var requests = await admin.GetFromJsonAsync<JsonElement[]>("/api/matching/requests");
        Assert.Single(requests!);
        using var studentList = await student.GetAsync("/api/matching/requests");
        Assert.Equal(HttpStatusCode.Forbidden, studentList.StatusCode);
    }

    internal static Dictionary<string, JsonElement> Factors(JsonElement candidate) => candidate.GetProperty("factors")
        .EnumerateArray().ToDictionary(factor => factor.GetProperty("factor").GetString()!);

    internal static object Mentor(string[]? skills = null, string? interests = "Sustainability",
        int? yearsOfExperience = 9, int capacity = 2, bool isParticipating = true, string? location = null,
        string? schedulingAvailability = null) => new
    {
        businessUnit = "Research",
        primaryMajor = "Computer Science",
        professionalBackground = "Data platform lead",
        yearsOfExperience,
        skills = skills ?? ["Amazon Web Services", "ML", "Python"],
        mentoringGoals = "Help students grow data engineering careers",
        mentoringDisciplines = "Cloud",
        interests,
        location,
        schedulingAvailability,
        capacity,
        isParticipating
    };

    internal static async Task<(HttpClient Student, Guid RequestId)> ApprovedMenteeRequestAsync(
        PilotApplication application, object evidence)
    {
        var student = await SignInAsync(application, "Student");
        await ApproveProfileAsync(student, evidence);
        using var requested = await student.PostAsync("/api/matching/request", null);
        requested.EnsureSuccessStatusCode();
        return (student, (await requested.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("requestId").GetGuid());
    }

    internal static async Task ApproveProfileAsync(HttpClient student, object evidence)
    {
        using var body = new MultipartFormDataContent();
        using var file = new ByteArrayContent(Encoding.UTF8.GetBytes("Skills: Python\n"));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        body.Add(file, "file", "resume.txt");
        using var uploaded = await student.PostAsync("/api/mentee-profile/resumes", body);
        Assert.Equal(HttpStatusCode.Accepted, uploaded.StatusCode);
        var uploadId = (await uploaded.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("uploadId").GetGuid();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while ((await student.GetFromJsonAsync<JsonElement>("/api/mentee-profile", timeout.Token))
               .GetProperty("latestUpload").GetProperty("status").GetString() == "Processing")
            await Task.Delay(TimeSpan.FromMilliseconds(200), timeout.Token);

        using var revised = await student.PutAsJsonAsync($"/api/mentee-profile/resumes/{uploadId}/draft",
            new { revision = 1, evidence });
        revised.EnsureSuccessStatusCode();
        using var approved = await student.PostAsJsonAsync($"/api/mentee-profile/resumes/{uploadId}/approve",
            new { revision = 2 });
        approved.EnsureSuccessStatusCode();
    }

    internal static async Task<Guid> MentorAsync(PilotApplication application, object profile)
    {
        using var mentor = application.CreateSession();
        var mentorId = await RegisterAndSignInAsync(mentor, "Mentor");
        await SaveMentorAsync(mentor, profile);
        return mentorId;
    }

    internal static async Task SaveMentorAsync(HttpClient mentor, object profile)
    {
        using var saved = await mentor.PutAsJsonAsync("/api/mentor-profile", profile);
        saved.EnsureSuccessStatusCode();
    }

    internal static async Task<JsonElement> RankAsync(HttpClient admin, Guid requestId)
    {
        using var ranked = await admin.PostAsync($"/api/matching/requests/{requestId}/ranking", null);
        ranked.EnsureSuccessStatusCode();
        return await ranked.Content.ReadFromJsonAsync<JsonElement>();
    }

    internal static async Task<HttpClient> SignInAsync(PilotApplication application, string role)
    {
        var client = application.CreateSession();
        await RegisterAndSignInAsync(client, role);
        return client;
    }

    internal static async Task<Guid> RegisterAndSignInAsync(HttpClient client, string role)
    {
        var recoveryEmail = $"matching-{Guid.NewGuid():N}@example.test";
        using var registered = await client.PostAsJsonAsync("/api/identity/register",
            new { recoveryEmail, password = Password, confirmPassword = Password, role });
        registered.EnsureSuccessStatusCode();
        var registration = await registered.Content.ReadFromJsonAsync<JsonElement>();
        using var login = await client.PostAsJsonAsync("/api/identity/login", new { login = recoveryEmail, password = Password });
        login.EnsureSuccessStatusCode();
        return registration.GetProperty("userId").GetGuid();
    }
}
