using FluentMigrator;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Data.Migrations;

/// <summary>Google のイベント ID と Pleasanter の <c>ReferenceId</c> の対応表。</summary>
/// <remarks>
/// <para>
/// <b>同期の中心になる表。</b> Pleasanter の列へ ID を埋めるだけに頼らない（列を消された・書き換えられたときに壊れるため）。
/// 定期イベントは、各回の ID（<c>親ID_開始時刻</c>）で 1 行ずつ持つ。
/// </para>
/// <para>
/// <c>GoogleEventId</c> は 255 文字までにする。一意索引の長さの上限（MySQL は utf8mb4 で 3072 バイト、
/// SQL Server は 900 バイト）に収めるため。Google が生成する ID と、その各回の ID は 255 文字に収まる。
/// </para>
/// </remarks>
[Migration(3, "イベントの対応表")]
public sealed class M0003_EventLinks : Migration
{
    public override void Up()
    {
        Columns(IfDatabase(p => !p.StartsWith("MySql", StringComparison.OrdinalIgnoreCase)).Create.Table("EventLinks"), withForeignKey: true);
        Columns(IfDatabase("MySql").Create.Table("EventLinks"), withForeignKey: false);

        Create.Index("UX_EventLinks_Config_GoogleEventId").OnTable("EventLinks")
            .OnColumn("ConfigId").Ascending().OnColumn("GoogleEventId").Ascending().WithOptions().Unique();
        Create.Index("UX_EventLinks_Config_ReferenceId").OnTable("EventLinks")
            .OnColumn("ConfigId").Ascending().OnColumn("PleasanterReferenceId").Ascending().WithOptions().Unique();
        Create.Index("IX_EventLinks_Config_RecurringEventId").OnTable("EventLinks")
            .OnColumn("ConfigId").Ascending().OnColumn("RecurringEventId").Ascending();

        IfDatabase("MySql").Execute.Sql(
            "ALTER TABLE `EventLinks` CONVERT TO CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_as_cs;");

        IfDatabase("MySql").Create.ForeignKey("FK_EventLinks_SyncConfigs")
            .FromTable("EventLinks").ForeignColumn("ConfigId")
            .ToTable("SyncConfigs").PrimaryColumn("Id").OnDelete(System.Data.Rule.Cascade);
    }

    /// <summary>
    /// 表を作る。<b>MySQL は、外部キーを表の作成と同時に付けない。</b>
    /// <c>AsString</c> が utf8mb3 になり、utf8mb4 へ直した親（<c>SyncConfigs</c>）と列の文字集合が食い違って
    /// 「Referencing column ... are incompatible」になるため、文字集合を直したあとで付ける。
    /// </summary>
    private static void Columns(FluentMigrator.Builders.Create.Table.ICreateTableWithColumnSyntax table, bool withForeignKey)
    {
        table.WithColumn("Id").AsString(36).NotNullable().PrimaryKey();
        var configId = table.WithColumn("ConfigId").AsString(64).NotNullable();
        if (withForeignKey)
        {
            configId.ForeignKey("FK_EventLinks_SyncConfigs", "SyncConfigs", "Id").OnDelete(System.Data.Rule.Cascade);
        }

        table.WithColumn("GoogleEventId").AsString(255).NotNullable();
        table.WithColumn("PleasanterReferenceId").AsInt64().NotNullable();
        table.WithColumn("RecurringEventId").AsString(255).Nullable();
        table.WithColumn("Origin").AsString(16).NotNullable();
        table.WithColumn("GoogleUpdated").AsDateTime2().Nullable();
        table.WithColumn("PleasanterUpdated").AsDateTime2().Nullable();
        table.WithColumn("ContentHash").AsString(64).Nullable();
        table.WithColumn("State").AsString(16).NotNullable();
        table.WithColumn("LastSyncedAt").AsDateTime2().Nullable();
        table.WithColumn("CreatedAt").AsDateTime2().NotNullable();
    }

    public override void Down() => Delete.Table("EventLinks");
}
