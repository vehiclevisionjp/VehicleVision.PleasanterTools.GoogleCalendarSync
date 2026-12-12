using Google.Apis.Calendar.v3.Data;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Pleasanter;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Google;

/// <summary>
/// Google の予定の開始・終了。終日は <see cref="Date"/>、時間指定は <see cref="DateTime"/> のどちらか一方が入る。
/// </summary>
/// <param name="Date">終日の日付。<b>終了では排他的</b>（3/1〜3/3 の終日は <c>end.date = 3/4</c>）。</param>
/// <param name="DateTime">時間指定の瞬間（時差付き）。</param>
public sealed record GoogleEventTime(DateOnly? Date, DateTimeOffset? DateTime)
{
    internal static GoogleEventTime? From(EventDateTime? source)
    {
        if (source is null)
        {
            return null;
        }

        if (source.DateTimeDateTimeOffset is { } instant)
        {
            return new GoogleEventTime(null, instant);
        }

        return !string.IsNullOrEmpty(source.Date) &&
            DateOnly.TryParseExact(source.Date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date)
                ? new GoogleEventTime(date, null)
                : null;
    }
}

/// <summary>Google の予定 1 件（同期に要る項目だけ）。</summary>
/// <param name="Id">予定の ID。展開した定期の各回は <c>親ID_開始時刻</c>。</param>
/// <param name="Status"><c>confirmed</c> / <c>tentative</c> / <c>cancelled</c>。<b><c>cancelled</c> は削除</b>（取り消された回も含む）。</param>
/// <param name="Summary">件名。</param>
/// <param name="Description">説明。</param>
/// <param name="Location">場所。</param>
/// <param name="Start">開始。削除された予定では無いことがある。</param>
/// <param name="End">終了。削除された予定では無いことがある。</param>
/// <param name="Updated">Google 側の最終更新（UTC）。</param>
/// <param name="RecurringEventId">定期の親の ID。単発・親そのものは <see langword="null"/>。</param>
/// <param name="OriginalStart">定期の各回の、本来の開始。</param>
/// <param name="ICalUid">iCalendar の UID。</param>
/// <param name="ETag">ETag。</param>
/// <param name="PrivateProperties">非公開の拡張プロパティ（本アプリが印を付けるのに使う）。</param>
public sealed record GoogleEvent(
    string Id,
    string Status,
    string? Summary,
    string? Description,
    string? Location,
    GoogleEventTime? Start,
    GoogleEventTime? End,
    DateTimeOffset? Updated,
    string? RecurringEventId,
    GoogleEventTime? OriginalStart,
    string? ICalUid,
    string? ETag,
    IReadOnlyDictionary<string, string> PrivateProperties)
{
    /// <summary>
    /// 定期の親（繰り返しの規則を持つ予定）か。<c>singleEvents=false</c> のときだけ届く。
    /// 各回（<see cref="RecurringEventId"/> を持つ）はこれが <see langword="false"/>。
    /// </summary>
    public bool HasRecurrence { get; init; }

    /// <summary>削除された予定か。</summary>
    public bool IsCancelled => string.Equals(Status, "cancelled", StringComparison.Ordinal);

    /// <summary>予定の時間。開始か終了が無ければ <see langword="null"/>（削除された予定など）。</summary>
    public EventTiming? Timing
    {
        get
        {
            if (Start is null || End is null)
            {
                return null;
            }

            if (Start.Date is { } startDate)
            {
                // 終日。終了が日付でなければ（Google が混ぜることは無いが）、開始の 1 日として扱う
                return AllDayTiming.FromGoogle(startDate, End.Date ?? startDate.AddDays(1));
            }

            if (Start.DateTime is { } start)
            {
                var end = End.DateTime ?? start;
                return new TimedTiming(start, end < start ? start : end);
            }

            return null;
        }
    }

    internal static GoogleEvent? From(Event source)
    {
        if (string.IsNullOrEmpty(source.Id))
        {
            return null;
        }

        return new GoogleEvent(
            source.Id,
            source.Status ?? "confirmed",
            source.Summary,
            source.Description,
            source.Location,
            GoogleEventTime.From(source.Start),
            GoogleEventTime.From(source.End),
            source.UpdatedDateTimeOffset?.ToUniversalTime(),
            source.RecurringEventId,
            GoogleEventTime.From(source.OriginalStartTime),
            source.ICalUID,
            source.ETag,
            source.ExtendedProperties?.Private__ is { } privateProperties
                ? new Dictionary<string, string>(privateProperties, StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal))
        {
            HasRecurrence = source.Recurrence is { Count: > 0 },
        };
    }
}
