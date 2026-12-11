using System.ComponentModel.DataAnnotations;

namespace TalentPipeline.Identity;

public sealed record RegistrationRequest(
    [property: Required, StringLength(64)] string FirstName,
    [property: Required, StringLength(64)] string LastName,
    [property: StringLength(64)] string? Username,
    [property: Required, EmailAddress, StringLength(254)] string RecoveryEmail,
    [property: Required, StringLength(128)] string Password,
    [property: Required, StringLength(128)] string ConfirmPassword,
    [property: Required] string Role);

public sealed record LoginRequest(
    [property: Required, StringLength(254)] string Login,
    [property: Required, StringLength(128)] string Password);

public sealed record RegistrationResponse(Guid UserId);

public sealed record ParticipantSession(Guid UserId, string Username, string DisplayName, string Role,
    Guid InstitutionId, string InstitutionName, string DashboardRoute, bool MustChangePassword);

public sealed record PasswordRecoveryRequest(
    [property: Required, StringLength(254)] string Login);

public sealed record PasswordResetRequest(
    [property: Required] Guid UserId,
    [property: Required, StringLength(2048)] string Token,
    [property: Required, StringLength(128)] string NewPassword,
    [property: Required, StringLength(128)] string ConfirmPassword);

public sealed record ChangePasswordRequest(
    [property: Required, StringLength(128)] string CurrentPassword,
    [property: Required, StringLength(128)] string NewPassword,
    [property: Required, StringLength(128)] string ConfirmPassword);

public sealed record RoleDashboard(string Title, string InstitutionName);
