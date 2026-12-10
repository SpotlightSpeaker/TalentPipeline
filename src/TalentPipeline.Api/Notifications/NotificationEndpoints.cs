using System.Security.Claims;
using TalentPipeline.Identity;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Notifications;

public static class NotificationEndpoints
{
    public static void MapPilotNotifications(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/notifications", async (ClaimsPrincipal principal, InAppNotificationStore store,
            CancellationToken cancellationToken) =>
        {
            var recipientId = principal.UserId();
            return TypedResults.Ok(await store.ListAsync(recipientId, cancellationToken));
        }).WithTags("Notifications").RequireAuthorization(PilotClaims.Policy).WithName("Notifications_List");
    }
}
