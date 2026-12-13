using MobileGnollHackLogger.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Overseer.Services;
using GnollHackServer.Data;
using Microsoft.AspNetCore.Identity.UI.Services;
using Overseer.Middleware;
using Overseer.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.StaticFiles;
using System.IO.Compression;
using System.Text.RegularExpressions;

var builder = WebApplication.CreateBuilder(args);
string? connectionString = builder.Configuration["ConnectionStrings:SqlDatabaseConnection"];

string? emailConnectionString = builder.Configuration["ConnectionStrings:EmailConnection"];
if (!string.IsNullOrEmpty(emailConnectionString))
{
    EmailSender.ConnectionString = emailConnectionString;
}

// NOTE: No MigrationsAssembly needed — Overseer does not run migrations
builder.Services.AddDbContext<ApplicationDbContext>(options => options.UseSqlServer(connectionString));

// Register ASP.NET Identity (API only - no Razor UI pages)
builder.Services.AddIdentityCore<ApplicationUser>(options =>
{
    options.SignIn.RequireConfirmedAccount = true;
    options.User.RequireUniqueEmail = true;

    /* Length carries far more entropy per unit of user annoyance than composition rules do,
       so the minimum rises and the default character classes are kept as they were rather
       than tightened. Existing passwords are unaffected: this is checked on set, not on
       sign-in. */
    options.Password.RequiredLength = 12;

    /* The website signs in against the same accounts and their shared lockout fields, so both
       apps read these from an identical IdentityLockout section. */
    options.Lockout.MaxFailedAccessAttempts = builder.Configuration.GetValue("IdentityLockout:MaxFailedAccessAttempts", 10);
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(builder.Configuration.GetValue("IdentityLockout:LockoutMinutes", 15));
    options.Lockout.AllowedForNewUsers = true;
})
.AddEntityFrameworkStores<ApplicationDbContext>()
/* Required for the TOTP sign-in step. AddIdentityCore registers no token providers, so
   without this UserManager.VerifyTwoFactorTokenAsync throws NotSupportedException for the
   "Authenticator" provider and GetValidTwoFactorProvidersAsync returns nothing -- which means
   PasswordSignInAsync never reports RequiresTwoFactor in the first place. The Razor app gets
   these from AddDefaultIdentity, which is why TOTP could be enabled there and then not
   honoured here. */
.AddDefaultTokenProviders()
.AddSignInManager<GnollHackServer.Data.Security.GnollHackSignInManager>();

// A ban, a lockout or Sign out everywhere renews the security stamp; signed-in cookies see it within this interval.
builder.Services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval =
    TimeSpan.FromMinutes(builder.Configuration.GetValue("IdentityLockout:SecurityStampValidationMinutes", 5)));

// Throttles failed sign-ins on /api/session/create in place of Identity lockout. The blocks of existing accounts
// are mirrored to GameSignInBlocks, where the Users tab shows and clears them.
var gameApiSignInThrottle = new GnollHackServer.Data.Security.GameApiSignInThrottle(
    GnollHackServer.Data.Security.GameApiSignInThrottleOptions.FromConfiguration(builder.Configuration));
builder.Services.AddSingleton(gameApiSignInThrottle);
builder.Services.AddSingleton(new GnollHackServer.Data.Security.GameSignInBlockSync(
    gameApiSignInThrottle, MobileGnollHackLogger.Data.GameSignInBlockSource.Overseer));

builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme)
    .AddCookie(IdentityConstants.ApplicationScheme, options =>
    {
        // Explicitly configure session lifetime
        options.ExpireTimeSpan = TimeSpan.FromDays(14);
        options.SlidingExpiration = true; // Refresh the cookie if accessed past halfway point
        options.Cookie.MaxAge = options.ExpireTimeSpan; // CRITICAL: Fix for iOS WKWebView dropping cookies when backgrounded

        /* Pinned rather than left to the framework default: the auth cookie must never travel
           over plain HTTP, and Lax is the strictest SameSite that still survives the
           game-client handoff, which arrives as a top-level GET navigation from
           account.gnollhack.com. Strict would drop the cookie on that navigation. */
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.HttpOnly = true;

        options.Events.OnValidatePrincipal = SecurityStampValidator.ValidatePrincipalAsync; // CRITICAL: Prevent stale cookies
        // Override default cookie behavior for SPA — return 401/403 instead of HTML redirects
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = 401;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = 403;
            return Task.CompletedTask;
        };
    })
    .AddCookie(IdentityConstants.ExternalScheme) // CRITICAL: Required for SignInManager cleanup
    .AddCookie(IdentityConstants.TwoFactorUserIdScheme); // CRITICAL: Required for SignInManager cleanup

builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-XSRF-TOKEN"; // Expected by Angular
});

/* Data Protection keys sign the auth and antiforgery cookies. Left at the default they live
   in the profile of whatever account the process runs as and are regenerated when that
   profile is not loaded, which silently signs every user out on a restart.

   The path is deliberately configuration-only, with no fallback: where the keys belong is a
   deployment and custody decision, not something to guess at. Absent the setting the
   framework default stands, exactly as before this line existed. */
string? dataProtectionKeyPath = builder.Configuration["PrivacySettings:DataProtectionKeysPath"];
if (!string.IsNullOrWhiteSpace(dataProtectionKeyPath))
{
    Directory.CreateDirectory(dataProtectionKeyPath);
    builder.Services.AddDataProtection()
        .SetApplicationName("GnollHackOverseer")
        .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeyPath));
}

