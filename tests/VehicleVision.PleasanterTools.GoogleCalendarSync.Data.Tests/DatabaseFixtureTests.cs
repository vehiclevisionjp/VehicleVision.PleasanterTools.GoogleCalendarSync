using Dapper;
using VehicleVision.PleasanterTools.Core.Security;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Data;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Data.Tests;

/// <summary>ストアの結合テスト。RDBMS ごとに同じ内容を流す。</summary>
[Collection(TestDatabases.CollectionName)]
public sealed class DatabaseFixtureTests : IDisposable
{
    private static readonly string TestKey = SecretProtector.GenerateKey();
    private readonly string _sqlitePath = Path.Combine(Path.GetTempPath(), $"gcsync-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(_sqlitePath);
    }

    private sealed record Ctx(
        DbConnectionFactory Factory, SyncConfigStore Configs, SyncStateStore States, EventLinkStore Links, WatchChannelStore Channels);

    private Ctx Open(DatabaseProvider provider)
    {
        var cs = provider is DatabaseProvider.Sqlite ? $"Data Source={_sqlitePath};Pooling=False" : TestDatabases.ConnectionString(provider)!;
        TestDatabases.Migrate(provider, cs);
        var factory = new DbConnectionFactory(provider, cs);
        // 共有 DB の前回の残りを消す（設定を消せば子も連鎖で消える）
        using (var c = factory.Create())
        {
            c.Execute(SqlDialect.Format(provider, "DELETE FROM [WatchChannels]"));
            c.Execute(SqlDialect.Format(provider, "DELETE FROM [EventLinks]"));
            c.Execute(SqlDialect.Format(provider, "DELETE FROM [SyncStates]"));
            c.Execute(SqlDialect.Format(provider, "DELETE FROM [SyncConfigs]"));
        }

        return new Ctx(
            factory, new SyncConfigStore(factory, new SecretProtector(TestKey)), new SyncStateStore(factory),
            new EventLinkStore(factory), new WatchChannelStore(factory));
    }

    private static SyncSettings Settings(string id = "cfg1", string calendar = "team@example.com", long site = 100) =>
        new() { Id = id, SiteId = site, GoogleCalendarId = calendar, ApiKeyUserTimeZoneId = "Asia/Tokyo", Delete = DeleteMode.Physical };

    [Fact]
    public void CIでは全RDBMSが設定されている()
    {
        if (Environment.GetEnvironmentVariable(TestDatabases.RequireAllKey) != "1")
        {
            return;
        }

        var missing = Enum.GetValues<DatabaseProvider>().Where(p => !TestDatabases.IsEnabled(p)).ToList();
        Assert.True(missing.Count == 0, $"接続文字列の環境変数が未設定の RDBMS: {string.Join(", ", missing)}");
    }

    [Theory]
    [EnabledDatabases]
    public async Task 設定を作って引ける_状態の行も同時にできる(DatabaseProvider provider)
    {
        var x = Open(provider);
        var created = await x.Configs.CreateAsync(Settings(), "{\"k\":1}", "0123456789abcdef0123");

        var found = await x.Configs.GetAsync("cfg1");
        Assert.NotNull(found);
        Assert.Equal(100, found.Settings.SiteId);
        Assert.True(found.HasGoogleCredential);
        Assert.True(found.HasPleasanterApiKey);
        Assert.Equal(created.IsEnabled, found.IsEnabled);
        Assert.NotNull(await x.States.GetAsync("cfg1"));
        Assert.Single(await x.Configs.ListAsync());
    }

    [Theory]
    [EnabledDatabases]
    public async Task 認証情報は暗号化され復号できる_別の設定の暗号文は復号できない(DatabaseProvider provider)
    {
        var x = Open(provider);
        await x.Configs.CreateAsync(Settings("a", "a@example.com"), "secret-google", "api-key-aaaaaaaaaaaa");
        await x.Configs.CreateAsync(Settings("b", "b@example.com"), "other", "api-key-bbbbbbbbbbbb");

        Assert.Equal("secret-google", await x.Configs.GetGoogleCredentialAsync("a"));
        Assert.Equal("api-key-aaaaaaaaaaaa", await x.Configs.GetPleasanterApiKeyAsync("a"));

        using (var c = x.Factory.Create())
        {
            var raw = c.QuerySingle<string>(SqlDialect.Format(provider, "SELECT [GoogleCredentialCipher] FROM [SyncConfigs] WHERE [Id] = 'a'"));
            Assert.DoesNotContain("secret-google", raw);

            // a の暗号文を b へ差し替える → b では復号できない
            c.Execute(
                SqlDialect.Format(provider, "UPDATE [SyncConfigs] SET [GoogleCredentialCipher] = @Raw WHERE [Id] = 'b'"),
                new { Raw = raw });
        }

        Assert.Null(await x.Configs.GetGoogleCredentialAsync("b"));
    }

