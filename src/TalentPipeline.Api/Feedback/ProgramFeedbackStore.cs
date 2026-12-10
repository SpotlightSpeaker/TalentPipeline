using System.ComponentModel.DataAnnotations;
using Dapper;
using TalentPipeline.Infrastructure;
using TalentPipeline.Notifications;

namespace TalentPipeline.Feedback;

// MatchPartnerName is the other participant in the match the survey asks about, or null without a match.
public sealed record ProgramFeedbackSurvey(Guid Id, string RespondentRole, string? MatchPartnerName,
    bool AsksMatchSatisfaction, DateTimeOffset InvitedAt, DateTimeOffset ClosesAt, string Status,
    DateTimeOffset? SubmittedAt);

// MatchSatisfaction is required when the survey asks about a match and must be omitted otherwise.
public sealed record ProgramFeedbackAnswers(
    [property: Range(1, 5)] int ProgramRating,
    [property: Range(1, 5)] int? MatchSatisfaction,
    [property: Range(1, 5)] int CareerGoals,
    bool WouldRecommend,
    [property: StringLength(1000)] string? Comments);

public sealed record ProgramFeedbackReceipt(Guid InvitationId, DateTimeOffset SubmittedAt);

public enum ProgramSubmissionOutcome
{
    Submitted,
    NotInvited,
    MatchSatisfactionRequired,
    MatchSatisfactionNotAsked,
    AlreadySubmitted,
    Closed
}

public sealed class ProgramFeedbackStore(SqlConnectionFactory connections, InAppNotificationStore notifications,
    TimeProvider clock)
{
    public async Task<ProgramFeedbackSurvey[]> ListAsync(Guid respondentId, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<SurveyRow>(new CommandDefinition("""
            SELECT i.Id, i.RespondentRole, partner.UserName AS MatchPartnerName, i.AssignmentId, i.SentAt AS InvitedAt,
                i.ClosesAt, i.CompletedAt
            FROM dbo.ProgramFeedbackInvitations i
            LEFT JOIN dbo.MentorAssignments assignment ON assignment.Id = i.AssignmentId
            LEFT JOIN dbo.MenteeProfiles menteeProfile ON menteeProfile.Id = assignment.MenteeProfileId
            LEFT JOIN dbo.PilotUsers partner
                ON partner.Id = CASE i.RespondentRole WHEN 'Mentee' THEN i.MentorId ELSE menteeProfile.UserId END
            WHERE i.RespondentId = @respondentId
            ORDER BY i.SentAt DESC, i.Id;
            """, new { respondentId }, cancellationToken: cancellationToken));
        var now = clock.GetUtcNow();
        return rows.Select(row => new ProgramFeedbackSurvey(row.Id, row.RespondentRole,
            row.AssignmentId is null ? null : row.MatchPartnerName, row.AssignmentId is not null, row.InvitedAt,
            row.ClosesAt, Status(row.CompletedAt, row.ClosesAt, now), row.CompletedAt)).ToArray();
    }

    public async Task<(ProgramSubmissionOutcome, ProgramFeedbackReceipt?)> SubmitAsync(Guid invitationId,
        Guid respondentId, ProgramFeedbackAnswers answers, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var invitation = await connection.QuerySingleOrDefaultAsync<InvitationRow>(new CommandDefinition("""
            SELECT AssignmentId, ClosesAt, CompletedAt FROM dbo.ProgramFeedbackInvitations WITH (UPDLOCK, HOLDLOCK)
            WHERE Id = @invitationId AND RespondentId = @respondentId;
            """, new { invitationId, respondentId }, transaction: transaction, cancellationToken: cancellationToken));
        if (invitation is null)
            return (ProgramSubmissionOutcome.NotInvited, null);
        if (invitation.CompletedAt.HasValue)
            return (ProgramSubmissionOutcome.AlreadySubmitted, null);
        var now = clock.GetUtcNow();
        if (now >= invitation.ClosesAt)
            return (ProgramSubmissionOutcome.Closed, null);
        if (invitation.AssignmentId.HasValue != answers.MatchSatisfaction.HasValue)
            return (invitation.AssignmentId.HasValue ? ProgramSubmissionOutcome.MatchSatisfactionRequired
                : ProgramSubmissionOutcome.MatchSatisfactionNotAsked, null);

        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT dbo.ProgramFeedbackResponses
                (InvitationId, SubmittedAt, ProgramRating, MatchSatisfaction, CareerGoals, WouldRecommend, Comments)
            VALUES (@invitationId, @now, @ProgramRating, @MatchSatisfaction, @CareerGoals, @WouldRecommend, @comments);
            UPDATE dbo.ProgramFeedbackInvitations SET CompletedAt = @now WHERE Id = @invitationId;
            """, new
        {
            invitationId, now, answers.ProgramRating, answers.MatchSatisfaction, answers.CareerGoals,
            answers.WouldRecommend, comments = Clean(answers.Comments)
        }, transaction: transaction, cancellationToken: cancellationToken));

        // A serious comment is flagged with the response so it cannot be lost. Notices name only the categories.
        var categories = SeriousCommentClassifier.Classify(answers.Comments);
        if (categories.Length > 0)
        {
            var flagId = Guid.NewGuid();
            var administrators = await connection.QueryAsync<Guid>(new CommandDefinition("""
                INSERT dbo.ProgramFeedbackFlags (Id, InvitationId, Categories, FlaggedAt)
                VALUES (@flagId, @invitationId, @categories, @now);
                SELECT administrator.Id FROM dbo.PilotUsers administrator
                JOIN dbo.PilotUsers respondent ON respondent.InstitutionId = administrator.InstitutionId
                WHERE respondent.Id = @respondentId AND administrator.Role = 'IbmProgramAdministrator';
                """, new { flagId, invitationId, categories = string.Join(',', categories), now, respondentId },
                transaction: transaction, cancellationToken: cancellationToken));
            await notifications.AddAsync(connection, transaction, administrators, flagId, "ProgramFeedbackCommentFlagged",
                $"A program feedback comment was flagged for review ({string.Join(", ", categories)}).", now,
                cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return (ProgramSubmissionOutcome.Submitted, new ProgramFeedbackReceipt(invitationId, now));
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string Status(DateTimeOffset? completedAt, DateTimeOffset closesAt, DateTimeOffset now) =>
        completedAt.HasValue ? "Submitted" : now >= closesAt ? "Expired" : "Open";

    private sealed record InvitationRow(Guid? AssignmentId, DateTimeOffset ClosesAt, DateTimeOffset? CompletedAt);

    private sealed record SurveyRow(Guid Id, string RespondentRole, string? MatchPartnerName, Guid? AssignmentId,
        DateTimeOffset InvitedAt, DateTimeOffset ClosesAt, DateTimeOffset? CompletedAt);
}
