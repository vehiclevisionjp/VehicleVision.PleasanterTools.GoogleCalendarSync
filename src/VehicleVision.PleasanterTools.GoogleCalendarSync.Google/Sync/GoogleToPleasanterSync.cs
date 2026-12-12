using System.Text.Json.Nodes;
using VehicleVision.PleasanterTools.DotNetClient;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Pleasanter;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Sync;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Data;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Sync;

/// <summary>1 回の反映の結果。</summary>
/// <param name="Created">作ったレコード数。</param>
/// <param name="Updated">更新したレコード数。</param>
/// <param name="Deleted">削除（物理・論理）したレコード数。</param>
/// <param name="Unchanged">内容が同じで何もしなかった数（自分の反映が戻ってきたものを含む）。</param>
/// <param name="Skipped">対象外で何もしなかった数（定期の無視・期間外・時間が読めない・削除済みなど）。</param>
/// <param name="Failures">Pleasanter が恒久的に拒んだ予定（再試行しても同じ）。空でなければ <c>syncToken</c> を進めていない。</param>
/// <param name="IsFullSync">全件の取得だったか。</param>
/// <param name="TokenExpired"><c>syncToken</c> が失効して取り直したか。</param>
/// <param name="Conflicts">両方で変更されていた予定の数（採用した側は <see cref="ConflictResolver"/>。Pleasanter を採用した分は書き込まない）。</param>
public sealed record GoogleToPleasanterResult(
    int Created, int Updated, int Deleted, int Unchanged, int Skipped,
    IReadOnlyList<SyncFailure> Failures, bool IsFullSync, bool TokenExpired, int Conflicts = 0)
{
    /// <summary>何も取らなかった結果（向きが Google → Pleasanter でないとき）。</summary>
    public static GoogleToPleasanterResult Empty { get; } = new(0, 0, 0, 0, 0, [], false, false);

    /// <summary>1 行の説明（状態へ残す）。</summary>
    public string Summary =>
        $"作成 {Created}・更新 {Updated}・削除 {Deleted}・変更なし {Unchanged}・対象外 {Skipped}・競合 {Conflicts}・失敗 {Failures.Count}"
        + (IsFullSync ? "（全件取得）" : "");
}

/// <summary>Pleasanter が拒んだ予定 1 件。<b>メッセージに予定の内容や API キーは入らない。</b></summary>
/// <param name="GoogleEventId">Google のイベント ID。</param>
/// <param name="Message">理由。</param>
public sealed record SyncFailure(string GoogleEventId, string Message);

