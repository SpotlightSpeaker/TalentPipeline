using System.ComponentModel.DataAnnotations;
using System.Data.Common;
using Dapper;
using TalentPipeline.Identity;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Feedback;

// A flagged comment as listed: categories and status only, never the comment or who wrote it.
public sealed record FlaggedComment(Guid Id, string[] Categories, string RespondentRole, DateTimeOffset FlaggedAt,
    string Status);

// An opened flagged comment. Opening one is recorded in AccessLog.
public sealed record FlaggedCommentDetail(Guid Id, Guid InvitationId, string[] Categories, string Status,
    DateTimeOffset FlaggedAt, string RespondentRole, string Comment, DateTimeOffset SubmittedAt, string MentorName,
    string? MenteeName, string? ReviewedBy, DateTimeOffset? ReviewedAt, string? ReviewNote,
    FeedbackAccessEntry[] AccessLog);

public sealed record FeedbackAccessEntry(string AdministratorName, string Action, DateTimeOffset OccurredAt);

public sealed record FlagReviewRequest([property: StringLength(1000)] string? Note);

public enum FlagReviewOutcome { Reviewed, NotFound, AlreadyReviewed }

/// <summary>
/// Administrator review of flagged program comments. Every opening and review is written to the feedback access audit
/// in the same transaction that reads the comment, so nobody sees a comment without a record of it.
/// </summary>
public sealed class ProgramFeedbackFlags(SqlConnectionFactory connections, PilotInstitution institution,
    TimeProvider clock)
{
    private const string Flags = """
        FROM dbo.ProgramFeedbackFlags flag
        JOIN dbo.ProgramFeedbackInvitations i ON i.Id = flag.InvitationId
        JOIN dbo.PilotUsers respondent ON respondent.Id = i.RespondentId
        WHERE respondent.InstitutionId = @InstitutionId
        """;

    public async Task<FlaggedComment[]> ListAsync(CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<ListRow>(new CommandDefinition($"""
            SELECT flag.Id, flag.Categories, i.RespondentRole, flag.FlaggedAt, flag.ReviewedAt
            {Flags}
            ORDER BY CASE WHEN flag.ReviewedAt IS NULL THEN 0 ELSE 1 END, flag.FlaggedAt DESC, flag.Id;
            """, new { InstitutionId = institution.Id }, cancellationToken: cancellationToken));
        return rows.Select(row => new FlaggedComment(row.Id, row.Categories.Split(','), row.RespondentRole, row.FlaggedAt,
            row.ReviewedAt is null ? "Open" : "Reviewed")).ToArray();
    }

    public async Task<FlaggedCommentDetail?> OpenAsync(Guid flagId, Guid administratorId,
        CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (!await ExistsAsync(connection, transaction, flagId, lockForUpdate: false, cancellationToken))
            return null;
        await AuditAsync(connection, transaction, administratorId, "FlaggedCommentViewed", flagId, cancellationToken);
        var detail = await ReadAsync(connection, transaction, flagId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return detail;
    }

    // Flags are never resolved automatically: only this administrator action marks one reviewed.
    public async Task<(FlagReviewOutcome, FlaggedCommentDetail?)> ReviewAsync(Guid flagId, Guid administratorId,
        FlagReviewRequest request, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (!await ExistsAsync(connection, transaction, flagId, lockForUpdate: true, cancellationToken))
            return (FlagReviewOutcome.NotFound, null);
        var updated = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.ProgramFeedbackFlags SET ReviewedBy = @administratorId, ReviewedAt = @now, ReviewNote = @note
            WHERE Id = @flagId AND ReviewedAt IS NULL;
            """, new
        {
            flagId, administratorId, now = clock.GetUtcNow(),
            note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim()
        }, transaction, cancellationToken: cancellationToken));
        if (updated == 0)
            return (FlagReviewOutcome.AlreadyReviewed, null);
        await AuditAsync(connection, transaction, administratorId, "FlaggedCommentReviewed", flagId, cancellationToken);
        var detail = await ReadAsync(connection, transaction, flagId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (FlagReviewOutcome.Reviewed, detail);
    }

    private Task<bool> ExistsAsync(DbConnection connection, DbTransaction transaction, Guid flagId, bool lockForUpdate,
        CancellationToken cancellationToken) =>
        connection.ExecuteScalarAsync<bool>(new CommandDefinition($"""
            SELECT CAST(COUNT(*) AS bit)
            FROM dbo.ProgramFeedbackFlags flag {(lockForUpdate ? "WITH (UPDLOCK, HOLDLOCK)" : "")}
            JOIN dbo.ProgramFeedbackInvitations i ON i.Id = flag.InvitationId
            JOIN dbo.PilotUsers respondent ON respondent.Id = i.RespondentId
            WHERE respondent.InstitutionId = @InstitutionId AND flag.Id = @flagId;
            """, new { InstitutionId = institution.Id, flagId }, transaction, cancellationToken: cancellationToken));

    private Task AuditAsync(DbConnection connection, DbTransaction transaction, Guid administratorId, string action,
        Guid subjectId, CancellationToken cancellationToken) =>
        FeedbackAccessAudit.RecordAsync(connection, transaction, administratorId, action, subjectId, clock.GetUtcNow(),
            cancellationToken);

    private async Task<FlaggedCommentDetail> ReadAsync(DbConnection connection, DbTransaction transaction, Guid flagId,
        CancellationToken cancellationToken)
    {
        using var reader = await connection.QueryMultipleAsync(new CommandDefinition("""
            SELECT flag.Id, flag.InvitationId, flag.Categories, flag.FlaggedAt, i.RespondentRole, response.Comments,
                response.SubmittedAt, mentor.UserName AS MentorName, mentee.UserName AS MenteeName,
                reviewer.UserName AS ReviewedBy, flag.ReviewedAt, flag.ReviewNote
            FROM dbo.ProgramFeedbackFlags flag
            JOIN dbo.ProgramFeedbackInvitations i ON i.Id = flag.InvitationId
            JOIN dbo.ProgramFeedbackResponses response ON response.InvitationId = flag.InvitationId
            JOIN dbo.PilotUsers mentor ON mentor.Id = i.MentorId
            LEFT JOIN dbo.MentorAssignments assignment ON assignment.Id = i.AssignmentId
            LEFT JOIN dbo.MenteeProfiles menteeProfile ON menteeProfile.Id = assignment.MenteeProfileId
            LEFT JOIN dbo.PilotUsers mentee ON mentee.Id = menteeProfile.UserId
            LEFT JOIN dbo.PilotUsers reviewer ON reviewer.Id = flag.ReviewedBy
            WHERE flag.Id = @flagId;

            SELECT administrator.UserName AS AdministratorName, audit.Action, audit.OccurredAt
            FROM dbo.FeedbackAccessAudit audit
            JOIN dbo.PilotUsers administrator ON administrator.Id = audit.AdministratorId
            WHERE audit.SubjectId = @flagId
            ORDER BY audit.OccurredAt, audit.Id;
            """, new { flagId }, transaction, cancellationToken: cancellationToken));
        var row = await reader.ReadSingleAsync<DetailRow>();
        var log = (await reader.ReadAsync<FeedbackAccessEntry>()).ToArray();
        return new FlaggedCommentDetail(row.Id, row.InvitationId, row.Categories.Split(','),
            row.ReviewedAt is null ? "Open" : "Reviewed", row.FlaggedAt, row.RespondentRole, row.Comments,
            row.SubmittedAt, row.MentorName, row.MenteeName, row.ReviewedBy, row.ReviewedAt, row.ReviewNote, log);
    }

    private sealed record ListRow(Guid Id, string Categories, string RespondentRole, DateTimeOffset FlaggedAt,
        DateTimeOffset? ReviewedAt);

    private sealed record DetailRow(Guid Id, Guid InvitationId, string Categories, DateTimeOffset FlaggedAt,
        string RespondentRole, string Comments, DateTimeOffset SubmittedAt, string MentorName, string? MenteeName,
        string? ReviewedBy, DateTimeOffset? ReviewedAt, string? ReviewNote);
}

internal static class FeedbackAccessAudit
{
    // Identifiers and action codes only, never answers.
    public static Task RecordAsync(DbConnection connection, DbTransaction transaction, Guid administratorId,
        string action, Guid subjectId, DateTimeOffset occurredAt, CancellationToken cancellationToken) =>
        connection.ExecuteAsync(new CommandDefinition("""
            INSERT dbo.FeedbackAccessAudit (OccurredAt, AdministratorId, Action, SubjectId)
            VALUES (@occurredAt, @administratorId, @action, @subjectId);
            """, new { occurredAt, administratorId, action, subjectId }, transaction,
            cancellationToken: cancellationToken));
}
