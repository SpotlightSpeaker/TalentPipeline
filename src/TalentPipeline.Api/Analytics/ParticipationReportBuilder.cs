namespace TalentPipeline.Analytics;

internal static class ParticipationReportBuilder
{
    private const int MaxTrendWeeks = 53;

    internal static readonly (string Key, string Label, string Section, bool AsOfRefresh)[] Metrics =
    [
        ("registeredParticipants", "Registered participants", "participation", false),
        ("approvedMenteeProfiles", "Approved mentee profiles", "participation", false),
        ("matchRequests", "Mentor match requests", "participation", false),
        ("eventRegistrations", "Event registrations", "participation", false),
        ("eventAttendance", "Event attendance", "participation", false),
        ("confirmedApplications", "Confirmed external applications", "pipeline", false),
        ("referralRequests", "Referral requests sent", "pipeline", false),
        ("referralApprovals", "Referral requests approved", "pipeline", false),
        ("referralSubmissions", "Referrals submitted externally", "pipeline", false),
        ("activeMatches", "Active mentor matches", "engagement", true),
        ("matchesStarted", "Mentor assignments started", "engagement", false),
        ("meetingsReported", "Check-ins reported by participants", "engagement", false),
        ("meetingsConfirmed", "Check-ins confirmed by the other participant", "engagement", false),
        ("reassignmentsOpened", "Reassignment cases opened", "reassignment", false),
        ("differentRecommendations", "Mentee requests for a different recommendation", "reassignment", false),
        ("reassignmentsCompleted", "Transfers to a replacement mentor", "reassignment", false),
        ("openReassignments", "Open reassignment cases", "reassignment", true),
        ("overdueReassignments", "Cases open more than seven days", "reassignment", true)
    ];

    internal static ParticipationReport Build(string scope, ParticipationSnapshot? snapshot, ParticipationFilter filter)
    {
        if (snapshot is null)
            return new ParticipationReport(scope, null, null, filter, [], [], [], []);

        var cells = new CellCounter(snapshot.Counts, filter);
        var metrics = Metrics.Select(metric => new ParticipationMetric(metric.Key, metric.Label, metric.Section,
            SmallGroupSuppression.Protect(metric.AsOfRefresh
                ? MeasureStatus(snapshot.Status, filter, metric.Key)
                : cells.Measure(count => count.Metric == metric.Key)), metric.AsOfRefresh)).ToArray();

        var weeks = Weeks(snapshot, filter);
        var trends = Metrics.Where(metric => !metric.AsOfRefresh).Select(metric =>
        {
            var points = SmallGroupSuppression.ProtectSeries(weeks.Select(week => cells.Measure(count =>
                count.Metric == metric.Key && WeekStart(count.Day) == week)).ToArray());
            return new ParticipationTrend(metric.Key, metric.Label,
                weeks.Select((week, index) => new TrendPoint(week, points[index])).ToArray());
        }).ToArray();

        var registrations = SmallGroupSuppression.ProtectSeries(snapshot.Events.Select(item => cells.Measure(count =>
            count.Metric == "eventRegistrations" && count.EventId == item.EventId)).ToArray());
        var attendance = SmallGroupSuppression.ProtectSeries(snapshot.Events.Select(item => cells.Measure(count =>
            count.Metric == "eventAttendance" && count.EventId == item.EventId)).ToArray());
        var events = snapshot.Events.Select((item, index) => new EventParticipation(item.EventId, item.Title,
            item.StartsAt, registrations[index], attendance[index])).ToArray();

        var ratings = Ratings.Select(rating => Rate(snapshot.Ratings, filter, rating.Key, rating.Label)).ToArray();

        return new ParticipationReport(scope, snapshot.RefreshedAt, snapshot.Trigger, filter, metrics, trends, events,
            ratings);
    }

    internal static readonly (string Key, string Label)[] Ratings =
    [
        ("meetingValue", "Meeting value (mentee check-in surveys)"),
        ("eventQuality", "Event quality (event surveys)"),
        ("programRating", "Program rating (program-completion surveys)")
    ];

    private static FeedbackRating Rate(SnapshotRating[] ratings, ParticipationFilter filter, string key, string label)
    {
        int responses = 0, excluded = 0, total = 0;
        foreach (var rating in ratings.Where(rating => rating.Metric == key))
        {
            if (filter.Includes(rating.Role, rating.Day))
            {
                responses += rating.Responses;
                total += rating.Total;
            }
            else
            {
                excluded += rating.Responses;
            }
        }

        var count = SmallGroupSuppression.Protect(new CellMeasure(responses, excluded));
        decimal? average = count.Suppressed || responses == 0
            ? null
            : Math.Round((decimal)total / responses, 1, MidpointRounding.AwayFromZero);
        return new FeedbackRating(key, label, count, average);
    }

    private static CellMeasure MeasureStatus(SnapshotStatus[] status, ParticipationFilter filter, string metric)
    {
        var rows = status.Where(row => row.Metric == metric).ToArray();
        var filtered = rows.Where(row => filter.IncludesRole(row.Role)).Sum(row => row.Count);
        return new CellMeasure(filtered, rows.Sum(row => row.Count) - filtered);
    }

    internal static DateOnly WeekStart(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    // Weeks run from the filter start (or the earliest activity) to the filter end (or the refresh date).
    private static DateOnly[] Weeks(ParticipationSnapshot snapshot, ParticipationFilter filter)
    {
        var refreshedOn = DateOnly.FromDateTime(snapshot.RefreshedAt.UtcDateTime);
        var last = WeekStart(filter.To is { } to && to < refreshedOn ? to : refreshedOn);
        var earliest = snapshot.Counts.Length == 0 ? refreshedOn : snapshot.Counts.Min(count => count.Day);
        var first = WeekStart(filter.From ?? earliest);
        var limit = last.AddDays(-7 * (MaxTrendWeeks - 1));
        if (first < limit)
            first = limit;
        var weeks = new List<DateOnly>();
        for (var week = first; week <= last; week = week.AddDays(7))
            weeks.Add(week);
        return weeks.ToArray();
    }

    /// <summary>
    /// Counts one report cell under the filter and against the same cell without filters, so suppression can tell
    /// when the participants a filter leaves out are themselves a small group.
    /// </summary>
    private sealed class CellCounter(SnapshotCount[] counts, ParticipationFilter filter)
    {
        internal CellMeasure Measure(Func<SnapshotCount, bool> cell)
        {
            var unfiltered = 0;
            var filtered = 0;
            foreach (var count in counts.Where(cell))
            {
                unfiltered += count.Count;
                if (filter.Includes(count))
                    filtered += count.Count;
            }

            return new CellMeasure(filtered, unfiltered - filtered);
        }
    }
}
