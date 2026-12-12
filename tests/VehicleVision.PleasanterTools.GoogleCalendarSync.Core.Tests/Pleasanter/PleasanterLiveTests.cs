using System.Text.Json.Nodes;
using VehicleVision.PleasanterTools.DotNetClient;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Pleasanter;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Tests.Pleasanter;

/// <summary>
/// <b>実機の Pleasanter に対する確認</b>（Issue #13）。環境変数があるときだけ流れる。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ <b>環境変数を設定していないと、中身は何も流れずに緑になる</b>。その緑を「通った」と読まないこと
/// （CI は設定しない）。実機で確かめるときは、次を設定して流す。
/// </para>
/// <list type="bullet">
/// <item><c>GOOGLECALENDARSYNC_TEST_PLEASANTER_URL</c>: 例 <c>http://127.0.0.1:5000</c>（<c>http</c> はループバックだけ）</item>
/// <item><c>GOOGLECALENDARSYNC_TEST_PLEASANTER_APIKEY</c>: テスト用の API キー（<b>コードや Git へ置かない</b>）</item>
/// <item><c>GOOGLECALENDARSYNC_TEST_PLEASANTER_SITE_YMD</c>: 期限付きテーブルのサイト ID。<c>StartTime</c>・<c>CompletionTime</c> が既定の書式（<c>Ymd</c>）で、
///   <c>DateA</c>・<c>DateB</c>（既定の書式）がエディタの列に載っている</item>
/// <item><c>GOOGLECALENDARSYNC_TEST_PLEASANTER_SITE_YMDHM</c>: 同じく、<c>StartTime</c>・<c>CompletionTime</c> の書式が <c>Ymdhm</c> のサイト ID</item>
/// <item><c>GOOGLECALENDARSYNC_TEST_PLEASANTER_TIMEZONE</c>: API キー利用者の <c>TimeZone</c>（既定 <c>Asia/Tokyo</c>）</item>
/// </list>
/// 作ったレコードは、各テストの最後に削除する。同期の本体を当てるテスト（Google.Tests の <c>PleasanterLiveSyncTests</c>）は、<b>対象のサイトを空にして</b>流す。
/// </remarks>
public sealed class PleasanterLiveTests
{
    private const string Prefix = "GOOGLECALENDARSYNC_TEST_PLEASANTER_";

    private sealed record Live(PleasanterRecordClient Client, long SiteYmd, long SiteYmdhm, TimeZoneInfo TimeZone);

    private static Live? TryCreate()
    {
        var url = Environment.GetEnvironmentVariable(Prefix + "URL");
        var key = Environment.GetEnvironmentVariable(Prefix + "APIKEY");
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(key) ||
            !long.TryParse(Environment.GetEnvironmentVariable(Prefix + "SITE_YMD"), out var ymd) ||
            !long.TryParse(Environment.GetEnvironmentVariable(Prefix + "SITE_YMDHM"), out var ymdhm))
        {
            return null;
        }

