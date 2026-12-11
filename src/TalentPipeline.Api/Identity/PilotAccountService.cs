using Hangfire;
using Microsoft.AspNetCore.Identity;
using TalentPipeline.Infrastructure;
using TalentPipeline.Notifications;

namespace TalentPipeline.Identity;

public sealed class PilotAccountService(
    UserManager<PilotUser> users,
    SignInManager<PilotUser> signIn,
    IdentityAudit audit,
    PilotInstitution institution,
    PilotAdminHandoff adminHandoff,
    IPilotMailSender mail,
    IBackgroundJobClient jobs,
    IConfiguration configuration,
    ILogger<PilotAccountService> logger)
{
    public async Task<(Guid UserId, IdentityResult Result)> RegisterAsync(RegistrationRequest request)
    {
        if (request.Password != request.ConfirmPassword)
            return (Guid.Empty, IdentityResult.Failed(new IdentityError
            {
                Code = nameof(request.ConfirmPassword),
                Description = "The passwords must match."
            }));

        var role = PilotRoles.All.SingleOrDefault(role => role.Name == request.Role);
        if (role is null)
            return (Guid.Empty, IdentityResult.Failed(new IdentityError
            {
                Code = nameof(request.Role),
                Description = "Choose one of the four pilot roles."
            }));

        var username = request.Username?.Trim();
        if (username?.Contains('@') == true)
            return (Guid.Empty, IdentityResult.Failed(new IdentityError
            {
                Code = nameof(request.Username),
                Description = "Use a username without @, or leave it blank to sign in with your email only."
            }));

        var email = request.RecoveryEmail.Trim();
        var user = new PilotUser
        {
            Id = Guid.NewGuid(),
            InstitutionId = institution.Id,
            Role = role.Name,
            FirstName = request.FirstName.Trim(),
            LastName = request.LastName.Trim(),
            UserName = string.IsNullOrWhiteSpace(username) ? email : username,
            Email = email
        };
        var result = await users.CreateAsync(user, request.Password);
        // Replace the specific "DuplicateUserName" / "DuplicateEmail" errors from Identity with a single
        // neutral message so that sign-up does not confirm whether an account already exists.
        var hasDuplicate = result.Errors.Any(e => e.Code is "DuplicateUserName" or "DuplicateEmail");
        if (hasDuplicate)
        {
            var otherErrors = result.Errors.Where(e => e.Code is not "DuplicateUserName" and not "DuplicateEmail").ToArray();
            var neutralError = new IdentityError
            {
                Code = nameof(request.RecoveryEmail),
                Description = "An account with these details already exists."
            };
            result = IdentityResult.Failed([neutralError, .. otherErrors]);
        }
        return (user.Id, result);
    }

    public async Task<ParticipantSession?> LoginAsync(LoginRequest request, CancellationToken cancellationToken)
    {
        var login = request.Login.Trim();
        var user = login.Contains('@') ? await users.FindByEmailAsync(login) : await users.FindByNameAsync(login);
        var permittedUser = user is not null && user.InstitutionId == institution.Id;
        var result = permittedUser ? await signIn.CheckPasswordSignInAsync(user!, request.Password, lockoutOnFailure: true) : SignInResult.Failed;
        var outcome = result.Succeeded ? "Succeeded" : result.IsLockedOut ? "LockedOut" : "Failed";
        await audit.RecordAsync(user?.Id, "SignIn", outcome, cancellationToken);
        if (!result.Succeeded)
            return null;

        await signIn.SignInAsync(user!, isPersistent: false);
        return BuildSession(user!);
    }

    // Answers the same way, after the same work, whether or not the account exists: the lookup, the reset token, and
    // the email run in a background job, so neither the answer nor its timing reveals an account.
    public void RequestRecovery(PasswordRecoveryRequest request)
    {
        var login = request.Login.Trim();
        jobs.Enqueue<PilotAccountService>(accounts => accounts.SendRecoveryAsync(login, CancellationToken.None));
    }

    // Not retried: a retry could email a second link. The job (which names the login) is deleted if it fails.
    [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Delete)]
    public async Task SendRecoveryAsync(string login, CancellationToken cancellationToken)
    {
        var user = login.Contains('@') ? await users.FindByEmailAsync(login) : await users.FindByNameAsync(login);
        if (user is null || user.InstitutionId != institution.Id)
        {
            await audit.RecordAsync(null, "PasswordRecoveryRequested", "UnknownAccount", cancellationToken);
            return;
        }

        var token = await users.GeneratePasswordResetTokenAsync(user);
        var link = PublicLinks.To(configuration, $"/reset-password?user={user.Id}&token={Uri.EscapeDataString(token)}");
        var outcome = "Sent";
        try
        {
            await mail.SendAsync(new PilotMail(user.Email!, "Reset your Talent Pipeline password", $"""
                We received a request to reset the password for {user.UserName}.

                Choose a new password here: {link}

                This link expires in 30 minutes and can be used once. If you did not ask for this, ignore this email.
                """), cancellationToken);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogError(error, "Unable to deliver the password recovery email for account {UserId}.", user.Id);
            outcome = "DeliveryFailed";
        }

        await audit.RecordAsync(user.Id, "PasswordRecoveryRequested", outcome, cancellationToken);
    }

    public async Task<IdentityResult> ResetPasswordAsync(PasswordResetRequest request, CancellationToken cancellationToken)
    {
        if (request.NewPassword != request.ConfirmPassword)
            return Failed(nameof(request.ConfirmPassword), "The passwords must match.");

        var invalidLink = Failed("InvalidToken", "This reset link is invalid, expired, or already used. Request a new one.");
        var user = await users.FindByIdAsync(request.UserId.ToString());
        if (user is null || user.InstitutionId != institution.Id)
        {
            await audit.RecordAsync(null, "PasswordReset", "InvalidToken", cancellationToken);
            return invalidLink;
        }

        // The user chooses this password, so any pending temporary-password change is satisfied.
        var retireHandoff = user.MustChangePassword && user.UserName == PilotAdminHandoff.Username;
        user.MustChangePassword = false;
        // Resetting rotates the security stamp, which spends the link and ends existing sessions.
        var result = await users.ResetPasswordAsync(user, request.Token, request.NewPassword);
        var invalidToken = result.Errors.Any(error => error.Code == "InvalidToken");
        // A sign-in lockout keeps running: a reset proves control of the recovery email, not of the account.
        if (result.Succeeded && retireHandoff)
            adminHandoff.Retire();

        await audit.RecordAsync(user.Id, "PasswordReset",
            result.Succeeded ? "Succeeded" : invalidToken ? "InvalidToken" : "Rejected", cancellationToken);
        return invalidToken ? invalidLink : result;
    }

    public async Task<(ParticipantSession? Session, IdentityResult Result)> ChangePasswordAsync(
        PilotUser user, ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        var result = request.NewPassword != request.ConfirmPassword
            ? Failed(nameof(request.ConfirmPassword), "The passwords must match.")
            : request.NewPassword == request.CurrentPassword
                ? Failed(nameof(request.NewPassword), "Choose a password different from your current password.")
                : null;
        if (result is null)
        {
            var retireHandoff = user.MustChangePassword && user.UserName == PilotAdminHandoff.Username;
            user.MustChangePassword = false;
            result = await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
            if (result.Succeeded && retireHandoff)
                adminHandoff.Retire();
        }

        await audit.RecordAsync(user.Id, "PasswordChange", result.Succeeded ? "Succeeded" : "Failed", cancellationToken);
        if (!result.Succeeded)
            return (null, result);

        // Changing the password rotates the security stamp, so reissue the session cookie.
        await signIn.SignInAsync(user, isPersistent: false);
        return (BuildSession(user), result);
    }

    public ParticipantSession BuildSession(PilotUser user)
    {
        var role = PilotRoles.All.Single(role => role.Name == user.Role);
        var fullName = $"{user.FirstName} {user.LastName}".Trim();
        var displayName = string.IsNullOrWhiteSpace(fullName) ? user.UserName! : fullName;
        return new ParticipantSession(user.Id, user.UserName!, displayName, user.Role, user.InstitutionId, institution.Name,
            user.MustChangePassword ? "/change-password" : $"/dashboard/{role.Route}", user.MustChangePassword);
    }

    private static IdentityResult Failed(string code, string description) =>
        IdentityResult.Failed(new IdentityError { Code = code, Description = description });
}
