using System.ComponentModel.DataAnnotations;
using System.Data.Common;
using System.Security.Claims;
using Dapper;
using Hangfire;
using Microsoft.AspNetCore.Http.HttpResults;
using TalentPipeline.Identity;
using TalentPipeline.Infrastructure;
using TalentPipeline.Notifications;

namespace TalentPipeline.Feedback;

// A match (current or past) as one participant sees it, with the meetings either participant has reported.
// IsPaused is true while the assignment is on hold (admin-paused because the mentor is on leave).
// IsEnded is true for past assignments; ended matches are shown for history but new meetings cannot be reported.
public sealed record MentorshipMatch(Guid AssignmentId, string MyRole, string PartnerName, DateTimeOffset StartedAt,
    bool IsPaused, bool IsEnded, MentorshipMeeting[] Meetings);

// Status is Reported until the other participant confirms the same meeting time, then Confirmed.
public sealed record MentorshipMeeting(Guid Id, DateTimeOffset HeldAt, string ReportedBy, DateTimeOffset ReportedAt,
    DateTimeOffset? ConfirmedAt, string Status, bool AwaitingMyConfirmation);

public sealed record MeetingReport([property: Required] DateTimeOffset? HeldAt);

public static class MentorshipMeetingEndpoints
{
    public static void MapMentorshipMeetings(this IEndpointRouteBuilder endpoints)
    {
        var matches = endpoints.MapGroup("/api/mentorship/matches")
            .WithTags("MentorshipMeetings")
            .RequireAuthorization(PilotClaims.Policy)
            .RequireAuthorization(policy => policy.RequireRole(PilotRoles.Student, PilotRoles.Mentor));

        matches.MapGet("", async (ClaimsPrincipal principal, MentorshipMeetingStore store,
                CancellationToken cancellationToken) =>
            TypedResults.Ok(await store.ListAsync(principal.UserId(), cancellationToken)))
            .WithName("MentorshipMeetings_ListMatches");
        matches.MapPost("/{assignmentId:guid}/meetings", ReportAsync).WithName("MentorshipMeetings_Report");
    }

    private static async Task<Results<Ok<MentorshipMeeting>, NotFound, ValidationProblem>> ReportAsync(
        Guid assignmentId, MeetingReport report, ClaimsPrincipal principal, MentorshipMeetingStore store,
        IBackgroundJobClient jobs, CancellationToken cancellationToken)
    {
        var outcome = await store.ReportAsync(assignmentId, principal.UserId(),
            report.HeldAt!.Value, cancellationToken);
        if (outcome.Invited)
            jobs.Enqueue<MeetingFeedbackDispatcher>(job => job.RunAsync(CancellationToken.None));
        return outcome switch
        {
            { Meeting: { } meeting } => TypedResults.Ok(meeting),
            { Error: { } error } => TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(MeetingReport.HeldAt)] = [error]
            }),
            _ => TypedResults.NotFound()
        };
    }
}

public sealed record MeetingReportOutcome(MentorshipMeeting? Meeting, string? Error, bool Invited)
{
    internal static readonly MeetingReportOutcome NotFound = new(null, null, false);
    internal static MeetingReportOutcome Invalid(string error) => new(null, error, false);
}

