using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using SocklessMail.Api;
using SocklessMail.Api.Accounts;
using SocklessMail.Api.Api;
using SocklessMail.Api.AppApi;
using SocklessMail.Api.Assistant;
using SocklessMail.Api.Bimi;
using SocklessMail.Api.Calendar;
using SocklessMail.Api.Compose;
using SocklessMail.Api.Contacts;
using SocklessMail.Api.Crypto;
using SocklessMail.Api.Data;
using SocklessMail.Api.Files;
using SocklessMail.Api.Hosting;
using SocklessMail.Api.Mail;
using SocklessMail.Api.Mailbox;
using SocklessMail.Api.OAuth;
using SocklessMail.Api.Rules;
using SocklessMail.Api.Scheduling;
using SocklessMail.Api.Senders;
using SocklessMail.Api.Security;
using SocklessMail.Api.Sync;
using SocklessMail.Api.Tags;
using SocklessMail.Api.Tasks;

// MimeKit 5's parser builds MultipartEncrypted, MultipartSigned and ApplicationPkcs7Mime only once
// the cryptography module is registered; until then they parse as plain multiparts and encrypted
// mail shows as two attachments. Whatever touches a crypto context first registers it as a side
// effect, so a fresh process could read mail before that: register it before anything else.
MimeKit.Cryptography.CryptographyModule.Initialize();

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
if (builder.Environment.IsDevelopment())
{
    builder.Logging.AddSimpleConsole(o => o.SingleLine = true);
}
else
{
    builder.Logging.AddJsonConsole();
}

var appApi = AppApiOptions.FromConfiguration(builder.Configuration);
var options = SocklessMailOptions.FromConfiguration(builder.Configuration, builder.Environment.ContentRootPath);
builder.Services.AddSingleton(appApi);
builder.Services.AddSingleton(options);
builder.ConfigureAppApiListener(appApi);

builder.Services.AddAppApiAuthentication();
builder.Services.AddHttpClient<NextcloudClient>(NextcloudClient.Configure);
builder.Services.AddScoped<UiRegistration>();

builder.Services.ConfigureHttpJsonOptions(json =>
    json.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));

