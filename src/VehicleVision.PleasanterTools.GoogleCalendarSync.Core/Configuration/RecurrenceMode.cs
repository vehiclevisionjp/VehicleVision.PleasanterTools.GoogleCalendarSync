namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;

/// <summary>Google の定期イベントの取り込み方。Pleasanter のレコードは繰り返しを持てない。</summary>
public enum RecurrenceMode
{
    /// <summary>期間内の各回を 1 回 1 レコードへ展開して取り込む（既定）。</summary>
    Expand,

    /// <summary>定期イベントは同期しない。</summary>
    Ignore,
}

/// <summary>定期イベント由来のレコードを Pleasanter で変更したときの、Google への書き戻し。</summary>
public enum RecurrenceWriteBack
{
    /// <summary>その回だけの変更として送る（既定）。シリーズ全体の変更は Pleasanter からはできない。</summary>
    InstanceOnly,

    /// <summary>読み取り専用。Pleasanter 側の変更は送らない。</summary>
    None,
}

/// <summary>日付列の終日・時間指定の判定方法。</summary>
public enum AllDayMode
{
    /// <summary><c>GetSite</c> の列の書式（日付のみ / 日付と時刻）から判定する（既定）。</summary>
    Auto,

    /// <summary>常に終日として扱う。</summary>
    Always,

    /// <summary>常に時間指定として扱う。</summary>
    Never,
}

/// <summary>Google 側で予定が削除されたときの、Pleasanter のレコードの扱い。逆方向も同じ方式に従う。</summary>
public enum DeleteMode
{
    /// <summary>レコードを削除する。</summary>
    Physical,

    /// <summary>状況などの列を変更して残す。対象の列と値は <see cref="SyncSettings.LogicalDelete"/> で指定する。</summary>
    Logical,
}
