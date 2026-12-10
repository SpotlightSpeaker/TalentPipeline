using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace TalentPipeline.Api.Tests;

public sealed class MatchFactorTests(PilotApplication application) : IClassFixture<PilotApplication>
{
    private const string Password = "Synthetic!Pilot2026";

    // Worked example. Required weight 2, preferred weight 1; possible = 5 x 2 + 2 x 1 = 12.
    // Python matched (2) + TypeScript partial through JavaScript (1) + AWS matched through a certification (1) = 4.
    // SQL and Kubernetes are missing, dbt is outside the shared vocabulary and Machine Learning is only an interest,
    // so those two are unverified. 4 / 12 = 33%.
    private static readonly object WorkedProfile = new
    {
        skills = new[] { "Python", "JavaScript" },
        experience = new[] { "Data analysis" },
        education = new[] { "AWS Certified Cloud Practitioner" },
        interests = new[] { "Machine learning" }
    };

    private static readonly string[] WorkedRequired = ["Python", "SQL", "TypeScript", "Kubernetes", "dbt"];
    private static readonly string[] WorkedPreferred = ["AWS", "ML"];

    [Fact]
    public async Task Required_qualifications_count_twice_and_partial_matches_earn_half_credit()
    {
        using var mentee = await SignInAsync();
        await ApproveProfileAsync(mentee, WorkedProfile);
        var postingId = await SavePrivatePostingAsync(mentee, WorkedRequired, WorkedPreferred);

        var factor = await MatchFactorAsync(mentee, postingId);

        Assert.Equal("available", factor.GetProperty("status").GetString());
        Assert.Equal(33, factor.GetProperty("percentage").GetInt32());
        Assert.Equal(4, factor.GetProperty("earnedPoints").GetDouble());
        Assert.Equal(12, factor.GetProperty("possiblePoints").GetDouble());
        Assert.Equal(new Dictionary<string, string>
        {
            ["Python"] = "matched", ["SQL"] = "missing", ["TypeScript"] = "partial", ["Kubernetes"] = "missing",
            ["dbt"] = "unverified", ["Amazon Web Services"] = "matched", ["Machine Learning"] = "unverified"
        }, Qualifications(factor).ToDictionary(q => q.GetProperty("label").GetString()!,
            q => q.GetProperty("outcome").GetString()!));
        Assert.Equal(new[] { "education: AWS Certified Cloud Practitioner" },
            Evidence(Qualification(factor, "Amazon Web Services")));
        Assert.Equal(new[] { "skills: JavaScript" }, Evidence(Qualification(factor, "TypeScript")));
    }

    [Fact]
    public async Task The_explanation_separates_evidence_gaps_from_missing_qualifications_with_grounded_suggestions()
    {
        using var mentee = await SignInAsync();
        await ApproveProfileAsync(mentee, WorkedProfile);
        var postingId = await SavePrivatePostingAsync(mentee, WorkedRequired, WorkedPreferred);

        var factor = await MatchFactorAsync(mentee, postingId);

        Assert.Equal(JsonValueKind.Null, Qualification(factor, "Python").GetProperty("suggestion").ValueKind);
        Assert.Contains("JavaScript", Suggestion(factor, "TypeScript"));
        Assert.Contains("no evidence of SQL", Suggestion(factor, "SQL"));
        Assert.Contains("only as Machine learning (an interest)", Suggestion(factor, "Machine Learning"));
        Assert.Equal(new[] { "interests: Machine learning" }, Evidence(Qualification(factor, "Machine Learning")));
        Assert.Contains("outside the shared skill vocabulary", Suggestion(factor, "dbt"));
        Assert.Empty(Evidence(Qualification(factor, "Kubernetes")));
    }