/// <summary>
/// Google の変更を Pleasanter のレコードへ反映する（作成・更新・削除。Issue #10）。
/// </summary>
/// <remarks>
/// <para>
/// <b>手順</b>: <c>GetSite</c> で開始・終了の書式を決める → <c>syncToken</c> で差分を取る（無ければ全件） →
/// 予定ごとに、ID 対応表（<see cref="EventLinkStore"/>）を引いて作成・更新・削除 →
/// <b>すべて反映し終えてから</b> <c>syncToken</c> を保存する。途中で止まれば、次回は同じ差分をもう一度受け取るが、
/// 内容のハッシュが同じ予定は何もしないので、重複して作らない。
/// </para>
/// <para>
/// <b>ループの防止</b>: 反映した内容のハッシュ（<see cref="PleasanterEventValues"/>）を対応表へ残す。
/// 本ツールが Pleasanter から Google へ書いた予定が戻ってきても、ハッシュが同じなら何もしない。
/// Pleasanter 側の変更の検知（Issue #11）も、同じハッシュで自分の書き込みを見分ける。
/// </para>
/// <para>
/// <b>失敗の扱い</b>: Pleasanter が恒久的に拒んだ予定（<see cref="PleasanterErrorKind.Permanent"/>）は、他の予定を続けて、
/// 結果の <see cref="GoogleToPleasanterResult.Failures"/> へ残す。1 件でもあれば <c>syncToken</c> を<b>進めない</b>
/// （進めると、その予定を二度と受け取れない）。一時的な失敗・認証の失敗・不明な失敗は、その場で止めて例外を投げる。
/// どちらも状態（<c>SyncStates</c>）へ失敗として記録する。
/// </para>
/// <para>
/// <b>競合（Issue #12）</b>: 向きが双方向のとき、Google の変更を書く前にレコードを読み、
/// <b>レコードも最後の同期から変わっていれば</b>（内容のハッシュが対応表と違えば）競合として、
/// <see cref="ConflictResolver"/> で採用する側を決める（最終更新が新しい方、同時刻は Google）。
/// Pleasanter を採用したときは何も書かず、対応表も変えない（<see cref="PleasanterToGoogleSync"/> が同じ判定で Google へ送る）。
/// <b>削除は編集と競合しても削除を採用する</b>（<c>cancelled</c> の予定は更新時刻を持たないことがあり、物理削除は時刻が残らないため）。
/// レコードが既に無ければ（物理削除）更新せず対象外にする。片方向の設定では、読まずに常に上書きする。
/// </para>
/// <para>
/// <b>未対応・既知の限界</b>: <c>PleasanterUpdated</c> は、作成・更新の応答に更新時刻が無いため保存しない（Issue #11 で、次に読んだ値で埋める）。
/// レコードを作ってから対応表へ書くまでの間にプロセスが落ちると、次回に重複して作る（レコードに Google の ID を持つ列が無いため）。
/// </para>
/// </remarks>
public sealed class GoogleToPleasanterSync(
    GoogleCalendarChangeReader reader,
    IPleasanterRecordClient pleasanter,
    EventLinkStore links,
    SyncStateStore states,
    TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>1 回反映する。失敗は例外（状態へ失敗として記録したうえで投げ直す）。</summary>
    public Task<GoogleToPleasanterResult> RunAsync(SyncSettings settings, CancellationToken cancellationToken = default) =>
        RunAsync(settings, forceFullSync: false, cancellationToken);

    /// <summary>
    /// 期間を先へ進める（Issue #14）。<b>保存した <c>syncToken</c> を使わず、全件を取り直す。</b>
    /// 差分では、日が進んで期間に入った定期の回は届かないため、定期ジョブ（日に 1 回など）から呼ぶ。
    /// 既に取り込んだ回は内容が同じなので書き込まず、期間に新しく入った回だけが作られる。
    /// </summary>
    public Task<GoogleToPleasanterResult> AdvanceWindowAsync(SyncSettings settings, CancellationToken cancellationToken = default) =>
        RunAsync(settings, forceFullSync: true, cancellationToken);

    private async Task<GoogleToPleasanterResult> RunAsync(SyncSettings settings, bool forceFullSync, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Direction == SyncDirection.PleasanterToGoogle)
        {
            return GoogleToPleasanterResult.Empty;
        }

        try
        {
            var result = await RunCoreAsync(settings, forceFullSync, cancellationToken).ConfigureAwait(false);
            if (result.Failures.Count > 0)
            {
                await states.RecordFailureAsync(
                    settings.Id, $"{result.Summary}。拒まれた予定があるため、次回も同じ差分を取り直します。", CancellationToken.None)
                    .ConfigureAwait(false);
            }
            else
            {
                await states.RecordSuccessAsync(settings.Id, result.Summary, CancellationToken.None).ConfigureAwait(false);
            }

            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await states.RecordFailureAsync(settings.Id, ex.Message, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<GoogleToPleasanterResult> RunCoreAsync(SyncSettings settings, bool forceFullSync, CancellationToken cancellationToken)
    {
        var site = await pleasanter.GetSiteAsync(settings.SiteId, cancellationToken).ConfigureAwait(false);
        var resolution = SiteTimingResolver.Resolve(settings, site);
        if (!resolution.IsValid)
        {
            throw new InvalidOperationException(
                "設定とサイトが合いません: " + string.Join(" / ", resolution.Errors.Select(e => $"{e.Path}: {e.Message}")));
        }

        if (!PleasanterDateTime.TryFindTimeZone(settings.ApiKeyUserTimeZoneId, out var timeZone))
        {
            throw new InvalidOperationException("apiKeyUserTimeZoneId のタイムゾーンを解決できません。");
        }

        var state = await states.GetAsync(settings.Id, cancellationToken).ConfigureAwait(false);
        var changes = await reader.ReadChangesAsync(
            settings.GoogleCalendarId, forceFullSync ? null : state?.GoogleSyncToken,
            singleEvents: settings.Recurrence.Mode == RecurrenceMode.Expand, cancellationToken).ConfigureAwait(false);

        var run = new Run(settings, resolution.Timing!, timeZone, _time.GetUtcNow());

        // 同じ予定が複数回入っていたら、後のものだけを使う（Issue #16）
        foreach (var ev in changes.Events.Reverse().DistinctBy(e => e.Id).Reverse())
        {
            await ApplyAsync(run, ev, cancellationToken).ConfigureAwait(false);
        }

        if (changes.IsFullSync)
        {
            await ReconcileAsync(run, changes.Events.Select(e => e.Id).ToHashSet(StringComparer.Ordinal), cancellationToken)
                .ConfigureAwait(false);
        }

        var result = run.ToResult(changes);
        if (result.Failures.Count == 0)
        {
            // 反映し終えてから保存する（先に保存すると、失敗したときに取りこぼす）
            await states.SaveGoogleSyncTokenAsync(settings.Id, changes.NextSyncToken, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    private async Task ApplyAsync(Run run, GoogleEvent ev, CancellationToken cancellationToken)
    {
        try
        {
            var link = await links.FindByGoogleEventIdAsync(run.Settings.Id, ev.Id, cancellationToken).ConfigureAwait(false);

            if (ev.IsCancelled)
            {
                if (link is { State: EventLinkState.Active })
                {
                    await DeleteAsync(run, link, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    run.Skipped++;
                }

                return;
            }

            if (run.Settings.Recurrence.Mode == RecurrenceMode.Ignore && (ev.HasRecurrence || ev.RecurringEventId is not null))
            {
                run.Skipped++;
                return;
            }

            if (ev.Timing is not { } timing || IsOutsideWindow(run, ev, timing))
            {
                run.Skipped++;
                return;
            }

            var values = ToValues(run, timing, ev);
            var hash = values.ComputeHash();

            if (link is null)
            {
                await CreateAsync(run, ev, values, hash, cancellationToken).ConfigureAwait(false);
            }
            else if (link.State == EventLinkState.Deleted)
            {
                // 削除済みの対応を、Google で戻した（同じ ID で confirmed に戻る）場合。レコードを復活させる列の指定は無いため触らない
                run.Skipped++;
            }
            else if (string.Equals(link.ContentHash, hash, StringComparison.Ordinal))
            {
                // 自分が反映した内容が戻ってきた、または変更が無い
                run.Unchanged++;
                if (link.GoogleUpdated != ev.Updated)
                {
                    await links.RecordSyncAsync(link.Id, ev.Updated, link.PleasanterUpdated, hash, cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                // 書き戻しが none の定期の回は読み取り専用で、Google を正とする（競合の判定をせず上書きする）
                var readOnly = link.RecurringEventId is not null && run.Settings.Recurrence.WriteBack == RecurrenceWriteBack.None;
                if (run.Settings.Direction == SyncDirection.Both && !readOnly)
                {
                    // 競合の判定: レコードも最後の同期から変わっているか
                    var record = await pleasanter.GetAsync(link.PleasanterReferenceId, cancellationToken).ConfigureAwait(false);
                    if (record is null)
                    {
                        // 物理削除されている。削除を採用する（Google の予定は、全件の読み取りで削除される）
                        run.Skipped++;
                        return;
                    }

                    var current = SyncValues.FromRecord(record, run.Settings.Mapping).ComputeHash();
                    if (string.Equals(current, hash, StringComparison.Ordinal))
                    {
                        // 利用者が同じ内容にしていた。書くものは無い
                        await links.RecordSyncAsync(link.Id, ev.Updated, link.PleasanterUpdated, hash, cancellationToken).ConfigureAwait(false);
                        run.Unchanged++;
                        return;
                    }

                    if (!string.Equals(current, link.ContentHash, StringComparison.Ordinal))
                    {
                        run.Conflicts++;
                        var winner = ConflictResolver.Resolve(ev.Updated, PleasanterDateTime.Parse(record.UpdatedTime, run.TimeZone));
                        if (winner == ConflictWinner.Pleasanter)
                        {
                            return;
                        }
                    }
                }

                try
                {
                    await pleasanter.UpdateAsync(link.PleasanterReferenceId, Columns(run, ev, values), cancellationToken).ConfigureAwait(false);
                }
                catch (PleasanterCallException ex) when (ex.StatusCode == 404)
                {
                    // レコードが既に無い（物理削除）。削除を採用する（Google の予定は、全件の読み取りで削除される）
                    run.Skipped++;
                    return;
                }

                await links.RecordSyncAsync(link.Id, ev.Updated, link.PleasanterUpdated, hash, cancellationToken).ConfigureAwait(false);
                run.Updated++;
            }
        }
        catch (PleasanterCallException ex) when (ex.Kind == PleasanterErrorKind.Permanent)
        {
            run.Failures.Add(new SyncFailure(ev.Id, ex.Message));
        }
    }

    private async Task CreateAsync(Run run, GoogleEvent ev, PleasanterEventValues values, string hash, CancellationToken cancellationToken)
    {
        var recordId = await pleasanter.CreateAsync(run.Settings.SiteId, Columns(run, ev, values), cancellationToken).ConfigureAwait(false);
        try
        {
            await links.CreateAsync(
                new NewEventLink(
                    run.Settings.Id, ev.Id, recordId, EventLinkOrigin.Google, ev.RecurringEventId, ev.Updated, null, hash),
                cancellationToken).ConfigureAwait(false);
        }
        catch (EventLinkConflictException)
        {
            // 同時に別の実行が作った。作ったレコードが孤児にならないよう、消してから投げ直す
            await pleasanter.DeleteAsync(recordId, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        run.Created++;
    }

    private async Task DeleteAsync(Run run, EventLink link, CancellationToken cancellationToken)
    {
        if (run.Settings.Delete == DeleteMode.Physical)
        {
            try
            {
                await pleasanter.DeleteAsync(link.PleasanterReferenceId, cancellationToken).ConfigureAwait(false);
            }
            catch (PleasanterCallException ex) when (ex.StatusCode == 404)
            {
                // 既に無い。対応表だけ削除済みにする
            }
        }
        else
        {
            var logical = run.Settings.LogicalDelete
                ?? throw new InvalidOperationException("論理削除の列と値（logicalDelete）が設定にありません。");
            try
            {
                await pleasanter.UpdateAsync(
                    link.PleasanterReferenceId,
                    new Dictionary<string, JsonNode?> { [logical.Column] = JsonValue.Create(logical.Value) },
                    cancellationToken).ConfigureAwait(false);
            }
            catch (PleasanterCallException ex) when (ex.StatusCode == 404)
            {
                // 既に無い。対応表だけ削除済みにする
            }
        }

        await links.MarkDeletedAsync(link.Id, cancellationToken).ConfigureAwait(false);
        run.Deleted++;
    }

    /// <summary>
    /// 全件の取得では、Google に無い予定は消えている（<c>410</c> の間の削除は <c>cancelled</c> で届かない）。
    /// <b>定期の各回は対象にしない</b>: 無期限の繰り返しを <c>singleEvents</c> で全件取ったとき、
    /// どこまでの回が返るか未確認（Issue #16）で、返らない回を消してしまうおそれがあるため。
    /// </summary>
    private async Task ReconcileAsync(Run run, HashSet<string> seen, CancellationToken cancellationToken)
    {
        var active = await links.ListAsync(run.Settings.Id, includeDeleted: false, cancellationToken).ConfigureAwait(false);
        foreach (var link in active.Where(l => l.RecurringEventId is null && !seen.Contains(l.GoogleEventId)))
        {
            try
            {
                await DeleteAsync(run, link, cancellationToken).ConfigureAwait(false);
            }
            catch (PleasanterCallException ex) when (ex.Kind == PleasanterErrorKind.Permanent)
            {
                run.Failures.Add(new SyncFailure(link.GoogleEventId, ex.Message));
            }
        }
    }

    /// <summary>定期の各回が、取り込む期間（今日から過去・未来の日数）の外か。単発の予定は期間で絞らない。</summary>
    private static bool IsOutsideWindow(Run run, GoogleEvent ev, EventTiming timing)
    {
        if (ev.RecurringEventId is null)
        {
            return false;
        }

        var (start, end) = timing switch
        {
            AllDayTiming d => (
                new DateTimeOffset(d.Start.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
                new DateTimeOffset(d.EndExclusive.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)),
            TimedTiming t => (t.Start, t.End),
            _ => (DateTimeOffset.MinValue, DateTimeOffset.MaxValue),
        };
        var recurrence = run.Settings.Recurrence;
        return end < run.Now.AddDays(-recurrence.WindowPastDays) || start > run.Now.AddDays(recurrence.WindowFutureDays);
    }

    private static PleasanterEventValues ToValues(Run run, EventTiming timing, GoogleEvent ev) =>
        SyncValues.FromEvent(ev, timing, run.Settings.Mapping, run.Timing, run.TimeZone);

    private static Dictionary<string, JsonNode?> Columns(Run run, GoogleEvent ev, PleasanterEventValues values)
    {
        var mapping = run.Settings.Mapping;
        var columns = new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
        {
            [mapping.Title] = JsonValue.Create(values.Title ?? ""),
            [mapping.From] = JsonValue.Create(values.Start),
            [mapping.To] = JsonValue.Create(values.End),
        };
        if (mapping.Description is not null)
        {
            columns[mapping.Description] = JsonValue.Create(values.Description ?? "");
        }

        if (mapping.Location is not null)
        {
            columns[mapping.Location] = JsonValue.Create(values.Location ?? "");
        }

        if (mapping.RecurringEventId is not null && ev.RecurringEventId is not null)
        {
            columns[mapping.RecurringEventId] = JsonValue.Create(ev.RecurringEventId);
        }

        return columns;
    }

    /// <summary>1 回の実行の間だけ持つ値と数え上げ。</summary>
    private sealed class Run(SyncSettings settings, ResolvedTiming timing, TimeZoneInfo timeZone, DateTimeOffset now)
    {
        public SyncSettings Settings { get; } = settings;
        public ResolvedTiming Timing { get; } = timing;
        public TimeZoneInfo TimeZone { get; } = timeZone;
        public DateTimeOffset Now { get; } = now;
        public int Created { get; set; }
        public int Updated { get; set; }
        public int Deleted { get; set; }
        public int Unchanged { get; set; }
        public int Skipped { get; set; }
        public int Conflicts { get; set; }
        public List<SyncFailure> Failures { get; } = [];

        public GoogleToPleasanterResult ToResult(ChangeSet changes) =>
            new(Created, Updated, Deleted, Unchanged, Skipped, Failures, changes.IsFullSync, changes.TokenExpired, Conflicts);
    }
}
