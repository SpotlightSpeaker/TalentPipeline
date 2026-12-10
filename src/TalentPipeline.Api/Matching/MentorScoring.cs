using System.Text.RegularExpressions;
using TalentPipeline.MenteeProfiles;
using TalentPipeline.Profiles;

namespace TalentPipeline.Matching;

internal sealed record MentorScoringEvidence(string BusinessUnit, string PrimaryMajor, string ProfessionalBackground,
    int? YearsOfExperience, string[] Skills, string MentoringGoals, string MentoringDisciplines, string Interests);

internal static partial class MentorScoring
{
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "about", "and", "are", "for", "from", "has", "have", "help", "in", "into", "of", "on", "or", "the",
        "their", "to", "want", "with"
    };

    // The denominator is the mentee's distinct approved terms. Only whole words count in text factors.
    public static (decimal Score, MentorFactorScore[] Factors) Score(MenteeProfessionalEvidence mentee,
        MentorScoringEvidence mentor, MatchingWeights weights)
    {
        var skills = Overlap("skillsAlignment", "skills", SkillLabels(mentee.Skills), SkillLabels(mentor.Skills));
        var goals = Overlap("careerAndMentoringGoals", "career and mentoring goals", Terms(mentee.CareerGoals),
            Terms([mentor.MentoringGoals, mentor.MentoringDisciplines]));
        var background = Overlap("professionalBackground", "professional background",
            Terms([.. mentee.ProfessionalBackground, .. mentee.Education]),
            Terms([mentor.ProfessionalBackground, mentor.PrimaryMajor, mentor.BusinessUnit]));
        var experience = Experience(mentee.YearsExperience, mentor.YearsOfExperience);
        var interests = Overlap("interests", "interests", Terms(mentee.Interests), Terms([mentor.Interests]));
        var overall = (skills.Score * weights.SkillsAlignment + goals.Score * weights.CareerAndMentoringGoals
            + background.Score * weights.ProfessionalBackground + experience.Score * weights.Experience
            + interests.Score * weights.Interests) / 100m;
        return (Round(overall), [skills, goals, background, experience, interests]);
    }

    private static string[] SkillLabels(IEnumerable<string> labels) =>
        SkillVocabulary.Normalize(labels).Select(term => term.Label).ToArray();

    private static string[] Terms(IEnumerable<string> values) => values
        .SelectMany(value => Word().Matches(value.ToLowerInvariant()).Select(match => match.Value))
        .Where(term => term.Length > 1 && !StopWords.Contains(term))
        .Distinct(StringComparer.Ordinal).ToArray();

    private static MentorFactorScore Overlap(string factor, string evidence, string[] mentee, string[] mentor)
    {
        if (mentee.Length == 0 || mentor.Length == 0)
            return new(factor, 0, MissingEvidence(mentee.Length > 0, mentor.Length > 0, evidence));

        var shared = mentee.Intersect(mentor, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        if (shared.Length == 0)
            return new(factor, 0, "The profiles have evidence for this factor but share no terms.");

        // Limit the examples displayed while still scoring against all terms.
        return new(factor, Round(100m * shared.Length / mentee.Length),
            $"Mentor evidence covers {shared.Length} of {mentee.Length} mentee terms. Shared evidence includes {string.Join(", ", shared.Take(5))}.");
    }

    // A mentor earns full experience credit with a documented lead of ExperienceLead years over the mentee,
    // and proportional credit below that: score = 100 * min(mentorYears, menteeYears + 5) / (menteeYears + 5).
    // Zero documented mentee years is evidence (an early-career mentee), so a mentor with 0 years scores 0 and one
    // with 5 or more scores 100. Missing years in either approved profile is missing evidence and scores 0.
    private const int ExperienceLead = 5;

    private static MentorFactorScore Experience(int? menteeYears, int? mentorYears)
    {
        const string factor = "experience";
        if (menteeYears is not { } mentee || mentorYears is not { } mentor)
            return new(factor, 0, MissingEvidence(menteeYears.HasValue, mentorYears.HasValue, "documented years of experience"));

        var target = mentee + ExperienceLead;
        var score = Round(100m * Math.Min(mentor, target) / target);
        return new(factor, score, $"The mentor documents {mentor} years of experience; full credit needs {target} " +
            $"(the mentee's {mentee} plus a {ExperienceLead}-year lead).");
    }

    private static string MissingEvidence(bool hasMenteeEvidence, bool hasMentorEvidence, string evidence)
    {
        if (!hasMenteeEvidence && !hasMentorEvidence)
            return $"Missing {evidence} in both profiles.";
        return $"Missing {evidence} in the {(hasMenteeEvidence ? "mentor" : "approved mentee")} profile.";
    }

    private static decimal Round(decimal score) => Math.Round(score, 2, MidpointRounding.AwayFromZero);

    [GeneratedRegex(@"[\p{L}\p{N}]+(?:[+#]+)?", RegexOptions.NonBacktracking)]
    private static partial Regex Word();
}
