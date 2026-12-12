using VehicleVision.PleasanterTools.GoogleCalendarSync.Google;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Tests;

public sealed class GoogleCalendarChangeReaderTests
{
    private static GoogleEvent Event(string id, string status = "confirmed") =>
        new(id, status, id, null, null, null, null, null, null, null, null, null, new Dictionary<string, string>());

    private static EventsPage Page(string? nextPage, string? nextSync, params string[] ids) =>
        new(ids.Select(i => Event(i)).ToList(), nextPage, nextSync);

    private static GoogleCallException Fail(GoogleErrorKind kind, int status = 500) =>
        new(kind, status, null, "失敗");

    /// <summary>呼び出しごとに用意した結果（ページか例外）を返す。</summary>
    private sealed class ScriptedApi(params Func<EventsListRequest, EventsPage>[] script) : ICalendarEventsApi
    {
        public List<EventsListRequest> Requests { get; } = [];

        public Task<EventsPage> ListAsync(EventsListRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            var step = script[Math.Min(Requests.Count - 1, script.Length - 1)];
            return Task.FromResult(step(request));
        }
    }

    private static Func<EventsListRequest, EventsPage> Ok(EventsPage page) => _ => page;

    private static Func<EventsListRequest, EventsPage> Throw(GoogleCallException ex) => _ => throw ex;

    private static GoogleCalendarChangeReader Reader(ICalendarEventsApi api, List<TimeSpan>? waits = null, int attempts = 5) =>
        new(api, new RetryOptions(attempts), (wait, _) =>
        {
            waits?.Add(wait);
            return Task.CompletedTask;
        });

    [Fact]
    public async Task 初回は全件を取り_最後のページのnextSyncTokenを返す()
    {
        var api = new ScriptedApi(Ok(Page("p2", null, "a", "b")), Ok(Page(null, "T1", "c")));

        var result = await Reader(api).ReadChangesAsync("cal@example.com", null, singleEvents: true);

        Assert.Equal(["a", "b", "c"], result.Events.Select(e => e.Id));
        Assert.Equal("T1", result.NextSyncToken);
        Assert.True(result.IsFullSync);
        Assert.False(result.TokenExpired);
        Assert.Null(api.Requests[0].SyncToken);
        Assert.Null(api.Requests[0].PageToken);
        Assert.Equal("p2", api.Requests[1].PageToken);
        Assert.All(api.Requests, r => Assert.True(r.SingleEvents));
        Assert.All(api.Requests, r => Assert.Equal(GoogleCalendarChangeReader.PageSize, r.MaxResults));
    }

    [Fact]
    public async Task 以後はsyncTokenで差分だけを取り_削除はcancelledで届く()
    {
        var api = new ScriptedApi(Ok(new EventsPage([Event("a"), Event("gone", "cancelled")], null, "T2")));

        var result = await Reader(api).ReadChangesAsync("cal@example.com", "T1", singleEvents: false);

        Assert.False(result.IsFullSync);
        Assert.Equal("T2", result.NextSyncToken);
        Assert.Equal("T1", api.Requests[0].SyncToken);
        Assert.False(api.Requests[0].SingleEvents);
        Assert.Single(result.Events, e => e.IsCancelled);
        Assert.Single(api.Requests);
    }

    [Fact]
    public async Task 差分取得が410なら_syncTokenを捨てて全件を取り直す()
    {
        var api = new ScriptedApi(Throw(Fail(GoogleErrorKind.Gone, 410)), Ok(Page(null, "FRESH", "a", "b")));

        var result = await Reader(api).ReadChangesAsync("cal@example.com", "OLD", singleEvents: true);

        Assert.True(result.IsFullSync);
        Assert.True(result.TokenExpired);
        Assert.Equal("FRESH", result.NextSyncToken);
        Assert.Equal("OLD", api.Requests[0].SyncToken);
        Assert.Null(api.Requests[1].SyncToken);
        Assert.Equal(2, api.Requests.Count);
    }

    [Fact]
    public async Task 全件取得の途中でpageTokenが410なら_最初から1回だけ取り直す()
    {
        var api = new ScriptedApi(
            Ok(Page("p2", null, "a")),
            Throw(Fail(GoogleErrorKind.Gone, 410)),
            Ok(Page("q2", null, "a2")),
            Ok(Page(null, "T9", "b2")));

        var result = await Reader(api).ReadChangesAsync("cal@example.com", null, singleEvents: true);

        Assert.Equal(["a2", "b2"], result.Events.Select(e => e.Id));
        Assert.True(result.TokenExpired);
        Assert.Null(api.Requests[2].PageToken);
    }

