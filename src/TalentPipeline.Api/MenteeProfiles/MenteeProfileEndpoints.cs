using System.Security.Claims;
using System.Security.Cryptography;
using Hangfire;
using Hangfire.AspNetCore;
using Hangfire.SqlServer;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.OpenApi;
using TalentPipeline.Identity;
using TalentPipeline.Infrastructure;

namespace TalentPipeline.MenteeProfiles;

public static class MenteeProfileEndpoints
{
    private const int MaxUploadBytes = 5 * 1024 * 1024;
    private const int MaxRequestBytes = MaxUploadBytes + 16 * 1024;
    private const string ProfilePath = "/api/mentee-profile";

    public static void AddMenteeProfiles(this IServiceCollection services, bool contractOnly)
    {
        services.AddScoped<MenteeProfileStore>();
        services.AddSingleton<ITemporaryResumeStorage, EncryptedSqlResumeStorage>();
        services.AddSingleton<IBobResumeProvider, DeterministicBobResumeProvider>();
        services.AddTransient(provider => new ResumeExtractionJob(provider.GetRequiredService<MenteeProfileStore>(),
            provider.GetRequiredService<IBobResumeProvider>(),
            provider.GetRequiredService<ILogger<ResumeExtractionJob>>()));
        services.Configure<FormOptions>(options =>
        {
            options.MemoryBufferThreshold = MaxRequestBytes;
            options.MultipartBodyLengthLimit = MaxUploadBytes;
        });

        services.AddSingleton<JobStorage>(provider =>
        {
            var connectionString = provider.GetRequiredService<SqlConnectionFactory>().ConnectionString;
            return new SqlServerStorage(() => new SqlConnection(connectionString),
                new SqlServerStorageOptions { QueuePollInterval = TimeSpan.Zero });
        });
        services.AddHangfire(configuration => configuration
            .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
            .UseSimpleAssemblyNameTypeSerializer()
            .UseRecommendedSerializerSettings());
        if (!contractOnly)
            services.AddHangfireServer((provider, options) =>
            {
                options.WorkerCount = 2;
                // Bind job activation to this host's services. Hangfire otherwise falls back to a process-wide
                // activator, so two hosts in one process (as in the API tests) can run jobs against each other's
                // database.
                options.Activator = new AspNetCoreJobActivator(provider.GetRequiredService<IServiceScopeFactory>());
            });
    }

    public static void ScheduleResumeRecovery(this WebApplication app) =>
        app.Services.GetRequiredService<IRecurringJobManager>().AddOrUpdate<ResumeExtractionJob>(
            "mentee-resume-recovery", job => job.RecoverAsync(CancellationToken.None), Cron.Minutely());

    public static void MapMenteeProfiles(this IEndpointRouteBuilder endpoints)
    {
        var profile = endpoints.MapGroup(ProfilePath).WithTags("MenteeProfile")
            .RequireAuthorization(PilotClaims.Policy)
            .RequireAuthorization(policy => policy.RequireRole(PilotRoles.Student))
            .WithMetadata(new ProducesResponseTypeAttribute(StatusCodes.Status401Unauthorized),
                new ProducesResponseTypeAttribute(StatusCodes.Status403Forbidden));

        profile.MapGet("", ReadAsync).WithName("MenteeProfile_Read");
        profile.MapPost("/resumes", UploadAsync)
            .WithName("MenteeProfile_Upload")
            .WithMetadata(new RequestSizeLimitAttribute(MaxRequestBytes))
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                if (operation.RequestBody?.Content?["multipart/form-data"].Schema is OpenApiSchema form)
                    form.Properties!["file"] = new OpenApiSchema
                    {
                        Type = JsonSchemaType.String, Format = "binary", Description = "The resume file."
                    };
                return Task.CompletedTask;
            })
            .DisableAntiforgery();
        profile.MapPut("/resumes/{uploadId:guid}/draft", ReviseAsync).WithName("MenteeProfile_Revise");
        profile.MapPost("/resumes/{uploadId:guid}/approve", ApproveAsync).WithName("MenteeProfile_Approve");
        profile.MapDelete("/draft", DiscardDraftAsync).WithName("MenteeProfile_DiscardDraft");
    }

    private static async Task<Ok<MenteeProfileResponse>> ReadAsync(ClaimsPrincipal caller, MenteeProfileStore store,
        CancellationToken cancellationToken) =>
        TypedResults.Ok(await store.ReadAsync(GetOwner(caller), cancellationToken));

    private static async Task<Results<Accepted<ResumeUploadReceipt>, ValidationProblem, StatusCodeHttpResult>> UploadAsync(
        [FromForm(Name = "file")] IFormFile file, ClaimsPrincipal caller, MenteeProfileStore store,
        IBackgroundJobClient jobs, ILogger<ResumeExtractionJob> logger,
        CancellationToken cancellationToken)
    {
        var format = Path.GetExtension(file.FileName.AsSpan()).TrimStart('.').ToString().ToLowerInvariant();
        if (format is not ("pdf" or "docx" or "txt") || file.Length is <= 0 or > MaxUploadBytes)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["file"] = ["Choose a non-empty PDF, DOCX, or TXT resume up to 5 MB."]
            });

        var bytes = new byte[(int)file.Length];
        Guid uploadId;
        try
        {
            await using var input = file.OpenReadStream();
            await input.ReadExactlyAsync(bytes, cancellationToken);
            uploadId = await store.CreateUploadAsync(GetOwner(caller), format, bytes, cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }

        try
        {
            jobs.Enqueue<ResumeExtractionJob>(job => job.RunAsync(uploadId, CancellationToken.None));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // The recurring recovery job picks up committed uploads if the enqueue does not complete.
            logger.LogWarning("Resume extraction {UploadId} is waiting for recovery scheduling", uploadId);
        }
        return TypedResults.Accepted(ProfilePath, new ResumeUploadReceipt(uploadId));
    }

    private static async Task<Results<NoContent, ValidationProblem, Conflict>> ReviseAsync(Guid uploadId,
        ResumeDraftRevision request, ClaimsPrincipal caller, MenteeProfileStore store, CancellationToken cancellationToken)
    {
        var safe = request.Evidence is { } evidence ? ResumeRedaction.ValidateEvidence(evidence) : null;
        if (safe is null)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["evidence"] = ["Enter at least one supported professional term or years of experience (0 to 70). Remove personal details."]
            });

        return await store.ReviseAsync(GetOwner(caller), uploadId, request.Revision, safe, cancellationToken)
            ? TypedResults.NoContent() : TypedResults.Conflict();
    }

    private static async Task<Results<NoContent, Conflict>> ApproveAsync(Guid uploadId, ResumeDraftApproval request, ClaimsPrincipal caller,
        MenteeProfileStore store, CancellationToken cancellationToken) =>
        await store.ApproveAsync(GetOwner(caller), uploadId, request.Revision, cancellationToken) ? TypedResults.NoContent() : TypedResults.Conflict();

    private static async Task<Results<NoContent, NotFound, Conflict>> DiscardDraftAsync(ClaimsPrincipal caller,
        MenteeProfileStore store, CancellationToken cancellationToken) =>
        await store.DiscardDraftAsync(GetOwner(caller), cancellationToken) switch
        {
            DiscardDraftResult.Success => TypedResults.NoContent(),
            DiscardDraftResult.NoApprovedProfile => TypedResults.Conflict(),
            _ => TypedResults.NotFound(),
        };

    private static MenteeProfileOwner GetOwner(ClaimsPrincipal caller) => new(
        caller.UserId(),
        Guid.Parse(caller.FindFirstValue(PilotClaims.Institution)!));
}
