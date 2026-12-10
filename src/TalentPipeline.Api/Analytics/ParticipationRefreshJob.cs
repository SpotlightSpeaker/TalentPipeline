using Hangfire;
using TalentPipeline.Identity;

namespace TalentPipeline.Analytics;

/// <summary>
/// Daily participation refresh. Each run writes a complete snapshot in one transaction, so a retry after a failure
/// either replaces nothing (the failed run left no snapshot) or records the same figures again.
/// </summary>
public sealed class ParticipationRefreshJob(ParticipationStore store, PilotInstitution institution)
{
    internal const string RecurringJobId = "participation-analytics-daily";

    [AutomaticRetry(Attempts = 3)]
    public Task RunScheduledAsync(CancellationToken cancellationToken) =>
        store.RefreshAsync(institution.Id, "Scheduled", cancellationToken);
}

public static class ParticipationRefreshSchedule
{
    public static void AddParticipationAnalytics(this IServiceCollection services)
    {
        services.AddScoped<ParticipationStore>();
        services.AddScoped<ParticipationRefreshJob>();
        services.AddScoped<AnalyticsSummaries>();
        services.AddSingleton<IBobAnalyticsSummaryProvider, DeterministicBobAnalyticsSummaryProvider>();
    }

    public static void ScheduleParticipationRefresh(this WebApplication app) =>
        app.Services.GetRequiredService<IRecurringJobManager>().AddOrUpdate<ParticipationRefreshJob>(
            ParticipationRefreshJob.RecurringJobId, job => job.RunScheduledAsync(CancellationToken.None), Cron.Daily());
}
