using System.Text.RegularExpressions;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;

/// <summary>設定の検証の結果 1 件。</summary>
/// <param name="Path">問題のある項目（<c>mapping.from</c> のように、JSON の位置で示す）。設定をまたぐ検査では設定の ID を前に付ける。</param>
/// <param name="Message">原因と直し方。秘密情報は含めない。</param>
public sealed record SettingsError(string Path, string Message);

/// <summary>
/// <see cref="SyncSettings"/> の検証。通信はしない（構文と、設定どうしの矛盾だけを見る）。
/// </summary>
/// <remarks>
/// 列が実在するか、日付型か、書式が終日か時間指定かは、起動時に <c>GetSite</c> で確かめる（別の Issue）。
/// <c>StartTime</c>・<c>CompletionTime</c> は期限付きテーブルだけの列で、記録テーブルにはない。これもそちらで確かめる。
/// ここでは列名の形だけを見る。
/// </remarks>
public static partial class SyncSettingsValidator
{
    /// <summary>ポーリング間隔の上限（秒）。1 日。</summary>
    public const int MaxIntervalSeconds = 86400;

    /// <summary>定期イベントの展開期間の上限（日）。</summary>
    public const int MaxWindowDays = 3650;

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_-]{0,63}\z")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9]*\z")]
    private static partial Regex ColumnNamePattern();

    // 拡張項目の日付列: DateA〜DateZ と Date001〜Date999（Date000 は無い）。
    // 本体の既定は Date001〜Date100 で、ExtendedColumnDefinitions で増やせる（Pleasanter 1.5.11.0 で確認）。
    // `$` は末尾の改行を許すので、`\z` で終える。\d は全角数字にも一致するので [0-9] を使う。
    [GeneratedRegex(@"^Date(?:[A-Z]|00[1-9]|0[1-9][0-9]|[1-9][0-9]{2})\z")]
    private static partial Regex DateColumnPattern();

    /// <summary>1 つの設定を検証する。問題が無ければ空。</summary>
    public static IReadOnlyList<SettingsError> Validate(SyncSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var errors = new List<SettingsError>();

        if (!IdPattern().IsMatch(settings.Id ?? ""))
        {
            errors.Add(new("id", "英数字・ハイフン・アンダースコアで、64 文字以内にしてください（先頭は英数字）。"));
        }

        if (settings.SiteId <= 0)
        {
            errors.Add(new("siteId", "Pleasanter のサイト ID は 1 以上の整数にしてください。"));
        }

        ValidateCalendarId(settings.GoogleCalendarId, errors);
        ValidateTimeZone(settings.ApiKeyUserTimeZoneId, errors);

        if (!Enum.IsDefined(settings.Direction))
        {
            errors.Add(new("direction", "未知の同期の向きです。"));
        }

        ValidateDetection(settings.Detection, errors);
        ValidateRecurrence(settings.Recurrence, errors);

        if (!Enum.IsDefined(settings.AllDay))
        {
            errors.Add(new("allDay", "未知の終日の判定方法です。"));
        }

        ValidateMapping(settings.Mapping, errors);
        ValidateDelete(settings, errors);
        return errors;
    }

    private static void ValidateTimeZone(string? id, List<SettingsError> errors)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            errors.Add(new("apiKeyUserTimeZoneId", "API キー利用者のタイムゾーンを指定してください（例: Asia/Tokyo）。Pleasanter の日時はこの壁時計で返るため、一致させる必要があります。"));
            return;
        }

        if (!Pleasanter.PleasanterDateTime.TryFindTimeZone(id, out _))
        {
            errors.Add(new("apiKeyUserTimeZoneId", $"未知のタイムゾーンです: {id}"));
        }
    }

    /// <summary>
    /// 複数の設定を検証する。各設定の検査に加えて、<b>設定の ID の重複</b>と、
    /// <b>同じ Google カレンダーが複数の設定に入っていないか</b>を見る（競合とループを避けるため）。
    /// </summary>
    public static IReadOnlyList<SettingsError> ValidateAll(IEnumerable<SyncSettings> settingsList)
    {
        ArgumentNullException.ThrowIfNull(settingsList);
        var list = settingsList.ToList();
        var errors = new List<SettingsError>();

        foreach (var settings in list)
        {
            foreach (var error in Validate(settings))
            {
                errors.Add(new($"{settings.Id}: {error.Path}", error.Message));
            }
        }

        foreach (var group in list.GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            errors.Add(new($"{group.Key}: id", "設定の ID が重複しています。"));
        }

        var byCalendar = list
            .Where(s => !string.IsNullOrWhiteSpace(s.GoogleCalendarId))
            .GroupBy(s => s.GoogleCalendarId, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1);
        foreach (var group in byCalendar)
        {
            var ids = string.Join("・", group.Select(s => s.Id));
            errors.Add(new($"{ids}: googleCalendarId", $"同じ Google カレンダー（{group.Key}）が複数の設定にあります。1 つのカレンダーは 1 つの設定にしてください。"));
        }

        return errors;
    }

    private static void ValidateCalendarId(string? calendarId, List<SettingsError> errors)
    {
        if (string.IsNullOrWhiteSpace(calendarId))
        {
            errors.Add(new("googleCalendarId", "Google カレンダーの ID は必須です。"));
        }
        else if (calendarId.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
        {
            errors.Add(new("googleCalendarId", "Google カレンダーの ID に、空白・制御文字は使えません。"));
        }
    }

    private static void ValidateDetection(DetectionSettings detection, List<SettingsError> errors)
    {
        if (!Enum.IsDefined(detection.Mode))
        {
            errors.Add(new("detection.mode", "未知の検知方式です。"));
        }

        if (detection.IntervalSeconds is < DetectionSettings.MinIntervalSeconds or > MaxIntervalSeconds)
        {
            errors.Add(new("detection.intervalSeconds", $"{DetectionSettings.MinIntervalSeconds} 秒以上 {MaxIntervalSeconds} 秒以下にしてください。"));
        }
    }

    private static void ValidateRecurrence(RecurrenceSettings recurrence, List<SettingsError> errors)
    {
        if (!Enum.IsDefined(recurrence.Mode))
        {
            errors.Add(new("recurrence.mode", "未知の定期イベントの取り込み方です。"));
        }

        if (!Enum.IsDefined(recurrence.WriteBack))
        {
            errors.Add(new("recurrence.writeBack", "未知の書き戻し方式です。"));
        }

        if (recurrence.Mode != RecurrenceMode.Expand)
        {
            return;
        }

        if (recurrence.WindowPastDays is < 0 or > MaxWindowDays)
        {
            errors.Add(new("recurrence.windowPastDays", $"0 日以上 {MaxWindowDays} 日以下にしてください。"));
        }

        if (recurrence.WindowFutureDays is < 0 or > MaxWindowDays)
        {
            errors.Add(new("recurrence.windowFutureDays", $"0 日以上 {MaxWindowDays} 日以下にしてください。"));
        }

        if (recurrence.WindowPastDays + recurrence.WindowFutureDays == 0)
        {
            errors.Add(new("recurrence", "展開する期間が 0 日です。過去と未来のどちらかは 1 日以上にしてください。"));
        }
    }

    private static void ValidateMapping(ColumnMapping mapping, List<SettingsError> errors)
    {
        ValidateDateColumn(mapping.From, "mapping.from", errors);
        ValidateDateColumn(mapping.To, "mapping.to", errors);
        ValidateTextColumn(mapping.Title, "mapping.title", required: true, errors);
        ValidateTextColumn(mapping.Description, "mapping.description", required: false, errors);
        ValidateTextColumn(mapping.Location, "mapping.location", required: false, errors);
        ValidateTextColumn(mapping.RecurringEventId, "mapping.recurringEventId", required: false, errors);

        // 1 つの列を 2 つの項目へ割り当てると、片方の値でもう片方を上書きする。
        var assigned = new (string Path, string? Column)[]
        {
            ("mapping.from", mapping.From),
            ("mapping.to", mapping.To),
            ("mapping.title", mapping.Title),
            ("mapping.description", mapping.Description),
            ("mapping.location", mapping.Location),
            ("mapping.recurringEventId", mapping.RecurringEventId),
        };
        foreach (var group in assigned.Where(a => !string.IsNullOrEmpty(a.Column)).GroupBy(a => a.Column, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            var paths = string.Join("・", group.Select(a => a.Path));
            errors.Add(new("mapping", $"同じ列（{group.Key}）が複数の項目（{paths}）に指定されています。"));
        }
    }

    private static void ValidateDateColumn(string? column, string path, List<SettingsError> errors)
    {
        if (string.IsNullOrEmpty(column))
        {
            errors.Add(new(path, "日付の列は必須です。"));
            return;
        }

        var valid = column is "StartTime" or "CompletionTime" || DateColumnPattern().IsMatch(column);
        if (!valid)
        {
            errors.Add(new(path, $"日付の列は StartTime・CompletionTime・DateA〜DateZ・Date001〜Date999 から指定してください（指定: {column}）。"));
        }
    }

    private static void ValidateTextColumn(string? column, string path, bool required, List<SettingsError> errors)
    {
        if (string.IsNullOrEmpty(column))
        {
            if (required)
            {
                errors.Add(new(path, "列は必須です。"));
            }

            return;
        }

        if (!ColumnNamePattern().IsMatch(column))
        {
            errors.Add(new(path, $"列名は英数字だけにしてください（指定: {column}）。"));
        }
    }

    private static void ValidateDelete(SyncSettings settings, List<SettingsError> errors)
    {
        if (!Enum.IsDefined(settings.Delete))
        {
            errors.Add(new("delete", "未知の削除の方式です。"));
            return;
        }

        var logical = settings.LogicalDelete;
        if (settings.Delete == DeleteMode.Physical)
        {
            if (logical is not null)
            {
                errors.Add(new("logicalDelete", "削除の方式が physical のときは指定できません。"));
            }

            return;
        }

        if (logical is null)
        {
            errors.Add(new("logicalDelete", "削除の方式が logical のときは、変更する列と値の指定が必要です。"));
            return;
        }

        ValidateTextColumn(logical.Column, "logicalDelete.column", required: true, errors);
        if (string.IsNullOrEmpty(logical.Value))
        {
            errors.Add(new("logicalDelete.value", "値は必須です。"));
        }

        var mapped = new[] { settings.Mapping.From, settings.Mapping.To, settings.Mapping.Title, settings.Mapping.Description, settings.Mapping.Location, settings.Mapping.RecurringEventId };
        if (mapped.Any(m => string.Equals(m, logical.Column, StringComparison.OrdinalIgnoreCase)))
        {
            errors.Add(new("logicalDelete.column", $"同期する項目の列（{logical.Column}）は、論理削除には使えません。"));
        }
    }
}
