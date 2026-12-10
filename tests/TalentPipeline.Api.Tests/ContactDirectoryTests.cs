using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using static TalentPipeline.Api.Tests.MatchingTests;

namespace TalentPipeline.Api.Tests;

public sealed class ContactDirectoryTests
{
    [Fact]
    public async Task Matched_mentor_and_mentee_see_each_others_email_address()
    {
        await using var application = new PilotApplication();
        using var pair = await AssignedPairAsync(application);

        var menteeView = await pair.Mentee.GetFromJsonAsync<JsonElement>("/api/directory");
        var mentor = Assert.Single(menteeView.EnumerateArray());
        Assert.Equal(pair.MentorId, mentor.GetProperty("userId").GetGuid());
        Assert.Equal("Mentor", mentor.GetProperty("role").GetString());
        Assert.Equal(pair.MentorEmail, mentor.GetProperty("email").GetString());
        Assert.Equal("CurrentMentor", mentor.GetProperty("relationship").GetString());

        var mentorView = await pair.Mentor.GetFromJsonAsync<JsonElement>("/api/directory");
        var mentee = Assert.Single(mentorView.EnumerateArray());
        Assert.Equal(pair.MenteeId, mentee.GetProperty("userId").GetGuid());
        Assert.Equal("Student", mentee.GetProperty("role").GetString());
        Assert.Equal(pair.MenteeEmail, mentee.GetProperty("email").GetString());
        Assert.Equal("CurrentMentee", mentee.GetProperty("relationship").GetString());

        var single = await pair.Mentee.GetFromJsonAsync<JsonElement>($"/api/directory/{pair.MentorId}");
        Assert.Equal(pair.MentorEmail, single.GetProperty("email").GetString());
    }

    [Fact]
    public async Task Unrelated_participants_cannot_retrieve_a_matched_participants_address()
    {
        await using var application = new PilotApplication();
        using var pair = await AssignedPairAsync(application);
        using var otherMentee = await SignInAsync(application, "Student");
        using var otherMentor = application.CreateSession();
        await RegisterAndSignInAsync(otherMentor, "Mentor");
        await SaveMentorAsync(otherMentor, Mentor());

        foreach (var outsider in new[] { otherMentee, otherMentor })
        {
            Assert.Empty((await outsider.GetFromJsonAsync<JsonElement>("/api/directory")).EnumerateArray());
            foreach (var participant in new[] { pair.MentorId, pair.MenteeId })
            {
                using var response = await outsider.GetAsync($"/api/directory/{participant}");
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            }
        }

        using var anonymous = application.CreateSession();
        using var signedOut = await anonymous.GetAsync("/api/directory");
        Assert.Equal(HttpStatusCode.Unauthorized, signedOut.StatusCode);
    }

