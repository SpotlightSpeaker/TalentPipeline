namespace TalentPipeline.MenteeProfiles;

public sealed record MenteeProfileResponse(Guid? ProfileId, ApprovedMenteeProfile? Approved, ResumeUploadReview? LatestUpload);

public sealed record ApprovedMenteeProfile(Guid UploadId, DateTimeOffset ApprovedAt, MenteeProfessionalEvidence Evidence);

public sealed record ResumeUploadReview(Guid UploadId, string Status, string? ReplacementReason, int Revision,
    MenteeProfessionalEvidence? Draft, MenteeProfessionalEvidence? AvailableTerms);

public sealed record ResumeDraftRevision(int Revision, MenteeProfessionalEvidence Evidence);
public sealed record ResumeDraftApproval(int Revision);

public sealed record ResumeUploadReceipt(Guid UploadId);

public sealed record MenteeProfessionalEvidence
{
    public string[] Skills { get; init; } = [];
    public string[] CareerGoals { get; init; } = [];
    public string[] ProfessionalBackground { get; init; } = [];
    public string[] Experience { get; init; } = [];
    public string[] Interests { get; init; } = [];
    public string[] Education { get; init; } = [];
    public int? YearsExperience { get; init; }

    internal bool HasEvidence => Skills.Length > 0 || CareerGoals.Length > 0 || ProfessionalBackground.Length > 0
        || Experience.Length > 0 || Interests.Length > 0 || Education.Length > 0 || YearsExperience is not null;
}

internal readonly record struct MenteeProfileOwner(Guid UserId, Guid InstitutionId);

internal readonly record struct ResumeExtraction(MenteeProfessionalEvidence? Draft, string? FailureReason);

internal enum DiscardDraftResult { Success, NoDraft, NoApprovedProfile }
