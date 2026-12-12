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

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uris.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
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
}