        Assert.True(
            PleasanterDateTime.TryFindTimeZone(Environment.GetEnvironmentVariable(Prefix + "TIMEZONE") ?? "Asia/Tokyo", out var zone));
        var options = new PleasanterOptions { BaseUrl = url, ApiKey = key, DetectServerVersion = false };
        return new Live(new PleasanterRecordClient(new PleasanterApiClient(PleasanterHttp.CreateClient(), options)), ymd, ymdhm, zone);
    }

    private static SyncSettings Settings(string from, string to) => new()
    {
        Id = "live",
        SiteId = 1,
        GoogleCalendarId = "live@example.com",
        ApiKeyUserTimeZoneId = "Asia/Tokyo",
        Mapping = new ColumnMapping { From = from, To = to },
    };

    /// <summary>終日を書いて読み戻し、同じ予定になること。作ったレコードは消す。</summary>
    private static async Task AssertRoundTripAsync(Live live, long siteId, string from, string to, EventTiming timing)
    {
        var site = await live.Client.GetSiteAsync(siteId);
        var resolution = SiteTimingResolver.Resolve(Settings(from, to), site);
        Assert.True(resolution.IsValid, string.Join(" / ", resolution.Errors.Select(e => e.Message)));
        var resolved = resolution.Timing!;
        Assert.Equal(timing is AllDayTiming, resolved.AllDay);

        var period = EventTimingConverter.ToPleasanter(timing, resolved.StartFormat, resolved.EndFormat, live.TimeZone);
        var id = await live.Client.CreateAsync(siteId, new Dictionary<string, JsonNode?>
        {
            ["Title"] = "gcs-live",
            [from] = period.Start,
            [to] = period.End,
        });
        try
        {
            var record = await live.Client.GetAsync(id);

            Assert.NotNull(record);
            var read = EventTimingConverter.FromPleasanter(record!.Get(from), record.Get(to), resolved.AllDay, live.TimeZone);
            Assert.Equal(timing, read);
        }
        finally
        {
            await live.Client.DeleteAsync(id);
        }
    }

    private static readonly AllDayTiming ThreeDays = new(new DateOnly(2031, 3, 1), new DateOnly(2031, 3, 3));

    private static readonly TimedTiming Meeting = new(
        new DateTimeOffset(2031, 3, 1, 9, 0, 0, TimeSpan.FromHours(9)), new DateTimeOffset(2031, 3, 1, 10, 30, 0, TimeSpan.FromHours(9)));

    [Fact]
    public async Task 既定の書式の期限付きテーブルは_終了日を含む日付で書いて読み戻せる_CompletionTime()
    {
        if (TryCreate() is not { } live)
        {
            return;
        }

        // CompletionTime（Ymd）は、保存値が表示値の翌日になる。API の読み書きは表示値（終了日を含む）側
        await AssertRoundTripAsync(live, live.SiteYmd, "StartTime", "CompletionTime", ThreeDays);
    }

    [Fact]
    public async Task 拡張の日付列は_補正なしで_終了日を含む日付のまま書いて読み戻せる_DateA_DateB()
    {
        if (TryCreate() is not { } live)
        {
            return;
        }

        await AssertRoundTripAsync(live, live.SiteYmd, "DateA", "DateB", ThreeDays);
    }

    [Fact]
    public async Task 時刻付きの書式は_時間指定を書いて読み戻せる()
    {
        if (TryCreate() is not { } live)
        {
            return;
        }

        await AssertRoundTripAsync(live, live.SiteYmdhm, "StartTime", "CompletionTime", Meeting);
    }

    [Fact]
    public async Task 更新の差分は_以降の条件で絞れ_更新と削除と1件の取得ができる()
    {
        if (TryCreate() is not { } live)
        {
            return;
        }

        var id = await live.Client.CreateAsync(live.SiteYmdhm, new Dictionary<string, JsonNode?>
        {
            ["Title"] = "gcs-live-list",
            ["StartTime"] = "2031/03/02 09:00:00",
            ["CompletionTime"] = "2031/03/02 10:00:00",
        });
        try
        {
            var created = await live.Client.GetAsync(id);
            Assert.NotNull(created);
            var updated = PleasanterDateTime.ParseWallClock(created!.UpdatedTime)!.Value;

            // その日時以降: 境界を含む。1 時間後以降には含まれない
            var since = await live.Client.ListUpdatedAsync(live.SiteYmdhm, updated, 0, 200);
            Assert.Contains(id, since.Records.Select(r => r.Id));
            Assert.Equal(since.Records.Select(r => r.UpdatedTime), since.Records.Select(r => r.UpdatedTime).OrderBy(t => t, StringComparer.Ordinal));
            var later = await live.Client.ListUpdatedAsync(live.SiteYmdhm, updated.AddHours(1), 0, 200);
            Assert.DoesNotContain(id, later.Records.Select(r => r.Id));

            await live.Client.UpdateAsync(id, new Dictionary<string, JsonNode?> { ["Title"] = "gcs-live-list-2" });
            Assert.Equal("gcs-live-list-2", (await live.Client.GetAsync(id))!.Get("Title"));
        }
        finally
        {
            await live.Client.DeleteAsync(id);
        }

        Assert.Null(await live.Client.GetAsync(id));
    }

    [Fact]
    public async Task 存在しないレコードは_取得はnull_更新と削除は404のPermanentで返る()
    {
        if (TryCreate() is not { } live)
        {
            return;
        }

        // 実機は、存在しない ID の更新・削除を 403 で返す。クライアントが取得して 404 にそろえる
        const long missing = 987654321;
        Assert.Null(await live.Client.GetAsync(missing));
        var update = await Assert.ThrowsAsync<PleasanterCallException>(
            () => live.Client.UpdateAsync(missing, new Dictionary<string, JsonNode?> { ["Title"] = "x" }));
        var delete = await Assert.ThrowsAsync<PleasanterCallException>(() => live.Client.DeleteAsync(missing));
        Assert.Equal(404, update.StatusCode);
        Assert.Equal(404, delete.StatusCode);
        Assert.Equal(PleasanterErrorKind.Permanent, delete.Kind);
    }
}
