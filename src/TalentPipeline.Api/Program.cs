using System.Security.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.FileProviders;
using TalentPipeline.Analytics;
using TalentPipeline.Contacts;
using TalentPipeline.Events;
using TalentPipeline.Feedback;
using TalentPipeline.Identity;
using TalentPipeline.Infrastructure;
using TalentPipeline.Matching;
using TalentPipeline.MenteeProfiles;
using TalentPipeline.Notifications;
using TalentPipeline.Offboarding;
using TalentPipeline.Opportunities;
using TalentPipeline.Profiles;
using TalentPipeline.Referrals;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options =>
    options.ConfigureHttpsDefaults(https => https.SslProtocols = SslProtocols.Tls13));
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole();
builder.Services.AddOpenApi(options => options.AddDocumentTransformer((document, _, _) =>
{
    document.Servers?.Clear();
    return Task.CompletedTask;
}));
var contractOnly = builder.Environment.IsEnvironment("Contract");
var dataProtection = builder.Services.AddDataProtection()
    .SetApplicationName("TalentPipeline");
if (contractOnly || builder.Environment.IsEnvironment("Testing"))
    dataProtection.UseEphemeralDataProtectionProvider();
builder.Services.AddValidation();
var institution = builder.Configuration.GetSection("Pilot:Institution").Get<PilotInstitution>()
    ?? throw new InvalidOperationException("Configure Pilot:Institution.");
builder.Services.AddSingleton(institution);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<EventStore>();
builder.Services.AddSingleton<EventCheckInTokens>();
builder.Services.AddScoped<InAppNotificationStore>();
builder.Services.AddEventFeedback();
builder.Services.AddProgramFeedback();
builder.Services.AddMeetingFeedback();
builder.Services.AddMentorScorecards();
builder.Services.AddSingleton<SqlConnectionFactory>();
builder.Services.AddSingleton<PilotDatabase>();
builder.Services.AddScoped<IdentityAudit>();
builder.Services.AddScoped<PilotAccountService>();
builder.Services.AddScoped<PilotAdminHandoff>();
builder.Services.Configure<PilotMailOptions>(builder.Configuration.GetSection("Pilot:Mail"));
builder.Services.AddSingleton<IPilotMailSender, MailKitPilotMailSender>();
builder.Services.Configure<PilotAdminHandoffOptions>(options =>
{
    builder.Configuration.GetSection("Pilot:AdminHandoff").Bind(options);
    options.Path ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TalentPipeline", "pilot-admin-credential.txt");
});
builder.Services.AddMenteeProfiles(contractOnly);
builder.Services.AddScoped<MentorProfileStore>();
builder.Services.AddSingleton<OpportunityRules>();
builder.Services.AddSingleton<IBobPostingProvider, DeterministicBobPostingProvider>();
builder.Services.AddScoped<OpportunityStore>();
builder.Services.AddScoped<MatchingStore>();
builder.Services.AddScoped<ContactDirectoryStore>();
builder.Services.AddScoped<OffboardingStore>();
builder.Services.AddScoped<ReassignmentStore>();
builder.Services.AddTransient<ReassignmentNoticeDispatcher>();
builder.Services.AddParticipationAnalytics();
builder.Services.AddScoped<ScoringVersionStore>();
builder.Services.AddReferrals(builder.Configuration);

builder.Services.AddIdentityCore<PilotUser>(options =>
    {
        options.User.RequireUniqueEmail = true;
        options.Password.RequiredLength = 12;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(30);
        options.Tokens.PasswordResetTokenProvider = PasswordResetTokenProvider.Name;
    })
    .AddUserStore<SqlPilotUserStore>()
    .AddClaimsPrincipalFactory<PilotClaimsPrincipalFactory>()
    .AddSignInManager()
    .AddDefaultTokenProviders()
    .AddTokenProvider<PasswordResetTokenProvider>(PasswordResetTokenProvider.Name);

