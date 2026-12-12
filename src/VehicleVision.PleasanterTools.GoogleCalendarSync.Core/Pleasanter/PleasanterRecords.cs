using System.Text.Json.Nodes;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Pleasanter;

/// <summary>Pleasanter のレコード 1 件（API の応答の 1 要素）。</summary>
/// <remarks>
/// 列の値は <see cref="Get"/> で読む。拡張列（<c>ClassA</c>・<c>DateA</c>・<c>Date001</c>・<c>DescriptionA</c> など）は、
/// API の応答では <c>ClassHash</c>・<c>DateHash</c> などの辞書に入る場合と、直下の項目に入る場合がある。どちらも同じ呼び方で読めるようにしている。
/// 日時は<b>文字列のまま</b>返す（API キー利用者のタイムゾーンの壁時計。解釈は日時の変換が受け持つ）。
/// </remarks>
public sealed class PleasanterRecord(long id, JsonObject data)
{
    /// <summary>レコードの ID（<c>ReferenceId</c>。<c>IssueId</c> / <c>ResultId</c>）。</summary>
    public long Id { get; } = id;

    /// <summary>応答の要素そのもの。</summary>
    public JsonObject Data { get; } = data;

    /// <summary>最終更新（<c>UpdatedTime</c>）の文字列。無ければ <see langword="null"/>。</summary>
    public string? UpdatedTime => Get("UpdatedTime");

    /// <summary>列の値を文字列で返す。無い・<see langword="null"/> なら <see langword="null"/>。</summary>
    public string? Get(string column)
    {
        ArgumentException.ThrowIfNullOrEmpty(column);
        if (PleasanterColumns.HashOf(column) is { } hash &&
            Data[hash] is JsonObject dictionary &&
            dictionary[column] is { } nested)
        {
            return Text(nested);
        }

        return Data[column] is { } direct ? Text(direct) : null;
    }

    private static string? Text(JsonNode node) => node switch
    {
        JsonValue value when value.TryGetValue<string>(out var text) => text,
        JsonValue => node.ToJsonString().Trim('"'),
        _ => node.ToJsonString(),
    };
}

/// <summary>列の名前から、書き込み・読み取りでの置き場を決める。</summary>
public static class PleasanterColumns
{
    private static readonly (string Prefix, string Hash)[] Groups =
    [
        ("Class", "ClassHash"),
        ("Num", "NumHash"),
        ("Date", "DateHash"),
        ("Description", "DescriptionHash"),
        ("Check", "CheckHash"),
    ];

    /// <summary>
    /// 拡張列なら、置き場の辞書の名前（<c>DateA</c> → <c>DateHash</c>）。標準の列（<c>Title</c>・<c>StartTime</c> など）は <see langword="null"/>。
    /// </summary>
    /// <remarks>
    /// 拡張列は「接頭辞 + <c>A</c>〜<c>Z</c> または 3 桁の数字」。<c>Date</c> だけは <c>Date001</c>〜<c>Date999</c> もありうる（Issue #28）。
    /// <c>Description</c> などで始まる標準の列と取り違えないよう、接尾辞を確かめる。
    /// </remarks>
    public static string? HashOf(string column)
    {
        foreach (var (prefix, hash) in Groups)
        {
            if (!column.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            var suffix = column.AsSpan(prefix.Length);
            if (suffix.Length == 1 && suffix[0] is >= 'A' and <= 'Z')
            {
                return hash;
            }

            if (suffix.Length == 3 && IsDigits(suffix))
            {
                return hash;
            }
        }

        return null;
    }

    private static bool IsDigits(ReadOnlySpan<char> text)
    {
        foreach (var c in text)
        {
            if (c is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>一覧の 1 ページ。</summary>
/// <param name="Records">取得したレコード。</param>
/// <param name="Offset">このページの開始位置。</param>
/// <param name="PageSize">サーバーが使ったページの大きさ（指定より小さくなることがある）。</param>
/// <param name="TotalCount">条件に合う総数。</param>
public sealed record PleasanterRecordPage(IReadOnlyList<PleasanterRecord> Records, int Offset, int PageSize, int TotalCount)
{
    /// <summary>次のページがあるか。</summary>
    public bool HasMore => Offset + Records.Count < TotalCount && Records.Count > 0;

    /// <summary>次のページの開始位置。</summary>
    public int NextOffset => Offset + Records.Count;
}

/// <summary><c>GetSite</c> の結果。列の書式の判定（Issue #6）はこの <see cref="Data"/> を読む。</summary>
/// <param name="SiteId">サイトの ID。</param>
/// <param name="ReferenceType">テーブルの種類（<c>Issues</c> / <c>Results</c> など）。列の定義が違う。</param>
/// <param name="Data">応答の <c>Data</c>（サイトの設定を含む）。</param>
public sealed record PleasanterSiteInfo(long SiteId, string? ReferenceType, JsonObject Data);
