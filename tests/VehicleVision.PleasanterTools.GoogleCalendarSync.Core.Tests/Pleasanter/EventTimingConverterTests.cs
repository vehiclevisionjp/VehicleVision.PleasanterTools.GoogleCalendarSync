using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Pleasanter;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Tests.Pleasanter;

public sealed class EventTimingConverterTests
{
    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");
    private const ColumnTimeFormat D = ColumnTimeFormat.DateOnly;
    private const ColumnTimeFormat T = ColumnTimeFormat.DateTime;

    [Fact]
    public void 開始が未入力なら対象外()
    {
        Assert.Null(EventTimingConverter.FromPleasanter(null, "2026/12/02", false, Tokyo));
        Assert.Null(EventTimingConverter.FromPleasanter("1899-12-30T00:00:00", "2026-12-02T00:00:00", true, Tokyo));
    }

    [Fact]
    public void 終日は日付だけを見る_終了日を含む()
    {
        var timing = EventTimingConverter.FromPleasanter("2026-12-01T00:00:00Z", "2026-12-03T00:00:00Z", true, Tokyo);

        var allDay = Assert.IsType<AllDayTiming>(timing);
        Assert.Equal(new DateOnly(2026, 12, 1), allDay.Start);
        Assert.Equal(new DateOnly(2026, 12, 3), allDay.EndInclusive);
        Assert.Equal(new DateOnly(2026, 12, 4), allDay.EndExclusive);
    }

    [Fact]
    public void 終了が未入力か開始より前なら_開始の日にする()
    {
        var noEnd = Assert.IsType<AllDayTiming>(EventTimingConverter.FromPleasanter("2026/12/05", null, true, Tokyo));
        var reversed = Assert.IsType<AllDayTiming>(EventTimingConverter.FromPleasanter("2026/12/05", "2026/12/01", true, Tokyo));
        var timedReversed = Assert.IsType<TimedTiming>(EventTimingConverter.FromPleasanter("2026/12/05 10:00:00", "2026/12/05 09:00:00", false, Tokyo));

        Assert.Equal(noEnd.Start, noEnd.EndInclusive);
        Assert.Equal(reversed.Start, reversed.EndInclusive);
        Assert.Equal(timedReversed.Start, timedReversed.End);
    }