builder.Services.AddCredentialDataProtection(options, appApi);
builder.Services.AddMailDatabase(options);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<CredentialProtector>();
builder.Services.AddSingleton<MailServerSettings>();
builder.Services.AddSingleton<MailServerSettingsStore>();
builder.Services.AddSingleton(services => new ServerAddressPolicy(() => services.GetRequiredService<MailServerSettings>().Current.AllowLocalServers));
builder.Services.AddSingleton<PolicySocketConnector>();
builder.Services.AddSingleton(new ImapOverrides());
builder.Services.AddSingleton<MailServerConnector>();
builder.Services.AddSingleton<ConnectionTester>();
builder.Services.AddSingleton<ImapConnections>();
builder.Services.AddHostedService<ImapConnectionJanitor>();
builder.Services.AddScoped<AccountService>();
builder.Services.AddScoped<INextcloudMailSource, CompanionMailSource>();
builder.Services.AddScoped<MailImporter>();
builder.Services.AddScoped<MailboxService>();
builder.Services.AddScoped<FolderCache>();
builder.Services.AddScoped<ConversationIndex>();
builder.Services.AddScoped<UnifiedFolders>();
builder.Services.AddSingleton<FolderRoles>();
builder.Services.AddSingleton(OAuthProviderCatalog.Default);
builder.Services.AddScoped<OAuthClientStore>();
builder.Services.AddSingleton<OAuthFlows>();
builder.Services.AddSingleton<OAuthTokens>();
builder.Services.AddHttpClient(OAuthTokens.HttpClientName, http => http.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddSingleton<MailLogins>();
builder.Services.AddSingleton<AdminCache>();
builder.Services.AddScoped<NextcloudAdmins>();
builder.Services.AddSingleton<SyncLocks>();
builder.Services.AddSingleton(new WatcherOptions());
builder.Services.AddSingleton<UserActivity>();
builder.Services.AddSignalR();
builder.Services.AddSingleton<MailPush>();
builder.Services.AddSingleton<MailboxWatchers>();
builder.Services.AddHostedService(services => services.GetRequiredService<MailboxWatchers>());
builder.Services.AddHostedService<MailCacheJanitor>();
builder.Services.AddSingleton<ImageProxyTokens>();
builder.Services.AddSingleton<AttachmentUploads>();
builder.Services.AddHostedService<AttachmentUploadJanitor>();
builder.Services.AddScoped<NextcloudFiles>();
builder.Services.AddScoped<FilesService>();
builder.Services.AddScoped<NextcloudContacts>();
builder.Services.AddSingleton<ContactDirectory>();
builder.Services.AddSingleton<SenderIndexCache>();
builder.Services.AddScoped<SenderChecks>();
builder.Services.AddScoped<ImageSenders>();
builder.Services.AddSingleton<AppSettings>();
builder.Services.AddScoped<ViewStates>();
DomainAges.ConfigureServices(builder.Services);
builder.Services.AddScoped<NextcloudCalendars>();
builder.Services.AddScoped<InvitationService>();
builder.Services.AddScoped<TaskService>();
builder.Services.AddSingleton<TaskApps>();
builder.Services.AddScoped<TaskLinks>();
builder.Services.AddSingleton<TaskLinkRefreshes>();
builder.Services.AddScoped<TaskReminderNotices>();
builder.Services.AddScoped<OutlookFlags>();
builder.Services.AddSingleton<TaskReminders>();
builder.Services.AddHostedService(services => services.GetRequiredService<TaskReminders>());
builder.Services.AddScoped<AssistantService>();
builder.Services.AddSingleton<AssistantTypes>();
builder.Services.AddScoped<RuleStore>();
builder.Services.AddScoped<TagStore>();
builder.Services.AddScoped<TagIndex>();
builder.Services.AddScoped<TagScan>();
builder.Services.AddScoped<TagFolders>();
builder.Services.AddScoped<OutlookCategories>();
builder.Services.AddSingleton(new GraphOptions());
builder.Services.AddSingleton<GraphClient>();
builder.Services.AddSingleton<IGraphTokens, MailLoginGraphTokens>();
builder.Services.AddHttpClient(GraphClient.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddSingleton(new TagScannerOptions());
builder.Services.AddSingleton<TagScanner>();
builder.Services.AddHostedService(services => services.GetRequiredService<TagScanner>());
builder.Services.AddSingleton<SocklessMail.Api.Search.SearchIndexStore>();
builder.Services.AddScoped<SocklessMail.Api.Search.IndexSettings>();
builder.Services.AddScoped<SocklessMail.Api.Search.MailSearchService>();
builder.Services.AddSingleton(new SocklessMail.Api.Search.SearchIndexerOptions());
builder.Services.AddSingleton<SocklessMail.Api.Search.SearchIndexer>();
builder.Services.AddHostedService(services => services.GetRequiredService<SocklessMail.Api.Search.SearchIndexer>());
builder.Services.AddSingleton<SocklessMail.Api.Search.SemanticSettings>();
builder.Services.AddSingleton<SocklessMail.Api.Search.BuiltInModel>();
builder.Services.AddSingleton<SocklessMail.Api.Search.BuiltInEmbedder>();
builder.Services.AddSingleton<SocklessMail.Api.Search.SemanticBaseline>();
builder.Services.AddScoped<SocklessMail.Api.Search.Embedders>();
builder.Services.AddSingleton(new SocklessMail.Api.Search.EmbeddingIndexerOptions());
builder.Services.AddSingleton<SocklessMail.Api.Search.EmbeddingIndexer>();
builder.Services.AddHostedService(services => services.GetRequiredService<SocklessMail.Api.Search.EmbeddingIndexer>());
// The built-in model's download: fixed host, large file.
builder.Services.AddHttpClient(SocklessMail.Api.Search.BuiltInModel.HttpClientName, client => client.Timeout = TimeSpan.FromMinutes(30));
// The admin's embedding endpoint (may be on the local network, like Ollama).
builder.Services.AddHttpClient(SocklessMail.Api.Search.EndpointEmbedder.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(60));
builder.Services.AddScoped<RuleEngine>();
builder.Services.AddSingleton(new RuleRunnerOptions());
builder.Services.AddSingleton<RuleRunner>();
builder.Services.AddHostedService(services => services.GetRequiredService<RuleRunner>());
builder.Services.AddSingleton(new ScheduledSenderOptions());
builder.Services.AddSingleton<ScheduledMessageFiles>();
builder.Services.AddScoped<ScheduledMail>();
builder.Services.AddScoped<SendLaterPresets>();
builder.Services.AddScoped<ScheduledFailureNotices>();
builder.Services.AddSingleton<ScheduledSender>();
builder.Services.AddHostedService(services => services.GetRequiredService<ScheduledSender>());
builder.Services.AddSingleton<ImageProxy>();
builder.Services.AddSingleton<KeySecrets>();
builder.Services.AddSingleton<KeyUnlocks>();
builder.Services.AddSingleton<DecryptedMessages>();
builder.Services.AddScoped<CryptoKeyStore>();
builder.Services.AddScoped<MessageSecurity>();
builder.Services.AddScoped<OutgoingSecurity>();
builder.Services.AddScoped<KeyDirectory>();
builder.Services.AddScoped<KeySharing>();
PublicKeyFinder.ConfigureServices(builder.Services);
ImageProxy.ConfigureServices(builder.Services);
BimiResolver.ConfigureServices(builder.Services);

// Connection tests open sockets to user-chosen hosts; keep them from being used as a scanner.
builder.Services.AddRateLimiter(limiter =>
{
    limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    limiter.AddPolicy(AccountEndpoints.ConnectionTestRateLimit, context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
    // Sending: generous for people, a brake for a hijacked session or a runaway script.
    limiter.AddPolicy(ComposeEndpoints.SendRateLimit, context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(10) }));
    // Images of pasted web content: a long page at once, but no general-purpose fetcher.
    limiter.AddPolicy(ComposeEndpoints.ImageImportRateLimit, context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 200, Window = TimeSpan.FromMinutes(10) }));
    // Sender logos: browsers cache them, so this only limits looking up arbitrary domains.
    limiter.AddPolicy(BimiEndpoints.RateLimit, context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 300, Window = TimeSpan.FromMinutes(1) }));
});

