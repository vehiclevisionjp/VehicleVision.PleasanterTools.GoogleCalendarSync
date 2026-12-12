using System.Text.Json.Nodes;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Pleasanter;

/// <summary>設定と <c>GetSite</c> から決めた、開始・終了の列の扱い。</summary>
/// <param name="AllDay">終日として扱うか。</param>
/// <param name="StartFormat">開始の列の書式。</param>
/// <param name="EndFormat">終了の列の書式。</param>
public sealed record ResolvedTiming(bool AllDay, ColumnTimeFormat StartFormat, ColumnTimeFormat EndFormat);

/// <summary>判定の結果。<see cref="Errors"/> が空なら <see cref="Timing"/> が入る。</summary>
public sealed record TimingResolution(ResolvedTiming? Timing, IReadOnlyList<SettingsError> Errors)
{
    /// <summary>成功したか。</summary>
    public bool IsValid => Errors.Count == 0 && Timing is not null;
}

/// <summary>
/// <c>GetSite</c> の応答から、日付の列の書式と、テーブルの種類を読み、終日か時間指定かを決める。
/// 起動時と設定の再読込時に呼ぶ。
/// </summary>
/// <remarks>
/// <para>
/// <b>書式は <c>Data.SiteSettings.Columns[]</c> の <c>EditorFormat</c></b>（<c>Ymd</c> = 日付のみ、<c>Ymdhm</c> / <c>Ymdhms</c> = 日付と時刻）で読む。
/// Pleasanter は<b>既定と違う列だけ</b>を <c>Columns</c> へ出す。載っていない列は既定の <c>Ymd</c>（日付のみ）。
/// StartTime・CompletionTime・拡張の日付列の既定は、いずれも <c>Ymd</c>（Pleasanter 1.5.11.0 の定義ファイルで確認）。
/// </para>
/// <para>
/// <b><c>SiteSettings</c> は、API キー利用者がそのサイトの管理権限を持つときだけ返る</b>（無ければ <c>null</c>）。
/// 権限が無いと書式を読めないため、<see cref="AllDayMode.Auto"/> では、権限を付けるか <c>allDay</c> を <c>always</c> / <c>never</c> にするよう案内する。
/// </para>
/// <para>
/// 終日の判定（<see cref="AllDayMode.Auto"/>）は、<b>開始・終了の両方が日付のみ</b>のとき終日。どちらかに時刻があれば時間指定。
/// </para>
/// </remarks>
public static class SiteTimingResolver
{
    private const string DefaultEditorFormat = "Ymd";

    /// <summary>期限付きテーブル（開始・終了を標準の列で持つ）。</summary>
    public const string IssuesType = "Issues";

    /// <summary>期限なしの結果テーブル（<c>StartTime</c>・<c>CompletionTime</c> が無い）。</summary>
    public const string ResultsType = "Results";

    /// <summary>設定のマッピングと <c>GetSite</c> から、終日・書式を決める。</summary>
    public static TimingResolution Resolve(SyncSettings settings, PleasanterSiteInfo site)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(site);

        var errors = new List<SettingsError>();
        var from = settings.Mapping.From;
        var to = settings.Mapping.To;

        if (site.ReferenceType is not (IssuesType or ResultsType))
        {
            errors.Add(new(
                "siteId",
                $"サイト {site.SiteId} は記録テーブル・期限付きテーブルではありません（種類: {site.ReferenceType ?? "不明"}）。予定を同期できるのは Issues / Results のサイトです。"));
        }
        else if (site.ReferenceType == ResultsType)
        {
            RequireIssues(from, "mapping.from", errors);
            RequireIssues(to, "mapping.to", errors);
        }

        var columns = ReadColumns(site);
        var startFormat = FormatOf(columns, from, "mapping.from", errors);
        var endFormat = FormatOf(columns, to, "mapping.to", errors);

        if (errors.Count > 0)
        {
            return new TimingResolution(null, errors);
        }

        var allDay = settings.AllDay switch
        {
            AllDayMode.Always => true,
            AllDayMode.Never => false,
            _ => startFormat == ColumnTimeFormat.DateOnly && endFormat == ColumnTimeFormat.DateOnly,
        };

        if (settings.AllDay == AllDayMode.Auto && columns is null)
        {
            errors.Add(new(
                "allDay",
                "サイトの設定を読めないため、終日かどうかを自動で判定できません。API キーの利用者にこのサイトの管理権限を付けるか、allDay を always / never にしてください。"));
            return new TimingResolution(null, errors);
        }

        return new TimingResolution(new ResolvedTiming(allDay, startFormat, endFormat), []);
    }

    private static void RequireIssues(string column, string path, List<SettingsError> errors)
    {
        if (column is "StartTime" or "CompletionTime")
        {
            errors.Add(new(
                path,
                $"{column} は期限付きテーブル（Issues）だけの列です。このサイトは結果テーブル（Results）のため、DateA〜DateZ・Date001〜Date999 から選んでください。"));
        }
    }

    /// <summary>サイトの設定から、列名 → 書式を読む。<c>SiteSettings</c> が無ければ <see langword="null"/>。</summary>
    private static Dictionary<string, string>? ReadColumns(PleasanterSiteInfo site)
    {
        if (site.Data["SiteSettings"] is not JsonObject siteSettings)
        {
            return null;
        }

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in siteSettings["Columns"] as JsonArray ?? [])
        {
            if (item is JsonObject column &&
                column["ColumnName"]?.GetValue<string>() is { Length: > 0 } name &&
                column["EditorFormat"]?.GetValue<string>() is { Length: > 0 } format)
            {
                result[name] = format;
            }
        }

        return result;
    }

    private static ColumnTimeFormat FormatOf(
        Dictionary<string, string>? columns, string column, string path, List<SettingsError> errors)
    {
        var format = columns is not null && columns.TryGetValue(column, out var explicitFormat)
            ? explicitFormat
            : DefaultEditorFormat;

        switch (format)
        {
            case "Ymd":
                return ColumnTimeFormat.DateOnly;
            case "Ymdhm":
            case "Ymdhms":
                return ColumnTimeFormat.DateTime;
            default:
                errors.Add(new(path, $"列 {column} の書式 {format} は未知です（Ymd / Ymdhm / Ymdhms のいずれかを想定）。"));
                return ColumnTimeFormat.DateOnly;
        }
    }
}
