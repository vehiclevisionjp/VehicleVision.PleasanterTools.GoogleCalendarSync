namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Data;

/// <summary>対応がどちらで作られたか。</summary>
public enum EventLinkOrigin
{
    /// <summary>Google のイベントから作られた。</summary>
    Google,

    /// <summary>Pleasanter のレコードから作られた。</summary>
    Pleasanter,
}

/// <summary>対応の状態。</summary>
public enum EventLinkState
{
    /// <summary>有効。</summary>
    Active,

    /// <summary>削除済み（論理削除）。物理削除でも、対応表は残す。</summary>
    Deleted,
}

/// <summary>Google のイベント ID と Pleasanter の <c>ReferenceId</c> の対応 1 件。</summary>
/// <param name="Id">対応表の行の ID。</param>
/// <param name="ConfigId">設定の ID。</param>
/// <param name="GoogleEventId">Google のイベント ID。定期イベントは、その回の ID（<c>親ID_開始時刻</c>）。</param>
/// <param name="PleasanterReferenceId">Pleasanter のレコード ID（<c>ReferenceId</c>）。</param>
/// <param name="RecurringEventId">定期の親の ID。単発は <see langword="null"/>。</param>
/// <param name="Origin">作成元。</param>
/// <param name="GoogleUpdated">最後に同期した時点の、Google 側の更新時刻（UTC）。<b>秒未満は保持しない</b>（<c>DbTime</c>）。</param>
/// <param name="PleasanterUpdated">最後に同期した時点の、Pleasanter 側の更新時刻（UTC）。秒未満は保持しない。</param>
/// <param name="ContentHash">最後に同期した内容のハッシュ。自分の反映が戻ってきたかの判定に使う。</param>
/// <param name="State">状態。</param>
/// <param name="LastSyncedAt">最後に同期した時刻。</param>
/// <param name="CreatedAt">作成時刻。</param>
public sealed record EventLink(
    Guid Id,
    string ConfigId,
    string GoogleEventId,
    long PleasanterReferenceId,
    string? RecurringEventId,
    EventLinkOrigin Origin,
    DateTimeOffset? GoogleUpdated,
    DateTimeOffset? PleasanterUpdated,
    string? ContentHash,
    EventLinkState State,
    DateTimeOffset? LastSyncedAt,
    DateTimeOffset CreatedAt);

/// <summary>対応を新しく作る入力。</summary>
public sealed record NewEventLink(
    string ConfigId,
    string GoogleEventId,
    long PleasanterReferenceId,
    EventLinkOrigin Origin,
    string? RecurringEventId = null,
    DateTimeOffset? GoogleUpdated = null,
    DateTimeOffset? PleasanterUpdated = null,
    string? ContentHash = null);

/// <summary>同じ設定の中で、Google のイベント ID か Pleasanter の <c>ReferenceId</c> が、既に別の対応にある。</summary>
public sealed class EventLinkConflictException(string message) : InvalidOperationException(message);
