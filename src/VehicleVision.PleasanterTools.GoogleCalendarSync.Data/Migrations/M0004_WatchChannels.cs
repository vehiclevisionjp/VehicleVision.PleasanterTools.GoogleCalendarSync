using FluentMigrator;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Data.Migrations;

/// <summary>Google の通知（<c>events.watch</c>）のチャンネル。1 つの設定に 1 つ。</summary>
/// <remarks>
/// 通知の検証に使うトークンは、SHA-256 だけを保管する（平文は置かない）。チャンネルは約 1 週間で失効するので、
/// 期限前に作り直す（<c>ExpiresAt</c>）。
/// </remarks>
[Migration(4, "通知のチャンネル")]
public sealed class M0004_WatchChannels : Migration
{
    public override void Up()
    {
        Columns(IfDatabase(p => !p.StartsWith("MySql", StringComparison.OrdinalIgnoreCase)).Create.Table("WatchChannels"), withForeignKey: true);
        Columns(IfDatabase("MySql").Create.Table("WatchChannels"), withForeignKey: false);

        Create.Index("UX_WatchChannels_ChannelId").OnTable("WatchChannels").OnColumn("ChannelId").Unique();

        IfDatabase("MySql").Execute.Sql(
            "ALTER TABLE `WatchChannels` CONVERT TO CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_as_cs;");

        IfDatabase("MySql").Create.ForeignKey("FK_WatchChannels_SyncConfigs")
            .FromTable("WatchChannels").ForeignColumn("ConfigId")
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
            configId.ForeignKey("FK_WatchChannels_SyncConfigs", "SyncConfigs", "Id").OnDelete(System.Data.Rule.Cascade);
        }

        table.WithColumn("ChannelId").AsString(64).NotNullable();
        table.WithColumn("ResourceId").AsString(255).NotNullable();
        table.WithColumn("TokenHash").AsString(64).NotNullable();
        table.WithColumn("ExpiresAt").AsDateTime2().NotNullable();
        table.WithColumn("CreatedAt").AsDateTime2().NotNullable();
    }

    public override void Down() => Delete.Table("WatchChannels");
}