    [Theory]
    [EnabledDatabases]
    public async Task サービスアカウントの鍵は平文でDBのどの列にも残らない(DatabaseProvider provider)
    {
        var x = Open(provider);
        var pem = System.Security.Cryptography.RSA.Create(2048).ExportPkcs8PrivateKeyPem();
        var body = pem.Split('\n')[1];
        var json = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["type"] = "service_account",
            ["private_key"] = pem,
            ["client_email"] = "sync-bot@example-project.iam.gserviceaccount.com",
            ["private_key_id"] = "0123456789abcdef-secret-id",
        });

        await x.Configs.CreateAsync(Settings(), json, "api-key-aaaaaaaaaaaa");

        using var c = x.Factory.Create();
        var dump = string.Join(
            "|",
            c.Query<(string, string, string?, string?, string?)>(SqlDialect.Format(
                provider,
                "SELECT [Id], [SettingsJson], [GoogleCredentialCipher], [PleasanterApiKeyCipher], [PleasanterApiKeyHint] FROM [SyncConfigs]"))
                .Select(r => string.Join("|", r.Item1, r.Item2, r.Item3, r.Item4, r.Item5)));
        Assert.DoesNotContain(body, dump, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE KEY", dump, StringComparison.Ordinal);
        Assert.DoesNotContain("sync-bot@", dump, StringComparison.Ordinal);
        Assert.DoesNotContain("0123456789abcdef-secret-id", dump, StringComparison.Ordinal);
        Assert.DoesNotContain("api-key-aaaaaaaaaaaa", dump, StringComparison.Ordinal);
        Assert.Equal(json, await x.Configs.GetGoogleCredentialAsync("cfg1"));
    }

    [Theory]
    [EnabledDatabases]
    public async Task 同じGoogleカレンダーは大文字小文字を区別せず二重に登録できない(DatabaseProvider provider)
    {
        var x = Open(provider);
        await x.Configs.CreateAsync(Settings("a", "Team@Example.com"));

        await Assert.ThrowsAsync<DuplicateSyncConfigException>(() => x.Configs.CreateAsync(Settings("b", "team@example.com")));
        await Assert.ThrowsAsync<DuplicateSyncConfigException>(() => x.Configs.CreateAsync(Settings("a", "other@example.com")));
        Assert.Single(await x.Configs.ListAsync());
    }

    [Theory]
    [EnabledDatabases]
    public async Task 登録後にカレンダーとサイトは変えられない(DatabaseProvider provider)
    {
        var x = Open(provider);
        await x.Configs.CreateAsync(Settings());

        Assert.True(await x.Configs.UpdateAsync(Settings() with { Direction = SyncDirection.GoogleToPleasanter }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => x.Configs.UpdateAsync(Settings(calendar: "x@example.com")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => x.Configs.UpdateAsync(Settings(site: 5)));
    }

    [Theory]
    [EnabledDatabases]
    public async Task 設定を消すと状態と対応と通知も消える(DatabaseProvider provider)
    {
        var x = Open(provider);
        await x.Configs.CreateAsync(Settings());
        await x.Links.CreateAsync(new NewEventLink("cfg1", "ev1", 1, EventLinkOrigin.Google));
        await x.Channels.SaveAsync("cfg1", "ch1", "res1", "tok", DateTimeOffset.UtcNow.AddDays(7));

        Assert.True(await x.Configs.DeleteAsync("cfg1"));

        Assert.Null(await x.States.GetAsync("cfg1"));
        Assert.Empty(await x.Links.ListAsync("cfg1", includeDeleted: true));
        Assert.Null(await x.Channels.GetAsync("cfg1"));
    }

    [Theory]
    [EnabledDatabases]
    public async Task 対応を作って両方向で引ける(DatabaseProvider provider)
    {
        var x = Open(provider);
        await x.Configs.CreateAsync(Settings());
        var updated = new DateTimeOffset(2026, 12, 1, 3, 4, 5, TimeSpan.Zero);
        var link = await x.Links.CreateAsync(new NewEventLink(
            "cfg1", "ev_日本語", 42, EventLinkOrigin.Pleasanter, GoogleUpdated: updated, ContentHash: "h1"));

        var byGoogle = await x.Links.FindByGoogleEventIdAsync("cfg1", "ev_日本語");
        var byRef = await x.Links.FindByReferenceIdAsync("cfg1", 42);

        Assert.Equal(link.Id, byGoogle!.Id);
        Assert.Equal(link.Id, byRef!.Id);
        Assert.Equal(EventLinkOrigin.Pleasanter, byRef.Origin);
        Assert.Equal(updated, byRef.GoogleUpdated);
        Assert.Equal(EventLinkState.Active, byRef.State);
        Assert.Null(await x.Links.FindByGoogleEventIdAsync("cfg1", "none"));
    }

    [Theory]
    [EnabledDatabases]
    public async Task 同じ設定でIDが重複する対応は作れない_別の設定なら作れる(DatabaseProvider provider)
    {
        var x = Open(provider);
        await x.Configs.CreateAsync(Settings("a", "a@example.com"));
        await x.Configs.CreateAsync(Settings("b", "b@example.com"));
        await x.Links.CreateAsync(new NewEventLink("a", "ev", 1, EventLinkOrigin.Google));

        await Assert.ThrowsAsync<EventLinkConflictException>(() => x.Links.CreateAsync(new NewEventLink("a", "ev", 2, EventLinkOrigin.Google)));
        await Assert.ThrowsAsync<EventLinkConflictException>(() => x.Links.CreateAsync(new NewEventLink("a", "ev2", 1, EventLinkOrigin.Google)));
        await x.Links.CreateAsync(new NewEventLink("b", "ev", 1, EventLinkOrigin.Google));
    }

    [Theory]
    [EnabledDatabases]
    public async Task 論理削除しても行は残り_一覧は既定で除く(DatabaseProvider provider)
    {
        var x = Open(provider);
        await x.Configs.CreateAsync(Settings());
        var link = await x.Links.CreateAsync(new NewEventLink("cfg1", "ev", 1, EventLinkOrigin.Google, RecurringEventId: "parent"));

        Assert.True(await x.Links.MarkDeletedAsync(link.Id));

        Assert.Equal(EventLinkState.Deleted, (await x.Links.FindByGoogleEventIdAsync("cfg1", "ev"))!.State);
        Assert.Empty(await x.Links.ListAsync("cfg1"));
        Assert.Single(await x.Links.ListAsync("cfg1", includeDeleted: true));
        Assert.Single(await x.Links.ListByRecurringEventIdAsync("cfg1", "parent"));
        Assert.False(await x.Links.MarkDeletedAsync(Guid.NewGuid()));
    }

    [Theory]
    [EnabledDatabases]
    public async Task 同期結果を記録できる(DatabaseProvider provider)
    {
        var x = Open(provider);
        await x.Configs.CreateAsync(Settings());
        var link = await x.Links.CreateAsync(new NewEventLink("cfg1", "ev", 1, EventLinkOrigin.Google));
        var g = new DateTimeOffset(2026, 12, 2, 0, 0, 1, TimeSpan.Zero);
        var p = new DateTimeOffset(2026, 12, 2, 0, 0, 2, TimeSpan.Zero);

        Assert.True(await x.Links.RecordSyncAsync(link.Id, g, p, "h2"));

        var found = await x.Links.FindByGoogleEventIdAsync("cfg1", "ev");
        Assert.Equal(g, found!.GoogleUpdated);
        Assert.Equal(p, found.PleasanterUpdated);
        Assert.Equal("h2", found.ContentHash);
    }

    [Theory]
    [EnabledDatabases]
    public async Task 同期の状態を保存してsyncTokenを捨てられる(DatabaseProvider provider)
    {
        var x = Open(provider);
        await x.Configs.CreateAsync(Settings());
        var cursor = new DateTimeOffset(2026, 12, 3, 4, 5, 6, TimeSpan.Zero);

        await x.States.SaveGoogleSyncTokenAsync("cfg1", "token-1");
        await x.States.SavePleasanterCursorAsync("cfg1", cursor);
        var s = await x.States.GetAsync("cfg1");
        Assert.Equal("token-1", s!.GoogleSyncToken);
        Assert.Equal(cursor, s.LastPleasanterUpdated);
        Assert.NotNull(s.LastGoogleSyncAt);

        await x.States.ClearGoogleSyncTokenAsync("cfg1");
        Assert.Null((await x.States.GetAsync("cfg1"))!.GoogleSyncToken);
        Assert.False(await x.States.SaveGoogleSyncTokenAsync("none", "t"));
    }

    [Theory]
    [EnabledDatabases]
    public async Task 失敗は連続で数え_成功で戻る(DatabaseProvider provider)
    {
        var x = Open(provider);
        await x.Configs.CreateAsync(Settings());

        await x.States.RecordFailureAsync("cfg1", "boom");
        await x.States.RecordFailureAsync("cfg1", new string('x', 2000));
        var failed = await x.States.GetAsync("cfg1");
        Assert.Equal(2, failed!.ConsecutiveFailures);
        Assert.Equal("error", failed.LastStatus);
        Assert.Equal(SyncStateStore.MaxMessageLength, failed.LastMessage!.Length);

        await x.States.RecordSuccessAsync("cfg1");
        var ok = await x.States.GetAsync("cfg1");
        Assert.Equal(0, ok!.ConsecutiveFailures);
        Assert.Equal("ok", ok.LastStatus);
    }

    [Theory]
    [EnabledDatabases]
    public async Task 通知のトークンは照合され_平文は保管されない(DatabaseProvider provider)
    {
        var x = Open(provider);
        await x.Configs.CreateAsync(Settings());
        var token = WatchChannelStore.GenerateToken();
        await x.Channels.SaveAsync("cfg1", "ch1", "res1", token, DateTimeOffset.UtcNow.AddDays(7));

        Assert.NotNull(await x.Channels.FindVerifiedAsync("ch1", token));
        Assert.Null(await x.Channels.FindVerifiedAsync("ch1", token + "x"));
        Assert.Null(await x.Channels.FindVerifiedAsync("other", token));
        Assert.Null(await x.Channels.FindVerifiedAsync("ch1", ""));

        using var c = x.Factory.Create();
        var hash = c.QuerySingle<string>(SqlDialect.Format(provider, "SELECT [TokenHash] FROM [WatchChannels] WHERE [ConfigId] = 'cfg1'"));
        Assert.NotEqual(token, hash);
        Assert.DoesNotContain(token, hash);
    }

    [Theory]
    [EnabledDatabases]
    public async Task 期限切れの通知は照合に通らず_作り直しは置き換える_失効間近を列挙できる(DatabaseProvider provider)
    {
        var x = Open(provider);
        await x.Configs.CreateAsync(Settings());
        await x.Channels.SaveAsync("cfg1", "old", "r", "t1", DateTimeOffset.UtcNow.AddDays(-1));
        Assert.Null(await x.Channels.FindVerifiedAsync("old", "t1"));
        Assert.Single(await x.Channels.ListExpiringAsync(DateTimeOffset.UtcNow));

        await x.Channels.SaveAsync("cfg1", "new", "r2", "t2", DateTimeOffset.UtcNow.AddDays(7));
        Assert.Null(await x.Channels.FindVerifiedAsync("old", "t1"));
        Assert.NotNull(await x.Channels.FindVerifiedAsync("new", "t2"));
        Assert.Empty(await x.Channels.ListExpiringAsync(DateTimeOffset.UtcNow));
        Assert.Equal("new", (await x.Channels.GetAsync("cfg1"))!.ChannelId);
        Assert.True(await x.Channels.DeleteAsync("cfg1"));
    }

    private sealed class MutableTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Theory]
    [EnabledDatabases]
    public async Task 貸し出しは1つの持ち主だけが取れ_期限で空き_持ち主だけが延ばして返せる(DatabaseProvider provider)
    {
        var x = Open(provider);
        await x.Configs.CreateAsync(Settings());
        var clock = new MutableTime(new DateTimeOffset(2026, 12, 12, 0, 0, 0, TimeSpan.Zero));
        var states = new SyncStateStore(x.Factory, clock);
        var five = TimeSpan.FromMinutes(5);

        Assert.True(await states.TryAcquireLeaseAsync("cfg1", "A", five));
        Assert.False(await states.TryAcquireLeaseAsync("cfg1", "B", five));
        Assert.True(await states.TryAcquireLeaseAsync("cfg1", "A", five));

        // 持ち主でない者は、延ばせも返せもしない
        Assert.False(await states.RenewLeaseAsync("cfg1", "B", five));
        Assert.False(await states.ReleaseLeaseAsync("cfg1", "B"));
        Assert.False(await states.TryAcquireLeaseAsync("cfg1", "B", five));

        // 期限が切れると、他が取れる
        clock.Now += TimeSpan.FromMinutes(6);
        Assert.True(await states.TryAcquireLeaseAsync("cfg1", "B", five));
        Assert.False(await states.RenewLeaseAsync("cfg1", "A", five));

        // 返すと、すぐ他が取れる
        Assert.True(await states.ReleaseLeaseAsync("cfg1", "B"));
        Assert.True(await states.TryAcquireLeaseAsync("cfg1", "A", five));

        // 延ばすと、元の期限を過ぎても持ち続けられる
        clock.Now += TimeSpan.FromMinutes(4);
        Assert.True(await states.RenewLeaseAsync("cfg1", "A", five));
        clock.Now += TimeSpan.FromMinutes(4);
        Assert.False(await states.TryAcquireLeaseAsync("cfg1", "B", five));
    }

    [Theory]
    [EnabledDatabases]
    public async Task 貸し出しの取り合いでは_同時に取れるのは1人だけ(DatabaseProvider provider)
    {
        var x = Open(provider);
        await x.Configs.CreateAsync(Settings());

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            Task.Run(() => x.States.TryAcquireLeaseAsync("cfg1", $"owner{i}", TimeSpan.FromMinutes(5)))));

        Assert.Equal(1, results.Count(r => r));
    }
}
