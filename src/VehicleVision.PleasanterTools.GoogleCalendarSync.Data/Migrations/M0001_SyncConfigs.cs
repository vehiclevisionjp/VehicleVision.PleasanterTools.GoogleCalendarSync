using FluentMigrator;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Data.Migrations;

/// <summary>同期の設定（Google カレンダー 1 つ = 1 行）と、暗号化した認証情報。</summary>
/// <remarks>
/// <para>
/// <b>4 種の RDBMS で通じる型だけを使う。</b> ID は文字列、日時は <c>AsDateTime2</c>（UTC。<c>DbTime</c> を通す）、
/// 真偽は 0/1 の整数。
/// </para>
/// <para>
/// <c>GoogleCalendarKey</c> は、Google カレンダー ID を小文字にしたもの。<b>同じカレンダーを複数の設定に入れさせない</b>一意索引の対象。
/// 照合順序が RDBMS で違い（MySQL は区別する・SQL Server は区別しない）、大文字小文字を揃えてから保存することで、挙動を揃える。
/// </para>
/// </remarks>
[Migration(1, "同期の設定")]
public sealed class M0001_SyncConfigs : Migration
{
    public override void Up()
    {
        Create.Table("SyncConfigs")
            .WithColumn("Id").AsString(64).NotNullable().PrimaryKey()
            .WithColumn("SettingsJson").AsString(int.MaxValue).NotNullable()
            .WithColumn("GoogleCalendarKey").AsString(255).NotNullable()
            .WithColumn("GoogleCredentialCipher").AsString(int.MaxValue).Nullable()
            .WithColumn("PleasanterApiKeyCipher").AsString(int.MaxValue).Nullable()
            .WithColumn("PleasanterApiKeyHint").AsString(16).Nullable()
            .WithColumn("IsEnabled").AsInt32().NotNullable().WithDefaultValue(1)
            .WithColumn("CreatedAt").AsDateTime2().NotNullable()
            .WithColumn("UpdatedAt").AsDateTime2().NotNullable();

        Create.Index("IX_SyncConfigs_GoogleCalendarKey").OnTable("SyncConfigs").OnColumn("GoogleCalendarKey").Unique();

        // MySQL は AsString が utf8mb3 になる。表ごと utf8mb4 へ直し、照合順序は大文字小文字を区別するものを明示する
        IfDatabase("MySql").Execute.Sql(
            "ALTER TABLE `SyncConfigs` CONVERT TO CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_as_cs;");
    }

    public override void Down() => Delete.Table("SyncConfigs");
}
