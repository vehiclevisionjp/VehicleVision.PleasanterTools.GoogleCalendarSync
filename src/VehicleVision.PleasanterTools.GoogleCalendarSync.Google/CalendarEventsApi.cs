using System.Net.Http;
using Google;
using Google.Apis.Calendar.v3;
using Google.Apis.Calendar.v3.Data;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Pleasanter;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Google;

/// <summary>予定の一覧の 1 回の取得の条件。</summary>
/// <param name="CalendarId">Google カレンダーの ID。</param>
/// <param name="SyncToken">差分取得の <c>syncToken</c>。<see langword="null"/> なら全件。</param>
/// <param name="PageToken">続きのページ。</param>
/// <param name="SingleEvents"><see langword="true"/> なら定期を各回に展開する（<c>expand</c>）。</param>
/// <param name="MaxResults">1 ページの件数。</param>
public sealed record EventsListRequest(string CalendarId, string? SyncToken, string? PageToken, bool SingleEvents, int MaxResults);

/// <summary>予定の一覧の 1 ページ。</summary>
/// <param name="Events">予定（削除された予定を含む）。</param>
/// <param name="NextPageToken">続きがあれば、そのトークン。</param>
/// <param name="NextSyncToken">最後のページにだけ付く、次回の差分取得のトークン。</param>
public sealed record EventsPage(IReadOnlyList<GoogleEvent> Events, string? NextPageToken, string? NextSyncToken);

