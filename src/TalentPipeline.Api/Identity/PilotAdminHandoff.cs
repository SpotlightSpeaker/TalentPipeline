using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace TalentPipeline.Identity;

public sealed class PilotAdminHandoffOptions
{
    // Local file that receives the temporary password. Defaults to the pilot owner's local application data.
    public string? Path { get; set; }

    public string RecoveryEmail { get; set; } = "pilot-admin@talent-pilot.test";

    // Issue a fresh temporary password at start-up even though pilot-admin already exists.
    public bool ReissueOnStartup { get; set; }
}

// Seeds the first IBM Program Administrator and hands its temporary password to the pilot owner through a local file.
public sealed class PilotAdminHandoff(
    UserManager<PilotUser> users,
    IdentityAudit audit,
    PilotInstitution institution,
    TimeProvider time,
    IOptions<PilotAdminHandoffOptions> options,
    ILogger<PilotAdminHandoff> logger)
{
    public const string Username = "pilot-admin";

    private string HandoffPath => options.Value.Path
        ?? throw new InvalidOperationException("Configure Pilot:AdminHandoff:Path.");

    public async Task EnsureAsync(CancellationToken cancellationToken = default)
    {
        var admin = await users.FindByNameAsync(Username);
        if (admin is not null && !options.Value.ReissueOnStartup)
            return;

        var password = CreateTemporaryPassword();
        if (admin is null)
        {
            admin = new PilotUser
            {
                Id = Guid.NewGuid(),
                InstitutionId = institution.Id,
                Role = PilotRoles.IbmProgramAdministrator,
                UserName = Username,
                Email = options.Value.RecoveryEmail,
                MustChangePassword = true
            };
            var created = await users.CreateAsync(admin, password);
            if (created.Errors.Any(error => error.Code == "DuplicateAccount")
                && await users.FindByNameAsync(Username) is not null)
                return; // Another instance seeded the account first and handed off its password.
            ThrowIfFailed(created);
        }
        else
        {
            admin.MustChangePassword = true;
            ThrowIfFailed(await users.ResetPasswordAsync(admin, await users.GeneratePasswordResetTokenAsync(admin), password));
            ThrowIfFailed(await users.SetLockoutEndDateAsync(admin, null));
            ThrowIfFailed(await users.ResetAccessFailedCountAsync(admin));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(HandoffPath))!);
        await File.WriteAllLinesAsync(HandoffPath,
        [
            "Talent Pipeline pilot-admin credential",
            $"Issued: {time.GetUtcNow():u}",
            $"Username: {Username}",
            $"Temporary password: {password}",
            "",
            "Sign in to the pilot with this password. You must choose a new password before administrator",
            "workflows open. This file is deleted when the password is changed."
        ], cancellationToken);
        await audit.RecordAsync(admin.Id, "PilotAdminCredentialIssued", "Succeeded", cancellationToken);
        logger.LogInformation("Issued a temporary pilot-admin password to {HandoffPath}.", HandoffPath);
    }

    // The temporary password stops working once changed, so the handoff file is no longer needed. The password change
    // has already succeeded, so a file that cannot be deleted (open elsewhere, or read-only) is logged, not raised.
    public void Retire()
    {
        try
        {
            if (File.Exists(HandoffPath))
                File.Delete(HandoffPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Could not delete the retired pilot-admin handoff file {HandoffPath} ({ErrorType}). "
                + "Its password no longer works; delete the file by hand.", HandoffPath, error.GetType().Name);
        }
    }

    private static string CreateTemporaryPassword()
    {
        const string upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
        const string lower = "abcdefghijkmnopqrstuvwxyz";
        const string digits = "23456789";
        const string symbols = "!#$%*+-=?@";
        const string all = upper + lower + digits + symbols;
        var characters = new[] { upper, lower, digits, symbols }
            .Select(set => set[RandomNumberGenerator.GetInt32(set.Length)])
            .Concat(Enumerable.Range(0, 16).Select(_ => all[RandomNumberGenerator.GetInt32(all.Length)]))
            .ToArray();
        RandomNumberGenerator.Shuffle(characters.AsSpan());
        return new string(characters);
    }

    private static void ThrowIfFailed(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException("Unable to issue the pilot-admin credential: "
                + string.Join(" ", result.Errors.Select(error => error.Description)));
    }
}
