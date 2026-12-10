using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace TalentPipeline.Api.Tests;

public sealed class OpportunityTests(PilotApplication application) : IClassFixture<PilotApplication>
{
    private const string Board = "/api/opportunities";

    [Fact]
    public async Task A_program_administrator_can_publish_and_close_a_posting_with_confirmed_qualifications()
    {
        using var admin = await SignInAsync("IbmProgramAdministrator");
        using var mentee = await SignInAsync("Student");
        using var universityAdmin = await SignInAsync("UniversityAdministrator");
        using var mentor = await SignInAsync("Mentor");

        using var forbidden = await universityAdmin.PostAsJsonAsync(Board, Posting());
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var forbiddenBoard = await mentor.GetAsync(Board);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenBoard.StatusCode);

        foreach (var invalidUrl in new[]
                 {
                     "http://www.ibm.com/careers", "https://www.ibm.com.invalid/careers",
                     "https://www.ibm.com@unapproved.example/careers", "https://www.ibm.com:8443/careers"
                 })
        {
            using var rejected = await admin.PostAsJsonAsync(Board, Posting(invalidUrl));
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        }

        var path = await PublishAsync(admin);
        var posting = await mentee.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("open", posting.GetProperty("status").GetString());
        Assert.Equal("program", posting.GetProperty("source").GetString());
        Assert.Collection(posting.GetProperty("qualifications").EnumerateArray(),
            skill =>
            {
                Assert.Equal("Machine Learning", skill.GetProperty("label").GetString());
                Assert.Equal("required", skill.GetProperty("priority").GetString());
                Assert.True(skill.GetProperty("isConfirmed").GetBoolean());
            },
            skill =>
            {
                Assert.Equal("Python", skill.GetProperty("label").GetString());
                Assert.Equal("preferred", skill.GetProperty("priority").GetString());
                Assert.True(skill.GetProperty("isConfirmed").GetBoolean());
            });
        var board = await mentee.GetFromJsonAsync<JsonElement[]>(
            $"{Board}?search=research&type=internship&workMode=remote&location=Raleigh&term=Summer%202027&interestTag=Research");
        Assert.Contains(board!, item => item.GetProperty("id").GetGuid() == posting.GetProperty("id").GetGuid());
        var mismatches = await mentee.GetFromJsonAsync<JsonElement[]>($"{Board}?search=research&workMode=hybrid");
        Assert.DoesNotContain(mismatches!, item => item.GetProperty("id").GetGuid() == posting.GetProperty("id").GetGuid());

        var url = posting.GetProperty("postingUrl").GetString();
        using var duplicate = await admin.PostAsJsonAsync(Board, Posting(url + "#description"));
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        using var edit = await admin.PutAsJsonAsync(path, Posting(url, required: ["SQL"]));
        edit.EnsureSuccessStatusCode();
        var edited = await mentee.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(2, edited.GetProperty("version").GetInt64());
        Assert.Contains(edited.GetProperty("qualifications").EnumerateArray(),
            skill => skill.GetProperty("label").GetString() == "SQL" && skill.GetProperty("priority").GetString() == "required");

