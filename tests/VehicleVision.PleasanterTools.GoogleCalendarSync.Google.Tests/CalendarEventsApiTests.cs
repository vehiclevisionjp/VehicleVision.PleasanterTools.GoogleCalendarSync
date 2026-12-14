using System.Net;
using System.Text;
using Google.Apis.Calendar.v3;
using Google.Apis.Http;
using Google.Apis.Services;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Pleasanter;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Google;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Tests;

/// <summary>実際の Google.Apis の通信の層（URL・エラー応答の解釈・JSON の読み取り）を、通信だけ差し替えて確かめる。</summary>
public sealed class CalendarEventsApiTests
{
    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Uris { get; } = [];

        /// <summary>送った要求（メソッド・URL・本文）。</summary>
        public List<(string Method, Uri Uri, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uris.Add(request.RequestUri!);
            var body = request.Content is null ? "" : await ReadBodyAsync(request.Content, cancellationToken);
            Requests.Add((request.Method.Method, request.RequestUri!, body));
            return respond(request);
        }
    }

    /// <summary>Google.Apis は要求の本文を gzip で送るので、展開して読む。</summary>
    private static async Task<string> ReadBodyAsync(HttpContent content, CancellationToken cancellationToken)
    {
        var bytes = await content.ReadAsByteArrayAsync(cancellationToken);
        if (bytes.Length > 2 && bytes[0] == 0x1f && bytes[1] == 0x8b)
        {
            await using var gzip = new System.IO.Compression.GZipStream(new MemoryStream(bytes), System.IO.Compression.CompressionMode.Decompress);
            using var reader = new StreamReader(gzip, Encoding.UTF8);
            return await reader.ReadToEndAsync(cancellationToken);
        }

        return Encoding.UTF8.GetString(bytes);
    }

    private sealed class FakeFactory(HttpMessageHandler handler) : HttpClientFactory
    {
        protected override HttpMessageHandler CreateHandler(CreateHttpClientArgs args) => handler;
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static (CalendarEventsApi Api, FakeHandler Handler) Create(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var handler = new FakeHandler(respond);
        var service = new CalendarService(new BaseClientService.Initializer
        {
            HttpClientFactory = new FakeFactory(handler),
            ApplicationName = "test",
            DefaultExponentialBackOffPolicy = ExponentialBackOffPolicy.None,
        });
        return (new CalendarEventsApi(service), handler);
    }

    private static string Error(int code, string? reason) =>
        "{\"error\":{\"code\":" + code + ",\"message\":\"Secret request details\",\"errors\":[{\"reason\":\"" + reason + "\",\"domain\":\"global\"}]}}";

    [Fact]
    public async Task 一覧のURLにはsyncToken_singleEvents_maxResults_pageTokenが載る()
    {
        var (api, handler) = Create(_ => Json("""{"items":[],"nextSyncToken":"N"}"""));

        await api.ListAsync(new EventsListRequest("team@group.calendar.google.com", "SYNC", "PAGE", true, 100));

        var uri = Assert.Single(handler.Uris);
        Assert.Contains("/calendars/team@group.calendar.google.com/events", Uri.UnescapeDataString(uri.AbsolutePath), StringComparison.Ordinal);
        var query = uri.Query;
        Assert.Contains("syncToken=SYNC", query, StringComparison.Ordinal);
        Assert.Contains("pageToken=PAGE", query, StringComparison.Ordinal);
        Assert.Contains("singleEvents=True", query, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("maxResults=100", query, StringComparison.Ordinal);
        // syncToken と併用できない条件は付けない
        Assert.DoesNotContain("timeMin", query, StringComparison.Ordinal);
        Assert.DoesNotContain("timeMax", query, StringComparison.Ordinal);
        Assert.DoesNotContain("updatedMin", query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 終日_時間指定_削除_定期の各回を読む()
    {
        var (api, _) = Create(_ => Json("""
            {"nextPageToken":"NP","items":[
              {"id":"allday","status":"confirmed","summary":"休み","location":"自宅","updated":"2026-12-01T01:02:03.000Z",
               "start":{"date":"2026-12-01"},"end":{"date":"2026-12-04"}},
              {"id":"timed","status":"tentative","description":"説明","updated":"2026-12-01T02:00:00Z","etag":"\"e1\"",
               "start":{"dateTime":"2026-12-01T10:00:00+09:00","timeZone":"Asia/Tokyo"},"end":{"dateTime":"2026-12-01T11:00:00+09:00"},
               "extendedProperties":{"private":{"pleasanterId":"77"}}},
              {"id":"gone","status":"cancelled"},
              {"id":"series_20261202T010000Z","status":"confirmed","recurringEventId":"series",
               "originalStartTime":{"dateTime":"2026-12-02T10:00:00+09:00"},
               "start":{"dateTime":"2026-12-02T10:00:00+09:00"},"end":{"dateTime":"2026-12-02T10:30:00+09:00"}}]}
            """));

        var page = await api.ListAsync(new EventsListRequest("c", null, null, true, 250));

        Assert.Equal("NP", page.NextPageToken);
        Assert.Null(page.NextSyncToken);
        var allDay = page.Events[0];
        Assert.Equal("休み", allDay.Summary);
        var allDayTiming = Assert.IsType<AllDayTiming>(allDay.Timing);
        Assert.Equal(new DateOnly(2026, 12, 3), allDayTiming.EndInclusive);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 1, 2, 3, TimeSpan.Zero), allDay.Updated);

        var timed = page.Events[1];
        Assert.Equal("tentative", timed.Status);
        var timedTiming = Assert.IsType<TimedTiming>(timed.Timing);
        Assert.Equal(TimeSpan.FromHours(1), timedTiming.End - timedTiming.Start);
        Assert.Equal("77", timed.PrivateProperties["pleasanterId"]);

        var gone = page.Events[2];
        Assert.True(gone.IsCancelled);
        Assert.Null(gone.Timing);

        var instance = page.Events[3];
        Assert.Equal("series", instance.RecurringEventId);
        Assert.NotNull(instance.OriginalStart?.DateTime);
    }

    [Theory]
    [InlineData(410, "gone", GoogleErrorKind.Gone)]
    [InlineData(401, "authError", GoogleErrorKind.Unauthorized)]
    [InlineData(403, "forbidden", GoogleErrorKind.Forbidden)]
    [InlineData(403, "rateLimitExceeded", GoogleErrorKind.Transient)]
    [InlineData(403, "userRateLimitExceeded", GoogleErrorKind.Transient)]
    [InlineData(404, "notFound", GoogleErrorKind.NotFound)]
    [InlineData(429, "rateLimitExceeded", GoogleErrorKind.Transient)]
    [InlineData(500, "backendError", GoogleErrorKind.Transient)]
    [InlineData(503, "backendError", GoogleErrorKind.Transient)]
    [InlineData(400, "badRequest", GoogleErrorKind.Permanent)]
    public async Task エラー応答を分類する(int status, string reason, GoogleErrorKind expected)
    {
        var (api, _) = Create(_ => Json(Error(status, reason), (HttpStatusCode)status));

        var ex = await Assert.ThrowsAsync<GoogleCallException>(() => api.ListAsync(new EventsListRequest("c", "T", null, true, 250)));

        Assert.Equal(expected, ex.Kind);
        Assert.Equal(status, ex.StatusCode);
        Assert.Equal(reason, ex.Reason);
        // Google の応答の本文（要求の内容が入りうる）は、例外の文言に載せない
        Assert.DoesNotContain("Secret request details", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 通信の失敗は一時的な失敗として返す()
    {
        var (api, _) = Create(_ => throw new HttpRequestException("connection reset"));

        var ex = await Assert.ThrowsAsync<GoogleCallException>(() => api.ListAsync(new EventsListRequest("c", null, null, true, 250)));

        Assert.True(ex.IsTransient);
        Assert.Null(ex.StatusCode);
    }

    [Fact]
    public async Task リーダーと組み合わせて_410から全件を取り直せる()
    {
        var calls = 0;
        var (api, handler) = Create(request =>
        {
            calls++;
            return request.RequestUri!.Query.Contains("syncToken=OLD", StringComparison.Ordinal)
                ? Json(Error(410, "fullSyncRequired"), HttpStatusCode.Gone)
                : Json("""{"items":[{"id":"a","status":"confirmed","start":{"date":"2026-12-01"},"end":{"date":"2026-12-02"}}],"nextSyncToken":"NEW"}""");
        });
        var reader = new GoogleCalendarChangeReader(api, new RetryOptions(3), (_, _) => Task.CompletedTask);

        var result = await reader.ReadChangesAsync("c", "OLD", true);

        Assert.True(result.TokenExpired);
        Assert.Equal("NEW", result.NextSyncToken);
        Assert.Equal(2, calls);
        Assert.DoesNotContain("syncToken", handler.Uris[1].Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task リーダーと組み合わせて_503は再試行して成功する()
    {
        var calls = 0;
        var (api, _) = Create(_ =>
        {
            calls++;
            return calls < 3
                ? Json(Error(503, "backendError"), HttpStatusCode.ServiceUnavailable)
                : Json("""{"items":[],"nextSyncToken":"OK"}""");
        });
        var reader = new GoogleCalendarChangeReader(api, new RetryOptions(5), (_, _) => Task.CompletedTask);

        var result = await reader.ReadChangesAsync("c", "T", true);

        Assert.Equal("OK", result.NextSyncToken);
        Assert.Equal(3, calls);
    }

    // ---- 書き込み（Issue #11） ----

    private const string Created = """{"id":"new1","status":"confirmed","summary":"会議","updated":"2026-12-12T01:00:00.000Z","start":{"dateTime":"2026-12-14T09:00:00+09:00"},"end":{"dateTime":"2026-12-14T10:00:00+09:00"}}""";

    private static GoogleEventDraft TimedDraft() => new(
        "会議", "議題", null,
        new TimedTiming(DateTimeOffset.Parse("2026-12-14T09:00:00+09:00"), DateTimeOffset.Parse("2026-12-14T10:00:00+09:00")),
        new Dictionary<string, string> { ["gcsPleasanterRecordId"] = "42" });

    [Fact]
    public async Task insertは通知を送らず_参加者を含めず_印を付け_Googleが付けたIDと更新時刻を返す()
    {
        var (api, handler) = Create(_ => Json(Created));

        var created = await api.InsertAsync("team@example.com", TimedDraft());

        var request = Assert.Single(handler.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Contains("/calendars/team@example.com/events", Uri.UnescapeDataString(request.Uri.AbsolutePath), StringComparison.Ordinal);
        Assert.Contains("sendUpdates=none", request.Uri.Query, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"summary\":\"会議\"", request.Body, StringComparison.Ordinal);
        Assert.Contains("\"description\":\"議題\"", request.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("location", request.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("attendees", request.Body, StringComparison.Ordinal);
        Assert.Contains("\"gcsPleasanterRecordId\":\"42\"", request.Body, StringComparison.Ordinal);
        Assert.Equal("new1", created.Id);
        Assert.Equal(DateTimeOffset.Parse("2026-12-12T01:00:00Z"), created.Updated);
    }

    [Fact]
    public async Task 終日はdateで送り_終了は翌日の排他的な日付()
    {
        var (api, handler) = Create(_ => Json(Created));

        await api.InsertAsync("c", new GoogleEventDraft("出張", null, null, new AllDayTiming(new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 15))));

        var body = Assert.Single(handler.Requests).Body;
        Assert.Contains("\"start\":{\"date\":\"2026-12-14\"}", body, StringComparison.Ordinal);
        Assert.Contains("\"end\":{\"date\":\"2026-12-16\"}", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 種類が変わらない更新は_現在の予定を取ってからpatchで指定の項目だけ送る()
    {
        var (api, handler) = Create(_ => Json(Created));

        await api.PatchAsync("c", "ev1", TimedDraft());

        Assert.Equal(["GET", "PATCH"], handler.Requests.Select(r => r.Method));
        Assert.Contains("sendUpdates=none", handler.Requests[1].Uri.Query, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/events/ev1", handler.Requests[1].Uri.AbsolutePath, StringComparison.Ordinal);
        Assert.DoesNotContain("attendees", handler.Requests[1].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 時間指定から終日へ変わる更新は_取った予定の全体を書き換え_参加者などを残す()
    {
        var existing = """{"id":"ev1","status":"confirmed","summary":"旧","attendees":[{"email":"a@example.com"}],"start":{"dateTime":"2026-12-14T09:00:00+09:00"},"end":{"dateTime":"2026-12-14T10:00:00+09:00"}}""";
        var (api, handler) = Create(request => Json(request.Method == HttpMethod.Get ? existing : Created));

        await api.PatchAsync("c", "ev1", new GoogleEventDraft("出張", null, null, new AllDayTiming(new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 14))));

        Assert.Equal(["GET", "PUT"], handler.Requests.Select(r => r.Method));
        var body = handler.Requests[1].Body;
        Assert.Contains("a@example.com", body, StringComparison.Ordinal);
        Assert.Contains("\"start\":{\"date\":\"2026-12-14\"}", body, StringComparison.Ordinal);
        Assert.DoesNotContain("dateTime", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task deleteは通知を送らない_既に無ければGoneかNotFound()
    {
        var (api, handler) = Create(_ => Json("", HttpStatusCode.NoContent));
        await api.DeleteAsync("c", "ev1");
        var request = Assert.Single(handler.Requests);
        Assert.Equal("DELETE", request.Method);
        Assert.Contains("sendUpdates=none", request.Uri.Query, StringComparison.OrdinalIgnoreCase);

        var (goneApi, _) = Create(_ => Json(Error(410, "deleted"), HttpStatusCode.Gone));
        var ex = await Assert.ThrowsAsync<GoogleCallException>(() => goneApi.DeleteAsync("c", "ev1"));
        Assert.Equal(GoogleErrorKind.Gone, ex.Kind);
        Assert.DoesNotContain("Secret request details", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 書き込みの失敗も分類される_権限が無ければForbidden_混雑ならTransient()
    {
        var (forbidden, _) = Create(_ => Json(Error(403, "forbidden"), HttpStatusCode.Forbidden));
        Assert.Equal(GoogleErrorKind.Forbidden, (await Assert.ThrowsAsync<GoogleCallException>(() => forbidden.InsertAsync("c", TimedDraft()))).Kind);

        var (busy, _) = Create(_ => Json(Error(503, "backendError"), HttpStatusCode.ServiceUnavailable));
        Assert.Equal(GoogleErrorKind.Transient, (await Assert.ThrowsAsync<GoogleCallException>(() => busy.InsertAsync("c", TimedDraft()))).Kind);
    }

    [Fact]
    public async Task getは予定を返し_無いか削除済みで取れなければnull_cancelledで返ればそのまま返す()
    {
        var (api, handler) = Create(_ => Json(Created));
        var found = await api.GetAsync("c", "new1");
        Assert.Equal("GET", Assert.Single(handler.Requests).Method);
        Assert.Equal("new1", found!.Id);

        var (notFound, _) = Create(_ => Json(Error(404, "notFound"), HttpStatusCode.NotFound));
        Assert.Null(await notFound.GetAsync("c", "x"));

        var (gone, _) = Create(_ => Json(Error(410, "deleted"), HttpStatusCode.Gone));
        Assert.Null(await gone.GetAsync("c", "x"));

        var (cancelled, _) = Create(_ => Json("""{"id":"x","status":"cancelled"}"""));
        Assert.True((await cancelled.GetAsync("c", "x"))!.IsCancelled);

        var (forbidden, _) = Create(_ => Json(Error(403, "forbidden"), HttpStatusCode.Forbidden));
        Assert.Equal(GoogleErrorKind.Forbidden, (await Assert.ThrowsAsync<GoogleCallException>(() => forbidden.GetAsync("c", "x"))).Kind);
    }

    [Fact]
    public async Task watchはチャンネルの設定を送り_リソースIDと失効の時刻を返す()
    {
        var (api, handler) = Create(_ => Json("""{"id":"ch1","resourceId":"RES","expiration":"1797033600000"}"""));

        var result = await api.WatchAsync("team@group.calendar.google.com", "ch1", "https://sync.example.com/notify", "secret-token");

        Assert.Equal("RES", result.ResourceId);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1797033600000), result.ExpiresAt);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("POST", request.Method);
        Assert.EndsWith("/calendars/team@group.calendar.google.com/events/watch", Uri.UnescapeDataString(request.Uri.AbsolutePath), StringComparison.Ordinal);
        Assert.Contains("\"id\":\"ch1\"", request.Body, StringComparison.Ordinal);
        Assert.Contains("\"type\":\"web_hook\"", request.Body, StringComparison.Ordinal);
        Assert.Contains("\"address\":\"https://sync.example.com/notify\"", request.Body, StringComparison.Ordinal);
        Assert.Contains("\"token\":\"secret-token\"", request.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task watchの応答にリソースIDが無ければ恒久的な失敗()
    {
        var (api, _) = Create(_ => Json("""{"id":"ch1"}"""));

        var ex = await Assert.ThrowsAsync<GoogleCallException>(() => api.WatchAsync("c", "ch1", "https://x.example.com/", "t"));

        Assert.Equal(GoogleErrorKind.Permanent, ex.Kind);
    }

    [Fact]
    public async Task stopはチャンネルとリソースのIDを送り_既に無ければNotFound()
    {
        var (api, handler) = Create(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        await api.StopAsync("ch1", "RES");
        var request = Assert.Single(handler.Requests);
        Assert.Equal("POST", request.Method);
        Assert.EndsWith("/channels/stop", request.Uri.AbsolutePath, StringComparison.Ordinal);
        Assert.Contains("\"resourceId\":\"RES\"", request.Body, StringComparison.Ordinal);

        var (missing, _) = Create(_ => Json(Error(404, "notFound"), HttpStatusCode.NotFound));
        var ex = await Assert.ThrowsAsync<GoogleCallException>(() => missing.StopAsync("ch1", "RES"));
        Assert.Equal(GoogleErrorKind.NotFound, ex.Kind);
    }
}
