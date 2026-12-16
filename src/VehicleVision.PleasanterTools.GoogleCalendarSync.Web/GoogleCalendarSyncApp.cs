using Microsoft.AspNetCore.Http.Features;
using VehicleVision.PleasanterTools.Core.Data;
using VehicleVision.PleasanterTools.Core.Mail;
using VehicleVision.PleasanterTools.Core.Security;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Data;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Google;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Sync;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Notifications;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web;

/// <summary>
/// 常駐ホストの組み立て（Issue #48）。通知の受け口（<c>POST /webhooks/google-calendar</c>）と、同期の定期ジョブを動かす。
/// 管理画面・管理 API・認証は、後続の Issue（#49〜#51）で足す。
/// </summary>
/// <remarks>
/// <b>通知の受け口は、検証の成否によらず同じ応答（200・本文なし）を返す</b>（#19 の約束。成否を外へ教えない）。
/// DB などの内部の失敗は 500（Google が再送する）。
/// </remarks>
public static class GoogleCalendarSyncApp
{
    /// <summary>既定の待ち受け先（リバースプロキシからだけ到達できる場所）。<c>urls</c> の設定で変える。</summary>
    public const string DefaultUrl = "http://127.0.0.1:5088";

    /// <summary>通知で見るヘッダーの本数の上限など、入口で守る値。</summary>
    public const int MaxHeaderLength = 512;

    /// <summary>ホストを組み立てる。<paramref name="configure"/> は試験で、部品を差し替えるために使う。</summary>
    public static WebApplication Create(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Configuration.AddEnvironmentVariables(WebSettings.EnvironmentPrefix);
        if (string.IsNullOrEmpty(builder.Configuration["urls"]) && string.IsNullOrEmpty(builder.Configuration["ASPNETCORE_URLS"]))
        {
            builder.WebHost.UseUrls(DefaultUrl);
        }

        var web = WebSettings.From(builder.Configuration);
        var proxy = ProxySettings.From(builder.Configuration);
        builder.Services.AddSingleton(web);
        AddData(builder.Services, web, builder.Environment.ContentRootPath);
        AddAdmin(builder.Services, builder.Configuration);
        AddSync(builder.Services, web, FailureMailOptions.FromConfiguration(builder.Configuration));
        configure?.Invoke(builder);

        var app = builder.Build();
        // 転送ヘッダーは、他のどの処理よりも先に（接続元 IP を使う前に）解決する。信頼するプロキシを指定したときだけ
        proxy.Apply(app);
        app.UseAdminSecurityHeaders();
        MapEndpoints(app);
        return app;
    }

    private static void AddData(IServiceCollection services, WebSettings web, string contentRoot)
    {
        if (string.IsNullOrWhiteSpace(web.SecretKey))
        {
            throw new InvalidOperationException(
                "暗号鍵（GOOGLECALENDARSYNC_Security__SecretKey）が設定されていません。SecretProtector.GenerateKey() で作った値を、環境変数で渡してください。");
        }

        var provider = GoogleCalendarSyncDatabase.Instance.ParseProvider(web.DatabaseProvider, DatabaseProvider.Sqlite);
        var connectionString = GoogleCalendarSyncDatabase.Instance.ResolveConnectionString(provider, web.DatabaseConnectionString ?? "", contentRoot);
        GoogleCalendarSyncDatabase.Instance.EnsureSecure(provider, connectionString, web.DatabaseAllowInsecure);

        services.AddSingleton<IDbConnectionFactory>(new DbConnectionFactory(provider, connectionString));
        services.AddSingleton(new SecretProtector(web.SecretKey));
        services.AddSingleton<SyncConfigStore>();
        services.AddSingleton<SyncStateStore>();
        services.AddSingleton<EventLinkStore>();
        services.AddSingleton<WatchChannelStore>();
        services.AddHostedService(_ => new MigrationService(provider, connectionString));
    }

    private const string AppId = "GoogleCalendarSync";

