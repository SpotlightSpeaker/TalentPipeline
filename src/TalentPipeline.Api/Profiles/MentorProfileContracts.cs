using System.ComponentModel.DataAnnotations;

namespace TalentPipeline.Profiles;

public sealed record MentorProfileRequest(
    [property: Required, StringLength(160)] string BusinessUnit,
    [property: Required, StringLength(160)] string PrimaryMajor,
    [property: StringLength(2000)] string? ProfessionalBackground,
    [property: Range(0, 60)] int? YearsOfExperience,
    [property: Required, MaxLength(50)] string[] Skills,
    [property: StringLength(2000)] string? MentoringGoals,
    [property: Required, StringLength(500)] string MentoringDisciplines,
    [property: StringLength(2000)] string? Interests,
    [property: StringLength(2000)] string? Preferences,
    [property: StringLength(160)] string? Location,
    [property: StringLength(500)] string? SchedulingAvailability,
    [property: Range(1, 2)] int Capacity,
    [property: Required] bool? IsParticipating);

public sealed record MentorProfile(Guid MentorId, string BusinessUnit, string PrimaryMajor,
    string ProfessionalBackground, int? YearsOfExperience, SkillTerm[] Skills, string MentoringGoals,
    string MentoringDisciplines, string Interests, string Preferences, string Location,
    string SchedulingAvailability, bool IsParticipating, int Capacity, int CurrentMenteeCount,
    string Status, int AvailableSlots, bool IsEligible);

public sealed record AvailableMentorProfile(Guid MentorId, string BusinessUnit, string PrimaryMajor,
    string ProfessionalBackground, int? YearsOfExperience, SkillTerm[] Skills, string MentoringGoals,
    string MentoringDisciplines, string Interests, int AvailableSlots);
