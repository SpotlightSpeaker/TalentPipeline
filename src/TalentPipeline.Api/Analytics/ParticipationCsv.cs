using System.Globalization;
using System.Text;

namespace TalentPipeline.Analytics;

/// <summary>Writes a participation report as CSV, so the export carries exactly the figures the dashboard shows.</summary>
internal static class ParticipationCsv
{
    internal static string Write(ParticipationReport report)
    {
        var csv = new StringBuilder();
        Row(csv, "Section", "Key", "Label", "Period", "Value");
        Row(csv, "report", "scope", "Scope", "", report.Scope);
        Row(csv, "report", "refreshedAt", "Last successful refresh", "", Format(report.RefreshedAt));
        Row(csv, "filter", "role", "Participant role", "", report.Filter.Role ?? "All");
        Row(csv, "filter", "from", "From", "", Format(report.Filter.From));
        Row(csv, "filter", "to", "To", "", Format(report.Filter.To));
        foreach (var metric in report.Metrics)
            Row(csv, "metric", metric.Key, metric.Label, metric.AsOfRefresh ? "as of refresh" : "", Format(metric.Count));
        foreach (var rating in report.Ratings)
        {
            Row(csv, "rating-responses", rating.Key, rating.Label, "", Format(rating.Responses));
            Row(csv, "rating-average", rating.Key, rating.Label, "", rating.Responses.Suppressed
                ? Format(rating.Responses)
                : rating.Average?.ToString("0.0", CultureInfo.InvariantCulture) ?? "");
        }
        foreach (var trend in report.Trends)
        foreach (var point in trend.Points)
            Row(csv, "trend", trend.Key, trend.Label, Format(point.WeekStart), Format(point.Count));
        foreach (var item in report.Events)
        {
            Row(csv, "event-registrations", item.EventId.ToString(), item.Title, Format(item.StartsAt),
                Format(item.Registrations));
            Row(csv, "event-attendance", item.EventId.ToString(), item.Title, Format(item.StartsAt),
                Format(item.Attendance));
        }

        return csv.ToString();
    }

    private static string Format(ReportCount count) =>
        count.Value?.ToString(CultureInfo.InvariantCulture) ?? $"<{SmallGroupSuppression.Threshold}";

    private static string Format(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";

    private static string Format(DateTimeOffset? time) => time?.ToString("O", CultureInfo.InvariantCulture) ?? "";

    private static void Row(StringBuilder csv, params string[] fields)
    {
        csv.AppendJoin(',', fields.Select(Escape));
        csv.Append("\r\n");
    }

    // Spreadsheet apps run cells that start with a formula character, so those are prefixed with an apostrophe.
    private static string Escape(string field)
    {
        if (field.Length > 0 && field[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            field = "'" + field;
        return field.AsSpan().IndexOfAny(",\"\r\n") >= 0 || field.StartsWith('\'')
            ? "\"" + field.Replace("\"", "\"\"") + "\""
            : field;
    }
}
