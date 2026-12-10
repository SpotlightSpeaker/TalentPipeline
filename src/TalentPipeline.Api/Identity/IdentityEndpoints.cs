using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;

namespace TalentPipeline.Identity;

public static class IdentityEndpoints
{
    public static void MapPilotIdentity(this IEndpointRouteBuilder endpoints)
    {
        var identity = endpoints.MapGroup("/api/identity").WithTags("Identity");
        identity.MapPost("/register", RegisterAsync).WithName("Identity_Register");
        identity.MapPost("/login", LoginAsync).WithName("Identity_Login");
        identity.MapGet("/session", SessionAsync).RequireAuthorization(PilotClaims.SignedInPolicy).WithName("Identity_Session");
        identity.MapPost("/logout", LogoutAsync).RequireAuthorization(PilotClaims.SignedInPolicy).WithName("Identity_Logout");
        identity.MapPost("/password-recovery", RequestRecovery).WithName("Identity_RequestPasswordRecovery");
        identity.MapPost("/password-reset", ResetPasswordAsync).WithName("Identity_ResetPassword");
        identity.MapPost("/change-password", ChangePasswordAsync).RequireAuthorization(PilotClaims.SignedInPolicy)
            .WithName("Identity_ChangePassword");

        var dashboards = endpoints.MapGroup("/api/dashboards").WithTags("Dashboards")
            .RequireAuthorization(PilotClaims.Policy);
        foreach (var role in PilotRoles.All)
        {
            dashboards.MapGet($"/{role.Route}", (PilotInstitution institution) => TypedResults.Ok(
                new RoleDashboard(role.Title, institution.Name)))
                .RequireAuthorization(policy => policy.RequireRole(role.Name))
                .Produces(StatusCodes.Status401Unauthorized)
                .Produces(StatusCodes.Status403Forbidden)
                .WithName($"Dashboards_{role.Name}");
        }
    }

    private static async Task<Results<Created<RegistrationResponse>, ValidationProblem>> RegisterAsync(
        RegistrationRequest request, PilotAccountService accounts)
    {
        var (id, result) = await accounts.RegisterAsync(request);
        if (result.Succeeded)
            return TypedResults.Created("/api/identity/session", new RegistrationResponse(id));

        return ToValidationProblem(result);
    }

    private static async Task<Results<Ok<ParticipantSession>, UnauthorizedHttpResult>> LoginAsync(
        LoginRequest request, PilotAccountService accounts, CancellationToken cancellationToken)
    {
        var session = await accounts.LoginAsync(request, cancellationToken);
        return session is null ? TypedResults.Unauthorized() : TypedResults.Ok(session);
    }

    private static async Task<Results<Ok<ParticipantSession>, UnauthorizedHttpResult>> SessionAsync(
        ClaimsPrincipal principal, UserManager<PilotUser> users, PilotAccountService accounts)
    {
        var user = await users.GetUserAsync(principal);
        return user is null ? TypedResults.Unauthorized() : TypedResults.Ok(accounts.BuildSession(user));
    }

    private static async Task<Results<Ok<ParticipantSession>, ValidationProblem, UnauthorizedHttpResult>> ChangePasswordAsync(
        ChangePasswordRequest request, ClaimsPrincipal principal, UserManager<PilotUser> users,
        PilotAccountService accounts, CancellationToken cancellationToken)
    {
        var user = await users.GetUserAsync(principal);
        if (user is null)
            return TypedResults.Unauthorized();

        var (session, result) = await accounts.ChangePasswordAsync(user, request, cancellationToken);
        return session is null ? ToValidationProblem(result) : TypedResults.Ok(session);
    }

    private static Accepted RequestRecovery(PasswordRecoveryRequest request, PilotAccountService accounts)
    {
        accounts.RequestRecovery(request);
        return TypedResults.Accepted((string?)null);
    }

    private static async Task<Results<NoContent, ValidationProblem>> ResetPasswordAsync(
        PasswordResetRequest request, PilotAccountService accounts, CancellationToken cancellationToken)
    {
        var result = await accounts.ResetPasswordAsync(request, cancellationToken);
        return result.Succeeded ? TypedResults.NoContent() : ToValidationProblem(result);
    }

    private static ValidationProblem ToValidationProblem(IdentityResult result) =>
        TypedResults.ValidationProblem(result.Errors
            .GroupBy(error => error.Code)
            .ToDictionary(group => group.Key, group => group.Select(error => error.Description).ToArray()));

    private static async Task<NoContent> LogoutAsync(SignInManager<PilotUser> signIn)
    {
        await signIn.SignOutAsync();
        return TypedResults.NoContent();
    }
}