    [Fact]
    public async Task 取り直しも410なら失敗として返す_無限に繰り返さない()
    {
        var api = new ScriptedApi(Throw(Fail(GoogleErrorKind.Gone, 410)));

        var ex = await Assert.ThrowsAsync<GoogleCallException>(() => Reader(api).ReadChangesAsync("c@example.com", "OLD", true));

        Assert.Equal(GoogleErrorKind.Gone, ex.Kind);
        Assert.Equal(3, api.Requests.Count);
    }

    [Fact]
    public async Task 一時的な失敗は待ちを倍々にして再試行し_成功すれば結果を返す()
    {
        var waits = new List<TimeSpan>();
        var api = new ScriptedApi(
            Throw(Fail(GoogleErrorKind.Transient, 503)),
            Throw(Fail(GoogleErrorKind.Transient, 429)),
            Throw(Fail(GoogleErrorKind.Transient, 500)),
            Ok(Page(null, "T", "a")));

        var result = await Reader(api, waits).ReadChangesAsync("c@example.com", "T0", true);

        Assert.Equal("T", result.NextSyncToken);
        Assert.Equal(4, api.Requests.Count);
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)], waits);
    }

    [Fact]
    public async Task 待ち時間は上限で頭打ちになる()
    {
        var waits = new List<TimeSpan>();
        var api = new ScriptedApi(Throw(Fail(GoogleErrorKind.Transient)));
        var reader = new GoogleCalendarChangeReader(
            api, new RetryOptions(8, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)), (w, _) =>
            {
                waits.Add(w);
                return Task.CompletedTask;
            });

        await Assert.ThrowsAsync<GoogleCallException>(() => reader.ReadChangesAsync("c@example.com", "T", true));

        Assert.Equal(7, waits.Count);
        Assert.Equal(TimeSpan.FromSeconds(10), waits[0]);
        Assert.Equal(TimeSpan.FromSeconds(20), waits[1]);
        Assert.All(waits.Skip(2), w => Assert.Equal(TimeSpan.FromSeconds(30), w));
    }

    [Fact]
    public async Task 一時的な失敗が続けば_試行回数で諦めて例外を返す()
    {
        var api = new ScriptedApi(Throw(Fail(GoogleErrorKind.Transient, 503)));

        var ex = await Assert.ThrowsAsync<GoogleCallException>(() => Reader(api, attempts: 3).ReadChangesAsync("c@example.com", "T", true));

        Assert.True(ex.IsTransient);
        Assert.Equal(3, api.Requests.Count);
    }

    [Theory]
    [InlineData(GoogleErrorKind.Unauthorized)]
    [InlineData(GoogleErrorKind.Forbidden)]
    [InlineData(GoogleErrorKind.NotFound)]
    [InlineData(GoogleErrorKind.Permanent)]
    public async Task 認証_権限_404_400は再試行しない(GoogleErrorKind kind)
    {
        var waits = new List<TimeSpan>();
        var api = new ScriptedApi(Throw(Fail(kind, 403)));

        var ex = await Assert.ThrowsAsync<GoogleCallException>(() => Reader(api, waits).ReadChangesAsync("c@example.com", "T", true));

        Assert.Equal(kind, ex.Kind);
        Assert.Single(api.Requests);
        Assert.Empty(waits);
    }

    [Fact]
    public async Task ページの取得の途中の一時的な失敗は_そのページだけやり直す()
    {
        var api = new ScriptedApi(
            Ok(Page("p2", null, "a")),
            Throw(Fail(GoogleErrorKind.Transient, 503)),
            Ok(Page(null, "T", "b")));

        var result = await Reader(api).ReadChangesAsync("c@example.com", null, true);

        Assert.Equal(["a", "b"], result.Events.Select(e => e.Id));
        Assert.Equal(["p2", "p2"], api.Requests.Skip(1).Select(r => r.PageToken));
    }

    [Fact]
    public async Task 最後のページにnextSyncTokenが無ければ例外()
    {
        var api = new ScriptedApi(Ok(Page(null, null, "a")));

        var ex = await Assert.ThrowsAsync<GoogleCallException>(() => Reader(api).ReadChangesAsync("c@example.com", null, true));

        Assert.Equal(GoogleErrorKind.Permanent, ex.Kind);
    }

    [Fact]
    public async Task 取り消しは再試行の待ちを中断する()
    {
        var api = new ScriptedApi(Throw(Fail(GoogleErrorKind.Transient)));
        using var cts = new CancellationTokenSource();
        var reader = new GoogleCalendarChangeReader(api, new RetryOptions(5), (_, token) =>
        {
            cts.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadChangesAsync("c@example.com", "T", true, cts.Token));
    }
}
