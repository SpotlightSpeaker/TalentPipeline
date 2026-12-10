namespace TalentPipeline.Matching;

public sealed record ScoringVersion(string Version, MatchingWeights Weights, DateTimeOffset PublishedAt);

public sealed record ScoringPreview(string PublishedVersion, MatchingWeights PublishedWeights,
    MatchingWeights DraftWeights, string MenteeSummary, ScoringPreviewCandidate[] Candidates);

public sealed record ScoringPreviewCandidate(string MentorName, int DraftRank, decimal DraftScore, int PublishedRank,
    decimal PublishedScore, MentorFactorScore[] Factors);
