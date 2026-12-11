using System.ComponentModel.DataAnnotations;

namespace TalentPipeline.Offboarding;

// Change is Leave, Withdrawal, Completion, or Return (from leave). Reason is visible only to IBM Program Administrators.
// StartDate and ExpectedReturnDate are optional and only meaningful for Leave requests.
public sealed record ParticipationChangeRequest(
    [property: Required] string? Change,
    [property: StringLength(1000)] string? Reason,
    DateOnly? StartDate,
    DateOnly? ExpectedReturnDate);

// Status is the mentor's derived status. Change is the open participation change, if any.
public sealed record MentorParticipation(string Status, string? Change, DateTimeOffset? ReportedAt);

// A mentor who is InActive with an open participation change or current mentees. Reason is the private reason given
// with the open change.
public sealed record OffboardingMentor(Guid MentorId, string MentorName, string Status, string? Change, string? Reason,
    DateTimeOffset? ReportedAt, AffectedMentee[] AffectedMentees);

public sealed record AffectedMentee(Guid AssignmentId, Guid MenteeProfileId, string MenteeName,
    DateTimeOffset StartedAt, DateTimeOffset? PausedAt, ReassignmentCaseSummary? ReassignmentCase);

// A case is overdue once it stays open past DueAt, seven days after opening.
public sealed record ReassignmentCaseSummary(Guid CaseId, DateTimeOffset OpenedAt, DateTimeOffset DueAt, bool IsOverdue);
