using System.Data;
using System.Text.Json;
using Dapper;
using TalentPipeline.Identity;
using TalentPipeline.Infrastructure;
using TalentPipeline.Matching;
using TalentPipeline.MenteeProfiles;
using TalentPipeline.Notifications;

namespace TalentPipeline.Offboarding;

internal static class ReassignmentPolicy
{
    // Pilot target: a reassignment case should close within seven days of opening.
    public static readonly TimeSpan Target = TimeSpan.FromDays(7);

    public static DateTimeOffset DueAt(DateTimeOffset openedAt) => openedAt + Target;

    public static bool IsOverdue(DateTimeOffset openedAt, DateTimeOffset? closedAt, DateTimeOffset now) =>
        closedAt is null && now >= DueAt(openedAt);
}

internal sealed class ReassignmentStore(SqlConnectionFactory connections, InAppNotificationStore notifications,
    TimeProvider time)
{
    // Staff who can be copied on a transfer notice.
    private static readonly string[] StaffRoles = [PilotRoles.IbmProgramAdministrator, PilotRoles.UniversityAdministrator];

    // A case with its previous assignment, the mentee, and the departing mentor.
    private const string Cases = """
        SELECT reassignment.Id AS CaseId, reassignment.AssignmentId, assignment.MenteeProfileId,
            menteeProfile.UserId AS MenteeId, mentee.UserName AS MenteeName, assignment.MentorId AS DepartingMentorId,
            mentor.UserName AS DepartingMentorName, reassignment.OpenedAt, reassignment.ClosedAt,
            reassignment.LatestRankingId, reassignment.HandoverGoals, reassignment.HandoverNextActions,
            reassignment.HandoverNotes, reassignment.PrivateNotes, reassignment.HandoverApprovedAt,
            menteeProfile.ApprovedEvidence, request.Id AS RequestId, reassignment.ReplacementAssignmentId,
            replacement.MentorId AS ReplacementMentorId, replacementMentor.UserName AS ReplacementMentorName
        FROM dbo.ReassignmentCases reassignment
        JOIN dbo.MentorAssignments assignment ON assignment.Id = reassignment.AssignmentId
        JOIN dbo.MenteeProfiles menteeProfile ON menteeProfile.Id = assignment.MenteeProfileId
        JOIN dbo.PilotUsers mentee ON mentee.Id = menteeProfile.UserId
        JOIN dbo.PilotUsers mentor ON mentor.Id = assignment.MentorId
        LEFT JOIN dbo.MatchRequests request ON request.MenteeProfileId = assignment.MenteeProfileId
        LEFT JOIN dbo.MentorAssignments replacement ON replacement.Id = reassignment.ReplacementAssignmentId
        LEFT JOIN dbo.PilotUsers replacementMentor ON replacementMentor.Id = replacement.MentorId
        WHERE reassignment.InstitutionId = @InstitutionId
        """;

    public async Task<OpenReassignmentCase[]> ListOpenAsync(Guid institutionId, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<OpenRow>(new CommandDefinition("""
            SELECT reassignment.Id AS CaseId, reassignment.AssignmentId, mentee.UserName AS MenteeName,
                mentor.UserName AS DepartingMentorName, reassignment.OpenedAt,
                (SELECT COUNT(*) FROM dbo.ReassignmentRecommendationRequests declined
                    WHERE declined.CaseId = reassignment.Id) AS RecommendationRequests
            FROM dbo.ReassignmentCases reassignment
            JOIN dbo.MentorAssignments assignment ON assignment.Id = reassignment.AssignmentId
            JOIN dbo.MenteeProfiles menteeProfile ON menteeProfile.Id = assignment.MenteeProfileId
            JOIN dbo.PilotUsers mentee ON mentee.Id = menteeProfile.UserId
            JOIN dbo.PilotUsers mentor ON mentor.Id = assignment.MentorId
            WHERE reassignment.InstitutionId = @InstitutionId AND reassignment.ClosedAt IS NULL
            ORDER BY reassignment.OpenedAt, reassignment.Id;
            """, new { institutionId }, cancellationToken: cancellationToken));
        var now = time.GetUtcNow();
        return rows.Select(row => new OpenReassignmentCase(row.CaseId, row.AssignmentId, row.MenteeName,
            row.DepartingMentorName, row.OpenedAt, ReassignmentPolicy.DueAt(row.OpenedAt),
            ReassignmentPolicy.IsOverdue(row.OpenedAt, null, now), row.RecommendationRequests)).ToArray();
    }

    public async Task<ReassignmentCaseDetail?> ReadAsync(Guid caseId, Guid institutionId,
        CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var detail = await ReadDetailAsync(transaction, caseId, institutionId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return detail;
    }

    // Ranks replacements in the context of the case with the current scoring version. The previous assignment stays
    // current. Mentors the mentee asked to replace stay in the ranking for the administrator, who makes the final
    // selection; the mentee's own view skips them.
    public async Task<OffboardingOutcome<ReassignmentCaseDetail>> RankAsync(Guid caseId, Guid institutionId,
        Guid administratorId, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var current = await LockCaseAsync(transaction, caseId, institutionId, cancellationToken);
        if (current is null)
            return new(OffboardingResult.NotFound);
        if (current.ClosedAt is not null)
            return new(OffboardingResult.Conflict, Message: "This reassignment case is closed.");
        if (current.RequestId is not { } requestId)
            return new(OffboardingResult.Conflict, Message: "The mentee has no match request to rank.");

        var declined = (await DeclinedAsync(transaction, caseId, cancellationToken)).Select(row => row.MentorId).ToArray();
        var ranking = await MatchingStore.RankForCaseAsync(transaction, requestId, current.MenteeProfileId, institutionId,
            caseId, declined, cancellationToken);
        if (ranking is null)
            return new(OffboardingResult.Conflict, Message: "The mentee no longer has an approved profile to rank.");
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.ReassignmentCases SET LatestRankingId = @RankingId WHERE Id = @CaseId;
            INSERT dbo.IdentityAudit (UserId, Action, Outcome) VALUES (@AdministratorId, 'ReplacementsRanked', 'Succeeded');
            """, new { ranking.RankingId, caseId, administratorId }, transaction, cancellationToken: cancellationToken));
        var detail = await ReadDetailAsync(transaction, caseId, institutionId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(OffboardingResult.Saved, detail);
    }

    // Saves the handover draft and private notes. Approval needs goals, agreed next actions, and handover notes, and
    // any edit withdraws an earlier approval unless the administrator approves again.
    public async Task<OffboardingOutcome<ReassignmentCaseDetail>> SaveHandoverAsync(Guid caseId, Guid institutionId,
        Guid administratorId, HandoverDraft draft, CancellationToken cancellationToken)
    {
        static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        var (goals, nextActions, notes, privateNotes) =
            (Clean(draft.Goals), Clean(draft.AgreedNextActions), Clean(draft.Notes), Clean(draft.PrivateNotes));
        if (draft.Approve && (goals is null || nextActions is null || notes is null))
            return new(OffboardingResult.Invalid,
                Message: "Add goals, agreed next actions, and handover notes before approving the handover.");

        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var current = await LockCaseAsync(transaction, caseId, institutionId, cancellationToken);
        if (current is null)
            return new(OffboardingResult.NotFound);
        if (current.ClosedAt is not null)
            return new(OffboardingResult.Conflict, Message: "This reassignment case is closed.");
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.ReassignmentCases SET HandoverGoals = @Goals, HandoverNextActions = @NextActions,
                HandoverNotes = @Notes, PrivateNotes = @PrivateNotes,
                HandoverApprovedAt = CASE WHEN @Approve = 1 THEN @Now END,
                HandoverApprovedBy = CASE WHEN @Approve = 1 THEN @AdministratorId END
            WHERE Id = @CaseId;
            INSERT dbo.IdentityAudit (UserId, Action, Outcome)
            VALUES (@AdministratorId, CASE WHEN @Approve = 1 THEN 'HandoverApproved' ELSE 'HandoverSaved' END, 'Succeeded');
            """, new
            {
                goals, nextActions, notes, privateNotes, draft.Approve, now = time.GetUtcNow(), administratorId, caseId
            }, transaction, cancellationToken: cancellationToken));
        var detail = await ReadDetailAsync(transaction, caseId, institutionId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(OffboardingResult.Saved, detail);
    }

    // In one transaction: ends the previous assignment and frees its slot, creates the replacement assignment with
    // the assignment rule shared with initial matching, closes the case, and records the transfer notices. Any
    // refusal or failure rolls everything back, so the previous assignment stays current.
    public async Task<OffboardingOutcome<ReassignmentCaseDetail>> TransferAsync(Guid caseId, Guid institutionId,
        Guid administratorId, TransferRequest transfer, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Lock the request and mentee profile first, in the same order as initial assignment.
        var requestId = await connection.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
            SELECT request.Id
            FROM dbo.ReassignmentCases reassignment
            JOIN dbo.MentorAssignments assignment ON assignment.Id = reassignment.AssignmentId
            JOIN dbo.MatchRequests request WITH (UPDLOCK, HOLDLOCK) ON request.MenteeProfileId = assignment.MenteeProfileId
            JOIN dbo.MenteeProfiles profile WITH (UPDLOCK, HOLDLOCK) ON profile.Id = assignment.MenteeProfileId
            WHERE reassignment.Id = @CaseId AND reassignment.InstitutionId = @InstitutionId;
            """, new { caseId, institutionId }, transaction, cancellationToken: cancellationToken));
        var current = await LockCaseAsync(transaction, caseId, institutionId, cancellationToken);
        if (current is null || requestId is null)
            return new(OffboardingResult.NotFound);
        if (current.ClosedAt is not null)
            return new(OffboardingResult.Conflict, Message: "This reassignment case is closed.");
        if (current.HandoverApprovedAt is null)
            return new(OffboardingResult.Conflict, Message: "Approve the handover before completing the transfer.");
        if (current.LatestRankingId != transfer.RankingId)
            return new(OffboardingResult.Conflict,
                Message: "A newer ranking replaced this recommendation list. Refresh before deciding.");
        var copies = (transfer.CopyStaffIds ?? []).Distinct().ToArray();
        var staff = (await connection.QueryAsync<Guid>(new CommandDefinition("""
            SELECT Id FROM dbo.PilotUsers WHERE InstitutionId = @InstitutionId AND Role IN @StaffRoles;
            """, new { institutionId, StaffRoles }, transaction, cancellationToken: cancellationToken))).ToHashSet();
        if (!copies.All(staff.Contains))
            return new(OffboardingResult.Invalid, Message: "Copy only IBM Program or University Administrators.");

        var now = time.GetUtcNow();
        // The slot is freed only when this transfer ends the assignment; otherwise nothing changes.
        var ended = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.MentorAssignments SET EndedAt = @Now, EndedBy = @AdministratorId, EndReason = 'Transferred'
            WHERE Id = @AssignmentId AND EndedAt IS NULL;
            """, new { now, administratorId, current.AssignmentId }, transaction, cancellationToken: cancellationToken));
        if (ended != 1)
            return new(OffboardingResult.Conflict, Message: "This assignment has already ended. Refresh the case.");
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.MentorProfiles SET CurrentMenteeCount = CurrentMenteeCount - 1 WHERE MentorId = @DepartingMentorId;
            """, new { current.DepartingMentorId }, transaction, cancellationToken: cancellationToken));
        var (refusal, replacementId) = await MatchingStore.CreateAssignmentAsync(transaction, requestId.Value,
            institutionId, administratorId, current.MenteeProfileId,
            new MentorAssignmentRequest(transfer.RankingId, transfer.MentorId, transfer.Reason), cancellationToken);
        if (refusal is not null)
            return refusal.Result == DecisionResult.Invalid
                ? new(OffboardingResult.Invalid, Message: refusal.Message)
                : new(OffboardingResult.Conflict, Message: refusal.Message);

        var replacementName = await connection.ExecuteScalarAsync<string>(new CommandDefinition(
            "SELECT UserName FROM dbo.PilotUsers WHERE Id = @MentorId;", new { transfer.MentorId }, transaction,
            cancellationToken: cancellationToken));
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.ReassignmentCases SET ClosedAt = @Now, ClosedBy = @AdministratorId,
                ReplacementAssignmentId = @ReplacementId
            WHERE Id = @CaseId;
            INSERT dbo.IdentityAudit (UserId, Action, Outcome) VALUES (@AdministratorId, 'MenteeTransferred', 'Succeeded');
            """, new { now, administratorId, replacementId, caseId }, transaction, cancellationToken: cancellationToken));

        // Notices name the people involved but never the departing mentor's reason or the private notes.
        Notice[] notices =
        [
            new(current.MenteeId, "Your mentorship has moved to a new mentor",
                $"{current.MenteeName}, your mentorship has moved from {current.DepartingMentorName} to {replacementName}. "
                + "Your goals and agreed next actions were shared with your new mentor."),
            new(current.DepartingMentorId, "Your mentee has moved to a new mentor",
                $"{current.MenteeName} has moved to a new mentor. Thank you for mentoring them."),
            new(transfer.MentorId, "You have a new mentee",
                $"{current.MenteeName} is now your mentee after a transfer from another mentor. "
                + "Read their handover on your mentor profile."),
            .. copies.Select(staffId => new Notice(staffId, "Copy: mentee moved to a new mentor",
                $"{current.MenteeName} moved from {current.DepartingMentorName} to {replacementName}."))
        ];
        foreach (var notice in notices)
        {
            await notifications.AddAsync(connection, transaction, [notice.RecipientId], caseId, "MenteeTransferred",
                notice.Message, now, cancellationToken);
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT dbo.ReassignmentNoticeDeliveries (Id, CaseId, RecipientId, Subject, Body, CreatedAt)
                VALUES (NEWID(), @CaseId, @RecipientId, @Subject, @Message, @Now);
                """, new { caseId, notice.RecipientId, notice.Subject, notice.Message, now }, transaction,
                cancellationToken: cancellationToken));
        }

        var detail = await ReadDetailAsync(transaction, caseId, institutionId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(OffboardingResult.Saved, detail);
    }

    // Handovers for the mentor's current assignments that came from a transfer.
    public async Task<MenteeHandover[]> ListHandoversAsync(Guid mentorId, Guid institutionId,
        CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        return (await connection.QueryAsync<MenteeHandover>(new CommandDefinition("""
            SELECT assignment.Id AS AssignmentId, mentee.UserName AS MenteeName, assignment.StartedAt,
                reassignment.HandoverGoals AS Goals, reassignment.HandoverNextActions AS AgreedNextActions,
                reassignment.HandoverNotes AS Notes
            FROM dbo.ReassignmentCases reassignment
            JOIN dbo.MentorAssignments assignment ON assignment.Id = reassignment.ReplacementAssignmentId
            JOIN dbo.MenteeProfiles menteeProfile ON menteeProfile.Id = assignment.MenteeProfileId
            JOIN dbo.PilotUsers mentee ON mentee.Id = menteeProfile.UserId
            WHERE assignment.MentorId = @MentorId AND assignment.EndedAt IS NULL
                AND reassignment.InstitutionId = @InstitutionId
            ORDER BY assignment.StartedAt DESC, assignment.Id;
            """, new { mentorId, institutionId }, cancellationToken: cancellationToken))).ToArray();
    }

    private sealed record Notice(Guid RecipientId, string Subject, string Message);

    // The mentee sees the best-ranked replacement in the case's latest ranking that they have not asked to replace.
    public async Task<MenteeReassignment> ReadForMenteeAsync(Guid userId, Guid institutionId,
        CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var view = await ReadMenteeViewAsync(transaction, userId, institutionId, false, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return view.View;
    }

    // Records that the mentee asked for a different recommendation than the one shown, with an optional concern for
    // the administrator, and returns the next recommendation. The mentee is not shown that mentor again, but the
    // administrator still sees them, flagged, and may choose them.
    public async Task<OffboardingOutcome<MenteeReassignment>> RequestDifferentAsync(Guid userId, Guid institutionId,
        DifferentRecommendationRequest request, CancellationToken cancellationToken)
    {
        var concern = string.IsNullOrWhiteSpace(request.Concern) ? null : request.Concern.Trim();
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var (view, caseId, menteeName) = await ReadMenteeViewAsync(transaction, userId, institutionId, true,
            cancellationToken);
        if (caseId is null)
            return new(OffboardingResult.NotFound);
        if (view.Recommendation?.MentorId != request.MentorId)
            return new(OffboardingResult.Conflict, Message: "Your recommendation changed. Refresh to see the current one.");

        var now = time.GetUtcNow();
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT dbo.ReassignmentRecommendationRequests (Id, CaseId, MentorId, Concern, RequestedAt)
            VALUES (NEWID(), @CaseId, @MentorId, @Concern, @Now);
            INSERT dbo.IdentityAudit (UserId, Action, Outcome)
            VALUES (@UserId, 'ReplacementRecommendationDeclined', 'Succeeded');
            """, new { caseId, request.MentorId, concern, now, userId }, transaction,
            cancellationToken: cancellationToken));
        var administrators = await connection.QueryAsync<Guid>(new CommandDefinition("""
            SELECT Id FROM dbo.PilotUsers WHERE InstitutionId = @InstitutionId AND Role = @Role;
            """, new { institutionId, Role = PilotRoles.IbmProgramAdministrator }, transaction,
            cancellationToken: cancellationToken));
        await notifications.AddAsync(connection, transaction, administrators, caseId.Value,
            "ReplacementRecommendationDeclined",
            $"{menteeName} asked for a different replacement recommendation. Review the reassignment case.", now,
            cancellationToken);
        var next = await ReadMenteeViewAsync(transaction, userId, institutionId, false, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(OffboardingResult.Saved, next.View);
    }

    private static async Task<(MenteeReassignment View, Guid? CaseId, string? MenteeName)> ReadMenteeViewAsync(
        IDbTransaction transaction, Guid userId, Guid institutionId, bool lockCase, CancellationToken cancellationToken)
    {
        var connection = transaction.Connection!;
        var hint = lockCase ? " WITH (UPDLOCK, HOLDLOCK)" : "";
        var open = await connection.QuerySingleOrDefaultAsync<MenteeCaseRow>(new CommandDefinition($"""
            SELECT reassignment.Id AS CaseId, reassignment.OpenedAt, reassignment.LatestRankingId, mentee.UserName AS MenteeName
            FROM dbo.ReassignmentCases reassignment{hint}
            JOIN dbo.MentorAssignments assignment ON assignment.Id = reassignment.AssignmentId
            JOIN dbo.MenteeProfiles menteeProfile ON menteeProfile.Id = assignment.MenteeProfileId
            JOIN dbo.PilotUsers mentee ON mentee.Id = menteeProfile.UserId
            WHERE menteeProfile.UserId = @UserId AND reassignment.InstitutionId = @InstitutionId
                AND reassignment.ClosedAt IS NULL;
            """, new { userId, institutionId }, transaction, cancellationToken: cancellationToken));
        if (open is null)
            return (new(false, null, null), null, null);
        var recommendation = await connection.QueryFirstOrDefaultAsync<RecommendedReplacement>(new CommandDefinition("""
            SELECT TOP (1) candidate.MentorId, mentor.UserName AS MentorName
            FROM dbo.MentorRankingCandidates candidate
            JOIN dbo.PilotUsers mentor ON mentor.Id = candidate.MentorId
            WHERE candidate.RankingId = @LatestRankingId AND NOT EXISTS (
                SELECT 1 FROM dbo.ReassignmentRecommendationRequests declined
                WHERE declined.CaseId = @CaseId AND declined.MentorId = candidate.MentorId)
            ORDER BY candidate.Rank;
            """, new { open.LatestRankingId, open.CaseId }, transaction, cancellationToken: cancellationToken));
        return (new(true, open.OpenedAt, recommendation), open.CaseId, open.MenteeName);
    }

    private static async Task<CaseRow?> LockCaseAsync(IDbTransaction transaction, Guid caseId, Guid institutionId,
        CancellationToken cancellationToken) =>
        await transaction.Connection!.QuerySingleOrDefaultAsync<CaseRow>(new CommandDefinition(
            Cases.Replace("FROM dbo.ReassignmentCases reassignment",
                "FROM dbo.ReassignmentCases reassignment WITH (UPDLOCK, HOLDLOCK)")
            + " AND reassignment.Id = @CaseId;", new { caseId, institutionId }, transaction,
            cancellationToken: cancellationToken));

    private static async Task<RecommendationRequest[]> DeclinedAsync(IDbTransaction transaction, Guid caseId,
        CancellationToken cancellationToken) =>
        (await transaction.Connection!.QueryAsync<RecommendationRequest>(new CommandDefinition("""
            SELECT declined.MentorId, mentor.UserName AS MentorName, declined.Concern, declined.RequestedAt
            FROM dbo.ReassignmentRecommendationRequests declined
            JOIN dbo.PilotUsers mentor ON mentor.Id = declined.MentorId
            WHERE declined.CaseId = @CaseId
            ORDER BY declined.RequestedAt, declined.Id;
            """, new { caseId }, transaction, cancellationToken: cancellationToken))).ToArray();

    private async Task<ReassignmentCaseDetail?> ReadDetailAsync(IDbTransaction transaction, Guid caseId,
        Guid institutionId, CancellationToken cancellationToken)
    {
        var connection = transaction.Connection!;
        var row = await connection.QuerySingleOrDefaultAsync<CaseRow>(new CommandDefinition(
            Cases + " AND reassignment.Id = @CaseId;", new { caseId, institutionId }, transaction,
            cancellationToken: cancellationToken));
        if (row is null)
            return null;
        var ranking = await MatchingStore.ReadSnapshotAsync(transaction, row.LatestRankingId, cancellationToken);
        var declined = await DeclinedAsync(transaction, caseId, cancellationToken);
        var staff = (await connection.QueryAsync<StaffRecipient>(new CommandDefinition("""
            SELECT Id AS UserId, UserName, Role FROM dbo.PilotUsers
            WHERE InstitutionId = @InstitutionId AND Role IN @StaffRoles
            ORDER BY Role, UserName, Id;
            """, new { institutionId, StaffRoles }, transaction, cancellationToken: cancellationToken))).ToArray();
        var transferredAt = row.ReplacementAssignmentId is null ? (DateTimeOffset?)null : row.ClosedAt;
        return new(row.CaseId, row.AssignmentId, row.MenteeProfileId, row.MenteeName, row.DepartingMentorId,
            row.DepartingMentorName, row.OpenedAt, ReassignmentPolicy.DueAt(row.OpenedAt),
            ReassignmentPolicy.IsOverdue(row.OpenedAt, row.ClosedAt, time.GetUtcNow()), row.ClosedAt, ranking, declined,
            new(row.HandoverGoals ?? DefaultGoals(row.ApprovedEvidence), row.HandoverNextActions, row.HandoverNotes,
                row.PrivateNotes, row.HandoverApprovedAt), staff,
            row.ReplacementAssignmentId is { } replacementId
                ? new(replacementId, row.ReplacementMentorId!.Value, row.ReplacementMentorName!, transferredAt!.Value)
                : null);
    }

    private static string DefaultGoals(string? approvedEvidence) => approvedEvidence is null
        ? ""
        : string.Join('\n', JsonSerializer.Deserialize<MenteeProfessionalEvidence>(approvedEvidence,
            JsonSerializerOptions.Web)!.CareerGoals);

    private sealed record MenteeCaseRow(Guid CaseId, DateTimeOffset OpenedAt, Guid? LatestRankingId, string MenteeName);

    private sealed record OpenRow(Guid CaseId, Guid AssignmentId, string MenteeName, string DepartingMentorName,
        DateTimeOffset OpenedAt, int RecommendationRequests);

    private sealed record CaseRow(Guid CaseId, Guid AssignmentId, Guid MenteeProfileId, Guid MenteeId, string MenteeName,
        Guid DepartingMentorId, string DepartingMentorName, DateTimeOffset OpenedAt, DateTimeOffset? ClosedAt,
        Guid? LatestRankingId, string? HandoverGoals, string? HandoverNextActions, string? HandoverNotes,
        string? PrivateNotes, DateTimeOffset? HandoverApprovedAt, string? ApprovedEvidence, Guid? RequestId,
        Guid? ReplacementAssignmentId, Guid? ReplacementMentorId, string? ReplacementMentorName);
}
