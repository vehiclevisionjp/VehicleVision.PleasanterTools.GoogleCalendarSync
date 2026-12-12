using System.Globalization;
using System.Text.Json.Nodes;
using VehicleVision.PleasanterTools.DotNetClient;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Pleasanter;

/// <summary>
/// <see cref="IPleasanterRecordClient"/> の実装。DotNetClient の <see cref="PleasanterApiClient"/> を、
/// 同期に要る形（任意の列名の値・更新の差分取得）へ包む。
/// </summary>
/// <remarks>
/// <para>
/// <b>DotNetClient の型付きモデルを使わず、JSON で呼ぶ</b>（<see cref="PleasanterApiClient.PostJsonAsync"/>）。
/// 列は設定で任意に指定され、記録テーブル（<c>IssueApiModel</c>）と期限付きテーブル（<c>ResultApiModel</c>）で列の定義が違う
/// （<c>StartTime</c>・<c>CompletionTime</c> は記録テーブルだけ。Issue #28）ため、型に合わせるよりテーブルの種類を問わず書ける。
/// API キーは DotNetClient がリクエストの本文へ載せる（ヘッダ方式は無い）。このクラスはキーを扱わず、ログ・例外にも出さない。
/// </para>
/// <para>
/// 差分取得は <c>View.ColumnFilterHash["UpdatedTime"]</c> に <c>["yyyy/M/d H:m:s,"]</c>（以降）を指定し、<c>UpdatedTime</c> の昇順で並べる。
/// 比較は<b>秒単位</b>で、境界のレコードは重複して返りうる（呼び出し側は <c>EventLinks</c> の更新時刻・内容のハッシュで重複を捨てる）。
/// </para>
/// </remarks>
public sealed class PleasanterRecordClient(PleasanterApiClient client) : IPleasanterRecordClient
{
    private const string DateTimeFormat = "yyyy/M/d H:m:s";

    /// <inheritdoc />
    public async Task<PleasanterSiteInfo> GetSiteAsync(long siteId, CancellationToken cancellationToken = default)
    {
        var body = await SendAsync(Path(siteId, "getsite"), [], cancellationToken).ConfigureAwait(false);
        var data = body["Response"]?["Data"] as JsonObject
            ?? throw new PleasanterCallException(PleasanterErrorKind.Permanent, null, "GetSite の応答に Response.Data がありません。");
        return new PleasanterSiteInfo(siteId, data["ReferenceType"]?.GetValue<string>(), data);
    }

    /// <inheritdoc />
    public async Task<PleasanterRecordPage> ListUpdatedAsync(
        long siteId, DateTime? updatedSince, int offset, int pageSize, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);

        var view = new JsonObject
        {
            ["ColumnSorterHash"] = new JsonObject { ["UpdatedTime"] = "asc" },
        };
        if (updatedSince is { } since)
        {
            // 値は「JSON 配列の文字列」。"from," は from 以降（to が空）
            var range = new JsonArray(since.ToString(DateTimeFormat, CultureInfo.InvariantCulture) + ",");
            view["ColumnFilterHash"] = new JsonObject { ["UpdatedTime"] = range.ToJsonString() };
        }

