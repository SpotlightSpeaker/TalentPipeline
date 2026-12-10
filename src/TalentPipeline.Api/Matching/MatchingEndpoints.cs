using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using TalentPipeline.Identity;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Matching;

internal static class MatchingEndpoints
{
    public static void MapPilotMatching(this IEndpointRouteBuilder endpoints)
    {
        var matching = endpoints.MapGroup("/api/matching").WithTags("Matching")
            .RequireAuthorization(PilotClaims.Policy)
            .WithMetadata(new ProducesResponseTypeAttribute(StatusCodes.Status401Unauthorized),
                new ProducesResponseTypeAttribute(StatusCodes.Status403Forbidden));

        var student = matching.MapGroup("/request").RequireAuthorization(policy => policy.RequireRole(PilotRoles.Student));
        student.MapGet("", ReadRequestAsync).WithName("Matching_ReadRequest");
        student.MapPost("", CreateRequestAsync).WithName("Matching_Request");

        var admin = matching.MapGroup("/requests")
            .RequireAuthorization(policy => policy.RequireRole(PilotRoles.IbmProgramAdministrator));
        admin.MapGet("", ListRequestsAsync).WithName("Matching_ListRequests");
        admin.MapGet("/{requestId:guid}/ranking", ReadRankingAsync).WithName("Matching_ReadRanking");
        admin.MapPost("/{requestId:guid}/ranking", RankAsync).WithName("Matching_Rank");
        admin.MapPost("/{requestId:guid}/assignment", AssignAsync).WithName("Matching_Assign");
        admin.MapPost("/{requestId:guid}/leave-unmatched", LeaveUnmatchedAsync).WithName("Matching_LeaveUnmatched");
    }

    private static async Task<Ok<MenteeMatchRequest>> ReadRequestAsync(ClaimsPrincipal caller, PilotInstitution institution,
        MatchingStore store, CancellationToken cancellationToken) =>
        TypedResults.Ok(await store.ReadRequestAsync(caller.UserId(), institution.Id, cancellationToken));

    private static async Task<Results<Ok<MatchRequestReceipt>, Conflict<ProblemDetails>>> CreateRequestAsync(
        ClaimsPrincipal caller, PilotInstitution institution, MatchingStore store, CancellationToken cancellationToken)
    {
        var request = await store.CreateRequestAsync(caller.UserId(), institution.Id, cancellationToken);
        return request is null
            ? TypedResults.Conflict(new ProblemDetails { Status = StatusCodes.Status409Conflict,
                Title = "Approve your mentee profile before requesting a match." })
            : TypedResults.Ok(request);
    }

    private static async Task<Ok<MatchRequestSummary[]>> ListRequestsAsync(PilotInstitution institution,
        MatchingStore store, CancellationToken cancellationToken) =>
        TypedResults.Ok(await store.ListRequestsAsync(institution.Id, cancellationToken));

    private static async Task<Results<Ok<MentorRankingReview>, NotFound>> ReadRankingAsync(Guid requestId,
        PilotInstitution institution, MatchingStore store, CancellationToken cancellationToken)
    {
        var review = await store.ReadRankingAsync(requestId, institution.Id, cancellationToken);
        return review is null ? TypedResults.NotFound() : TypedResults.Ok(review);
    }

    private static async Task<Results<Ok<MentorRankingReview>, NotFound, Conflict<ProblemDetails>>> RankAsync(
        Guid requestId, ClaimsPrincipal caller, PilotInstitution institution, MatchingStore store,
        CancellationToken cancellationToken)
    {
        var (found, review, refusal) = await store.RankAsync(requestId, institution.Id, caller.UserId(), cancellationToken);
        if (!found)
            return TypedResults.NotFound();
        return review is null
            ? TypedResults.Conflict(new ProblemDetails { Status = StatusCodes.Status409Conflict, Title = refusal })
            : TypedResults.Ok(review);
    }

    private static async Task<Results<Ok<MentorRankingReview>, NotFound, ValidationProblem, Conflict<ProblemDetails>>>
        AssignAsync(Guid requestId, MentorAssignmentRequest assignment, ClaimsPrincipal caller,
            PilotInstitution institution, MatchingStore store, CancellationToken cancellationToken) =>
        await DecisionResultAsync(requestId, institution, store,
            await store.AssignAsync(requestId, institution.Id, caller.UserId(), assignment, cancellationToken),
            cancellationToken);

    private static async Task<Results<Ok<MentorRankingReview>, NotFound, ValidationProblem, Conflict<ProblemDetails>>>
        LeaveUnmatchedAsync(Guid requestId, LeaveUnmatchedRequest decision, ClaimsPrincipal caller,
            PilotInstitution institution, MatchingStore store, CancellationToken cancellationToken) =>
        await DecisionResultAsync(requestId, institution, store,
            await store.LeaveUnmatchedAsync(requestId, institution.Id, caller.UserId(), decision, cancellationToken),
            cancellationToken);

    private static async Task<Results<Ok<MentorRankingReview>, NotFound, ValidationProblem, Conflict<ProblemDetails>>>
        DecisionResultAsync(Guid requestId, PilotInstitution institution, MatchingStore store, DecisionOutcome outcome,
            CancellationToken cancellationToken) => outcome.Result switch
        {
            DecisionResult.NotFound => TypedResults.NotFound(),
            DecisionResult.Invalid => TypedResults.ValidationProblem(new Dictionary<string, string[]>
                { [outcome.Field!] = [outcome.Message!] }),
            DecisionResult.Conflict => TypedResults.Conflict(new ProblemDetails
                { Status = StatusCodes.Status409Conflict, Title = outcome.Message }),
            _ => TypedResults.Ok((await store.ReadRankingAsync(requestId, institution.Id, cancellationToken))!)
        };
}
