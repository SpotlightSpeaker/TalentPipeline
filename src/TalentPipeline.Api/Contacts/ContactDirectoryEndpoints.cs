using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using TalentPipeline.Identity;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Contacts;

internal static class ContactDirectoryEndpoints
{
    public static void MapContactDirectory(this IEndpointRouteBuilder endpoints)
    {
        var directory = endpoints.MapGroup("/api/directory").WithTags("Directory")
            .RequireAuthorization(PilotClaims.Policy)
            .WithMetadata(new ProducesResponseTypeAttribute(StatusCodes.Status401Unauthorized),
                new ProducesResponseTypeAttribute(StatusCodes.Status403Forbidden));
        directory.MapGet("", ListAsync).WithName("Directory_List");
        directory.MapGet("/{userId:guid}", ReadAsync).WithName("Directory_Read");
    }

    private static async Task<Ok<DirectoryContact[]>> ListAsync(ClaimsPrincipal caller, PilotInstitution institution,
        ContactDirectoryStore store, CancellationToken cancellationToken) =>
        TypedResults.Ok(await store.ListAsync(caller.UserId(), Role(caller), institution.Id, cancellationToken));

    // A contact outside the caller's scope reads as not found so the API does not confirm the account exists.
    private static async Task<Results<Ok<DirectoryContact>, NotFound>> ReadAsync(Guid userId, ClaimsPrincipal caller,
        PilotInstitution institution, ContactDirectoryStore store, CancellationToken cancellationToken) =>
        await store.ReadAsync(caller.UserId(), Role(caller), institution.Id, userId, cancellationToken) is { } contact
            ? TypedResults.Ok(contact)
            : TypedResults.NotFound();

    private static string Role(ClaimsPrincipal caller) => caller.FindFirstValue(ClaimTypes.Role)!;
}