    private static void AddAdmin(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(AdminAuthOptions.FromConfiguration(configuration));
        services.AddSingleton<ISecretCipher>(sp => new SecretCipherAdapter(sp.GetRequiredService<SecretProtector>()));
        services.AddSingleton(new PasswordHasher());
        services.AddSingleton(sp => new AdminUserStore(sp.GetRequiredService<IDbConnectionFactory>(), sp.GetRequiredService<ISecretCipher>(), sp.GetRequiredService<TimeProvider>(), AppId));
        services.AddSingleton(sp => new AdminSessionStore(sp.GetRequiredService<IDbConnectionFactory>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new AdminInvitationStore(sp.GetRequiredService<IDbConnectionFactory>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new AuditLogStore(sp.GetRequiredService<IDbConnectionFactory>()));
        services.AddSingleton(sp => new RateLimitStore(sp.GetRequiredService<IDbConnectionFactory>()));
        services.AddSingleton<AdminAuthService>();
        services.AddSingleton<ExternalSignIn>();
        AdminAuthSettings.AddPleasanterSso(services, configuration);
        AdminAuthSettings.AddSaml(services, configuration);
    }

    private static void AddSync(IServiceCollection services, WebSettings web, FailureMailOptions mail)
    {
        services.AddSingleton(sp => new WatchNotificationHandler(sp.GetRequiredService<WatchChannelStore>(), sp.GetRequiredService<ISyncTrigger>()));
        if (!web.WorkerEnabled)
        {
            // 受け口だけ動かす。合図を受けても、実行する者がいない
            services.AddSingleton<ISyncTrigger, NoSyncTrigger>();
            return;
        }

        var baseUrl = web.PleasanterBaseUrl
            ?? throw new InvalidOperationException("Pleasanter の URL（GOOGLECALENDARSYNC_Pleasanter__BaseUrl）が設定されていません。");
        AddNotifier(services, mail);
        services.AddSingleton(new PleasanterClientFactory());
        services.AddSingleton(sp => new GoogleCalendarServiceFactory(
            new ServiceAccountCredentialProvider(new SyncConfigKeySource(sp.GetRequiredService<SyncConfigStore>()))));
        services.AddSingleton(sp => new SyncComposer(
            sp.GetRequiredService<SyncConfigStore>(), sp.GetRequiredService<SyncStateStore>(), sp.GetRequiredService<EventLinkStore>(),
            sp.GetRequiredService<GoogleCalendarServiceFactory>(), sp.GetRequiredService<PleasanterClientFactory>(),
            baseUrl, web.PleasanterAllowInsecureHttp));
        services.AddSingleton(sp =>
        {
            var composer = sp.GetRequiredService<SyncComposer>();
            return new PollingScheduler(
                (settings, token) => composer.GetPairAsync(settings, token), sp.GetRequiredService<SyncStateStore>(), sp.GetRequiredService<ISyncFailureNotifier>());
        });
        services.AddSingleton<ISyncTrigger>(sp => sp.GetRequiredService<PollingScheduler>());
        services.AddHostedService<SyncWorker>();
    }

    /// <summary>失敗のメール通知。設定がそろっていれば送り、無ければ何もしない。設定の誤りは起動時に（値を出さずに）知らせる。</summary>
    private static void AddNotifier(IServiceCollection services, FailureMailOptions mail)
    {
        mail.Validate();
        if (mail.IsConfigured)
        {
            services.AddSingleton<ISyncFailureNotifier>(sp =>
                new MailFailureNotifier(CreateTransport(mail.Mail, sp.GetRequiredService<ILoggerFactory>()), mail.Recipients(), mail.SubjectPrefix));
        }
        else
        {
            services.AddSingleton<ISyncFailureNotifier>(new NullSyncFailureNotifier());
        }
    }

    private static IMailTransport CreateTransport(MailOptions options, ILoggerFactory loggers) => options.Transport switch
    {
        MailTransportKind.AmazonSes => new SesMailTransport(options, loggers.CreateLogger<SesMailTransport>()),
        MailTransportKind.AzureCommunicationServices => new AcsMailTransport(options, loggers.CreateLogger<AcsMailTransport>()),
        _ => new SmtpMailTransport(options, loggers.CreateLogger<SmtpMailTransport>()),
    };

    private sealed class NoSyncTrigger : ISyncTrigger
    {
        public bool Trigger(string configId) => false;
    }

    /// <summary>エンドポイントを張る。</summary>
    public static void MapEndpoints(WebApplication app)
    {
        AdminEndpoints.Map(app);
        app.MapPleasanterSso();
        app.MapSaml();
        app.MapAdminUi();
        ConfigEndpoints.Map(app);
        app.MapGet("/healthz", () => Results.Text("ok"));

        app.MapPost(WatchNotificationHandler.DefaultPath, async (HttpContext context, WatchNotificationHandler handler) =>
        {
            // 本文は読まない（Google の通知の本文は空）。見るのは 3 つのヘッダーだけ
            var headers = context.Request.Headers;
            await handler.HandleAsync(
                Header(headers, "X-Goog-Channel-ID"),
                Header(headers, "X-Goog-Channel-Token"),
                Header(headers, "X-Goog-Resource-State"),
                context.RequestAborted).ConfigureAwait(false);

            // 検証の成否によらず、同じ応答
            return Results.StatusCode(StatusCodes.Status200OK);
        });
    }

    private static string? Header(IHeaderDictionary headers, string name)
    {
        var value = headers[name].ToString();
        return string.IsNullOrEmpty(value) || value.Length > MaxHeaderLength ? null : value;
    }

    /// <summary>起動時に、マイグレーションを適用する（複数台が同時に起動しても、ロックで 1 台ずつ）。</summary>
    private sealed class MigrationService(DatabaseProvider provider, string connectionString) : IHostedLifecycleService
    {
        public async Task StartingAsync(CancellationToken cancellationToken) =>
            await GoogleCalendarSyncDatabase.Instance.Migrator
                .MigrateUpWithLockAsync(provider, connectionString, TimeSpan.FromMinutes(2), null, cancellationToken)
                .ConfigureAwait(false);

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
