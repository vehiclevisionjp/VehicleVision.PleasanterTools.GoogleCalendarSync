using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using VehicleVision.PleasanterTools.Core.Security;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Data;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Sync;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Tests;

/// <summary>
/// 常駐ホスト（Issue #48）。実際の Kestrel をループバックの空きポートで起動し、HTTP で確かめる。DB は SQLite の実物。
/// </summary>
public sealed class WebAppTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"gcsync-web-{Guid.NewGuid():N}");
    private readonly List<WebApplication> _apps = [];

    public WebAppTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        foreach (var app in _apps)
        {
            app.StopAsync().GetAwaiter().GetResult();
            app.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // 後始末の失敗は試験の結果にしない
        }
    }

    private sealed class RecordingTrigger : ISyncTrigger
    {
        public List<string> Triggered { get; } = [];

        public bool Trigger(string configId)
        {
            Triggered.Add(configId);
            return true;
        }
    }

    private string[] Args(bool worker = false, string? secret = "", string? baseUrl = "https://pleasanter.example.com") =>
    [
        "--urls=http://127.0.0.1:0",
        "--Database:Provider=Sqlite",
        $"--Database:ConnectionString=Data Source={Path.Combine(_dir, "app.db")};Pooling=False",
        $"--Security:SecretKey={(secret == "" ? SecretProtector.GenerateKey() : secret)}",
        .. baseUrl is null ? Array.Empty<string>() : [$"--Pleasanter:BaseUrl={baseUrl}"],
        $"--Worker:Enabled={worker}",
        $"--contentRoot={_dir}",
    ];

    private async Task<(WebApplication App, HttpClient Http, RecordingTrigger Trigger)> StartAsync(string[]? args = null)
    {
        var trigger = new RecordingTrigger();
        var app = GoogleCalendarSyncApp.Create(args ?? Args(), b => b.Services.AddSingleton<ISyncTrigger>(trigger));
        _apps.Add(app);
        await app.StartAsync();
        var address = app.Urls.First();
        return (app, new HttpClient { BaseAddress = new Uri(address) }, trigger);
    }

    private static HttpRequestMessage Notify(string? channel, string? token, string state = "exists")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, WatchNotificationHandler.DefaultPath);
        if (channel is not null)
        {
            request.Headers.Add("X-Goog-Channel-ID", channel);
        }

        if (token is not null)
        {
            request.Headers.Add("X-Goog-Channel-Token", token);
        }

        request.Headers.Add("X-Goog-Resource-State", state);
        return request;
    }

    private static SyncSettings Settings(string id = "cfg1", string calendar = "team@example.com") => new()
    {
        Id = id,
        SiteId = 100,
        GoogleCalendarId = calendar,
        ApiKeyUserTimeZoneId = "Asia/Tokyo",
        Delete = DeleteMode.Physical,
    };

    private static string NewKeyJson() => JsonSerializer.Serialize(new Dictionary<string, string>
    {
        ["type"] = "service_account",
        ["project_id"] = "p",
        ["private_key_id"] = "0123456789abcdef",
        ["private_key"] = RSA.Create(2048).ExportPkcs8PrivateKeyPem(),
        ["client_email"] = "sa@p.iam.gserviceaccount.com",
        ["client_id"] = "1",
        ["token_uri"] = "https://oauth2.googleapis.com/token",
    });

    // ---- 起動 ----

    [Fact]
    public async Task 起動でマイグレーションが当たり_healthzが200()
    {
        var (app, http, _) = await StartAsync();

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/healthz")).StatusCode);
        Assert.NotNull(app.Services.GetRequiredService<SyncConfigStore>());
        Assert.Empty(await app.Services.GetRequiredService<SyncConfigStore>().ListAsync());
    }

    [Fact]
    public void 暗号鍵が無ければ起動しない_Pleasanterの接続先が無ければ同期のジョブは起動しない()
    {
        Assert.Throws<InvalidOperationException>(() => GoogleCalendarSyncApp.Create(Args(secret: null)));
        Assert.Throws<InvalidOperationException>(() => GoogleCalendarSyncApp.Create(Args(worker: true, baseUrl: null)));
        // 受け口だけなら、Pleasanter の接続先は要らない
        _apps.Add(GoogleCalendarSyncApp.Create(Args(worker: false, baseUrl: null)));
    }

    // ---- 通知の受け口 ----

    [Fact]
    public async Task 検証に通った通知は合図にし_通らない通知は無視する_どちらも200で本文なし()
    {
        var (app, http, trigger) = await StartAsync();
        var configs = app.Services.GetRequiredService<SyncConfigStore>();
        await configs.CreateAsync(Settings());
        var channels = app.Services.GetRequiredService<WatchChannelStore>();
        var token = WatchChannelStore.GenerateToken();
        await channels.SaveAsync("cfg1", "channel-1", "res-1", token, DateTimeOffset.UtcNow.AddDays(7));

        var invalid = new[]
        {
            Notify("channel-1", "wrong-token"),
            Notify("other-channel", token),
            Notify("channel-1", null),
            Notify(null, token),
            Notify(new string('x', 600), token),
        };
        foreach (var request in invalid)
        {
            var response = await http.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Empty(await response.Content.ReadAsStringAsync());
        }

        Assert.Empty(trigger.Triggered);

        var ok = await http.SendAsync(Notify("channel-1", token));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Empty(await ok.Content.ReadAsStringAsync());
        Assert.Equal(["cfg1"], trigger.Triggered);

        // sync（チャンネル作成の確認）は、検証に通っても合図にしない。応答は同じ
        var sync = await http.SendAsync(Notify("channel-1", token, state: "sync"));
        Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        Assert.Single(trigger.Triggered);
    }

    [Fact]
    public async Task 通知の受け口はPOSTだけ_ほかのパスは無い()
    {
        var (_, http, _) = await StartAsync();

        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await http.GetAsync(WatchNotificationHandler.DefaultPath)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/admin")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsync("/webhooks/other", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsync("/api/configs", null)).StatusCode);
    }

    // ---- 同期の組み立て ----

    [Fact]
    public async Task 同期の対象は_有効で認証情報がそろった設定だけ()
    {
        var (app, _, _) = await StartAsync(Args(worker: true));
        var configs = app.Services.GetRequiredService<SyncConfigStore>();
        await configs.CreateAsync(Settings("ready", "a@example.com"), NewKeyJson(), "api-key-1111");
        await configs.CreateAsync(Settings("no-google", "b@example.com"), null, "api-key-2222");
        await configs.CreateAsync(Settings("no-key", "c@example.com"), NewKeyJson(), null);
        await configs.CreateAsync(Settings("disabled", "d@example.com"), NewKeyJson(), "api-key-3333");
        await configs.SetEnabledAsync("disabled", false);

        var runnable = await app.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<SyncWorker>().Single()
            .LoadRunnableAsync(CancellationToken.None);

        Assert.Equal(["ready"], runnable.Select(s => s.Id).ToArray());
    }

    [Fact]
    public async Task 同期の組は設定が同じ間は使い回し_設定が変われば作り直す_鍵が無ければ失敗する()
    {
        var (app, _, _) = await StartAsync(Args(worker: true));
        var configs = app.Services.GetRequiredService<SyncConfigStore>();
        var composer = app.Services.GetRequiredService<SyncComposer>();
        var settings = Settings();
        await configs.CreateAsync(settings, NewKeyJson(), "api-key-1111");

        var first = await composer.GetPairAsync(settings, CancellationToken.None);
        Assert.Same(first, await composer.GetPairAsync(settings, CancellationToken.None));
        var changed = settings with { Detection = new DetectionSettings { IntervalSeconds = 120 } };
        Assert.NotSame(first, await composer.GetPairAsync(changed, CancellationToken.None));

        await configs.CreateAsync(Settings("nokey", "z@example.com"), null, "api-key-2222");
        await Assert.ThrowsAsync<VehicleVision.PleasanterTools.GoogleCalendarSync.Google.GoogleCredentialException>(
            () => composer.GetPairAsync(Settings("nokey", "z@example.com"), CancellationToken.None));
    }

    [Fact]
    public void メール通知は_設定がそろえば有効で_無ければ何もしない()
    {
        var off = GoogleCalendarSyncApp.Create(Args(worker: true));
        _apps.Add(off);
        Assert.IsType<NullSyncFailureNotifier>(off.Services.GetRequiredService<ISyncFailureNotifier>());

        string[] mail = ["--MAIL_ENABLED=true", "--MAIL_SMTP_HOST=smtp.example.test", "--MAIL_FROM_ADDRESS=sync@example.test", "--Notification:To=ops@example.test"];
        var on = GoogleCalendarSyncApp.Create([.. Args(worker: true), .. mail]);
        _apps.Add(on);
        Assert.IsType<Notifications.MailFailureNotifier>(on.Services.GetRequiredService<ISyncFailureNotifier>());
    }

    [Fact]
    public void メール通知の設定の誤りは_値を出さずに起動を止める()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => GoogleCalendarSyncApp.Create(
        [
            .. Args(worker: true), "--MAIL_ENABLED=true", "--MAIL_SMTP_HOST=smtp.example.test", "--MAIL_FROM_ADDRESS=sync@example.test",
            "--MAIL_SMTP_PASSWORD=pw-SENTINEL", "--Notification:To=bad-SENTINEL",
        ]));
        Assert.Contains("Notification:To", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("SENTINEL", ex.Message, StringComparison.Ordinal);
    }
}
