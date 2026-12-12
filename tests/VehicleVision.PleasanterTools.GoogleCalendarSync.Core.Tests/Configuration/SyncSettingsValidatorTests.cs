using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Tests.Configuration;

public class SyncSettingsValidatorTests
{
    private static SyncSettings Valid() => new()
    {
        Id = "sales",
        SiteId = 12345,
        GoogleCalendarId = "team@group.calendar.google.com",
        ApiKeyUserTimeZoneId = "Asia/Tokyo",
        LogicalDelete = new() { Column = "Status", Value = "900" },
    };

    private static string[] Paths(SyncSettings settings) =>
        SyncSettingsValidator.Validate(settings).Select(e => e.Path).ToArray();

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("Not/AZone")]
    public void APIキー利用者のタイムゾーンは必須で_実在するものだけ(string id) =>
        Assert.Contains("apiKeyUserTimeZoneId", Paths(Valid() with { ApiKeyUserTimeZoneId = id }));

    [Theory]
    [InlineData("Asia/Tokyo")]
    [InlineData("UTC")]
    public void 実在するタイムゾーンは通る(string id) =>
        Assert.DoesNotContain("apiKeyUserTimeZoneId", Paths(Valid() with { ApiKeyUserTimeZoneId = id }));

    [Fact]
    public void 既定値の設定は有効()
    {
        Assert.Empty(SyncSettingsValidator.Validate(Valid()));
    }

    [Fact]
    public void 既定値は決定どおり()
    {
        var settings = new SyncSettings();
        Assert.Equal(SyncDirection.Both, settings.Direction);
        Assert.Equal(DetectionMode.Polling, settings.Detection.Mode);
        Assert.Equal(RecurrenceMode.Expand, settings.Recurrence.Mode);
        Assert.Equal(RecurrenceWriteBack.InstanceOnly, settings.Recurrence.WriteBack);
        Assert.Equal(30, settings.Recurrence.WindowPastDays);
        Assert.Equal(365, settings.Recurrence.WindowFutureDays);
        Assert.Equal(AllDayMode.Auto, settings.AllDay);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-sales")]
    [InlineData("sales calendar")]
    [InlineData("営業")]
    public void IDの形が不正ならエラー(string id)
    {
        Assert.Contains("id", Paths(Valid() with { Id = id }));
    }

    [Fact]
    public void IDの末尾の改行はエラー()
    {
        Assert.Contains("id", Paths(Valid() with { Id = "sales\n" }));
    }

    [Fact]
    public void IDが65文字ならエラー()
    {
        Assert.Contains("id", Paths(Valid() with { Id = new string('a', 65) }));
        Assert.DoesNotContain("id", Paths(Valid() with { Id = new string('a', 64) }));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void サイトIDは1以上(long siteId)
    {
        Assert.Contains("siteId", Paths(Valid() with { SiteId = siteId }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a b@example.com")]
    [InlineData("a\n@example.com")]
    public void カレンダーIDが不正ならエラー(string calendarId)
    {
        Assert.Contains("googleCalendarId", Paths(Valid() with { GoogleCalendarId = calendarId }));
    }

    [Theory]
    [InlineData(9, true)]
    [InlineData(10, false)]
    [InlineData(86400, false)]
    [InlineData(86401, true)]
    public void ポーリング間隔の境界(int seconds, bool error)
    {
        var settings = Valid() with { Detection = new() { IntervalSeconds = seconds } };
        Assert.Equal(error, Paths(settings).Contains("detection.intervalSeconds"));
    }

    [Fact]
    public void 未知の列挙値はエラー()
    {
        var settings = Valid() with
        {
            Direction = (SyncDirection)99,
            AllDay = (AllDayMode)99,
            Detection = new() { Mode = (DetectionMode)99 },
            Recurrence = new() { Mode = (RecurrenceMode)99, WriteBack = (RecurrenceWriteBack)99 },
            Delete = (DeleteMode)99,
        };
        var paths = Paths(settings);
        Assert.Contains("direction", paths);
        Assert.Contains("allDay", paths);
        Assert.Contains("detection.mode", paths);
        Assert.Contains("recurrence.mode", paths);
        Assert.Contains("recurrence.writeBack", paths);
        Assert.Contains("delete", paths);
    }

    [Theory]
    [InlineData(-1, 365, true)]
    [InlineData(0, 365, false)]
    [InlineData(3650, 0, false)]
    [InlineData(3651, 365, true)]
    public void 展開期間の境界(int past, int future, bool error)
    {
        var settings = Valid() with { Recurrence = new() { WindowPastDays = past, WindowFutureDays = future } };
        Assert.Equal(error, Paths(settings).Any(p => p.StartsWith("recurrence.window", StringComparison.Ordinal)));
    }

    [Fact]
    public void 展開期間が両方0日ならエラー()
    {
        var settings = Valid() with { Recurrence = new() { WindowPastDays = 0, WindowFutureDays = 0 } };
        Assert.Contains("recurrence", Paths(settings));
    }

    [Fact]
    public void 定期イベントを無視する設定では期間を検査しない()
    {
        var settings = Valid() with { Recurrence = new() { Mode = RecurrenceMode.Ignore, WindowPastDays = -5 } };
        Assert.Empty(Paths(settings));
    }

    [Theory]
    [InlineData("StartTime", false)]
    [InlineData("CompletionTime", false)]
    [InlineData("DateA", false)]
    [InlineData("DateZ", false)]
    [InlineData("Date001", false)]
    [InlineData("Date010", false)]
    [InlineData("Date100", false)]
    [InlineData("Date999", false)]
    [InlineData("Date000", true)]
    [InlineData("Date1000", true)]
    [InlineData("Date01", true)]
    [InlineData("Date0001", true)]
    [InlineData("DateA1", true)]
    [InlineData("Date１２３", true)]
    [InlineData("DateA\n", true)]
    [InlineData("Date", true)]
    [InlineData("DateAA", true)]
    [InlineData("Datea", true)]
    [InlineData("ClassA", true)]
    [InlineData("", true)]
    public void 開始の列は日付の列だけ(string column, bool error)
    {
        var settings = Valid() with { Mapping = new() { From = column, To = "CompletionTime" } };
        Assert.Equal(error, Paths(settings).Contains("mapping.from"));
    }

    [Fact]
    public void 開始と終了にDateXを任意に指定できる()
    {
        var settings = Valid() with { Mapping = new() { From = "DateB", To = "DateC" } };
        Assert.Empty(Paths(settings));
    }

    [Fact]
    public void 親のIDの列は任意で_他の項目と同じ列や不正な列名はエラー()
    {
        Assert.Empty(Paths(Valid() with { Mapping = new() { RecurringEventId = "ClassB" } }));
        Assert.Contains("mapping", Paths(Valid() with { Mapping = new() { RecurringEventId = "Title" } }));
        Assert.Contains("mapping.recurringEventId", Paths(Valid() with { Mapping = new() { RecurringEventId = "Class B" } }));
    }

    [Fact]
    public void 開始と終了が同じ列ならエラー()
    {
        var settings = Valid() with { Mapping = new() { From = "DateA", To = "DateA" } };
        Assert.Contains("mapping", Paths(settings));
    }

    [Fact]
    public void 同じ列を複数の項目へ割り当てるとエラー()
    {
        var settings = Valid() with { Mapping = new() { Title = "Title", Description = "title" } };
        Assert.Contains("mapping", Paths(settings));
    }

    [Theory]
    [InlineData("Class A")]
    [InlineData("1Class")]
    [InlineData("Class-A")]
    public void 列名は英数字だけ(string column)
    {
        var settings = Valid() with { Mapping = new() { Location = column } };
        Assert.Contains("mapping.location", Paths(settings));
    }

    [Fact]
    public void 説明と場所は省略できる()
    {
        var settings = Valid() with { Mapping = new() { Description = null, Location = null } };
        Assert.Empty(Paths(settings));
    }

    [Fact]
    public void タイトルは必須()
    {
        var settings = Valid() with { Mapping = new() { Title = "" } };
        Assert.Contains("mapping.title", Paths(settings));
    }

    [Fact]
    public void 論理削除は列と値の指定が必要()
    {
        Assert.Contains("logicalDelete", Paths(Valid() with { Delete = DeleteMode.Logical, LogicalDelete = null }));
        Assert.Contains("logicalDelete.column", Paths(Valid() with { LogicalDelete = new() { Column = "", Value = "1" } }));
        Assert.Contains("logicalDelete.value", Paths(Valid() with { LogicalDelete = new() { Column = "Status", Value = "" } }));
    }

    [Fact]
    public void 論理削除の列は同期する項目と重ならない()
    {
        var settings = Valid() with { LogicalDelete = new() { Column = "Title", Value = "x" } };
        Assert.Contains("logicalDelete.column", Paths(settings));
    }

    [Fact]
    public void 物理削除では論理削除の指定を受け付けない()
    {
        Assert.Contains("logicalDelete", Paths(Valid() with { Delete = DeleteMode.Physical }));
        Assert.Empty(Paths(Valid() with { Delete = DeleteMode.Physical, LogicalDelete = null }));
    }

    [Fact]
    public void 複数の問題はまとめて返す()
    {
        var settings = Valid() with { Id = "", SiteId = 0, GoogleCalendarId = "" };
        var paths = Paths(settings);
        Assert.Contains("id", paths);
        Assert.Contains("siteId", paths);
        Assert.Contains("googleCalendarId", paths);
    }

    [Fact]
    public void 同じGoogleカレンダーを複数の設定に入れるとエラー()
    {
        var a = Valid() with { Id = "a", GoogleCalendarId = "Team@Example.com" };
        var b = Valid() with { Id = "b", GoogleCalendarId = "team@EXAMPLE.com", SiteId = 2 };
        var errors = SyncSettingsValidator.ValidateAll([a, b]);
        var error = Assert.Single(errors);
        Assert.Contains("googleCalendarId", error.Path);
        Assert.Contains("a", error.Path);
        Assert.Contains("b", error.Path);
    }

    [Fact]
    public void 設定のIDの重複はエラー()
    {
        var a = Valid() with { Id = "same", GoogleCalendarId = "a@example.com" };
        var b = Valid() with { Id = "SAME", GoogleCalendarId = "b@example.com" };
        Assert.Contains(SyncSettingsValidator.ValidateAll([a, b]), e => e.Path.EndsWith(": id", StringComparison.Ordinal));
    }

    [Fact]
    public void 別のカレンダーは別の設定にできる()
    {
        var a = Valid() with { Id = "a", GoogleCalendarId = "a@example.com" };
        var b = Valid() with { Id = "b", GoogleCalendarId = "b@example.com" };
        Assert.Empty(SyncSettingsValidator.ValidateAll([a, b]));
    }

    [Fact]
    public void 一覧の検証は各設定の問題へ設定のIDを付ける()
    {
        var bad = Valid() with { Id = "bad", SiteId = 0 };
        var error = Assert.Single(SyncSettingsValidator.ValidateAll([bad]));
        Assert.Equal("bad: siteId", error.Path);
    }
}
