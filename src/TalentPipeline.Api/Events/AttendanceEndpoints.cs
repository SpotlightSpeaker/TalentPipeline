using System.Security.Claims;
using Hangfire;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using TalentPipeline.Feedback;
using TalentPipeline.Identity;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Events;

public static class AttendanceEndpoints
{
    public static void MapPilotAttendance(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/events/{id:guid}/registrations/me/check-in-pass", GetPassAsync)
            .WithTags("EventAttendance")
            .RequireAuthorization(PilotClaims.Policy)
            .RequireAuthorization(policy => policy.RequireRole(PilotRoles.Student, PilotRoles.Mentor))
            .WithName("EventAttendance_CheckInPass");

        var staff = endpoints.MapGroup("/api/events/manage/{id:guid}/attendance")
            .WithTags("EventAttendance")
            .RequireAuthorization(PilotClaims.Policy)
            .RequireAuthorization(policy => policy.RequireRole(
                PilotRoles.IbmProgramAdministrator, PilotRoles.UniversityAdministrator));

        staff.MapGet("", GetRosterAsync).WithName("EventAttendance_Roster");
        staff.MapPost("/manual", RecordManualAsync).WithName("EventAttendance_RecordManual");
        staff.MapPost("/scan", RecordScanAsync).WithName("EventAttendance_RecordScan");
    }

    private static async Task<Results<Ok<CheckInPass>, NotFound>> GetPassAsync(Guid id, HttpContext context,
        EventStore store, EventCheckInTokens tokens, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        var registrationId = await store.FindInPersonRegistrationAsync(id, context.User.UserId(), cancellationToken);
        return registrationId.HasValue
            ? TypedResults.Ok(new CheckInPass(tokens.Issue(registrationId.Value)))
            : TypedResults.NotFound();
    }

    private static async Task<Results<Ok<AttendanceRoster>, NotFound>> GetRosterAsync(Guid id, EventStore store,
        CancellationToken cancellationToken)
    {
        var roster = await store.AttendanceRosterAsync(id, cancellationToken);
        return roster is null ? TypedResults.NotFound() : TypedResults.Ok(roster);
    }

    private static async Task<Results<Ok<AttendanceResult>, NotFound, Conflict<ProblemDetails>, BadRequest<ProblemDetails>>> RecordManualAsync(
        Guid id, ManualAttendanceRequest request, ClaimsPrincipal principal, EventStore store, IBackgroundJobClient jobs,
        CancellationToken cancellationToken) =>
        AttendanceResponse(await store.RecordAttendanceAsync(id, request.RegistrationId, principal.UserId(),
            scanned: false, cancellationToken), jobs);

    private static async Task<Results<Ok<AttendanceResult>, NotFound, Conflict<ProblemDetails>, BadRequest<ProblemDetails>>> RecordScanAsync(
        Guid id, ScanAttendanceRequest request, ClaimsPrincipal principal, EventStore store, EventCheckInTokens tokens,
        IBackgroundJobClient jobs, CancellationToken cancellationToken)
    {
        if (!tokens.TryRead(request.Token.Trim(), out var registrationId))
            return TypedResults.BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Detail = "This check-in code is invalid."
            });

        return AttendanceResponse(await store.RecordAttendanceAsync(id, registrationId, principal.UserId(),
            scanned: true, cancellationToken), jobs);
    }

    private static Results<Ok<AttendanceResult>, NotFound, Conflict<ProblemDetails>, BadRequest<ProblemDetails>> AttendanceResponse(
        AttendanceAction action, IBackgroundJobClient jobs)
    {
        // Attendance recorded after the event ends (virtual reconciliation) is invited now rather than on the
        // next minutely sweep. Earlier recordings make the dispatch a no-op.
        if (action.Result is { AlreadyRecorded: false })
            jobs.Enqueue<EventFeedbackDispatcher>(job => job.RunAsync(CancellationToken.None));

        return action.Status switch
        {
            AttendanceStatus.Recorded => TypedResults.Ok(action.Result!),
            AttendanceStatus.EventUnavailable => TypedResults.NotFound(),
            AttendanceStatus.RegistrationUnavailable => Conflict("This registration is unavailable for check-in at this event."),
            AttendanceStatus.WindowClosed => Conflict("Attendance cannot be recorded outside the check-in window."),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
    }

    private static Conflict<ProblemDetails> Conflict(string detail) => TypedResults.Conflict(new ProblemDetails
    {
        Status = StatusCodes.Status409Conflict,
        Detail = detail
    });
}
