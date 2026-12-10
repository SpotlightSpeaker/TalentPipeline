namespace TalentPipeline.Analytics;

/// <summary>Participation figures from the latest successful refresh, with small groups suppressed.</summary>
public sealed record ParticipationReport(string Scope, DateTimeOffset? RefreshedAt, string? RefreshTrigger,
    ParticipationFilter Filter, ParticipationMetric[] Metrics, ParticipationTrend[] Trends, EventParticipation[] Events,
    FeedbackRating[] Ratings);

/// <summary>
/// Participant role (Student or Mentor) and an inclusive range of UTC activity dates. Reports widen the range to whole
/// ISO weeks (From to its Monday, To to its Sunday), so two ranges a day apart cannot isolate one day's activity.
/// </summary>
public sealed record ParticipationFilter(string? Role, DateOnly? From, DateOnly? To)
{
    /// <summary>The same filter with From moved back to its Monday and To forward to its Sunday.</summary>
    internal ParticipationFilter ToWholeWeeks() => this with
    {
        From = From is { } from ? ParticipationReportBuilder.WeekStart(from) : null,
        To = To is { } to ? ParticipationReportBuilder.WeekStart(to).AddDays(6) : null
    };

    internal static readonly string[] Roles = ["Student", "Mentor"];

    internal Dictionary<string, string[]> Validate()
    {
        var errors = new Dictionary<string, string[]>();
        if (Role is not null && !Roles.Contains(Role, StringComparer.Ordinal))
            errors["role"] = ["Choose Student or Mentor, or leave the role empty for all participants."];
        if (From > To)
            errors["to"] = ["Choose an end date on or after the start date."];
        return errors;
    }

    internal bool Includes(SnapshotCount count) => Includes(count.Role, count.Day);

    internal bool Includes(string role, DateOnly day) =>
        IncludesRole(role) && (From is null || day >= From) && (To is null || day <= To);

    /// <summary>Figures captured as of the refresh have no activity date, so only the role filter applies.</summary>
    internal bool IncludesRole(string role) => Role is null || role == Role;
}

/// <summary>
/// One headline count. Section groups metrics on the dashboard: "participation" for activity counts, "pipeline" for
/// the stages from a confirmed external application through an externally submitted referral, in stage order,
/// "engagement" for mentor matches and participant-reported check-ins, and "reassignment" for reassignment cases.
/// AsOfRefresh marks a count of the program at refresh time (such as current matches): date filters do not apply to
/// it and it has no trend. Other counts are activity dated when it happened.
/// </summary>
public sealed record ParticipationMetric(string Key, string Label, string Section, ReportCount Count, bool AsOfRefresh);

/// <summary>Weekly counts for one metric. Weeks start on Monday (UTC).</summary>
public sealed record ParticipationTrend(string Key, string Label, TrendPoint[] Points);

public sealed record TrendPoint(DateOnly WeekStart, ReportCount Count);

/// <summary>
/// The average answer (1 to 5) to one survey rating question. Average is null when there are no responses or when the
/// response count is withheld, because an average over a small group could reveal individual answers.
/// </summary>
public sealed record FeedbackRating(string Key, string Label, ReportCount Responses, decimal? Average);

/// <summary>Drilldown row for one published event.</summary>
public sealed record EventParticipation(Guid EventId, string Title, DateTimeOffset StartsAt, ReportCount Registrations,
    ReportCount Attendance);

/// <summary>A count that is withheld (Value is null) when it could identify fewer than five participants.</summary>
public sealed record ReportCount(int? Value, bool Suppressed);

internal sealed record SnapshotCount(string Metric, string Role, DateOnly Day, Guid? EventId, int Count);

internal sealed record SnapshotEvent(Guid EventId, string Title, DateTimeOffset StartsAt);

internal sealed record SnapshotStatus(string Metric, string Role, int Count);

internal sealed record SnapshotRating(string Metric, string Role, DateOnly Day, int Responses, int Total);

internal sealed record ParticipationSnapshot(DateTimeOffset RefreshedAt, string Trigger, SnapshotCount[] Counts,
    SnapshotEvent[] Events, SnapshotStatus[] Status, SnapshotRating[] Ratings);