        var request = new JsonObject { ["View"] = view, ["Offset"] = offset, ["PageSize"] = pageSize };
        var body = await SendAsync(Path(siteId, "get"), request, cancellationToken).ConfigureAwait(false);
        return ParsePage(body, offset, pageSize);
    }

    /// <inheritdoc />
    /// <remarks>
    /// レコードの ID を指した <c>get</c> は、一覧と同じ形の応答（<c>Response.Data[]</c>）で 1 件を返す
    /// （Pleasanter 1.5.11.0 の <c>IssueUtilities.GetByApi</c> が ID を絞り込みへ足す。実機は未確認）。
    /// 404 や、<c>Data</c> が空のときは <see langword="null"/>。
    /// </remarks>
    public async Task<PleasanterRecord?> GetAsync(long recordId, CancellationToken cancellationToken = default)
    {
        JsonNode body;
        try
        {
            body = await SendAsync(Path(recordId, "get"), [], cancellationToken).ConfigureAwait(false);
        }
        catch (PleasanterCallException ex) when (ex.StatusCode == 404)
        {
            return null;
        }

        var page = ParsePage(body, 0, 1);
        return page.Records.FirstOrDefault(r => r.Id == recordId);
    }

    private static PleasanterRecordPage ParsePage(JsonNode body, int offset, int pageSize)
    {
        var response = body["Response"] as JsonObject
            ?? throw new PleasanterCallException(PleasanterErrorKind.Permanent, null, "一覧の応答に Response がありません。");

        var records = new List<PleasanterRecord>();
        foreach (var item in response["Data"] as JsonArray ?? [])
        {
            if (item is JsonObject row && IdOf(row) is { } id)
            {
                records.Add(new PleasanterRecord(id, row));
            }
        }

        return new PleasanterRecordPage(
            records,
            response["Offset"]?.GetValue<int>() ?? offset,
            response["PageSize"]?.GetValue<int>() ?? pageSize,
            response["TotalCount"]?.GetValue<int>() ?? records.Count);
    }

    /// <inheritdoc />
    public async Task<long> CreateAsync(
        long siteId, IReadOnlyDictionary<string, JsonNode?> columns, CancellationToken cancellationToken = default)
    {
        var body = await SendAsync(Path(siteId, "create"), BuildBody(columns), cancellationToken).ConfigureAwait(false);
        return body["Id"]?.GetValue<long>()
            ?? throw new PleasanterCallException(PleasanterErrorKind.Permanent, null, "作成の応答にレコードの ID がありません。");
    }

    /// <inheritdoc />
    /// <remarks><b>存在しないレコードは、<see cref="PleasanterErrorKind.Permanent"/>・ステータス 404 の例外にそろえる</b>（<see cref="MissingAsRecordNotFoundAsync"/>）。</remarks>
    public async Task UpdateAsync(long recordId, IReadOnlyDictionary<string, JsonNode?> columns, CancellationToken cancellationToken = default)
    {
        try
        {
            await SendAsync(Path(recordId, "update"), BuildBody(columns), cancellationToken).ConfigureAwait(false);
        }
        catch (PleasanterCallException ex) when (ex.StatusCode is 403 or 404)
        {
            throw await MissingAsRecordNotFoundAsync(recordId, ex, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    /// <remarks><b>存在しないレコードは、<see cref="PleasanterErrorKind.Permanent"/>・ステータス 404 の例外にそろえる</b>（<see cref="MissingAsRecordNotFoundAsync"/>）。</remarks>
    public async Task DeleteAsync(long recordId, CancellationToken cancellationToken = default)
    {
        try
        {
            await SendAsync(Path(recordId, "delete"), [], cancellationToken).ConfigureAwait(false);
        }
        catch (PleasanterCallException ex) when (ex.StatusCode is 403 or 404)
        {
            throw await MissingAsRecordNotFoundAsync(recordId, ex, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// <b>Pleasanter は、存在しない ID の更新・削除を <c>403</c>（権限がありません）で返す</b>
    /// （1.5.11.0 を実機で確認。取得は <c>404</c>）。権限が無いのか、既に無いのかを見分けるため、取得して確かめる。
    /// 無ければ <c>404</c> の例外、あれば元の例外（本当に権限が無い）を返す。
    /// </summary>
    private async Task<PleasanterCallException> MissingAsRecordNotFoundAsync(
        long recordId, PleasanterCallException original, CancellationToken cancellationToken)
    {
        if (original.StatusCode == 404 || await GetAsync(recordId, cancellationToken).ConfigureAwait(false) is null)
        {
            return new PleasanterCallException(PleasanterErrorKind.Permanent, 404, "指定されたレコードは見つかりませんでした。");
        }

        return original;
    }

    /// <summary>列名 → 値を、API の本文（標準の列は直下、拡張列は <c>ClassHash</c> などの辞書）へ並べる。</summary>
    internal static JsonObject BuildBody(IReadOnlyDictionary<string, JsonNode?> columns)
    {
        var body = new JsonObject();
        foreach (var (column, value) in columns)
        {
            var target = body;
            if (PleasanterColumns.HashOf(column) is { } hash)
            {
                if (body[hash] is not JsonObject dictionary)
                {
                    dictionary = [];
                    body[hash] = dictionary;
                }

                target = dictionary;
            }

            target[column] = value?.DeepClone();
        }

        return body;
    }

    private static string Path(long id, string action) => $"api/items/{id.ToString(CultureInfo.InvariantCulture)}/{action}";

    private static long? IdOf(JsonObject row) =>
        (row["IssueId"] ?? row["ResultId"])?.GetValue<long>();

    private async Task<JsonNode> SendAsync(string path, JsonObject request, CancellationToken cancellationToken)
    {
        PleasanterResponse response;
        try
        {
            response = await client.PostJsonAsync(path, request, cancellationToken).ConfigureAwait(false);
        }
        catch (PleasanterVersionNotSupportedException ex)
        {
            throw new PleasanterCallException(PleasanterErrorKind.Permanent, null, ex.Message);
        }

        if (!response.IsSuccess)
        {
            // 例外の文言は応答のメッセージだけ。リクエスト（API キーを含む）は載せない
            throw new PleasanterCallException(
                response.ErrorKind, response.ApplicationStatusCode ?? response.StatusCode,
                response.Message ?? "Pleasanter の呼び出しに失敗しました。", response.RetryAfter);
        }

        return response.Body ?? new JsonObject();
    }
}
