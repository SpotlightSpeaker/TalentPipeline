namespace TalentPipeline.MenteeProfiles;

public sealed class ResumeExtractionJob
{
    private readonly MenteeProfileStore store;
    private readonly IBobResumeProvider bob;
    private readonly ILogger<ResumeExtractionJob> logger;

    internal ResumeExtractionJob(MenteeProfileStore store, IBobResumeProvider bob,
        ILogger<ResumeExtractionJob> logger)
    {
        this.store = store;
        this.bob = bob;
        this.logger = logger;
    }

    public async Task RunAsync(Guid uploadId, CancellationToken cancellationToken)
    {
        var result = await store.ProcessAsync(uploadId, bob.Version, ExtractAsync, cancellationToken);
        if (result is { } outcome)
            logger.LogInformation("Resume extraction {UploadId} using {EngineVersion} completed with {Outcome}",
                uploadId, bob.Version, outcome.FailureReason ?? "ReadyForReview");
    }

    public async Task RecoverAsync(CancellationToken cancellationToken)
    {
        foreach (var uploadId in await store.FindInterruptedUploadsAsync(cancellationToken))
            await RunAsync(uploadId, cancellationToken);
    }

    private async Task<ResumeExtraction> ExtractAsync(string format, byte[] bytes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var input = ResumeTextReader.Read(format, bytes);
        if (input.Text is null)
            return new(null, input.FailureReason);

        var safe = ResumeRedaction.ProjectProfessionalEvidence(input.Text);
        if (!safe.HasEvidence)
            return new(null, "NoSafeProfessionalEvidence");

        MenteeProfessionalEvidence extracted;
        try
        {
            extracted = await bob.ExtractAsync(safe, cancellationToken);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is not OutOfMemoryException)
        {
            // Settle the upload instead of rethrowing: a rethrow rolls back processing, keeps the encrypted
            // resume, and the recovery job would retry it indefinitely. Log only the exception type, because
            // provider messages could contain resume input or output.
            logger.LogWarning("Resume extraction provider {EngineVersion} failed with {ErrorType}",
                bob.Version, error.GetType().Name);
            return new(null, "ProcessingFailed");
        }
        var draft = ResumeRedaction.ValidateEvidence(extracted);
        return draft is null ? new(null, "NoSafeProfessionalEvidence") : new(draft, null);
    }
}
