using System.ComponentModel.DataAnnotations;
using TalentPipeline.Matching;

namespace TalentPipeline.Offboarding;

// An open reassignment case in the administrator's list. A case is overdue once it stays open past DueAt.
public sealed record OpenReassignmentCase(Guid CaseId, Guid AssignmentId, string MenteeName, string DepartingMentorName,
    DateTimeOffset OpenedAt, DateTimeOffset DueAt, bool IsOverdue, int RecommendationRequests);

// The administrator's view of one case. Ranking is the case's latest replacement ranking. Mentors the mentee asked
// to replace are listed in RecommendationRequests; they stay in later rankings (without taking one of the three
// places) and the administrator may still choose them. Handover.PrivateNotes never
// reaches the new mentor. StaffRecipients are the staff who can be copied on the transfer notice.
public sealed record ReassignmentCaseDetail(Guid CaseId, Guid AssignmentId, Guid MenteeProfileId, string MenteeName,
    Guid DepartingMentorId, string DepartingMentorName, DateTimeOffset OpenedAt, DateTimeOffset DueAt, bool IsOverdue,
    DateTimeOffset? ClosedAt, MentorRankingSnapshot? Ranking, RecommendationRequest[] RecommendationRequests,
    ReassignmentHandover Handover, StaffRecipient[] StaffRecipients, CompletedTransfer? Transfer);

public sealed record RecommendationRequest(Guid MentorId, string MentorName, string? Concern, DateTimeOffset RequestedAt);

// Goals start from the mentee's approved career goals until the administrator saves the handover.
public sealed record ReassignmentHandover(string Goals, string? AgreedNextActions, string? Notes, string? PrivateNotes,
    DateTimeOffset? ApprovedAt);

public sealed record StaffRecipient(Guid UserId, string UserName, string Role);

public sealed record CompletedTransfer(Guid AssignmentId, Guid MentorId, string MentorName, DateTimeOffset TransferredAt);

// Saving the handover withdraws any earlier approval unless Approve is set again. Approval needs goals, agreed next
// actions, and handover notes.
public sealed record HandoverDraft(
    [property: StringLength(2000)] string? Goals,
    [property: StringLength(2000)] string? AgreedNextActions,
    [property: StringLength(4000)] string? Notes,
    [property: StringLength(4000)] string? PrivateNotes,
    bool Approve);

// CopyStaffIds are the staff explicitly selected to receive a copy of the transfer notice.
public sealed record TransferRequest(Guid RankingId, Guid MentorId,
    [property: StringLength(1000)] string? Reason, Guid[]? CopyStaffIds);

// The mentee's view of an open case: the replacement currently recommended to them, if any.
public sealed record MenteeReassignment(bool IsOpen, DateTimeOffset? OpenedAt, RecommendedReplacement? Recommendation);

public sealed record RecommendedReplacement(Guid MentorId, string MentorName);

// MentorId is the recommendation the mentee is asking to replace, so a stale page cannot decline a different mentor.
public sealed record DifferentRecommendationRequest(Guid MentorId, [property: StringLength(1000)] string? Concern);

// What the new mentor receives after a transfer. Private notes and the departing mentor's reason are never included.
public sealed record MenteeHandover(Guid AssignmentId, string MenteeName, DateTimeOffset StartedAt, string Goals,
    string AgreedNextActions, string Notes);