builder.Services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.Zero);
builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme)
    .AddCookie(IdentityConstants.ApplicationScheme, options =>
    {
        options.Cookie.Name = "talent-pilot-session";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.ExpireTimeSpan = TimeSpan.FromMinutes(30);
        options.SlidingExpiration = true;
        options.Events.OnSigningIn = context =>
        {
            var admin = context.Principal?.IsInRole(PilotRoles.IbmProgramAdministrator) == true
                || context.Principal?.IsInRole(PilotRoles.UniversityAdministrator) == true;
            var issued = context.Properties.IssuedUtc ?? TimeProvider.System.GetUtcNow();
            context.Properties.ExpiresUtc = issued.AddMinutes(admin ? 10 : 15);
            return Task.CompletedTask;
        };
        options.Events.OnValidatePrincipal = SecurityStampValidator.ValidatePrincipalAsync;
        options.Events.OnRedirectToLogin = context => SetCookieStatus(context, StatusCodes.Status401Unauthorized);
        options.Events.OnRedirectToAccessDenied = context => SetCookieStatus(context, StatusCodes.Status403Forbidden);
    })
    // The security stamp validator signs this scheme out when a password change or reset ends a session.
    .AddCookie(IdentityConstants.TwoFactorRememberMeScheme);
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(PilotClaims.Policy, policy => policy.RequireAuthenticatedUser()
        .RequireClaim(PilotClaims.Institution, institution.Id.ToString())
        .RequireAssertion(context => !context.User.HasClaim(claim => claim.Type == PilotClaims.PasswordChangeRequired)))
    .AddPolicy(PilotClaims.SignedInPolicy, policy => policy.RequireAuthenticatedUser()
        .RequireClaim(PilotClaims.Institution, institution.Id.ToString()));

var app = builder.Build();

var mailOpts = app.Services.GetRequiredService<IOptions<PilotMailOptions>>().Value;
app.Logger.LogInformation("SMTP: host={Host} port={Port} pickup={Pickup}",
    mailOpts.Host, mailOpts.Port, mailOpts.PickupDirectory ?? "(none)");

if (!contractOnly)
{
    await app.Services.GetRequiredService<PilotDatabase>().InitializeAsync();
    await using (var scope = app.Services.CreateAsyncScope())
        await scope.ServiceProvider.GetRequiredService<PilotAdminHandoff>().EnsureAsync();
    app.ScheduleResumeRecovery();
    app.ScheduleEventFeedback();
    app.ScheduleProgramFeedback();
    app.ScheduleMeetingFeedback();
    app.ScheduleParticipationRefresh();
    app.ScheduleReassignmentNotices();
    app.ScheduleReferralRetention();
}

app.UseSameOriginWrites();
app.UseAuthentication();
app.UseAuthorization();
if (contractOnly)
{
    app.Use(async (context, next) =>
    {
        if (!context.Request.Path.StartsWithSegments("/openapi"))
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        await next(context);
    });
}

app.MapOpenApi();
app.MapPilotIdentity();
app.MapMenteeProfiles();
app.MapPilotEvents();
app.MapPilotAttendance();
app.MapPilotNotifications();
app.MapEventFeedback();
app.MapProgramFeedback();
app.MapMentorshipMeetings();
app.MapMeetingFeedback();
app.MapMentorScorecards();
app.MapMentorProfiles();
app.MapOpportunities();
app.MapPilotMatching();
app.MapContactDirectory();
app.MapPilotOffboarding();
app.MapPilotReassignment();
app.MapParticipationAnalytics();
app.MapPilotScoringVersions();
app.MapReferrals();
app.MapFallback("/api/{**path}", () => TypedResults.NotFound());

var spaPath = builder.Configuration["Pilot:SpaPath"];
if (!string.IsNullOrWhiteSpace(spaPath))
{
    var files = new PhysicalFileProvider(Path.GetFullPath(spaPath, app.Environment.ContentRootPath));
    app.UseStaticFiles(new StaticFileOptions { FileProvider = files });
    app.MapFallbackToFile("index.html", new StaticFileOptions { FileProvider = files });
}
else if (!contractOnly)
{
    app.UseStaticFiles();
    app.MapFallbackToFile("index.html");
}

await app.RunAsync();

static Task SetCookieStatus(RedirectContext<CookieAuthenticationOptions> context, int statusCode)
{
    context.Response.StatusCode = statusCode;
    return Task.CompletedTask;
}

public partial class Program;
