namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Google;

/// <summary>取得の再試行の設定。</summary>
/// <param name="MaxAttempts">1 回の呼び出しの試行回数（最初を含む）。</param>
/// <param name="BaseDelay">最初の待ち時間。以後は倍々で増える。</param>
/// <param name="MaxDelay">待ち時間の上限。</param>
public sealed record RetryOptions(int MaxAttempts = 5, TimeSpan? BaseDelay = null, TimeSpan? MaxDelay = null)
{
    /// <summary>最初の待ち時間（既定 1 秒）。</summary>
    public TimeSpan BaseDelayOrDefault => BaseDelay ?? TimeSpan.FromSeconds(1);

    /// <summary>待ち時間の上限（既定 30 秒）。</summary>
    public TimeSpan MaxDelayOrDefault => MaxDelay ?? TimeSpan.FromSeconds(30);
}

/// <summary>差分取得の結果。</summary>
/// <param name="Events">変更のあった予定。<b>削除は <see cref="GoogleEvent.IsCancelled"/></b>。同じ予定が複数回入っていても、<b>後のものを新しいとして扱う</b>（呼び出し側の規約。順序の保証は実機で確かめる。Issue #16）。</param>
/// <param name="NextSyncToken">次回の差分取得のトークン。<b>変更を反映し終えてから保存する</b>（先に保存すると、失敗したときに取りこぼす）。</param>
/// <param name="IsFullSync">全件の取得だったか（初回、または <c>syncToken</c> の失効のあと）。全件のとき、<see cref="Events"/> に無い予定は消えている可能性がある。</param>
/// <param name="TokenExpired"><c>syncToken</c> が失効（410 Gone）して、全件を取り直したか。</param>
public sealed record ChangeSet(IReadOnlyList<GoogleEvent> Events, string NextSyncToken, bool IsFullSync, bool TokenExpired);

/// <summary>
/// <c>events.list</c> と <c>syncToken</c> で、Google カレンダーの変更を差分だけ取得する。
/// </summary>
/// <remarks>
/// <para>
/// <b>初回（<c>syncToken</c> なし）は全件を取り、最後のページの <c>nextSyncToken</c> を返す。以後はそのトークンで差分だけを取る。</b>
/// 削除は <c>status: cancelled</c> の予定として届く。
/// </para>
/// <para>
/// <b><c>410 Gone</c>（トークンの失効）は、全件を取り直す</b>（<see cref="ChangeSet.TokenExpired"/> が立つ）。
/// 全件の取得の途中で <c>pageToken</c> が 410 になったときも、全件を最初から取り直す（取り直しは 1 回まで。繰り返すなら失敗として返す）。
/// </para>
/// <para>
/// <b>一時的な失敗（429・5xx・通信の失敗・<c>rateLimitExceeded</c>）は、待ちを倍々にして再試行する</b>。
/// 認証・権限・404・400 は再試行しない。
/// </para>
/// <para>
/// ⚠️ <c>timeMin</c> / <c>timeMax</c> などは <c>syncToken</c> と併用できないため、期間の絞り込みは取得後に行う（Issue #14）。
/// <b><c>singleEvents</c> と <c>syncToken</c> の組み合わせで定期の変更がどう届くかは実機未確認</b>（Issue #16）。
/// </para>
/// </remarks>
public sealed class GoogleCalendarChangeReader(
    ICalendarEventsApi api,
    RetryOptions? retry = null,
    Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    /// <summary>1 ページの件数。</summary>
    public const int PageSize = 250;

    private readonly RetryOptions _retry = retry ?? new RetryOptions();
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    /// <summary>変更を取る。</summary>
    /// <param name="calendarId">Google カレンダーの ID。</param>
    /// <param name="syncToken">前回の <c>nextSyncToken</c>。<see langword="null"/> なら全件。</param>
    /// <param name="singleEvents">定期を各回に展開するか（<c>recurrence.mode = expand</c>）。</param>
    /// <param name="cancellationToken">取り消し。</param>
    /// <exception cref="GoogleCallException">再試行しても取れない、または再試行しない種類の失敗。</exception>
    public async Task<ChangeSet> ReadChangesAsync(
        string calendarId, string? syncToken, bool singleEvents, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(calendarId);

        if (!string.IsNullOrEmpty(syncToken))
        {
            try
            {
                return await ReadAsync(calendarId, syncToken, singleEvents, tokenExpired: false, cancellationToken).ConfigureAwait(false);
            }
            catch (GoogleCallException ex) when (ex.Kind == GoogleErrorKind.Gone)
            {
                return await FullSyncAsync(calendarId, singleEvents, tokenExpired: true, cancellationToken).ConfigureAwait(false);
            }
        }

        return await FullSyncAsync(calendarId, singleEvents, tokenExpired: false, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ChangeSet> FullSyncAsync(string calendarId, bool singleEvents, bool tokenExpired, CancellationToken cancellationToken)
    {
        try
        {
            return await ReadAsync(calendarId, null, singleEvents, tokenExpired, cancellationToken).ConfigureAwait(false);
        }
        catch (GoogleCallException ex) when (ex.Kind == GoogleErrorKind.Gone)
        {
            // 全件の取得の途中で pageToken が失効した。最初から 1 回だけ取り直す
            return await ReadAsync(calendarId, null, singleEvents, tokenExpired: true, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<ChangeSet> ReadAsync(
        string calendarId, string? syncToken, bool singleEvents, bool tokenExpired, CancellationToken cancellationToken)
    {
        var events = new List<GoogleEvent>();
        string? pageToken = null;
        while (true)
        {
            var request = new EventsListRequest(calendarId, syncToken, pageToken, singleEvents, PageSize);
            var page = await WithRetryAsync(() => api.ListAsync(request, cancellationToken), cancellationToken).ConfigureAwait(false);
            events.AddRange(page.Events);

            if (page.NextPageToken is not null)
            {
                pageToken = page.NextPageToken;
                continue;
            }

            return page.NextSyncToken is { } next
                ? new ChangeSet(events, next, IsFullSync: syncToken is null, tokenExpired)
                : throw new GoogleCallException(
                    GoogleErrorKind.Permanent, null, null, "最後のページに nextSyncToken がありませんでした（Google の応答が想定と違います）。");
        }
    }

    private async Task<T> WithRetryAsync<T>(Func<Task<T>> call, CancellationToken cancellationToken)
    {
        var attempt = 0;
        while (true)
        {
            attempt++;
            try
            {
                return await call().ConfigureAwait(false);
            }
            catch (GoogleCallException ex) when (ex.IsTransient && attempt < _retry.MaxAttempts)
            {
                var wait = TimeSpan.FromTicks(Math.Min(
                    _retry.MaxDelayOrDefault.Ticks,
                    _retry.BaseDelayOrDefault.Ticks * (1L << Math.Min(attempt - 1, 20))));
                await _delay(wait, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
