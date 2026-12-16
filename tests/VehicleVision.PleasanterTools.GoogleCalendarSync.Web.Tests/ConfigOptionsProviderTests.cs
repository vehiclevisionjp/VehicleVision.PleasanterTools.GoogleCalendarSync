using VehicleVision.PleasanterTools.Core.Data;
using VehicleVision.PleasanterTools.Core.Security;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Data;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Tests;

/// <summary>
/// 設定ごとの Pleasanter の接続設定（Issue #86）。DotNetClient 0.6.0 以降、空白だけの API キーは通信の前に
/// <see cref="ArgumentException"/> になるので、その前に本ツールの文言で止めることを確かめる。DB は SQLite の実物。
/// </summary>
public sealed class ConfigOptionsProviderTests : IDisposable
{
    private const string BaseUrl = "https://pleasanter.example.com";
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"gcsync-options-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    private async Task<SyncConfigStore> StoreAsync(string? apiKey)
    {
        var cs = $"Data Source={_path};Pooling=False";
        GoogleCalendarSyncDatabase.Instance.Migrator.MigrateUp(DatabaseProvider.Sqlite, cs);
        var configs = new SyncConfigStore(
            new DbConnectionFactory(DatabaseProvider.Sqlite, cs), new SecretProtector(SecretProtector.GenerateKey()));
        await configs.CreateAsync(Settings(), pleasanterApiKey: apiKey);
        return configs;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task 未登録や空白だけの_API_キーは_通信の前に止める(string? apiKey)
    {
        var provider = new SyncComposer.ConfigOptionsProvider(await StoreAsync(apiKey), "cfg1", BaseUrl, allowInsecureHttp: false);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetAsync(CancellationToken.None));
        Assert.DoesNotContain(apiKey ?? "\0", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 登録した_API_キーで_接続設定を返す()
    {
        var key = new string('k', 40);
        var provider = new SyncComposer.ConfigOptionsProvider(await StoreAsync(key), "cfg1", BaseUrl, allowInsecureHttp: false);

        var options = await provider.GetAsync(CancellationToken.None);

        Assert.Equal(key, options.ApiKey);
        Assert.Equal(BaseUrl, options.BaseUrl);
        Assert.Null(options.AuthenticationCookie);
    }

    private static SyncSettings Settings() => new()
    {
        Id = "cfg1",
        SiteId = 100,
        GoogleCalendarId = "team@example.com",
        ApiKeyUserTimeZoneId = "Asia/Tokyo",
        Delete = DeleteMode.Physical,
        Recurrence = new RecurrenceSettings { Mode = RecurrenceMode.Expand },
        Direction = SyncDirection.Both,
        Mapping = new ColumnMapping { Location = "ClassA" },
    };
}
