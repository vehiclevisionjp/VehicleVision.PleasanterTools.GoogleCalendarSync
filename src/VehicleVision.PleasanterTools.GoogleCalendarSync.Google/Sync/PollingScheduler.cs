using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Data;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Sync;

/// <summary>スケジューラの調整値。</summary>
public sealed record PollingOptions
{
    /// <summary>失敗が続いたときの待ちの上限。</summary>
    public TimeSpan MaxBackoff { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>連続した失敗がこの回数に達したら通知する。</summary>
    public int NotifyAfterFailures { get; init; } = 3;

    /// <summary>Pleasanter の全件の読み取り（物理削除の突き合わせ）の間隔。</summary>
    public TimeSpan FullScanInterval { get; init; } = TimeSpan.FromHours(1);

    /// <summary>定期の期間を先へ進める（全件の取り直し）の間隔。</summary>
    public TimeSpan WindowAdvanceInterval { get; init; } = TimeSpan.FromHours(24);

    /// <summary>1 回の実行の貸し出しの最短の長さ。間隔の 3 倍のほうが長ければそちらにする。</summary>
    public TimeSpan MinLeaseDuration { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>同時に動かす設定の数。</summary>
    public int MaxParallelism { get; init; } = 4;

    /// <summary>起きて、期限の来た設定を探す間隔（<see cref="PollingScheduler.RunAsync"/>）。</summary>
    public TimeSpan Tick { get; init; } = TimeSpan.FromSeconds(5);
}

/// <summary>1 つの設定で実行する、2 つの方向の同期。</summary>
/// <param name="ToPleasanter">Google → Pleasanter。</param>
/// <param name="ToGoogle">Pleasanter → Google。</param>
public sealed record SyncPair(GoogleToPleasanterSync ToPleasanter, PleasanterToGoogleSync ToGoogle);

/// <summary>1 回の実行の結果。</summary>
/// <param name="ConfigId">設定の ID。</param>
/// <param name="Status">結果の種類。</param>
/// <param name="Message">説明（失敗のときは安全な説明。秘密は入れない）。</param>
public sealed record PollingCycleResult(string ConfigId, PollingCycleStatus Status, string Message);

/// <summary>1 回の実行の結果の種類。</summary>
public enum PollingCycleStatus
{
    /// <summary>成功した。</summary>
    Succeeded,

    /// <summary>失敗した（次回は待ちを延ばして再試行する）。</summary>
    Failed,

    /// <summary>他の実行（他の台）が貸し出しを持っているため、行わなかった。</summary>
    Skipped,
}

/// <summary>
/// <c>polling</c>: 一定間隔で、Google → Pleasanter と Pleasanter → Google の差分を反映する（Issue #17）。
/// </summary>
/// <remarks>
/// <para>
/// <b>二重実行の防止</b>: 設定ごとに、DB の貸し出し（<see cref="SyncStateStore.TryAcquireLeaseAsync"/>）を取れた台だけが動く。
/// 複数台で同じ DB を使っても、同じ設定が同時に流れない。期限があるので、落ちた台の貸し出しは期限で空く。
/// 貸し出しは、1 回の実行の途中で延ばす。<b>それでも 1 回の実行が貸し出しより長く続くと、他が始められる</b>
/// （その場合も、ID 対応表の一意制約が重複の作成を止める）。
/// </para>
/// <para>
/// <b>失敗時</b>: 次の実行までの待ちを、間隔 × 2 の失敗回数乗（上限 <see cref="PollingOptions.MaxBackoff"/>）に延ばす。成功すると間隔に戻る。
/// 連続した失敗が <see cref="PollingOptions.NotifyAfterFailures"/> 回に達したら 1 回だけ通知し、復旧したら 1 回だけ知らせる。
/// 通知の失敗は、同期を止めない。<b>1 つの設定の失敗が、他の設定を止めない。</b>
/// </para>
/// <para>
/// <b>各実行の中身</b>: Google → Pleasanter、続けて Pleasanter → Google。片方が失敗しても、もう片方は行う（互いの起点は別）。
/// Pleasanter の全件の読み取りは <see cref="PollingOptions.FullScanInterval"/> ごと、定期の期間を進める全件の取り直しは
/// <see cref="PollingOptions.WindowAdvanceInterval"/> ごと（どちらもこのプロセスの中で数える。再起動後は最初に 1 回行う）。
/// </para>
/// </remarks>
public sealed class PollingScheduler : ISyncTrigger
{
    private readonly Func<SyncSettings, CancellationToken, Task<SyncPair>> _resolve;
    private readonly SyncStateStore _states;
    private readonly ISyncFailureNotifier _notifier;
    private readonly PollingOptions _options;
    private readonly TimeProvider _time;
    private readonly string _owner;

    /// <summary>設定ごとに、実行する同期の組を決める形（本番。設定ごとに接続先と認証情報が違う）。</summary>
    /// <param name="resolve">設定から、その設定の同期の組を返す。</param>
    /// <param name="states">同期の状態（貸し出しにも使う）。</param>
    /// <param name="notifier">失敗の通知。省略すると何もしない。</param>
    /// <param name="options">調整値。</param>
    /// <param name="time">時計。</param>
    /// <param name="owner">貸し出しの持ち主。省略するとプロセスごとに一意の値。</param>
    public PollingScheduler(
        Func<SyncSettings, CancellationToken, Task<SyncPair>> resolve,
        SyncStateStore states,
        ISyncFailureNotifier? notifier = null,
        PollingOptions? options = null,
        TimeProvider? time = null,
        string? owner = null)
    {
        _resolve = resolve ?? throw new ArgumentNullException(nameof(resolve));
        _states = states ?? throw new ArgumentNullException(nameof(states));
        _notifier = notifier ?? new NullSyncFailureNotifier();
        _options = options ?? new PollingOptions();
        _time = time ?? TimeProvider.System;
        _owner = owner ?? Guid.NewGuid().ToString("N");
    }

    /// <summary>全設定で同じ同期の組を使う形（接続先が 1 つのときと、試験）。</summary>
    public PollingScheduler(
        GoogleToPleasanterSync toPleasanter,
        PleasanterToGoogleSync toGoogle,
        SyncStateStore states,
        ISyncFailureNotifier? notifier = null,
        PollingOptions? options = null,
        TimeProvider? time = null,
        string? owner = null)
        : this((_, _) => Task.FromResult(new SyncPair(toPleasanter, toGoogle)), states, notifier, options, time, owner)
    {
    }

    private readonly Dictionary<string, Schedule> _schedules = [];
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _wake = new(0, int.MaxValue);

    /// <summary>設定ごとの、次の予定と数え上げ。</summary>
    private sealed class Schedule
    {
        public DateTimeOffset NextDue { get; set; } = DateTimeOffset.MinValue;
        public DateTimeOffset? LastFullScan { get; set; }
        public DateTimeOffset? LastWindowAdvance { get; set; }
        public int Failures { get; set; }
        public bool Notified { get; set; }

        /// <summary>実行の最中に合図が来た（終わったら、間隔を待たずに次を行う）。</summary>
        public bool Pending { get; set; }
    }

    /// <summary>
    /// 設定の次の実行を、今にする（<c>webhook</c> の通知から呼ぶ）。<b>失敗の待ちの最中は早めない</b>
    /// （通知が続いても、失敗を高速で繰り返さない）。知らない設定は <see langword="false"/>。
    /// </summary>
    public bool Trigger(string configId)
    {
        lock (_gate)
        {
            if (!_schedules.TryGetValue(configId, out var schedule) || schedule.Failures > 0)
            {
                return false;
            }

            schedule.NextDue = DateTimeOffset.MinValue;
            schedule.Pending = true;
        }

        _wake.Release();
        return true;
    }

    /// <summary>期限の来た設定を 1 回ずつ実行する。期限の来ていない設定は含めない。</summary>
    /// <param name="configs">対象の設定（<see cref="DetectionMode.Polling"/> と、<see cref="DetectionMode.Webhook"/> の保険の両方）。</param>
    /// <param name="cancellationToken">取り消し。</param>
    public async Task<IReadOnlyList<PollingCycleResult>> RunDueAsync(
        IReadOnlyList<SyncSettings> configs, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configs);
        var now = _time.GetUtcNow();
        List<SyncSettings> due;
        lock (_gate)
        {
            due = configs.Where(c => !_schedules.TryGetValue(c.Id, out var s) || s.NextDue <= now).ToList();
        }

        var results = new List<PollingCycleResult>();
        await Parallel.ForEachAsync(
            due,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, _options.MaxParallelism), CancellationToken = cancellationToken },
            async (settings, token) =>
            {
                var result = await RunOneAsync(settings, token).ConfigureAwait(false);
                lock (_gate)
                {
                    results.Add(result);
                }
            }).ConfigureAwait(false);
        return results;
    }

    /// <summary>取り消されるまで、一定間隔で期限の来た設定を実行し続ける。</summary>
    /// <param name="loadConfigs">設定の一覧の取得（毎回読み直すので、設定の変更が次の周回で反映される）。</param>
    /// <param name="cancellationToken">取り消し。</param>
    public async Task RunAsync(Func<CancellationToken, Task<IReadOnlyList<SyncSettings>>> loadConfigs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loadConfigs);
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await RunDueAsync(await loadConfigs(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 設定の読み取りの失敗など。次の周回で再試行する（このループを止めない）
                _ = ex;
            }

            try
            {
                // 通知（Trigger）で早く起きる。起きなければ周期のとおり
                await _wake.WaitAsync(_options.Tick, cancellationToken).ConfigureAwait(false);
                while (_wake.Wait(0))
                {
                    // 重なった合図は 1 回にまとめる
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task<PollingCycleResult> RunOneAsync(SyncSettings settings, CancellationToken cancellationToken)
    {
        var interval = TimeSpan.FromSeconds(settings.Detection.IntervalSeconds);
        var lease = interval * 3 > _options.MinLeaseDuration ? interval * 3 : _options.MinLeaseDuration;
        var now = _time.GetUtcNow();
        var schedule = ScheduleOf(settings.Id);
        lock (_gate)
        {
            // この実行が読む差分には、ここまでの合図が含まれる。実行の最中に来た合図だけを、次へ持ち越す
            schedule.Pending = false;
        }

        bool acquired;
        try
        {
            acquired = await _states.TryAcquireLeaseAsync(settings.Id, _owner, lease, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return await OnFailureAsync(settings, schedule, interval, $"貸し出しを取れませんでした: {ex.GetType().Name}", cancellationToken).ConfigureAwait(false);
        }

        if (!acquired)
        {
            // 他が動いている。次は間隔のあとに見る
            lock (_gate)
            {
                schedule.NextDue = now + interval;
            }

            return new PollingCycleResult(settings.Id, PollingCycleStatus.Skipped, "他の実行が貸し出しを持っています。");
        }

        try
        {
            var errors = new List<string>();
            SyncPair? pair = null;
            await TryAsync(errors, async () => pair = await _resolve(settings, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
            if (pair is null)
            {
                return await OnFailureAsync(settings, schedule, interval, string.Join(" / ", errors), cancellationToken).ConfigureAwait(false);
            }

            var advance = schedule.LastWindowAdvance is null || now - schedule.LastWindowAdvance >= _options.WindowAdvanceInterval;
            var fullScan = schedule.LastFullScan is null || now - schedule.LastFullScan >= _options.FullScanInterval;

            await TryAsync(errors, async () =>
            {
                _ = advance && settings.Recurrence.Mode == RecurrenceMode.Expand
                    ? await pair.ToPleasanter.AdvanceWindowAsync(settings, cancellationToken).ConfigureAwait(false)
                    : await pair.ToPleasanter.RunAsync(settings, cancellationToken).ConfigureAwait(false);
            }).ConfigureAwait(false);

            await _states.RenewLeaseAsync(settings.Id, _owner, lease, cancellationToken).ConfigureAwait(false);

            await TryAsync(errors, async () =>
            {
                _ = await pair.ToGoogle.RunAsync(settings, fullScan, cancellationToken).ConfigureAwait(false);
            }).ConfigureAwait(false);

            if (errors.Count > 0)
            {
                return await OnFailureAsync(settings, schedule, interval, string.Join(" / ", errors), cancellationToken).ConfigureAwait(false);
            }

            lock (_gate)
            {
                schedule.LastFullScan = fullScan ? now : schedule.LastFullScan;
                schedule.LastWindowAdvance = advance ? now : schedule.LastWindowAdvance;
            }

            return await OnSuccessAsync(settings, schedule, interval, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await _states.ReleaseLeaseAsync(settings.Id, _owner, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>失敗は、種類だけを残す（例外の文言に、鍵や URL が入りうるため、通知と結果へは出さない。詳細は状態の記録にある）。</summary>
    private static async Task TryAsync(List<string> errors, Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            errors.Add(ex.GetType().Name);
        }
    }

    private async Task<PollingCycleResult> OnSuccessAsync(SyncSettings settings, Schedule schedule, TimeSpan interval, CancellationToken cancellationToken)
    {
        bool recovered;
        lock (_gate)
        {
            recovered = schedule.Notified;
            schedule.Failures = 0;
            schedule.Notified = false;
            schedule.NextDue = schedule.Pending ? _time.GetUtcNow() : _time.GetUtcNow() + interval;
        }

        if (recovered)
        {
            await NotifySafelyAsync(() => _notifier.NotifyRecoveredAsync(settings.Id, cancellationToken)).ConfigureAwait(false);
        }

        return new PollingCycleResult(settings.Id, PollingCycleStatus.Succeeded, "成功");
    }

    private async Task<PollingCycleResult> OnFailureAsync(
        SyncSettings settings, Schedule schedule, TimeSpan interval, string message, CancellationToken cancellationToken)
    {
        int failures;
        bool notify;
        lock (_gate)
        {
            schedule.Failures++;
            failures = schedule.Failures;
            var factor = Math.Pow(2, Math.Min(failures, 20));
            var wait = TimeSpan.FromTicks((long)Math.Min(_options.MaxBackoff.Ticks, interval.Ticks * factor));
            schedule.NextDue = _time.GetUtcNow() + wait;
            notify = failures >= _options.NotifyAfterFailures && !schedule.Notified;
            schedule.Notified |= notify;
        }

        if (notify)
        {
            await NotifySafelyAsync(() => _notifier.NotifyFailureAsync(settings.Id, failures, message, cancellationToken)).ConfigureAwait(false);
        }

        return new PollingCycleResult(settings.Id, PollingCycleStatus.Failed, message);
    }

    private static async Task NotifySafelyAsync(Func<Task> notify)
    {
        try
        {
            await notify().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 通知の失敗で、同期を止めない
            _ = ex;
        }
    }

    private Schedule ScheduleOf(string configId)
    {
        lock (_gate)
        {
            if (!_schedules.TryGetValue(configId, out var schedule))
            {
                schedule = new Schedule();
                _schedules[configId] = schedule;
            }

            return schedule;
        }
    }
}
