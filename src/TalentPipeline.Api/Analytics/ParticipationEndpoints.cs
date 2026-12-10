using System.ComponentModel;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using TalentPipeline.Identity;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Analytics;

public static class ParticipationEndpoints
{
    public static void MapParticipationAnalytics(this IEndpointRouteBuilder endpoints)
    {
        var analytics = endpoints.MapGroup("/api/analytics/participation").WithTags("Analytics")
            .RequireAuthorization(PilotClaims.Policy)
            .RequireAuthorization(policy => policy.RequireRole(PilotRoles.UniversityAdministrator,
                PilotRoles.IbmProgramAdministrator));

        WithAccessResponses(analytics.MapGet("", ReportAsync), "Report");
        WithAccessResponses(analytics.MapPost("/refresh", RefreshAsync), "Refresh");
        WithAccessResponses(analytics.MapGet("/export", ExportAsync)
            .Produces(StatusCodes.Status200OK, typeof(Stream), "text/csv"), "Export");
        WithAccessResponses(analytics.MapPost("/summary", SummarizeAsync), "Summarize");
    }

    private static void WithAccessResponses(RouteHandlerBuilder route, string operation) => route
        .WithName($"ParticipationAnalytics_{operation}")
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden);

    // The pilot runs one university. University Administrators are scoped to it, and the IBM program scope is the
    // set of participating universities, which is the same single institution.
    // Explicit query parameters instead of [AsParameters]: ASP.NET Core OpenApi 10.0.x throws an
    // InvalidCastException reading [Description] from [AsParameters] record properties.
    private static async Task<Results<Ok<ParticipationReport>, ValidationProblem>> ReportAsync(
        [Description("Student or Mentor; empty for all participants.")] string? role,
        [Description("First UTC activity date to include; moved back to the Monday of its week.")] DateOnly? from,
        [Description("Last UTC activity date to include; moved forward to the Sunday of its week.")] DateOnly? to,
        PilotInstitution institution, ParticipationStore store, CancellationToken cancellationToken)
    {
        var filter = new ParticipationFilter(role, from, to);
        var errors = filter.Validate();
        if (errors.Count != 0)
            return TypedResults.ValidationProblem(errors);

        return TypedResults.Ok(ParticipationReportBuilder.Build(institution.Name,
            await store.ReadLatestAsync(institution.Id, cancellationToken), filter.ToWholeWeeks()));
    }

    private static async Task<Ok<ParticipationReport>> RefreshAsync(PilotInstitution institution,
        ParticipationStore store, CancellationToken cancellationToken)
    {
        await store.RefreshAsync(institution.Id, "Manual", cancellationToken);
        return TypedResults.Ok(ParticipationReportBuilder.Build(institution.Name,
            await store.ReadLatestAsync(institution.Id, cancellationToken), new ParticipationFilter(null, null, null)));
    }

    // The summary describes the same filtered, suppressed report the administrator sees.
    private static async Task<Results<Ok<AnalyticsSummary>, ValidationProblem, Conflict<ProblemDetails>>> SummarizeAsync(
        [Description("Student or Mentor; empty for all participants.")] string? role,
        [Description("First UTC activity date to include; moved back to the Monday of its week.")] DateOnly? from,
        [Description("Last UTC activity date to include; moved forward to the Sunday of its week.")] DateOnly? to,
        ClaimsPrincipal principal, PilotInstitution institution, ParticipationStore store, AnalyticsSummaries summaries,
        CancellationToken cancellationToken)
    {
        var report = await ReportAsync(role, from, to, institution, store, cancellationToken);
        if (report.Result is not Ok<ParticipationReport> { Value: { } value })
            return (ValidationProblem)report.Result;

        var administratorId = principal.UserId();
        return await summaries.CreateAsync(value, institution.Id, administratorId, cancellationToken) is { } summary
            ? TypedResults.Ok(summary)
            : TypedResults.Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Refresh the dashboard before asking for a summary."
            });
    }

    private static async Task<Results<FileContentHttpResult, ValidationProblem>> ExportAsync(
        [Description("Student or Mentor; empty for all participants.")] string? role,
        [Description("First UTC activity date to include; moved back to the Monday of its week.")] DateOnly? from,
        [Description("Last UTC activity date to include; moved forward to the Sunday of its week.")] DateOnly? to,
        PilotInstitution institution, ParticipationStore store, CancellationToken cancellationToken)
    {
        var report = await ReportAsync(role, from, to, institution, store, cancellationToken);
        if (report.Result is not Ok<ParticipationReport> { Value: { } value })
            return (ValidationProblem)report.Result;

        var stamp = value.RefreshedAt?.UtcDateTime.ToString("yyyyMMdd-HHmm") ?? "not-refreshed";
        return TypedResults.File(Encoding.UTF8.GetBytes(ParticipationCsv.Write(value)), "text/csv",
            $"participation-{stamp}.csv");
    }
}
