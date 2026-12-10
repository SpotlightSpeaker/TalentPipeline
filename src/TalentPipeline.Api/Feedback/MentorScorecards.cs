using System.Security.Claims;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using TalentPipeline.Analytics;
using TalentPipeline.Identity;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Feedback;

// A mentor's whole-program scorecard across every match they have had, current or ended. It counts only responses
// and events before AsOf, the start of the current week (Monday 00:00 UTC), so it changes once a week and a mentor
// cannot tie a change to one mentee's answer. A metric below the minimum number of observations is unavailable and
// shows no value. Available metrics show only a band of observations ("3-9" or "10+"), never an exact count.
// Scorecards never raise alerts, whatever their values.
public sealed record MentorScorecard(string Period, DateTimeOffset AsOf, int MinimumObservations,
    ScorecardParticipation Participation, ScorecardSatisfaction StudentSatisfaction, ScorecardResponseSpeed ResponseSpeed);

// Completed meeting check-ins from the mentor's mentees.
public sealed record ScorecardParticipation(bool Available, string? ObservationBand);

// Mentee ratings from "Was the meeting valuable?" and the program survey's match satisfaction question, on a 1-5
// scale, with the percentage of ratings that are 4 or 5.
public sealed record ScorecardSatisfaction(bool Available, string? ObservationBand, decimal? Average, decimal? FavorablePercent);

// Median hours from a referral request to the mentor's first response (approval, question, decline, or submission).
public sealed record ScorecardResponseSpeed(bool Available, string? ObservationBand, decimal? MedianHours);

public sealed class MentorScorecards(SqlConnectionFactory connections, PilotInstitution institution, TimeProvider clock)
{
    public const string ProgramPeriod = "Program";

    public async Task<MentorScorecard> ForMentorAsync(Guid mentorId, CancellationToken cancellationToken)
    {
        var asOf = WeekStart(clock.GetUtcNow());
        await using var connection = await connections.OpenAsync(cancellationToken);
        using var reader = await connection.QueryMultipleAsync(new CommandDefinition("""
            SELECT r.MeetingValue
            FROM dbo.MeetingFeedbackResponses r
            JOIN dbo.MeetingFeedbackInvitations i ON i.Id = r.InvitationId
            JOIN dbo.MentorAssignments a ON a.Id = i.AssignmentId
            WHERE a.MentorId = @MentorId AND a.InstitutionId = @InstitutionId AND r.SubmittedAt < @AsOf;

            SELECT r.MatchSatisfaction
            FROM dbo.ProgramFeedbackResponses r
            JOIN dbo.ProgramFeedbackInvitations i ON i.Id = r.InvitationId
            JOIN dbo.MentorAssignments a ON a.Id = i.AssignmentId
            WHERE i.MentorId = @MentorId AND a.InstitutionId = @InstitutionId AND i.RespondentRole = 'Mentee'
                AND r.MatchSatisfaction IS NOT NULL AND r.SubmittedAt < @AsOf;

            SELECT CreatedAt, RespondedAt
            FROM dbo.ReferralRequests
            WHERE MentorId = @MentorId AND InstitutionId = @InstitutionId AND RespondedAt < @AsOf;
            """, new { MentorId = mentorId, InstitutionId = institution.Id, AsOf = asOf }, cancellationToken: cancellationToken));
        var checkIns = (await reader.ReadAsync<byte>()).ToArray();
        var matchRatings = (await reader.ReadAsync<byte>()).ToArray();
        var responses = (await reader.ReadAsync<(DateTimeOffset CreatedAt, DateTimeOffset RespondedAt)>()).ToArray();

        return new MentorScorecard(ProgramPeriod, asOf, SmallGroupSuppression.ScorecardMinimum, Participation(checkIns.Length),
            Satisfaction([.. checkIns, .. matchRatings]),
            ResponseSpeed(responses.Select(row => (row.RespondedAt - row.CreatedAt).TotalHours).ToArray()));
    }

    /// <summary>Monday 00:00 UTC of the week containing the given moment.</summary>
    internal static DateTimeOffset WeekStart(DateTimeOffset moment)
    {
        var day = new DateTimeOffset(moment.UtcDateTime.Date, TimeSpan.Zero);
        return day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
    }

    /// <summary>The band shown for an available metric, or null below the minimum.</summary>
    public static string? Band(int observations) => !Enough(observations) ? null
        : observations < 10 ? $"{SmallGroupSuppression.ScorecardMinimum}-9" : "10+";

    private static bool Enough(int observations) =>
        SmallGroupSuppression.HasEnough(observations, SmallGroupSuppression.ScorecardMinimum);

    private static ScorecardParticipation Participation(int completedCheckIns) =>
        Enough(completedCheckIns) ? new(true, Band(completedCheckIns)) : new(false, null);

    private static ScorecardSatisfaction Satisfaction(byte[] ratings) => Enough(ratings.Length)
        ? new(true, Band(ratings.Length), Round(ratings.Average(rating => (decimal)rating)),
            Round(100m * ratings.Count(rating => rating >= 4) / ratings.Length))
        : new(false, null, null, null);

    private static ScorecardResponseSpeed ResponseSpeed(double[] hours)
    {
        if (!Enough(hours.Length))
            return new(false, null, null);
        var sorted = hours.Order().ToArray();
        var middle = sorted.Length / 2;
        var median = sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
        return new(true, Band(sorted.Length), Round((decimal)median));
    }

    private static decimal Round(decimal value) => Math.Round(value, 1, MidpointRounding.AwayFromZero);
}

public static class MentorScorecardEndpoints
{
    public static IServiceCollection AddMentorScorecards(this IServiceCollection services) =>
        services.AddScoped<MentorScorecards>();

    // Mentors see only their own aggregates; there is no route to another mentor's scorecard.
    public static void MapMentorScorecards(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/api/mentor-scorecard", async (ClaimsPrincipal principal, MentorScorecards scorecards,
                CancellationToken cancellationToken) =>
            TypedResults.Ok(await scorecards.ForMentorAsync(principal.UserId(), cancellationToken)))
            .WithTags("MentorScorecard")
            .WithName("MentorScorecard_Get")
            .RequireAuthorization(PilotClaims.Policy)
            .RequireAuthorization(policy => policy.RequireRole(PilotRoles.Mentor))
            .WithMetadata(new ProducesResponseTypeAttribute(StatusCodes.Status401Unauthorized),
                new ProducesResponseTypeAttribute(StatusCodes.Status403Forbidden));
}
