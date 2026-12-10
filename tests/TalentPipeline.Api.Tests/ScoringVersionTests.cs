using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace TalentPipeline.Api.Tests;

public sealed class ScoringVersionTests
{
    private const string Password = "Synthetic!Pilot2026";

    // Same fixed mentee as MatchingTests. Against Mentor() the factor scores are
    // skills 75, goals 100, background 75, experience 100, interests 50.
    private static readonly object FixedMentee = new
    {
        skills = new[] { "AWS", "Machine learning", "Python", "SQL" },
        careerGoals = new[] { "Data engineering", "Cloud engineering" },
        professionalBackground = new[] { "Data analyst" },
        education = new[] { "Computer science" },
        interests = new[] { "Sustainability", "Robotics" },
        yearsExperience = 2
    };

    private static readonly object SkillsHeavy = new
    {
        skillsAlignment = 40, careerAndMentoringGoals = 10, professionalBackground = 10, experience = 10, interests = 30
    };

    [Fact]
    public async Task A_published_version_scores_subsequent_rankings_and_earlier_rankings_keep_their_scores()
    {
        await using var application = new PilotApplication();
        var (_, requestId) = await ApprovedMenteeRequestAsync(application, FixedMentee);
        await MentorAsync(application, Mentor());
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        var original = (await RankAsync(admin, requestId)).GetProperty("ranking");
        Assert.Equal("pilot-v1", original.GetProperty("formulaVersion").GetString());

        using var published = await admin.PostAsJsonAsync("/api/matching/scoring-versions", SkillsHeavy);

        Assert.Equal(HttpStatusCode.Created, published.StatusCode);
        var version = await published.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("pilot-v2", version.GetProperty("version").GetString());

        // The stored ranking keeps its version, weights and factor scores, and is stale under the new policy.
        var historical = await admin.GetFromJsonAsync<JsonElement>($"/api/matching/requests/{requestId}/ranking");
        Assert.True(historical.GetProperty("isStale").GetBoolean());
        Assert.Equal(original.GetRawText(), historical.GetProperty("ranking").GetRawText());

        var reranked = (await RankAsync(admin, requestId)).GetProperty("ranking");
        Assert.Equal("pilot-v2", reranked.GetProperty("formulaVersion").GetString());
        Assert.Equal(40, reranked.GetProperty("weights").GetProperty("skillsAlignment").GetInt32());
        // (75*40 + 100*10 + 75*10 + 100*10 + 50*30) / 100
        Assert.Equal(72.50m, reranked.GetProperty("candidates")[0].GetProperty("score").GetDecimal());
        var stored = await admin.GetFromJsonAsync<JsonElement>($"/api/matching/requests/{requestId}/ranking");
        Assert.False(stored.GetProperty("isStale").GetBoolean());
    }

    [Fact]
    public async Task Publishing_requires_the_five_weights_to_total_100_and_only_the_program_administrator_may_publish()
    {
        await using var application = new PilotApplication();
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");

        using var incomplete = await admin.PostAsJsonAsync("/api/matching/scoring-versions", new
        {
            skillsAlignment = 20, careerAndMentoringGoals = 20, professionalBackground = 25, experience = 25, interests = 5
        });
        Assert.Equal(HttpStatusCode.BadRequest, incomplete.StatusCode);
        var problem = await incomplete.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("The five factor weights must total 100%. They total 95%.",
            problem.GetProperty("errors").GetProperty("weights")[0].GetString());
        using var negative = await admin.PostAsJsonAsync("/api/matching/scoring-versions", new
        {
            skillsAlignment = 120, careerAndMentoringGoals = -20, professionalBackground = 0, experience = 0, interests = 0
        });
        Assert.Equal(HttpStatusCode.BadRequest, negative.StatusCode);

        using var universityAdmin = await SignInAsync(application, "UniversityAdministrator");
        using var forbidden = await universityAdmin.PostAsJsonAsync("/api/matching/scoring-versions", SkillsHeavy);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        var versions = await admin.GetFromJsonAsync<JsonElement[]>("/api/matching/scoring-versions");
        var seeded = Assert.Single(versions!);
        Assert.Equal("pilot-v1", seeded.GetProperty("version").GetString());
        Assert.Equal(25, seeded.GetProperty("weights").GetProperty("professionalBackground").GetInt32());
    }

