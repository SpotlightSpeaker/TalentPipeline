using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace TalentPipeline.Api.Tests;

public sealed class PrivatePostingTests(PilotApplication application) : IClassFixture<PilotApplication>
{
    private const string Board = "/api/opportunities";
    private const string Drafts = "/api/opportunities/private/draft";
    private const string Private = "/api/opportunities/private";

    private const string Description = """
        Data Platform Intern
        We build analytics tools for retail clients.

        Required qualifications:
        - Experience with Python and SQL
        - Coursework in ML
        - Familiarity with dbt pipelines

        Preferred qualifications:
        - K8s or AWS experience
        """;

    [Fact]
    public async Task Bob_drafts_required_and_preferred_qualifications_from_a_pasted_description()
    {
        using var mentee = await SignInAsync("Student");

        using var response = await mentee.PostAsJsonAsync(Drafts,
            new { postingUrl = "https://jobs.example.com/data-platform-intern", description = Description });

        response.EnsureSuccessStatusCode();
        var draft = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(draft.GetProperty("isExternal").GetBoolean());
        Assert.Equal(new[] { "Python", "SQL", "Machine Learning" }, Labels(draft, "required"));
        Assert.Equal(new[] { "Kubernetes", "Amazon Web Services" }, Labels(draft, "preferred"));
        Assert.All(draft.GetProperty("qualifications").EnumerateArray(),
            skill => Assert.False(skill.GetProperty("isConfirmed").GetBoolean()));
        Assert.Contains("Machine Learning",
            draft.GetProperty("vocabulary").EnumerateArray().Select(term => term.GetString()));
        Assert.False(string.IsNullOrWhiteSpace(draft.GetProperty("extractorVersion").GetString()));
    }

