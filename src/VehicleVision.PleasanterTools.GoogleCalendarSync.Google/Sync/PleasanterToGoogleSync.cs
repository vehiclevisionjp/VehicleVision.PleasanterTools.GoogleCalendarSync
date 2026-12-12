using VehicleVision.PleasanterTools.DotNetClient;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Pleasanter;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Sync;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Data;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Sync;

/// <summary>1 回の送り出しの結果。</summary>
/// <param name="Created">Google に作った予定の数。</param>
/// <param name="Updated">Google の予定を変えた数。</param>
/// <param name="Deleted">Google の予定を削除した数。</param>
/// <param name="Unchanged">内容が同じで何もしなかった数（Google から反映した内容が戻ってきたものを含む）。</param>
/// <param name="Skipped">対象外で何もしなかった数（開始が空・定期の読み取り専用・削除済みなど）。</param>
/// <param name="Failures">Google が恒久的に拒んだレコード。空でなければ起点を進めていない。</param>
/// <param name="IsFullScan">全件を読んだか（削除の突き合わせをしたか）。</param>
/// <param name="Conflicts">両方で変更されていた予定の数（採用した側は <see cref="ConflictResolver"/>。Google を採用した分は書き込まない）。</param>
public sealed record PleasanterToGoogleResult(
    int Created, int Updated, int Deleted, int Unchanged, int Skipped, IReadOnlyList<SyncFailure> Failures, bool IsFullScan,
    int Conflicts = 0)
{
    /// <summary>何もしなかった結果（向きが Pleasanter → Google でないとき）。</summary>
    public static PleasanterToGoogleResult Empty { get; } = new(0, 0, 0, 0, 0, [], false);

    /// <summary>1 行の説明（状態へ残す）。</summary>
    public string Summary =>
        $"Pleasanter→Google: 作成 {Created}・更新 {Updated}・削除 {Deleted}・変更なし {Unchanged}・対象外 {Skipped}・競合 {Conflicts}・失敗 {Failures.Count}"
        + (IsFullScan ? "（全件）" : "");
}