public sealed class MentorshipMeetingStore(SqlConnectionFactory connections, TimeProvider clock,
    InAppNotificationStore notifications)
{
    internal const string QuestionSetVersion = "meeting-v1";

    // All assignments (current and past) the user takes part in as mentee. The mentee also sees past assignments
    // so they keep their full meeting history. For the mentor role, include every assignment where they were the
    // mentor, plus any assignment of their current mentee(s) so they can see the mentee's earlier history.
    // "Unrelated participants" (neither party in any shared assignment) still see nothing.
    private const string AllAssignments = """
        SELECT a.Id, a.StartedAt, a.PausedAt, a.EndedAt, a.MentorId, mentee.UserId AS MenteeId,
            CASE WHEN a.MentorId = @userId THEN 'Mentor' ELSE 'Mentee' END AS MyRole,
            CASE WHEN a.MentorId = @userId THEN menteeUser.UserName ELSE mentorUser.UserName END AS PartnerName
        FROM dbo.MentorAssignments a
        JOIN dbo.MenteeProfiles mentee ON mentee.Id = a.MenteeProfileId
        JOIN dbo.PilotUsers menteeUser ON menteeUser.Id = mentee.UserId
        JOIN dbo.PilotUsers mentorUser ON mentorUser.Id = a.MentorId
        WHERE (a.MentorId = @userId OR mentee.UserId = @userId)
        """;

    public async Task<MentorshipMatch[]> ListAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var assignments = (await connection.QueryAsync<AssignmentRow>(new CommandDefinition(
            AllAssignments + " ORDER BY a.StartedAt, a.Id;", new { userId },
            cancellationToken: cancellationToken))).ToArray();
        var meetings = (await connection.QueryAsync<MeetingRow>(new CommandDefinition("""
            SELECT m.Id, m.AssignmentId, m.HeldAt, m.ReportedBy, m.ReportedAt, m.ConfirmedAt
            FROM dbo.MentorshipMeetings m
            WHERE m.AssignmentId IN @assignmentIds
            ORDER BY m.HeldAt DESC, m.Id;
            """, new { assignmentIds = assignments.Select(assignment => assignment.Id).ToArray() },
            cancellationToken: cancellationToken))).ToLookup(meeting => meeting.AssignmentId);
        return assignments.Select(assignment => new MentorshipMatch(assignment.Id, assignment.MyRole,
            assignment.PartnerName, assignment.StartedAt,
            assignment.PausedAt is not null,
            assignment.EndedAt is not null,
            meetings[assignment.Id].Select(meeting => View(meeting, assignment, userId)).ToArray())).ToArray();
    }

    // Reports a held meeting or confirms the other participant's report of the same match and minute. The first
    // report creates the meeting and the mentee's check-in survey invitation in one transaction; the key-range lock
    // on (assignment, time) makes simultaneous reports wait, so they resolve to that one meeting and invitation.
    public async Task<MeetingReportOutcome> ReportAsync(Guid assignmentId, Guid userId, DateTimeOffset heldAt,
        CancellationToken cancellationToken)
    {
        var meetingTime = ToMinute(heldAt);
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var assignment = await connection.QuerySingleOrDefaultAsync<AssignmentRow>(new CommandDefinition(
            AllAssignments + " AND a.EndedAt IS NULL AND a.Id = @assignmentId;", new { userId, assignmentId },
            transaction, cancellationToken: cancellationToken));
        if (assignment is null)
            return MeetingReportOutcome.NotFound;
        var now = clock.GetUtcNow();
        if (meetingTime > now)
            return MeetingReportOutcome.Invalid("Report a meeting that has already taken place.");
        if (meetingTime < ToMinute(assignment.StartedAt))
            return MeetingReportOutcome.Invalid("Report a meeting held after your match started.");
        // A paused match keeps its history; meetings from before the pause can still be reported.
        if (assignment.PausedAt is { } pausedAt && meetingTime >= ToMinute(pausedAt))
            return MeetingReportOutcome.Invalid("Your match is paused. Report only meetings held before the pause.");

        var existing = await connection.QuerySingleOrDefaultAsync<MeetingRow>(new CommandDefinition("""
            SELECT Id, AssignmentId, HeldAt, ReportedBy, ReportedAt, ConfirmedAt
            FROM dbo.MentorshipMeetings WITH (UPDLOCK, HOLDLOCK)
            WHERE AssignmentId = @assignmentId AND HeldAt = @meetingTime;
            """, new { assignmentId, meetingTime }, transaction, cancellationToken: cancellationToken));

        var invited = false;
        if (existing is null)
        {
            existing = new MeetingRow(Guid.NewGuid(), assignmentId, meetingTime, userId, now, null);
            await CreateAsync(connection, transaction, existing, assignment, now, cancellationToken);
            invited = true;
        }
        else if (existing.ReportedBy != userId && existing.ConfirmedAt is null)
        {
            await connection.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.MentorshipMeetings SET ConfirmedBy = @userId, ConfirmedAt = @now WHERE Id = @Id;
                """, new { existing.Id, userId, now }, transaction, cancellationToken: cancellationToken));
            existing = existing with { ConfirmedAt = now };
        }

        await transaction.CommitAsync(cancellationToken);
        return new MeetingReportOutcome(View(existing, assignment, userId), null, invited);
    }

    private async Task CreateAsync(DbConnection connection, DbTransaction transaction, MeetingRow meeting,
        AssignmentRow assignment, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var partnerId = meeting.ReportedBy == assignment.MentorId ? assignment.MenteeId : assignment.MentorId;
        var reporterRole = meeting.ReportedBy == assignment.MentorId ? "mentor" : "mentee";
        var invitationId = Guid.NewGuid();
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT dbo.MentorshipMeetings (Id, AssignmentId, HeldAt, ReportedBy, ReportedAt)
            VALUES (@Id, @AssignmentId, @HeldAt, @ReportedBy, @now);
            INSERT dbo.MeetingFeedbackInvitations
                (Id, MeetingId, AssignmentId, RespondentId, QuestionSetVersion, SentAt, ClosesAt)
            VALUES (@invitationId, @Id, @AssignmentId, @menteeId, @QuestionSetVersion, @now, @closesAt);
            INSERT dbo.MeetingFeedbackDeliveries (Id, InvitationId, Kind, CreatedAt)
            VALUES (NEWID(), @invitationId, 'Invitation', @now);
            """, new
        {
            meeting.Id, meeting.AssignmentId, meeting.HeldAt, meeting.ReportedBy, now, invitationId,
            menteeId = assignment.MenteeId, QuestionSetVersion, closesAt = now + SurveyPolicy.Window
        }, transaction, cancellationToken: cancellationToken));
        await notifications.AddAsync(connection, transaction,
        [
            new InAppNotice(partnerId, meeting.Id, "MentorshipMeetingReported",
                $"Your {reporterRole} reported a mentorship meeting held {Describe(meeting.HeldAt)}. "
                + "Confirm it on your meetings page if it took place."),
            new InAppNotice(assignment.MenteeId, invitationId, "MeetingFeedbackInvitation",
                $"Share feedback on your mentorship meeting held {Describe(meeting.HeldAt)}. "
                + $"The survey closes in {SurveyPolicy.Window.Days} days.")
        ], now, cancellationToken);
    }

    internal static string Describe(DateTimeOffset heldAt) => heldAt.UtcDateTime.ToString(
        "'on' d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);

    private static DateTimeOffset ToMinute(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute, 0, TimeSpan.Zero);
    }

    private static MentorshipMeeting View(MeetingRow meeting, AssignmentRow assignment, Guid userId) => new(
        meeting.Id, meeting.HeldAt, meeting.ReportedBy == assignment.MentorId ? "Mentor" : "Mentee",
        meeting.ReportedAt, meeting.ConfirmedAt, meeting.ConfirmedAt is null ? "Reported" : "Confirmed",
        meeting.ConfirmedAt is null && meeting.ReportedBy != userId);

    private sealed record AssignmentRow(Guid Id, DateTimeOffset StartedAt, DateTimeOffset? PausedAt, DateTimeOffset? EndedAt,
        Guid MentorId, Guid MenteeId, string MyRole, string PartnerName);

    private sealed record MeetingRow(Guid Id, Guid AssignmentId, DateTimeOffset HeldAt, Guid ReportedBy,
        DateTimeOffset ReportedAt, DateTimeOffset? ConfirmedAt);
}
