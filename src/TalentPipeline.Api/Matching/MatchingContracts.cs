namespace TalentPipeline.Matching;

public sealed record MatchRequestReceipt(Guid RequestId, DateTimeOffset RequestedAt);

// Status is the mentee's match status: UnMatched, Matched1, or InActive.
// AssignedMentorName is the display name of the mentee's current mentor when matched, otherwise null.
public sealed record MenteeMatchRequest(bool CanRequest, MatchRequestReceipt? Request, string Status,
    string? AssignedMentorName = null);

public sealed record MatchRequestSummary(Guid RequestId, Guid MenteeProfileId, string MenteeName,
    DateTimeOffset RequestedAt, Guid? LatestRankingId, string MenteeStatus);

// Decision is the administrator's latest decision on the request, if any.
public sealed record MentorRankingReview(MatchRequestSummary Request, MentorRankingSnapshot? Ranking, bool IsStale,
    MatchDecision? Decision);

// Selecting a candidate whose score is below LowScoreThreshold requires a recorded reason.
public sealed record MentorRankingSnapshot(Guid RankingId, string FormulaVersion, MatchingWeights Weights,
    DateTimeOffset CreatedAt, RankedMentor[] Candidates, decimal LowScoreThreshold);

public sealed record RankedMentor(Guid MentorId, string MentorName, int Rank, decimal Score, MentorFactorScore[] Factors);

public sealed record MentorFactorScore(string Factor, decimal Score, string Explanation);

public sealed record MatchingWeights(int SkillsAlignment, int CareerAndMentoringGoals, int ProfessionalBackground,
    int Experience, int Interests);

// Outcome is Assigned or LeftUnmatched. Mentor fields are set only for an assignment.
public sealed record MatchDecision(Guid DecisionId, string Outcome, Guid RankingId, string FormulaVersion,
    Guid? MentorId, string? MentorName, decimal? Score, string? Reason, DateTimeOffset DecidedAt);

public sealed record MentorAssignmentRequest(Guid RankingId, Guid MentorId, string? Reason);

public sealed record LeaveUnmatchedRequest(Guid RankingId, string? Reason);
