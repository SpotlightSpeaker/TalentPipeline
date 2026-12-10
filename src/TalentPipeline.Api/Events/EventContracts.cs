using System.ComponentModel.DataAnnotations;

namespace TalentPipeline.Events;

public sealed record EventDetails(
    [property: Required, StringLength(160)] string Title,
    [property: Required, StringLength(2000)] string Description,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string? Format = null,
    [property: Range(1, 100_000)] int? InPersonCapacity = null,
    [property: Range(1, 100_000)] int? VirtualCapacity = null) : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (StartsAt == default)
            yield return new ValidationResult("Enter a start time.", [nameof(StartsAt)]);
        if (EndsAt <= StartsAt)
            yield return new ValidationResult("The end time must be after the start time.", [nameof(EndsAt)]);
        if (Format is not (null or EventFormat.InPerson or EventFormat.Virtual or EventFormat.Hybrid))
            yield return new ValidationResult("Choose in-person, virtual, or hybrid.", [nameof(Format)]);
        if (Format == EventFormat.InPerson && VirtualCapacity.HasValue)
            yield return new ValidationResult("An in-person event has no virtual places.", [nameof(VirtualCapacity)]);
        if (Format == EventFormat.Virtual && InPersonCapacity.HasValue)
            yield return new ValidationResult("A virtual event has no in-person places.", [nameof(InPersonCapacity)]);
    }
}

/// <summary>The participant's current place: registered, or waitlisted at a position in the chosen format.</summary>
public sealed record EventRegistration(string Status, string AttendanceFormat, int? WaitlistPosition);

/// <summary>
/// An event as a participant or administrator sees it. A null capacity or seats-left value means no limit.
/// Participant fields are null in administrator views.
/// </summary>
public sealed record PilotEvent(Guid Id, string Title, string Description, DateTimeOffset StartsAt,
    DateTimeOffset EndsAt, string Status, string? RegistrationStatus, string Format, Guid? RegistrationId,
    int? InPersonCapacity, int? VirtualCapacity, int? InPersonSeatsLeft, int? VirtualSeatsLeft,
    string? AttendanceFormat, int? WaitlistPosition);

public static class EventFormat
{
    public const string InPerson = "InPerson";
    public const string Virtual = "Virtual";
    public const string Hybrid = "Hybrid";

    public static bool Offers(string eventFormat, string attendanceFormat) =>
        attendanceFormat is InPerson or Virtual && (eventFormat == Hybrid || eventFormat == attendanceFormat);
}