builder.Services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, Overseer.Security.AdminHandler>();
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("AdminOnly", policy => policy.AddRequirements(new Overseer.Security.AdminRequirement()));
});
builder.Services.AddControllersWithViews(options => 
{
    options.Filters.Add(new Microsoft.AspNetCore.Mvc.AutoValidateAntiforgeryTokenAttribute()); // CRITICAL: Enforce CSRF validation globally
});
builder.Services.AddProblemDetails();
builder.Services.AddMemoryCache(options => options.SizeLimit = 10000); // Size limit to prevent DoS

// Register Overseer services
builder.Services.AddHttpClient();
builder.Services.AddHttpClient("GitHub", client =>
{
    client.BaseAddress = new Uri("https://api.github.com");
    client.DefaultRequestHeaders.Add("Accept", "application/vnd.github+json");
    client.DefaultRequestHeaders.Add("User-Agent", "GnollHack-Overseer");
    client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
    client.Timeout = TimeSpan.FromSeconds(15);
});
// Obsolete: NetHackWiki is protected by Cloudflare WAF which blocks automated bot requests with HTTP 403 Forbidden.
// builder.Services.AddHttpClient("NetHackWiki", client =>
// {
//     client.BaseAddress = new Uri("https://nethackwiki.com/");
//     client.DefaultRequestHeaders.Add("User-Agent", "GnollHackOverseer/1.0 (https://gnollhack.com/)");
//     client.Timeout = TimeSpan.FromSeconds(15);
// });
builder.Services.AddHttpClient("SentryTunnel", client =>
{
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddHttpClient("AiProvider", client =>
{
    // Adaptive thinking makes both time-to-first-token and total stream duration longer,
    // and HttpClient.Timeout bounds the whole streamed response, not just the headers.
    // The framework default of 100s is too tight for high-effort agentic turns, and a
    // timeout here is a hard user-visible failure with no retry (AgentLoopRunner).
    client.Timeout = TimeSpan.FromSeconds(
        builder.Configuration.GetValue<int>("AiRateLimitSettings:RequestTimeoutSeconds", 600));
});
builder.Services.AddHttpClient("ApiKeyValidation", client =>
{
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddSingleton<WikiService>();
builder.Services.AddSingleton<NetHackWikiService>();
builder.Services.AddSingleton<Overseer.Services.CorpusIndexing.NetHackWikiConversionReportReader>();
builder.Services.AddScoped<Overseer.Services.CorpusIndexing.CorpusToolUsageService>();
builder.Services.AddSingleton<Overseer.Services.SourceIndexing.IExternalProcessRunner, Overseer.Services.SourceIndexing.ExternalProcessRunner>();
builder.Services.AddSingleton<SourceCodeService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SourceCodeService>());
builder.Services.AddSingleton<NetHackSourceCodeService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<NetHackSourceCodeService>());
builder.Services.AddSingleton(sp => SourceLivenessIndex.ForSourceCodeService(sp.GetRequiredService<SourceCodeService>(), builder.Configuration, sp.GetRequiredService<ILogger<SourceLivenessIndex>>()));


builder.Services.AddSingleton<CryptoService>();

// Privacy: attachment validation and malware scanning (Tier 1 baseline protections).
builder.Services.AddSingleton<Overseer.Services.Privacy.AttachmentValidator>();
builder.Services.AddSingleton<Overseer.Services.Privacy.ConfidentialityPostureService>();
builder.Services.AddSingleton<Overseer.Services.Privacy.EndpointPolicy>();
builder.Services.AddSingleton<Overseer.Services.Privacy.ConfidentialPolicyResolver>();
builder.Services.AddSingleton<Overseer.Services.Privacy.ConfigurationContentKeyRing>();
builder.Services.AddSingleton<Overseer.Services.Privacy.IContentKeyRing>(
    sp => sp.GetRequiredService<Overseer.Services.Privacy.ConfigurationContentKeyRing>());
/* Scoped, not singleton: it caches unwrapped DEKs, and that plaintext key material should live
   for one request or one turn rather than for the process. */
builder.Services.AddScoped<Overseer.Services.Privacy.ContentProtectionService>();
/* Singleton, and it has to be: an incognito conversation outlives any request scope and has no
   row to be reloaded from, so a scoped store would lose the chat between the send and the
   stream. Its own sweeper evicts what the sliding timeout has expired. */
builder.Services.AddSingleton<Overseer.Services.Privacy.EphemeralSessionStore>();
/* Stateless once constructed -- pre-compiled patterns and the administrator's floor -- so a
   singleton. The per-turn state lives in DlpTokenVault, which ChatService creates and discards
   with the turn. */
builder.Services.AddSingleton<Overseer.Services.Privacy.Dlp.DlpScannerService>();
builder.Services.AddSingleton<Overseer.Services.Feedback.FeedbackSwitchService>();
builder.Services.AddScoped<Overseer.Services.Feedback.OverseerFeedbackQuery>();
builder.Services.AddScoped<Overseer.Services.Feedback.GnollBenchFeedbackQuery>();
builder.Services.AddScoped<Overseer.Services.Feedback.FeedbackExportService>();
builder.Services.AddScoped<Overseer.Services.Feedback.FeedbackResolutionService>();
builder.Services.AddSingleton<Overseer.Services.Privacy.IAntiMalwareScanner>(sp =>
{
    var loggerFactory = sp.GetRequiredService<ILoggerFactory>();

    /* The named engines to try, in order. "Amsi" alone stays the default; "Amsi,ClamAv" runs
       both through the composite, and "ClamAv" alone suits a container where AMSI does not
       exist. An unrecognised name is ignored with a warning rather than failing startup -- but
       it is never treated as "None", because a typo must not silently disable scanning. */
    string configured = builder.Configuration["PrivacySettings:Attachments:MalwareScanner"] ?? "Amsi";
    var requested = configured
        .Split(new[] { ',', ';', '+' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    var startupLogger = loggerFactory.CreateLogger("Overseer.Startup.MalwareScanning");

    if (requested.Length == 1 && requested[0].Equals("None", StringComparison.OrdinalIgnoreCase))
    {
        return new Overseer.Services.Privacy.NullAntiMalwareScanner(
            loggerFactory.CreateLogger<Overseer.Services.Privacy.NullAntiMalwareScanner>());
    }

    var engines = new List<Overseer.Services.Privacy.IAntiMalwareScanner>();
    foreach (string name in requested)
    {
        if (name.Equals("Amsi", StringComparison.OrdinalIgnoreCase))
        {
            /* In-process and needs no extra infrastructure, so it is the default wherever it is
               actually reachable. A build that is not on Windows simply has no AMSI to try. */
            if (!OperatingSystem.IsWindows()) continue;

            var amsi = new Overseer.Services.Privacy.WindowsAmsiScanner(
                loggerFactory.CreateLogger<Overseer.Services.Privacy.WindowsAmsiScanner>());
            if (amsi.IsAvailable) engines.Add(amsi);
            else amsi.Dispose();
        }
        else if (name.Equals("ClamAv", StringComparison.OrdinalIgnoreCase))
        {
            var clam = new Overseer.Services.Privacy.ClamAvAntiMalwareScanner(
                builder.Configuration,
                loggerFactory.CreateLogger<Overseer.Services.Privacy.ClamAvAntiMalwareScanner>());
            if (clam.IsAvailable) engines.Add(clam);
        }
        else if (!name.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            startupLogger.LogWarning(
                "PrivacySettings:Attachments:MalwareScanner names an unknown engine \"{Engine}\"; it was ignored.",
                name);
        }
    }

    /* One engine is returned directly: wrapping it would only add a layer to every log line.
       Two or more go through the composite, where any detection refuses the upload and a
       failure is reported only when none of them managed to scan. */
    if (engines.Count == 1)
    {
        startupLogger.LogInformation("Attachment malware scanning: {Engine}.", engines[0].Name);
        return engines[0];
    }

    if (engines.Count > 1)
    {
        var composite = new Overseer.Services.Privacy.CompositeAntiMalwareScanner(
            engines, loggerFactory.CreateLogger<Overseer.Services.Privacy.CompositeAntiMalwareScanner>());
        startupLogger.LogInformation("Attachment malware scanning: {Engine}.", composite.Name);
        return composite;
    }

    /* Nothing configured was reachable. The null scanner accepts every buffer and logs once, so
       a deployment running without scanning says so rather than appearing to scan -- and
       whether that ACCEPTS the upload is still the caller's RejectOnScanFailure policy, which is
       why an unavailable engine is not the same thing as a failed scan. */
    startupLogger.LogWarning(
        "None of the configured malware scanners ({Configured}) is available; uploads will not be scanned.",
        configured);
    return new Overseer.Services.Privacy.NullAntiMalwareScanner(
        loggerFactory.CreateLogger<Overseer.Services.Privacy.NullAntiMalwareScanner>());
});

/* Document ingestion and local retrieval. All four are stateless after construction: the parser
   holds only its bounds, the chunker its sizes, the embedding service its loaded model, and the
   retrieval service its dials. */
builder.Services.AddSingleton<Overseer.Services.Documents.DocumentParserService>();
builder.Services.AddSingleton<Overseer.Services.Rag.DocumentChunker>();
builder.Services.AddSingleton<Overseer.Services.Rag.IEmbeddingService,
    Overseer.Services.Rag.LocalOnnxEmbeddingService>();
builder.Services.AddSingleton<Overseer.Services.Rag.DocumentRagService>();
/* Scoped, because it holds ContentProtectionService, which caches unwrapped DEKs and is scoped
   for exactly that reason. */
builder.Services.AddScoped<Overseer.Services.Rag.RagSidecarStore>();
builder.Services.AddScoped<Overseer.Services.Providers.IAiProvider, Overseer.Services.Providers.OpenAiResponsesProvider>();
builder.Services.AddScoped<Overseer.Services.Providers.IAiProvider, Overseer.Services.Providers.AnthropicProvider>();
builder.Services.AddScoped<Overseer.Services.Providers.IAiProvider, Overseer.Services.Providers.GoogleProvider>();
builder.Services.AddSingleton<Overseer.Services.Providers.AiRequestGovernor>();
builder.Services.AddScoped<ChatService>();
builder.Services.AddSingleton<Overseer.Services.ParallelExecutionResolver>();
builder.Services.AddScoped<Overseer.Services.Agents.AgentLoopRunner>();
builder.Services.AddScoped<SystemAiConfigService>();
builder.Services.AddScoped<TitleModelResolver>();
builder.Services.Configure<Overseer.Models.AiUsageGuardOptions>(builder.Configuration.GetSection(Overseer.Models.AiUsageGuardOptions.SectionName));
builder.Services.AddScoped<Overseer.Services.Security.AiUsageGuard>();

// Security: the event recorder drains its queue on a background loop and opens its own scopes.
builder.Services.AddSingleton<Overseer.Services.Security.SecurityEventRecorder>();
builder.Services.AddSingleton<Overseer.Services.Security.ISecurityEventRecorder>(
    sp => sp.GetRequiredService<Overseer.Services.Security.SecurityEventRecorder>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<Overseer.Services.Security.SecurityEventRecorder>());
builder.Services.AddSingleton<Overseer.Services.Security.OverseerAccessService>();
// The snapshot guard reads SnapshotGuard options on each call and its mode from the append-only setting.
builder.Services.AddSingleton<Overseer.Services.Security.SnapshotGuardModeService>();
builder.Services.AddSingleton<Overseer.Services.Security.SnapshotGuardService>();
builder.Services.AddSingleton<Overseer.Services.Security.SafetyIdentifierService>();
builder.Services.AddScoped<Overseer.Services.Security.SecurityQueryService>();
builder.Services.AddScoped<Overseer.Services.Telemetry.ChatTurnLimitQueryService>();
builder.Services.AddScoped<Overseer.Services.Security.AccountDeletionReviewService>();
builder.Services.AddSingleton(sp => builder.Configuration.GetSection("AccountHold").Get<GnollHackServer.Data.Security.AccountHoldOptions>()
    ?? new GnollHackServer.Data.Security.AccountHoldOptions());

// Terms of Service: the documents are read from the wiki clone at WikiPath; acceptance is recorded per user.
builder.Services.Configure<GnollHackServer.Data.Legal.LegalDocumentOptions>(
    builder.Configuration.GetSection(GnollHackServer.Data.Legal.LegalDocumentOptions.SectionName));
builder.Services.AddSingleton<GnollHackServer.Data.Legal.LegalDocumentReader>();
builder.Services.AddScoped<GnollHackServer.Data.Legal.TermsAcceptanceStore>();
builder.Services.AddSingleton<Overseer.Services.Legal.PendingGreetingStore>();
builder.Services.AddScoped<HandoffGreetingStarter>();

// Admin user management: per-user actions per request; bulk operations run one account at a time on a background loop.
builder.Services.AddSingleton(sp => builder.Configuration.GetSection("AdminUserManagement").Get<Overseer.Services.Security.AdminUserManagementOptions>()
    ?? new Overseer.Services.Security.AdminUserManagementOptions());
builder.Services.AddScoped<Overseer.Services.Security.AdminUserManagementService>();
builder.Services.AddScoped<Overseer.Services.Security.AdminBulkUserOperationService>();
builder.Services.AddSingleton<Overseer.Services.Security.AdminBulkOperationRunner>();
builder.Services.AddSingleton<Overseer.Services.Security.IAdminBulkOperationQueue>(
    sp => sp.GetRequiredService<Overseer.Services.Security.AdminBulkOperationRunner>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<Overseer.Services.Security.AdminBulkOperationRunner>());

// AI telemetry: activity counts write in their own scopes; the summary queries are per request.
builder.Services.AddSingleton<Overseer.Services.Telemetry.IActivityCounter, Overseer.Services.Telemetry.ActivityCounter>();
builder.Services.AddScoped<Overseer.Services.Telemetry.AiTelemetrySummaryService>();
builder.Services.AddSingleton<OngoingChatManager>();
builder.Services.AddSingleton<Overseer.Services.Benchmarking.BenchmarkRunManager>();
builder.Services.AddSingleton<Overseer.Services.Benchmarking.BenchmarkExperimentalChangeCatalog>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkExperimentalChangeStore>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkChangeTextScreen>();
builder.Services.AddSingleton<Overseer.Services.Benchmarking.BenchmarkDifficultyJobManager>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkComplianceGuard>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkSnapshotImporter>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkScoringProfileService>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkService>();
builder.Services.AddSingleton<Overseer.Services.Benchmarking.BenchmarkGenerationJobManager>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkGenerationService>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkDescriptionService>();
builder.Services.AddSingleton<Overseer.Services.Benchmarking.BenchmarkRubricCheckJobManager>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkRubricCheckService>();
builder.Services.AddSingleton<Overseer.Services.Benchmarking.BenchmarkRubricGapAuthorJobManager>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkRubricGapAuthorService>();
builder.Services.AddSingleton<Overseer.Services.Benchmarking.BenchmarkReportPackJobManager>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkReportPackService>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.IBenchmarkRunReportWriter>(sp =>
    sp.GetRequiredService<Overseer.Services.Benchmarking.BenchmarkReportPackService>());
// Singleton: it writes a run's documents after the run completes, outliving every request, and
// opens its own scope per job.
builder.Services.AddSingleton<Overseer.Services.Benchmarking.BenchmarkRunReportDocumentService>();
// Singleton for the same reason: it writes a battery run's documents after the battery finishes.
builder.Services.AddSingleton<Overseer.Services.Benchmarking.BenchmarkBatteryReportDocumentService>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkReportRenderService>();
// Singletons over the global memory cache: the document lists' parsed fact sheets, and the Report
// Pack preview's preparations.
builder.Services.AddSingleton<Overseer.Services.Benchmarking.BenchmarkReportDocumentFactsCache>();
builder.Services.AddSingleton<Overseer.Services.Benchmarking.BenchmarkReportPackPreviewCache>();
// Singleton: its per-document write locks must be shared by every request.
builder.Services.AddSingleton<Overseer.Services.Benchmarking.BenchmarkReportChartStore>();
// Singleton like the chart store it writes through; it holds no other state.
builder.Services.AddSingleton<Overseer.Services.Benchmarking.Charts.RootCauseChartPublisher>();
// Benchmark PDFs: the free Community license, and the embedded fonts registered once at startup.
QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
Overseer.Services.Benchmarking.Pdf.BenchmarkPdfResources.EnsureRegistered();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkGroupAnalysisService>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkRunGroupSuggestionService>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkBatteryAnalysisService>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkBatteryLeaderboardService>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkRunCostEstimator>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkProviderAvailabilityService>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkBaselineModelService>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkBaselineModelSourceFinder>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkModelBatchComparisonSources>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkModelComparisonService>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkComparisonIdentityService>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkComparabilityIndexService>();
builder.Services.AddSingleton<Overseer.Services.Benchmarking.BenchmarkPairedComparisonCache>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkPairedTestsService>();
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkRunLauncher>();
builder.Services.AddScoped<Overseer.Services.ChatConsistency.ChatConsistencyEvidenceBuilder>();
builder.Services.AddScoped<Overseer.Services.ChatConsistency.ChatConsistencyAnalysisService>();
// Singleton: the re-grade job outlives the request that starts it and opens its own scopes.
builder.Services.AddSingleton<Overseer.Services.ChatConsistency.ChatConsistencyRegradeJobManager>();
builder.Services.AddScoped<Overseer.Services.ChatConsistency.ChatConsistencyRegradeService>();
builder.Services.AddScoped<Overseer.Services.SystemConfigUsageGuard>();
builder.Services.AddScoped<Overseer.Services.ModelDisplayNameSyncService>();
// Singleton: it drives a series across many requests and outlives every one of them, creating its
// own scope per member.
builder.Services.AddSingleton<Overseer.Services.Benchmarking.BenchmarkSeriesOrchestrator>();
// Singleton for the same reason: it drives a battery run across many requests.
builder.Services.AddSingleton<Overseer.Services.Benchmarking.BenchmarkBatteryOrchestrator>();
// Singleton for the same reason: it drives a model batch across many requests, one member at a time.
builder.Services.AddSingleton<Overseer.Services.Benchmarking.BenchmarkModelBatchOrchestrator>();
// Scoped: it reads the request's DbContext and asks the scoped launcher.
builder.Services.AddScoped<Overseer.Services.Benchmarking.BenchmarkModelBatchGuardrailService>();
// Singleton: caches the parsed default-suite files per write time, and takes the DbContext and the
// compliance guard per call rather than capturing scoped services.
builder.Services.AddSingleton<Overseer.Services.Benchmarking.DefaultSuiteCatalogService>();
builder.Services.AddScoped<SettingsService>();
builder.Services.AddSingleton<Overseer.Services.IApiKeyValidator, Overseer.Services.ApiKeyValidator>();
builder.Services.AddScoped<Overseer.Services.SystemDefaultApiKeyService>();
builder.Services.AddScoped<Overseer.Services.ChatRetentionService>();
builder.Services.AddScoped<Overseer.Services.DatabaseStorageMetricsService>();
builder.Services.AddHostedService<Overseer.Services.DatabaseMaintenanceBackgroundService>();
builder.Services.AddSingleton<ModelMetadataService>();
builder.Services.AddSingleton<ModelAvailabilityService>();
builder.Services.AddSingleton<ModelResolutionService>();
builder.Services.AddScoped<ModelPricingService>();
builder.Services.AddSingleton<RecommendedModelService>();
builder.Services.AddSingleton<Overseer.Hubs.HubPrincipalValidationFilter>();
builder.Services.AddSignalR(options =>
{
    // The hub's principal is otherwise validated only when the connection is established.
    options.AddFilter<Overseer.Hubs.HubPrincipalValidationFilter>();

    /* Client tool results arrive as ChatHub.SubmitToolResult invocations. The SignalR
       default MaximumReceiveMessageSize is 32 KB, which silently aborts the connection
       for a large refresh_snapshot payload (the client caps snapshots at 60,000 chars).
       Allow that plus UTF-8 and JSON-escaping overhead. */
    options.MaximumReceiveMessageSize = builder.Configuration.GetValue<long>(
        "ToolExecutionLimits:MaxHubReceiveMessageBytes", 262144);
});
builder.Services.AddTransient<IEmailSender, EmailSender>();
builder.Services.AddTransient<EmailSender>();
builder.Services.AddSingleton<Overseer.Services.ApiKeyAlerts.ApiKeyAlertOptions>();
builder.Services.AddSingleton<Overseer.Services.ApiKeyAlerts.ApiKeyAlertService>();
builder.Services.AddHostedService<Overseer.Services.ApiKeyAlerts.ApiKeyAlertDispatcher>();

// Tool Services
builder.Services.AddSingleton<Overseer.Services.Agents.SubAgentCatalogService>();
builder.Services.AddSingleton<Overseer.Services.Tools.SignalRClientToolBridge>();
builder.Services.AddSingleton<Overseer.Services.Tools.IClientToolBridge>(sp => sp.GetRequiredService<Overseer.Services.Tools.SignalRClientToolBridge>());
builder.Services.AddSingleton<Overseer.Services.Tools.ToolRegistry>();
builder.Services.AddSingleton<Overseer.Services.KnowledgeBaseService>();
builder.Services.AddSingleton<Overseer.Services.CorpusIndexFingerprintProvider>();
builder.Services.AddSingleton<Overseer.Services.Tools.ToolExecutor>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.DelegateToSubAgentTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.KnowledgeBaseTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.WikiSearchTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.NetHackWikiSearchTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.NetHackWikiViewTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.MonsterLookupTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.ItemLookupTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.GetFullMessageHistoryTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.GetDirectoryListingTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.RefreshSnapshotTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.GetSaveInfoTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.GetPlayerLibraryTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.GetOracleConsultationsTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.GetPlayerXlogTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.GetPlayerDumplogsTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.GetAppLogTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.GetPanicLogTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.GetPerformanceReportsTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.SearchServerDumplogsTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.SourceCodeSearchTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.SourceCodeViewTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.ListIndexedFilesTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.GetConstantsTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.GetFunctionDefinitionTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.GetMonsterStatsTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.GetItemStatsTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.GetArtifactStatsTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.GetCharacterInfoTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.WikiViewTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.WikiOverviewTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.SearchDefinitionsTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.ReportFeedbackTool>();

// GitHub API service
builder.Services.AddSingleton<Overseer.Services.GitHubApiService>();
builder.Services.AddSingleton<Overseer.Services.ConfigHealthService>();

// GitHub tools
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.GetGitHubRepoInfoTool>();
builder.Services.AddSingleton<Overseer.Services.Tools.IToolHandler, Overseer.Services.Tools.SearchGitHubTool>();

// Sentry & Tunnel Logging Configuration
builder.Services.AddHttpContextAccessor();
builder.Services.AddTransient<Sentry.Extensibility.ISentryEventProcessor, AuthSentryEventProcessor>();
builder.WebHost.UseSentry(options =>
{
    // explicitly map our custom configuration key, or disable Sentry if missing
    options.Dsn = builder.Configuration["SentryDSN"] ?? "";

    /* Both of these are already the defaults of the SDK version pinned in Overseer.csproj.
       They are set explicitly so that a later SDK upgrade cannot widen the reported surface
       without this file changing: SendDefaultPii would start attaching the user's address and
       IP, and a request body size other than None would start attaching request payloads,
       which for /api/chat/send is the user's message and their attachments.

       The substantive telemetry work is in AuthSentryEventProcessor, which scrubs headers,
       cookies, named query values and the user record on every event that is actually sent. */
    options.SendDefaultPii = false;
    options.MaxRequestBodySize = Sentry.Extensibility.RequestSize.None;

    options.SetBeforeBreadcrumb(AuthSentryEventProcessor.ScrubBreadcrumb);
});

// Per-user limits on turns started outside the Chat rate-limit policy, and on concurrent operator-funded turns.
builder.Services.AddSingleton<Overseer.Security.UserTurnConcurrencyGate>();
builder.Services.AddSingleton<Overseer.Security.UserTurnRateLimiter>();

// Rate limiters. Every policy partitions per user, so one heavy user cannot throttle another.
builder.Services.AddRateLimiter(options =>
{
    options.AddPolicy(RateLimitPolicies.SentryTunnel, context =>
    {
        var username = context.User.Identity?.Name ?? "anonymous";
        return System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(username, partition => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
        {
            AutoReplenishment = true,
            PermitLimit = 10,
            QueueLimit = 0,
            Window = TimeSpan.FromMinutes(1)
        });
    });

    /* A chat turn is expensive but legitimate use is bursty -- re-asking, editing and retrying
       inside a minute is normal. Starts permissive; tighten with evidence rather than on
       principle. Tool calls run inside one request and are therefore unaffected. */
    options.AddPolicy(RateLimitPolicies.Chat, context =>
    {
        var username = context.User.Identity?.Name ?? "anonymous";
        return System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(username, partition => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
        {
            AutoReplenishment = true,
            PermitLimit = builder.Configuration.GetValue("PrivacySettings:RateLimits:ChatPermitsPerMinute", 30),
            QueueLimit = 0,
            Window = TimeSpan.FromMinutes(1)
        });
    });

    /* Distinctly tighter, because this is the enumeration path: attachment ids are sequential
       and sweeping them is the only reason to fetch many in a minute. Opening one chat with
       five attachments costs five. */
    options.AddPolicy(RateLimitPolicies.Attachment, context =>
    {
        var username = context.User.Identity?.Name ?? "anonymous";
        return System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(username, partition => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
        {
            AutoReplenishment = true,
            PermitLimit = builder.Configuration.GetValue("PrivacySettings:RateLimits:AttachmentPermitsPerMinute", 60),
            QueueLimit = 0,
            Window = TimeSpan.FromMinutes(1)
        });
    });

    /* Sign-in attempts are limited per remote IP: the user is not known yet. Behind a proxy that
       hides client addresses every request shares one partition, so forwarded headers must be
       configured before tightening this (docs/overseer/security-monitoring.md). */
    options.AddPolicy(RateLimitPolicies.Login, context =>
    {
        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(ip, partition => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
        {
            AutoReplenishment = true,
            PermitLimit = builder.Configuration.GetValue("PrivacySettings:RateLimits:LoginPermitsPerMinute", 10),
            QueueLimit = 0,
            Window = TimeSpan.FromMinutes(1)
        });
    });

    /* OnRejected is global, so it dispatches on the policy that actually rejected. It used to
       answer every rejection with the tunnel's "Too many log events", which was written when
       the tunnel was the only limited route and is actively misleading on a throttled chat
       turn. UseRateLimiter sits after UseRouting, so the endpoint's own policy name is
       available here. */
    options.OnRejected = async (context, token) =>
    {
        string? policy = context.HttpContext.GetEndpoint()?.Metadata
            .GetMetadata<Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute>()?.PolicyName;

        /* The GnollHack handoff retries every status but 404, 400 and 401 seven times, and
           stops on 401 and shows the message; a 429 there would multiply the attempts. */
        bool isSessionCreate = context.HttpContext.Request.Path.StartsWithSegments("/api/session/create", StringComparison.OrdinalIgnoreCase);
        context.HttpContext.Response.StatusCode = isSessionCreate ? 401 : 429;

        var window = context.Lease.TryGetMetadata(
            System.Threading.RateLimiting.MetadataName.RetryAfter, out var retryAfter)
            ? retryAfter
            : TimeSpan.FromMinutes(1);
        context.HttpContext.Response.Headers.RetryAfter =
            ((int)Math.Ceiling(window.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);

        // The route template, not the path: a path carries session ids and eph_ references.
        string? target = (context.HttpContext.GetEndpoint() as Microsoft.AspNetCore.Routing.RouteEndpoint)?.RoutePattern.RawText
            ?? context.HttpContext.Request.Path.Value;
        if (target != null && target.Length > 256) target = target.Substring(0, 256);

        context.HttpContext.RequestServices.GetService<Overseer.Services.Security.ISecurityEventRecorder>()?.Record(
            new Overseer.Services.Security.SecurityEventEntry(
                MobileGnollHackLogger.Data.SecurityEventKind.RateLimitRejected,
                UserId: context.HttpContext.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value,
                IpAddress: context.HttpContext.Connection.RemoteIpAddress?.ToString(),
                Code: policy ?? "unknown",
                Detail: target));

        await context.HttpContext.Response.WriteAsync(RateLimitPolicies.RejectionMessage(policy), token);
    };
});

// The ASP.NET Core Module serves every request in-process, so IIS static compression never applies; disable IIS dynamic compression for this app if it is ever installed.
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
});
builder.Services.Configure<BrotliCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);
builder.Services.Configure<GzipCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);

var app = builder.Build();

app.Lifetime.ApplicationStarted.Register(() =>
{
    // Proactively initialize these singleton services in the background upon startup
    // so their Lucene indexing completes before the first user request arrives.
    _ = app.Services.GetService<WikiService>();
    _ = app.Services.GetService<NetHackWikiService>();
    _ = app.Services.GetService<KnowledgeBaseService>();
    _ = app.Services.GetService<SourceCodeService>();
    _ = app.Services.GetService<NetHackSourceCodeService>();
});

if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
}
else
{
    app.UseExceptionHandler(); // Global exception handler; writes a problem-details response
    app.UseHsts(); // Matches MobileGnollHackLogger; the default max-age is 30 days
}

