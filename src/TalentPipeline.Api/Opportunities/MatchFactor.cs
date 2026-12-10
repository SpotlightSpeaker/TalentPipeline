using TalentPipeline.MenteeProfiles;
using TalentPipeline.Profiles;

namespace TalentPipeline.Opportunities;

/// <summary>A professional fact in the approved mentee profile, cited as evidence for a qualification.</summary>
public sealed record MatchFactorEvidence(string Section, string Term);

/// <param name="Outcome">matched, partial, missing, or unverified.</param>
/// <param name="Weight">2 for a required qualification, 1 for a preferred one.</param>
/// <param name="Credit">The points earned: the weight, half of it, or zero.</param>
public sealed record MatchFactorQualification(string Label, string Priority, int Weight, string Outcome, double Credit,
    MatchFactorEvidence[] Evidence, string? Suggestion);

/// <summary>
/// Bob Match Factor for one posting, calculated in application code from the approved professional profile and the
/// posting's confirmed qualifications.
/// </summary>
/// <param name="Status">available or unavailable.</param>
/// <param name="UnavailableReason">ProfileNotApproved, InsufficientEvidence, or NoScorableQualifications.</param>
/// <param name="PostingVersion">The posting version the score was calculated from.</param>
/// <param name="ProfileApprovedAt">When the profile the score was calculated from was approved.</param>
public sealed record MatchFactor(Guid OpportunityId, string Status, string? UnavailableReason, string? Message,
    int? Percentage, double? EarnedPoints, double? PossiblePoints, MatchFactorQualification[] Qualifications,
    string FormulaVersion, long PostingVersion, DateTimeOffset? ProfileApprovedAt);

internal static class MatchFactorScoring
{
    public const string FormulaVersion = "match-factor-v1";

    private sealed record Fact(string Section, string Term, string[] Skills, bool Professional);

    public static MatchFactor Score(OpportunityPosting posting, ApprovedMenteeProfile? profile)
    {
        var facts = profile is null ? [] : Facts(profile.Evidence);
        var qualifications = posting.Qualifications.Where(q => q.IsConfirmed).ToArray();

        if (profile is null)
            return Unavailable("ProfileNotApproved",
                "Approve your professional profile so Bob can calculate a Match Factor.");
        if (!facts.Any(fact => fact.Professional))
            return Unavailable("InsufficientEvidence",
                "Your approved profile needs skills, experience, background, or education before Bob can calculate a Match Factor.");
        if (!qualifications.Any(q => SkillVocabulary.IsKnown(q.Label)))
            return Unavailable("NoScorableQualifications",
                "This posting has no confirmed qualifications from the shared skill vocabulary to score against.");

        var scored = qualifications.Select(q => Assess(q, facts)).ToArray();
        var earned = scored.Sum(q => q.Credit);
        var possible = scored.Sum(q => q.Weight);
        return new(posting.Id, "available", null, null,
            (int)Math.Round(100 * earned / possible, MidpointRounding.AwayFromZero), earned, possible, scored,
            FormulaVersion, posting.Version, profile.ApprovedAt);

        MatchFactor Unavailable(string reason, string message) => new(posting.Id, "unavailable", reason, message,
            null, null, null, [], FormulaVersion, posting.Version, profile?.ApprovedAt);
    }

    private static MatchFactorQualification Assess(OpportunityQualification qualification, Fact[] facts)
    {
        var weight = qualification.Priority == "required" ? 2 : 1;
        var label = qualification.Label;
        var professional = facts.Where(fact => fact.Professional).ToArray();

        var direct = professional.Where(fact => fact.Skills.Contains(label, StringComparer.OrdinalIgnoreCase)).ToArray();
        if (direct.Length != 0)
            return Result("matched", weight, direct, null);

        var related = professional
            .Where(fact => fact.Skills.Any(skill => SkillVocabulary.AreRelated(skill, label))).ToArray();
        if (related.Length != 0)
            return Result("partial", weight / 2.0, related,
                $"Your profile shows {Join(related)}, which is related to {label}. If you have used {label} itself, add that experience to your profile.");

        var aspirational = facts.Where(fact => !fact.Professional
            && fact.Skills.Contains(label, StringComparer.OrdinalIgnoreCase)).ToArray();
        if (aspirational.Length != 0)
            return Result("unverified", 0, aspirational,
                $"{label} appears in your profile only as {Join(aspirational)}. Add a skill, project, role, or course that shows it.");

        if (!SkillVocabulary.IsKnown(label))
            return Result("unverified", 0, [],
                $"Bob cannot verify {label} because it is outside the shared skill vocabulary. Check the posting for how it is assessed.");

        return Result("missing", 0, [],
            $"Your approved profile shows no evidence of {label}. If you have it, add the skill, project, role, or course that shows it; otherwise consider building it.");

        MatchFactorQualification Result(string outcome, double credit, Fact[] evidence, string? suggestion) => new(
            label, qualification.Priority, weight, outcome, credit,
            evidence.Select(fact => new MatchFactorEvidence(fact.Section, fact.Term)).ToArray(), suggestion);
    }

    private static string Join(Fact[] facts) =>
        string.Join(", ", facts.Select(fact => $"{fact.Term} ({SectionName(fact.Section)})"));

    private static string SectionName(string section) => section switch
    {
        "careerGoals" => "a career goal",
        "interests" => "an interest",
        "professionalBackground" => "background",
        _ => section
    };

    // Only the professional evidence in the approved profile is read. Identity and contact details live outside it.
    private static Fact[] Facts(MenteeProfessionalEvidence evidence) =>
    [
        .. Section("skills", evidence.Skills, true),
        .. Section("experience", evidence.Experience, true),
        .. Section("professionalBackground", evidence.ProfessionalBackground, true),
        .. Section("education", evidence.Education, true),
        .. Section("careerGoals", evidence.CareerGoals, false),
        .. Section("interests", evidence.Interests, false)
    ];

    private static IEnumerable<Fact> Section(string section, string[] terms, bool professional) => terms
        .Select(term => new Fact(section, term,
            SkillVocabulary.FindMentions(term).Append(term).Select(SkillVocabulary.Canonical)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            professional));
}
