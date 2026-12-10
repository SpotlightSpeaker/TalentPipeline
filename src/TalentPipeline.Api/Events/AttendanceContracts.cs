using System.ComponentModel.DataAnnotations;

namespace TalentPipeline.Events;

public sealed record AttendanceRoster(string EventTitle, DateTimeOffset OpensAt, DateTimeOffset ClosesAt,
    AttendanceRegistrant[] Attendees);

public sealed record AttendanceRegistrant(Guid RegistrationId, string? Username, string Modality, DateTimeOffset? RecordedAt);

public sealed record ManualAttendanceRequest(Guid RegistrationId);

public sealed record CheckInPass(string Token);

public sealed record ScanAttendanceRequest([property: Required, StringLength(256)] string Token);

public sealed record AttendanceResult(Guid RegistrationId, string? Username, string Modality,
    DateTimeOffset RecordedAt, bool AlreadyRecorded);

internal enum AttendanceStatus
{
    Recorded,
    EventUnavailable,
    RegistrationUnavailable,
    WindowClosed
}

internal sealed record AttendanceAction(AttendanceStatus Status, AttendanceResult? Result = null);
