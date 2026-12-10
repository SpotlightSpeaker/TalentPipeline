namespace TalentPipeline.MenteeProfiles;

public interface IBobResumeProvider
{
    string Version { get; }

    Task<MenteeProfessionalEvidence> ExtractAsync(MenteeProfessionalEvidence redactedEvidence,
        CancellationToken cancellationToken);
}

internal sealed class DeterministicBobResumeProvider : IBobResumeProvider
{
    public string Version => "deterministic-resume-v1";

    public Task<MenteeProfessionalEvidence> ExtractAsync(MenteeProfessionalEvidence redactedEvidence,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(redactedEvidence);
    }
}
