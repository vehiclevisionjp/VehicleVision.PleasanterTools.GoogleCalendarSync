using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Sync;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Tests.Sync;

/// <summary>
/// <c>polling</c> のスケジューラ（Issue #17）。<see cref="PleasanterToGoogleSyncTests"/> の差し替えと SQLite の実物を共有する。
/// 時計はスケジューラ専用の可変の時計で、間隔・待ちの延長を試験する。
/// </summary>
public sealed partial class PleasanterToGoogleSyncTests
{
    private sealed class MutableTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class RecordingNotifier : ISyncFailureNotifier
    {
        public List<string> Events { get; } = [];
        public bool Throw { get; set; }

        public Task NotifyFailureAsync(string configId, int consecutiveFailures, string message, CancellationToken cancellationToken = default)
        {
            Events.Add($"failure:{configId}:{consecutiveFailures}");
            return Throw ? Task.FromException(new InvalidOperationException("通知に失敗")) : Task.CompletedTask;
        }

        public Task NotifyRecoveredAsync(string configId, CancellationToken cancellationToken = default)
        {
            Events.Add($"recovered:{configId}");
            return Task.CompletedTask;
        }
    }

    private static readonly DateTimeOffset PollStart = new(2026, 12, 12, 0, 0, 0, TimeSpan.Zero);

    private static PollingScheduler Scheduler(Rig rig, MutableTime clock, RecordingNotifier? notifier = null, string owner = "me") =>
        new(rig.ToPleasanter, rig.ToGoogle, rig.States, notifier, new PollingOptions { NotifyAfterFailures = 3 }, clock, owner);

    private static SyncSettings WithInterval(SyncSettings settings, int seconds) =>
        settings with { Detection = new DetectionSettings { IntervalSeconds = seconds } };

    [Fact]
    public async Task 間隔が来るまでは実行せず_来たら実行し_両方向を反映する()
    {
        var rig = await BuildAsync(WithInterval(Settings(), 60));
        var clock = new MutableTime(PollStart);
        var scheduler = Scheduler(rig, clock);
        rig.Google.AddInGoogle(Draft("Google の予定"));
        rig.Pleasanter.AddByUser("Pleasanter の予定", "2026/12/15 9:00:00", "2026/12/15 10:00:00");

        var first = await scheduler.RunDueAsync([rig.Settings]);
        Assert.Equal(PollingCycleStatus.Succeeded, Assert.Single(first).Status);
        Assert.Equal(2, rig.Pleasanter.Records.Count);
        Assert.Equal(2, rig.Google.Events.Count);

        // 30 秒後はまだ。61 秒後に再び実行する
        clock.Now = PollStart.AddSeconds(30);
        Assert.Empty(await scheduler.RunDueAsync([rig.Settings]));
        clock.Now = PollStart.AddSeconds(61);
        Assert.Single(await scheduler.RunDueAsync([rig.Settings]));
    }

    [Fact]
    public async Task 他の台が貸し出しを持っていれば実行せず_終われば返す()
    {
        var rig = await BuildAsync(WithInterval(Settings(), 60));
        var clock = new MutableTime(PollStart);
        var scheduler = Scheduler(rig, clock, owner: "me");
        rig.Pleasanter.AddByUser("予定", "2026/12/15 9:00:00", "2026/12/15 10:00:00");

        Assert.True(await rig.States.TryAcquireLeaseAsync("cfg1", "other-node", TimeSpan.FromMinutes(10)));
        var blocked = await scheduler.RunDueAsync([rig.Settings]);

        Assert.Equal(PollingCycleStatus.Skipped, Assert.Single(blocked).Status);
        Assert.Equal(0, rig.Google.WriteCount);

        // 相手が返せば、間隔のあとに動ける。動いたあとは貸し出しを返している
        Assert.True(await rig.States.ReleaseLeaseAsync("cfg1", "other-node"));
        clock.Now = PollStart.AddSeconds(61);
        Assert.Equal(PollingCycleStatus.Succeeded, Assert.Single(await scheduler.RunDueAsync([rig.Settings])).Status);
        Assert.True(await rig.States.TryAcquireLeaseAsync("cfg1", "other-node", TimeSpan.FromMinutes(10)));
    }

    [Fact]
    public async Task 失敗が続くと待ちを延ばし_閾値で1回だけ通知し_復旧で1回だけ知らせる()
    {
        var rig = await BuildAsync(WithInterval(Settings(), 60));
        var clock = new MutableTime(PollStart);
        var notifier = new RecordingNotifier();
        var scheduler = Scheduler(rig, clock, notifier);
        var broken = rig.Settings with { ApiKeyUserTimeZoneId = "No/Such_Zone" };

        // 1 回目の失敗: 次は 2 分後（間隔 60 秒の 2 倍）
        var r1 = Assert.Single(await scheduler.RunDueAsync([broken]));
        Assert.Equal(PollingCycleStatus.Failed, r1.Status);
        clock.Now = PollStart.AddSeconds(61);
        Assert.Empty(await scheduler.RunDueAsync([broken]));
        clock.Now = PollStart.AddSeconds(121);
        Assert.Single(await scheduler.RunDueAsync([broken]));

        // 2 回目の失敗の次は 4 分後。3 回目で通知する
        clock.Now = PollStart.AddSeconds(121 + 239);
        Assert.Empty(await scheduler.RunDueAsync([broken]));
        clock.Now = PollStart.AddSeconds(121 + 241);
        Assert.Single(await scheduler.RunDueAsync([broken]));
        Assert.Equal(["failure:cfg1:3"], notifier.Events);

        // 4 回目以降は、通知を重ねない
        clock.Now += TimeSpan.FromMinutes(10);
        Assert.Single(await scheduler.RunDueAsync([broken]));
        Assert.Single(notifier.Events);

        // 直ったら、1 回だけ知らせ、待ちは間隔へ戻る
        clock.Now += TimeSpan.FromMinutes(20);
        Assert.Equal(PollingCycleStatus.Succeeded, Assert.Single(await scheduler.RunDueAsync([rig.Settings])).Status);
        Assert.Equal(["failure:cfg1:3", "recovered:cfg1"], notifier.Events);
        clock.Now += TimeSpan.FromSeconds(61);
        Assert.Single(await scheduler.RunDueAsync([rig.Settings]));
        Assert.Equal(2, notifier.Events.Count);
    }

