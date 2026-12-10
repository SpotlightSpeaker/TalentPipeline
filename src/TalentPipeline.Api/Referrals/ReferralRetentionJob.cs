using Hangfire;

namespace TalentPipeline.Referrals;

/// <summary>
/// Closes requests whose mentor assignment ended and deletes referral resumes 90 days (configurable) after their
/// request closed. Every run only touches rows not yet settled, so retries and overlapping runs are safe.
/// </summary>
public sealed class ReferralRetentionJob(ReferralStore store, ILogger<ReferralRetentionJob> logger)
{
    internal const string RecurringJobId = "referral-attachment-retention";

    [AutomaticRetry(Attempts = 3)]
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var deleted = await store.ApplyRetentionAsync(cancellationToken);
        if (deleted != 0)
            logger.LogInformation("Referral retention deleted {Count} attachments", deleted);
    }
}
