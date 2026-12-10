using Dapper;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Identity;

public sealed class SqlPilotUserStore(SqlConnectionFactory connections, IdentityErrorDescriber errors)
    : IUserPasswordStore<PilotUser>, IUserEmailStore<PilotUser>, IUserSecurityStampStore<PilotUser>,
        IUserLockoutStore<PilotUser>
{
    private const string Columns = """
        Id, InstitutionId, Role, UserName, NormalizedUserName, Email, NormalizedEmail,
        EmailConfirmed, PasswordHash, SecurityStamp, ConcurrencyStamp, LockoutEnd,
        LockoutEnabled, AccessFailedCount, MustChangePassword
        """;

    public async Task<IdentityResult> CreateAsync(PilotUser user, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        try
        {
            await connection.ExecuteAsync(new CommandDefinition($"""
                INSERT dbo.PilotUsers ({Columns}) VALUES (
                    @Id, @InstitutionId, @Role, @UserName, @NormalizedUserName, @Email, @NormalizedEmail,
                    @EmailConfirmed, @PasswordHash, @SecurityStamp, @ConcurrencyStamp, @LockoutEnd,
                    @LockoutEnabled, @AccessFailedCount, @MustChangePassword
                )
                """, user, cancellationToken: cancellationToken));
            return IdentityResult.Success;
        }
        catch (SqlException error) when (error.Number is 2627 or 2601)
        {
            return IdentityResult.Failed(new IdentityError
            {
                Code = "DuplicateAccount",
                Description = "An account already uses this username or recovery email."
            });
        }
    }

    public async Task<IdentityResult> UpdateAsync(PilotUser user, CancellationToken cancellationToken)
    {
        var updatedStamp = Guid.NewGuid().ToString("N");
        await using var connection = await connections.OpenAsync(cancellationToken);
        var rows = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.PilotUsers SET
                UserName = @UserName, NormalizedUserName = @NormalizedUserName, Email = @Email,
                NormalizedEmail = @NormalizedEmail, EmailConfirmed = @EmailConfirmed,
                PasswordHash = @PasswordHash, SecurityStamp = @SecurityStamp, ConcurrencyStamp = @UpdatedStamp,
                LockoutEnd = @LockoutEnd, LockoutEnabled = @LockoutEnabled, AccessFailedCount = @AccessFailedCount,
                MustChangePassword = @MustChangePassword
            WHERE Id = @Id AND ConcurrencyStamp = @ConcurrencyStamp
            """, new
            {
                user.Id, user.UserName, user.NormalizedUserName, user.Email, user.NormalizedEmail,
                user.EmailConfirmed, user.PasswordHash, user.SecurityStamp, user.ConcurrencyStamp,
                user.LockoutEnd, user.LockoutEnabled, user.AccessFailedCount, user.MustChangePassword, UpdatedStamp = updatedStamp
            }, cancellationToken: cancellationToken));
        if (rows != 1)
            return IdentityResult.Failed(errors.ConcurrencyFailure());

        user.ConcurrencyStamp = updatedStamp;
        return IdentityResult.Success;
    }

    public async Task<IdentityResult> DeleteAsync(PilotUser user, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var rows = await connection.ExecuteAsync(new CommandDefinition(
            "DELETE dbo.PilotUsers WHERE Id = @Id AND ConcurrencyStamp = @ConcurrencyStamp",
            new { user.Id, user.ConcurrencyStamp }, cancellationToken: cancellationToken));
        return rows == 1 ? IdentityResult.Success : IdentityResult.Failed(errors.ConcurrencyFailure());
    }

    public Task<PilotUser?> FindByIdAsync(string userId, CancellationToken cancellationToken) =>
        Guid.TryParse(userId, out var id)
            ? FindAsync("Id = @Id", new { Id = id }, cancellationToken)
            : Task.FromResult<PilotUser?>(null);

    public Task<PilotUser?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) =>
        FindAsync("NormalizedUserName = @NormalizedUserName", new { NormalizedUserName = normalizedUserName }, cancellationToken);

    public Task<PilotUser?> FindByEmailAsync(string normalizedEmail, CancellationToken cancellationToken) =>
        FindAsync("NormalizedEmail = @NormalizedEmail", new { NormalizedEmail = normalizedEmail }, cancellationToken);

    private async Task<PilotUser?> FindAsync(string predicate, object parameters, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        return await connection.QuerySingleOrDefaultAsync<PilotUser>(new CommandDefinition(
            $"SELECT {Columns} FROM dbo.PilotUsers WHERE {predicate}", parameters,
            cancellationToken: cancellationToken));
    }

    public Task<string> GetUserIdAsync(PilotUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.Id.ToString());

    public Task<string?> GetUserNameAsync(PilotUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.UserName);

    public Task SetUserNameAsync(PilotUser user, string? userName, CancellationToken cancellationToken)
    {
        user.UserName = userName;
        return Task.CompletedTask;
    }

    public Task<string?> GetNormalizedUserNameAsync(PilotUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.NormalizedUserName);

    public Task SetNormalizedUserNameAsync(PilotUser user, string? normalizedName, CancellationToken cancellationToken)
    {
        user.NormalizedUserName = normalizedName;
        return Task.CompletedTask;
    }

    public Task SetPasswordHashAsync(PilotUser user, string? passwordHash, CancellationToken cancellationToken)
    {
        user.PasswordHash = passwordHash;
        return Task.CompletedTask;
    }

    public Task<string?> GetPasswordHashAsync(PilotUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.PasswordHash);

    public Task<bool> HasPasswordAsync(PilotUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.PasswordHash is not null);

    public Task SetEmailAsync(PilotUser user, string? email, CancellationToken cancellationToken)
    {
        user.Email = email;
        return Task.CompletedTask;
    }

    public Task<string?> GetEmailAsync(PilotUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.Email);

    public Task<bool> GetEmailConfirmedAsync(PilotUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.EmailConfirmed);

    public Task SetEmailConfirmedAsync(PilotUser user, bool confirmed, CancellationToken cancellationToken)
    {
        user.EmailConfirmed = confirmed;
        return Task.CompletedTask;
    }

    public Task<string?> GetNormalizedEmailAsync(PilotUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.NormalizedEmail);

    public Task SetNormalizedEmailAsync(PilotUser user, string? normalizedEmail, CancellationToken cancellationToken)
    {
        user.NormalizedEmail = normalizedEmail;
        return Task.CompletedTask;
    }

    public Task SetSecurityStampAsync(PilotUser user, string stamp, CancellationToken cancellationToken)
    {
        user.SecurityStamp = stamp;
        return Task.CompletedTask;
    }

    public Task<string?> GetSecurityStampAsync(PilotUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.SecurityStamp);

    public Task<DateTimeOffset?> GetLockoutEndDateAsync(PilotUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.LockoutEnd);

    public Task SetLockoutEndDateAsync(PilotUser user, DateTimeOffset? lockoutEnd, CancellationToken cancellationToken)
    {
        user.LockoutEnd = lockoutEnd;
        return Task.CompletedTask;
    }

    public Task<int> IncrementAccessFailedCountAsync(PilotUser user, CancellationToken cancellationToken) =>
        Task.FromResult(++user.AccessFailedCount);

    public Task ResetAccessFailedCountAsync(PilotUser user, CancellationToken cancellationToken)
    {
        user.AccessFailedCount = 0;
        return Task.CompletedTask;
    }

    public Task<int> GetAccessFailedCountAsync(PilotUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.AccessFailedCount);

    public Task<bool> GetLockoutEnabledAsync(PilotUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.LockoutEnabled);

    public Task SetLockoutEnabledAsync(PilotUser user, bool enabled, CancellationToken cancellationToken)
    {
        user.LockoutEnabled = enabled;
        return Task.CompletedTask;
    }

    public void Dispose() { }
}
