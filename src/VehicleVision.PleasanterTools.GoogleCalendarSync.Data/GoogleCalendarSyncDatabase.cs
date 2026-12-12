using System.Runtime.CompilerServices;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Data;

/// <summary>
/// このアプリの DB。名前（設定名・ファイル名・ロック名）は、アプリ ID から Core.Data の <see cref="AppDatabase"/> が
/// 規約で導く。<b>ここに手書きしない。</b>
/// </summary>
public static class GoogleCalendarSyncDatabase
{
    /// <summary>アプリ ID から導いた DB の名前と、マイグレーション・接続文字列の解決・暗号化検査。</summary>
    public static AppDatabase Instance { get; } =
        new("googlecalendarsync", typeof(GoogleCalendarSyncDatabase).Assembly);

    /// <summary>
    /// アセンブリの読み込み時に <see cref="Instance"/> を作る（SQLite のモデル型の登録が、必ず先に済む）。
    /// </summary>
    // CA2255 は「ライブラリでの [ModuleInitializer]」への注意。ここは再利用するライブラリではなく、このアプリのデータ層。
    // ストアを、このクラスを経由せずに作る試験や呼び出しもあるため、アセンブリの読み込み時に必ず通る経路が要る
#pragma warning disable CA2255
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Initialize() => _ = Instance;
}