    [Fact]
    public async Task Ending_the_assignment_removes_the_former_matchs_address_from_both_sides()
    {
        await using var application = new PilotApplication();
        using var pair = await AssignedPairAsync(application);
        // No public workflow ends an assignment until reassignment (ticket 19); end it the way a transfer will.
        await using (var connection = new SqlConnection(application.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE dbo.MentorAssignments SET EndedAt = SYSUTCDATETIME() WHERE MentorId = @MentorId";
            command.Parameters.AddWithValue("@MentorId", pair.MentorId);
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }

        Assert.Empty((await pair.Mentee.GetFromJsonAsync<JsonElement>("/api/directory")).EnumerateArray());
        Assert.Empty((await pair.Mentor.GetFromJsonAsync<JsonElement>("/api/directory")).EnumerateArray());
        using var menteeAsks = await pair.Mentee.GetAsync($"/api/directory/{pair.MentorId}");
        Assert.Equal(HttpStatusCode.NotFound, menteeAsks.StatusCode);
        using var mentorAsks = await pair.Mentor.GetAsync($"/api/directory/{pair.MenteeId}");
        Assert.Equal(HttpStatusCode.NotFound, mentorAsks.StatusCode);
    }

    [Fact]
    public async Task University_administrators_see_their_institutions_participants_and_program_administrators_see_the_program()
    {
        await using var application = new PilotApplication();
        using var pair = await AssignedPairAsync(application);
        using var unmatched = await SignInAsync(application, "Student");
        var unmatchedId = (await unmatched.GetFromJsonAsync<JsonElement>("/api/identity/session"))
            .GetProperty("userId").GetGuid();
        using var university = await SignInAsync(application, "UniversityAdministrator");
        using var program = await SignInAsync(application, "IbmProgramAdministrator");
        // The pilot seeds one university; a second program institution with a participant is arranged directly.
        var elsewhere = Guid.NewGuid();
        await using (var connection = new SqlConnection(application.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                DECLARE @Institution uniqueidentifier = NEWID();
                INSERT dbo.Institutions (Id, Name) VALUES (@Institution, 'Synthetic Partner University');
                INSERT dbo.PilotUsers (Id, InstitutionId, Role, UserName, NormalizedUserName, Email, NormalizedEmail,
                    EmailConfirmed, ConcurrencyStamp, LockoutEnabled, AccessFailedCount)
                VALUES (@Id, @Institution, 'Student', 'partner-mentee', 'PARTNER-MENTEE', 'partner@example.test',
                    'PARTNER@EXAMPLE.TEST', 0, NEWID(), 1, 0);
                """;
            command.Parameters.AddWithValue("@Id", elsewhere);
            await command.ExecuteNonQueryAsync();
        }

        var universityView = await Contacts(university);
        Assert.Equal(new[] { pair.MenteeId, pair.MentorId, unmatchedId }.Order(), universityView.Keys.Order());
        Assert.Equal(pair.MentorEmail, universityView[pair.MentorId].GetProperty("email").GetString());
        Assert.Equal(JsonValueKind.Null, universityView[pair.MentorId].GetProperty("relationship").ValueKind);
        using (var outside = await university.GetAsync($"/api/directory/{elsewhere}"))
            Assert.Equal(HttpStatusCode.NotFound, outside.StatusCode);
        Assert.Equal(pair.MenteeEmail, (await university.GetFromJsonAsync<JsonElement>($"/api/directory/{pair.MenteeId}"))
            .GetProperty("email").GetString());

        var programView = await Contacts(program);
        Assert.Equal(new[] { pair.MenteeId, pair.MentorId, unmatchedId, elsewhere }.Order(), programView.Keys.Order());
        Assert.Equal("partner@example.test", (await program.GetFromJsonAsync<JsonElement>($"/api/directory/{elsewhere}"))
            .GetProperty("email").GetString());
    }

    private static async Task<Dictionary<Guid, JsonElement>> Contacts(HttpClient caller) =>
        (await caller.GetFromJsonAsync<JsonElement>("/api/directory")).EnumerateArray()
        .ToDictionary(contact => contact.GetProperty("userId").GetGuid());

    internal sealed record AssignedPair(HttpClient Mentee, Guid MenteeId, string MenteeEmail, HttpClient Mentor,
        Guid MentorId, string MentorEmail, Guid AssignmentRequestId) : IDisposable
    {
        public void Dispose()
        {
            Mentee.Dispose();
            Mentor.Dispose();
        }
    }

    internal static async Task<AssignedPair> AssignedPairAsync(PilotApplication application)
    {
        var (mentee, requestId) = await ApprovedMenteeRequestAsync(application, FixedMentee);
        var mentor = application.CreateSession();
        var mentorId = await RegisterAndSignInAsync(mentor, "Mentor");
        await SaveMentorAsync(mentor, Mentor());
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        var rankingId = (await RankAsync(admin, requestId)).GetProperty("ranking").GetProperty("rankingId").GetGuid();
        using var assigned = await admin.PostAsJsonAsync($"/api/matching/requests/{requestId}/assignment",
            new { rankingId, mentorId });
        assigned.EnsureSuccessStatusCode();
        var menteeId = (await mentee.GetFromJsonAsync<JsonElement>("/api/identity/session")).GetProperty("userId").GetGuid();
        return new AssignedPair(mentee, menteeId, await EmailAsync(mentee), mentor, mentorId, await EmailAsync(mentor),
            requestId);
    }

    // The registration helpers sign up without a username, so the session username is the recovery email.
    private static async Task<string> EmailAsync(HttpClient session) =>
        (await session.GetFromJsonAsync<JsonElement>("/api/identity/session")).GetProperty("username").GetString()!;
}
