using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using TalentPipeline.Identity;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Events;

public static class EventEndpoints
{
    public static void MapPilotEvents(this IEndpointRouteBuilder endpoints)
    {
        var events = endpoints.MapGroup("/api/events").WithTags("Events").RequireAuthorization(PilotClaims.Policy);
        var discovery = events.MapGroup("").RequireAuthorization(policy => policy.RequireRole(PilotRoles.Student, PilotRoles.Mentor));
        discovery.MapGet("", async (ClaimsPrincipal principal, EventStore store, CancellationToken cancellationToken) =>
            TypedResults.Ok(await store.BrowseAsync(principal.UserId(), cancellationToken)))
            .WithName("Events_Browse");

        discovery.MapPost("/{id:guid}/registrations", RegisterAsync).WithName("Events_Register");
        discovery.MapDelete("/{id:guid}/registrations/me", WithdrawAsync).WithName("Events_Withdraw");

        var management = events.MapGroup("/manage")
            .RequireAuthorization(policy => policy.RequireRole(PilotRoles.IbmProgramAdministrator, PilotRoles.UniversityAdministrator));
        management.MapGet("", async (EventStore store, CancellationToken cancellationToken) =>
            TypedResults.Ok(await store.ListManagedAsync(cancellationToken)))
            .WithName("Events_ListManaged");
        management.MapGet("/{id:guid}", GetManagedAsync).WithName("Events_GetManaged");
        management.MapPost("", async (EventDetails details, ClaimsPrincipal principal, EventStore store,
            CancellationToken cancellationToken) =>
        {
            var created = await store.CreateAsync(details, principal.UserId(), cancellationToken);
            return TypedResults.Created($"/api/events/manage/{created.Id}", created);
        }).WithName("Events_Create");
        management.MapPut("/{id:guid}", EditAsync).WithName("Events_Edit");
        management.MapPost("/{id:guid}/publish", PublishAsync).WithName("Events_Publish");
        management.MapPost("/{id:guid}/cancel", CancelAsync).WithName("Events_Cancel");
    }

    private static async Task<Results<Ok<PilotEvent>, NotFound>> GetManagedAsync(Guid id,
        EventStore store, CancellationToken cancellationToken)
    {
        var item = await store.GetManagedAsync(id, cancellationToken);
        return item is null ? TypedResults.NotFound() : TypedResults.Ok(item);
    }

    private static async Task<Results<NoContent, NotFound, Conflict<ProblemDetails>>> EditAsync(Guid id,
        EventDetails details, EventStore store, CancellationToken cancellationToken) =>
        ActionResult(await store.EditAsync(id, details, cancellationToken));

    private static async Task<Results<NoContent, NotFound, Conflict<ProblemDetails>>> PublishAsync(Guid id,
        EventStore store, CancellationToken cancellationToken) =>
        ActionResult(await store.PublishAsync(id, cancellationToken));

    private static async Task<Results<NoContent, NotFound, Conflict<ProblemDetails>>> CancelAsync(Guid id,
        EventStore store, CancellationToken cancellationToken) =>
        ActionResult(await store.CancelAsync(id, cancellationToken));

    // Returns the participant's current place, including when another request took the last seat first.
    private static async Task<Results<Ok<EventRegistration>, NotFound, Conflict<ProblemDetails>, ValidationProblem>> RegisterAsync(
        Guid id, [FromQuery] string? attendanceFormat, ClaimsPrincipal principal, EventStore store,
        CancellationToken cancellationToken)
    {
        var outcome = await store.RegisterAsync(id, principal.UserId(), attendanceFormat, cancellationToken);
        if (outcome.Registration is { } registration)
            return TypedResults.Ok(registration);
        if (outcome.Action == EventAction.AttendanceFormatRequired)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["attendanceFormat"] = ["Choose in-person or virtual attendance for this event."]
            });

        return outcome.Action == EventAction.NotFound ? TypedResults.NotFound() : Conflict(ConflictDetail(outcome.Action));
    }

    private static async Task<Results<NoContent, NotFound, Conflict<ProblemDetails>>> WithdrawAsync(Guid id,
        ClaimsPrincipal principal, EventStore store, CancellationToken cancellationToken) =>
        ActionResult(await store.WithdrawAsync(id, principal.UserId(), cancellationToken));

    private static Results<NoContent, NotFound, Conflict<ProblemDetails>> ActionResult(EventAction action) =>
        action switch
        {
            EventAction.Completed => TypedResults.NoContent(),
            EventAction.NotFound => TypedResults.NotFound(),
            _ => Conflict(ConflictDetail(action))
        };

    private static string ConflictDetail(EventAction action) =>
        action switch
        {
            EventAction.EventCancelled => "This event has been cancelled.",
            EventAction.RegistrationCancelled => "Your earlier registration was cancelled.",
            EventAction.Closed => "This event has already started.",
            EventAction.FormatLocked => "The event format cannot change while people are registered or attendance is recorded.",
            EventAction.CapacityBelowRegistrations => "Capacity cannot be lower than the number of people already registered for that format.",
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };

    private static Conflict<ProblemDetails> Conflict(string detail) => TypedResults.Conflict(new ProblemDetails
    {
        Status = StatusCodes.Status409Conflict,
        Detail = detail
    });
}
