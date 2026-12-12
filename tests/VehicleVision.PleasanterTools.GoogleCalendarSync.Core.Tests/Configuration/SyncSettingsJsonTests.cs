using System.Text.Json;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Tests.Configuration;

public class SyncSettingsJsonTests
{
    private const string Full = """
        {
          "id": "sales",
          "siteId": 12345,
          "googleCalendarId": "team@group.calendar.google.com",
          "apiKeyUserTimeZoneId": "Asia/Tokyo",
          "direction": "googleToPleasanter",
          "detection": { "mode": "webhook", "intervalSeconds": 900 },
          "recurrence": { "mode": "expand", "windowPastDays": 7, "windowFutureDays": 90, "writeBack": "none" },
          "mapping": { "from": "DateA", "to": "DateB", "title": "Title", "description": "Body", "location": "ClassA" },
          "allDay": "always",
          "delete": "logical",
          "logicalDelete": { "column": "Status", "value": "900" }
        }
        """;

    [Fact]
    public void 決めた書式のJSONを読める()
    {
        var s = SyncSettingsJson.Parse(Full);

        Assert.Equal("sales", s.Id);
        Assert.Equal(12345, s.SiteId);
        Assert.Equal(SyncDirection.GoogleToPleasanter, s.Direction);
        Assert.Equal(DetectionMode.Webhook, s.Detection.Mode);
        Assert.Equal(900, s.Detection.IntervalSeconds);
        Assert.Equal(RecurrenceWriteBack.None, s.Recurrence.WriteBack);
        Assert.Equal("DateA", s.Mapping.From);
        Assert.Equal("ClassA", s.Mapping.Location);
        Assert.Equal(AllDayMode.Always, s.AllDay);
        Assert.Equal("Status", s.LogicalDelete?.Column);
        Assert.Empty(SyncSettingsValidator.Validate(s));
    }

    [Fact]
    public void 省略した項目は既定値になる()
    {
        var s = SyncSettingsJson.Parse("""{ "id": "a", "siteId": 1, "googleCalendarId": "a@example.com" }""");

        Assert.Equal(DetectionMode.Polling, s.Detection.Mode);
        Assert.Equal("StartTime", s.Mapping.From);
        Assert.Equal(DeleteMode.Logical, s.Delete);
    }

    [Fact]
    public void 書いて読み直すと同じになる()
    {
        var original = SyncSettingsJson.Parse(Full);
        var json = SyncSettingsJson.Serialize(original);

        Assert.Equal(original, SyncSettingsJson.Parse(json));
        Assert.Contains("\"googleToPleasanter\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void 未知の項目は綴りの誤りとして拒否する()
    {
        Assert.Throws<JsonException>(() => SyncSettingsJson.Parse("""{ "id": "a", "siteID": 1 }"""));
    }

    [Theory]
    [InlineData("""{ "direction": "both2" }""")]
    [InlineData("""{ "direction": 1 }""")]
    public void 未知の列挙値と数値は拒否する(string json)
    {
        Assert.Throws<JsonException>(() => SyncSettingsJson.Parse(json));
    }

    [Fact]
    public void 省略不可の項目へのnullは拒否する()
    {
        Assert.Throws<JsonException>(() => SyncSettingsJson.Parse("""{ "id": "a", "mapping": null }"""));
    }

    [Fact]
    public void 認証情報の項目は受け付けない()
    {
        // 認証情報は設定へ置かない（DB へ暗号化して保存する）。JSON に書かれたら黙って無視せず拒否する。
        Assert.Throws<JsonException>(() => SyncSettingsJson.Parse("""{ "id": "a", "credential": "secret" }"""));
        Assert.Throws<JsonException>(() => SyncSettingsJson.Parse("""{ "id": "a", "apiKey": "secret" }"""));
    }
}
