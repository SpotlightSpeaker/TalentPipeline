using System.Text.RegularExpressions;

namespace TalentPipeline.Profiles;

internal static partial class MentorProfileValidation
{
    internal static Dictionary<string, string[]> Validate(MentorProfileRequest request)
    {
        var fields = new (string Name, string? Value)[]
        {
            (nameof(request.BusinessUnit), request.BusinessUnit),
            (nameof(request.PrimaryMajor), request.PrimaryMajor),
            (nameof(request.ProfessionalBackground), request.ProfessionalBackground),
            (nameof(request.MentoringGoals), request.MentoringGoals),
            (nameof(request.MentoringDisciplines), request.MentoringDisciplines),
            (nameof(request.Interests), request.Interests),
            (nameof(request.Preferences), request.Preferences),
            (nameof(request.Location), request.Location),
            (nameof(request.SchedulingAvailability), request.SchedulingAvailability)
        };
        var errors = new Dictionary<string, string[]>();
        foreach (var (name, value) in fields)
        {
            if (ContainsContactDetails(value))
                errors[name] = ["Remove email addresses, phone numbers, and street addresses from this field."];
        }

        if (request.Skills.Any(skill => skill?.Trim().Length > 100))
            errors[nameof(request.Skills)] = ["Enter each skill using at most 100 characters."];
        else if (request.Skills.Any(ContainsContactDetails))
            errors[nameof(request.Skills)] = ["Remove contact details from your skills."];
        return errors;
    }

    private static bool ContainsContactDetails(string? text) =>
        !string.IsNullOrWhiteSpace(text) && ContactPattern().IsMatch(text);

    [GeneratedRegex(
        @"[^\s@<>]+@[^\s@<>]+\.[^\s@<>]+|(?:^|[^\p{L}\p{N}])(?:\+?1[ .-]?)?(?:\([0-9]{3}\)[ .-]?|[0-9]{3}[ .-]?)\d{3}[ .-]?\d{4}\b|\b\d{1,6}[ \t]+(?:[\p{L}.'-]+[ \t]+){1,5}(?:street|st|avenue|ave|road|rd|drive|dr|lane|ln|boulevard|blvd|court|ct|way|place|pl|terrace|ter)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex ContactPattern();
}
