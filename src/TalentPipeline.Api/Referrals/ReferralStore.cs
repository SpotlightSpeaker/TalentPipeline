using System.Data.Common;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Options;
using TalentPipeline.Infrastructure;
using TalentPipeline.Notifications;
using TalentPipeline.Opportunities;

namespace TalentPipeline.Referrals;

/// <summary>
/// Referral requests from a mentee to their current mentor. Mentor access is checked on every read: a request is
/// shared only while it is open and its assignment is current.
/// </summary>
public sealed class ReferralStore(SqlConnectionFactory connections, TimeProvider clock, IReferralAttachmentStorage files,
    InAppNotificationStore notifications, OpportunityStore opportunities, IOptions<ReferralOptions> options)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private ReferralOptions Settings => options.Value;

    private const string RequestColumns = """
        r.Id, r.OpportunityId, r.MenteeId, o.Title AS OpportunityTitle, o.RequisitionId AS OpportunityRequisitionId,
        r.Status, r.Note, r.DeclineReason,
        r.MatchFactorJson, att.FileFormat, att.SizeBytes, att.UploadedAt, att.DeletedAt, att.DeletionReason,
        mentor.UserName AS MentorName, mentee.UserName AS MenteeName,
        CAST(CASE WHEN r.ClosedAt IS NULL AND a.EndedAt IS NULL THEN 1 ELSE 0 END AS bit) AS MentorHasAccess,
        r.CreatedAt, r.ClosedAt,
        (SELECT h.Event, h.Status, h.Message, h.OccurredAt FROM dbo.ReferralRequestHistory h
         WHERE h.RequestId = r.Id ORDER BY h.Id FOR JSON PATH) AS HistoryJson
        FROM dbo.ReferralRequests r
        JOIN dbo.Opportunities o ON o.Id = r.OpportunityId
        JOIN dbo.ReferralAttachments att ON att.RequestId = r.Id
        JOIN dbo.PilotUsers mentor ON mentor.Id = r.MentorId
        JOIN dbo.PilotUsers mentee ON mentee.Id = r.MenteeId
        JOIN dbo.MentorAssignments a ON a.Id = r.AssignmentId
        """;

    // Returns an application with an open referral to the status it had before the referral: applied once the
    // mentee confirmed submission, otherwise saved.
    private const string RevertApplication = """
        UPDATE dbo.OpportunityApplications
        SET Status = CASE WHEN AppliedAt IS NULL THEN 'saved' ELSE 'applied' END, UpdatedAt = @Now
        WHERE Id = @ApplicationId AND Status = 'referral_requested';
        IF @@ROWCOUNT = 1
            INSERT dbo.OpportunityApplicationHistory (ApplicationId, Status, OccurredAt)
            SELECT Id, Status, @Now FROM dbo.OpportunityApplications WHERE Id = @ApplicationId;
        """;

    public async Task<MenteeReferralOverview> ReadMenteeOverviewAsync(Guid institutionId, Guid menteeId,
        CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await CloseRequestsWithEndedAssignmentsAsync(connection, transaction, menteeId, cancellationToken);
        var mentor = await CurrentAssignmentAsync(connection, transaction, institutionId, menteeId, cancellationToken);
        var requests = await ReadRequestsAsync(connection, transaction,
            "r.MenteeId = @ParticipantId AND r.InstitutionId = @InstitutionId", institutionId, menteeId, null,
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(mentor is not null, mentor?.MentorName, Settings.MaxOpenRequests,
            requests.Count(r => r.ClosedAt is null), requests.Select(ToMenteeView).ToArray());
    }

    public async Task<MentorReferral[]> ReadInboxAsync(Guid institutionId, Guid mentorId, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var requests = await ReadRequestsAsync(connection, null,
            "r.MentorId = @ParticipantId AND r.InstitutionId = @InstitutionId AND a.EndedAt IS NULL", institutionId,
            mentorId, null, cancellationToken);
        var inbox = new List<MentorReferral>();
        foreach (var request in requests)
            inbox.Add(await ToMentorViewAsync(request, institutionId, cancellationToken));
        return inbox.ToArray();
    }

    internal async Task<(MenteeReferral? Request, string? MentorEmail, ReferralFailure? Failure)> CreateAsync(
        Guid institutionId, Guid menteeId, OpportunityPosting posting, string note, ReferralMatchFactorSummary matchFactor,
        string fileFormat, byte[] resume, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Serialize one mentee's requests so simultaneous sends cannot exceed the limits.
        await connection.ExecuteAsync(new CommandDefinition("""
            DECLARE @lockResult int;
            EXEC @lockResult = sys.sp_getapplock @Resource = @Resource, @LockMode = 'Exclusive',
                @LockOwner = 'Transaction', @LockTimeout = 10000;
            IF @lockResult < 0 THROW 51000, 'Unable to lock the mentee''s referral requests.', 1;
            """, new { Resource = "TalentPipeline.Referrals." + menteeId.ToString("N") }, transaction,
            cancellationToken: cancellationToken));
        await CloseRequestsWithEndedAssignmentsAsync(connection, transaction, menteeId, cancellationToken);

        var assignment = await CurrentAssignmentAsync(connection, transaction, institutionId, menteeId, cancellationToken);
        if (assignment is null)
            return (null, null, ReferralFailure.NoCurrentMentor);
        if (posting.Status != "open")
            return (null, null, ReferralFailure.OpportunityClosed);
        var applicationId = await connection.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
            SELECT Id FROM dbo.OpportunityApplications WITH (UPDLOCK, HOLDLOCK)
            WHERE MenteeId = @MenteeId AND OpportunityId = @OpportunityId AND InstitutionId = @InstitutionId;
            """, new { MenteeId = menteeId, OpportunityId = posting.Id, InstitutionId = institutionId }, transaction,
            cancellationToken: cancellationToken));
        if (applicationId is null)
            return (null, null, ReferralFailure.NotTracked);

        var openOpportunities = (await connection.QueryAsync<Guid>(new CommandDefinition("""
            SELECT OpportunityId FROM dbo.ReferralRequests WHERE MenteeId = @MenteeId AND ClosedAt IS NULL;
            """, new { MenteeId = menteeId }, transaction, cancellationToken: cancellationToken))).ToArray();
        if (openOpportunities.Contains(posting.Id))
            return (null, null, ReferralFailure.AlreadyOpen);
        if (openOpportunities.Length >= Settings.MaxOpenRequests)
            return (null, null, ReferralFailure.LimitReached);

        var requestId = Guid.NewGuid();
        var now = clock.GetUtcNow();
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT dbo.ReferralRequests (Id, InstitutionId, ApplicationId, OpportunityId, MenteeId, MentorId, AssignmentId,
                Status, Note, MatchFactorJson, CreatedAt)
            VALUES (@RequestId, @InstitutionId, @ApplicationId, @OpportunityId, @MenteeId, @MentorId, @AssignmentId,
                'pending', @Note, @MatchFactorJson, @Now);
            INSERT dbo.ReferralRequestHistory (RequestId, Event, Status, ActorId, Message, OccurredAt)
            VALUES (@RequestId, 'requested', 'pending', @MenteeId, NULL, @Now);
            INSERT dbo.ReferralAttachments (RequestId, FileFormat, SizeBytes, UploadedAt)
            VALUES (@RequestId, @FileFormat, @SizeBytes, @Now);
            UPDATE dbo.OpportunityApplications SET Status = 'referral_requested', UpdatedAt = @Now WHERE Id = @ApplicationId;
            INSERT dbo.OpportunityApplicationHistory (ApplicationId, Status, OccurredAt)
            VALUES (@ApplicationId, 'referral_requested', @Now);
            """, new
        {
            RequestId = requestId, InstitutionId = institutionId, ApplicationId = applicationId, OpportunityId = posting.Id,
            MenteeId = menteeId, assignment.MentorId, assignment.AssignmentId, Note = note,
            MatchFactorJson = JsonSerializer.Serialize(matchFactor, Json), Now = now, FileFormat = fileFormat,
            SizeBytes = resume.Length
        }, transaction, cancellationToken: cancellationToken));
        await files.StoreAsync(requestId, resume, transaction, cancellationToken);
        await notifications.AddAsync(connection, transaction, [assignment.MentorId], requestId, "ReferralRequested",
            $"{assignment.MenteeName} asked you for a referral. Open Referrals to review the request.", now,
            cancellationToken);

        var created = (await ReadRequestsAsync(connection, transaction, "r.Id = @RequestId", institutionId, menteeId,
            requestId, cancellationToken)).Single();
        await transaction.CommitAsync(cancellationToken);
        return (ToMenteeView(created), assignment.MentorEmail, null);
    }

    /// <summary>A mentor's decision on a request from a current mentee.</summary>
    internal async Task<(MentorReferral? Request, ReferralFailure? Failure)> DecideAsync(Guid institutionId, Guid mentorId,
        Guid requestId, MentorDecision decision, string? reason, string? message, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var request = await connection.QuerySingleOrDefaultAsync<LockedRequest>(new CommandDefinition("""
            SELECT r.Id, r.Status, r.MenteeId, r.MentorId, r.ApplicationId
            FROM dbo.ReferralRequests r WITH (UPDLOCK, HOLDLOCK)
            JOIN dbo.MentorAssignments a ON a.Id = r.AssignmentId
            WHERE r.Id = @RequestId AND r.MentorId = @MentorId AND r.InstitutionId = @InstitutionId AND a.EndedAt IS NULL;
            """, new { RequestId = requestId, MentorId = mentorId, InstitutionId = institutionId }, transaction,
            cancellationToken: cancellationToken));
        if (request is null)
            return (null, ReferralFailure.NotFound);

        var (allowed, status, notice) = decision switch
        {
            MentorDecision.Approve => (request.Status == "pending", "approved",
                "Your mentor approved your referral request and plans to refer you."),
            MentorDecision.RequestInformation => (request.Status is "pending" or "approved", "more_info_requested",
                "Your mentor asked for more information about your referral request."),
            MentorDecision.Decline => (ReferralRules.OpenStatuses.Contains(request.Status), "declined",
                "Your mentor declined your referral request."),
            _ => (request.Status is "pending" or "approved", "referral_submitted",
                "Your mentor recorded that they submitted your referral in IBM's referral system.")
        };
        if (!allowed)
            return (null, ReferralFailure.InvalidTransition);

        var closes = status is "declined" or "referral_submitted";
        var now = clock.GetUtcNow();
        // A submission recorded straight from pending implies the approval, so every stage of the referral funnel
        // is recorded and approvals never fall below submissions.
        if (status == "referral_submitted" && request.Status == "pending")
        {
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT dbo.ReferralRequestHistory (RequestId, Event, Status, ActorId, Message, OccurredAt)
                VALUES (@RequestId, 'approved', 'approved', @MentorId, NULL, @Now);
                """, new { RequestId = requestId, MentorId = mentorId, Now = now }, transaction,
                cancellationToken: cancellationToken));
            await OpportunityStore.RecordApplicationStepAsync(connection, transaction, request.ApplicationId,
                "referral_approved", now, cancellationToken);
        }

        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.ReferralRequests SET Status = @Status, RespondedAt = COALESCE(RespondedAt, @Now),
                DeclineReason = CASE WHEN @Status = 'declined' THEN @Reason ELSE DeclineReason END,
                SubmittedAt = CASE WHEN @Status = 'referral_submitted' THEN @Now ELSE SubmittedAt END,
                ClosedAt = CASE WHEN @Closes = 1 THEN @Now END
            WHERE Id = @RequestId;
            INSERT dbo.ReferralRequestHistory (RequestId, Event, Status, ActorId, Message, OccurredAt)
            VALUES (@RequestId, @Status, @Status, @MentorId, @Message, @Now);
            """, new
        {
            RequestId = requestId, Status = status, Now = now, Reason = reason, Closes = closes, MentorId = mentorId,
            Message = message
        }, transaction, cancellationToken: cancellationToken));
        if (status == "referral_submitted")
            await connection.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.OpportunityApplications SET Status = 'referral_received', UpdatedAt = @Now WHERE Id = @ApplicationId;
                INSERT dbo.OpportunityApplicationHistory (ApplicationId, Status, OccurredAt)
                VALUES (@ApplicationId, 'referral_received', @Now);
                """, new { request.ApplicationId, Now = now }, transaction, cancellationToken: cancellationToken));
        else if (status == "declined")
            await connection.ExecuteAsync(new CommandDefinition(RevertApplication,
                new { request.ApplicationId, Now = now }, transaction, cancellationToken: cancellationToken));
        else
            // The application keeps its referral_requested status; the mentor's decision joins its history.
            await OpportunityStore.RecordApplicationStepAsync(connection, transaction, request.ApplicationId,
                status == "approved" ? "referral_approved" : "referral_more_info_requested", now, cancellationToken);
        await notifications.AddAsync(connection, transaction, [request.MenteeId], requestId, "ReferralUpdated", notice, now,
            cancellationToken);

        var updated = (await ReadRequestsAsync(connection, transaction, "r.Id = @RequestId", institutionId, mentorId,
            requestId, cancellationToken)).Single();
        await transaction.CommitAsync(cancellationToken);
        return (await ToMentorViewAsync(updated, institutionId, cancellationToken), null);
    }

    /// <summary>The mentee answers the mentor's question, which returns the request to the mentor as pending.</summary>
    internal Task<(MenteeReferral? Request, ReferralFailure? Failure)> ReplyAsync(Guid institutionId, Guid menteeId,
        Guid requestId, string message, CancellationToken cancellationToken) =>
        ChangeAsMenteeAsync(institutionId, menteeId, requestId, "more_info_requested", "pending", "info_provided",
            message, "Your mentee answered your question about their referral request.", cancellationToken);

    internal Task<(MenteeReferral? Request, ReferralFailure? Failure)> WithdrawAsync(Guid institutionId, Guid menteeId,
        Guid requestId, CancellationToken cancellationToken) =>
        ChangeAsMenteeAsync(institutionId, menteeId, requestId, null, "withdrawn", "withdrawn", null,
            "Your mentee withdrew a referral request.", cancellationToken);

    private async Task<(MenteeReferral? Request, ReferralFailure? Failure)> ChangeAsMenteeAsync(Guid institutionId,
        Guid menteeId, Guid requestId, string? requiredStatus, string status, string eventName, string? message,
        string mentorNotice, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await CloseRequestsWithEndedAssignmentsAsync(connection, transaction, menteeId, cancellationToken);
        var request = await connection.QuerySingleOrDefaultAsync<LockedRequest>(new CommandDefinition("""
            SELECT r.Id, r.Status, r.MenteeId, r.MentorId, r.ApplicationId
            FROM dbo.ReferralRequests r WITH (UPDLOCK, HOLDLOCK)
            WHERE r.Id = @RequestId AND r.MenteeId = @MenteeId AND r.InstitutionId = @InstitutionId;
            """, new { RequestId = requestId, MenteeId = menteeId, InstitutionId = institutionId }, transaction,
            cancellationToken: cancellationToken));
        if (request is null)
            return (null, ReferralFailure.NotFound);
        if (requiredStatus is null ? !ReferralRules.OpenStatuses.Contains(request.Status) : request.Status != requiredStatus)
            return (null, ReferralFailure.InvalidTransition);

        var now = clock.GetUtcNow();
        var closes = status == "withdrawn";
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.ReferralRequests SET Status = @Status, ClosedAt = CASE WHEN @Closes = 1 THEN @Now END
            WHERE Id = @RequestId;
            INSERT dbo.ReferralRequestHistory (RequestId, Event, Status, ActorId, Message, OccurredAt)
            VALUES (@RequestId, @Event, @Status, @MenteeId, @Message, @Now);
            """, new
        {
            RequestId = requestId, Status = status, Now = now, Closes = closes, Event = eventName, MenteeId = menteeId,
            Message = message
        }, transaction, cancellationToken: cancellationToken));
        if (closes)
            await connection.ExecuteAsync(new CommandDefinition(RevertApplication,
                new { request.ApplicationId, Now = now }, transaction, cancellationToken: cancellationToken));
        await notifications.AddAsync(connection, transaction, [request.MentorId], requestId, "ReferralUpdated", mentorNotice,
            now, cancellationToken);

        var updated = (await ReadRequestsAsync(connection, transaction, "r.Id = @RequestId", institutionId, menteeId,
            requestId, cancellationToken)).Single();
        await transaction.CommitAsync(cancellationToken);
        return (ToMenteeView(updated), null);
    }

    /// <summary>
    /// Deletes the mentee's resume from a request. The request and its status history remain. Repeating the deletion
    /// succeeds without changing anything.
    /// </summary>
    public async Task<MenteeReferral?> DeleteAttachmentAsync(Guid institutionId, Guid menteeId, Guid requestId,
        CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var exists = await connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT CAST(COUNT(*) AS bit) FROM dbo.ReferralRequests WITH (UPDLOCK, HOLDLOCK)
            WHERE Id = @RequestId AND MenteeId = @MenteeId AND InstitutionId = @InstitutionId;
            """, new { RequestId = requestId, MenteeId = menteeId, InstitutionId = institutionId }, transaction,
            cancellationToken: cancellationToken));
        if (!exists)
            return null;
        await DeleteAttachmentsAsync(connection, transaction, [requestId], "mentee", menteeId, cancellationToken);
        var updated = (await ReadRequestsAsync(connection, transaction, "r.Id = @RequestId", institutionId, menteeId,
            requestId, cancellationToken)).Single();
        await transaction.CommitAsync(cancellationToken);
        return ToMenteeView(updated);
    }

    /// <summary>
    /// Reads the resume for the mentee who shared it, or for the mentor while the request is open and the assignment
    /// is current.
    /// </summary>
    public async Task<(byte[] Content, string Format)?> ReadAttachmentAsync(Guid institutionId, Guid participantId,
        Guid requestId, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var format = await connection.ExecuteScalarAsync<string?>(new CommandDefinition("""
            SELECT att.FileFormat
            FROM dbo.ReferralRequests r
            JOIN dbo.ReferralAttachments att ON att.RequestId = r.Id
            JOIN dbo.MentorAssignments a ON a.Id = r.AssignmentId
            WHERE r.Id = @RequestId AND r.InstitutionId = @InstitutionId AND att.DeletedAt IS NULL
              AND (r.MenteeId = @ParticipantId
                   OR (r.MentorId = @ParticipantId AND r.ClosedAt IS NULL AND a.EndedAt IS NULL));
            """, new { RequestId = requestId, InstitutionId = institutionId, ParticipantId = participantId }, transaction,
            cancellationToken: cancellationToken));
        var content = format is null ? null : await files.ReadAsync(requestId, transaction, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return content is null ? null : (content, format!);
    }

    /// <summary>
    /// Settles requests whose assignment ended and deletes attachments past retention. Each step only touches rows not
    /// yet settled, so a retry after a failure repeats nothing that already committed.
    /// </summary>
    public async Task<int> ApplyRetentionAsync(CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await CloseRequestsWithEndedAssignmentsAsync(connection, transaction, null, cancellationToken);
        var expired = (await connection.QueryAsync<Guid>(new CommandDefinition("""
            SELECT r.Id FROM dbo.ReferralRequests r
            JOIN dbo.ReferralAttachments att WITH (UPDLOCK, HOLDLOCK) ON att.RequestId = r.Id
            WHERE att.DeletedAt IS NULL AND r.ClosedAt IS NOT NULL AND r.ClosedAt <= @Cutoff;
            """, new { Cutoff = clock.GetUtcNow().AddDays(-Settings.AttachmentRetentionDays) }, transaction,
            cancellationToken: cancellationToken))).ToArray();
        await DeleteAttachmentsAsync(connection, transaction, expired, "retention", null, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return expired.Length;
    }

    private async Task DeleteAttachmentsAsync(DbConnection connection, DbTransaction transaction, Guid[] requestIds,
        string reason, Guid? actorId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        foreach (var requestId in requestIds)
        {
            var deleted = await connection.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.ReferralAttachments SET DeletedAt = @Now, DeletionReason = @Reason
                WHERE RequestId = @RequestId AND DeletedAt IS NULL;
                """, new { RequestId = requestId, Now = now, Reason = reason }, transaction,
                cancellationToken: cancellationToken));
            if (deleted == 0)
                continue;
            await files.DeleteAsync(requestId, transaction, cancellationToken);
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT dbo.ReferralRequestHistory (RequestId, Event, Status, ActorId, Message, OccurredAt)
                SELECT Id, 'attachment_deleted', Status, @ActorId, @Reason, @Now FROM dbo.ReferralRequests WHERE Id = @RequestId;
                """, new { RequestId = requestId, ActorId = actorId, Reason = reason, Now = now }, transaction,
                cancellationToken: cancellationToken));
        }
    }

    /// <summary>
    /// Closes open requests whose assignment has ended, as of the end of the assignment, so the departing mentor
    /// loses access and the mentee can send a new request to a replacement mentor.
    /// </summary>
    private static Task<int> CloseRequestsWithEndedAssignmentsAsync(DbConnection connection, DbTransaction transaction,
        Guid? menteeId, CancellationToken cancellationToken) =>
        connection.ExecuteAsync(new CommandDefinition("""
            DECLARE @Closed TABLE (Id uniqueidentifier, ApplicationId uniqueidentifier, ClosedAt datetimeoffset);
            UPDATE r SET Status = 'expired', ClosedAt = a.EndedAt
            OUTPUT inserted.Id, inserted.ApplicationId, inserted.ClosedAt INTO @Closed
            FROM dbo.ReferralRequests r
            JOIN dbo.MentorAssignments a ON a.Id = r.AssignmentId
            WHERE r.ClosedAt IS NULL AND a.EndedAt IS NOT NULL AND (@MenteeId IS NULL OR r.MenteeId = @MenteeId);

            INSERT dbo.ReferralRequestHistory (RequestId, Event, Status, ActorId, Message, OccurredAt)
            SELECT Id, 'mentor_access_ended', 'expired', NULL, NULL, ClosedAt FROM @Closed;

            DECLARE @Reverted TABLE (Id uniqueidentifier, Status varchar(30), OccurredAt datetimeoffset);
            UPDATE app SET Status = CASE WHEN app.AppliedAt IS NULL THEN 'saved' ELSE 'applied' END,
                UpdatedAt = closed.ClosedAt
            OUTPUT inserted.Id, inserted.Status, inserted.UpdatedAt INTO @Reverted
            FROM dbo.OpportunityApplications app
            JOIN @Closed closed ON closed.ApplicationId = app.Id
            WHERE app.Status = 'referral_requested';
            INSERT dbo.OpportunityApplicationHistory (ApplicationId, Status, OccurredAt)
            SELECT Id, Status, OccurredAt FROM @Reverted;
            """, new { MenteeId = menteeId }, transaction, cancellationToken: cancellationToken));

    private static Task<CurrentAssignment?> CurrentAssignmentAsync(DbConnection connection, DbTransaction transaction,
        Guid institutionId, Guid menteeId, CancellationToken cancellationToken) =>
        connection.QuerySingleOrDefaultAsync<CurrentAssignment?>(new CommandDefinition("""
            SELECT a.Id AS AssignmentId, a.MentorId, mentor.UserName AS MentorName, mentor.Email AS MentorEmail,
                mentee.UserName AS MenteeName
            FROM dbo.MentorAssignments a
            JOIN dbo.MenteeProfiles profile ON profile.Id = a.MenteeProfileId
            JOIN dbo.PilotUsers mentor ON mentor.Id = a.MentorId
            JOIN dbo.PilotUsers mentee ON mentee.Id = profile.UserId
            WHERE profile.UserId = @MenteeId AND a.EndedAt IS NULL AND a.InstitutionId = @InstitutionId
              AND mentor.InstitutionId = @InstitutionId;
            """, new { MenteeId = menteeId, InstitutionId = institutionId }, transaction, cancellationToken: cancellationToken));

    private static async Task<RequestRow[]> ReadRequestsAsync(DbConnection connection, DbTransaction? transaction,
        string filter, Guid institutionId, Guid participantId, Guid? requestId, CancellationToken cancellationToken) =>
        (await connection.QueryAsync<RequestRow>(new CommandDefinition($"""
            SELECT {RequestColumns}
            WHERE {filter}
            ORDER BY r.CreatedAt DESC, r.Id;
            """, new { InstitutionId = institutionId, ParticipantId = participantId, RequestId = requestId }, transaction,
            cancellationToken: cancellationToken))).ToArray();

    private MenteeReferral ToMenteeView(RequestRow row) => new(row.Id, row.OpportunityId, row.OpportunityTitle, row.Status,
        row.Note, row.DeclineReason, MatchFactor(row), Attachment(row), row.MentorName, row.MentorHasAccess, row.CreatedAt,
        row.ClosedAt, History(row));

    private async Task<MentorReferral> ToMentorViewAsync(RequestRow row, Guid institutionId,
        CancellationToken cancellationToken)
    {
        if (!row.MentorHasAccess)
            return new(row.Id, row.MenteeName, row.Status, row.DeclineReason, row.CreatedAt, row.ClosedAt,
                row.OpportunityTitle, row.OpportunityRequisitionId, null, null, null, null, History(row));
        // The mentee shared this posting through the request, so it is read with the mentee's visibility.
        var posting = await opportunities.GetAsync(row.OpportunityId, institutionId, row.MenteeId, false, cancellationToken);
        return new(row.Id, row.MenteeName, row.Status, row.DeclineReason, row.CreatedAt, row.ClosedAt,
            row.OpportunityTitle, row.OpportunityRequisitionId, posting, row.Note,
            MatchFactor(row), Attachment(row), History(row));
    }

    private static ReferralMatchFactorSummary MatchFactor(RequestRow row) =>
        JsonSerializer.Deserialize<ReferralMatchFactorSummary>(row.MatchFactorJson, Json)!;

    private ReferralAttachmentInfo Attachment(RequestRow row) => new(row.FileFormat, row.SizeBytes, row.UploadedAt,
        row.DeletedAt is null, row.DeletedAt, row.DeletionReason,
        row.DeletedAt is null ? row.ClosedAt?.AddDays(Settings.AttachmentRetentionDays) : null);

    private static ReferralHistoryEntry[] History(RequestRow row) =>
        JsonSerializer.Deserialize<ReferralHistoryEntry[]>(row.HistoryJson ?? "[]", Json) ?? [];

    private sealed record CurrentAssignment(Guid AssignmentId, Guid MentorId, string MentorName, string MentorEmail,
        string MenteeName);

    private sealed record LockedRequest(Guid Id, string Status, Guid MenteeId, Guid MentorId, Guid ApplicationId);

    private sealed record RequestRow(Guid Id, Guid OpportunityId, Guid MenteeId, string OpportunityTitle,
        string? OpportunityRequisitionId, string Status,
        string Note, string? DeclineReason, string MatchFactorJson, string FileFormat, int SizeBytes,
        DateTimeOffset UploadedAt, DateTimeOffset? DeletedAt, string? DeletionReason, string MentorName, string MenteeName,
        bool MentorHasAccess, DateTimeOffset CreatedAt, DateTimeOffset? ClosedAt, string? HistoryJson);
}

internal enum MentorDecision
{
    Approve,
    RequestInformation,
    Decline,
    RecordSubmitted
}

internal enum ReferralFailure
{
    NotFound,
    NoCurrentMentor,
    NotTracked,
    OpportunityClosed,
    AlreadyOpen,
    LimitReached,
    InvalidTransition
}