app.UseHttpsRedirection();
// Before UseStaticFiles so compression and the headers cover static assets and the SPA fallback too.
app.UseResponseCompression();
app.UseSecurityHeaders();
app.UseStaticFiles(new StaticFileOptions { OnPrepareResponse = Program.ApplyStaticFileCacheHeaders });
app.UseRouting();
app.UseAuthentication();

// Middleware to issue CSRF cookie to SPA (skip APIs)
app.Use((context, next) =>
{
    if (context.Request.Method == "GET" || !context.Request.Path.Value!.StartsWith("/api", StringComparison.OrdinalIgnoreCase))
    {
        var antiforgery = context.RequestServices.GetRequiredService<Microsoft.AspNetCore.Antiforgery.IAntiforgery>();
        var tokens = antiforgery.GetAndStoreTokens(context);
        context.Response.Cookies.Append("XSRF-TOKEN", tokens.RequestToken!, new CookieOptions { HttpOnly = false, Secure = true, MaxAge = TimeSpan.FromDays(14) });
    }
    return next(context);
});

app.UseAuthorization();
app.UseRateLimiter(); // CRITICAL: Must be after UseAuthorization

app.MapControllers();
app.MapHub<Overseer.Hubs.ChatHub>("/chathub");

// Unmatched API paths answer 404 instead of the SPA page.
app.MapFallback("/api/{**path}", () => Results.Problem(statusCode: StatusCodes.Status404NotFound));

