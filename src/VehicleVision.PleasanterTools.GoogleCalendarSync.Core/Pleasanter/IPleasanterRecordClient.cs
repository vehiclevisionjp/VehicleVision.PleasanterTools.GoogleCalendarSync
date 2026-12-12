using System.Text.Json.Nodes;
using VehicleVision.PleasanterTools.DotNetClient;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Pleasanter;

/// <summary>
/// 同期が使う Pleasanter の操作。<b>失敗は <see cref="PleasanterCallException"/></b>（分類・再試行までの待ち時間を持つ）。
/// 同期の本体はこの型だけに依存し、通信なしでテストできる。
/// </summary>
public interface IPleasanterRecordClient
{
    /// <summary>サイトの定義を取る（<c>GetSite</c>）。</summary>
    Task<PleasanterSiteInfo> GetSiteAsync(long siteId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 更新が <paramref name="updatedSince"/> 以降のレコードを、<b>更新の古い順</b>に 1 ページ取る。
    /// </summary>
    /// <param name="siteId">サイトの ID。</param>
    /// <param name="updatedSince">この日時（<b>API キー利用者のタイムゾーンの壁時計</b>）以降。<see langword="null"/> なら全件。</param>
    /// <param name="offset">開始位置。</param>
    /// <param name="pageSize">ページの大きさ（サーバーの上限を超えない）。</param>
    /// <param name="cancellationToken">取り消し。</param>
    Task<PleasanterRecordPage> ListUpdatedAsync(
        long siteId, DateTime? updatedSince, int offset, int pageSize, CancellationToken cancellationToken = default);

    /// <summary>レコードを 1 件取る。<b>無ければ <see langword="null"/></b>（物理削除された場合など）。</summary>
    Task<PleasanterRecord?> GetAsync(long recordId, CancellationToken cancellationToken = default);

    /// <summary>レコードを作る。<paramref name="columns"/> は列名 → 値（<see langword="null"/> は空に設定）。作ったレコードの ID を返す。</summary>
    Task<long> CreateAsync(long siteId, IReadOnlyDictionary<string, JsonNode?> columns, CancellationToken cancellationToken = default);

    /// <summary>レコードを更新する。<paramref name="columns"/> に無い列は変えない。</summary>
    Task UpdateAsync(long recordId, IReadOnlyDictionary<string, JsonNode?> columns, CancellationToken cancellationToken = default);

    /// <summary>レコードを物理削除する（ごみ箱へ移さず消える。論理削除は <see cref="UpdateAsync"/> で列を変える）。</summary>
    Task DeleteAsync(long recordId, CancellationToken cancellationToken = default);
}

/// <summary>Pleasanter の呼び出しの失敗。<b>メッセージに API キーは入らない。</b></summary>
public sealed class PleasanterCallException(
    PleasanterErrorKind kind, int? statusCode, string message, TimeSpan? retryAfter = null)
    : Exception(message)
{
    /// <summary>失敗の分類。再試行してよいのは <see cref="PleasanterErrorKind.Transient"/>。</summary>
    public PleasanterErrorKind Kind { get; } = kind;

    /// <summary>HTTP のステータス。応答が無ければ <see langword="null"/>。</summary>
    public int? StatusCode { get; } = statusCode;

    /// <summary>サーバーが示した再試行までの待ち時間（<c>Retry-After</c>）。</summary>
    public TimeSpan? RetryAfter { get; } = retryAfter;

    /// <summary>再試行すれば成功しうるか。</summary>
    public bool IsTransient => Kind == PleasanterErrorKind.Transient;
}
