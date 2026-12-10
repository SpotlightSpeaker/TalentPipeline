namespace TalentPipeline.Identity;

public static class PilotRoles
{
    public const string Student = nameof(Student);
    public const string Mentor = nameof(Mentor);
    public const string IbmProgramAdministrator = nameof(IbmProgramAdministrator);
    public const string UniversityAdministrator = nameof(UniversityAdministrator);

    public static IReadOnlyList<PilotRole> All { get; } =
    [
        new(Student, "student", "Student (Mentee)"),
        new(Mentor, "mentor", "Mentor"),
        new(IbmProgramAdministrator, "ibm-program-administrator", "IBM Program Administrator"),
        new(UniversityAdministrator, "university-administrator", "University Administrator")
    ];
}

public sealed record PilotRole(string Name, string Route, string Title);
