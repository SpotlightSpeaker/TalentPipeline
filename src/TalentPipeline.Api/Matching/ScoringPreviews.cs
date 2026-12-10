using TalentPipeline.MenteeProfiles;

namespace TalentPipeline.Matching;

// Fixed synthetic profiles for previewing draft weights. No participant data is read: each mentor is strong in
// different factors, so changing the weights visibly changes the order.
internal static class ScoringPreviews
{
    private const string MenteeSummary = "Synthetic mentee: 1 year of experience as a data analyst with a statistics "
        + "degree, skills in Python, SQL, machine learning and AWS, aiming for data engineering, interested in "
        + "robotics and sustainability.";

    private static readonly MenteeProfessionalEvidence Mentee = new()
    {
        Skills = ["Python", "SQL", "Machine learning", "AWS"],
        CareerGoals = ["Data engineering"],
        ProfessionalBackground = ["Data analyst"],
        Education = ["Statistics"],
        Interests = ["Robotics", "Sustainability"],
        YearsExperience = 1
    };

    // The fixed IDs give equal scores the same stable tie-break that live rankings use.
    private static readonly (Guid Id, string Name, MentorScoringEvidence Evidence)[] Mentors =
    [
        (new("00000000-0000-0000-0000-00000000000a"), "Synthetic mentor A (skills specialist)",
            new("Infrastructure", "Physics", "Platform engineer", 2, ["Python", "SQL", "Machine learning", "AWS"],
                "Software careers", "Backend", "Chess")),
        (new("00000000-0000-0000-0000-00000000000b"), "Synthetic mentor B (background specialist)",
            new("Consulting", "Statistics", "Data analyst", 10, ["Java"], "Leadership", "Coaching", "Chess")),
        (new("00000000-0000-0000-0000-00000000000c"), "Synthetic mentor C (shared interests)",
            new("Retail", "Design", "Marketing", 6, ["Python"], "Leadership", "Coaching",
                "Robotics and sustainability"))
    ];

    public static ScoringPreview Preview(ScoringVersion published, MatchingWeights draft)
    {
        var publishedRanks = Rank(published.Weights).ToDictionary(entry => entry.Id);
        var candidates = Rank(draft).Select(entry => new ScoringPreviewCandidate(entry.Name, entry.Rank, entry.Score,
            publishedRanks[entry.Id].Rank, publishedRanks[entry.Id].Score, entry.Factors)).ToArray();
        return new(published.Version, published.Weights, draft, MenteeSummary, candidates);
    }

    private static (Guid Id, string Name, int Rank, decimal Score, MentorFactorScore[] Factors)[] Rank(
        MatchingWeights weights) => Mentors
        .Select(mentor => (mentor, result: MentorScoring.Score(Mentee, mentor.Evidence, weights)))
        .OrderByDescending(entry => entry.result.Score).ThenBy(entry => entry.mentor.Id)
        .Select((entry, index) => (entry.mentor.Id, entry.mentor.Name, Rank: index + 1, entry.result.Score,
            entry.result.Factors))
        .ToArray();
}
