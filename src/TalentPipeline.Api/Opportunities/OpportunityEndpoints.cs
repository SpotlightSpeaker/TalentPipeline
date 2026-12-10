using System.ComponentModel;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using TalentPipeline.Identity;
using TalentPipeline.MenteeProfiles;
using TalentPipeline.Profiles;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.Opportunities;

public static class OpportunityEndpoints
{
    public static void MapOpportunities(this IEndpointRouteBuilder endpoints)
    {
        var opportunities = endpoints.MapGroup("/api/opportunities").WithTags("Opportunities")
            .RequireAuthorization(PilotClaims.Policy);
        var board = opportunities.MapGroup("").RequireAuthorization(policy =>
            policy.RequireRole(PilotRoles.Student, PilotRoles.IbmProgramAdministrator));
        var publisher = opportunities.MapGroup("").RequireAuthorization(policy =>
            policy.RequireRole(PilotRoles.IbmProgramAdministrator));
        var mentee = opportunities.MapGroup("").RequireAuthorization(policy => policy.RequireRole(PilotRoles.Student));

        WithAccessResponses(board.MapGet("", ListAsync), "List");
        WithAccessResponses(board.MapGet("/{id:guid}", GetAsync), "Get");
        WithAccessResponses(publisher.MapPost("", PublishAsync), "Publish");
        WithAccessResponses(publisher.MapPut("/{id:guid}", EditAsync), "Edit");
        WithAccessResponses(publisher.MapPost("/{id:guid}/close", CloseAsync), "Close");
        WithAccessResponses(mentee.MapPost("/private/draft", DraftPrivateAsync), "DraftPrivate");
        WithAccessResponses(mentee.MapPost("/private", SavePrivateAsync), "SavePrivate");
        WithAccessResponses(mentee.MapGet("/tracker", TrackerAsync), "Tracker");
        WithAccessResponses(mentee.MapGet("/{id:guid}/match-factor", MatchFactorAsync), "MatchFactor");
        WithAccessResponses(mentee.MapPost("/{id:guid}/shortlist", ShortlistAsync), "Shortlist");
        WithAccessResponses(mentee.MapPost("/{id:guid}/confirm-submission", ConfirmSubmissionAsync), "ConfirmSubmission");
    }

