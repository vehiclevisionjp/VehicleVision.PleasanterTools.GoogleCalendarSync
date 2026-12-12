using System.Globalization;
using System.Text.Json.Nodes;
using VehicleVision.PleasanterTools.Core.Data;
using VehicleVision.PleasanterTools.Core.Security;
using VehicleVision.PleasanterTools.DotNetClient;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Pleasanter;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Data;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Sync;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Tests.Sync;

/// <summary>
/// Pleasanter → Google の送り出し（Issue #11）と、両方向をつないだときにループしないこと。
/// DB は SQLite の実物、Google と Pleasanter は<b>状態を持つ差し替え</b>（書いた内容を覚え、更新時刻を進める）。
/// </summary>
public sealed partial class PleasanterToGoogleSyncTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 0, 0, 0, TimeSpan.Zero);
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"gcsync-p2g-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    // ---- 状態を持つ差し替え ----

    /// <summary>Google。書いた予定を覚え、変更のたびに版（<c>syncToken</c>）を進める。</summary>
    private sealed class FakeGoogle : ICalendarEventsApi, ICalendarEventsWriter
    {
        private int _version;
        private int _nextId = 1;
        public Dictionary<string, (GoogleEvent Event, int Version)> Events { get; } = [];
        public List<string> Calls { get; } = [];
        public List<string?> ListTokens { get; } = [];
        public Action? OnList { get; set; }
        public Func<string, Exception?>? Fail { get; set; }
        public List<GoogleEventDraft> Drafts { get; } = [];

        private GoogleEvent Store(
            string id, GoogleEventDraft draft, string status = "confirmed", string? recurringId = null, DateTimeOffset? at = null)
        {
            _version++;
            var (start, end) = draft.Timing switch
            {
                AllDayTiming d => (new GoogleEventTime(d.Start, null), new GoogleEventTime(d.EndExclusive, null)),
                TimedTiming t => (new GoogleEventTime(null, t.Start), new GoogleEventTime(null, t.End)),
                _ => throw new InvalidOperationException(),
            };
            var ev = new GoogleEvent(
                id, status, draft.Summary, draft.Description, draft.Location, start, end, at ?? Now.AddSeconds(_version), recurringId, null, null, null,
                draft.PrivateProperties?.ToDictionary(p => p.Key, p => p.Value) ?? [])
            {
            };
            Events[id] = (ev, _version);
            return ev;
        }

        /// <summary>利用者が Google 側で予定を変える（本ツールの書き込みではない）。</summary>
        public GoogleEvent EditInGoogle(string id, GoogleEventDraft draft, string? at = null) =>
            Store(id, draft, recurringId: Events[id].Event.RecurringEventId, at: at is null ? null : DateTimeOffset.Parse(at));

        public GoogleEvent AddInGoogle(GoogleEventDraft draft, string? id = null, string? recurringId = null) =>
            Store(id ?? $"g{_nextId++}", draft, recurringId: recurringId);

        public void CancelInGoogle(string id)
        {
            _version++;
            Events[id] = (Events[id].Event with { Status = "cancelled", Updated = Now.AddSeconds(_version) }, _version);
        }

        public Task<EventsPage> ListAsync(EventsListRequest request, CancellationToken cancellationToken = default)
        {
            Calls.Add("list");
            ListTokens.Add(request.SyncToken);
            OnList?.Invoke();
            var since = request.SyncToken is null ? 0 : int.Parse(request.SyncToken, CultureInfo.InvariantCulture);
            var items = Events.Values
                .Where(e => e.Version > since && (request.SyncToken is not null || e.Event.Status != "cancelled"))
                .OrderBy(e => e.Version).Select(e => e.Event).ToList();
            return Task.FromResult(new EventsPage(items, null, _version.ToString(CultureInfo.InvariantCulture)));
        }

        public Task<GoogleEvent?> GetAsync(string calendarId, string eventId, CancellationToken cancellationToken = default)
        {
            Calls.Add("get");
            return Task.FromResult(Events.TryGetValue(eventId, out var existing) ? existing.Event : null);
        }

        public Task<GoogleEvent> InsertAsync(string calendarId, GoogleEventDraft draft, CancellationToken cancellationToken = default)
        {
            Calls.Add("insert");
            Drafts.Add(draft);
            Throw(draft.Summary);
            return Task.FromResult(Store($"g{_nextId++}", draft));
        }

        public Task<GoogleEvent> PatchAsync(string calendarId, string eventId, GoogleEventDraft draft, CancellationToken cancellationToken = default)
        {
            Calls.Add("patch");
            Drafts.Add(draft);
            Throw(draft.Summary);
            if (!Events.TryGetValue(eventId, out var existing) || existing.Event.IsCancelled)
            {
                throw new GoogleCallException(GoogleErrorKind.NotFound, 404, null, "not found");
            }

            return Task.FromResult(Store(eventId, draft, recurringId: existing.Event.RecurringEventId));
        }

        public Task DeleteAsync(string calendarId, string eventId, CancellationToken cancellationToken = default)
        {
            Calls.Add("delete");
            if (!Events.TryGetValue(eventId, out var existing) || existing.Event.IsCancelled)
            {
                throw new GoogleCallException(GoogleErrorKind.Gone, 410, null, "gone");
            }

            CancelInGoogle(eventId);
            return Task.CompletedTask;
        }

        private void Throw(string summary)
        {
            if (Fail?.Invoke(summary) is { } ex)
            {
                throw ex;
            }
        }

        public int WriteCount => Calls.Count(c => c is "insert" or "patch" or "delete");
    }

    /// <summary>Pleasanter。書いた列を覚え、書くたびに <c>UpdatedTime</c> を 1 秒進める。</summary>
    private sealed class FakePleasanter : IPleasanterRecordClient
    {
        private static readonly DateTime Base = new(2026, 12, 12, 9, 0, 0);
        private int _clock;
        public Dictionary<long, JsonObject> Records { get; } = [];
        public List<string> Calls { get; } = [];
        public long NextId { get; set; } = 1000;
        public JsonObject Site { get; set; } = new()
        {
            ["SiteSettings"] = new JsonObject
            {
                ["Columns"] = new JsonArray(
                    new JsonObject { ["ColumnName"] = "StartTime", ["EditorFormat"] = "Ymdhm" },
                    new JsonObject { ["ColumnName"] = "CompletionTime", ["EditorFormat"] = "Ymdhm" }),
            },
        };

        private string Tick() => Base.AddSeconds(++_clock).ToString("yyyy/M/d H:m:s", CultureInfo.InvariantCulture);

        public long AddByUser(string title, string start, string end, string? body = null)
        {
            var id = NextId++;
            Records[id] = new JsonObject { ["Title"] = title, ["Body"] = body ?? "", ["StartTime"] = start, ["CompletionTime"] = end, ["UpdatedTime"] = Tick() };
            return id;
        }

        public void EditByUser(long id, string column, string value, string? at = null)
        {
            Records[id][column] = value;
            Records[id]["UpdatedTime"] = at ?? Tick();
        }

        public void RemoveByUser(long id) => Records.Remove(id);

        public Task<PleasanterSiteInfo> GetSiteAsync(long siteId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new PleasanterSiteInfo(siteId, "Issues", Site));

        public Task<PleasanterRecordPage> ListUpdatedAsync(
            long siteId, DateTime? updatedSince, int offset, int pageSize, CancellationToken cancellationToken = default)
        {
            Calls.Add("list");
            var all = Records
                .Where(r => updatedSince is null || PleasanterDateTime.ParseWallClock(r.Value["UpdatedTime"]!.GetValue<string>()) >= updatedSince)
                .OrderBy(r => PleasanterDateTime.ParseWallClock(r.Value["UpdatedTime"]!.GetValue<string>()))
                .ThenBy(r => r.Key).ToList();
            var page = all.Skip(offset).Take(pageSize).Select(r => new PleasanterRecord(r.Key, (JsonObject)r.Value.DeepClone())).ToList();
            return Task.FromResult(new PleasanterRecordPage(page, offset, pageSize, all.Count));
        }

        public Task<PleasanterRecord?> GetAsync(long recordId, CancellationToken cancellationToken = default)
        {
            Calls.Add("get");
            return Task.FromResult(
                Records.TryGetValue(recordId, out var record) ? new PleasanterRecord(recordId, (JsonObject)record.DeepClone()) : null);
        }

        public Task<long> CreateAsync(long siteId, IReadOnlyDictionary<string, JsonNode?> columns, CancellationToken cancellationToken = default)
        {
            Calls.Add("create");
            var id = NextId++;
            var record = new JsonObject { ["UpdatedTime"] = Tick() };
            foreach (var (k, v) in columns)
            {
                record[k] = v?.DeepClone();
            }

            Records[id] = record;
            return Task.FromResult(id);
        }

        public Task UpdateAsync(long recordId, IReadOnlyDictionary<string, JsonNode?> columns, CancellationToken cancellationToken = default)
        {
            Calls.Add("update");
            foreach (var (k, v) in columns)
            {
                Records[recordId][k] = v?.DeepClone();
            }

            Records[recordId]["UpdatedTime"] = Tick();
            return Task.CompletedTask;
        }

        public Task DeleteAsync(long recordId, CancellationToken cancellationToken = default)
        {
            Calls.Add("delete");
            if (!Records.Remove(recordId))
            {
                throw new PleasanterCallException(PleasanterErrorKind.Permanent, 404, "not found");
            }

            return Task.CompletedTask;
        }

        public int WriteCount => Calls.Count(c => c is "create" or "update" or "delete");
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed record Rig(
        PleasanterToGoogleSync ToGoogle, GoogleToPleasanterSync ToPleasanter, FakeGoogle Google, FakePleasanter Pleasanter,
        EventLinkStore Links, SyncStateStore States, SyncSettings Settings, SyncConfigStore Configs)
    {
        /// <summary>両方向を 1 周する（Google → Pleasanter、次に Pleasanter → Google）。</summary>
        public async Task<(GoogleToPleasanterResult ToPleasanter, PleasanterToGoogleResult ToGoogle)> RoundAsync()
        {
            var toPleasanter = await ToPleasanter.RunAsync(Settings);
            var toGoogle = await ToGoogle.RunAsync(Settings);
            return (toPleasanter, toGoogle);
        }
    }

    private async Task<Rig> BuildAsync(SyncSettings? settings = null)
    {
        var cs = $"Data Source={_path};Pooling=False";
        GoogleCalendarSyncDatabase.Instance.Migrator.MigrateUp(DatabaseProvider.Sqlite, cs);
        var factory = new DbConnectionFactory(DatabaseProvider.Sqlite, cs);
        settings ??= Settings();
        var configs = new SyncConfigStore(factory, new SecretProtector(SecretProtector.GenerateKey()));
        await configs.CreateAsync(settings);

        var google = new FakeGoogle();
        var pleasanter = new FakePleasanter();
        var links = new EventLinkStore(factory);
        var states = new SyncStateStore(factory);
        var reader = new GoogleCalendarChangeReader(google, new RetryOptions(1), (_, _) => Task.CompletedTask);
        return new Rig(
            new PleasanterToGoogleSync(google, pleasanter, links, states),
            new GoogleToPleasanterSync(reader, pleasanter, links, states, new FixedTime(Now)),
            google, pleasanter, links, states, settings, configs);
    }

    private static SyncSettings Settings(
        DeleteMode delete = DeleteMode.Physical, RecurrenceWriteBack writeBack = RecurrenceWriteBack.InstanceOnly,
        SyncDirection direction = SyncDirection.Both) => new()
    {
        Id = "cfg1",
        SiteId = 100,
        GoogleCalendarId = "team@example.com",
        ApiKeyUserTimeZoneId = "Asia/Tokyo",
        Delete = delete,
        LogicalDelete = delete == DeleteMode.Logical ? new LogicalDeleteSettings { Column = "Status", Value = "900" } : null,
        Direction = direction,
        Recurrence = new RecurrenceSettings { WriteBack = writeBack },
        Mapping = new ColumnMapping { Location = "ClassA" },
    };

    private static GoogleEventDraft Draft(string title, string start = "2026-12-14T09:00:00+09:00", string end = "2026-12-14T10:00:00+09:00") =>
        new(title, "", "", new TimedTiming(DateTimeOffset.Parse(start), DateTimeOffset.Parse(end)));

    // ---- Pleasanter → Google ----

    [Fact]
    public async Task 新しいレコードはinsertし_対応表と起点を残す_予定へ印を付ける()
    {
        var rig = await BuildAsync();
        var id = rig.Pleasanter.AddByUser("社内会議", "2026/12/14 13:00:00", "2026/12/14 14:00:00", body: "議題");

        var result = await rig.ToGoogle.RunAsync(rig.Settings);

        Assert.Equal(1, result.Created);
        Assert.True(result.IsFullScan);
        var link = await rig.Links.FindByReferenceIdAsync("cfg1", id);
        Assert.NotNull(link);
        Assert.Equal(EventLinkOrigin.Pleasanter, link!.Origin);
        var (ev, _) = rig.Google.Events[link.GoogleEventId];
        Assert.Equal("社内会議", ev.Summary);
        Assert.Equal("議題", ev.Description);
        Assert.Equal(DateTimeOffset.Parse("2026-12-14T13:00:00+09:00"), ev.Start!.DateTime);
        Assert.Equal(id.ToString(CultureInfo.InvariantCulture), ev.PrivateProperties[PleasanterToGoogleSync.RecordIdProperty]);
        Assert.NotNull((await rig.States.GetAsync("cfg1"))!.LastPleasanterUpdated);
        Assert.Equal("ok", (await rig.States.GetAsync("cfg1"))!.LastStatus);
    }

    [Fact]
    public async Task 終日の予定は終了日の翌日を排他的な終了として送る()
    {
        var rig = await BuildAsync();
        rig.Pleasanter.Site = new JsonObject(); // SiteSettings なし → 自動判定ができないので、設定で終日にする
        var settings = Settings() with { AllDay = AllDayMode.Always };
        rig.Pleasanter.AddByUser("出張", "2026/12/14 0:00:00", "2026/12/15 0:00:00");

        await rig.ToGoogle.RunAsync(settings);

        var draft = Assert.Single(rig.Google.Drafts);
        var allDay = Assert.IsType<AllDayTiming>(draft.Timing);
        Assert.Equal(new DateOnly(2026, 12, 14), allDay.Start);
        Assert.Equal(new DateOnly(2026, 12, 16), allDay.EndExclusive);
    }

    [Fact]
    public async Task 変更されたレコードはpatchする_変えていなければ何もしない()
    {
        var rig = await BuildAsync();
        var id = rig.Pleasanter.AddByUser("会議", "2026/12/14 9:00:00", "2026/12/14 10:00:00");
        await rig.ToGoogle.RunAsync(rig.Settings);
        rig.Google.Calls.Clear();

        var same = await rig.ToGoogle.RunAsync(rig.Settings);
        Assert.Equal(0, rig.Google.WriteCount);
        Assert.Equal(0, same.Created + same.Updated);

        rig.Pleasanter.EditByUser(id, "Title", "会議（変更）");
        var changed = await rig.ToGoogle.RunAsync(rig.Settings);

        Assert.Equal(1, changed.Updated);
        Assert.Equal(1, rig.Google.Calls.Count(c => c == "patch"));
        Assert.Equal(1, rig.Google.WriteCount);
        var link = await rig.Links.FindByReferenceIdAsync("cfg1", id);
        Assert.Equal("会議（変更）", rig.Google.Events[link!.GoogleEventId].Event.Summary);
    }

    [Fact]
    public async Task 開始が空のレコードは対象外()
    {
        var rig = await BuildAsync();
        rig.Pleasanter.AddByUser("日付なし", "", "");

        var result = await rig.ToGoogle.RunAsync(rig.Settings);

        Assert.Equal(1, result.Skipped);
        Assert.Equal(0, rig.Google.WriteCount);
    }

    [Fact]
    public async Task 論理削除の列が指定の値になったら_Googleの予定を削除する()
    {
        var rig = await BuildAsync(Settings(DeleteMode.Logical));
        var id = rig.Pleasanter.AddByUser("会議", "2026/12/14 9:00:00", "2026/12/14 10:00:00");
        await rig.ToGoogle.RunAsync(rig.Settings);

        rig.Pleasanter.EditByUser(id, "Status", "900");
        var result = await rig.ToGoogle.RunAsync(rig.Settings);

        Assert.Equal(1, result.Deleted);
        var link = await rig.Links.FindByReferenceIdAsync("cfg1", id);
        Assert.Equal(EventLinkState.Deleted, link!.State);
        Assert.True(rig.Google.Events[link.GoogleEventId].Event.IsCancelled);
    }

    [Fact]
    public async Task 物理削除は全件を読んだときだけ見つける_差分では見えない()
    {
        var rig = await BuildAsync();
        var keep = rig.Pleasanter.AddByUser("残す", "2026/12/14 9:00:00", "2026/12/14 10:00:00");
        var gone = rig.Pleasanter.AddByUser("消える", "2026/12/15 9:00:00", "2026/12/15 10:00:00");
        await rig.ToGoogle.RunAsync(rig.Settings);
        rig.Pleasanter.RemoveByUser(gone);

        var incremental = await rig.ToGoogle.RunAsync(rig.Settings);
        Assert.Equal(0, incremental.Deleted);

        var full = await rig.ToGoogle.RunAsync(rig.Settings, fullScan: true);
        Assert.Equal(1, full.Deleted);
        Assert.Equal(EventLinkState.Deleted, (await rig.Links.FindByReferenceIdAsync("cfg1", gone))!.State);
        Assert.Equal(EventLinkState.Active, (await rig.Links.FindByReferenceIdAsync("cfg1", keep))!.State);
    }

    [Fact]
    public async Task 全件を読んでもレコードが0件なら_権限や接続の不具合を疑って削除しない()
    {
        var rig = await BuildAsync();
        var id = rig.Pleasanter.AddByUser("会議", "2026/12/14 9:00:00", "2026/12/14 10:00:00");
        await rig.ToGoogle.RunAsync(rig.Settings);
        rig.Pleasanter.RemoveByUser(id);

        var result = await rig.ToGoogle.RunAsync(rig.Settings, fullScan: true);

        Assert.Equal(0, result.Deleted);
        Assert.Equal(EventLinkState.Active, (await rig.Links.FindByReferenceIdAsync("cfg1", id))!.State);
    }

    [Fact]
    public async Task 定期の各回は_書き戻しがNoneなら送らず_InstanceOnlyなら送る()
    {
        foreach (var (writeBack, expectedUpdates) in new[] { (RecurrenceWriteBack.None, 0), (RecurrenceWriteBack.InstanceOnly, 1) })
        {
            var rig = await BuildAsync(Settings(writeBack: writeBack));
            var instance = rig.Google.AddInGoogle(Draft("毎週の会議"), id: "series_1", recurringId: "series");
            await rig.ToPleasanter.RunAsync(rig.Settings);
            var link = await rig.Links.FindByGoogleEventIdAsync("cfg1", "series_1");
            rig.Google.Calls.Clear();

            rig.Pleasanter.EditByUser(link!.PleasanterReferenceId, "Title", "この回だけ変更");
            var result = await rig.ToGoogle.RunAsync(rig.Settings);

            Assert.Equal(expectedUpdates, result.Updated);
            Assert.Equal(expectedUpdates, rig.Google.Calls.Count(c => c == "patch"));
            Assert.Equal(instance.Id, link.GoogleEventId);
            Dispose();
            File.Delete(_path);
        }
    }

    [Fact]
    public async Task 定期の各回を消すと_InstanceOnlyではその回だけをGoogleから消し_Noneでは消さない()
    {
        foreach (var (writeBack, expectedDeletes) in new[] { (RecurrenceWriteBack.None, 0), (RecurrenceWriteBack.InstanceOnly, 1) })
        {
            var rig = await BuildAsync(Settings(delete: DeleteMode.Logical, writeBack: writeBack));
            rig.Google.AddInGoogle(Draft("毎週の会議"), id: "series_1", recurringId: "series");
            rig.Google.AddInGoogle(Draft("毎週の会議"), id: "series_2", recurringId: "series");
            await rig.ToPleasanter.RunAsync(rig.Settings);
            var link = await rig.Links.FindByGoogleEventIdAsync("cfg1", "series_1");
            rig.Google.Calls.Clear();

            rig.Pleasanter.EditByUser(link!.PleasanterReferenceId, "Status", "900");
            var result = await rig.ToGoogle.RunAsync(rig.Settings);

            Assert.Equal(expectedDeletes, result.Deleted);
            Assert.Equal(expectedDeletes, rig.Google.Calls.Count(c => c == "delete"));
            Assert.Equal(EventLinkState.Deleted, (await rig.Links.FindByGoogleEventIdAsync("cfg1", "series_1"))!.State);
            Assert.Equal(EventLinkState.Active, (await rig.Links.FindByGoogleEventIdAsync("cfg1", "series_2"))!.State);
            Dispose();
            File.Delete(_path);
        }
    }

    [Fact]
    public async Task Pleasanterで新規に作ったレコードは_定期ではなく単発の予定としてGoogleへ作る()
    {
        var rig = await BuildAsync(Settings(writeBack: RecurrenceWriteBack.None));
        var id = rig.Pleasanter.AddByUser("単発", "2026/12/14 9:00:00", "2026/12/14 10:00:00");

        var result = await rig.ToGoogle.RunAsync(rig.Settings);

        Assert.Equal(1, result.Created);
        var link = (await rig.Links.FindByReferenceIdAsync("cfg1", id))!;
        Assert.Null(link.RecurringEventId);
        Assert.Null(rig.Google.Events[link.GoogleEventId].Event.RecurringEventId);
        Assert.False(rig.Google.Events[link.GoogleEventId].Event.HasRecurrence);
    }

    [Fact]
    public async Task Googleが定期を変更したとき_書き戻しがNoneならレコードの手元の変更は上書きされる()
    {
        var rig = await BuildAsync(Settings(writeBack: RecurrenceWriteBack.None));
        rig.Google.AddInGoogle(Draft("毎週の会議"), id: "series_1", recurringId: "series");
        await rig.ToPleasanter.RunAsync(rig.Settings);
        var link = (await rig.Links.FindByGoogleEventIdAsync("cfg1", "series_1"))!;
        rig.Pleasanter.EditByUser(link.PleasanterReferenceId, "Title", "手元で変更");

        rig.Google.EditInGoogle("series_1", Draft("Googleで変更"), at: "2099-01-01T00:00:00Z");
        var result = await rig.ToPleasanter.RunAsync(rig.Settings);

        Assert.Equal(1, result.Updated);
        Assert.Equal(0, result.Conflicts);
        Assert.Equal("Googleで変更", rig.Pleasanter.Records[link.PleasanterReferenceId]["Title"]!.GetValue<string>());
    }

    [Fact]
    public async Task Googleが恒久的に拒んだレコードがあっても他は続け_起点は進めない()
    {
        var rig = await BuildAsync();
        rig.Google.Fail = title => title == "壊れた" ? new GoogleCallException(GoogleErrorKind.Permanent, 400, "invalid", "拒否") : null;
        rig.Pleasanter.AddByUser("壊れた", "2026/12/14 9:00:00", "2026/12/14 10:00:00");
        rig.Pleasanter.AddByUser("正常", "2026/12/15 9:00:00", "2026/12/15 10:00:00");

        var result = await rig.ToGoogle.RunAsync(rig.Settings);

        Assert.Equal(1, result.Created);
        Assert.Single(result.Failures);
        var state = await rig.States.GetAsync("cfg1");
        Assert.Null(state!.LastPleasanterUpdated);
        Assert.Equal("error", state.LastStatus);

        rig.Google.Fail = null;
        var retry = await rig.ToGoogle.RunAsync(rig.Settings);
        Assert.Equal(1, retry.Created);
        Assert.Equal(1, retry.Unchanged);
        Assert.Equal(2, rig.Google.Events.Count);
        Assert.NotNull((await rig.States.GetAsync("cfg1"))!.LastPleasanterUpdated);
    }

    [Fact]
    public async Task 一時的な失敗はその場で止め_起点を進めず_失敗を記録する()
    {
        var rig = await BuildAsync();
        rig.Google.Fail = _ => new GoogleCallException(GoogleErrorKind.Transient, 503, null, "混雑");
        rig.Pleasanter.AddByUser("会議", "2026/12/14 9:00:00", "2026/12/14 10:00:00");

        var ex = await Assert.ThrowsAsync<GoogleCallException>(() => rig.ToGoogle.RunAsync(rig.Settings));

        Assert.Equal(GoogleErrorKind.Transient, ex.Kind);
        var state = await rig.States.GetAsync("cfg1");
        Assert.Null(state!.LastPleasanterUpdated);
        Assert.Equal(1, state.ConsecutiveFailures);
        Assert.Empty(await rig.Links.ListAsync("cfg1"));
    }

    [Fact]
    public async Task Google側で既に消えている予定へのpatchは対象外にする()
    {
        var rig = await BuildAsync();
        var id = rig.Pleasanter.AddByUser("会議", "2026/12/14 9:00:00", "2026/12/14 10:00:00");
        await rig.ToGoogle.RunAsync(rig.Settings);
        var link = await rig.Links.FindByReferenceIdAsync("cfg1", id);
        rig.Google.CancelInGoogle(link!.GoogleEventId);

        rig.Pleasanter.EditByUser(id, "Title", "変更");
        var result = await rig.ToGoogle.RunAsync(rig.Settings);

        Assert.Equal(1, result.Skipped);
        Assert.Empty(result.Failures);
    }

    [Fact]
    public async Task 向きがGoogleからPleasanterだけなら_Pleasanterを読みに行かない()
    {
        var rig = await BuildAsync(Settings(direction: SyncDirection.GoogleToPleasanter));
        rig.Pleasanter.AddByUser("会議", "2026/12/14 9:00:00", "2026/12/14 10:00:00");

        var result = await rig.ToGoogle.RunAsync(rig.Settings);

        Assert.Equal(PleasanterToGoogleResult.Empty, result);
        Assert.Empty(rig.Pleasanter.Calls);
    }

    // ---- 両方向をつないだときにループしない（完了条件） ----

    [Fact]
    public async Task Pleasanterで作った予定は_Googleへ送られ_戻ってきても何も書かずに安定する()
    {
        var rig = await BuildAsync();
        rig.Pleasanter.AddByUser("社内会議", "2026/12/14 13:00:00", "2026/12/14 14:00:00", body: "議題");

        await rig.RoundAsync(); // PL→G で作る。その予定が次の周に G→PL へ戻る
        await rig.RoundAsync();
        var googleWrites = rig.Google.WriteCount;
        var pleasanterWrites = rig.Pleasanter.WriteCount;

        for (var i = 0; i < 3; i++)
        {
            await rig.RoundAsync();
        }

        Assert.Single(rig.Google.Events);
        Assert.Single(rig.Pleasanter.Records);
        Assert.Equal(googleWrites, rig.Google.WriteCount);
        Assert.Equal(pleasanterWrites, rig.Pleasanter.WriteCount);
        Assert.Equal(0, rig.Pleasanter.Calls.Count(c => c is "create" or "update" or "delete"));
    }

    [Fact]
    public async Task Googleで作った予定は_Pleasanterへ反映され_送り返されず安定する()
    {
        var rig = await BuildAsync();
        rig.Google.AddInGoogle(Draft("Google の予定"));

        await rig.RoundAsync();
        await rig.RoundAsync();
        var googleWrites = rig.Google.WriteCount;
        var pleasanterWrites = rig.Pleasanter.WriteCount;
        for (var i = 0; i < 3; i++)
        {
            await rig.RoundAsync();
        }

        Assert.Equal(1, pleasanterWrites);
        Assert.Equal(0, googleWrites);
        Assert.Equal(pleasanterWrites, rig.Pleasanter.WriteCount);
        Assert.Equal(googleWrites, rig.Google.WriteCount);
    }

    [Fact]
    public async Task 変更が行き来しても_1回の変更は1回ずつだけ反映され_ループしない()
    {
        var rig = await BuildAsync();
        var id = rig.Pleasanter.AddByUser("会議", "2026/12/14 9:00:00", "2026/12/14 10:00:00");
        for (var i = 0; i < 3; i++)
        {
            await rig.RoundAsync();
        }

        // Pleasanter で変える → Google へ 1 回
        rig.Pleasanter.EditByUser(id, "Title", "会議（PL で変更）");
        for (var i = 0; i < 3; i++)
        {
            await rig.RoundAsync();
        }

        var link = await rig.Links.FindByReferenceIdAsync("cfg1", id);
        Assert.Equal("会議（PL で変更）", rig.Google.Events[link!.GoogleEventId].Event.Summary);
        var patchesAfterPl = rig.Google.Calls.Count(c => c == "patch");
        Assert.Equal(1, patchesAfterPl);

        // Google で変える → Pleasanter へ 1 回
        rig.Google.EditInGoogle(link.GoogleEventId, Draft("会議（Google で変更）", "2026-12-14T09:00:00+09:00", "2026-12-14T11:00:00+09:00"));
        var plWritesBefore = rig.Pleasanter.WriteCount;
        for (var i = 0; i < 3; i++)
        {
            await rig.RoundAsync();
        }

        Assert.Equal("会議（Google で変更）", rig.Pleasanter.Records[id]["Title"]!.GetValue<string>());
        Assert.Equal("2026/12/14 11:00:00", rig.Pleasanter.Records[id]["CompletionTime"]!.GetValue<string>());
        Assert.Equal(plWritesBefore + 1, rig.Pleasanter.WriteCount);
        Assert.Equal(patchesAfterPl, rig.Google.Calls.Count(c => c == "patch"));
        Assert.Single(rig.Google.Events);
        Assert.Single(rig.Pleasanter.Records);
    }
}
