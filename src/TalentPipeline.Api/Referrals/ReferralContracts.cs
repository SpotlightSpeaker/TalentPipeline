using TalentPipeline.Opportunities;

namespace TalentPipeline.Referrals;

/// <summary>
/// The Match Factor the mentee shared with a request, captured when the request was sent: qualification labels by
/// outcome, without the profile evidence behind them.
/// </summary>
/// <param name="Status">available or unavailable.</param>
public sealed record ReferralMatchFactorSummary(string Status, int? Percentage, string[] Matched, string[] Partial,
    string[] Missing, string[] Unverified, string? UnavailableReason, string FormulaVersion);

/// <param name="IsAvailable">False once the mentee removed the file or the retention period deleted it.</param>
/// <param name="DeletionReason">mentee or retention.</param>
/// <param name="DeleteAfter">When the file is deleted, 90 days after the request closed by default.</param>
public sealed record ReferralAttachmentInfo(string FileFormat, int SizeBytes, DateTimeOffset UploadedAt, bool IsAvailable,
    DateTimeOffset? DeletedAt, string? DeletionReason, DateTimeOffset? DeleteAfter);

/// <param name="Event">requested, more_info_requested, info_provided, approved, declined, referral_submitted,
/// withdrawn, mentor_access_ended, or attachment_deleted.</param>
/// <param name="Status">The request status after the event.</param>
/// <param name="Message">The mentee's note or reply, the mentor's question or encouraging message, or a decline reason.</param>
public sealed record ReferralHistoryEntry(string Event, string Status, string? Message, DateTimeOffset OccurredAt);

/// <param name="Status">pending, more_info_requested, approved, referral_submitted, declined, withdrawn, or expired.</param>
/// <param name="MentorHasAccess">True while the request is open and the mentor is still the current mentor.</param>
public sealed record MenteeReferral(Guid Id, Guid OpportunityId, string OpportunityTitle, string Status, string Note,
    string? DeclineReason, ReferralMatchFactorSummary MatchFactor, ReferralAttachmentInfo Attachment, string MentorName,
    bool MentorHasAccess, DateTimeOffset CreatedAt, DateTimeOffset? ClosedAt, ReferralHistoryEntry[] History);

/// <param name="OpenLimit">The most open requests a mentee can have at once.</param>
public sealed record MenteeReferralOverview(bool HasCurrentMentor, string? CurrentMentorName, int OpenLimit, int OpenCount,
    MenteeReferral[] Requests);

/// <summary>
/// A request in the mentor's inbox. The posting, note, Match Factor, and resume are shared only while the request
/// is open; a closed request keeps its status history. JobTitle and RequisitionId are always present so a mentor
/// can identify the role after the request closes.
/// </summary>
public sealed record MentorReferral(Guid Id, string MenteeName, string Status, string? DeclineReason,
    DateTimeOffset CreatedAt, DateTimeOffset? ClosedAt, string JobTitle, string? RequisitionId,
    OpportunityPosting? Posting, string? Note,
    ReferralMatchFactorSummary? MatchFactor, ReferralAttachmentInfo? Attachment, ReferralHistoryEntry[] History);

/// <param name="Reason">Optional: not_a_good_fit_yet, outside_my_area, or cannot_refer_for_this_team.</param>
/// <param name="Message">An optional encouraging message for the mentee.</param>
public sealed record DeclineReferralRequest(string? Reason, string? Message);

public sealed record ReferralMessageRequest(string Message);

public sealed record ReferralError(string Message);
