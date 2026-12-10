using System.Security.Claims;
using System.Security.Cryptography;
using Hangfire;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.OpenApi;
using TalentPipeline.Identity;
using TalentPipeline.Infrastructure;
using TalentPipeline.MenteeProfiles;
using TalentPipeline.Notifications;
using TalentPipeline.Opportunities;

namespace TalentPipeline.Referrals;

public static class ReferralEndpoints
{
    private const int MaxRequestBytes = ReferralRules.MaxAttachmentBytes + 16 * 1024;

    public static void AddReferrals(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ReferralOptions>(configuration.GetSection("Pilot:Referrals"));
        services.AddSingleton<IReferralAttachmentStorage, EncryptedSqlReferralAttachmentStorage>();
        services.AddScoped<ReferralStore>();
        services.AddScoped<ReferralRetentionJob>();
    }

    public static void ScheduleReferralRetention(this WebApplication app) =>
        app.Services.GetRequiredService<IRecurringJobManager>().AddOrUpdate<ReferralRetentionJob>(
            ReferralRetentionJob.RecurringJobId, job => job.RunAsync(CancellationToken.None), Cron.Hourly());

    public static void MapReferrals(this IEndpointRouteBuilder endpoints)
    {
        var referrals = endpoints.MapGroup("/api/referrals").WithTags("Referrals")
            .RequireAuthorization(PilotClaims.Policy);
        var mentee = referrals.MapGroup("").RequireAuthorization(policy => policy.RequireRole(PilotRoles.Student));
        var mentor = referrals.MapGroup("").RequireAuthorization(policy => policy.RequireRole(PilotRoles.Mentor));
        var participant = referrals.MapGroup("").RequireAuthorization(policy =>
            policy.RequireRole(PilotRoles.Student, PilotRoles.Mentor));

        WithAccessResponses(mentee.MapGet("", MineAsync), "Mine");
        WithAccessResponses(mentee.MapPost("", SendAsync), "Send")
            .WithMetadata(new RequestSizeLimitAttribute(MaxRequestBytes))
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                // Describe the form as one flat object so generated clients take the file as binary content.
                if (operation.RequestBody?.Content?["multipart/form-data"].Schema is OpenApiSchema form)
                {
                    form.AllOf = null;
                    form.Properties = new Dictionary<string, IOpenApiSchema>
                    {
                        ["opportunityId"] = new OpenApiSchema
                        {
                            Type = JsonSchemaType.String, Format = "uuid",
                            Description = "A saved or applied-to opportunity."
                        },
                        ["note"] = new OpenApiSchema
                        {
                            Type = JsonSchemaType.String, MaxLength = ReferralRules.NoteMaxLength,
                            Description = "A short note to the mentor."
                        },
                        ["file"] = new OpenApiSchema
                        {
                            Type = JsonSchemaType.String, Format = "binary",
                            Description = "The resume to share, PDF or DOCX."
                        }
                    };
                }
                return Task.CompletedTask;
            })
            .DisableAntiforgery();
        WithAccessResponses(mentee.MapPost("/{id:guid}/reply", ReplyAsync), "Reply");
        WithAccessResponses(mentee.MapPost("/{id:guid}/withdraw", WithdrawAsync), "Withdraw");
        WithAccessResponses(mentee.MapDelete("/{id:guid}/attachment", DeleteAttachmentAsync), "DeleteAttachment");
        WithAccessResponses(participant.MapGet("/{id:guid}/attachment", DownloadAsync), "DownloadAttachment")
            .Produces(StatusCodes.Status200OK, typeof(Stream), "application/pdf",
                "application/vnd.openxmlformats-officedocument.wordprocessingml.document");
        WithAccessResponses(mentor.MapGet("/inbox", InboxAsync), "Inbox");
        WithAccessResponses(mentor.MapPost("/{id:guid}/approve", (Guid id, ClaimsPrincipal principal,
            PilotInstitution institution, ReferralStore store, CancellationToken cancellationToken) =>
            DecideAsync(id, MentorDecision.Approve, null, null, principal, institution, store, cancellationToken)), "Approve");
        WithAccessResponses(mentor.MapPost("/{id:guid}/request-information", RequestInformationAsync), "RequestInformation");
        WithAccessResponses(mentor.MapPost("/{id:guid}/decline", DeclineAsync), "Decline");
        WithAccessResponses(mentor.MapPost("/{id:guid}/record-submission", (Guid id, ClaimsPrincipal principal,
            PilotInstitution institution, ReferralStore store, CancellationToken cancellationToken) =>
            DecideAsync(id, MentorDecision.RecordSubmitted, null, null, principal, institution, store, cancellationToken)),
            "RecordSubmission");
    }

    private static RouteHandlerBuilder WithAccessResponses(RouteHandlerBuilder route, string operation) => route
        .WithName($"Referrals_{operation}")
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden);

    private static async Task<Ok<MenteeReferralOverview>> MineAsync(ClaimsPrincipal principal, PilotInstitution institution,
        ReferralStore store, CancellationToken cancellationToken) =>
        TypedResults.Ok(await store.ReadMenteeOverviewAsync(institution.Id, principal.UserId(), cancellationToken));

    private static async Task<Ok<MentorReferral[]>> InboxAsync(ClaimsPrincipal principal, PilotInstitution institution,
        ReferralStore store, CancellationToken cancellationToken) =>
        TypedResults.Ok(await store.ReadInboxAsync(institution.Id, principal.UserId(), cancellationToken));

    /// <summary>Sends a referral request for a saved or applied-to opportunity to the mentee's current mentor.</summary>
    private static async Task<Results<Created<MenteeReferral>, ValidationProblem, Conflict<ReferralError>, NotFound,
            StatusCodeHttpResult>> SendAsync(
        [FromForm(Name = "opportunityId")] Guid opportunityId, [FromForm(Name = "note")] string note,
        [FromForm(Name = "file")] IFormFile file, ClaimsPrincipal principal,
        PilotInstitution institution, OpportunityStore opportunities, MenteeProfileStore profiles, ReferralStore store,
        IPilotMailSender mail, ILogger<ReferralStore> logger, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var trimmedNote = note?.Trim() ?? "";
        if (trimmedNote.Length is 0 or > ReferralRules.NoteMaxLength)
            errors["note"] = [$"Write a note to your mentor of up to {ReferralRules.NoteMaxLength} characters."];
        if (file.Length is <= 0 or > ReferralRules.MaxAttachmentBytes)
            errors["file"] = ["Attach a non-empty PDF or DOCX resume up to 5 MB."];
        if (errors.Count != 0)
            return TypedResults.ValidationProblem(errors);

        var participantId = principal.UserId();
        var bytes = new byte[(int)file.Length];
        try
        {
            await using (var input = file.OpenReadStream())
                await input.ReadExactlyAsync(bytes, cancellationToken);
            var format = ReferralRules.AttachmentFormat(file.FileName, bytes);
            if (format is null)
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["file"] = ["Attach a non-empty PDF or DOCX resume up to 5 MB."]
                });

            var posting = await opportunities.GetAsync(opportunityId, institution.Id, participantId, false, cancellationToken);
            if (posting is null)
                return TypedResults.NotFound();
            var profile = await profiles.ReadAsync(new MenteeProfileOwner(participantId, institution.Id), cancellationToken);
            var matchFactor = ReferralRules.Summarize(MatchFactorScoring.Score(posting, profile.Approved));

            var (created, mentorEmail, failure) = await store.CreateAsync(institution.Id, participantId, posting,
                trimmedNote, matchFactor, format, bytes, cancellationToken);
            if (failure is { } refusal)
                return refusal == ReferralFailure.NotFound ? TypedResults.NotFound() : Conflict(refusal);

            await NotifyMentorAsync(mail, logger, mentorEmail!, cancellationToken);
            return TypedResults.Created($"/api/referrals/{created!.Id}", created);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    // The request is already committed and the mentor has an in-app notification, so a mail failure is logged
    // rather than undoing the request.
    private static async Task NotifyMentorAsync(IPilotMailSender mail, ILogger logger, string mentorEmail,
        CancellationToken cancellationToken)
    {
        try
        {
            await mail.SendAsync(new PilotMail(mentorEmail, "New referral request in Talent Pipeline", """
                Your mentee sent you a referral request.

                Sign in to Talent Pipeline and open Referrals to review the posting, their note, and the resume they shared.
                """), cancellationToken);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            logger.LogWarning("Referral request mail failed with {ErrorType}", error.GetType().Name);
        }
    }

    private static async Task<Results<Ok<MenteeReferral>, ValidationProblem, Conflict<ReferralError>, NotFound>> ReplyAsync(
        Guid id, ReferralMessageRequest request, ClaimsPrincipal principal, PilotInstitution institution, ReferralStore store,
        CancellationToken cancellationToken)
    {
        if (Message(request.Message) is not { } message)
            return MessageRequired();
        var (updated, failure) = await store.ReplyAsync(institution.Id, principal.UserId(), id, message,
            cancellationToken);
        return MenteeResult(updated, failure);
    }

    private static async Task<Results<Ok<MenteeReferral>, ValidationProblem, Conflict<ReferralError>, NotFound>> WithdrawAsync(
        Guid id, ClaimsPrincipal principal, PilotInstitution institution, ReferralStore store,
        CancellationToken cancellationToken)
    {
        var (updated, failure) = await store.WithdrawAsync(institution.Id, principal.UserId(), id, cancellationToken);
        return MenteeResult(updated, failure);
    }

    /// <summary>Removes the shared resume. The request and its status history remain; repeating the call is safe.</summary>
    private static async Task<Results<Ok<MenteeReferral>, NotFound>> DeleteAttachmentAsync(Guid id, ClaimsPrincipal principal,
        PilotInstitution institution, ReferralStore store, CancellationToken cancellationToken) =>
        await store.DeleteAttachmentAsync(institution.Id, principal.UserId(), id, cancellationToken) is { } updated
            ? TypedResults.Ok(updated) : TypedResults.NotFound();

    private static async Task<Results<FileContentHttpResult, NotFound>> DownloadAsync(Guid id, HttpContext context,
        ClaimsPrincipal principal, PilotInstitution institution, ReferralStore store, CancellationToken cancellationToken)
    {
        if (await store.ReadAttachmentAsync(institution.Id, principal.UserId(), id, cancellationToken) is not
            { } attachment)
            return TypedResults.NotFound();
        context.Response.Headers.CacheControl = "no-store";
        return TypedResults.File(attachment.Content, ReferralRules.ContentType(attachment.Format),
            $"referral-resume.{attachment.Format}");
    }

    private static async Task<Results<Ok<MentorReferral>, ValidationProblem, Conflict<ReferralError>, NotFound>>
        RequestInformationAsync(Guid id, ReferralMessageRequest request, ClaimsPrincipal principal,
            PilotInstitution institution, ReferralStore store, CancellationToken cancellationToken) =>
        Message(request.Message) is { } question
            ? await DecideAsync(id, MentorDecision.RequestInformation, null, question, principal, institution, store,
                cancellationToken)
            : MessageRequired();

    private static async Task<Results<Ok<MentorReferral>, ValidationProblem, Conflict<ReferralError>, NotFound>> DeclineAsync(
        Guid id, DeclineReferralRequest request, ClaimsPrincipal principal, PilotInstitution institution,
        ReferralStore store, CancellationToken cancellationToken)
    {
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        if (reason is not null && !ReferralRules.DeclineReasons.Contains(reason))
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["reason"] = ["Choose a reason from the list or leave it blank."]
            });
        var message = string.IsNullOrWhiteSpace(request.Message) ? null : request.Message.Trim();
        if (message?.Length > ReferralRules.MessageMaxLength)
            return MessageRequired();
        return await DecideAsync(id, MentorDecision.Decline, reason, message, principal, institution, store,
            cancellationToken);
    }

    private static async Task<Results<Ok<MentorReferral>, ValidationProblem, Conflict<ReferralError>, NotFound>> DecideAsync(
        Guid id, MentorDecision decision, string? reason, string? message, ClaimsPrincipal principal,
        PilotInstitution institution, ReferralStore store, CancellationToken cancellationToken)
    {
        var (updated, failure) = await store.DecideAsync(institution.Id, principal.UserId(), id, decision, reason,
            message, cancellationToken);
        return failure switch
        {
            null => TypedResults.Ok(updated!),
            ReferralFailure.NotFound => TypedResults.NotFound(),
            _ => Conflict(failure.Value)
        };
    }

    private static Results<Ok<MenteeReferral>, ValidationProblem, Conflict<ReferralError>, NotFound> MenteeResult(
        MenteeReferral? updated, ReferralFailure? failure) => failure switch
    {
        null => TypedResults.Ok(updated!),
        ReferralFailure.NotFound => TypedResults.NotFound(),
        _ => Conflict(failure.Value)
    };

    private static string? Message(string? text) =>
        string.IsNullOrWhiteSpace(text) || text.Trim().Length > ReferralRules.MessageMaxLength ? null : text.Trim();

    private static ValidationProblem MessageRequired() => TypedResults.ValidationProblem(new Dictionary<string, string[]>
    {
        ["message"] = [$"Write a message of up to {ReferralRules.MessageMaxLength} characters."]
    });

    private static Conflict<ReferralError> Conflict(ReferralFailure failure) => TypedResults.Conflict(new ReferralError(
        failure switch
        {
            ReferralFailure.NoCurrentMentor => "You need a current mentor before you can request a referral.",
            ReferralFailure.NotTracked => "Save this opportunity or confirm your application before requesting a referral.",
            ReferralFailure.OpportunityClosed => "This opportunity is closed.",
            ReferralFailure.AlreadyOpen => "You already have an open referral request for this opportunity.",
            ReferralFailure.LimitReached => "You have reached the limit of open referral requests. Wait for a decision or withdraw a request.",
            _ => "This referral request has changed. Refresh to see its current status."
        }));
}