    [Fact]
    public async Task 待ちは上限を超えず_通知の失敗は同期を止めず_失敗の結果に秘密を出さない()
    {
        var rig = await BuildAsync(WithInterval(Settings(), 600));
        var clock = new MutableTime(PollStart);
        var notifier = new RecordingNotifier { Throw = true };
        var scheduler = new PollingScheduler(
            rig.ToPleasanter, rig.ToGoogle, rig.States, notifier,
            new PollingOptions { NotifyAfterFailures = 1, MaxBackoff = TimeSpan.FromMinutes(15) }, clock, "me");
        var broken = rig.Settings with { ApiKeyUserTimeZoneId = "No/Such_Zone" };

        var result = Assert.Single(await scheduler.RunDueAsync([broken]));

        Assert.Equal(PollingCycleStatus.Failed, result.Status);
        Assert.DoesNotContain("No/Such_Zone", result.Message, StringComparison.Ordinal);
        Assert.Single(notifier.Events);

        // 間隔 600 秒の 2 倍は 20 分だが、上限 15 分で再試行する
        clock.Now = PollStart.AddMinutes(14);
        Assert.Empty(await scheduler.RunDueAsync([broken]));
        clock.Now = PollStart.AddMinutes(16);
        Assert.Single(await scheduler.RunDueAsync([broken]));
    }

    [Fact]
    public async Task ある設定の失敗は他の設定を止めない()
    {
        var rig = await BuildAsync(WithInterval(Settings(), 60));
        var clock = new MutableTime(PollStart);
        var scheduler = Scheduler(rig, clock);
        rig.Google.AddInGoogle(Draft("予定"));
        var other = rig.Settings with { Id = "broken", GoogleCalendarId = "broken@example.com" };
        await rig.Configs.CreateAsync(other);
        var broken = other with { ApiKeyUserTimeZoneId = "No/Such_Zone" };

        var results = await scheduler.RunDueAsync([broken, rig.Settings]);

        Assert.Equal(2, results.Count);
        Assert.Equal(PollingCycleStatus.Failed, results.Single(r => r.ConfigId == "broken").Status);
        Assert.Equal(PollingCycleStatus.Succeeded, results.Single(r => r.ConfigId == "cfg1").Status);
        Assert.Single(rig.Pleasanter.Records);
    }

    [Fact]
    public async Task 起動後の最初の実行は全件を取り直し_以後は差分で_期間が来たら再び全件を取り直す()
    {
        var rig = await BuildAsync(WithInterval(Settings(), 60));
        var clock = new MutableTime(PollStart);
        var scheduler = Scheduler(rig, clock);

        await scheduler.RunDueAsync([rig.Settings]);
        clock.Now = PollStart.AddSeconds(61);
        await scheduler.RunDueAsync([rig.Settings]);
        clock.Now = PollStart.AddHours(25);
        await scheduler.RunDueAsync([rig.Settings]);

        // Google の読み取りの syncToken: 最初と 24 時間後は null（全件）、その間は差分
        Assert.Equal([false, true, false], rig.Google.ListTokens.Select(t => t is not null).ToArray());
    }

    [Fact]
    public async Task 通知の合図で次の実行を早める_失敗の待ちの最中は早めない()
    {
        var rig = await BuildAsync(WithInterval(Settings(), 600));
        var clock = new MutableTime(PollStart);
        var scheduler = Scheduler(rig, clock);

        // まだ知らない設定は、合図を受けない（最初の実行は元から即時）
        Assert.False(scheduler.Trigger("cfg1"));
        await scheduler.RunDueAsync([rig.Settings]);

        clock.Now = PollStart.AddSeconds(10);
        Assert.Empty(await scheduler.RunDueAsync([rig.Settings]));
        Assert.True(scheduler.Trigger("cfg1"));
        Assert.Single(await scheduler.RunDueAsync([rig.Settings]));

        // 失敗が続いている間は、合図があっても待ちを守る
        var broken = rig.Settings with { ApiKeyUserTimeZoneId = "No/Such_Zone" };
        clock.Now = PollStart.AddHours(1);
        Assert.Single(await scheduler.RunDueAsync([broken]));
        Assert.False(scheduler.Trigger("cfg1"));
        Assert.Empty(await scheduler.RunDueAsync([broken]));
    }

    [Fact]
    public async Task 実行の最中に届いた合図は_終わったあとの次の実行へ持ち越す()
    {
        var rig = await BuildAsync(WithInterval(Settings(), 600));
        var clock = new MutableTime(PollStart);
        var scheduler = Scheduler(rig, clock);
        await scheduler.RunDueAsync([rig.Settings]);

        // 実行の最中（Google を読んでいる間）に合図が届く
        rig.Google.OnList = () => scheduler.Trigger("cfg1");
        clock.Now = PollStart.AddSeconds(601);
        await scheduler.RunDueAsync([rig.Settings]);
        rig.Google.OnList = null;

        // 間隔（600 秒）を待たずに、すぐ次が実行される
        Assert.Single(await scheduler.RunDueAsync([rig.Settings]));
    }
}
