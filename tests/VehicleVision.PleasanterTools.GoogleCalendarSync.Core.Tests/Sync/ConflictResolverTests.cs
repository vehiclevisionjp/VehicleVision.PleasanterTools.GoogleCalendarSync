using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Sync;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Tests.Sync;

public sealed class ConflictResolverTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 12, 1, 0, 20, TimeSpan.Zero);

    [Fact]
    public void 最終更新が新しい方を採用する()
    {
        Assert.Equal(ConflictWinner.Google, ConflictResolver.Resolve(T.AddSeconds(5), T));
        Assert.Equal(ConflictWinner.Pleasanter, ConflictResolver.Resolve(T, T.AddSeconds(5)));
    }

    [Fact]
    public void 同時刻はGoogleを採用する()
    {
        Assert.Equal(ConflictWinner.Google, ConflictResolver.Resolve(T, T));
    }

    [Fact]
    public void 比較は秒の単位_秒未満の差は同時刻として扱う()
    {
        // Google の updated はミリ秒まで持つが、Pleasanter は秒まで。同じ秒なら Google
        Assert.Equal(ConflictWinner.Google, ConflictResolver.Resolve(T.AddMilliseconds(100), T.AddMilliseconds(900)));
        Assert.Equal(ConflictWinner.Pleasanter, ConflictResolver.Resolve(T.AddMilliseconds(900), T.AddSeconds(1)));
    }

    [Fact]
    public void 時刻が分からなければGoogleを採用する()
    {
        Assert.Equal(ConflictWinner.Google, ConflictResolver.Resolve(null, T));
        Assert.Equal(ConflictWinner.Google, ConflictResolver.Resolve(T, null));
        Assert.Equal(ConflictWinner.Google, ConflictResolver.Resolve(null, null));
    }

    [Fact]
    public void タイムゾーンの表記が違っても_同じ時刻なら同時刻として扱う()
    {
        var jst = new DateTimeOffset(2026, 12, 12, 10, 0, 20, TimeSpan.FromHours(9));
        Assert.Equal(ConflictWinner.Google, ConflictResolver.Resolve(T, jst));
        Assert.Equal(ConflictWinner.Pleasanter, ConflictResolver.Resolve(T, jst.AddSeconds(1)));
    }
}