    [Fact]
    public void 時間指定は利用者のタイムゾーンで瞬間にする()
    {
        var timing = Assert.IsType<TimedTiming>(
            EventTimingConverter.FromPleasanter("2026-12-01T10:00:00Z", "2026-12-01T11:30:00Z", false, Tokyo));

        Assert.Equal(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(9)), timing.Start);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 11, 30, 0, TimeSpan.FromHours(9)), timing.End);
    }

    [Fact]
    public void 日付をまたぐ時間指定()
    {
        var timing = Assert.IsType<TimedTiming>(
            EventTimingConverter.FromPleasanter("2026/12/31 23:00:00", "2027/01/01 01:00:00", false, Tokyo));

        Assert.Equal(TimeSpan.FromHours(2), timing.End - timing.Start);
        var written = EventTimingConverter.ToPleasanter(timing, T, T, Tokyo);
        Assert.Equal("2026/12/31 23:00:00", written.Start);
        Assert.Equal("2027/01/01 01:00:00", written.End);
    }

    [Fact]
    public void Googleの終日は排他的な終了日から_含む終了日にする()
    {
        var oneDay = AllDayTiming.FromGoogle(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 2));
        var threeDays = AllDayTiming.FromGoogle(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 4));
        var broken = AllDayTiming.FromGoogle(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 1));

        Assert.Equal(new DateOnly(2026, 12, 1), oneDay.EndInclusive);
        Assert.Equal(new DateOnly(2026, 12, 3), threeDays.EndInclusive);
        Assert.Equal(new DateOnly(2026, 12, 1), broken.EndInclusive);
        Assert.Equal(new DateOnly(2026, 12, 4), threeDays.EndExclusive);
    }

    [Fact]
    public void 終日を日付と時刻の列へ書くと_00時から終了日の2359にする()
    {
        var written = EventTimingConverter.ToPleasanter(new AllDayTiming(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 3)), T, T, Tokyo);

        Assert.Equal("2026/12/01 00:00:00", written.Start);
        Assert.Equal("2026/12/03 23:59:00", written.End);
    }

    [Fact]
    public void 終日を日付のみの列へ書くと_終了日の0時()
    {
        var written = EventTimingConverter.ToPleasanter(new AllDayTiming(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 3)), D, D, Tokyo);

        Assert.Equal("2026/12/01 00:00:00", written.Start);
        Assert.Equal("2026/12/03 00:00:00", written.End);
    }

    [Fact]
    public void 開始と終了で列の書式が違っても書き分ける()
    {
        var written = EventTimingConverter.ToPleasanter(new AllDayTiming(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 1)), D, T, Tokyo);

        Assert.Equal("2026/12/01 00:00:00", written.Start);
        Assert.Equal("2026/12/01 23:59:00", written.End);
    }

    [Fact]
    public void 時間指定を日付のみの列へ書くと_時刻を切り捨てる()
    {
        var timing = new TimedTiming(
            new DateTimeOffset(2026, 12, 1, 10, 30, 0, TimeSpan.FromHours(9)),
            new DateTimeOffset(2026, 12, 3, 18, 45, 0, TimeSpan.FromHours(9)));

        var written = EventTimingConverter.ToPleasanter(timing, D, D, Tokyo);

        Assert.Equal("2026/12/01 00:00:00", written.Start);
        Assert.Equal("2026/12/03 00:00:00", written.End);
    }

    [Fact]
    public void 時間指定の書き込みは利用者のタイムゾーンの壁時計にする()
    {
        // UTC の 2026-12-01 16:00 は、東京では翌日 01:00。日付のみにしても東京の日付
        var timing = new TimedTiming(
            new DateTimeOffset(2026, 12, 1, 16, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 1, 17, 0, 0, TimeSpan.Zero));

        var timed = EventTimingConverter.ToPleasanter(timing, T, T, Tokyo);
        var dateOnly = EventTimingConverter.ToPleasanter(timing, D, D, Tokyo);

        Assert.Equal("2026/12/02 01:00:00", timed.Start);
        Assert.Equal("2026/12/02 00:00:00", dateOnly.Start);
        Assert.Equal("2026/12/02 00:00:00", dateOnly.End);
    }

    [Fact]
    public void ちょうど0時で終わる時間指定は_日付のみの終了を前日にする()
    {
        var timing = new TimedTiming(
            new DateTimeOffset(2026, 12, 1, 22, 0, 0, TimeSpan.FromHours(9)),
            new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.FromHours(9)));

        var written = EventTimingConverter.ToPleasanter(timing, D, D, Tokyo);

        Assert.Equal("2026/12/01 00:00:00", written.Start);
        Assert.Equal("2026/12/01 00:00:00", written.End);
    }

    [Fact]
    public void 長さ0の予定が0時ちょうどでも_終了は開始より前にならない()
    {
        var instant = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.FromHours(9));

        var written = EventTimingConverter.ToPleasanter(new TimedTiming(instant, instant), D, D, Tokyo);

        Assert.Equal("2026/12/02 00:00:00", written.Start);
        Assert.Equal("2026/12/02 00:00:00", written.End);
    }

    [Fact]
    public void 書いたものを読み戻すと同じ予定になる()
    {
        var allDay = new AllDayTiming(new DateOnly(2026, 12, 30), new DateOnly(2027, 1, 2));
        var timed = new TimedTiming(
            new DateTimeOffset(2026, 12, 31, 23, 0, 0, TimeSpan.FromHours(9)),
            new DateTimeOffset(2027, 1, 1, 1, 0, 0, TimeSpan.FromHours(9)));

        foreach (var format in new[] { D, T })
        {
            var a = EventTimingConverter.ToPleasanter(allDay, format, format, Tokyo);
            Assert.Equal(allDay, EventTimingConverter.FromPleasanter(a.Start, a.End, true, Tokyo));
        }

        var t = EventTimingConverter.ToPleasanter(timed, T, T, Tokyo);
        Assert.Equal(timed, EventTimingConverter.FromPleasanter(t.Start, t.End, false, Tokyo));
    }
}
