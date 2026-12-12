using System.Net.Http;
using Google;
using Google.Apis.Calendar.v3;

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

/// <summary><see cref="CalendarService"/> による <see cref="ICalendarEventsApi"/>。</summary>
public sealed class CalendarEventsApi(CalendarService service) : ICalendarEventsApi
{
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

        try
        {
            var result = await list.ExecuteAsync(cancellationToken).ConfigureAwait(false);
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
