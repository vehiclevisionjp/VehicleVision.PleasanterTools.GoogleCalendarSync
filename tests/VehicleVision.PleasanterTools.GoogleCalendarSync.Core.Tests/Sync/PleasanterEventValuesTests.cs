using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Sync;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Tests.Sync;

public sealed class PleasanterEventValuesTests
{
    private static PleasanterEventValues Values(
        string? title = "会議", string? description = "議題", string? location = "会議室", string? start = "2026/12/14 09:00:00",
        string? end = "2026/12/14 10:00:00") => new(title, description, location, start, end);

    [Fact]
    public void 同じ内容は同じハッシュ_64文字の16進()
    {
        var hash = Values().ComputeHash();

        Assert.Equal(hash, Values().ComputeHash());
        Assert.Matches("^[0-9a-f]{64}\\z", hash);
    }

    [Theory]
    [InlineData("title")]
    [InlineData("description")]
    [InlineData("location")]
    [InlineData("start")]
    [InlineData("end")]
    public void どの項目が違ってもハッシュが変わる(string field)
    {
        var changed = field switch
        {
            "title" => Values(title: "別の会議"),
            "description" => Values(description: "別の議題"),
            "location" => Values(location: "別の場所"),
            "start" => Values(start: "2026/12/14 09:30:00"),
            _ => Values(end: "2026/12/14 10:30:00"),
        };

        Assert.NotEqual(Values().ComputeHash(), changed.ComputeHash());
    }

    [Fact]
    public void 日時の書式のゆれは同じ値として扱う()
    {
        Assert.Equal(
            Values(start: "2026/12/14 09:00:00").ComputeHash(),
            Values(start: "2026/12/14 9:0:0").ComputeHash());
        Assert.Equal(
            Values(start: "2026/12/14 00:00:00").ComputeHash(),
            Values(start: "2026/12/14").ComputeHash());
    }

    [Fact]
    public void 空の文字列と未設定は同じ_改行の表記もそろえる()
    {
        Assert.Equal(Values(description: null).ComputeHash(), Values(description: "").ComputeHash());
        Assert.Equal(Values(description: "a\nb").ComputeHash(), Values(description: "a\r\nb").ComputeHash());
    }

    [Fact]
    public void 読めない日時でも例外にならず_同じ値どうしなら一致する()
    {
        Assert.Equal(Values(start: "あした").ComputeHash(), Values(start: "あした").ComputeHash());
        Assert.NotEqual(Values(start: "あした").ComputeHash(), Values(start: "きのう").ComputeHash());
    }

    [Fact]
    public void 項目の境目をまたいで同じ並びになっても区別する()
    {
        Assert.NotEqual(
            Values(title: "ab", description: "c").ComputeHash(),
            Values(title: "a", description: "bc").ComputeHash());
    }
}
