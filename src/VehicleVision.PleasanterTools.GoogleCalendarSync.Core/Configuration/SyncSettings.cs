namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;

/// <summary>
/// 同期の設定。<b>Google カレンダー 1 つにつき 1 つ</b>で、1 つの Pleasanter サイトと結ぶ。
/// </summary>
/// <remarks>
/// 認証情報（Google の鍵・Pleasanter の API キー）はここへ持たない。DB へ暗号化して保存する（別の Issue）。
/// </remarks>
public sealed record SyncSettings
{
    /// <summary>設定の ID。設定ごとの状態（<c>syncToken</c>・ID 対応表）の鍵になる。</summary>
    public string Id { get; init; } = "";

    /// <summary>結ぶ Pleasanter のサイト ID。</summary>
    public long SiteId { get; init; }

    /// <summary>結ぶ Google カレンダーの ID。同じカレンダーを複数の設定に入れない。</summary>
    public string GoogleCalendarId { get; init; } = "";

    /// <summary>
    /// Pleasanter の API キー利用者の <c>TimeZone</c>（IANA 名または Windows 名。例: <c>Asia/Tokyo</c>）。
    /// Pleasanter は日時を<b>この利用者のタイムゾーンの壁時計</b>で返し、受け取る（<c>Z</c> などの表記は飾り）。
    /// <b>API キー利用者の <c>TimeZone</c> と一致させ、運用開始後に変えない。</b>
    /// </summary>
    public string ApiKeyUserTimeZoneId { get; init; } = "";

    /// <summary>同期の向き。</summary>
    public SyncDirection Direction { get; init; } = SyncDirection.Both;

    /// <summary>Google 側の変更の検知方式。</summary>
    public DetectionSettings Detection { get; init; } = new();

    /// <summary>定期イベントの扱い。</summary>
    public RecurrenceSettings Recurrence { get; init; } = new();

    /// <summary>Pleasanter の列と予定の項目の対応。</summary>
    public ColumnMapping Mapping { get; init; } = new();

    /// <summary>終日・時間指定の判定。</summary>
    public AllDayMode AllDay { get; init; } = AllDayMode.Auto;

    /// <summary>削除の方式。</summary>
    public DeleteMode Delete { get; init; } = DeleteMode.Logical;

    /// <summary><see cref="DeleteMode.Logical"/> のときに変更する列と値。</summary>
    public LogicalDeleteSettings? LogicalDelete { get; init; }
}

/// <summary>検知方式の設定。</summary>
public sealed record DetectionSettings
{
    /// <summary>既定のポーリング間隔（秒）。</summary>
    public const int DefaultIntervalSeconds = 60;

    /// <summary>ポーリング間隔の下限（秒）。これより短いと Google の割り当てを使い切りやすい。</summary>
    public const int MinIntervalSeconds = 10;

    /// <summary>検知方式。</summary>
    public DetectionMode Mode { get; init; } = DetectionMode.Polling;

    /// <summary>ポーリングの間隔（秒）。<see cref="DetectionMode.Webhook"/> では取りこぼしの保険の間隔になる。</summary>
    public int IntervalSeconds { get; init; } = DefaultIntervalSeconds;
}

/// <summary>定期イベントの設定。</summary>
public sealed record RecurrenceSettings
{
    /// <summary>既定の過去側の期間（日）。</summary>
    public const int DefaultWindowPastDays = 30;

    /// <summary>既定の未来側の期間（日）。</summary>
    public const int DefaultWindowFutureDays = 365;

    /// <summary>取り込み方。</summary>
    public RecurrenceMode Mode { get; init; } = RecurrenceMode.Expand;

    /// <summary>展開する期間の、今日より過去の日数。</summary>
    public int WindowPastDays { get; init; } = DefaultWindowPastDays;

    /// <summary>展開する期間の、今日より未来の日数。</summary>
    public int WindowFutureDays { get; init; } = DefaultWindowFutureDays;

    /// <summary>Pleasanter から Google への書き戻し。</summary>
    public RecurrenceWriteBack WriteBack { get; init; } = RecurrenceWriteBack.InstanceOnly;
}

/// <summary>Pleasanter の列と予定の項目の対応。列名は <c>StartTime</c>・<c>Title</c>・<c>DateA</c>・<c>ClassA</c> など Pleasanter の列名。</summary>
public sealed record ColumnMapping
{
    /// <summary>開始の列。<c>StartTime</c>（期限付きテーブルのみ）、<c>DateA</c>〜<c>DateZ</c>、<c>Date001</c>〜<c>Date999</c>。</summary>
    public string From { get; init; } = "StartTime";

    /// <summary>終了の列。<c>CompletionTime</c>（期限付きテーブルのみ）、<c>DateA</c>〜<c>DateZ</c>、<c>Date001</c>〜<c>Date999</c>。</summary>
    public string To { get; init; } = "CompletionTime";

    /// <summary>タイトルの列。</summary>
    public string Title { get; init; } = "Title";

    /// <summary>説明の列。省略すると同期しない。</summary>
    public string? Description { get; init; } = "Body";

    /// <summary>場所の列。省略すると同期しない。</summary>
    public string? Location { get; init; }

    /// <summary>
    /// 定期の各回に、親の ID（<c>recurringEventId</c>）を書く列。省略すると書かない。
    /// 定期由来のレコードを見分けるための印で、単発の予定には書かない（空のまま）。分類項目（<c>ClassA</c> など）を想定する。
    /// </summary>
    public string? RecurringEventId { get; init; }
}

/// <summary>論理削除で変更する列と値。</summary>
public sealed record LogicalDeleteSettings
{
    /// <summary>変更する列（状況の <c>Status</c> や分類項目など）。</summary>
    public string Column { get; init; } = "";

    /// <summary>削除されたことを表す値。</summary>
    public string Value { get; init; } = "";
}