    [Fact]
    public async Task Previewing_a_draft_shows_how_its_weights_reorder_the_synthetic_mentors_without_publishing()
    {
        await using var application = new PilotApplication();
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");

        using var previewed = await admin.PostAsJsonAsync("/api/matching/scoring-versions/preview", SkillsHeavy);

        previewed.EnsureSuccessStatusCode();
        var preview = await previewed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("pilot-v1", preview.GetProperty("publishedVersion").GetString());
        Assert.Equal(40, preview.GetProperty("draftWeights").GetProperty("skillsAlignment").GetInt32());
        Assert.Equal(20, preview.GetProperty("publishedWeights").GetProperty("skillsAlignment").GetInt32());
        // Synthetic mentee: 4 skills, goals {data, engineering}, background {data, analyst, statistics}, 1 year,
        // interests {robotics, sustainability}. Factor scores (skills, goals, background, experience, interests):
        // skills specialist 100/0/0/33.33/0, background specialist 0/0/100/100/0, shared interests 25/0/0/100/100.
        var candidates = preview.GetProperty("candidates").EnumerateArray().Select(candidate => (
            Name: candidate.GetProperty("mentorName").GetString(),
            DraftRank: candidate.GetProperty("draftRank").GetInt32(),
            DraftScore: candidate.GetProperty("draftScore").GetDecimal(),
            PublishedRank: candidate.GetProperty("publishedRank").GetInt32(),
            PublishedScore: candidate.GetProperty("publishedScore").GetDecimal())).ToArray();
        Assert.Equal(
        [
            ("Synthetic mentor C (shared interests)", 1, 50.00m, 2, 40.00m),
            ("Synthetic mentor A (skills specialist)", 2, 43.33m, 3, 28.33m),
            ("Synthetic mentor B (background specialist)", 3, 20.00m, 1, 50.00m)
        ], candidates);
        Assert.Equal(5, preview.GetProperty("candidates")[0].GetProperty("factors").GetArrayLength());
        Assert.False(string.IsNullOrWhiteSpace(preview.GetProperty("menteeSummary").GetString()));

        var versions = await admin.GetFromJsonAsync<JsonElement[]>("/api/matching/scoring-versions");
        Assert.Single(versions!);

        using var invalid = await admin.PostAsJsonAsync("/api/matching/scoring-versions/preview", new
        {
            skillsAlignment = 50, careerAndMentoringGoals = 50, professionalBackground = 50, experience = 0, interests = 0
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    private static object Mentor(string[]? skills = null, string? interests = "Sustainability",
        int? yearsOfExperience = 9, string mentoringGoals = "Help students grow data engineering careers") => new
    {
        businessUnit = "Research",
        primaryMajor = "Computer Science",
        professionalBackground = "Data platform lead",
        yearsOfExperience,
        skills = skills ?? ["Amazon Web Services", "ML", "Python"],
        mentoringGoals,
        mentoringDisciplines = "Cloud",
        interests,
        capacity = 2,
        isParticipating = true
    };

    private static async Task<(HttpClient Student, Guid RequestId)> ApprovedMenteeRequestAsync(
        PilotApplication application, object evidence)
    {
        var student = await SignInAsync(application, "Student");
        await ApproveProfileAsync(student, evidence);
        using var requested = await student.PostAsync("/api/matching/request", null);
        requested.EnsureSuccessStatusCode();
        return (student, (await requested.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("requestId").GetGuid());
    }

    private static async Task ApproveProfileAsync(HttpClient student, object evidence)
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

    private static async Task<Guid> MentorAsync(PilotApplication application, object profile)
    {
        using var mentor = application.CreateSession();
        var mentorId = await RegisterAndSignInAsync(mentor, "Mentor");
        using var saved = await mentor.PutAsJsonAsync("/api/mentor-profile", profile);
        saved.EnsureSuccessStatusCode();
        return mentorId;
    }

    private static async Task<JsonElement> RankAsync(HttpClient admin, Guid requestId)
    {
        using var ranked = await admin.PostAsync($"/api/matching/requests/{requestId}/ranking", null);
        ranked.EnsureSuccessStatusCode();
        return await ranked.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<HttpClient> SignInAsync(PilotApplication application, string role)
    {
        var client = application.CreateSession();
        await RegisterAndSignInAsync(client, role);
        return client;
    }

    private static async Task<Guid> RegisterAndSignInAsync(HttpClient client, string role)
    {
        var recoveryEmail = $"scoring-{Guid.NewGuid():N}@example.test";
        using var registered = await client.PostAsJsonAsync("/api/identity/register",
            new { recoveryEmail, password = Password, confirmPassword = Password, role });
        registered.EnsureSuccessStatusCode();
        var registration = await registered.Content.ReadFromJsonAsync<JsonElement>();
        using var login = await client.PostAsJsonAsync("/api/identity/login", new { login = recoveryEmail, password = Password });
        login.EnsureSuccessStatusCode();
        return registration.GetProperty("userId").GetGuid();
    }
}
