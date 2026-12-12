using VehicleVision.PleasanterTools.Core.Data;
using VehicleVision.PleasanterTools.Core.Security;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Data;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Sync;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Tests.Sync;

/// <summary>
/// <c>webhook</c>: チャンネルの登録・更新と、通知の検証（Issue #18）。DB は SQLite の実物、Google は差し替え。
/// </summary>
public sealed class WatchTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 0, 0, 0, TimeSpan.Zero);
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"gcsync-watch-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    private sealed class MutableTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeWatchApi(MutableTime clock) : ICalendarWatchApi
    {
        public List<(string CalendarId, string ChannelId, string Address, string Token)> Watches { get; } = [];
        public List<(string ChannelId, string ResourceId)> Stops { get; } = [];
        public Exception? FailWatch { get; set; }
        public Exception? FailStop { get; set; }

        public Task<WatchRegistration> WatchAsync(
            string calendarId, string channelId, string address, string token, CancellationToken cancellationToken = default)
        {
            if (FailWatch is not null)
            {
                return Task.FromException<WatchRegistration>(FailWatch);
            }

            Watches.Add((calendarId, channelId, address, token));
            return Task.FromResult(new WatchRegistration($"res-{Watches.Count}", clock.Now.AddDays(7)));
        }

        public Task StopAsync(string channelId, string resourceId, CancellationToken cancellationToken = default)
        {
            Stops.Add((channelId, resourceId));
            return FailStop is null ? Task.CompletedTask : Task.FromException(FailStop);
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

    private sealed record Rig(
        WatchChannelManager Manager, WatchNotificationHandler Handler, FakeWatchApi Google, WatchChannelStore Channels,
        RecordingTrigger Trigger, MutableTime Clock, SyncSettings Settings);

    private static SyncSettings Settings(DetectionMode mode = DetectionMode.Webhook) => new()
    {
        Id = "cfg1",
        SiteId = 100,
        GoogleCalendarId = "team@example.com",
        ApiKeyUserTimeZoneId = "Asia/Tokyo",
        Delete = DeleteMode.Physical,
        Detection = new DetectionSettings { Mode = mode },
    };

    private async Task<Rig> BuildAsync(string url = "https://sync.example.com/notify", DetectionMode mode = DetectionMode.Webhook)
    {
        var cs = $"Data Source={_path};Pooling=False";
        GoogleCalendarSyncDatabase.Instance.Migrator.MigrateUp(DatabaseProvider.Sqlite, cs);
        var factory = new DbConnectionFactory(DatabaseProvider.Sqlite, cs);
        var settings = Settings(mode);
        await new SyncConfigStore(factory, new SecretProtector(SecretProtector.GenerateKey())).CreateAsync(settings);

        var clock = new MutableTime(Now);
        var channels = new WatchChannelStore(factory, clock);
        var google = new FakeWatchApi(clock);
        var trigger = new RecordingTrigger();
        return new Rig(
            new WatchChannelManager(google, channels, new Uri(url), time: clock),
            new WatchNotificationHandler(channels, trigger), google, channels, trigger, clock, settings);
    }

    // ---- 登録・更新 ----

    [Fact]
    public async Task webhookの設定にチャンネルを作り_トークンはSHA256だけを保管する()
    {
        var rig = await BuildAsync();

        var action = await rig.Manager.EnsureAsync(rig.Settings);

        Assert.Equal(WatchChannelAction.Created, action);
        var watch = Assert.Single(rig.Google.Watches);
        Assert.Equal("team@example.com", watch.CalendarId);
        Assert.Equal("https://sync.example.com/notify", watch.Address);
        var saved = (await rig.Channels.GetAsync("cfg1"))!;
        Assert.Equal(watch.ChannelId, saved.ChannelId);
        Assert.Equal("res-1", saved.ResourceId);
        // Google へ渡したトークンで照合に通り、DB のどこにも平文では残らない
        Assert.NotNull(await rig.Channels.FindVerifiedAsync(watch.ChannelId, watch.Token));
        Assert.DoesNotContain(watch.Token, saved.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task 失効まで余裕があれば何もせず_近づいたら作り直して古いチャンネルを止める()
    {
        var rig = await BuildAsync();
        await rig.Manager.EnsureAsync(rig.Settings);
        var first = rig.Google.Watches[0];

        rig.Clock.Now = Now.AddDays(5);
        Assert.Equal(WatchChannelAction.None, await rig.Manager.EnsureAsync(rig.Settings));
        Assert.Single(rig.Google.Watches);

        // 失効（7 日後）の 1 日前を過ぎると、作り直す
        rig.Clock.Now = Now.AddDays(6).AddHours(1);
        Assert.Equal(WatchChannelAction.Renewed, await rig.Manager.EnsureAsync(rig.Settings));
        Assert.Equal(2, rig.Google.Watches.Count);
        Assert.Equal((first.ChannelId, "res-1"), Assert.Single(rig.Google.Stops));
        var second = rig.Google.Watches[1];
        Assert.NotEqual(first.ChannelId, second.ChannelId);
        Assert.NotEqual(first.Token, second.Token);

        // 古いチャンネルとトークンは、もう通らない
        Assert.Null(await rig.Channels.FindVerifiedAsync(first.ChannelId, first.Token));
        Assert.NotNull(await rig.Channels.FindVerifiedAsync(second.ChannelId, second.Token));
    }

    [Fact]
    public async Task 古いチャンネルを止められなくても_作り直しは成功する()
    {
        var rig = await BuildAsync();
        await rig.Manager.EnsureAsync(rig.Settings);
        rig.Google.FailStop = new GoogleCallException(GoogleErrorKind.NotFound, 404, null, "gone");

        rig.Clock.Now = Now.AddDays(6).AddHours(1);

        Assert.Equal(WatchChannelAction.Renewed, await rig.Manager.EnsureAsync(rig.Settings));
        Assert.Equal("res-2", (await rig.Channels.GetAsync("cfg1"))!.ResourceId);
    }

    [Fact]
    public async Task 作り直しに失敗したら例外を投げ_今のチャンネルは残す()
    {
        var rig = await BuildAsync();
        await rig.Manager.EnsureAsync(rig.Settings);
        var before = rig.Google.Watches[0];
        rig.Google.FailWatch = new GoogleCallException(GoogleErrorKind.Transient, 503, null, "busy");

        rig.Clock.Now = Now.AddDays(6).AddHours(1);

        await Assert.ThrowsAsync<GoogleCallException>(() => rig.Manager.EnsureAsync(rig.Settings));
        Assert.NotNull(await rig.Channels.FindVerifiedAsync(before.ChannelId, before.Token));
        Assert.Empty(rig.Google.Stops);
    }

    [Fact]
    public async Task 宛先がHTTPSでなければチャンネルを作らない()
    {
        var rig = await BuildAsync(url: "http://sync.example.com/notify");

        await Assert.ThrowsAsync<ArgumentException>(() => rig.Manager.EnsureAsync(rig.Settings));

        Assert.Empty(rig.Google.Watches);
    }

    [Fact]
    public async Task pollingの設定にはチャンネルを作らず_webhookでなくなったら止めて消す()
    {
        var rig = await BuildAsync(mode: DetectionMode.Polling);
        Assert.Equal(WatchChannelAction.None, await rig.Manager.EnsureAsync(rig.Settings));
        Assert.Empty(rig.Google.Watches);

        // webhook で作ったあと、polling に切り替えた
        await rig.Manager.EnsureAsync(Settings(DetectionMode.Webhook));
        var channel = rig.Google.Watches[0];
        Assert.Equal(WatchChannelAction.Stopped, await rig.Manager.EnsureAsync(rig.Settings));
        Assert.Equal((channel.ChannelId, "res-1"), Assert.Single(rig.Google.Stops));
        Assert.Null(await rig.Channels.GetAsync("cfg1"));
    }

    // ---- 通知の検証 ----

    [Fact]
    public async Task 検証に通った通知は差分取得の合図にする_syncは確認だけ()
    {
        var rig = await BuildAsync();
        await rig.Manager.EnsureAsync(rig.Settings);
        var watch = rig.Google.Watches[0];

        Assert.Equal(WatchNotificationOutcome.Acknowledged, await rig.Handler.HandleAsync(watch.ChannelId, watch.Token, "sync"));
        Assert.Empty(rig.Trigger.Triggered);

        Assert.Equal(WatchNotificationOutcome.Triggered, await rig.Handler.HandleAsync(watch.ChannelId, watch.Token, "exists"));
        Assert.Equal(WatchNotificationOutcome.Triggered, await rig.Handler.HandleAsync(watch.ChannelId, watch.Token, "not_exists"));
        Assert.Equal(["cfg1", "cfg1"], rig.Trigger.Triggered);
    }

    [Fact]
    public async Task 検証に失敗した通知は無視する_トークン違い_チャンネル違い_欠け_期限切れ()
    {
        var rig = await BuildAsync();
        await rig.Manager.EnsureAsync(rig.Settings);
        var watch = rig.Google.Watches[0];

        Assert.Equal(WatchNotificationOutcome.Rejected, await rig.Handler.HandleAsync(watch.ChannelId, "wrong-token", "exists"));
        Assert.Equal(WatchNotificationOutcome.Rejected, await rig.Handler.HandleAsync("other-channel", watch.Token, "exists"));
        Assert.Equal(WatchNotificationOutcome.Rejected, await rig.Handler.HandleAsync(watch.ChannelId, null, "exists"));
        Assert.Equal(WatchNotificationOutcome.Rejected, await rig.Handler.HandleAsync(null, watch.Token, "exists"));
        Assert.Equal(WatchNotificationOutcome.Rejected, await rig.Handler.HandleAsync("", "", "exists"));

        // トークンは通るが、チャンネルの期限が切れている
        rig.Clock.Now = Now.AddDays(8);
        Assert.Equal(WatchNotificationOutcome.Rejected, await rig.Handler.HandleAsync(watch.ChannelId, watch.Token, "exists"));

        Assert.Empty(rig.Trigger.Triggered);
    }
}