    [Fact]
    public async Task A_mentee_saves_corrected_qualifications_on_an_external_posting_only_they_can_see()
    {
        using var owner = await SignInAsync("Student");
        using var otherMentee = await SignInAsync("Student");
        using var admin = await SignInAsync("IbmProgramAdministrator");
        using var mentor = await SignInAsync("Mentor");

        using var created = await owner.PostAsJsonAsync(Private, PrivatePosting(
            required: ["Python", "sql", "dbt"], preferred: ["K8s"]));

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var path = created.Headers.Location!.OriginalString;
        var posting = await owner.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("private", posting.GetProperty("source").GetString());
        Assert.True(posting.GetProperty("isExternal").GetBoolean());
        Assert.Equal(new[] { "Python", "SQL", "dbt" }, Labels(posting, "required"));
        Assert.Equal(new[] { "Kubernetes" }, Labels(posting, "preferred"));
        Assert.All(posting.GetProperty("qualifications").EnumerateArray(),
            skill => Assert.True(skill.GetProperty("isConfirmed").GetBoolean()));
        Assert.True(posting.GetProperty("qualifications").EnumerateArray()
            .Single(skill => skill.GetProperty("label").GetString() == "dbt").GetProperty("needsReview").GetBoolean());
        var id = posting.GetProperty("id").GetGuid();
        Assert.Contains((await owner.GetFromJsonAsync<JsonElement[]>(Board))!, item => item.GetProperty("id").GetGuid() == id);

        foreach (var outsider in new[] { otherMentee, admin })
        {
            using var hidden = await outsider.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
            Assert.DoesNotContain((await outsider.GetFromJsonAsync<JsonElement[]>(Board))!,
                item => item.GetProperty("id").GetGuid() == id);
        }
        using var shortlistedByOther = await otherMentee.PostAsync(path + "/shortlist", null);
        Assert.Equal(HttpStatusCode.NotFound, shortlistedByOther.StatusCode);
        using var mentorRead = await mentor.GetAsync(path);
        Assert.Equal(HttpStatusCode.Forbidden, mentorRead.StatusCode);
        using var adminCreate = await admin.PostAsJsonAsync(Private, PrivatePosting());
        Assert.Equal(HttpStatusCode.Forbidden, adminCreate.StatusCode);

        using var tracked = await owner.PostAsync(path + "/shortlist", null);
        tracked.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task A_private_posting_on_an_approved_careers_domain_is_not_labeled_external()
    {
        using var mentee = await SignInAsync("Student");

        using var created = await mentee.PostAsJsonAsync(Private,
            PrivatePosting("https://careers.ibm.com/job/" + Guid.NewGuid().ToString("N")));

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var posting = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(posting.GetProperty("isExternal").GetBoolean());
    }

    [Fact]
    public async Task A_mentee_can_keep_at_most_three_private_postings_even_when_saving_simultaneously()
    {
        using var mentee = await SignInAsync("Student");
        using var otherMentee = await SignInAsync("Student");

        var attempts = await Task.WhenAll(Enumerable.Range(0, 5)
            .Select(_ => mentee.PostAsJsonAsync(Private, PrivatePosting())));

        try
        {
            Assert.Equal(3, attempts.Count(response => response.StatusCode == HttpStatusCode.Created));
            var refused = attempts.Where(response => response.StatusCode != HttpStatusCode.Created).ToArray();
            Assert.All(refused, response => Assert.Equal(HttpStatusCode.Conflict, response.StatusCode));
            var error = await refused[0].Content.ReadFromJsonAsync<JsonElement>();
            Assert.Contains("three", error.GetProperty("message").GetString());
        }
        finally
        {
            foreach (var response in attempts)
                response.Dispose();
        }

        Assert.Equal(3, (await mentee.GetFromJsonAsync<JsonElement[]>(Board))!
            .Count(item => item.GetProperty("source").GetString() == "private"));
        using var draft = await mentee.PostAsJsonAsync(Drafts,
            new { postingUrl = "https://jobs.example.com/" + Guid.NewGuid().ToString("N"), description = Description });
        Assert.Equal(HttpStatusCode.Conflict, draft.StatusCode);
        using var othersStillAllowed = await otherMentee.PostAsJsonAsync(Private, PrivatePosting());
        Assert.Equal(HttpStatusCode.Created, othersStillAllowed.StatusCode);
    }

    [Fact]
    public async Task Duplicates_of_a_saved_or_published_posting_are_detected_before_review_and_before_saving()
    {
        using var admin = await SignInAsync("IbmProgramAdministrator");
        using var mentee = await SignInAsync("Student");
        using var otherMentee = await SignInAsync("Student");
        var programUrl = "https://www.ibm.com/careers/" + Guid.NewGuid().ToString("N");
        using var published = await admin.PostAsJsonAsync(Board, new
        {
            title = "Research Intern", type = "internship", postingUrl = programUrl, requisitionId = "REQ-" + Guid.NewGuid()
        });
        Assert.Equal(HttpStatusCode.Created, published.StatusCode);
        var program = await published.Content.ReadFromJsonAsync<JsonElement>();
        var programId = program.GetProperty("id").GetGuid();
        var programRequisition = program.GetProperty("requisitionId").GetString();

        await AssertDuplicateAsync(await mentee.PostAsJsonAsync(Drafts, new { postingUrl = programUrl, description = Description }),
            programId);
        await AssertDuplicateAsync(await mentee.PostAsJsonAsync(Private, PrivatePosting(programUrl + "#apply")), programId);
        await AssertDuplicateAsync(await mentee.PostAsJsonAsync(Private, PrivatePosting(
            "https://careers.ibm.com/job/" + Guid.NewGuid().ToString("N"), requisitionId: programRequisition)), programId);

        var privateUrl = "https://jobs.example.com/" + Guid.NewGuid().ToString("N");
        using var saved = await mentee.PostAsJsonAsync(Private, PrivatePosting(privateUrl, requisitionId: "DP-42"));
        Assert.Equal(HttpStatusCode.Created, saved.StatusCode);
        var savedId = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        await AssertDuplicateAsync(await mentee.PostAsJsonAsync(Drafts, new { postingUrl = privateUrl, description = Description }),
            savedId);
        await AssertDuplicateAsync(await mentee.PostAsJsonAsync(Private, PrivatePosting(privateUrl + "#top")), savedId);
        await AssertDuplicateAsync(await mentee.PostAsJsonAsync(Private, PrivatePosting(requisitionId: "DP-42")), savedId);

        using var sameLinkForAnotherMentee = await otherMentee.PostAsJsonAsync(Private, PrivatePosting(privateUrl));
        Assert.Equal(HttpStatusCode.Created, sameLinkForAnotherMentee.StatusCode);
        Assert.Single((await mentee.GetFromJsonAsync<JsonElement[]>(Board))!,
            item => item.GetProperty("source").GetString() == "private");
    }

    [Fact]
    public async Task A_private_posting_needs_an_https_link_and_the_pasted_description()
    {
        using var mentee = await SignInAsync("Student");

        foreach (var (url, description) in new[]
                 {
                     ("http://jobs.example.com/intern", Description), ("https://user@jobs.example.com/intern", Description),
                     ("https://jobs.example.com/intern", " ")
                 })
        {
            using var draft = await mentee.PostAsJsonAsync(Drafts, new { postingUrl = url, description });
            Assert.Equal(HttpStatusCode.BadRequest, draft.StatusCode);
            using var saved = await mentee.PostAsJsonAsync(Private, new
            {
                title = "Data Platform Intern", type = "internship", postingUrl = url, description,
                requiredQualifications = new[] { "Python" }
            });
            Assert.Equal(HttpStatusCode.BadRequest, saved.StatusCode);
        }

        Assert.DoesNotContain((await mentee.GetFromJsonAsync<JsonElement[]>(Board))!,
            item => item.GetProperty("source").GetString() == "private");
    }

    private static async Task AssertDuplicateAsync(HttpResponseMessage response, Guid existingId)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var error = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(existingId, error.GetProperty("existingOpportunityId").GetGuid());
        }
    }

    private static object PrivatePosting(string? postingUrl = null, string[]? required = null, string[]? preferred = null,
        string? requisitionId = null) => new
    {
        title = "Data Platform Intern",
        type = "internship",
        postingUrl = postingUrl ?? "https://jobs.example.com/" + Guid.NewGuid().ToString("N"),
        description = Description,
        location = "Austin",
        requisitionId,
        requiredQualifications = required ?? ["Python"],
        preferredQualifications = preferred ?? []
    };

    private static string?[] Labels(JsonElement posting, string priority) => posting.GetProperty("qualifications")
        .EnumerateArray().Where(skill => skill.GetProperty("priority").GetString() == priority)
        .Select(skill => skill.GetProperty("label").GetString()).ToArray();

    private async Task<HttpClient> SignInAsync(string role)
    {
        var client = application.CreateSession();
        var recoveryEmail = "private-postings-" + Guid.NewGuid().ToString("N") + "@example.test";
        const string password = "Synthetic!Pilot2026";
        using var registered = await client.PostAsJsonAsync("/api/identity/register",
            new { recoveryEmail, password, confirmPassword = password, role });
        registered.EnsureSuccessStatusCode();
        using var login = await client.PostAsJsonAsync("/api/identity/login", new { login = recoveryEmail, password });
        login.EnsureSuccessStatusCode();
        return client;
    }
}
