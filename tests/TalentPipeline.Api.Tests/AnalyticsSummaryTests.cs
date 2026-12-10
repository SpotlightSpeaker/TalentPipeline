using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using TalentPipeline.Analytics;
using static TalentPipeline.Api.Tests.ParticipationAnalyticsTests;

namespace TalentPipeline.Api.Tests;

public sealed class AnalyticsSummaryTests
{
    private const string ReportPath = "/api/analytics/participation";

    [Fact]
    public async Task The_summary_receives_only_the_aggregates_the_administrator_can_see_under_the_filter()
    {
        await using var application = new RecordingApplication();
        using var admin = await SignInAsync(application, "UniversityAdministrator");
        using (var unrefreshed = await admin.PostAsync(ReportPath + "/summary", null))
            Assert.Equal(HttpStatusCode.Conflict, unrefreshed.StatusCode);
        Assert.Empty(application.Summaries.Received);

        var students = await RegisterAsync(application, "Student", 6);
        await RegisterAsync(application, "Mentor", 2);
        await ReadSuccessAsync(await admin.PostAsync(ReportPath + "/refresh", null));

        var report = await admin.GetFromJsonAsync<JsonElement>(ReportPath + "?role=Student");
        var summary = await ReadSuccessAsync(await admin.PostAsync(ReportPath + "/summary?role=Student", null));

        var input = Assert.Single(application.Summaries.Received);
        Assert.Equal("Student", input.Filter.Role);
        Assert.Equal(report.GetProperty("refreshedAt").GetDateTimeOffset(), input.RefreshedAt);
        // Six students against eight participants is withheld, so the model never sees it.
        Assert.Null(Metric(report, "registeredParticipants"));
        Assert.DoesNotContain(input.Figures, figure => figure.Key == "registeredParticipants");
        var visible = report.GetProperty("metrics").EnumerateArray()
            .Where(metric => !metric.GetProperty("count").GetProperty("suppressed").GetBoolean())
            .Select(metric => (metric.GetProperty("key").GetString()!, (decimal)CountValue(metric.GetProperty("count"))!))
            .ToArray();
        Assert.Equal(visible, input.Figures.Where(figure => figure.Kind == "count")
            .Select(figure => (figure.Key, figure.Value)).ToArray());
        var withheld = report.GetProperty("metrics").EnumerateArray()
            .Count(metric => metric.GetProperty("count").GetProperty("suppressed").GetBoolean());
        Assert.Equal(withheld, input.WithheldCount);
        Assert.Equal(new[] { "meetingValue", "eventQuality", "programRating" },
            input.Figures.Where(figure => figure.Kind == "responses").Select(figure => figure.Key).ToArray());
        Assert.DoesNotContain(input.Figures, figure => figure.Kind == "average");

        // Identities never leave the application.
        var sent = JsonSerializer.Serialize(input);
        foreach (var student in students)
        {
            var name = (await student.GetFromJsonAsync<JsonElement>("/api/identity/session")).GetProperty("username")
                .GetString()!;
            Assert.DoesNotContain(name, sent);
        }

        Assert.True(summary.GetProperty("aiGenerated").GetBoolean());
        Assert.Equal("recording-analytics-v1", summary.GetProperty("modelVersion").GetString());
        Assert.Equal(["Recorded highlight"], summary.GetProperty("highlights").EnumerateArray()
            .Select(item => item.GetString()));
        Assert.Equal(withheld, summary.GetProperty("withheldCount").GetInt32());
        Assert.Equal("Student", summary.GetProperty("filter").GetProperty("role").GetString());
    }

    [Fact]
    public async Task The_deterministic_provider_summarizes_visible_figures_and_notes_what_is_withheld()
    {
        await using var application = new PilotApplication();
        using var admin = await SignInAsync(application, "IbmProgramAdministrator");
        await RegisterAsync(application, "Student", 6);
        await RegisterAsync(application, "Mentor", 2);
        await ReadSuccessAsync(await admin.PostAsync(ReportPath + "/refresh", null));

        var summary = await ReadSuccessAsync(await admin.PostAsync(ReportPath + "/summary", null));
        Assert.Equal("deterministic-analytics-summary-v1", summary.GetProperty("modelVersion").GetString());
        var highlights = summary.GetProperty("highlights").EnumerateArray().Select(item => item.GetString()!).ToArray();
        Assert.Contains("Participation: Registered participants 8.", highlights);
        Assert.DoesNotContain(highlights, line => line.StartsWith("Engagement", StringComparison.Ordinal));

        var students = await ReadSuccessAsync(await admin.PostAsync(ReportPath + "/summary?role=Student", null));
        var studentLines = students.GetProperty("highlights").EnumerateArray().Select(item => item.GetString()!).ToArray();
        Assert.DoesNotContain(studentLines, line => line.Contains("Registered participants", StringComparison.Ordinal));
        Assert.Contains(studentLines, line => line.EndsWith("figure is withheld because it describes fewer than five participants.", StringComparison.Ordinal));

        using (var invalid = await admin.PostAsync(ReportPath + "/summary?role=Administrator", null))
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        foreach (var role in new[] { "Student", "Mentor" })
        {
            using var participant = await SignInAsync(application, role);
            using var denied = await participant.PostAsync(ReportPath + "/summary", null);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }
    }

    private sealed class RecordingApplication : PilotApplication
    {
        internal RecordingAnalyticsSummaryProvider Summaries { get; } = new();

        protected override void ConfigureServices(IServiceCollection services) =>
            services.AddSingleton<IBobAnalyticsSummaryProvider>(Summaries);
    }

    // Stands in for Bob's configured model and records exactly what would leave the application.
    private sealed class RecordingAnalyticsSummaryProvider : IBobAnalyticsSummaryProvider
    {
        internal ConcurrentQueue<AnalyticsSummaryInput> Received { get; } = new();

        public string Version => "recording-analytics-v1";

        public Task<string[]> SummarizeAsync(AnalyticsSummaryInput input, CancellationToken cancellationToken)
        {
            Received.Enqueue(input);
            return Task.FromResult<string[]>(["Recorded highlight"]);
        }
    }
}
