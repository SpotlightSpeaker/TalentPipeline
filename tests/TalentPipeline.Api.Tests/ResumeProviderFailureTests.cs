using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using TalentPipeline.MenteeProfiles;

namespace TalentPipeline.Api.Tests;

public sealed class FailingBobApplication : PilotApplication
{
    protected override void ConfigureServices(IServiceCollection services) =>
        services.Replace(ServiceDescriptor.Singleton<IBobResumeProvider, FailingBobResumeProvider>());

    private sealed class FailingBobResumeProvider : IBobResumeProvider
    {
        public string Version => "failing-test-provider";

        public Task<MenteeProfessionalEvidence> ExtractAsync(MenteeProfessionalEvidence redactedEvidence,
            CancellationToken cancellationToken) =>
            throw new HttpRequestException("Synthetic provider outage");
    }
}

public sealed class ResumeProviderFailureTests(FailingBobApplication application) : IClassFixture<FailingBobApplication>
{
    [Fact]
    public async Task Provider_failure_asks_for_a_new_upload_and_deletes_the_stored_resume()
    {
        using var client = application.CreateSession();
        var username = $"resume-{Guid.NewGuid():N}";
        const string password = "Synthetic!Pilot2026";
        (await client.PostAsJsonAsync("/api/identity/register", new
        {
            username, recoveryEmail = $"{username}@example.test", password, confirmPassword = password, role = "Student"
        })).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("/api/identity/login", new { login = username, password })).EnsureSuccessStatusCode();

        using var body = new MultipartFormDataContent();
        using var file = new ByteArrayContent(Encoding.UTF8.GetBytes("Skills: Python, SQL\n"));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        body.Add(file, "file", "resume.txt");
        using var upload = await client.PostAsync("/api/mentee-profile/resumes", body);
        Assert.Equal(HttpStatusCode.Accepted, upload.StatusCode);
        var uploadId = (await upload.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("uploadId").GetGuid();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        JsonElement latest;
        do
        {
            await Task.Delay(TimeSpan.FromMilliseconds(200), timeout.Token);
            latest = (await client.GetFromJsonAsync<JsonElement>("/api/mentee-profile", timeout.Token)).GetProperty("latestUpload");
        } while (latest.GetProperty("status").GetString() == "Processing");

        Assert.Equal("NeedsReplacement", latest.GetProperty("status").GetString());
        Assert.Equal("ProcessingFailed", latest.GetProperty("replacementReason").GetString());

        await using var connection = new SqlConnection(application.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM dbo.MenteeResumeUploadPayloads WHERE UploadId = @id";
        command.Parameters.AddWithValue("@id", uploadId);
        Assert.Equal(0, (int)(await command.ExecuteScalarAsync())!);
    }
}
