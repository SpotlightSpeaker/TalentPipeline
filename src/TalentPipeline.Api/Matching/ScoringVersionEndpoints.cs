using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using TalentPipeline.Identity;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Matching;

internal static class ScoringVersionEndpoints
{
    public static void MapPilotScoringVersions(this IEndpointRouteBuilder endpoints)
    {
        var versions = endpoints.MapGroup("/api/matching/scoring-versions").WithTags("Matching")
            .RequireAuthorization(PilotClaims.Policy)
            .RequireAuthorization(policy => policy.RequireRole(PilotRoles.IbmProgramAdministrator))
            .WithMetadata(new ProducesResponseTypeAttribute(StatusCodes.Status401Unauthorized),
                new ProducesResponseTypeAttribute(StatusCodes.Status403Forbidden));
        versions.MapGet("", ListAsync).WithName("ScoringVersions_List");
        versions.MapPost("", PublishAsync).WithName("ScoringVersions_Publish");
        versions.MapPost("/preview", PreviewAsync).WithName("ScoringVersions_Preview");
    }

    private static async Task<Ok<ScoringVersion[]>> ListAsync(ScoringVersionStore store,
        CancellationToken cancellationToken) => TypedResults.Ok(await store.ListAsync(cancellationToken));

    private static async Task<Results<Ok<ScoringPreview>, ValidationProblem>> PreviewAsync(MatchingWeights weights,
        ScoringVersionStore store, CancellationToken cancellationToken)
    {
        var errors = ScoringVersionStore.Validate(weights);
        if (errors.Count > 0)
            return TypedResults.ValidationProblem(errors);
        return TypedResults.Ok(ScoringPreviews.Preview(await store.ReadCurrentAsync(cancellationToken), weights));
    }

    private static async Task<Results<Created<ScoringVersion>, ValidationProblem>> PublishAsync(MatchingWeights weights,
        ClaimsPrincipal caller, ScoringVersionStore store, CancellationToken cancellationToken)
    {
        var errors = ScoringVersionStore.Validate(weights);
        if (errors.Count > 0)
            return TypedResults.ValidationProblem(errors);
        var version = await store.PublishAsync(weights,
            caller.UserId(), cancellationToken);
        return TypedResults.Created("/api/matching/scoring-versions", version);
    }
}