        using var closed = await admin.PostAsync(path + "/close", null);
        closed.EnsureSuccessStatusCode();
        board = await mentee.GetFromJsonAsync<JsonElement[]>(Board);
        Assert.DoesNotContain(board!, item => item.GetProperty("id").GetGuid() == posting.GetProperty("id").GetGuid());
        var archived = await mentee.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("closed", archived.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Only_program_administrators_publish_edit_or_close_and_closed_postings_are_read_only()
    {
        using var admin = await SignInAsync("IbmProgramAdministrator");
        using var universityAdmin = await SignInAsync("UniversityAdministrator");
        using var mentee = await SignInAsync("Student");
        var path = await PublishAsync(admin);
        var url = (await admin.GetFromJsonAsync<JsonElement>(path)).GetProperty("postingUrl").GetString();

        foreach (var outsider in new[] { universityAdmin, mentee })
        {
            using var publish = await outsider.PostAsJsonAsync(Board, Posting());
            Assert.Equal(HttpStatusCode.Forbidden, publish.StatusCode);
            using var edit = await outsider.PutAsJsonAsync(path, Posting(url));
            Assert.Equal(HttpStatusCode.Forbidden, edit.StatusCode);
            using var close = await outsider.PostAsync(path + "/close", null);
            Assert.Equal(HttpStatusCode.Forbidden, close.StatusCode);
        }

        using var closed = await admin.PostAsync(path + "/close", null);
        closed.EnsureSuccessStatusCode();
        using var editClosed = await admin.PutAsJsonAsync(path, Posting(url, required: ["SQL"]));
        Assert.Equal(HttpStatusCode.Conflict, editClosed.StatusCode);
        var unchanged = await admin.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("closed", unchanged.GetProperty("status").GetString());
        Assert.Equal(1, unchanged.GetProperty("version").GetInt64());
        Assert.DoesNotContain(unchanged.GetProperty("qualifications").EnumerateArray(),
            skill => skill.GetProperty("label").GetString() == "SQL");

        using var missing = await admin.PutAsJsonAsync($"{Board}/{Guid.NewGuid()}", Posting());
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task An_unmatched_mentee_shortlists_and_explicitly_confirms_once_with_private_history()
    {
        using var admin = await SignInAsync("IbmProgramAdministrator");
        var path = await PublishAsync(admin);
        using var mentee = await SignInAsync("Student");
        using var otherMentee = await SignInAsync("Student");
        using var forbiddenTracker = await admin.GetAsync(Board + "/tracker");
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenTracker.StatusCode);

        Assert.Empty((await mentee.GetFromJsonAsync<JsonElement[]>(Board + "/tracker"))!);
        using var opened = await mentee.GetAsync(path);
        opened.EnsureSuccessStatusCode();
        Assert.Empty((await mentee.GetFromJsonAsync<JsonElement[]>(Board + "/tracker"))!);

        using var saved = await mentee.PostAsync(path + "/shortlist", null);
        saved.EnsureSuccessStatusCode();
        using var refused = await mentee.PostAsJsonAsync(path + "/confirm-submission", new { submitted = false });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var first = Assert.Single((await mentee.GetFromJsonAsync<JsonElement[]>(Board + "/tracker"))!);
        Assert.Equal("saved", first.GetProperty("status").GetString());
        Assert.Equal("saved", Assert.Single(first.GetProperty("history").EnumerateArray()).GetProperty("status").GetString());

        var confirmations = await Task.WhenAll(
            mentee.PostAsJsonAsync(path + "/confirm-submission", new { submitted = true }),
            mentee.PostAsJsonAsync(path + "/confirm-submission", new { submitted = true }));
        foreach (var confirmation in confirmations)
        {
            using (confirmation)
                confirmation.EnsureSuccessStatusCode();
        }

        using var resaved = await mentee.PostAsync(path + "/shortlist", null);
        resaved.EnsureSuccessStatusCode();
        var confirmed = Assert.Single((await mentee.GetFromJsonAsync<JsonElement[]>(Board + "/tracker"))!);
        Assert.Equal(first.GetProperty("id").GetGuid(), confirmed.GetProperty("id").GetGuid());
        Assert.Equal("applied", confirmed.GetProperty("status").GetString());
        Assert.Equal(new[] { "saved", "applied" },
            confirmed.GetProperty("history").EnumerateArray().Select(item => item.GetProperty("status").GetString()));
        Assert.Equal(confirmed.GetProperty("appliedAt").GetDateTimeOffset(),
            confirmed.GetProperty("history")[1].GetProperty("occurredAt").GetDateTimeOffset());
        Assert.Empty((await otherMentee.GetFromJsonAsync<JsonElement[]>(Board + "/tracker"))!);
    }

    private async Task<HttpClient> SignInAsync(string role)
    {
        var client = application.CreateSession();
        var recoveryEmail = "opportunities-" + Guid.NewGuid().ToString("N") + "@example.test";
        const string password = "Synthetic!Pilot2026";
        using var registered = await client.PostAsJsonAsync("/api/identity/register",
            new { recoveryEmail, password, confirmPassword = password, role });
        registered.EnsureSuccessStatusCode();
        using var login = await client.PostAsJsonAsync("/api/identity/login", new { login = recoveryEmail, password });
        login.EnsureSuccessStatusCode();
        return client;
    }

    private static async Task<string> PublishAsync(HttpClient admin)
    {
        using var response = await admin.PostAsJsonAsync(Board, Posting());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return response.Headers.Location!.OriginalString;
    }

    private static object Posting(string? postingUrl = null, string[]? required = null) => new
    {
        title = "Research Intern",
        type = "internship",
        businessUnit = "Research",
        location = "Raleigh",
        workMode = "remote",
        term = "Summer 2027",
        deadline = DateTime.UtcNow.AddDays(20).ToString("yyyy-MM-dd"),
        postingUrl = postingUrl ?? "https://www.ibm.com/careers/" + Guid.NewGuid().ToString("N"),
        description = "Work with the research team on learning models.",
        interestTags = new[] { "Research" },
        requiredQualifications = required ?? ["ML", "Machine Learning"],
        preferredQualifications = new[] { "Python", "ml" }
    };
}