var app = builder.Build();
app.MakeHarpSocketAccessible(appApi);

if (options.EncryptionKey is null)
{
    app.Logger.LogWarning(
        "SOCKLESS_MAIL_ENCRYPTION_KEY is not set: stored mail credentials are protected with APP_SECRET, which AppAPI regenerates when the app is registered again (users would have to re-enter their passwords). See README, \"Security model\".");
}

app.UseMiddleware<RequestLogging>();
// Messages in the user's language: the frontend sends it with every API request (L.cs).
L.Load(Path.Combine(app.Environment.WebRootPath ?? Path.Combine(AppContext.BaseDirectory, "wwwroot"), "js", "l10n"));
app.Use(async (context, next) =>
{
    L.Use(L.RequestLanguage(context.Request));
    await next(context);
});
// Before authentication: bundles and icons carry no secrets, and the top-menu icon is requested
// without user context. Fixed file names (AppAPI registers paths, not hashes), so revalidate.
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = "no-cache",
});
// Explicitly after static files: otherwise routing runs first, the catch-all 404 below matches
// every asset path, and the static file middleware skips requests that already have an endpoint.
app.UseRouting();
app.UseMiddleware<ApiRequestGuard>();
app.UseAuthentication();
app.UseAuthorization();
app.UseUserActivity();
app.UseRateLimiter();

app.MapLifecycleEndpoints();

var api = app.MapGroup("/api").RequireAuthorization(AppApiAuthentication.UserPolicy);
api.MapMeEndpoints();
api.MapAccountEndpoints();
api.MapImportEndpoints();
api.MapMailboxEndpoints();
api.MapComposeEndpoints();
api.MapOAuthEndpoints();
api.MapBimiEndpoints();
api.MapFilesEndpoints();
api.MapContactsEndpoints();
api.MapCalendarEndpoints();
api.MapTaskEndpoints();
api.MapAssistantEndpoints();
api.MapSenderEndpoints();
api.MapAdminEndpoints();
api.MapViewStateEndpoints();
api.MapRuleEndpoints();
api.MapRuleRunEndpoints();
api.MapTagEndpoints();
api.MapScheduleEndpoints();
api.MapNewMailEndpoints();
api.MapCryptoEndpoints();
api.MapHub<MailHub>("/hub");
app.MapOAuthCallback();
app.MapFilesAction();
app.MapAssistantWebhook();

// Unmatched paths must answer 404, not the fallback policy's 401/403: AppAPI calls POST /init
// with system credentials and treats only 404/501 as "no init needed".
app.MapFallback("{*path}", () => Results.NotFound(new { error = "not_found" })).AllowAnonymous();

await app.MigrateMailDatabaseAsync();
await app.Services.GetRequiredService<MailServerSettingsStore>().LoadAsync(CancellationToken.None);

app.Logger.LogInformation("Sockless Mail {Version} starting ({Mode})", appApi.AppVersion, appApi.IsHarp ? "HaRP" : "direct");
await app.RunAsync();

public partial class Program;
