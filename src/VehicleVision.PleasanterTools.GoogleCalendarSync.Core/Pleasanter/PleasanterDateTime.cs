using System.Globalization;
using System.Text.RegularExpressions;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Pleasanter;

/// <summary>
/// Pleasanter の日時の文字列と、<see cref="DateTimeOffset"/> の変換。
/// </summary>
/// <remarks>
/// <para>
/// <b>Pleasanter は日時を、API キー利用者の <c>TimeZone</c> の壁時計で返し、受け取る。</b>
/// <c>2026-12-01T10:00:00Z</c> のように <c>Z</c> や時差が付いていても、それは飾りで、<b>無視して壁時計として読む</b>
/// （Pleasanter 1.5.8.1 実機、2026-10-12 確認。ClaudeMemory の CalendarFeed / Questionnaire のメモ）。
/// </para>
/// <para>
/// 未設定の日付列は <c>1899-12-30T00:00:00</c> で返る。これは「未入力」として <see langword="null"/> にする。
/// 空文字・<see langword="null"/> も未入力。
/// </para>
/// <para>
/// 書き込みは <c>yyyy/MM/dd HH:mm:ss</c> で送る。<b>この書式を実機が受け付けることは未確認</b>（読み取りの 2 つの書式と同じ形のため）。Issue #21 の検証環境で確かめる。
/// </para>
/// </remarks>
public static partial class PleasanterDateTime
{
    /// <summary>未設定の日付列が返す日時（壁時計）。</summary>
    public static readonly DateTime UnsetValue = new(1899, 12, 30, 0, 0, 0, DateTimeKind.Unspecified);

    private const string WriteFormat = "yyyy/MM/dd HH:mm:ss";

    // 2026/12/01 10:00:00 · 2026-12-01T10:00:00 · 2026-12-01T10:00:00.123Z · 2026-12-01T10:00:00+09:00 · 2026/12/1
    [GeneratedRegex(
        @"\A(?<y>[0-9]{4})[-/](?<mo>[0-9]{1,2})[-/](?<d>[0-9]{1,2})(?:[ T](?<h>[0-9]{1,2}):(?<mi>[0-9]{1,2})(?::(?<s>[0-9]{1,2})(?:\.[0-9]+)?)?)?\s*(?:Z|[+-][0-9]{2}(?::?[0-9]{2})?)?\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    /// <summary>タイムゾーンを引く。IANA 名（<c>Asia/Tokyo</c>）も Windows 名（<c>Tokyo Standard Time</c>）も受け付ける。</summary>
    public static bool TryFindTimeZone(string? id, out TimeZoneInfo timeZone)
    {
        timeZone = TimeZoneInfo.Utc;
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        try
        {
            timeZone = TimeZoneInfo.FindSystemTimeZoneById(id);
            return true;
        }
        catch (TimeZoneNotFoundException)
        {
            return false;
        }
        catch (InvalidTimeZoneException)
        {
            return false;
        }
    }

    /// <summary>
    /// 壁時計の文字列を読む。<b>未入力（空・<see cref="UnsetValue"/>）は <see langword="null"/></b>。形式が読めないときは <see cref="FormatException"/>。
    /// </summary>
    public static DateTime? ParseWallClock(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var match = Pattern().Match(text.Trim());
        if (!match.Success)
        {
            throw new FormatException($"Pleasanter の日時として読めません: {text}");
        }

        int Part(string name) => match.Groups[name].Success ? int.Parse(match.Groups[name].Value, CultureInfo.InvariantCulture) : 0;

        DateTime value;
        try
        {
            value = new DateTime(Part("y"), Part("mo"), Part("d"), Part("h"), Part("mi"), Part("s"), DateTimeKind.Unspecified);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            throw new FormatException($"Pleasanter の日時として読めません: {text}", ex);
        }

        return value == UnsetValue ? null : value;
    }

    /// <summary>壁時計を、API キー利用者のタイムゾーンの <see cref="DateTimeOffset"/> にする。</summary>
    /// <remarks>
    /// 夏時間で存在しない時刻（切り替えで飛ぶ時間帯）は、その分だけ進める。重複する時刻（戻る時間帯）は、先の方（夏時間側）を採る。
    /// </remarks>
    public static DateTimeOffset ToDateTimeOffset(DateTime wallClock, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        var unspecified = DateTime.SpecifyKind(wallClock, DateTimeKind.Unspecified);
        if (timeZone.IsInvalidTime(unspecified))
        {
            // 飛ぶ時間帯。切り替えの幅だけ進める
            var before = timeZone.GetUtcOffset(unspecified.AddDays(-1));
            var after = timeZone.GetUtcOffset(unspecified.AddDays(1));
            unspecified = unspecified.Add(after - before);
        }

        var offset = timeZone.IsAmbiguousTime(unspecified)
            ? timeZone.GetAmbiguousTimeOffsets(unspecified).Max()
            : timeZone.GetUtcOffset(unspecified);
        return new DateTimeOffset(unspecified, offset);
    }

    /// <summary>文字列を、API キー利用者のタイムゾーンの <see cref="DateTimeOffset"/> にする。未入力は <see langword="null"/>。</summary>
    public static DateTimeOffset? Parse(string? text, TimeZoneInfo timeZone) =>
        ParseWallClock(text) is { } wall ? ToDateTimeOffset(wall, timeZone) : null;

    /// <summary>瞬間を、API キー利用者のタイムゾーンの壁時計にする。</summary>
    public static DateTime ToWallClock(DateTimeOffset instant, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        return DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(instant, timeZone).DateTime, DateTimeKind.Unspecified);
    }

    /// <summary>Pleasanter へ書く文字列（<c>yyyy/MM/dd HH:mm:ss</c>）。</summary>
    public static string Format(DateTime wallClock) => wallClock.ToString(WriteFormat, CultureInfo.InvariantCulture);
}
