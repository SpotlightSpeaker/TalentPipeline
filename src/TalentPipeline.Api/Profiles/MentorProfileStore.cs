using System.Text.Json;
using Dapper;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Profiles;

public sealed class MentorProfileStore(SqlConnectionFactory connections)
{
    private const string Projection = """
        SELECT MentorId, BusinessUnit, PrimaryMajor, ProfessionalBackground, YearsOfExperience,
            SkillsJson, MentoringGoals, MentoringDisciplines, Interests, Preferences, Location,
            SchedulingAvailability, IsParticipating, Capacity, CurrentMenteeCount, Status,
            AvailableSlots, IsEligible
        FROM dbo.MentorProfiles
        WHERE InstitutionId = @InstitutionId
        """;

    public async Task<MentorProfile?> GetAsync(Guid mentorId, Guid institutionId, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var row = await connection.QuerySingleOrDefaultAsync<ProfileRow>(new CommandDefinition(
            Projection + " AND MentorId = @MentorId",
            new { MentorId = mentorId, InstitutionId = institutionId }, cancellationToken: cancellationToken));
        return row?.ToProfile();
    }

    public async Task<AvailableMentorProfile[]> GetAvailableAsync(Guid institutionId, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<AvailableRow>(new CommandDefinition("""
            SELECT MentorId, BusinessUnit, PrimaryMajor, ProfessionalBackground, YearsOfExperience,
                SkillsJson, MentoringGoals, MentoringDisciplines, Interests, AvailableSlots
            FROM dbo.MentorProfiles
            WHERE InstitutionId = @InstitutionId AND IsEligible = 1
            ORDER BY MentorId
            """, new { InstitutionId = institutionId }, cancellationToken: cancellationToken));
        return rows.Select(row => new AvailableMentorProfile(row.MentorId, row.BusinessUnit, row.PrimaryMajor,
            row.ProfessionalBackground, row.YearsOfExperience, ReadSkills(row.SkillsJson), row.MentoringGoals,
            row.MentoringDisciplines, row.Interests, row.AvailableSlots)).ToArray();
    }

    // Returns the saved profile, or the field and message that refused the save.
    public async Task<(MentorProfile? Profile, string? Field, string? Error)> SaveAsync(Guid mentorId,
        Guid institutionId, MentorProfileRequest request, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var current = await connection.QuerySingleOrDefaultAsync<CurrentRow>(new CommandDefinition("""
            SELECT CurrentMenteeCount AS Count, ParticipationChange AS Change
            FROM dbo.MentorProfiles WITH (UPDLOCK, HOLDLOCK)
            WHERE MentorId = @MentorId AND InstitutionId = @InstitutionId;
            """, new { mentorId, institutionId }, transaction, cancellationToken: cancellationToken));
        if (current?.Count > request.Capacity)
            return (null, nameof(request.Capacity), "Capacity cannot be lower than your number of current mentees.");
        // An open leave, withdrawal, or completion keeps the mentor InActive until a return is reported.
        if (current?.Change is not null && request.IsParticipating == true)
            return (null, nameof(request.IsParticipating), current.Change == "Leave"
                ? "Report your return from leave before participating again."
                : "Your participation has ended. Contact an IBM Program Administrator to rejoin.");

        var row = await connection.QuerySingleAsync<ProfileRow>(new CommandDefinition("""
            IF NOT EXISTS (SELECT 1 FROM dbo.MentorProfiles WHERE MentorId = @MentorId)
                INSERT dbo.MentorProfiles (MentorId, InstitutionId, BusinessUnit, PrimaryMajor,
                    ProfessionalBackground, YearsOfExperience, SkillsJson, MentoringGoals,
                    MentoringDisciplines, Interests, Preferences, Location, SchedulingAvailability,
                    IsParticipating, Capacity)
                VALUES (@MentorId, @InstitutionId, @BusinessUnit, @PrimaryMajor, @ProfessionalBackground,
                    @YearsOfExperience, @SkillsJson, @MentoringGoals, @MentoringDisciplines,
                    @Interests, @Preferences, @Location, @SchedulingAvailability, @IsParticipating, @Capacity);
            ELSE
                UPDATE dbo.MentorProfiles SET BusinessUnit = @BusinessUnit, PrimaryMajor = @PrimaryMajor,
                    ProfessionalBackground = @ProfessionalBackground, YearsOfExperience = @YearsOfExperience,
                    SkillsJson = @SkillsJson, MentoringGoals = @MentoringGoals,
                    MentoringDisciplines = @MentoringDisciplines, Interests = @Interests,
                    Preferences = @Preferences, Location = @Location, SchedulingAvailability = @SchedulingAvailability,
                    IsParticipating = @IsParticipating, Capacity = @Capacity
                WHERE MentorId = @MentorId AND InstitutionId = @InstitutionId;

            INSERT dbo.IdentityAudit (UserId, Action, Outcome)
            VALUES (@MentorId, 'MentorProfileSaved', 'Succeeded');

            """ + Projection + " AND MentorId = @MentorId", new
            {
                MentorId = mentorId, InstitutionId = institutionId,
                BusinessUnit = request.BusinessUnit.Trim(), PrimaryMajor = request.PrimaryMajor.Trim(),
                ProfessionalBackground = Clean(request.ProfessionalBackground), request.YearsOfExperience,
                SkillsJson = JsonSerializer.Serialize(SkillVocabulary.Normalize(request.Skills), JsonSerializerOptions.Web),
                MentoringGoals = Clean(request.MentoringGoals), MentoringDisciplines = request.MentoringDisciplines.Trim(),
                Interests = Clean(request.Interests), Preferences = Clean(request.Preferences),
                Location = Clean(request.Location), SchedulingAvailability = Clean(request.SchedulingAvailability),
                request.IsParticipating, request.Capacity
            }, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return (row.ToProfile(), null, null);
    }

    private static string Clean(string? value) => value?.Trim() ?? "";

    private static SkillTerm[] ReadSkills(string json) =>
        JsonSerializer.Deserialize<SkillTerm[]>(json, JsonSerializerOptions.Web)!;

    private sealed record CurrentRow(int Count, string? Change);

    private sealed record ProfileRow(Guid MentorId, string BusinessUnit, string PrimaryMajor,
        string ProfessionalBackground, int? YearsOfExperience, string SkillsJson, string MentoringGoals,
        string MentoringDisciplines, string Interests, string Preferences, string Location,
        string SchedulingAvailability, bool IsParticipating, int Capacity, int CurrentMenteeCount,
        string Status, int AvailableSlots, bool IsEligible)
    {
        public MentorProfile ToProfile() => new(MentorId, BusinessUnit, PrimaryMajor, ProfessionalBackground,
            YearsOfExperience, ReadSkills(SkillsJson),
            MentoringGoals, MentoringDisciplines, Interests, Preferences, Location, SchedulingAvailability,
            IsParticipating, Capacity, CurrentMenteeCount, Status, AvailableSlots, IsEligible);
    }

    private sealed record AvailableRow(Guid MentorId, string BusinessUnit, string PrimaryMajor,
        string ProfessionalBackground, int? YearsOfExperience, string SkillsJson, string MentoringGoals,
        string MentoringDisciplines, string Interests, int AvailableSlots);
}
