using System.Globalization;
using Dapper;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Analytics;

/// <summary>
/// Bob's standard dashboard summary. A configured model receives only the aggregates the administrator can see in the
/// report for the same filter: figures withheld by the small-group rule are left out and only counted, and no
/// participant identity, event title, or individual answer is included.
/// </summary>
public interface IBobAnalyticsSummaryProvider
{
    string Version { get; }

    Task<string[]> SummarizeAsync(AnalyticsSummaryInput input, CancellationToken cancellationToken);
}

/// <summary>The visible aggregates of one report. Section names match <see cref="ParticipationMetric.Section"/>.</summary>
public sealed record AnalyticsSummaryInput(string Scope, DateTimeOffset RefreshedAt, ParticipationFilter Filter,
    AnalyticsFigure[] Figures, int WithheldCount);

/// <summary>
/// One visible aggregate. Kind is "count" for a headline count, "responses" for the number of survey responses to a
/// rating question, and "average" for that question's average answer from 1 to 5.
/// </summary>
public sealed record AnalyticsFigure(string Section, string Key, string Label, string Kind, decimal Value,
    bool AsOfRefresh);

// AiGenerated is always true: the page labels the summary as AI-generated.
public sealed record AnalyticsSummary(Guid Id, bool AiGenerated, string ModelVersion, DateTimeOffset RefreshedAt,
    ParticipationFilter Filter, string[] Highlights, int FigureCount, int WithheldCount, DateTimeOffset CreatedAt);

/// <summary>Writes the summary from the figures alone, so demos and tests need no model.</summary>
internal sealed class DeterministicBobAnalyticsSummaryProvider : IBobAnalyticsSummaryProvider
{
    private static readonly (string Section, string Title)[] Sections =
    [
        ("participation", "Participation"), ("pipeline", "Applications and referrals"),
        ("engagement", "Engagement"), ("reassignment", "Reassignment")
    ];

    public string Version => "deterministic-analytics-summary-v1";

    public Task<string[]> SummarizeAsync(AnalyticsSummaryInput input, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var lines = new List<string>();
        foreach (var (section, title) in Sections)
        {
            var active = input.Figures.Where(figure => figure.Section == section && figure.Kind == "count" && figure.Value > 0)
                .Select(figure => $"{figure.Label} {Number(figure.Value)}").ToArray();
            if (active.Length != 0)
                lines.Add($"{title}: {string.Join("; ", active)}.");
        }

        foreach (var average in input.Figures.Where(figure => figure.Kind == "average"))
        {
            var responses = input.Figures.Single(figure => figure.Kind == "responses" && figure.Key == average.Key);
            lines.Add($"{average.Label} averages {Number(average.Value)} out of 5 from {Number(responses.Value)} responses.");
        }

        if (input.Figures.SingleOrDefault(figure => figure.Key == "overdueReassignments") is { Value: > 0 } overdue)
            lines.Add($"{Number(overdue.Value)} open reassignment cases are past the seven-day target and need follow-up.");
        if (lines.Count == 0)
            lines.Add("No activity is visible for this filter.");
        if (input.WithheldCount == 1)
            lines.Add("1 figure is withheld because it describes fewer than five participants.");
        else if (input.WithheldCount > 1)
            lines.Add($"{input.WithheldCount} figures are withheld because they describe fewer than five participants.");
        return Task.FromResult(lines.ToArray());
    }

    private static string Number(decimal value) => value.ToString("0.#", CultureInfo.InvariantCulture);
}

public sealed class AnalyticsSummaries(SqlConnectionFactory connections, IBobAnalyticsSummaryProvider provider,
    TimeProvider clock)
{
    /// <summary>Summarizes a report as the administrator sees it. Returns null when the report has not been refreshed.</summary>
    internal async Task<AnalyticsSummary?> CreateAsync(ParticipationReport report, Guid institutionId,
        Guid administratorId, CancellationToken cancellationToken)
    {
        if (report.RefreshedAt is not { } refreshedAt)
            return null;

        var input = Visible(report, refreshedAt);
        // The model call happens outside any database transaction.
        var highlights = await provider.SummarizeAsync(input, cancellationToken);
        var summary = new AnalyticsSummary(Guid.NewGuid(), true, provider.Version, refreshedAt, report.Filter, highlights,
            input.Figures.Length, input.WithheldCount, clock.GetUtcNow());

        await using var connection = await connections.OpenAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT dbo.AnalyticsSummaries (Id, CreatedAt, RequestedBy, InstitutionId, RefreshedAt, RoleFilter, FromFilter,
                ToFilter, ModelVersion, FigureCount, WithheldCount)
            VALUES (@Id, @CreatedAt, @administratorId, @institutionId, @RefreshedAt, @Role, @From, @To, @ModelVersion,
                @FigureCount, @WithheldCount);
            """, new
        {
            summary.Id, summary.CreatedAt, administratorId, institutionId, summary.RefreshedAt, report.Filter.Role,
            From = report.Filter.From?.ToDateTime(TimeOnly.MinValue), To = report.Filter.To?.ToDateTime(TimeOnly.MinValue),
            summary.ModelVersion, summary.FigureCount, summary.WithheldCount
        }, cancellationToken: cancellationToken));
        return summary;
    }

    internal static AnalyticsSummaryInput Visible(ParticipationReport report, DateTimeOffset refreshedAt)
    {
        var figures = new List<AnalyticsFigure>();
        var withheld = 0;
        foreach (var metric in report.Metrics)
        {
            if (metric.Count is { Suppressed: false, Value: { } value })
                figures.Add(new(metric.Section, metric.Key, metric.Label, "count", value, metric.AsOfRefresh));
            else
                withheld++;
        }

        foreach (var rating in report.Ratings)
        {
            if (rating.Responses is not { Suppressed: false, Value: { } responses })
            {
                withheld++;
                continue;
            }

            figures.Add(new("feedback", rating.Key, rating.Label, "responses", responses, false));
            if (rating.Average is { } average)
                figures.Add(new("feedback", rating.Key, rating.Label, "average", average, false));
        }

        return new AnalyticsSummaryInput(report.Scope, refreshedAt, report.Filter, figures.ToArray(), withheld);
    }
}
