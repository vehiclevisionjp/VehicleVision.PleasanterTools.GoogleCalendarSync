using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Pleasanter;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Tests.Pleasanter;

public sealed class PleasanterDateTimeTests
{
    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");
    private static readonly TimeZoneInfo NewYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

    [Theory]
    [InlineData("2026/12/01 10:00:00", 2026, 12, 1, 10, 0, 0)]
    [InlineData("2026/12/1 9:5:7", 2026, 12, 1, 9, 5, 7)]
    [InlineData("2026-12-01T10:00:00", 2026, 12, 1, 10, 0, 0)]
    [InlineData("2026-12-01 10:00", 2026, 12, 1, 10, 0, 0)]
    [InlineData("2026/12/01", 2026, 12, 1, 0, 0, 0)]
    [InlineData("  2026-12-01T23:59:59.123  ", 2026, 12, 1, 23, 59, 59)]
    public void 壁時計として読む(string text, int y, int mo, int d, int h, int mi, int s) =>
        Assert.Equal(new DateTime(y, mo, d, h, mi, s), PleasanterDateTime.ParseWallClock(text));

    [Theory]
    [InlineData("2026-12-01T10:00:00Z")]
    [InlineData("2026-12-01T10:00:00+09:00")]
    [InlineData("2026-12-01T10:00:00-0500")]
    [InlineData("2026-12-01T10:00:00.000Z")]
    public void Zや時差は飾りで無視する(string text) =>
        Assert.Equal(new DateTime(2026, 12, 1, 10, 0, 0), PleasanterDateTime.ParseWallClock(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("1899-12-30T00:00:00")]
    [InlineData("1899-12-30T00:00:00Z")]
    [InlineData("1899/12/30 0:00:00")]
    public void 未入力はnull(string? text) => Assert.Null(PleasanterDateTime.ParseWallClock(text));

    [Fact]
    public void 未設定の値に近い日時は未入力にしない()
    {
        Assert.NotNull(PleasanterDateTime.ParseWallClock("1899-12-30T00:00:01"));
        Assert.NotNull(PleasanterDateTime.ParseWallClock("1899-12-31T00:00:00"));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("2026-13-01")]
    [InlineData("2026-02-30")]
    [InlineData("2026-12-01T25:00:00")]
    [InlineData("２０２６-12-01")]
    [InlineData("12/01/2026")]
    public void 読めない形式は例外(string text) =>
        Assert.Throws<FormatException>(() => PleasanterDateTime.ParseWallClock(text));

    [Fact]
    public void 壁時計を利用者のタイムゾーンの瞬間にする()
    {
        var instant = PleasanterDateTime.Parse("2026-12-01T10:00:00Z", Tokyo)!.Value;

        Assert.Equal(TimeSpan.FromHours(9), instant.Offset);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 1, 0, 0, TimeSpan.Zero), instant);
        Assert.Null(PleasanterDateTime.Parse("", Tokyo));
    }

    [Fact]
    public void 瞬間から壁時計へ戻すと同じ()
    {
        var wall = new DateTime(2026, 12, 31, 23, 59, 0);

        var back = PleasanterDateTime.ToWallClock(PleasanterDateTime.ToDateTimeOffset(wall, Tokyo), Tokyo);

        Assert.Equal(wall, back);
        Assert.Equal("2026/12/31 23:59:00", PleasanterDateTime.Format(back));
    }

    [Fact]
    public void 夏時間の飛ぶ時刻は進め_重複する時刻は先の方を採る()
    {
        // 2026-03-08 02:30 の New York は存在しない（2:00 → 3:00 へ飛ぶ）
        var gap = PleasanterDateTime.ToDateTimeOffset(new DateTime(2026, 3, 8, 2, 30, 0), NewYork);
        Assert.Equal(new DateTime(2026, 3, 8, 3, 30, 0), gap.DateTime);
        Assert.Equal(TimeSpan.FromHours(-4), gap.Offset);

        // 2026-11-01 01:30 は 2 回ある。夏時間側（-4）を採る
        var overlap = PleasanterDateTime.ToDateTimeOffset(new DateTime(2026, 11, 1, 1, 30, 0), NewYork);
        Assert.Equal(TimeSpan.FromHours(-4), overlap.Offset);
    }

    [Theory]
    [InlineData("Asia/Tokyo", true)]
    [InlineData("UTC", true)]
    [InlineData("Not/AZone", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void タイムゾーンを引ける(string? id, bool found) =>
        Assert.Equal(found, PleasanterDateTime.TryFindTimeZone(id, out _));
}