// SPA Fallback to Angular index.html
app.MapFallbackToFile("index.html");

// Synchronously resolve ToolRegistry to validate SubAgentCatalog and tool definitions on startup
_ = app.Services.GetRequiredService<Overseer.Services.Tools.ToolRegistry>();

// Restore benchmark runs left mid-flight by a previous process.
using (var benchmarkCleanupScope = app.Services.CreateScope())
{
    var benchmarkService = benchmarkCleanupScope.ServiceProvider
        .GetRequiredService<Overseer.Services.Benchmarking.BenchmarkService>();
    try { await benchmarkService.CleanupOrphanedRunsAsync(); }
    catch (Exception ex) { app.Logger.LogWarning(ex, "Benchmark orphaned-run cleanup failed."); }

    // A restart has cleared every in-memory game sign-in block, so Overseer's rows of them end now.
    try
    {
        var db = benchmarkCleanupScope.ServiceProvider
            .GetRequiredService<MobileGnollHackLogger.Data.ApplicationDbContext>();
        await app.Services.GetRequiredService<GnollHackServer.Data.Security.GameSignInBlockSync>().EndAllOwnAsync(db);
    }
    catch (Exception ex) { app.Logger.LogWarning(ex, "Ending Overseer's game sign-in block rows failed."); }

    // A series left Running by an unclean shutdown has no live orchestrator advancing it, so
    // reconcile it to Stopped — otherwise the Continue button never appears and the series is
    // unresumable for the reason the database was made its home in the first place.
    try
    {
        var seriesOrchestrator = app.Services
            .GetRequiredService<Overseer.Services.Benchmarking.BenchmarkSeriesOrchestrator>();
        var db = benchmarkCleanupScope.ServiceProvider
            .GetRequiredService<MobileGnollHackLogger.Data.ApplicationDbContext>();
        await seriesOrchestrator.ReconcileOrphanedSeriesAsync(db);
    }
    catch (Exception ex) { app.Logger.LogWarning(ex, "Benchmark orphaned-series reconciliation failed."); }

    // A battery run left Running, WaitingForCap or Pending has no live orchestrator either.
    try
    {
        var batteryOrchestrator = app.Services
            .GetRequiredService<Overseer.Services.Benchmarking.BenchmarkBatteryOrchestrator>();
        var db = benchmarkCleanupScope.ServiceProvider
            .GetRequiredService<MobileGnollHackLogger.Data.ApplicationDbContext>();
        await batteryOrchestrator.ReconcileOrphanedAsync(db);
    }
    catch (Exception ex) { app.Logger.LogWarning(ex, "Benchmark orphaned-battery reconciliation failed."); }

    // A model batch left Running, Pending or WaitingForCap stops after its series and battery runs.
    try
    {
        var modelBatchOrchestrator = app.Services
            .GetRequiredService<Overseer.Services.Benchmarking.BenchmarkModelBatchOrchestrator>();
        var db = benchmarkCleanupScope.ServiceProvider
            .GetRequiredService<MobileGnollHackLogger.Data.ApplicationDbContext>();
        await modelBatchOrchestrator.ReconcileOrphanedAsync(db);
    }
    catch (Exception ex) { app.Logger.LogWarning(ex, "Benchmark orphaned-model-batch reconciliation failed."); }

    // No run-completion document job survives a restart: a run left Pending or Writing is failed, and
    // the run report dialog's Write Reports writes what is missing.
    try
    {
        var db = benchmarkCleanupScope.ServiceProvider
            .GetRequiredService<MobileGnollHackLogger.Data.ApplicationDbContext>();
        await Overseer.Services.Benchmarking.BenchmarkRunReportDocumentService.SettleInterruptedAsync(db);
    }
    catch (Exception ex) { app.Logger.LogWarning(ex, "Benchmark run-report document settlement failed."); }

    // The same holds for a battery run's battery-completion documents.
    try
    {
        var db = benchmarkCleanupScope.ServiceProvider
            .GetRequiredService<MobileGnollHackLogger.Data.ApplicationDbContext>();
        await Overseer.Services.Benchmarking.BenchmarkBatteryReportDocumentService.SettleInterruptedAsync(db);
    }
    catch (Exception ex) { app.Logger.LogWarning(ex, "Benchmark battery-report document settlement failed."); }

    // Documents of the retired audiences 2 and 3 are deleted with their charts, and their runs re-settled.
    try
    {
        await Overseer.Services.Benchmarking.BenchmarkReportAudienceRetirement.RunAsync(
            benchmarkCleanupScope.ServiceProvider, app.Logger, CancellationToken.None);
    }
    catch (Exception ex) { app.Logger.LogWarning(ex, "Benchmark retired-audience document cleanup failed."); }

    // Report documents stored without a comparison key get one from their stored comparison request.
    try
    {
        var db = benchmarkCleanupScope.ServiceProvider
            .GetRequiredService<MobileGnollHackLogger.Data.ApplicationDbContext>();
        await Overseer.Services.Benchmarking.BenchmarkReportDocumentBackfill.BackfillComparisonKeysAsync(db, app.Logger, CancellationToken.None);
    }
    catch (Exception ex) { app.Logger.LogWarning(ex, "Benchmark report-document comparison-key backfill failed."); }

    // Report Pack documents get their numbered comparison and their covered entries.
    try
    {
        var db = benchmarkCleanupScope.ServiceProvider
            .GetRequiredService<MobileGnollHackLogger.Data.ApplicationDbContext>();
        await Overseer.Services.Benchmarking.BenchmarkReportDocumentBackfill.BackfillComparisonsAsync(db, app.Logger, CancellationToken.None);
    }
    catch (Exception ex) { app.Logger.LogWarning(ex, "Benchmark report-document comparison backfill failed."); }
}

