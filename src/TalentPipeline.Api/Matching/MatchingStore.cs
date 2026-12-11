using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using TalentPipeline.Infrastructure;
using TalentPipeline.MenteeProfiles;
using TalentPipeline.Notifications;
using TalentPipeline.Profiles;

namespace TalentPipeline.Matching;

internal enum DecisionResult { NotFound, Saved, Invalid, Conflict }

internal sealed record DecisionOutcome(DecisionResult Result, string? Field = null, string? Message = null)
{
    public static DecisionOutcome NotFound { get; } = new(DecisionResult.NotFound);
    public static DecisionOutcome Saved { get; } = new(DecisionResult.Saved);
    public static DecisionOutcome Invalid(string field, string message) => new(DecisionResult.Invalid, field, message);
    public static DecisionOutcome Conflict(string message) => new(DecisionResult.Conflict, null, message);
}

internal static class MentorAssignmentRules
{
    // Pilot policy: a candidate scoring below half of the maximum is low-scoring and needs a recorded reason.
    public const decimal LowScoreThreshold = 50m;
    public const int ReasonMaxLength = 1000;

    public static bool RequiresReason(decimal score) => score < LowScoreThreshold;
}

internal sealed class MatchingStore(SqlConnectionFactory connections, InAppNotificationStore notifications,
    TimeProvider clock)
{
    private const string Unmatched = "UnMatched";

    private const string Requests = """
        SELECT request.Id AS RequestId, request.MenteeProfileId, mentee.UserName AS MenteeName,
            request.RequestedAt, request.LatestRankingId, profile.MatchStatus AS MenteeStatus
        FROM dbo.MatchRequests request
        JOIN dbo.MenteeProfiles profile ON profile.Id = request.MenteeProfileId
        JOIN dbo.PilotUsers mentee ON mentee.Id = profile.UserId
        WHERE request.InstitutionId = @InstitutionId
          AND profile.InstitutionId = @InstitutionId AND mentee.InstitutionId = @InstitutionId
        """;

    // The single definition of a mentee who may be matched, applied to the aliased dbo.MenteeProfiles row:
    // an approved profile and no current mentor.
    private const string EligibleMentee = "profile.ApprovedUploadId IS NOT NULL AND profile.MatchStatus = 'UnMatched'";

    public async Task<MenteeMatchRequest> ReadRequestAsync(Guid userId, Guid institutionId,
        CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var row = await connection.QuerySingleOrDefaultAsync<StudentRequestRow>(new CommandDefinition($"""
            SELECT CAST(CASE WHEN {EligibleMentee} AND request.Id IS NULL
                THEN 1 ELSE 0 END AS bit) AS CanRequest, request.Id AS RequestId, request.RequestedAt,
                profile.MatchStatus AS Status,
                mentor.UserName AS AssignedMentorName
            FROM dbo.MenteeProfiles profile
            LEFT JOIN dbo.MatchRequests request ON request.MenteeProfileId = profile.Id
                AND request.InstitutionId = profile.InstitutionId
            LEFT JOIN dbo.MentorAssignments assignment ON assignment.MenteeProfileId = profile.Id
                AND assignment.EndedAt IS NULL
            LEFT JOIN dbo.PilotUsers mentor ON mentor.Id = assignment.MentorId
            WHERE profile.UserId = @UserId AND profile.InstitutionId = @InstitutionId;
            """, new { userId, institutionId }, cancellationToken: cancellationToken));
        return new(row?.CanRequest ?? false, row?.RequestId is { } requestId
            ? new(requestId, row.RequestedAt!.Value) : null, row?.Status ?? Unmatched, row?.AssignedMentorName);
    }

    public async Task<MatchRequestReceipt?> CreateRequestAsync(Guid userId, Guid institutionId,
        CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var receipt = await connection.QuerySingleOrDefaultAsync<MatchRequestReceipt>(new CommandDefinition($"""
            DECLARE @ProfileId uniqueidentifier;
            SELECT @ProfileId = profile.Id
            FROM dbo.MenteeProfiles profile WITH (UPDLOCK, HOLDLOCK)
            WHERE profile.UserId = @UserId AND profile.InstitutionId = @InstitutionId AND {EligibleMentee};

            IF @ProfileId IS NULL RETURN;
            IF NOT EXISTS (SELECT 1 FROM dbo.MatchRequests WHERE MenteeProfileId = @ProfileId)
            BEGIN
                INSERT dbo.MatchRequests (Id, MenteeProfileId, InstitutionId)
                VALUES (NEWID(), @ProfileId, @InstitutionId);
                INSERT dbo.IdentityAudit (UserId, Action, Outcome) VALUES (@UserId, 'MentorMatchRequested', 'Succeeded');
            END;

            SELECT Id AS RequestId, RequestedAt FROM dbo.MatchRequests
            WHERE MenteeProfileId = @ProfileId AND InstitutionId = @InstitutionId;
            """, new { userId, institutionId }, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return receipt;
    }

    public async Task<MatchRequestSummary[]> ListRequestsAsync(Guid institutionId, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<MatchRequestSummary>(new CommandDefinition(Requests
            + " ORDER BY request.RequestedAt, request.Id;", new { institutionId }, cancellationToken: cancellationToken));
        return rows.ToArray();
    }

    public async Task<MentorRankingReview?> ReadRankingAsync(Guid requestId, Guid institutionId,
        CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var request = await connection.QuerySingleOrDefaultAsync<MatchRequestSummary>(new CommandDefinition(
            Requests + " AND request.Id = @RequestId;", new { requestId, institutionId }, transaction,
            cancellationToken: cancellationToken));
        if (request is null)
            return null;
        var decision = await ReadDecisionAsync(transaction, requestId, cancellationToken);
        if (request.LatestRankingId is not { } rankingId)
            return new(request, null, false, decision);

        using var rows = await connection.QueryMultipleAsync(new CommandDefinition("""
            SELECT Id AS RankingId, FormulaVersion, WeightsJson, FreshnessHash, CreatedAt
            FROM dbo.MentorRankings WHERE Id = @RankingId;

            SELECT candidate.MentorId, mentor.UserName AS MentorName, candidate.Rank, candidate.Score, candidate.FactorsJson
            FROM dbo.MentorRankingCandidates candidate
            JOIN dbo.PilotUsers mentor ON mentor.Id = candidate.MentorId
            WHERE candidate.RankingId = @RankingId
            ORDER BY candidate.Rank;
            """, new { rankingId }, transaction, cancellationToken: cancellationToken));
        var ranking = await rows.ReadSingleAsync<RankingRow>();
        var candidates = (await rows.ReadAsync<CandidateRow>()).Select(row => row.ToCandidate()).ToArray();
        var currentHash = await ReadFreshnessHashAsync(transaction, request.MenteeProfileId, institutionId, cancellationToken);
        // A ranking scored with an earlier published version keeps its scores but no longer reflects current policy.
        var currentVersion = await ScoringVersionStore.ReadCurrentAsync(transaction, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        // A matched mentee's list is closed, so later capacity or policy changes do not make it stale.
        var isStale = request.MenteeStatus == Unmatched
            && (currentHash is null || !ranking.FreshnessHash.AsSpan().SequenceEqual(currentHash)
                || ranking.FormulaVersion != currentVersion.Version);
        return new(request, new(ranking.RankingId, ranking.FormulaVersion, ReadJson<MatchingWeights>(ranking.WeightsJson),
            ranking.CreatedAt, candidates, MentorAssignmentRules.LowScoreThreshold), isStale, decision);
    }

    // Returns RequestFound = false for an unknown request, or a Refusal when the mentee already has a current mentor
    // or no longer has approved evidence to rank.
    public async Task<(bool RequestFound, MentorRankingReview? Review, string? Refusal)> RankAsync(Guid requestId, Guid institutionId, Guid administratorId,
        CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var locked = await connection.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
            SELECT Id FROM dbo.MatchRequests WITH (UPDLOCK)
            WHERE Id = @RequestId AND InstitutionId = @InstitutionId;
            """, new { requestId, institutionId }, transaction, cancellationToken: cancellationToken));
        if (locked is null)
            return (false, null, null);
        var request = await connection.QuerySingleAsync<MatchRequestSummary>(new CommandDefinition(
            Requests + " AND request.Id = @RequestId;", new { requestId, institutionId }, transaction,
            cancellationToken: cancellationToken));
        if (request.MenteeStatus != Unmatched)
            return (true, null, "This mentee already has a current mentor.");
        var inputs = await ReadInputsAsync(transaction, request.MenteeProfileId, institutionId, cancellationToken);
        if (inputs is null)
            return (true, null, "The mentee no longer has an approved profile to rank.");

        var ranking = await StoreRankingAsync(transaction, requestId, inputs, null, cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.MatchRequests SET LatestRankingId = @RankingId WHERE Id = @RequestId;
            INSERT dbo.IdentityAudit (UserId, Action, Outcome)
            VALUES (@AdministratorId, 'MentorRecommendationsRanked', 'Succeeded');
            """, new { ranking.RankingId, requestId, administratorId }, transaction, cancellationToken: cancellationToken));
        var decision = await ReadDecisionAsync(transaction, requestId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (true, new(request with { LatestRankingId = ranking.RankingId }, ranking, false, decision), null);
    }

    // Ranks replacements for a reassignment case with the same versioned formula as initial matching. The ranking is
    // stored under the mentee's request and the case; mentors the mentee asked not to receive are left out.
    // Returns null when the mentee no longer has an approved profile to rank.
    // Mentors the mentee asked to replace stay in the case ranking, so the administrator can still choose them, but
    // they do not use up the three places: the ranking keeps going until it holds three other mentors.
    internal static async Task<MentorRankingSnapshot?> RankForCaseAsync(IDbTransaction transaction, Guid requestId,
        Guid menteeProfileId, Guid institutionId, Guid caseId, IReadOnlyCollection<Guid> menteeDeclinedMentorIds,
        CancellationToken cancellationToken)
    {
        var inputs = await ReadInputsAsync(transaction, menteeProfileId, institutionId, cancellationToken);
        if (inputs is null)
            return null;
        return await StoreRankingAsync(transaction, requestId, inputs, caseId, cancellationToken, menteeDeclinedMentorIds);
    }

    // Scores every eligible mentor in the inputs with the current published version, keeps the top three ordered by
    // score and then stable mentor ID (plus any mentors in extraMentorIds that score above the third), and stores them.
    private static async Task<MentorRankingSnapshot> StoreRankingAsync(IDbTransaction transaction, Guid requestId,
        RankingInputs inputs, Guid? caseId, CancellationToken cancellationToken,
        IReadOnlyCollection<Guid>? extraMentorIds = null)
    {
        var connection = transaction.Connection!;
        var mentee = ReadJson<MenteeProfessionalEvidence>(inputs.Mentee.ApprovedEvidence);
        var (version, weights, _) = await ScoringVersionStore.ReadCurrentAsync(transaction, cancellationToken);
        var counted = 0;
        var candidates = inputs.Mentors.Select(mentor => (mentor, result: MentorScoring.Score(mentee, mentor.Evidence, weights)))
            .OrderByDescending(candidate => candidate.result.Score).ThenBy(candidate => candidate.mentor.MentorId)
            .TakeWhile(candidate => counted < 3 && (extraMentorIds?.Contains(candidate.mentor.MentorId) == true || ++counted > 0))
            .Select((candidate, index) => new RankedMentor(candidate.mentor.MentorId, candidate.mentor.MentorName,
                index + 1, candidate.result.Score, candidate.result.Factors)).ToArray();
        var rankingId = Guid.NewGuid();
        var createdAt = await connection.ExecuteScalarAsync<DateTimeOffset>(new CommandDefinition("""
            INSERT dbo.MentorRankings (Id, RequestId, FormulaVersion, WeightsJson, FreshnessHash, ReassignmentCaseId)
            OUTPUT inserted.CreatedAt
            VALUES (@RankingId, @RequestId, @Version, @WeightsJson, @FreshnessHash, @CaseId);
            """, new
            {
                rankingId, requestId, version, WeightsJson = WriteJson(weights), FreshnessHash = CalculateFreshnessHash(inputs),
                caseId
            }, transaction, cancellationToken: cancellationToken));
        foreach (var candidate in candidates)
        {
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT dbo.MentorRankingCandidates (RankingId, MentorId, Rank, Score, FactorsJson)
                VALUES (@RankingId, @MentorId, @Rank, @Score, @FactorsJson);
                """, new { rankingId, candidate.MentorId, candidate.Rank, candidate.Score,
                    FactorsJson = WriteJson(candidate.Factors) }, transaction, cancellationToken: cancellationToken));
        }

        return new(rankingId, version, weights, createdAt, candidates, MentorAssignmentRules.LowScoreThreshold);
    }

    // Reads a stored ranking with its candidates, or null when there is none.
    internal static async Task<MentorRankingSnapshot?> ReadSnapshotAsync(IDbTransaction transaction, Guid? rankingId,
        CancellationToken cancellationToken)
    {
        if (rankingId is null)
            return null;
        using var rows = await transaction.Connection!.QueryMultipleAsync(new CommandDefinition("""
            SELECT Id AS RankingId, FormulaVersion, WeightsJson, FreshnessHash, CreatedAt
            FROM dbo.MentorRankings WHERE Id = @RankingId;

            SELECT candidate.MentorId, mentor.UserName AS MentorName, candidate.Rank, candidate.Score, candidate.FactorsJson
            FROM dbo.MentorRankingCandidates candidate
            JOIN dbo.PilotUsers mentor ON mentor.Id = candidate.MentorId
            WHERE candidate.RankingId = @RankingId
            ORDER BY candidate.Rank;
            """, new { rankingId }, transaction, cancellationToken: cancellationToken));
        var ranking = await rows.ReadSingleAsync<RankingRow>();
        var candidates = (await rows.ReadAsync<CandidateRow>()).Select(row => row.ToCandidate()).ToArray();
        return new(ranking.RankingId, ranking.FormulaVersion, ReadJson<MatchingWeights>(ranking.WeightsJson),
            ranking.CreatedAt, candidates, MentorAssignmentRules.LowScoreThreshold);
    }

    // Rechecks the mentee, the ranking, and the mentor's eligibility and capacity under update locks, then records the
    // decision, creates the assignment, and updates both statuses in one transaction. Locks are taken in the order
    // request, mentee profile, mentor profile so competing assignments queue rather than deadlock.
    public async Task<DecisionOutcome> AssignAsync(Guid requestId, Guid institutionId, Guid administratorId,
        MentorAssignmentRequest assignment, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var (request, refusal) = await LockOpenRequestAsync(transaction, requestId, institutionId, assignment.RankingId,
            cancellationToken);
        if (refusal is not null)
            return refusal;

        var (assignmentRefusal, _) = await CreateAssignmentAsync(transaction, requestId, institutionId, administratorId,
            request!.MenteeProfileId, assignment, cancellationToken);
        if (assignmentRefusal is not null)
            return assignmentRefusal;

        // Notify the mentee and mentor that they have been matched.
        var now = clock.GetUtcNow();
        var parties = await connection.QueryAsync<AssignmentParty>(new CommandDefinition("""
            SELECT menteeProfile.UserId AS MenteeId, mentee.UserName AS MenteeName,
                   mentor.UserName AS MentorName
            FROM dbo.MenteeProfiles menteeProfile
            JOIN dbo.PilotUsers mentee ON mentee.Id = menteeProfile.UserId
            JOIN dbo.PilotUsers mentor ON mentor.Id = @MentorId
            WHERE menteeProfile.Id = @MenteeProfileId;
            """, new { request.MenteeProfileId, assignment.MentorId }, transaction,
            cancellationToken: cancellationToken));
        if (parties.SingleOrDefault() is { } party)
        {
            await notifications.AddAsync(connection, transaction,
                [
                    new InAppNotice(party.MenteeId, requestId, "MentorAssigned",
                        $"A mentor has been assigned to you: {party.MentorName}."),
                    new InAppNotice(assignment.MentorId, requestId, "MenteeAssigned",
                        $"You have been matched with a new mentee: {party.MenteeName}.")
                ], now, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return DecisionOutcome.Saved;
    }

    private sealed record AssignmentParty(Guid MenteeId, string MenteeName, string MentorName);

    // The assignment rule shared by initial matching and reassignment. The caller holds update locks on the request and
    // the mentee profile and has confirmed the ranking is current. Rechecks that the mentor is on the ranking, that a
    // low score has a reason, and the mentor's participation and capacity under an update lock, then records the
    // decision, creates the current assignment, takes the mentor's slot, and marks the mentee Matched1.
    internal static async Task<(DecisionOutcome? Refusal, Guid AssignmentId)> CreateAssignmentAsync(
        IDbTransaction transaction, Guid requestId, Guid institutionId, Guid administratorId, Guid menteeProfileId,
        MentorAssignmentRequest assignment, CancellationToken cancellationToken)
    {
        var connection = transaction.Connection!;
        var score = await connection.ExecuteScalarAsync<decimal?>(new CommandDefinition("""
            SELECT Score FROM dbo.MentorRankingCandidates WHERE RankingId = @RankingId AND MentorId = @MentorId;
            """, new { assignment.RankingId, assignment.MentorId }, transaction, cancellationToken: cancellationToken));
        if (score is not { } candidateScore)
            return (DecisionOutcome.Invalid(nameof(assignment.MentorId),
                "Choose a mentor from the current recommendation list."), Guid.Empty);
        var reason = string.IsNullOrWhiteSpace(assignment.Reason) ? null : assignment.Reason.Trim();
        if (MentorAssignmentRules.RequiresReason(candidateScore) && reason is null)
            return (DecisionOutcome.Invalid(nameof(assignment.Reason),
                $"Record a reason for selecting a mentor who scored below {MentorAssignmentRules.LowScoreThreshold:0}."),
                Guid.Empty);
        if (reason?.Length > MentorAssignmentRules.ReasonMaxLength)
            return (DecisionOutcome.Invalid(nameof(assignment.Reason),
                $"Keep the reason to {MentorAssignmentRules.ReasonMaxLength} characters or fewer."), Guid.Empty);

        var mentorEligible = await connection.ExecuteScalarAsync<bool?>(new CommandDefinition("""
            SELECT profile.IsEligible
            FROM dbo.MentorProfiles profile WITH (UPDLOCK, HOLDLOCK)
            JOIN dbo.PilotUsers mentor ON mentor.Id = profile.MentorId
            WHERE profile.MentorId = @MentorId AND profile.InstitutionId = @InstitutionId
                AND mentor.InstitutionId = @InstitutionId AND mentor.Role = 'Mentor';
            """, new { assignment.MentorId, institutionId }, transaction, cancellationToken: cancellationToken));
        if (mentorEligible is not true)
            return (DecisionOutcome.Conflict(
                "This mentor is no longer participating or has no open slot. Rerank to see current availability."),
                Guid.Empty);

        var assignmentId = Guid.NewGuid();
        await connection.ExecuteAsync(new CommandDefinition("""
            DECLARE @DecisionId uniqueidentifier = NEWID();
            INSERT dbo.MatchDecisions (Id, RequestId, RankingId, Outcome, MentorId, Reason, DecidedBy)
            VALUES (@DecisionId, @RequestId, @RankingId, 'Assigned', @MentorId, @Reason, @AdministratorId);
            INSERT dbo.MentorAssignments (Id, DecisionId, InstitutionId, MenteeProfileId, MentorId)
            VALUES (@AssignmentId, @DecisionId, @InstitutionId, @MenteeProfileId, @MentorId);
            UPDATE dbo.MentorProfiles SET CurrentMenteeCount = CurrentMenteeCount + 1 WHERE MentorId = @MentorId;
            UPDATE dbo.MenteeProfiles SET MatchStatus = 'Matched1' WHERE Id = @MenteeProfileId;
            INSERT dbo.IdentityAudit (UserId, Action, Outcome) VALUES (@AdministratorId, 'MentorAssigned', 'Succeeded');
            """, new
            {
                requestId, assignment.RankingId, assignment.MentorId, reason, administratorId, institutionId,
                menteeProfileId, assignmentId
            }, transaction, cancellationToken: cancellationToken));
        return (null, assignmentId);
    }

    // Records that the administrator found the ranked candidates unsuitable. The mentee stays UnMatched and the
    // request stays open for a later ranking.
    public async Task<DecisionOutcome> LeaveUnmatchedAsync(Guid requestId, Guid institutionId, Guid administratorId,
        LeaveUnmatchedRequest decision, CancellationToken cancellationToken)
    {
        var reason = string.IsNullOrWhiteSpace(decision.Reason) ? null : decision.Reason.Trim();
        if (reason?.Length > MentorAssignmentRules.ReasonMaxLength)
            return DecisionOutcome.Invalid(nameof(decision.Reason),
                $"Keep the reason to {MentorAssignmentRules.ReasonMaxLength} characters or fewer.");

        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var (_, refusal) = await LockOpenRequestAsync(transaction, requestId, institutionId, decision.RankingId,
            cancellationToken);
        if (refusal is not null)
            return refusal;

        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT dbo.MatchDecisions (Id, RequestId, RankingId, Outcome, Reason, DecidedBy)
            VALUES (NEWID(), @RequestId, @RankingId, 'LeftUnmatched', @Reason, @AdministratorId);
            INSERT dbo.IdentityAudit (UserId, Action, Outcome) VALUES (@AdministratorId, 'MenteeLeftUnmatched', 'Succeeded');
            """, new { requestId, decision.RankingId, reason, administratorId }, transaction,
            cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return DecisionOutcome.Saved;
    }

    // Locks the request and its mentee profile and confirms the mentee is still unmatched and that the decision is
    // about the request's latest ranking.
    private static async Task<(MatchRequestSummary? Request, DecisionOutcome? Refusal)> LockOpenRequestAsync(
        IDbTransaction transaction, Guid requestId, Guid institutionId, Guid rankingId, CancellationToken cancellationToken)
    {
        var request = await transaction.Connection!.QuerySingleOrDefaultAsync<MatchRequestSummary>(new CommandDefinition(
            Requests.Replace("FROM dbo.MatchRequests request", "FROM dbo.MatchRequests request WITH (UPDLOCK, HOLDLOCK)")
                .Replace("JOIN dbo.MenteeProfiles profile", "JOIN dbo.MenteeProfiles profile WITH (UPDLOCK, HOLDLOCK)")
            + " AND request.Id = @RequestId;", new { requestId, institutionId }, transaction,
            cancellationToken: cancellationToken));
        if (request is null)
            return (null, DecisionOutcome.NotFound);
        if (request.MenteeStatus != Unmatched)
            return (request, DecisionOutcome.Conflict("This mentee already has a current mentor."));
        if (request.LatestRankingId != rankingId)
            return (request, DecisionOutcome.Conflict(
                "A newer ranking replaced this recommendation list. Refresh before deciding."));
        return (request, null);
    }

    private static async Task<MatchDecision?> ReadDecisionAsync(IDbTransaction transaction, Guid requestId,
        CancellationToken cancellationToken) =>
        await transaction.Connection!.QueryFirstOrDefaultAsync<MatchDecision>(new CommandDefinition("""
            SELECT TOP (1) decision.Id AS DecisionId, decision.Outcome, decision.RankingId, ranking.FormulaVersion,
                decision.MentorId, mentor.UserName AS MentorName, candidate.Score, decision.Reason, decision.DecidedAt
            FROM dbo.MatchDecisions decision
            JOIN dbo.MentorRankings ranking ON ranking.Id = decision.RankingId
            LEFT JOIN dbo.MentorRankingCandidates candidate
                ON candidate.RankingId = decision.RankingId AND candidate.MentorId = decision.MentorId
            LEFT JOIN dbo.PilotUsers mentor ON mentor.Id = decision.MentorId
            WHERE decision.RequestId = @RequestId
            ORDER BY decision.DecidedAt DESC, decision.Id;
            """, new { requestId }, transaction, cancellationToken: cancellationToken));

    internal static async Task<byte[]?> ReadFreshnessHashAsync(IDbTransaction transaction, Guid menteeProfileId,
        Guid institutionId, CancellationToken cancellationToken)
    {
        var inputs = await ReadInputsAsync(transaction, menteeProfileId, institutionId, cancellationToken);
        return inputs is null ? null : CalculateFreshnessHash(inputs);
    }

    private static async Task<RankingInputs?> ReadInputsAsync(IDbTransaction transaction, Guid menteeProfileId,
        Guid institutionId, CancellationToken cancellationToken)
    {
        using var rows = await transaction.Connection!.QueryMultipleAsync(new CommandDefinition("""
            SELECT ApprovedUploadId, ApprovedEvidence
            FROM dbo.MenteeProfiles
            WHERE Id = @MenteeProfileId AND InstitutionId = @InstitutionId AND ApprovedUploadId IS NOT NULL;

            SELECT profile.MentorId, mentor.UserName AS MentorName, profile.BusinessUnit, profile.PrimaryMajor,
                profile.ProfessionalBackground, profile.YearsOfExperience, profile.SkillsJson,
                profile.MentoringGoals, profile.MentoringDisciplines, profile.Interests, profile.Capacity,
                profile.CurrentMenteeCount
            FROM dbo.MentorProfiles profile
            JOIN dbo.PilotUsers mentor ON mentor.Id = profile.MentorId
            WHERE profile.InstitutionId = @InstitutionId AND mentor.InstitutionId = @InstitutionId
                AND mentor.Role = 'Mentor' AND profile.IsEligible = 1
            ORDER BY profile.MentorId;
            """, new { menteeProfileId, institutionId }, transaction, cancellationToken: cancellationToken));
        var mentee = await rows.ReadSingleOrDefaultAsync<MenteeEvidenceRow>();
        var mentors = (await rows.ReadAsync<MentorEvidenceRow>()).Select(row => row.ToMentor()).ToArray();
        return mentee is null ? null : new(mentee, mentors);
    }

    // Include the full eligible pool so a newly eligible mentor or a change below the top three invalidates the ranking.
    // Unapproved drafts, display names and non-scoring profile fields are excluded.
    private static byte[] CalculateFreshnessHash(RankingInputs inputs) =>
        SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            inputs.Mentee.ApprovedUploadId,
            Mentors = inputs.Mentors.Select(mentor => new
            {
                mentor.MentorId, mentor.Evidence, mentor.Capacity, mentor.CurrentMenteeCount
            })
        }, JsonSerializerOptions.Web));

    private static T ReadJson<T>(string json) => JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web)!;

    private static string WriteJson<T>(T value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);

    private sealed record StudentRequestRow(bool CanRequest, Guid? RequestId, DateTimeOffset? RequestedAt, string Status,
        string? AssignedMentorName);

    private sealed record RankingRow(Guid RankingId, string FormulaVersion, string WeightsJson, byte[] FreshnessHash,
        DateTimeOffset CreatedAt);

    private sealed record CandidateRow(Guid MentorId, string MentorName, int Rank, decimal Score, string FactorsJson)
    {
        public RankedMentor ToCandidate() => new(MentorId, MentorName, Rank, Score, ReadJson<MentorFactorScore[]>(FactorsJson));
    }

    private sealed record RankingInputs(MenteeEvidenceRow Mentee, MentorInput[] Mentors);

    private sealed record MenteeEvidenceRow(Guid ApprovedUploadId, string ApprovedEvidence);

    private sealed record MentorInput(Guid MentorId, string MentorName, MentorScoringEvidence Evidence, int Capacity,
        int CurrentMenteeCount);

    private sealed record MentorEvidenceRow(Guid MentorId, string MentorName, string BusinessUnit, string PrimaryMajor,
        string ProfessionalBackground, int? YearsOfExperience, string SkillsJson, string MentoringGoals,
        string MentoringDisciplines, string Interests, int Capacity, int CurrentMenteeCount)
    {
        public MentorInput ToMentor() => new(MentorId, MentorName, new(BusinessUnit, PrimaryMajor, ProfessionalBackground,
            YearsOfExperience, ReadJson<SkillTerm[]>(SkillsJson).Select(term => term.Label).ToArray(),
            MentoringGoals, MentoringDisciplines, Interests), Capacity, CurrentMenteeCount);
    }
}
