using System.Text.Json.Nodes;
using VehicleVision.PleasanterTools.Core.Data;
using VehicleVision.PleasanterTools.Core.Security;
using VehicleVision.PleasanterTools.DotNetClient;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Pleasanter;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Sync;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Data;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Sync;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Tests.Sync;

/// <summary>Google → Pleasanter の反映（Issue #10）。DB は SQLite の実物、Google と Pleasanter は差し替える。</summary>
public sealed class GoogleToPleasanterSyncTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 0, 0, 0, TimeSpan.Zero);
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"gcsync-g2p-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    // ---- 差し替え ----

    private sealed class FakeCalendar : ICalendarEventsApi
    {
        public List<GoogleEvent> Events { get; } = [];
        public string NextToken { get; set; } = "T1";
        public List<EventsListRequest> Requests { get; } = [];
        public Func<EventsListRequest, EventsPage>? Override { get; set; }

        public Task<EventsPage> ListAsync(EventsListRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(Override?.Invoke(request) ?? new EventsPage(Events.ToList(), null, NextToken));
        }
    }

    private sealed class FakePleasanter : IPleasanterRecordClient
    {
        public Dictionary<long, Dictionary<string, JsonNode?>> Records { get; } = [];
        public List<string> Calls { get; } = [];
        public long NextId { get; set; } = 1000;
        public Func<string, Exception?>? Fail { get; set; }
        public JsonObject Site { get; set; } = SiteWith(timed: true);

        public Task<PleasanterSiteInfo> GetSiteAsync(long siteId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new PleasanterSiteInfo(siteId, "Issues", Site));

        public Task<PleasanterRecordPage> ListUpdatedAsync(
            long siteId, DateTime? updatedSince, int offset, int pageSize, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<PleasanterRecord?> GetAsync(long recordId, CancellationToken cancellationToken = default)
        {
            Calls.Add("get");
            if (!Records.TryGetValue(recordId, out var columns))
            {
                return Task.FromResult<PleasanterRecord?>(null);
            }

            var data = new JsonObject { ["UpdatedTime"] = "2026/12/12 9:00:00" };
            foreach (var (k, v) in columns)
            {
                data[k] = v?.DeepClone();
            }

            return Task.FromResult<PleasanterRecord?>(new PleasanterRecord(recordId, data));
        }

        public Task<long> CreateAsync(long siteId, IReadOnlyDictionary<string, JsonNode?> columns, CancellationToken cancellationToken = default)
        {
            Calls.Add("create");
            if (Fail?.Invoke(columns["Title"]?.GetValue<string>() ?? "") is { } ex)
            {
                throw ex;
            }

            var id = NextId++;
            Records[id] = new Dictionary<string, JsonNode?>(columns);
            return Task.FromResult(id);
        }

        public Task UpdateAsync(long recordId, IReadOnlyDictionary<string, JsonNode?> columns, CancellationToken cancellationToken = default)
        {
            Calls.Add("update");
            if (Fail?.Invoke(columns.TryGetValue("Title", out var t) ? t?.GetValue<string>() ?? "" : "") is { } ex)
            {
                throw ex;
            }

            foreach (var (k, v) in columns)
            {
                Records[recordId][k] = v;
            }

            return Task.CompletedTask;
        }

        public Task DeleteAsync(long recordId, CancellationToken cancellationToken = default)
        {
            Calls.Add("delete");
            Records.Remove(recordId);
            return Task.CompletedTask;
        }
    }

    private static JsonObject SiteWith(bool timed)
    {
        var columns = new JsonArray();
        if (timed)
        {
            columns.Add(new JsonObject { ["ColumnName"] = "StartTime", ["EditorFormat"] = "Ymdhm" });
            columns.Add(new JsonObject { ["ColumnName"] = "CompletionTime", ["EditorFormat"] = "Ymdhm" });
        }

        return new JsonObject { ["SiteSettings"] = new JsonObject { ["Columns"] = columns } };
    }

    private sealed record Rig(
        GoogleToPleasanterSync Sync, FakeCalendar Calendar, FakePleasanter Pleasanter, EventLinkStore Links, SyncStateStore States,
        SyncSettings Settings);

    private async Task<Rig> BuildAsync(SyncSettings? settings = null)
    {
        var cs = $"Data Source={_path};Pooling=False";
        GoogleCalendarSyncDatabase.Instance.Migrator.MigrateUp(DatabaseProvider.Sqlite, cs);
        var factory = new DbConnectionFactory(DatabaseProvider.Sqlite, cs);
        settings ??= Settings();
        var configs = new SyncConfigStore(factory, new SecretProtector(SecretProtector.GenerateKey()));
        await configs.CreateAsync(settings);

        var calendar = new FakeCalendar();
        var pleasanter = new FakePleasanter();
        var links = new EventLinkStore(factory);
        var states = new SyncStateStore(factory);
        var reader = new GoogleCalendarChangeReader(calendar, new RetryOptions(1), (_, _) => Task.CompletedTask);
        return new Rig(new GoogleToPleasanterSync(reader, pleasanter, links, states, new FixedTime(Now)), calendar, pleasanter, links, states, settings);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static SyncSettings Settings(
        DeleteMode delete = DeleteMode.Physical, RecurrenceMode recurrence = RecurrenceMode.Expand,
        SyncDirection direction = SyncDirection.Both) => new()
    {
        Id = "cfg1",
        SiteId = 100,
        GoogleCalendarId = "team@example.com",
        ApiKeyUserTimeZoneId = "Asia/Tokyo",
        Delete = delete,
        LogicalDelete = delete == DeleteMode.Logical ? new LogicalDeleteSettings { Column = "Status", Value = "900" } : null,
        Recurrence = new RecurrenceSettings { Mode = recurrence },
        Direction = direction,
        Mapping = new ColumnMapping { Location = "ClassA" },
    };

    private static GoogleEvent Timed(
        string id, string title = "会議", string start = "2026-12-14T09:00:00+09:00", string end = "2026-12-14T10:00:00+09:00",
        string updated = "2026-12-12T01:00:00Z", string? recurringId = null, string status = "confirmed", string? description = null,
        string? location = null, bool recurrence = false) =>
        new(id, status, title, description, location,
            new GoogleEventTime(null, DateTimeOffset.Parse(start)), new GoogleEventTime(null, DateTimeOffset.Parse(end)),
            DateTimeOffset.Parse(updated), recurringId, null, null, null, new Dictionary<string, string>())
        {
            HasRecurrence = recurrence,
        };

    private static GoogleEvent Cancelled(string id) =>
        new(id, "cancelled", null, null, null, null, null, null, null, null, null, null, new Dictionary<string, string>());

    private static string Col(FakePleasanter p, long id, string column) => p.Records[id][column]!.GetValue<string>();

    // ---- 作成・更新 ----

    [Fact]
    public async Task 初回は作成し_対応表とハッシュとsyncTokenを残す()
    {
        var rig = await BuildAsync();
        rig.Calendar.Events.Add(Timed("e1", description: "議題", location: "会議室"));

        var result = await rig.Sync.RunAsync(rig.Settings);

        Assert.Equal(1, result.Created);
        Assert.True(result.IsFullSync);
        var record = Assert.Single(rig.Pleasanter.Records);
        Assert.Equal("会議", Col(rig.Pleasanter, record.Key, "Title"));
        Assert.Equal("議題", Col(rig.Pleasanter, record.Key, "Body"));
        Assert.Equal("会議室", Col(rig.Pleasanter, record.Key, "ClassA"));
        Assert.Equal("2026/12/14 09:00:00", Col(rig.Pleasanter, record.Key, "StartTime"));
        Assert.Equal("2026/12/14 10:00:00", Col(rig.Pleasanter, record.Key, "CompletionTime"));

        var link = await rig.Links.FindByGoogleEventIdAsync("cfg1", "e1");
        Assert.NotNull(link);
        Assert.Equal(record.Key, link!.PleasanterReferenceId);
        Assert.Equal(EventLinkOrigin.Google, link.Origin);
        Assert.Equal(
            new PleasanterEventValues("会議", "議題", "会議室", "2026/12/14 09:00:00", "2026/12/14 10:00:00").ComputeHash(),
            link.ContentHash);

        var state = await rig.States.GetAsync("cfg1");
        Assert.Equal("T1", state!.GoogleSyncToken);
        Assert.Equal("ok", state.LastStatus);
    }

    [Fact]
    public async Task 終日の予定は終了日を含む日付で書く()
    {
        var rig = await BuildAsync();
        rig.Pleasanter.Site = SiteWith(timed: false);
        // Google の終日: 12/14〜12/15（end.date は排他的な 12/16）
        rig.Calendar.Events.Add(new GoogleEvent(
            "d1", "confirmed", "出張", null, null,
            new GoogleEventTime(new DateOnly(2026, 12, 14), null), new GoogleEventTime(new DateOnly(2026, 12, 16), null),
            Now, null, null, null, null, new Dictionary<string, string>()));

        await rig.Sync.RunAsync(rig.Settings);

        var id = Assert.Single(rig.Pleasanter.Records).Key;
        Assert.Equal("2026/12/14 00:00:00", Col(rig.Pleasanter, id, "StartTime"));
        Assert.Equal("2026/12/15 00:00:00", Col(rig.Pleasanter, id, "CompletionTime"));
    }

    [Fact]
    public async Task 変更された予定はレコードを更新する()
    {
        var rig = await BuildAsync();
        rig.Calendar.Events.Add(Timed("e1"));
        await rig.Sync.RunAsync(rig.Settings);
        rig.Calendar.Events.Clear();
        rig.Calendar.Events.Add(Timed("e1", title: "会議（変更）", end: "2026-12-14T11:00:00+09:00", updated: "2026-12-12T02:00:00Z"));
        rig.Pleasanter.Calls.Clear();

        var result = await rig.Sync.RunAsync(rig.Settings);

        Assert.Equal(1, result.Updated);
        Assert.Equal(["get", "update"], rig.Pleasanter.Calls);
        var id = Assert.Single(rig.Pleasanter.Records).Key;
        Assert.Equal("会議（変更）", Col(rig.Pleasanter, id, "Title"));
        Assert.Equal("2026/12/14 11:00:00", Col(rig.Pleasanter, id, "CompletionTime"));
        var link = await rig.Links.FindByGoogleEventIdAsync("cfg1", "e1");
        Assert.Equal(DateTimeOffset.Parse("2026-12-12T02:00:00Z"), link!.GoogleUpdated);
    }

    // ---- ループの防止 ----

    [Fact]
    public async Task 同じ差分をもう一度受けても_重複して作らず何も書かない()
    {
        var rig = await BuildAsync();
        rig.Calendar.Events.Add(Timed("e1"));
        await rig.Sync.RunAsync(rig.Settings);
        rig.Pleasanter.Calls.Clear();

        var again = await rig.Sync.RunAsync(rig.Settings);

        Assert.Equal(1, again.Unchanged);
        Assert.Empty(rig.Pleasanter.Calls);
        Assert.Single(rig.Pleasanter.Records);
    }

    [Fact]
    public async Task Pleasanterから書いた予定がGoogleから戻ってきても_ループせず何もしない()
    {
        var rig = await BuildAsync();
        // Pleasanter → Google の書き込みの後の状態を作る: レコードがあり、対応表に「書いた内容のハッシュ」が残っている
        const long recordId = 555;
        rig.Pleasanter.Records[recordId] = new Dictionary<string, JsonNode?> { ["Title"] = "社内会議" };
        var written = new PleasanterEventValues("社内会議", "", "", "2026/12/14 13:00:00", "2026/12/14 14:00:00");
        await rig.Links.CreateAsync(new NewEventLink(
            "cfg1", "fromPl", recordId, EventLinkOrigin.Pleasanter, null, DateTimeOffset.Parse("2026-12-12T01:00:00Z"), null,
            written.ComputeHash()));

        // Google は、書き込んだ予定を差分として返す（更新時刻だけ進んでいる）
        rig.Calendar.Events.Add(Timed(
            "fromPl", title: "社内会議", start: "2026-12-14T13:00:00+09:00", end: "2026-12-14T14:00:00+09:00",
            updated: "2026-12-12T01:00:05Z", description: "", location: ""));

        var result = await rig.Sync.RunAsync(rig.Settings);

        Assert.Equal(1, result.Unchanged);
        Assert.Equal(0, result.Created + result.Updated + result.Deleted);
        Assert.Empty(rig.Pleasanter.Calls);
        var link = await rig.Links.FindByGoogleEventIdAsync("cfg1", "fromPl");
        Assert.Equal(DateTimeOffset.Parse("2026-12-12T01:00:05Z"), link!.GoogleUpdated);
        Assert.Equal(EventLinkOrigin.Pleasanter, link.Origin);
    }

    [Fact]
    public async Task 同じ差分に同じ予定が複数回あれば_後のものだけを使う()
    {
        var rig = await BuildAsync();
        rig.Calendar.Events.Add(Timed("e1", title: "古い", updated: "2026-12-12T01:00:00Z"));
        rig.Calendar.Events.Add(Timed("e1", title: "新しい", updated: "2026-12-12T02:00:00Z"));

        var result = await rig.Sync.RunAsync(rig.Settings);

        Assert.Equal(1, result.Created);
        Assert.Equal("新しい", Col(rig.Pleasanter, Assert.Single(rig.Pleasanter.Records).Key, "Title"));
    }

    // ---- 削除 ----

    [Fact]
    public async Task 物理削除の設定では_cancelledでレコードを消し_対応表は削除済みで残す()
    {
        var rig = await BuildAsync();
        rig.Calendar.Events.Add(Timed("e1"));
        await rig.Sync.RunAsync(rig.Settings);
        rig.Calendar.Events.Clear();
        rig.Calendar.Events.Add(Cancelled("e1"));

        var result = await rig.Sync.RunAsync(rig.Settings);

        Assert.Equal(1, result.Deleted);
        Assert.Empty(rig.Pleasanter.Records);
        Assert.Equal(EventLinkState.Deleted, (await rig.Links.FindByGoogleEventIdAsync("cfg1", "e1"))!.State);
    }

    [Fact]
    public async Task 論理削除の設定では_指定の列と値へ変えてレコードは残す()
    {
        var rig = await BuildAsync(settings: Settings(DeleteMode.Logical));
        rig.Calendar.Events.Add(Timed("e1"));
        await rig.Sync.RunAsync(rig.Settings);
        rig.Calendar.Events.Clear();
        rig.Calendar.Events.Add(Cancelled("e1"));

        await rig.Sync.RunAsync(rig.Settings);

        var id = Assert.Single(rig.Pleasanter.Records).Key;
        Assert.Equal("900", Col(rig.Pleasanter, id, "Status"));
        Assert.DoesNotContain("delete", rig.Pleasanter.Calls);
        Assert.Equal(EventLinkState.Deleted, (await rig.Links.FindByGoogleEventIdAsync("cfg1", "e1"))!.State);
    }

    [Fact]
    public async Task 反映したことのない予定の削除は無視する()
    {
        var rig = await BuildAsync();
        rig.Calendar.Events.Add(Cancelled("never"));

        var result = await rig.Sync.RunAsync(rig.Settings);

        Assert.Equal(1, result.Skipped);
        Assert.Empty(rig.Pleasanter.Calls);
    }

    [Fact]
    public async Task 全件の取得に無い予定は消えたものとして削除する_定期の各回は対象にしない()
    {
        var rig = await BuildAsync();
        rig.Calendar.Events.Add(Timed("single"));
        rig.Calendar.Events.Add(Timed("keep"));
        rig.Calendar.Events.Add(Timed("series_20261215", recurringId: "series", start: "2026-12-15T09:00:00+09:00", end: "2026-12-15T10:00:00+09:00"));
        await rig.Sync.RunAsync(rig.Settings);
        Assert.Equal(3, rig.Pleasanter.Records.Count);

        // syncToken が失効して全件を取り直したが、single と定期の回は返らない
        var first = true;
        rig.Calendar.Override = request =>
        {
            if (request.SyncToken is not null && first)
            {
                first = false;
                throw new GoogleCallException(GoogleErrorKind.Gone, 410, null, "gone");
            }

            return new EventsPage([Timed("keep")], null, "T2");
        };

        var result = await rig.Sync.RunAsync(rig.Settings);

        Assert.True(result.TokenExpired);
        Assert.Equal(1, result.Deleted);
        Assert.Equal(EventLinkState.Deleted, (await rig.Links.FindByGoogleEventIdAsync("cfg1", "single"))!.State);
        Assert.Equal(EventLinkState.Active, (await rig.Links.FindByGoogleEventIdAsync("cfg1", "keep"))!.State);
        Assert.Equal(EventLinkState.Active, (await rig.Links.FindByGoogleEventIdAsync("cfg1", "series_20261215"))!.State);
    }

    // ---- 定期 ----

    [Fact]
    public async Task 定期は各回を1レコードへ展開し_期間外の回は取り込まない()
    {
        var rig = await BuildAsync();
        rig.Calendar.Events.Add(Timed("s_in", recurringId: "s", start: "2026-12-20T09:00:00+09:00", end: "2026-12-20T10:00:00+09:00"));
        rig.Calendar.Events.Add(Timed("s_old", recurringId: "s", start: "2026-10-01T09:00:00+09:00", end: "2026-10-01T10:00:00+09:00"));
        rig.Calendar.Events.Add(Timed("s_far", recurringId: "s", start: "2028-01-01T09:00:00+09:00", end: "2028-01-01T10:00:00+09:00"));

        var result = await rig.Sync.RunAsync(rig.Settings);

        Assert.Equal(1, result.Created);
        Assert.Equal(2, result.Skipped);
        Assert.Equal("s", (await rig.Links.FindByGoogleEventIdAsync("cfg1", "s_in"))!.RecurringEventId);
        Assert.True(rig.Calendar.Requests.All(r => r.SingleEvents));
    }

    [Fact]
    public async Task 単発の予定は期間で絞らない()
    {
        var rig = await BuildAsync();
        rig.Calendar.Events.Add(Timed("old", start: "2020-01-01T09:00:00+09:00", end: "2020-01-01T10:00:00+09:00"));

        var result = await rig.Sync.RunAsync(rig.Settings);

        Assert.Equal(1, result.Created);
    }

    [Fact]
    public async Task 定期を無視する設定では_親も各回も取り込まず_繰り返しを展開しない()
    {
        var rig = await BuildAsync(settings: Settings(recurrence: RecurrenceMode.Ignore));
        rig.Calendar.Events.Add(Timed("master", recurrence: true));
        rig.Calendar.Events.Add(Timed("master_x", recurringId: "master"));
        rig.Calendar.Events.Add(Timed("plain"));

        var result = await rig.Sync.RunAsync(rig.Settings);

        Assert.Equal(1, result.Created);
        Assert.Equal(2, result.Skipped);
        Assert.All(rig.Calendar.Requests, r => Assert.False(r.SingleEvents));
    }

    private static GoogleEvent Instance(string id, int day, string title = "定例", string updated = "2026-12-12T01:00:00Z") =>
        Timed(id, title: title, updated: updated, recurringId: "s",
            start: $"2026-12-{day}T09:00:00+09:00", end: $"2026-12-{day}T10:00:00+09:00");

    [Fact]
    public async Task 親のIDの列を指定すると_定期の各回にだけ親のIDを書く()
    {
        var settings = Settings() with { Mapping = new ColumnMapping { Location = "ClassA", RecurringEventId = "ClassB" } };
        var rig = await BuildAsync(settings);
        rig.Calendar.Events.Add(Instance("s_20261220", 20));
        rig.Calendar.Events.Add(Timed("plain"));

        await rig.Sync.RunAsync(rig.Settings);

        var instance = (await rig.Links.FindByGoogleEventIdAsync("cfg1", "s_20261220"))!;
        var plain = (await rig.Links.FindByGoogleEventIdAsync("cfg1", "plain"))!;
        Assert.Equal("s", Col(rig.Pleasanter, instance.PleasanterReferenceId, "ClassB"));
        Assert.False(rig.Pleasanter.Records[plain.PleasanterReferenceId].ContainsKey("ClassB"));
    }

    [Fact]
    public async Task 定期の1回だけの変更は_その回のレコードだけを更新する()
    {
        var rig = await BuildAsync();
        rig.Calendar.Events.Add(Instance("s_20261220", 20));
        rig.Calendar.Events.Add(Instance("s_20261221", 21));
        await rig.Sync.RunAsync(rig.Settings);

        rig.Calendar.Events.Clear();
        rig.Calendar.Events.Add(Instance("s_20261220", 20, title: "この回だけ変更", updated: "2026-12-12T02:00:00Z"));
        rig.Calendar.NextToken = "T2";
        var result = await rig.Sync.RunAsync(rig.Settings);

        Assert.Equal(1, result.Updated);
        var changed = (await rig.Links.FindByGoogleEventIdAsync("cfg1", "s_20261220"))!;
        var other = (await rig.Links.FindByGoogleEventIdAsync("cfg1", "s_20261221"))!;
        Assert.Equal("この回だけ変更", Col(rig.Pleasanter, changed.PleasanterReferenceId, "Title"));
        Assert.Equal("定例", Col(rig.Pleasanter, other.PleasanterReferenceId, "Title"));
    }

    [Fact]
    public async Task 定期の1回だけの取り消しは_その回のレコードだけを削除する()
    {
        var rig = await BuildAsync();
        rig.Calendar.Events.Add(Instance("s_20261220", 20));
        rig.Calendar.Events.Add(Instance("s_20261221", 21));
        await rig.Sync.RunAsync(rig.Settings);

        rig.Calendar.Events.Clear();
        rig.Calendar.Events.Add(Cancelled("s_20261220"));
        rig.Calendar.NextToken = "T2";
        var result = await rig.Sync.RunAsync(rig.Settings);

        Assert.Equal(1, result.Deleted);
        Assert.Equal(EventLinkState.Deleted, (await rig.Links.FindByGoogleEventIdAsync("cfg1", "s_20261220"))!.State);
        Assert.Equal(EventLinkState.Active, (await rig.Links.FindByGoogleEventIdAsync("cfg1", "s_20261221"))!.State);
        Assert.Single(rig.Pleasanter.Records);
    }

    [Fact]
    public async Task シリーズ全体の変更は_期間内の各回をまとめて更新する()
    {
        var rig = await BuildAsync();
        rig.Calendar.Events.Add(Instance("s_20261220", 20));
        rig.Calendar.Events.Add(Instance("s_20261221", 21));
        rig.Calendar.Events.Add(Instance("s_20261222", 22));
        await rig.Sync.RunAsync(rig.Settings);

        rig.Calendar.Events.Clear();
        foreach (var (id, day) in new[] { ("s_20261220", 20), ("s_20261221", 21), ("s_20261222", 22) })
        {
            rig.Calendar.Events.Add(Instance(id, day, title: "新しい名前", updated: "2026-12-12T02:00:00Z"));
        }

        rig.Calendar.NextToken = "T2";
        var result = await rig.Sync.RunAsync(rig.Settings);

        Assert.Equal(3, result.Updated);
        Assert.All(rig.Pleasanter.Records.Values, r => Assert.Equal("新しい名前", r["Title"]!.GetValue<string>()));
    }

    [Fact]
    public async Task 期間を進めると_保存したsyncTokenを使わず全件を取り直し_期間に入った回だけを作る()
    {
        var rig = await BuildAsync();
        rig.Calendar.Events.Add(Instance("s_20261220", 20));
        await rig.Sync.RunAsync(rig.Settings);
        Assert.Equal("T1", (await rig.States.GetAsync("cfg1"))!.GoogleSyncToken);

        rig.Calendar.Events.Add(Instance("s_20261225", 25));
        rig.Calendar.NextToken = "T9";
        rig.Pleasanter.Calls.Clear();
        var result = await rig.Sync.AdvanceWindowAsync(rig.Settings);

        Assert.True(result.IsFullSync);
        Assert.Null(rig.Calendar.Requests[^1].SyncToken);
        Assert.Equal(1, result.Created);
        Assert.Equal(1, result.Unchanged);
        Assert.Equal(["create"], rig.Pleasanter.Calls);
        Assert.Equal("T9", (await rig.States.GetAsync("cfg1"))!.GoogleSyncToken);
    }

    // ---- 失敗 ----

    [Fact]
    public async Task 恒久的に拒まれた予定があっても他は続け_syncTokenは進めない()
    {
        var rig = await BuildAsync();
        rig.Pleasanter.Fail = title => title == "壊れた予定" ? new PleasanterCallException(PleasanterErrorKind.Permanent, 400, "拒否") : null;
        rig.Calendar.Events.Add(Timed("bad", title: "壊れた予定"));
        rig.Calendar.Events.Add(Timed("good", title: "正常"));

        var result = await rig.Sync.RunAsync(rig.Settings);

        Assert.Equal(1, result.Created);
        var failure = Assert.Single(result.Failures);
        Assert.Equal("bad", failure.GoogleEventId);
        Assert.Null((await rig.States.GetAsync("cfg1"))!.GoogleSyncToken);
        var state = await rig.States.GetAsync("cfg1");
        Assert.Equal("error", state!.LastStatus);

        // 直ったら、次回は同じ差分から取り直して、正常な予定は重複させない
        rig.Pleasanter.Fail = null;
        var retry = await rig.Sync.RunAsync(rig.Settings);
        Assert.Equal(1, retry.Created);
        Assert.Equal(1, retry.Unchanged);
        Assert.Equal(2, rig.Pleasanter.Records.Count);
        Assert.Equal("T1", (await rig.States.GetAsync("cfg1"))!.GoogleSyncToken);
    }

    [Fact]
    public async Task 一時的な失敗はその場で止め_syncTokenを進めず_失敗を記録する()
    {
        var rig = await BuildAsync();
        rig.Pleasanter.Fail = _ => new PleasanterCallException(PleasanterErrorKind.Transient, 503, "混雑");
        rig.Calendar.Events.Add(Timed("e1"));

        var ex = await Assert.ThrowsAsync<PleasanterCallException>(() => rig.Sync.RunAsync(rig.Settings));

        Assert.True(ex.IsTransient);
        var state = await rig.States.GetAsync("cfg1");
        Assert.Null(state!.GoogleSyncToken);
        Assert.Equal("error", state.LastStatus);
        Assert.Equal(1, state.ConsecutiveFailures);
        Assert.Empty(await rig.Links.ListAsync("cfg1"));
    }

    [Fact]
    public async Task 設定とサイトが合わなければ例外で知らせる()
    {
        var rig = await BuildAsync();
        rig.Pleasanter.Site = new JsonObject(); // SiteSettings が無い（管理権限なし）
        rig.Calendar.Events.Add(Timed("e1"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Sync.RunAsync(rig.Settings));

        Assert.Contains("設定とサイトが合いません", ex.Message);
        Assert.Empty(rig.Calendar.Requests);
    }

    [Fact]
    public async Task 向きがPleasanterからGoogleだけなら_Googleを取りに行かない()
    {
        var rig = await BuildAsync(settings: Settings(direction: SyncDirection.PleasanterToGoogle));

        var result = await rig.Sync.RunAsync(rig.Settings);

        Assert.Equal(GoogleToPleasanterResult.Empty, result);
        Assert.Empty(rig.Calendar.Requests);
    }

    [Fact]
    public async Task 更新しようとしたレコードが既に無ければ_失敗にせず対象外にして_syncTokenを進める()
    {
        // 片方向（Google → Pleasanter）では、更新の前にレコードを読まない。実機は存在しないレコードの更新を 404（クライアントでそろえる）で返す
        var rig = await BuildAsync(settings: Settings(direction: SyncDirection.GoogleToPleasanter));
        rig.Calendar.Events.Add(Timed("e1"));
        await rig.Sync.RunAsync(rig.Settings);
        rig.Pleasanter.Records.Clear();
        rig.Pleasanter.Fail = _ => new PleasanterCallException(PleasanterErrorKind.Permanent, 404, "見つからない");
        rig.Calendar.Events.Clear();
        rig.Calendar.Events.Add(Timed("e1", title: "変更", updated: "2026-12-12T02:00:00Z"));
        rig.Calendar.NextToken = "T2";

        var result = await rig.Sync.RunAsync(rig.Settings);

        Assert.Equal(1, result.Skipped);
        Assert.Empty(result.Failures);
        Assert.Equal("T2", (await rig.States.GetAsync("cfg1"))!.GoogleSyncToken);
    }

    [Fact]
    public async Task 論理削除しようとしたレコードが既に無ければ_対応表だけ削除済みにする()
    {
        var rig = await BuildAsync(settings: Settings(DeleteMode.Logical));
        rig.Calendar.Events.Add(Timed("e1"));
        await rig.Sync.RunAsync(rig.Settings);
        rig.Pleasanter.Records.Clear();
        rig.Pleasanter.Fail = _ => new PleasanterCallException(PleasanterErrorKind.Permanent, 404, "見つからない");
        rig.Calendar.Events.Clear();
        rig.Calendar.Events.Add(Cancelled("e1"));

        var result = await rig.Sync.RunAsync(rig.Settings);

        Assert.Equal(1, result.Deleted);
        Assert.Empty(result.Failures);
        Assert.Equal(EventLinkState.Deleted, (await rig.Links.FindByGoogleEventIdAsync("cfg1", "e1"))!.State);
    }
}
