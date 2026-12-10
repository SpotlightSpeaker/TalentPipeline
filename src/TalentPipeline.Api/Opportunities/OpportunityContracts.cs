
namespace TalentPipeline.Opportunities;

public sealed record PublishOpportunityRequest(
    string Title, string Type, string PostingUrl, string? BusinessUnit, string? Location, string? WorkMode,
    string? Term, DateOnly? Deadline, string? RequisitionId, string? Description, string[]? InterestTags,
    string[]? RequiredQualifications, string[]? PreferredQualifications);

public sealed record OpportunityQualification(string Label, string Priority, bool NeedsReview, bool IsConfirmed);

public sealed record OpportunityPosting(
    Guid Id, string Title, string Type, string PostingUrl, string BusinessUnit, string Location, string? WorkMode,
    string Term, DateOnly? Deadline, string? RequisitionId, string Description, string[] InterestTags,
    OpportunityQualification[] Qualifications, string Source, bool IsExternal, string Status, long Version, DateTimeOffset CreatedAt);

public sealed record OpportunityBoardQuery(string? Search, string? Type, string? Location, string? WorkMode,
    string? Term, string? InterestTag, DateOnly? DeadlineBefore, string? Sort);

/// <param name="ExistingOpportunityId">For a duplicate, the posting the mentee can already see.</param>
public sealed record OpportunityError(string Message, Guid? ExistingOpportunityId = null);

public sealed record ConfirmOpportunitySubmissionRequest(bool Submitted);

public sealed record OpportunityApplicationHistoryEntry(string Status, DateTimeOffset OccurredAt);

public sealed record OpportunityApplication(Guid Id, OpportunityPosting Posting, string Status,
    DateTimeOffset? AppliedAt, DateTimeOffset UpdatedAt, OpportunityApplicationHistoryEntry[] History);

public sealed record DraftPrivatePostingRequest(string PostingUrl, string Description);

/// <summary>Bob's unconfirmed qualifications for a private posting, for the mentee to correct before saving.</summary>
public sealed record PrivatePostingDraft(bool IsExternal, OpportunityQualification[] Qualifications, string[] Vocabulary,
    string ExtractorVersion);

public sealed record SavePrivatePostingRequest(
    string Title, string Type, string PostingUrl, string Description, string? BusinessUnit, string? Location,
    string? WorkMode, string? Term, DateOnly? Deadline, string? RequisitionId,
    string[]? RequiredQualifications, string[]? PreferredQualifications);