// Keys saved before SystemAiApiConfiguration.KeyHint existed get their hint.
using (var keyHintScope = app.Services.CreateScope())
{
    try
    {
        var db = keyHintScope.ServiceProvider.GetRequiredService<MobileGnollHackLogger.Data.ApplicationDbContext>();
        var crypto = keyHintScope.ServiceProvider.GetRequiredService<Overseer.Services.CryptoService>();
        await Overseer.Services.SystemAiApiKeyHintBackfill.BackfillAsync(db, crypto, app.Logger, CancellationToken.None);
    }
    catch (Exception ex) { app.Logger.LogWarning(ex, "System AI configuration key-hint backfill failed."); }
}

app.Run();

public partial class Program
{
    // Angular's content-hashed bundles at the wwwroot root; the hash alphabet includes '_' and '-'.
    private static readonly Regex HashedBundleName = new(
        @"^(main|polyfills|styles|chunk)-[A-Za-z0-9_-]{8}\.(js|css)$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Hashed bundles and <c>/media/</c> files are cached as immutable; a direct <c>/index.html</c>
    /// is never cached, like the SPA fallback. Unhashed files get no Cache-Control.
    /// </summary>
    public static void ApplyStaticFileCacheHeaders(StaticFileResponseContext context)
    {
        string path = context.Context.Request.Path.Value ?? "";

        if (path.Equals("/index.html", StringComparison.OrdinalIgnoreCase))
        {
            context.Context.Response.Headers.CacheControl = "no-cache, no-store";
            return;
        }

        bool isRootFile = path.LastIndexOf('/') == 0;
        if (path.StartsWith("/media/", StringComparison.OrdinalIgnoreCase)
            || (isRootFile && HashedBundleName.IsMatch(path.AsSpan(1))))
        {
            context.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        }
    }
}
