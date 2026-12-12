using FluentMigrator;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Data.Migrations;

/// <summary>複数台で動かすときの二重実行の防止（設定ごとの貸し出し。持ち主と期限）。</summary>
[Migration(5, "同期の貸し出し")]
public sealed class M0005_SyncStateLeases : Migration
{
    public override void Up()
    {
        Alter.Table("SyncStates").AddColumn("LeaseOwner").AsString(64).Nullable();
        Alter.Table("SyncStates").AddColumn("LeaseExpiresAt").AsDateTime2().Nullable();
    }

    public override void Down()
    {
        Delete.Column("LeaseOwner").FromTable("SyncStates");
        Delete.Column("LeaseExpiresAt").FromTable("SyncStates");
    }
}