    [Fact]
    public async Task Bob_shows_an_unavailable_state_without_an_approved_profile_relevant_evidence_or_scorable_qualifications()
    {
        using var mentee = await SignInAsync();
        var scorable = await SavePrivatePostingAsync(mentee, ["Python"], []);
        var unscorable = await SavePrivatePostingAsync(mentee, ["dbt", "Mainframe modernization"], []);
        var empty = await SavePrivatePostingAsync(mentee, [], []);

        Assert.Equal("ProfileNotApproved", (await MatchFactorAsync(mentee, scorable)).GetProperty("unavailableReason").GetString());

        await ApproveProfileAsync(mentee, new { interests = new[] { "Robotics" }, careerGoals = new[] { "Data science" } });
        var thin = await MatchFactorAsync(mentee, scorable);
        Assert.Equal("unavailable", thin.GetProperty("status").GetString());
        Assert.Equal("InsufficientEvidence", thin.GetProperty("unavailableReason").GetString());
        Assert.Equal(JsonValueKind.Null, thin.GetProperty("percentage").ValueKind);
        Assert.False(string.IsNullOrWhiteSpace(thin.GetProperty("message").GetString()));

        await ApproveProfileAsync(mentee, WorkedProfile);
        foreach (var postingId in new[] { unscorable, empty })
        {
            var factor = await MatchFactorAsync(mentee, postingId);
            Assert.Equal("NoScorableQualifications", factor.GetProperty("unavailableReason").GetString());
            Assert.Empty(Qualifications(factor));
        }
        Assert.Equal("available", (await MatchFactorAsync(mentee, scorable)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Approving_a_new_profile_or_editing_the_posting_recalculates_but_an_unapproved_draft_does_not()
    {
        using var admin = await SignInAsync("IbmProgramAdministrator");
        using var mentee = await SignInAsync();
        await ApproveProfileAsync(mentee, new { skills = new[] { "Python" } });
        var url = "https://www.ibm.com/careers/" + Guid.NewGuid().ToString("N");
        object Posting(string[] required) => new
        {
            title = "Cloud Intern", type = "internship", postingUrl = url,
            requiredQualifications = required, preferredQualifications = Array.Empty<string>()
        };
        using var published = await admin.PostAsJsonAsync("/api/opportunities", Posting(["Python", "SQL"]));
        Assert.Equal(HttpStatusCode.Created, published.StatusCode);
        var postingId = (await published.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var before = await MatchFactorAsync(mentee, postingId);
        Assert.Equal(50, before.GetProperty("percentage").GetInt32());

        await DraftProfileAsync(mentee, new { skills = new[] { "Python", "SQL" } });
        Assert.Equal(50, (await MatchFactorAsync(mentee, postingId)).GetProperty("percentage").GetInt32());

        await ApproveProfileAsync(mentee, new { skills = new[] { "Python", "SQL" } });
        var afterProfile = await MatchFactorAsync(mentee, postingId);
        Assert.Equal(100, afterProfile.GetProperty("percentage").GetInt32());
        Assert.NotEqual(before.GetProperty("profileApprovedAt").GetDateTimeOffset(),
            afterProfile.GetProperty("profileApprovedAt").GetDateTimeOffset());

        using var edited = await admin.PutAsJsonAsync($"/api/opportunities/{postingId}", Posting(["Python", "SQL", "Kubernetes"]));
        edited.EnsureSuccessStatusCode();
        var afterPosting = await MatchFactorAsync(mentee, postingId);
        Assert.Equal(67, afterPosting.GetProperty("percentage").GetInt32());
        Assert.True(afterPosting.GetProperty("postingVersion").GetInt64() > afterProfile.GetProperty("postingVersion").GetInt64());
    }

    [Fact]
    public async Task The_score_is_reproducible_owner_scoped_and_free_of_identity_details()
    {
        using var mentee = await SignInAsync();
        using var otherMentee = await SignInAsync();
        using var admin = await SignInAsync("IbmProgramAdministrator");
        await ApproveProfileAsync(mentee, WorkedProfile);
        var postingId = await SavePrivatePostingAsync(mentee, WorkedRequired, WorkedPreferred);
        var path = $"/api/opportunities/{postingId}/match-factor";

        var first = await mentee.GetStringAsync(path);
        var second = await mentee.GetStringAsync(path);

        Assert.Equal(first, second);
        Assert.Equal("match-factor-v1", JsonDocument.Parse(first).RootElement.GetProperty("formulaVersion").GetString());
        Assert.DoesNotContain("@", first);
        Assert.DoesNotContain("match-factor-", first.Replace("match-factor-v1", ""));
        using var hidden = await otherMentee.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using var forbidden = await admin.GetAsync(path);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    private static string Suggestion(JsonElement factor, string label) =>
        Qualification(factor, label).GetProperty("suggestion").GetString()!;

    private static JsonElement[] Qualifications(JsonElement factor) =>
        factor.GetProperty("qualifications").EnumerateArray().ToArray();

    private static JsonElement Qualification(JsonElement factor, string label) =>
        Qualifications(factor).Single(q => q.GetProperty("label").GetString() == label);

    private static string[] Evidence(JsonElement qualification) => qualification.GetProperty("evidence").EnumerateArray()
        .Select(fact => $"{fact.GetProperty("section").GetString()}: {fact.GetProperty("term").GetString()}").ToArray();

    private static async Task<JsonElement> MatchFactorAsync(HttpClient mentee, Guid postingId)
    {
        using var response = await mentee.GetAsync($"/api/opportunities/{postingId}/match-factor");
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<Guid> SavePrivatePostingAsync(HttpClient mentee, string[] required, string[] preferred)
    {
        using var created = await mentee.PostAsJsonAsync("/api/opportunities/private", new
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

    private static async Task ApproveProfileAsync(HttpClient student, object evidence)
    {
        var uploadId = await DraftProfileAsync(student, evidence);
        using var approved = await student.PostAsJsonAsync($"/api/mentee-profile/resumes/{uploadId}/approve",
            new { revision = 2 });
        approved.EnsureSuccessStatusCode();
    }

    private static async Task<Guid> DraftProfileAsync(HttpClient student, object evidence)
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
        return uploadId;
    }

    private async Task<HttpClient> SignInAsync(string role = "Student")
    {
        var client = application.CreateSession();
        var recoveryEmail = "match-factor-" + Guid.NewGuid().ToString("N") + "@example.test";
        using var registered = await client.PostAsJsonAsync("/api/identity/register",
            new { recoveryEmail, password = Password, confirmPassword = Password, role });
        registered.EnsureSuccessStatusCode();
        using var login = await client.PostAsJsonAsync("/api/identity/login", new { login = recoveryEmail, password = Password });
        login.EnsureSuccessStatusCode();
        return client;
    }
}
