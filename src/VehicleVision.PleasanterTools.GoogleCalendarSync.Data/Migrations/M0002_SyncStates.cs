using FluentMigrator;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Data.Migrations;

/// <summary>設定ごとの同期の状態（<c>syncToken</c>・最後の同期・失敗の回数）。</summary>
[Migration(2, "同期の状態")]
public sealed class M0002_SyncStates : Migration
{
    public override void Up()
    {
        Columns(IfDatabase(p => !p.StartsWith("MySql", StringComparison.OrdinalIgnoreCase)).Create.Table("SyncStates"), withForeignKey: true);
        Columns(IfDatabase("MySql").Create.Table("SyncStates"), withForeignKey: false);

        IfDatabase("MySql").Execute.Sql(
            "ALTER TABLE `SyncStates` CONVERT TO CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_as_cs;");

        IfDatabase("MySql").Create.ForeignKey("FK_SyncStates_SyncConfigs")
            .FromTable("SyncStates").ForeignColumn("ConfigId")
            .ToTable("SyncConfigs").PrimaryColumn("Id").OnDelete(System.Data.Rule.Cascade);
    }

    /// <summary>
    /// 表を作る。<b>MySQL は、外部キーを表の作成と同時に付けない。</b>
    /// <c>AsString</c> が utf8mb3 になり、utf8mb4 へ直した親（<c>SyncConfigs</c>）と列の文字集合が食い違って
    /// 「Referencing column ... are incompatible」になるため、文字集合を直したあとで付ける。
    /// </summary>
    private static void Columns(FluentMigrator.Builders.Create.Table.ICreateTableWithColumnSyntax table, bool withForeignKey)
    {
        var configId = table.WithColumn("ConfigId").AsString(64).NotNullable().PrimaryKey();
        if (withForeignKey)
        {
            configId.ForeignKey("FK_SyncStates_SyncConfigs", "SyncConfigs", "Id").OnDelete(System.Data.Rule.Cascade);
        }

        table.WithColumn("GoogleSyncToken").AsString(2000).Nullable();
        table.WithColumn("LastGoogleSyncAt").AsDateTime2().Nullable();
        table.WithColumn("LastPleasanterUpdated").AsDateTime2().Nullable();
        table.WithColumn("LastPleasanterSyncAt").AsDateTime2().Nullable();
        table.WithColumn("LastStatus").AsString(32).Nullable();
        table.WithColumn("LastMessage").AsString(500).Nullable();
        table.WithColumn("ConsecutiveFailures").AsInt32().NotNullable().WithDefaultValue(0);
    }

    public override void Down() => Delete.Table("SyncStates");
}
