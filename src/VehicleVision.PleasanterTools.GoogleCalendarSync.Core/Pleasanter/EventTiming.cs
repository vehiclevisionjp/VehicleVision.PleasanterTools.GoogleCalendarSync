namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Pleasanter;

/// <summary>Pleasanter の日付列の書式（<c>GetSite</c> から判定する。Issue #6）。</summary>
public enum ColumnTimeFormat
{
    /// <summary>日付のみ。</summary>
    DateOnly,

    /// <summary>日付と時刻。</summary>
    DateTime,
}

/// <summary>予定の時間。<b>終日</b>（<see cref="AllDayTiming"/>）か、<b>時間指定</b>（<see cref="TimedTiming"/>）。</summary>
public abstract record EventTiming;

/// <summary>終日の予定。終了日は<b>含む</b>（Google の <c>end.date</c> は翌日で排他的なので <see cref="EndExclusive"/> を使う）。</summary>
/// <param name="Start">開始日。</param>
/// <param name="EndInclusive">終了日（その日を含む）。<paramref name="Start"/> 以降。</param>
public sealed record AllDayTiming(DateOnly Start, DateOnly EndInclusive) : EventTiming
{
    /// <summary>Google の <c>end.date</c>（終了日の翌日）。</summary>
    public DateOnly EndExclusive => EndInclusive.AddDays(1);

    /// <summary>Google の終日（<c>start.date</c> と排他的な <c>end.date</c>）から作る。終了が開始以前でも、1 日として扱う。</summary>
    public static AllDayTiming FromGoogle(DateOnly start, DateOnly endExclusive) =>
        new(start, endExclusive.AddDays(-1) < start ? start : endExclusive.AddDays(-1));
}

/// <summary>時間指定の予定。</summary>
/// <param name="Start">開始。</param>
/// <param name="End">終了。<paramref name="Start"/> 以降。</param>
public sealed record TimedTiming(DateTimeOffset Start, DateTimeOffset End) : EventTiming;

/// <summary>Pleasanter へ書く開始・終了の文字列。</summary>
/// <param name="Start">開始の列へ書く値。</param>
/// <param name="End">終了の列へ書く値。</param>
public sealed record PleasanterPeriod(string Start, string End);

/// <summary>
/// 予定の時間を、Pleasanter の開始・終了の列と相互に変換する。
/// </summary>
/// <remarks>
/// <para>
/// <b>終日 ⇄ 時刻付き</b>: 終日を日付と時刻の列へ書くときは、開始を 00:00、終了を終了日の 23:59 に補完する。
/// 時間指定を日付のみの列へ書くときは、時刻を切り捨てる。
/// </para>
/// <para>
/// 日付のみの列の<b>終了日の内部値</b>（Pleasanter が終了日を含むのか、翌日 0 時なのか）は<b>実機未確認</b>で、
/// ここでは「終了日の列の日付を、その日を含む終了日」として読む（Issue #13 で確かめる）。
/// </para>
/// </remarks>
public static class EventTimingConverter
{
    private static readonly TimeSpan EndOfDay = new(23, 59, 0);

    /// <summary>
    /// Pleasanter の開始・終了の文字列から作る。<b>開始が未入力なら <see langword="null"/></b>（同期の対象外）。
    /// </summary>
    /// <param name="start">開始の列の値。</param>
    /// <param name="end">終了の列の値。未入力なら開始と同じ。</param>
    /// <param name="allDay">終日として扱うか（<c>allDay.mode</c> と列の書式から決める。Issue #6）。</param>
    /// <param name="timeZone">API キー利用者のタイムゾーン。</param>
    /// <exception cref="FormatException">日時として読めない。</exception>
    public static EventTiming? FromPleasanter(string? start, string? end, bool allDay, TimeZoneInfo timeZone)
    {
        if (PleasanterDateTime.ParseWallClock(start) is not { } startWall)
        {
            return null;
        }

        var endWall = PleasanterDateTime.ParseWallClock(end) ?? startWall;
        if (endWall < startWall)
        {
            endWall = startWall;
        }

        if (allDay)
        {
            return new AllDayTiming(DateOnly.FromDateTime(startWall), DateOnly.FromDateTime(endWall));
        }

        return new TimedTiming(
            PleasanterDateTime.ToDateTimeOffset(startWall, timeZone),
            PleasanterDateTime.ToDateTimeOffset(endWall, timeZone));
    }

    /// <summary>Pleasanter の開始・終了の列へ書く文字列にする。</summary>
    /// <param name="timing">予定の時間。</param>
    /// <param name="startFormat">開始の列の書式。</param>
    /// <param name="endFormat">終了の列の書式。</param>
    /// <param name="timeZone">API キー利用者のタイムゾーン。</param>
    public static PleasanterPeriod ToPleasanter(
        EventTiming timing, ColumnTimeFormat startFormat, ColumnTimeFormat endFormat, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timing);
        ArgumentNullException.ThrowIfNull(timeZone);

        switch (timing)
        {
            case AllDayTiming allDay:
                var startDay = allDay.Start.ToDateTime(TimeOnly.MinValue);
                var endDay = allDay.EndInclusive.ToDateTime(TimeOnly.MinValue);
                return new PleasanterPeriod(
                    PleasanterDateTime.Format(startDay),
                    PleasanterDateTime.Format(endFormat == ColumnTimeFormat.DateTime ? endDay + EndOfDay : endDay));

            case TimedTiming timed:
                var startWall = PleasanterDateTime.ToWallClock(timed.Start, timeZone);
                var endWall = PleasanterDateTime.ToWallClock(timed.End, timeZone);
                return new PleasanterPeriod(
                    PleasanterDateTime.Format(startFormat == ColumnTimeFormat.DateOnly ? startWall.Date : startWall),
                    PleasanterDateTime.Format(endFormat == ColumnTimeFormat.DateOnly ? EndDate(startWall, endWall) : endWall));

            default:
                throw new ArgumentException("未知の予定の時間です。", nameof(timing));
        }
    }

    /// <summary>
    /// 時間指定の終了を日付のみの列へ書くときの日付。<b>時刻を切り捨てる</b>が、
    /// 終了がちょうど 0 時（翌日の開始と同時）で、開始より後なら、<b>前日</b>にする（その日を含まない終了のため）。
    /// 開始より前にはならない。
    /// </summary>
    private static DateTime EndDate(DateTime startWall, DateTime endWall)
    {
        var date = endWall.Date;
        if (endWall.TimeOfDay == TimeSpan.Zero && endWall > startWall)
        {
            date = date.AddDays(-1);
        }

        return date < startWall.Date ? startWall.Date : date;
    }
}
