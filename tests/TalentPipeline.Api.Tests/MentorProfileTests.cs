using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace TalentPipeline.Api.Tests;

public sealed class MentorProfileTests(PilotApplication application) : IClassFixture<PilotApplication>
{
    private const string ProfilePath = "/api/mentor-profile";
    private const string AvailablePath = "/api/mentor-profiles/available";

    [Fact]
    public async Task A_mentor_can_save_and_reopen_a_professional_profile_under_a_stable_id()
    {
        using var mentor = application.CreateSession();
        var mentorId = await RegisterAndSignInAsync(mentor, "Mentor");
        using var missing = await mentor.GetAsync(ProfilePath);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        using var saved = await mentor.PutAsJsonAsync(ProfilePath, Profile());
        saved.EnsureSuccessStatusCode();

        using var updated = await mentor.PutAsJsonAsync(ProfilePath, Profile(capacity: 1));
        updated.EnsureSuccessStatusCode();
        var profile = await mentor.GetFromJsonAsync<JsonElement>(ProfilePath);
        Assert.Equal(mentorId, profile.GetProperty("mentorId").GetGuid());
        Assert.Equal("Built data pipelines for research teams.", profile.GetProperty("professionalBackground").GetString());
        Assert.Equal(8, profile.GetProperty("yearsOfExperience").GetInt32());
        Assert.Equal("Support students entering data engineering.", profile.GetProperty("mentoringGoals").GetString());
        Assert.Equal("Graduate students", profile.GetProperty("preferences").GetString());
        Assert.Equal(1, profile.GetProperty("capacity").GetInt32());
        Assert.Equal("UnMatched", profile.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Skill_aliases_are_deduplicated_and_unmapped_terms_are_preserved_for_review()
    {
        using var mentor = application.CreateSession();
        await RegisterAndSignInAsync(mentor, "Mentor");
        using var saved = await mentor.PutAsJsonAsync(ProfilePath, Profile());
        saved.EnsureSuccessStatusCode();

        var profile = await mentor.GetFromJsonAsync<JsonElement>(ProfilePath);
        Assert.Collection(profile.GetProperty("skills").EnumerateArray(),
            term =>
            {
                Assert.Equal("Machine Learning", term.GetProperty("label").GetString());
                Assert.False(term.GetProperty("needsReview").GetBoolean());
            },
            term =>
            {
                Assert.Equal("Cognitive Ergonomics", term.GetProperty("label").GetString());
                Assert.True(term.GetProperty("needsReview").GetBoolean());
            });
    }

    [Fact]
    public async Task Only_participating_mentors_appear_in_the_program_candidate_pool()
    {
        using var mentor = application.CreateSession();
        var mentorId = await RegisterAndSignInAsync(mentor, "Mentor");
        using var programAdmin = application.CreateSession();
        await RegisterAndSignInAsync(programAdmin, "IbmProgramAdministrator");

        using var participating = await mentor.PutAsJsonAsync(ProfilePath, Profile());
        participating.EnsureSuccessStatusCode();
        var candidates = await programAdmin.GetFromJsonAsync<JsonElement[]>(AvailablePath);
        var candidate = Assert.Single(candidates!, entry => entry.GetProperty("mentorId").GetGuid() == mentorId);
        Assert.Equal(2, candidate.GetProperty("availableSlots").GetInt32());
        Assert.DoesNotContain("email", candidate.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("username", candidate.GetRawText(), StringComparison.OrdinalIgnoreCase);

        using var optedOut = await mentor.PutAsJsonAsync(ProfilePath, Profile(isParticipating: false));
        optedOut.EnsureSuccessStatusCode();
        var profile = await optedOut.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("InActive", profile.GetProperty("status").GetString());
        Assert.Equal(0, profile.GetProperty("availableSlots").GetInt32());
        candidates = await programAdmin.GetFromJsonAsync<JsonElement[]>(AvailablePath);
        Assert.DoesNotContain(candidates!, entry => entry.GetProperty("mentorId").GetGuid() == mentorId);
    }

    [Fact]
    public async Task A_profile_rejects_unsupported_capacity_and_contact_text()
    {
        using var mentor = application.CreateSession();
        await RegisterAndSignInAsync(mentor, "Mentor");

        using var tooMuchCapacity = await mentor.PutAsJsonAsync(ProfilePath, Profile(capacity: 3));
        Assert.Equal(HttpStatusCode.BadRequest, tooMuchCapacity.StatusCode);
        using var contactText = await mentor.PutAsJsonAsync(ProfilePath,
            Profile(professionalBackground: "Contact me at synthetic-contact@example.test or (919) 555-0123."));
        Assert.Equal(HttpStatusCode.BadRequest, contactText.StatusCode);
        var problem = await contactText.Content.ReadAsStringAsync();
        Assert.Contains("ProfessionalBackground", problem);
        Assert.DoesNotContain("synthetic-contact@example.test", problem);

        using var missing = await mentor.GetAsync(ProfilePath);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Profile_edits_are_scoped_to_the_signed_in_mentor()
    {
        using var first = application.CreateSession();
        using var second = application.CreateSession();
        using var student = application.CreateSession();
        using var anonymous = await first.GetAsync(ProfilePath);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        await RegisterAndSignInAsync(first, "Mentor");
        await RegisterAndSignInAsync(second, "Mentor");
        await RegisterAndSignInAsync(student, "Student");

        using var saved = await first.PutAsJsonAsync(ProfilePath, Profile());
        saved.EnsureSuccessStatusCode();
        using var otherProfile = await second.GetAsync(ProfilePath);
        Assert.Equal(HttpStatusCode.NotFound, otherProfile.StatusCode);
        using var candidatePool = await first.GetAsync(AvailablePath);
        Assert.Equal(HttpStatusCode.Forbidden, candidatePool.StatusCode);
        using var studentEdit = await student.PutAsJsonAsync(ProfilePath, Profile());
        Assert.Equal(HttpStatusCode.Forbidden, studentEdit.StatusCode);
    }

    private static object Profile(int capacity = 2, bool isParticipating = true,
        string professionalBackground = "Built data pipelines for research teams.") => new
    {
        businessUnit = "Research",
        primaryMajor = "Computer Science",
        professionalBackground,
        yearsOfExperience = 8,
        skills = new[] { " ML ", "machine learning", "Cognitive Ergonomics" },
        mentoringGoals = "Support students entering data engineering.",
        mentoringDisciplines = "Data Science",
        interests = "Sustainability",
        preferences = "Graduate students",
        capacity,
        isParticipating
    };

    private static async Task<Guid> RegisterAndSignInAsync(HttpClient client, string role)
    {
        var recoveryEmail = $"mentor-profile-{Guid.NewGuid():N}@example.test";
        const string password = "Synthetic!Pilot2026";
        using var registered = await client.PostAsJsonAsync("/api/identity/register",
            new { recoveryEmail, password, confirmPassword = password, role });
        registered.EnsureSuccessStatusCode();
        var registration = await registered.Content.ReadFromJsonAsync<JsonElement>();
        using var login = await client.PostAsJsonAsync("/api/identity/login", new { login = recoveryEmail, password });
        login.EnsureSuccessStatusCode();
        return registration.GetProperty("userId").GetGuid();
    }
}
