using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace TalentPipeline.Api.Tests;

public sealed class MenteeProfileTests(PilotApplication application) : IClassFixture<PilotApplication>
{
    [Fact]
    public async Task Text_resume_requires_approval_and_replacement_keeps_active_evidence()
    {
        using var client = await SignInAsync();
        var first = await UploadAsync(client, "resume.txt", Encoding.UTF8.GetBytes(
            "Jane Synthetic\nprivate@example.test | (212) 555-0123\nSkills: Python, SQL\nExperience: 2 years of experience\n"));

        var review = await WaitForAsync(client, first, "ReadyForReview");
        var profileId = review.GetProperty("profileId").GetGuid();
        Assert.Equal(JsonValueKind.Null, review.GetProperty("approved").ValueKind);
        var draft = review.GetProperty("latestUpload").GetProperty("draft");
        Assert.Equal(["Python", "SQL"], draft.GetProperty("skills").EnumerateArray().Select(skill => skill.GetString()!).ToArray());
        Assert.Equal(2, draft.GetProperty("yearsExperience").GetInt32());
        Assert.DoesNotContain("private@example.test", review.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Jane Synthetic", review.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("555-0123", review.GetRawText(), StringComparison.OrdinalIgnoreCase);

        using var edit = await client.PutAsJsonAsync($"/api/mentee-profile/resumes/{first}/draft",
            new { revision = 1, evidence = new { skills = new[] { "Python", "Data analysis" }, yearsExperience = 2 } });
        edit.EnsureSuccessStatusCode();
        using var staleApproval = await client.PostAsJsonAsync($"/api/mentee-profile/resumes/{first}/approve", new { revision = 1 });
        Assert.Equal(HttpStatusCode.Conflict, staleApproval.StatusCode);
        using var approval = await client.PostAsJsonAsync($"/api/mentee-profile/resumes/{first}/approve", new { revision = 2 });
        approval.EnsureSuccessStatusCode();

        var second = await UploadAsync(client, "next-resume.txt", Encoding.UTF8.GetBytes("Skills: Java\n"));
        var replacement = await WaitForAsync(client, second, "ReadyForReview");
        Assert.Equal(profileId, replacement.GetProperty("profileId").GetGuid());
        Assert.Equal(first, replacement.GetProperty("approved").GetProperty("uploadId").GetGuid());
        Assert.Contains("Data analysis", replacement.GetProperty("approved").GetProperty("evidence").GetRawText());

        using var replacementApproval = await client.PostAsJsonAsync($"/api/mentee-profile/resumes/{second}/approve", new { revision = 1 });
        replacementApproval.EnsureSuccessStatusCode();
        var active = await ReadAsync(client);
        Assert.Equal(profileId, active.GetProperty("profileId").GetGuid());
        Assert.Equal(second, active.GetProperty("approved").GetProperty("uploadId").GetGuid());
        Assert.Equal("Java", active.GetProperty("approved").GetProperty("evidence").GetProperty("skills")[0].GetString());
    }

    [Theory]
    [InlineData("pdf")]
    [InlineData("docx")]
    public async Task Text_based_document_formats_produce_professional_evidence(string format)
    {
        using var client = await SignInAsync();
        var bytes = format == "pdf" ? BuildPdf("Skills: Python, SQL") : BuildDocx("Skills: Python, SQL");
        var id = await UploadAsync(client, $"resume.{format}", bytes);

        var profile = await WaitForAsync(client, id, "ReadyForReview");
        var skills = profile.GetProperty("latestUpload").GetProperty("draft").GetProperty("skills");
        Assert.Equal(["Python", "SQL"], skills.EnumerateArray().Select(skill => skill.GetString()!).ToArray());
    }

    [Fact]
    public async Task Scanned_resume_asks_for_a_text_based_replacement()
    {
        using var client = await SignInAsync();
        var id = await UploadAsync(client, "scanned.pdf", BuildPdf(null));

        var profile = await WaitForAsync(client, id, "NeedsReplacement");
        Assert.Equal("NoExtractablePdfText", profile.GetProperty("latestUpload").GetProperty("replacementReason").GetString());
        using var approval = await client.PostAsJsonAsync($"/api/mentee-profile/resumes/{id}/approve", new { revision = 1 });
        Assert.Equal(HttpStatusCode.Conflict, approval.StatusCode);
        Assert.Equal(JsonValueKind.Null, profile.GetProperty("approved").ValueKind);
    }

    [Fact]
    public async Task Identifying_information_in_an_unclear_resume_is_never_published_as_evidence()
    {
        using var client = await SignInAsync();
        var id = await UploadAsync(client, "private.txt", Encoding.UTF8.GetBytes(
            "Private Test\nEmail: private@example.test\nPassport: XYZ123456\nSkills: private@example.test | Python\n"));

        var profile = await WaitForAsync(client, id, "NeedsReplacement");
        Assert.Equal("NoSafeProfessionalEvidence", profile.GetProperty("latestUpload").GetProperty("replacementReason").GetString());
        Assert.Equal(JsonValueKind.Null, profile.GetProperty("latestUpload").GetProperty("draft").ValueKind);
        Assert.DoesNotContain("Private Test", profile.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("XYZ123456", profile.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Only_the_owner_can_publish_a_draft_and_edits_cannot_store_private_values()
    {
        using var owner = await SignInAsync();
        using var otherStudent = await SignInAsync();
        using var mentor = await SignInAsync("Mentor");
        var id = await UploadAsync(owner, "resume.txt", Encoding.UTF8.GetBytes("Skills: Python\n"));
        await WaitForAsync(owner, id, "ReadyForReview");

        using var forbidden = await mentor.GetAsync("/api/mentee-profile");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var otherApproval = await otherStudent.PostAsJsonAsync($"/api/mentee-profile/resumes/{id}/approve", new { revision = 1 });
        Assert.Equal(HttpStatusCode.Conflict, otherApproval.StatusCode);

        using var unsafeEdit = await owner.PutAsJsonAsync($"/api/mentee-profile/resumes/{id}/draft",
            new { revision = 1, evidence = new { skills = new[] { "private@example.test" } } });
        Assert.Equal(HttpStatusCode.BadRequest, unsafeEdit.StatusCode);
        var unchanged = await ReadAsync(owner);
        Assert.Equal("Python", unchanged.GetProperty("latestUpload").GetProperty("draft").GetProperty("skills")[0].GetString());
    }

    private static byte[] BuildPdf(string? text)
    {
        var builder = new PdfDocumentBuilder();
        var page = builder.AddPage(595, 842);
        if (text is { } line)
        {
            var font = builder.AddStandard14Font(Standard14Font.Helvetica);
            page.AddText(line, 12, new PdfPoint(32, 740), font);
        }
        else
        {
            var image = Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGN48+YNAAWMAsVhn3kZAAAAAElFTkSuQmCC");
            page.AddPng(image, new PdfRectangle(32, 710, 530, 810));
        }
        return builder.Build();
    }

    private static byte[] BuildDocx(string text)
    {
        using var buffer = new MemoryStream();
        using (var document = WordprocessingDocument.Create(buffer, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            main.Document = new Document(new Body(new Paragraph(new Run(new Text(text)))));
        }
        return buffer.ToArray();
    }

    private async Task<HttpClient> SignInAsync(string role = "Student")
    {
        var client = application.CreateSession();
        var username = $"resume-{Guid.NewGuid():N}";
        const string password = "Synthetic!Pilot2026";
        using var registration = await client.PostAsJsonAsync("/api/identity/register",
            new { username, recoveryEmail = $"{username}@example.test", password, confirmPassword = password, role });
        registration.EnsureSuccessStatusCode();
        using var login = await client.PostAsJsonAsync("/api/identity/login", new { login = username, password });
        login.EnsureSuccessStatusCode();
        return client;
    }

    private static async Task<Guid> UploadAsync(HttpClient client, string fileName, byte[] bytes)
    {
        using var body = new MultipartFormDataContent();
        using var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        body.Add(file, "file", fileName);
        using var response = await client.PostAsync("/api/mentee-profile/resumes", body);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("uploadId").GetGuid();
    }

    private static Task<JsonElement> ReadAsync(HttpClient client) =>
        client.GetFromJsonAsync<JsonElement>("/api/mentee-profile");

    private static async Task<JsonElement> WaitForAsync(HttpClient client, Guid uploadId, string status)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (true)
        {
            var profile = await client.GetFromJsonAsync<JsonElement>("/api/mentee-profile", timeout.Token);
            var upload = profile.GetProperty("latestUpload");
            Assert.Equal(uploadId, upload.GetProperty("uploadId").GetGuid());
            var actual = upload.GetProperty("status").GetString();
            if (actual != "Processing")
            {
                Assert.Equal(status, actual);
                return profile;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(200), timeout.Token);
        }
    }
}
