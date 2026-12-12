using System.Reflection;
using Xunit.Sdk;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Data;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Data.Tests;

/// <summary>
/// 結合テストの対象 RDBMS。<b>SQLite は常に流す。</b>他は接続文字列の環境変数があるときだけ流す。
/// </summary>
/// <remarks>
/// ⚠️ 環境変数を設定していないと、その RDBMS のテストは何も流れずに緑になる。その緑を「通った」と読まないこと。
/// CI は <c>GOOGLECALENDARSYNC_REQUIRE_ALL_RDBMS=1</c> を設定し、未設定の RDBMS があれば
/// <see cref="DatabaseFixtureTests.CIでは全RDBMSが設定されている"/> を落とす。
/// </remarks>
public static class TestDatabases
{
    public const string RequireAllKey = "GOOGLECALENDARSYNC_REQUIRE_ALL_RDBMS";

    /// <summary>共有の DB の表を触るテストクラスを直列にする xUnit のコレクション名。</summary>
    public const string CollectionName = "RDBMS";

    public static string? ConnectionString(DatabaseProvider provider) => provider switch
    {
        DatabaseProvider.Sqlite => null,
        DatabaseProvider.SqlServer => Environment.GetEnvironmentVariable("GOOGLECALENDARSYNC_TEST_SQLSERVER"),
        DatabaseProvider.PostgreSql => Environment.GetEnvironmentVariable("GOOGLECALENDARSYNC_TEST_POSTGRESQL"),
        DatabaseProvider.MySql => Environment.GetEnvironmentVariable("GOOGLECALENDARSYNC_TEST_MYSQL"),
        _ => throw new NotSupportedException(),
    };

    public static bool IsEnabled(DatabaseProvider provider) =>
        provider is DatabaseProvider.Sqlite || !string.IsNullOrWhiteSpace(ConnectionString(provider));

    private static readonly object MigrationLock = new();

    public static void Migrate(DatabaseProvider provider, string connectionString)
    {
        lock (MigrationLock)
        {
            GoogleCalendarSyncDatabase.Instance.Migrator.MigrateUp(provider, connectionString);
        }
    }
}

/// <summary>設定された RDBMS だけをテストの引数に流す。</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class EnabledDatabasesAttribute : DataAttribute
{
    public override IEnumerable<object[]> GetData(MethodInfo testMethod) =>
        Enum.GetValues<DatabaseProvider>().Where(TestDatabases.IsEnabled).Select(p => new object[] { p });
}