    private static void WithAccessResponses(RouteHandlerBuilder route, string operation) => route
        .WithName($"Opportunities_{operation}")
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden);

    // Explicit query parameters instead of [AsParameters]: ASP.NET Core OpenApi 10.0.x throws an
    // InvalidCastException reading [Description] from [AsParameters] record properties.
    private static async Task<Ok<OpportunityPosting[]>> ListAsync(
        [Description("Search title, description, business unit, or requisition ID.")] string? search,
        [Description("Opportunity type, such as internship.")] string? type,
        [Description("City or other location text.")] string? location,
        [Description("On-site, hybrid, or remote.")] string? workMode,
        [Description("Posting term, such as Summer 2027.")] string? term,
        [Description("One interest tag.")] string? interestTag,
        [Description("Show deadlines on or before this date.")] DateOnly? deadlineBefore,
        [Description("Use newest or deadline order.")] string? sort,
        ClaimsPrincipal principal, PilotInstitution institution, OpportunityStore store, CancellationToken cancellationToken) =>
        TypedResults.Ok(await store.ListAsync(institution.Id, principal.UserId(), IsAdministrator(principal),
            new OpportunityBoardQuery(search, type, location, workMode, term, interestTag, deadlineBefore, sort),
            cancellationToken));

    private static async Task<Results<Ok<OpportunityPosting>, NotFound>> GetAsync(Guid id, ClaimsPrincipal principal,
        PilotInstitution institution, OpportunityStore store, CancellationToken cancellationToken)
    {
        var posting = await store.GetAsync(id, institution.Id, principal.UserId(), IsAdministrator(principal),
            cancellationToken);
        return posting is null ? TypedResults.NotFound() : TypedResults.Ok(posting);
    }

    private static async Task<Results<Created<OpportunityPosting>, ValidationProblem, Conflict<OpportunityError>>> PublishAsync(
        PublishOpportunityRequest request, ClaimsPrincipal principal, PilotInstitution institution, OpportunityRules rules,
        OpportunityStore store, CancellationToken cancellationToken)
    {
        var errors = rules.ValidateProgramPosting(request);
        if (errors.Count != 0)
            return TypedResults.ValidationProblem(errors);

        try
        {
            var posting = (await store.SaveProgramPostingAsync(null, institution.Id, principal.UserId(), request,
                new Uri(request.PostingUrl), cancellationToken))!;
            return TypedResults.Created($"/api/opportunities/{posting.Id}", posting);
        }
        catch (DuplicateOpportunityException)
        {
            return Duplicate();
        }
    }

    private static async Task<Results<Ok<OpportunityPosting>, ValidationProblem, Conflict<OpportunityError>, NotFound>> EditAsync(
        Guid id, PublishOpportunityRequest request, ClaimsPrincipal principal, PilotInstitution institution, OpportunityRules rules,
        OpportunityStore store, CancellationToken cancellationToken)
    {
        var errors = rules.ValidateProgramPosting(request);
        if (errors.Count != 0)
            return TypedResults.ValidationProblem(errors);

        try
        {
            var posting = await store.SaveProgramPostingAsync(id, institution.Id, principal.UserId(), request,
                new Uri(request.PostingUrl), cancellationToken);
            return posting is null ? TypedResults.NotFound() : TypedResults.Ok(posting);
        }
        catch (DuplicateOpportunityException)
        {
            return Duplicate();
        }
        catch (ClosedOpportunityException)
        {
            return TypedResults.Conflict(new OpportunityError("This opportunity is closed and can no longer be edited."));
        }
    }

    private static async Task<Results<NoContent, NotFound>> CloseAsync(Guid id, ClaimsPrincipal principal,
        PilotInstitution institution, OpportunityStore store, CancellationToken cancellationToken) =>
        await store.CloseAsync(id, institution.Id, principal.UserId(), cancellationToken)
            ? TypedResults.NoContent() : TypedResults.NotFound();

    private static async Task<Results<Ok<PrivatePostingDraft>, ValidationProblem, Conflict<OpportunityError>>> DraftPrivateAsync(
        DraftPrivatePostingRequest request, ClaimsPrincipal principal, PilotInstitution institution, OpportunityRules rules,
        OpportunityStore store, IBobPostingProvider bob, CancellationToken cancellationToken)
    {
        var errors = rules.ValidatePrivateDraft(request);
        if (errors.Count != 0)
            return TypedResults.ValidationProblem(errors);
        if (!await store.HasPrivatePostingRoomAsync(institution.Id, principal.UserId(), cancellationToken))
            return PrivateLimit();

        OpportunityRules.TryGetHttpsUrl(request.PostingUrl, out var url);
        if (await store.FindPrivateDuplicateAsync(institution.Id, principal.UserId(), url, null, rules.IsExternal(url),
                cancellationToken) is { } existing)
            return PrivateDuplicate(existing);
        var extraction = await bob.ExtractAsync(request.Description.Trim(), cancellationToken);
        return TypedResults.Ok(new PrivatePostingDraft(rules.IsExternal(url),
            OpportunityRules.Qualifications(extraction.Required, extraction.Preferred, false),
            SkillVocabulary.KnownLabels, bob.Version));
    }

    private static async Task<Results<Created<OpportunityPosting>, ValidationProblem, Conflict<OpportunityError>>> SavePrivateAsync(
        SavePrivatePostingRequest request, ClaimsPrincipal principal, PilotInstitution institution, OpportunityRules rules,
        OpportunityStore store, CancellationToken cancellationToken)
    {
        var errors = rules.ValidatePrivatePosting(request);
        if (errors.Count != 0)
            return TypedResults.ValidationProblem(errors);

        OpportunityRules.TryGetHttpsUrl(request.PostingUrl, out var url);
        try
        {
            var posting = await store.SavePrivatePostingAsync(institution.Id, principal.UserId(), request, url,
                rules.IsExternal(url), cancellationToken);
            return TypedResults.Created($"/api/opportunities/{posting.Id}", posting);
        }
        catch (PrivatePostingLimitException)
        {
            return PrivateLimit();
        }
        catch (DuplicateOpportunityException duplicate)
        {
            return PrivateDuplicate(duplicate.ExistingId);
        }
    }

    private static Conflict<OpportunityError> PrivateDuplicate(Guid? existingId) => TypedResults.Conflict(new OpportunityError(
        "This posting is already on your opportunity board.", existingId));

    private static Conflict<OpportunityError> PrivateLimit() => TypedResults.Conflict(new OpportunityError(
        "You already have three private postings, the most you can save."));

    /// <summary>Recalculated on every read, so approved profile and posting changes show at once.</summary>
    private static async Task<Results<Ok<MatchFactor>, NotFound>> MatchFactorAsync(Guid id, ClaimsPrincipal principal,
        PilotInstitution institution, OpportunityStore store, MenteeProfileStore profiles, CancellationToken cancellationToken)
    {
        var posting = await store.GetAsync(id, institution.Id, principal.UserId(), false, cancellationToken);
        if (posting is null)
            return TypedResults.NotFound();
        var profile = await profiles.ReadAsync(new MenteeProfileOwner(principal.UserId(), institution.Id),
            cancellationToken);
        return TypedResults.Ok(MatchFactorScoring.Score(posting, profile.Approved));
    }

    private static async Task<Ok<OpportunityApplication[]>> TrackerAsync(ClaimsPrincipal principal,
        PilotInstitution institution, OpportunityStore store, CancellationToken cancellationToken) =>
        TypedResults.Ok(await store.GetTrackerAsync(institution.Id, principal.UserId(), cancellationToken));

    private static async Task<Results<Ok<OpportunityApplication>, Conflict<OpportunityError>, NotFound>> ShortlistAsync(
        Guid id, ClaimsPrincipal principal, PilotInstitution institution, OpportunityStore store,
        CancellationToken cancellationToken)
    {
        var (application, failure) = await store.TrackAsync(id, institution.Id, principal.UserId(), false, cancellationToken);
        return failure switch
        {
            TrackingFailure.Missing => TypedResults.NotFound(),
            TrackingFailure.Closed => Closed(),
            _ => TypedResults.Ok(application!)
        };
    }

    private static async Task<Results<Ok<OpportunityApplication>, ValidationProblem, Conflict<OpportunityError>, NotFound>>
        ConfirmSubmissionAsync(Guid id, ConfirmOpportunitySubmissionRequest request, ClaimsPrincipal principal,
            PilotInstitution institution, OpportunityStore store, CancellationToken cancellationToken)
    {
        if (!request.Submitted)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                { ["Submitted"] = ["Confirm that you submitted your application on the official site."] });

        var (application, failure) = await store.TrackAsync(id, institution.Id, principal.UserId(), true, cancellationToken);
        return failure switch
        {
            TrackingFailure.Missing => TypedResults.NotFound(),
            TrackingFailure.Closed => Closed(),
            _ => TypedResults.Ok(application!)
        };
    }

    private static Conflict<OpportunityError> Duplicate() =>
        TypedResults.Conflict(new OpportunityError("An opportunity with this posting link or requisition ID already exists."));

    private static Conflict<OpportunityError> Closed() =>
        TypedResults.Conflict(new OpportunityError("This opportunity is closed or past its deadline."));

    private static bool IsAdministrator(ClaimsPrincipal principal) => principal.IsInRole(PilotRoles.IbmProgramAdministrator);
}