/// <summary>
/// Pleasanter の変更を Google へ送る（Issue #11）。<b>本サービスが <c>UpdatedTime</c> で差分を取りに行く</b>（Pleasanter 側の設定は不要）。
/// </summary>
/// <remarks>
/// <para>
/// <b>手順</b>: 前回の起点（<c>LastPleasanterUpdated</c>）以降に更新されたレコードを、更新の古い順に読む →
/// レコードごとに、ID 対応表を引いて <c>insert</c> / <c>patch</c> / <c>delete</c> →
/// <b>すべて送り終えてから</b>起点を保存する。起点は<b>以降</b>で読むため、境界のレコードは次回も読むが、ハッシュが同じなら何もしない。
/// </para>
/// <para>
/// <b>ループの防止</b>: <see cref="GoogleToPleasanterSync"/> が書いた内容のハッシュ（<see cref="PleasanterEventValues"/>）と、
/// レコードの列から作ったハッシュが同じなら、自分の書き込みで更新時刻が進んだだけなので何もしない。
/// </para>
/// <para>
/// <b>削除</b>: 論理削除の設定では、レコードの指定の列が指定の値になったら、Google の予定を削除する。
/// <b>物理削除は <c>UpdatedTime</c> の差分では見えない</b>。そのため、起点が無いとき（初回）と、呼び出し側が全件を指定したときは、
/// 全件を読んで、対応表にあるのにレコードが無いものを削除として扱う（読めたレコードが 0 件のときは、権限や接続の不具合を疑って突き合わせない）。
/// 全件の読み取りは、呼び出し側（スケジューラ）が間隔を決めて指定する。
/// </para>
/// <para>
/// <b>失敗の扱い</b>は <see cref="GoogleToPleasanterSync"/> と同じ。Google が恒久的に拒んだレコードは他を続けて結果へ残し、起点を進めない。
/// それ以外の失敗はその場で止めて例外を投げ、状態へ失敗として記録する。
/// </para>
/// <para>
/// <b>競合（Issue #12）</b>: 向きが双方向のとき、Google へ書く前に予定を読み、
/// <b>予定も最後の同期から変わっていれば</b>（内容のハッシュが対応表と違えば）競合として、
/// <see cref="ConflictResolver"/> で採用する側を決める（最終更新が新しい方、同時刻は Google）。
/// Google を採用したときは何も書かない（<see cref="GoogleToPleasanterSync"/> が同じ判定でレコードへ反映する）。
/// <b>削除は編集と競合しても削除を採用する</b>: Google の予定が既に消えていれば書かず（その削除は Google → Pleasanter の差分で届く）、
/// レコードの論理削除・物理削除は、Google の編集があっても予定を削除する。片方向の設定では、読まずに常に上書きする。
/// </para>
/// <para>
/// <b>未対応・既知の限界</b>: 日付のみの終了列の内部値は実機未確認（Issue #13）で、読み戻した値がずれると、変更として送ることがある。
/// Google に作った予定には、非公開の拡張プロパティ <see cref="RecordIdProperty"/> を付ける。
/// 予定を作ってから対応表へ書くまでにプロセスが落ちると、次回に重複して作る（この印で探して直すのは今後の課題）。
/// <b>参加者は扱わない</b>（サービスアカウントは招待を送れない）。
/// </para>
/// </remarks>
public sealed class PleasanterToGoogleSync(
    ICalendarEventsWriter google,
    IPleasanterRecordClient pleasanter,
    EventLinkStore links,
    SyncStateStore states)
{
    /// <summary>Google の予定へ付ける、Pleasanter のレコード ID の印（非公開の拡張プロパティ）。</summary>
    public const string RecordIdProperty = "gcsPleasanterRecordId";

    /// <summary>1 ページの件数。</summary>
    public const int PageSize = 200;

    /// <summary>1 回送り出す。失敗は例外（状態へ失敗として記録したうえで投げ直す）。</summary>
    /// <param name="settings">設定。</param>
    /// <param name="fullScan"><see langword="true"/> なら起点を使わず全件を読み、削除の突き合わせをする。</param>
    /// <param name="cancellationToken">取り消し。</param>
    public async Task<PleasanterToGoogleResult> RunAsync(
        SyncSettings settings, bool fullScan = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Direction == SyncDirection.GoogleToPleasanter)
        {
            return PleasanterToGoogleResult.Empty;
        }

        try
        {
            var result = await RunCoreAsync(settings, fullScan, cancellationToken).ConfigureAwait(false);
            if (result.Failures.Count > 0)
            {
                await states.RecordFailureAsync(
                    settings.Id, $"{result.Summary}。拒まれたレコードがあるため、次回も同じ範囲を読み直します。", CancellationToken.None)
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

    private async Task<PleasanterToGoogleResult> RunCoreAsync(SyncSettings settings, bool requestedFullScan, CancellationToken cancellationToken)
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
        var cursor = requestedFullScan ? null : state?.LastPleasanterUpdated;
        var fullScan = cursor is null;
        var run = new Run(settings, resolution.Timing!, timeZone);

        DateTime? since = cursor is { } c ? PleasanterDateTime.ToWallClock(c, timeZone) : null;
        DateTimeOffset? newest = null;
        var seen = new HashSet<long>();
        var offset = 0;
        while (true)
        {
            var page = await pleasanter.ListUpdatedAsync(settings.SiteId, since, offset, PageSize, cancellationToken).ConfigureAwait(false);
            foreach (var record in page.Records)
            {
                seen.Add(record.Id);
                var updated = PleasanterDateTime.Parse(record.UpdatedTime, timeZone);
                if (updated is { } u && (newest is null || u > newest))
                {
                    newest = u;
                }

                await ApplyAsync(run, record, updated, cancellationToken).ConfigureAwait(false);
            }

            if (!page.HasMore)
            {
                break;
            }

            offset = page.NextOffset;
        }

        if (fullScan && seen.Count > 0)
        {
            await ReconcileAsync(run, seen, cancellationToken).ConfigureAwait(false);
        }

        var result = new PleasanterToGoogleResult(
            run.Created, run.Updated, run.Deleted, run.Unchanged, run.Skipped, run.Failures, fullScan, run.Conflicts);
        if (result.Failures.Count == 0 && newest is { } latest)
        {
            // 送り終えてから保存する（先に保存すると、失敗したときに取りこぼす）
            await states.SavePleasanterCursorAsync(settings.Id, latest, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    private async Task ApplyAsync(Run run, PleasanterRecord record, DateTimeOffset? updated, CancellationToken cancellationToken)
    {
        var calendarId = run.Settings.GoogleCalendarId;
        try
        {
            var link = await links.FindByReferenceIdAsync(run.Settings.Id, record.Id, cancellationToken).ConfigureAwait(false);

            if (IsLogicallyDeleted(run, record))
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

            if (link is { State: EventLinkState.Deleted })
            {
                run.Skipped++;
                return;
            }

            var values = ValuesOf(run, record);
            var timing = ReadTiming(run, values);
            if (timing is null)
            {
                // 開始が空は同期の対象外。読めない日時も、その場で失敗にせず対象外にする（利用者が直せば、次の更新で拾う）
                run.Skipped++;
                return;
            }

            var hash = values.ComputeHash();

            if (link is null)
            {
                var created = await google.InsertAsync(calendarId, DraftOf(run, values, timing, record.Id), cancellationToken).ConfigureAwait(false);
                try
                {
                    await links.CreateAsync(
                        new NewEventLink(run.Settings.Id, created.Id, record.Id, EventLinkOrigin.Pleasanter, null, created.Updated, updated, hash),
                        cancellationToken).ConfigureAwait(false);
                }
                catch (EventLinkConflictException)
                {
                    // 同時に別の実行が作った。作った予定が孤児にならないよう、消してから投げ直す
                    await google.DeleteAsync(calendarId, created.Id, CancellationToken.None).ConfigureAwait(false);
                    throw;
                }

                run.Created++;
                return;
            }

            if (string.Equals(link.ContentHash, hash, StringComparison.Ordinal))
            {
                // Google から反映した内容で更新時刻が進んだだけ、または変更が無い
                run.Unchanged++;
                if (link.PleasanterUpdated != updated)
                {
                    await links.RecordSyncAsync(link.Id, link.GoogleUpdated, updated, hash, cancellationToken).ConfigureAwait(false);
                }

                return;
            }

            if (link.RecurringEventId is not null && run.Settings.Recurrence.WriteBack == RecurrenceWriteBack.None)
            {
                run.Skipped++;
                return;
            }

            if (run.Settings.Direction == SyncDirection.Both)
            {
                // 競合の判定: 予定も最後の同期から変わっているか
                var current = await google.GetAsync(calendarId, link.GoogleEventId, cancellationToken).ConfigureAwait(false);
                if (current is null || current.IsCancelled)
                {
                    // Google 側で既に消えている。削除を採用する（その削除は Google → Pleasanter の差分で届く）
                    run.Skipped++;
                    return;
                }

                if (current.Timing is { } currentTiming)
                {
                    var currentHash = SyncValues.FromEvent(current, currentTiming, run.Settings.Mapping, run.Timing, run.TimeZone).ComputeHash();
                    if (string.Equals(currentHash, hash, StringComparison.Ordinal))
                    {
                        // Google が同じ内容になっている。送るものは無い
                        await links.RecordSyncAsync(link.Id, current.Updated, updated, hash, cancellationToken).ConfigureAwait(false);
                        run.Unchanged++;
                        return;
                    }

                    if (!string.Equals(currentHash, link.ContentHash, StringComparison.Ordinal))
                    {
                        run.Conflicts++;
                        if (ConflictResolver.Resolve(current.Updated, updated) == ConflictWinner.Google)
                        {
                            return;
                        }
                    }
                }
            }

            try
            {
                var patched = await google.PatchAsync(
                    calendarId, link.GoogleEventId, DraftOf(run, values, timing, record.Id), cancellationToken).ConfigureAwait(false);
                await links.RecordSyncAsync(link.Id, patched.Updated, updated, hash, cancellationToken).ConfigureAwait(false);
                run.Updated++;
            }
            catch (GoogleCallException ex) when (ex.Kind is GoogleErrorKind.NotFound or GoogleErrorKind.Gone)
            {
                // Google 側で既に消えている。その削除は Google → Pleasanter の差分で届くので、ここでは何もしない
                run.Skipped++;
            }
        }
        catch (GoogleCallException ex) when (ex.Kind == GoogleErrorKind.Permanent)
        {
            run.Failures.Add(new SyncFailure(record.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), ex.Message));
        }
    }

    private async Task DeleteAsync(Run run, EventLink link, CancellationToken cancellationToken)
    {
        if (link.RecurringEventId is not null && run.Settings.Recurrence.WriteBack == RecurrenceWriteBack.None)
        {
            // 読み取り専用: Google の予定は消さない。対応だけ削除済みにして、以後の Google の変更でレコードを作り直さない
            await links.MarkDeletedAsync(link.Id, cancellationToken).ConfigureAwait(false);
            run.Skipped++;
            return;
        }

        try
        {
            await google.DeleteAsync(run.Settings.GoogleCalendarId, link.GoogleEventId, cancellationToken).ConfigureAwait(false);
        }
        catch (GoogleCallException ex) when (ex.Kind is GoogleErrorKind.NotFound or GoogleErrorKind.Gone)
        {
            // 既に無い。対応表だけ削除済みにする
        }

        await links.MarkDeletedAsync(link.Id, cancellationToken).ConfigureAwait(false);
        run.Deleted++;
    }

    /// <summary>全件を読んだとき、レコードが無い（物理削除された）対応の予定を削除する。</summary>
    private async Task ReconcileAsync(Run run, HashSet<long> seen, CancellationToken cancellationToken)
    {
        var active = await links.ListAsync(run.Settings.Id, includeDeleted: false, cancellationToken).ConfigureAwait(false);
        foreach (var link in active.Where(l => !seen.Contains(l.PleasanterReferenceId)))
        {
            try
            {
                await DeleteAsync(run, link, cancellationToken).ConfigureAwait(false);
            }
            catch (GoogleCallException ex) when (ex.Kind == GoogleErrorKind.Permanent)
            {
                run.Failures.Add(new SyncFailure(link.GoogleEventId, ex.Message));
            }
        }
    }

    private static bool IsLogicallyDeleted(Run run, PleasanterRecord record) =>
        run.Settings.Delete == DeleteMode.Logical
        && run.Settings.LogicalDelete is { } logical
        && string.Equals(record.Get(logical.Column), logical.Value, StringComparison.Ordinal);

    private static PleasanterEventValues ValuesOf(Run run, PleasanterRecord record) =>
        SyncValues.FromRecord(record, run.Settings.Mapping);

    private static EventTiming? ReadTiming(Run run, PleasanterEventValues values)
    {
        try
        {
            return EventTimingConverter.FromPleasanter(values.Start, values.End, run.Timing.AllDay, run.TimeZone);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static GoogleEventDraft DraftOf(Run run, PleasanterEventValues values, EventTiming timing, long recordId) =>
        new(
            values.Title ?? "",
            values.Description,
            values.Location,
            timing,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [RecordIdProperty] = recordId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            });

    /// <summary>1 回の実行の間だけ持つ値と数え上げ。</summary>
    private sealed class Run(SyncSettings settings, ResolvedTiming timing, TimeZoneInfo timeZone)
    {
        public SyncSettings Settings { get; } = settings;
        public ResolvedTiming Timing { get; } = timing;
        public TimeZoneInfo TimeZone { get; } = timeZone;
        public int Created { get; set; }
        public int Updated { get; set; }
        public int Deleted { get; set; }
        public int Unchanged { get; set; }
        public int Skipped { get; set; }
        public int Conflicts { get; set; }
        public List<SyncFailure> Failures { get; } = [];
    }
}