/// <summary>Google Calendar API の <c>events.list</c>。テストでは差し替える。<b>失敗は <see cref="GoogleCallException"/></b>。</summary>
public interface ICalendarEventsApi
{
    /// <summary>1 ページを取る。</summary>
    Task<EventsPage> ListAsync(EventsListRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Google へ書く予定の内容。<b>参加者は持たない</b>（サービスアカウントは招待を送れない）。</summary>
/// <param name="Summary">タイトル。</param>
/// <param name="Description">説明。<see langword="null"/> なら触らない（空にするときは空の文字列）。</param>
/// <param name="Location">場所。<see langword="null"/> なら触らない。</param>
/// <param name="Timing">時間（終日か時間指定）。</param>
/// <param name="PrivateProperties">非公開の拡張プロパティ（本アプリの印）。<see langword="null"/> なら触らない。</param>
public sealed record GoogleEventDraft(
    string Summary, string? Description, string? Location, EventTiming Timing,
    IReadOnlyDictionary<string, string>? PrivateProperties = null);

/// <summary>Google Calendar API の <c>events.get</c> / <c>insert</c> / <c>patch</c> / <c>delete</c>。<b>失敗は <see cref="GoogleCallException"/></b>。</summary>
/// <remarks>通知（<c>sendUpdates</c>）は常に送らない。</remarks>
public interface ICalendarEventsWriter
{
    /// <summary>
    /// 予定を 1 件取る（競合の判定で、今の内容を見るため）。<b>無い・削除済みで取れなければ <see langword="null"/></b>。
    /// 削除済みの予定が <c>status: cancelled</c> で返ったときは、そのまま返す（<see cref="GoogleEvent.IsCancelled"/>）。
    /// </summary>
    Task<GoogleEvent?> GetAsync(string calendarId, string eventId, CancellationToken cancellationToken = default);

    /// <summary>予定を作る。Google が付けた ID と更新時刻を含む予定を返す。</summary>
    Task<GoogleEvent> InsertAsync(string calendarId, GoogleEventDraft draft, CancellationToken cancellationToken = default);

    /// <summary>
    /// 予定の指定の項目だけを変える（定期の各回の ID を指せば、その回だけの変更になる）。
    /// <b>参加者・リマインダーなど、本アプリが持たない項目は変えない。</b>
    /// </summary>
    Task<GoogleEvent> PatchAsync(string calendarId, string eventId, GoogleEventDraft draft, CancellationToken cancellationToken = default);

    /// <summary>予定を削除する。既に無ければ <see cref="GoogleErrorKind.NotFound"/> か <see cref="GoogleErrorKind.Gone"/>。</summary>
    Task DeleteAsync(string calendarId, string eventId, CancellationToken cancellationToken = default);
}

/// <summary>通知のチャンネルを作った結果。</summary>
/// <param name="ResourceId">Google が返したリソースの ID（チャンネルを止めるときに要る）。</param>
/// <param name="ExpiresAt">失効の時刻（UTC）。</param>
public sealed record WatchRegistration(string ResourceId, DateTimeOffset ExpiresAt);

/// <summary>Google Calendar API の <c>events.watch</c> / <c>channels.stop</c>。<b>失敗は <see cref="GoogleCallException"/></b>。</summary>
public interface ICalendarWatchApi
{
    /// <summary>予定の変更の通知を受けるチャンネルを作る。</summary>
    /// <param name="calendarId">Google カレンダーの ID。</param>
    /// <param name="channelId">チャンネルの ID（こちらで決める一意の値）。通知の <c>X-Goog-Channel-ID</c> で戻る。</param>
    /// <param name="address">通知の宛先（HTTPS の URL）。</param>
    /// <param name="token">通知の検証用のトークン。通知の <c>X-Goog-Channel-Token</c> で戻る。</param>
    /// <param name="cancellationToken">取り消し。</param>
    Task<WatchRegistration> WatchAsync(
        string calendarId, string channelId, string address, string token, CancellationToken cancellationToken = default);

    /// <summary>チャンネルを止める。既に無ければ <see cref="GoogleErrorKind.NotFound"/> か <see cref="GoogleErrorKind.Gone"/>。</summary>
    Task StopAsync(string channelId, string resourceId, CancellationToken cancellationToken = default);
}

/// <summary><see cref="CalendarService"/> による <see cref="ICalendarEventsApi"/> と <see cref="ICalendarEventsWriter"/>、<see cref="ICalendarWatchApi"/>。</summary>
public sealed class CalendarEventsApi(CalendarService service) : ICalendarEventsApi, ICalendarEventsWriter, ICalendarWatchApi
{
    /// <inheritdoc />
    public async Task<WatchRegistration> WatchAsync(
        string calendarId, string channelId, string address, string token, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(calendarId);
        ArgumentException.ThrowIfNullOrWhiteSpace(channelId);
        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        ArgumentException.ThrowIfNullOrEmpty(token);

        var request = service.Events.Watch(
            new Channel { Id = channelId, Type = "web_hook", Address = address, Token = token }, calendarId);
        var channel = await CallAsync(() => request.ExecuteAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(channel.ResourceId) || channel.Expiration is not { } expiration)
        {
            throw new GoogleCallException(GoogleErrorKind.Permanent, null, null, "Google の応答にリソース ID か失効の時刻がありません。");
        }

        return new WatchRegistration(channel.ResourceId, DateTimeOffset.FromUnixTimeMilliseconds(expiration));
    }

    /// <inheritdoc />
    public async Task StopAsync(string channelId, string resourceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channelId);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceId);

        var request = service.Channels.Stop(new Channel { Id = channelId, ResourceId = resourceId });
        await CallAsync(async () =>
        {
            await request.ExecuteAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<EventsPage> ListAsync(EventsListRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var list = service.Events.List(request.CalendarId);
        list.MaxResults = request.MaxResults;
        list.SingleEvents = request.SingleEvents;
        list.PageToken = request.PageToken;
        list.SyncToken = request.SyncToken;
        // 差分取得では、削除（status: cancelled）は常に届く。全件の取得でも削除を含めない（取り込む対象は今ある予定）

        var result = await CallAsync(() => list.ExecuteAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        var events = new List<GoogleEvent>();
        foreach (var item in result.Items ?? [])
        {
            if (GoogleEvent.From(item) is { } mapped)
            {
                events.Add(mapped);
            }
        }

        return new EventsPage(events, Empty(result.NextPageToken), Empty(result.NextSyncToken));
    }

    /// <inheritdoc />
    public async Task<GoogleEvent?> GetAsync(string calendarId, string eventId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(calendarId);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);

        var get = service.Events.Get(calendarId, eventId);
        try
        {
            return GoogleEvent.From(await CallAsync(() => get.ExecuteAsync(cancellationToken), cancellationToken).ConfigureAwait(false));
        }
        catch (GoogleCallException ex) when (ex.Kind is GoogleErrorKind.NotFound or GoogleErrorKind.Gone)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<GoogleEvent> InsertAsync(string calendarId, GoogleEventDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(calendarId);
        ArgumentNullException.ThrowIfNull(draft);

        var insert = service.Events.Insert(ToBody(draft), calendarId);
        insert.SendUpdates = EventsResource.InsertRequest.SendUpdatesEnum.None;
        var created = await CallAsync(() => insert.ExecuteAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        return Mapped(created);
    }

    /// <inheritdoc />
    /// <remarks>
    /// 終日 ⇄ 時間指定が変わるときは、<c>patch</c> では片方の項目（<c>date</c> / <c>dateTime</c>）を消せないため、
    /// 現在の予定を取ってから、その予定の全体を書き換える（<c>update</c>）。取った予定をそのまま使うので、参加者などは残る。
    /// 変わらないときは <c>patch</c> で指定の項目だけを送る。<b>実際の Google では未確認</b>（Issue #21）。
    /// </remarks>
    public async Task<GoogleEvent> PatchAsync(
        string calendarId, string eventId, GoogleEventDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(calendarId);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);
        ArgumentNullException.ThrowIfNull(draft);

        var get = service.Events.Get(calendarId, eventId);
        var existing = await CallAsync(() => get.ExecuteAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        var body = ToBody(draft);

        if (IsAllDay(existing) == (draft.Timing is AllDayTiming))
        {
            var patch = service.Events.Patch(body, calendarId, eventId);
            patch.SendUpdates = EventsResource.PatchRequest.SendUpdatesEnum.None;
            return Mapped(await CallAsync(() => patch.ExecuteAsync(cancellationToken), cancellationToken).ConfigureAwait(false));
        }

        existing.Summary = body.Summary;
        existing.Start = body.Start;
        existing.End = body.End;
        if (body.Description is not null)
        {
            existing.Description = body.Description;
        }

        if (body.Location is not null)
        {
            existing.Location = body.Location;
        }

        var update = service.Events.Update(existing, calendarId, eventId);
        update.SendUpdates = EventsResource.UpdateRequest.SendUpdatesEnum.None;
        return Mapped(await CallAsync(() => update.ExecuteAsync(cancellationToken), cancellationToken).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public async Task DeleteAsync(string calendarId, string eventId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(calendarId);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);

        var delete = service.Events.Delete(calendarId, eventId);
        delete.SendUpdates = EventsResource.DeleteRequest.SendUpdatesEnum.None;
        await CallAsync(() => delete.ExecuteAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private static bool IsAllDay(Event source) => !string.IsNullOrEmpty(source.Start?.Date);

    private static GoogleEvent Mapped(Event source) =>
        GoogleEvent.From(source)
        ?? throw new GoogleCallException(GoogleErrorKind.Permanent, null, null, "Google の応答に予定の ID がありません。");

    private static Event ToBody(GoogleEventDraft draft)
    {
        var body = new Event { Summary = draft.Summary, Description = draft.Description, Location = draft.Location };
        switch (draft.Timing)
        {
            case AllDayTiming allDay:
                body.Start = new EventDateTime { Date = allDay.Start.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) };
                body.End = new EventDateTime { Date = allDay.EndExclusive.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) };
                break;
            case TimedTiming timed:
                body.Start = new EventDateTime { DateTimeDateTimeOffset = timed.Start };
                body.End = new EventDateTime { DateTimeDateTimeOffset = timed.End };
                break;
            default:
                throw new ArgumentException("未知の予定の時間です。", nameof(draft));
        }

        if (draft.PrivateProperties is { Count: > 0 } properties)
        {
            body.ExtendedProperties = new Event.ExtendedPropertiesData
            {
                Private__ = new Dictionary<string, string>(properties, StringComparer.Ordinal),
            };
        }

        return body;
    }

    /// <summary>Google.Apis の呼び出しを、失敗の分類（<see cref="GoogleCallException"/>）へそろえる。</summary>
    private static async Task<T> CallAsync<T>(Func<Task<T>> call, CancellationToken cancellationToken)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (GoogleApiException ex)
        {
            throw GoogleCallException.From(ex);
        }
        catch (HttpRequestException ex)
        {
            throw new GoogleCallException(GoogleErrorKind.Transient, null, null, $"Google へ接続できませんでした（{ex.GetType().Name}）。", ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // タイムアウト（呼び出し側の取り消しではない）
            throw new GoogleCallException(GoogleErrorKind.Transient, null, null, "Google への接続がタイムアウトしました。", ex);
        }
    }

    private static string? Empty(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
