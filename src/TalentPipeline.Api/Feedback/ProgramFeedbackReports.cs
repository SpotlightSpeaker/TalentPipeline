using Dapper;
using TalentPipeline.Analytics;
using TalentPipeline.Identity;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Feedback;

// Program feedback results for downstream reporting. Program figures count each respondent once (their latest
// response), so a mentor with several matches is not weighted more; match satisfaction counts one rating per match.
// A group with fewer than five respondents shows no responses count and no metrics, and match figures are withheld
// when fewer than five match ratings back them. A match is satisfied when rated 4 or 5. Averages and percentages are
// rounded to one place.
public sealed record ProgramFeedbackResults(int Invited, ProgramFeedbackGroup Overall, ProgramFeedbackGroup Mentees,
    ProgramFeedbackGroup Mentors);

public sealed record ProgramFeedbackGroup(bool Suppressed, int? Responses, decimal? AverageProgramRating,
    int? MatchRatings, decimal? AverageMatchSatisfaction, decimal? MatchSatisfiedPercent, decimal? AverageCareerGoals,
    decimal? RecommendPercent)
{
    internal static readonly ProgramFeedbackGroup Withheld = new(true, null, null, null, null, null, null, null);
}

public sealed class ProgramFeedbackReports(SqlConnectionFactory connections, PilotInstitution institution)
{
    public async Task<ProgramFeedbackResults> ResultsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        using var reader = await connection.QueryMultipleAsync(new CommandDefinition("""
            SELECT COUNT(*) FROM dbo.ProgramFeedbackInvitations i
            JOIN dbo.PilotUsers respondent ON respondent.Id = i.RespondentId
            WHERE respondent.InstitutionId = @InstitutionId;

            SELECT i.RespondentId, i.RespondentRole, r.SubmittedAt, r.ProgramRating, r.MatchSatisfaction, r.CareerGoals, r.WouldRecommend
            FROM dbo.ProgramFeedbackResponses r
            JOIN dbo.ProgramFeedbackInvitations i ON i.Id = r.InvitationId
            JOIN dbo.PilotUsers respondent ON respondent.Id = i.RespondentId
            WHERE respondent.InstitutionId = @InstitutionId;
            """, new { InstitutionId = institution.Id }, cancellationToken: cancellationToken));
        var invited = await reader.ReadSingleAsync<int>();
        var responses = (await reader.ReadAsync<ResponseRow>()).ToArray();
        var mentees = Measure(responses.Where(row => row.RespondentRole == "Mentee").ToArray());
        var mentors = Measure(responses.Where(row => row.RespondentRole == "Mentor").ToArray());
        // The overall group is shown, so withholding only one role would let the other be derived from it.
        if (mentees.Suppressed || mentors.Suppressed)
            (mentees, mentors) = (ProgramFeedbackGroup.Withheld, ProgramFeedbackGroup.Withheld);
        return new ProgramFeedbackResults(invited, Measure(responses), mentees, mentors);
    }

    private static ProgramFeedbackGroup Measure(ResponseRow[] rows)
    {
        var respondents = rows.GroupBy(row => row.RespondentId)
            .Select(group => group.OrderByDescending(row => row.SubmittedAt).First()).ToArray();
        if (!SmallGroupSuppression.HasEnough(respondents.Length))
            return ProgramFeedbackGroup.Withheld;
        var match = rows.Where(row => row.MatchSatisfaction.HasValue).Select(row => row.MatchSatisfaction!.Value).ToArray();
        var matchShown = SmallGroupSuppression.HasEnough(match.Length);
        return new ProgramFeedbackGroup(false, respondents.Length,
            Round(respondents.Average(row => (decimal)row.ProgramRating)),
            matchShown ? match.Length : null, matchShown ? Round(match.Average(value => (decimal)value)) : null,
            matchShown ? Percent(match.Count(value => value >= 4), match.Length) : null,
            Round(respondents.Average(row => (decimal)row.CareerGoals)),
            Percent(respondents.Count(row => row.WouldRecommend), respondents.Length));
    }

    private static decimal Round(decimal value) => Math.Round(value, 1, MidpointRounding.AwayFromZero);

    private static decimal Percent(int part, int whole) => Round(100m * part / whole);

    private sealed record ResponseRow(Guid RespondentId, string RespondentRole, DateTimeOffset SubmittedAt,
        byte ProgramRating, byte? MatchSatisfaction, byte CareerGoals,
        bool WouldRecommend);
}
