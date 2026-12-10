using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using TalentPipeline.Identity;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Profiles;

public static class MentorProfileEndpoints
{
    public static void MapMentorProfiles(this IEndpointRouteBuilder endpoints)
    {
        var profile = endpoints.MapGroup("/api/mentor-profile").WithTags("MentorProfiles")
            .RequireAuthorization(PilotClaims.Policy)
            .RequireAuthorization(policy => policy.RequireRole(PilotRoles.Mentor));

        profile.MapGet("", GetAsync).WithName("MentorProfiles_Get")
            .Produces(StatusCodes.Status401Unauthorized).Produces(StatusCodes.Status403Forbidden);
        profile.MapPut("", SaveAsync).WithName("MentorProfiles_Save")
            .Produces(StatusCodes.Status401Unauthorized).Produces(StatusCodes.Status403Forbidden);

        endpoints.MapGet("/api/mentor-profiles/available", GetAvailableAsync).WithTags("MentorProfiles")
            .RequireAuthorization(PilotClaims.Policy)
            .RequireAuthorization(policy => policy.RequireRole(PilotRoles.IbmProgramAdministrator))
            .WithName("MentorProfiles_GetAvailable")
            .Produces(StatusCodes.Status401Unauthorized).Produces(StatusCodes.Status403Forbidden);
    }

    private static async Task<Results<Ok<MentorProfile>, NotFound>> GetAsync(ClaimsPrincipal principal,
        PilotInstitution institution, MentorProfileStore profiles, CancellationToken cancellationToken)
    {
        var profile = await profiles.GetAsync(principal.UserId(), institution.Id, cancellationToken);
        return profile is null ? TypedResults.NotFound() : TypedResults.Ok(profile);
    }

    private static async Task<Results<Ok<MentorProfile>, ValidationProblem>> SaveAsync(MentorProfileRequest request,
        ClaimsPrincipal principal, PilotInstitution institution, MentorProfileStore profiles,
        CancellationToken cancellationToken)
    {
        var errors = MentorProfileValidation.Validate(request);
        if (errors.Count != 0)
            return TypedResults.ValidationProblem(errors);

        var (profile, field, error) = await profiles.SaveAsync(principal.UserId(), institution.Id, request,
            cancellationToken);
        return profile is null
            ? TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field!] = [error!] })
            : TypedResults.Ok(profile);
    }

    private static async Task<Ok<AvailableMentorProfile[]>> GetAvailableAsync(PilotInstitution institution,
        MentorProfileStore profiles, CancellationToken cancellationToken) =>
        TypedResults.Ok(await profiles.GetAvailableAsync(institution.Id, cancellationToken));
}
