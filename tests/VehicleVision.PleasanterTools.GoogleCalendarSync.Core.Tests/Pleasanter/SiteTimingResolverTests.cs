using System.Text.Json.Nodes;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Pleasanter;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Tests.Pleasanter;

public sealed class SiteTimingResolverTests
{
    private static SyncSettings Settings(string from = "StartTime", string to = "CompletionTime", AllDayMode mode = AllDayMode.Auto) =>
        new()
        {
            Id = "a",
            SiteId = 1,
            GoogleCalendarId = "a@example.com",
            ApiKeyUserTimeZoneId = "Asia/Tokyo",
            Delete = DeleteMode.Physical,
            AllDay = mode,
            Mapping = new ColumnMapping { From = from, To = to },
        };

    /// <summary>Columns に載せる列の書式。<c>null</c> なら SiteSettings 自体を返さない（管理権限なし）。</summary>
    private static PleasanterSiteInfo Site(string type, Dictionary<string, string>? formats)
    {
        var data = new JsonObject { ["SiteId"] = 1, ["ReferenceType"] = type };
        if (formats is not null)
        {
            var columns = new JsonArray();
            foreach (var (name, format) in formats)
            {
                columns.Add(new JsonObject { ["ColumnName"] = name, ["EditorFormat"] = format });
            }

            data["SiteSettings"] = new JsonObject { ["Columns"] = columns };
        }

        return new PleasanterSiteInfo(1, type, data);
    }

    [Fact]
    public void 既定の書式は日付のみ_終日になる()
    {
        // Pleasanter は既定と違う列だけ Columns へ出す。載っていなければ既定の Ymd
        var result = SiteTimingResolver.Resolve(Settings(), Site("Issues", []));

        Assert.True(result.IsValid);
        Assert.Equal(new ResolvedTiming(true, ColumnTimeFormat.DateOnly, ColumnTimeFormat.DateOnly), result.Timing);
    }

    [Theory]
    [InlineData("Ymdhm")]
    [InlineData("Ymdhms")]
    public void 両方に時刻があれば時間指定(string format)
    {
        var result = SiteTimingResolver.Resolve(
            Settings(),
            Site("Issues", new() { ["StartTime"] = format, ["CompletionTime"] = format }));

        Assert.Equal(new ResolvedTiming(false, ColumnTimeFormat.DateTime, ColumnTimeFormat.DateTime), result.Timing);
    }

    [Fact]
    public void 片方だけ時刻があれば時間指定()
    {
        var result = SiteTimingResolver.Resolve(Settings(), Site("Issues", new() { ["StartTime"] = "Ymdhm" }));

        Assert.Equal(new ResolvedTiming(false, ColumnTimeFormat.DateTime, ColumnTimeFormat.DateOnly), result.Timing);
    }

    [Fact]
    public void 拡張列でもDate001からDate999でも読める()
    {
        var result = SiteTimingResolver.Resolve(
            Settings("DateA", "Date150"),
            Site("Results", new() { ["DateA"] = "Ymdhm", ["Date150"] = "Ymdhm" }));

        Assert.True(result.IsValid);
        Assert.False(result.Timing!.AllDay);
    }

    [Theory]
    [InlineData(AllDayMode.Always, true)]
    [InlineData(AllDayMode.Never, false)]
    public void 常に終日_常に時間指定は書式を見ない(AllDayMode mode, bool expected)
    {
        var result = SiteTimingResolver.Resolve(
            Settings(mode: mode), Site("Issues", new() { ["StartTime"] = "Ymdhm", ["CompletionTime"] = "Ymdhm" }));

        Assert.Equal(expected, result.Timing!.AllDay);
        Assert.Equal(ColumnTimeFormat.DateTime, result.Timing.StartFormat);
    }

    [Fact]
    public void 結果テーブルでStartTimeとCompletionTimeは使えない()
    {
        var result = SiteTimingResolver.Resolve(Settings(), Site("Results", []));

        Assert.False(result.IsValid);
        Assert.Equal(["mapping.from", "mapping.to"], result.Errors.Select(e => e.Path));
    }

    [Fact]
    public void 結果テーブルでも日付の拡張列なら使える()
    {
        Assert.True(SiteTimingResolver.Resolve(Settings("DateA", "DateB"), Site("Results", [])).IsValid);
    }

    [Theory]
    [InlineData("Sites")]
    [InlineData("Wikis")]
    public void 予定を持たないサイトの種類は拒否する(string type)
    {
        var result = SiteTimingResolver.Resolve(Settings("DateA", "DateB"), Site(type, []));

        Assert.Contains("siteId", result.Errors.Select(e => e.Path));
    }

    [Fact]
    public void 管理権限が無くSiteSettingsが返らないと_自動判定はエラーで案内する()
    {
        var result = SiteTimingResolver.Resolve(Settings(), Site("Issues", null));

        Assert.False(result.IsValid);
        Assert.Contains("allDay", result.Errors.Select(e => e.Path));
        Assert.Contains("管理権限", result.Errors[0].Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(AllDayMode.Always)]
    [InlineData(AllDayMode.Never)]
    public void 管理権限が無くてもalwaysとneverなら動く(AllDayMode mode)
    {
        var result = SiteTimingResolver.Resolve(Settings(mode: mode), Site("Issues", null));

        Assert.True(result.IsValid);
        Assert.Equal(mode == AllDayMode.Always, result.Timing!.AllDay);
    }

    [Fact]
    public void 未知の書式はエラー()
    {
        var result = SiteTimingResolver.Resolve(Settings(), Site("Issues", new() { ["StartTime"] = "Zzz" }));

        Assert.False(result.IsValid);
        Assert.Equal("mapping.from", result.Errors[0].Path);
    }
}
