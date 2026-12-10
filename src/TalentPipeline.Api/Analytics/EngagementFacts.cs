using System.Data.Common;
using Dapper;
using TalentPipeline.Offboarding;

namespace TalentPipeline.Analytics;

/// <summary>
/// Engagement and reassignment figures captured with each participation snapshot, inside the same transaction:
/// matches and check-ins, survey ratings, and reassignment cases, each counted from its source module.
/// </summary>
internal static class EngagementFacts
{
    internal static Task CaptureAsync(DbTransaction transaction, Guid snapshotId, Guid institutionId,
        DateTimeOffset refreshedAt, CancellationToken cancellationToken) =>
        transaction.Connection!.ExecuteAsync(new CommandDefinition("""
            -- Dated activity. Matches and reassignment cases belong to the mentee; a check-in belongs to the participant
            -- who reported or confirmed it.
            WITH Facts (Metric, Role, OccurredAt) AS (
                -- Every assignment starts a match, including the replacement a transfer creates.
                SELECT 'matchesStarted', u.Role, a.StartedAt
                FROM dbo.MentorAssignments a JOIN dbo.MenteeProfiles p ON p.Id = a.MenteeProfileId
                JOIN dbo.PilotUsers u ON u.Id = p.UserId
                WHERE a.InstitutionId = @InstitutionId
                UNION ALL
                SELECT 'meetingsReported', u.Role, m.ReportedAt
                FROM dbo.MentorshipMeetings m JOIN dbo.MentorAssignments a ON a.Id = m.AssignmentId
                JOIN dbo.PilotUsers u ON u.Id = m.ReportedBy
                WHERE a.InstitutionId = @InstitutionId
                UNION ALL
                SELECT 'meetingsConfirmed', u.Role, m.ConfirmedAt
                FROM dbo.MentorshipMeetings m JOIN dbo.MentorAssignments a ON a.Id = m.AssignmentId
                JOIN dbo.PilotUsers u ON u.Id = m.ConfirmedBy
                WHERE a.InstitutionId = @InstitutionId AND m.ConfirmedAt IS NOT NULL
                UNION ALL
                SELECT 'reassignmentsOpened', u.Role, c.OpenedAt
                FROM dbo.ReassignmentCases c JOIN dbo.MentorAssignments a ON a.Id = c.AssignmentId
                JOIN dbo.MenteeProfiles p ON p.Id = a.MenteeProfileId JOIN dbo.PilotUsers u ON u.Id = p.UserId
                WHERE c.InstitutionId = @InstitutionId
                UNION ALL
                SELECT 'differentRecommendations', u.Role, r.RequestedAt
                FROM dbo.ReassignmentRecommendationRequests r JOIN dbo.ReassignmentCases c ON c.Id = r.CaseId
                JOIN dbo.MentorAssignments a ON a.Id = c.AssignmentId
                JOIN dbo.MenteeProfiles p ON p.Id = a.MenteeProfileId JOIN dbo.PilotUsers u ON u.Id = p.UserId
                WHERE c.InstitutionId = @InstitutionId
                UNION ALL
                -- A case closes only with a transfer to the replacement mentor.
                SELECT 'reassignmentsCompleted', u.Role, c.ClosedAt
                FROM dbo.ReassignmentCases c JOIN dbo.MentorAssignments a ON a.Id = c.AssignmentId
                JOIN dbo.MenteeProfiles p ON p.Id = a.MenteeProfileId JOIN dbo.PilotUsers u ON u.Id = p.UserId
                WHERE c.InstitutionId = @InstitutionId AND c.ClosedAt IS NOT NULL AND c.ReplacementAssignmentId IS NOT NULL
            )
            INSERT dbo.AnalyticsSnapshotCounts (SnapshotId, Metric, Role, [Day], EventId, [Count])
            SELECT @SnapshotId, Metric, Role, CAST(SWITCHOFFSET(OccurredAt, '+00:00') AS date), NULL, COUNT(*)
            FROM Facts WHERE Role IN ('Student', 'Mentor')
            GROUP BY Metric, Role, CAST(SWITCHOFFSET(OccurredAt, '+00:00') AS date);

            -- The program at refresh time. A case is overdue once it stays open for the reassignment target.
            INSERT dbo.AnalyticsSnapshotStatus (SnapshotId, Metric, Role, [Count])
            SELECT @SnapshotId, Metric, Role, COUNT(*) FROM (
                SELECT 'activeMatches' AS Metric, u.Role
                FROM dbo.MentorAssignments a JOIN dbo.MenteeProfiles p ON p.Id = a.MenteeProfileId
                JOIN dbo.PilotUsers u ON u.Id = p.UserId
                WHERE a.InstitutionId = @InstitutionId AND a.EndedAt IS NULL
                UNION ALL
                SELECT 'openReassignments', u.Role
                FROM dbo.ReassignmentCases c JOIN dbo.MentorAssignments a ON a.Id = c.AssignmentId
                JOIN dbo.MenteeProfiles p ON p.Id = a.MenteeProfileId JOIN dbo.PilotUsers u ON u.Id = p.UserId
                WHERE c.InstitutionId = @InstitutionId AND c.ClosedAt IS NULL
                UNION ALL
                SELECT 'overdueReassignments', u.Role
                FROM dbo.ReassignmentCases c JOIN dbo.MentorAssignments a ON a.Id = c.AssignmentId
                JOIN dbo.MenteeProfiles p ON p.Id = a.MenteeProfileId JOIN dbo.PilotUsers u ON u.Id = p.UserId
                WHERE c.InstitutionId = @InstitutionId AND c.ClosedAt IS NULL AND c.OpenedAt <= @OverdueOpenedBy
            ) status
            WHERE Role IN ('Student', 'Mentor')
            GROUP BY Metric, Role;

            -- Survey ratings, dated when submitted and grouped by the respondent's role.
            WITH Ratings (Metric, Role, OccurredAt, Score) AS (
                SELECT 'meetingValue', u.Role, r.SubmittedAt, CAST(r.MeetingValue AS int)
                FROM dbo.MeetingFeedbackResponses r JOIN dbo.MeetingFeedbackInvitations i ON i.Id = r.InvitationId
                JOIN dbo.MentorAssignments a ON a.Id = i.AssignmentId JOIN dbo.PilotUsers u ON u.Id = i.RespondentId
                WHERE a.InstitutionId = @InstitutionId
                UNION ALL
                SELECT 'eventQuality', u.Role, r.SubmittedAt, CAST(r.EventQuality AS int)
                FROM dbo.EventFeedbackResponses r JOIN dbo.EventFeedbackInvitations i ON i.Id = r.InvitationId
                JOIN dbo.PilotEvents e ON e.Id = i.EventId JOIN dbo.PilotUsers u ON u.Id = i.RespondentId
                WHERE e.InstitutionId = @InstitutionId
                UNION ALL
                SELECT 'programRating', u.Role, r.SubmittedAt, CAST(r.ProgramRating AS int)
                FROM dbo.ProgramFeedbackResponses r JOIN dbo.ProgramFeedbackInvitations i ON i.Id = r.InvitationId
                JOIN dbo.PilotUsers u ON u.Id = i.RespondentId
                WHERE u.InstitutionId = @InstitutionId
            )
            INSERT dbo.AnalyticsSnapshotRatings (SnapshotId, Metric, Role, [Day], Responses, Total)
            SELECT @SnapshotId, Metric, Role, CAST(SWITCHOFFSET(OccurredAt, '+00:00') AS date), COUNT(*), SUM(Score)
            FROM Ratings WHERE Role IN ('Student', 'Mentor')
            GROUP BY Metric, Role, CAST(SWITCHOFFSET(OccurredAt, '+00:00') AS date);
            """, new
        {
            SnapshotId = snapshotId, InstitutionId = institutionId,
            OverdueOpenedBy = refreshedAt - ReassignmentPolicy.Target
        }, transaction, cancellationToken: cancellationToken));

    internal static async Task<(SnapshotStatus[] Status, SnapshotRating[] Ratings)> ReadAsync(DbConnection connection,
        Guid snapshotId, CancellationToken cancellationToken)
    {
        var status = await connection.QueryAsync<SnapshotStatus>(new CommandDefinition("""
            SELECT Metric, Role, [Count] FROM dbo.AnalyticsSnapshotStatus WHERE SnapshotId = @snapshotId
            """, new { snapshotId }, cancellationToken: cancellationToken));
        var ratings = await connection.QueryAsync<RatingRow>(new CommandDefinition("""
            SELECT Metric, Role, [Day], Responses, Total FROM dbo.AnalyticsSnapshotRatings WHERE SnapshotId = @snapshotId
            """, new { snapshotId }, cancellationToken: cancellationToken));
        return (status.ToArray(), ratings.Select(row => new SnapshotRating(row.Metric, row.Role,
            DateOnly.FromDateTime(row.Day), row.Responses, row.Total)).ToArray());
    }

    private sealed record RatingRow(string Metric, string Role, DateTime Day, int Responses, int Total);
}
