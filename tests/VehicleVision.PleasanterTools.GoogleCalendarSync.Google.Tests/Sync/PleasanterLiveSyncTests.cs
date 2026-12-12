using System.Text.Json.Nodes;
using VehicleVision.PleasanterTools.Core.Data;
using VehicleVision.PleasanterTools.Core.Security;
using VehicleVision.PleasanterTools.DotNetClient;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Pleasanter;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Data;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Sync;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Tests.Sync;

/// <summary>
/// 同期の本体（Google → Pleasanter・Pleasanter → Google・競合）を、<b>実機の Pleasanter</b>に当てる（Issue #13）。Google は差し替え。
/// 環境変数があるときだけ流れる（<c>PleasanterLiveTests</c> in Core.Tests と同じ変数）。
/// </summary>
/// <remarks>
/// ⚠️ <b>環境変数を設定していないと、中身は何も流れずに緑になる</b>。その緑を「通った」と読まないこと。
/// <b>対象のサイトは空にしておく</b>（全件を読むため、既存のレコードも Google へ送る対象になる）。
/// 確かめたいこと: <b>書いた内容を読み戻したハッシュが、書いたときのハッシュと一致する</b>
/// （一致しないと、自分の書き込みが変更に見えて、双方向でループする）。
/// </remarks>
public sealed partial class PleasanterToGoogleSyncTests
{
    private const string LivePrefix = "GOOGLECALENDARSYNC_TEST_PLEASANTER_";

    private static (PleasanterRecordClient Client, long SiteYmd, long SiteYmdhm)? TryLive()
    {
        var url = Environment.GetEnvironmentVariable(LivePrefix + "URL");
        var key = Environment.GetEnvironmentVariable(LivePrefix + "APIKEY");
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(key) ||
            !long.TryParse(Environment.GetEnvironmentVariable(LivePrefix + "SITE_YMD"), out var ymd) ||
            !long.TryParse(Environment.GetEnvironmentVariable(LivePrefix + "SITE_YMDHM"), out var ymdhm))
        {
            return null;
        }

        var options = new PleasanterOptions { BaseUrl = url, ApiKey = key, DetectServerVersion = false };
        return (new PleasanterRecordClient(new PleasanterApiClient(PleasanterHttp.CreateClient(), options)), ymd, ymdhm);
    }

    /// <summary>実機の Pleasanter と、差し替えの Google をつないだ 1 組。</summary>
    private async Task<Rig> BuildLiveAsync(PleasanterRecordClient client, long siteId)
    {
        var cs = $"Data Source={_path};Pooling=False";
        GoogleCalendarSyncDatabase.Instance.Migrator.MigrateUp(DatabaseProvider.Sqlite, cs);
        var factory = new DbConnectionFactory(DatabaseProvider.Sqlite, cs);
        var settings = Settings() with { SiteId = siteId, Mapping = new ColumnMapping { Location = null } };
        var configs = new SyncConfigStore(factory, new SecretProtector(SecretProtector.GenerateKey()));
        await configs.CreateAsync(settings);

        var google = new FakeGoogle();
        var links = new EventLinkStore(factory);
        var states = new SyncStateStore(factory);
        var reader = new GoogleCalendarChangeReader(google, new RetryOptions(1), (_, _) => Task.CompletedTask);
        // 実機の「今」を使う（定期ではない予定は期間で絞らない）
        return new Rig(
            new PleasanterToGoogleSync(google, client, links, states),
            new GoogleToPleasanterSync(reader, client, links, states),
            google, null!, links, states, settings, configs);
    }

    private static async Task DeleteAllCreatedAsync(PleasanterRecordClient client, EventLinkStore links)
    {
        foreach (var link in await links.ListAsync("cfg1", includeDeleted: true))
        {
            try
            {
                await client.DeleteAsync(link.PleasanterReferenceId);
            }
            catch (PleasanterCallException)
            {
                // 既に無い
            }
        }
    }

    [Fact]
    public async Task 実機_時間指定の予定は_書いて読み戻してもハッシュが一致し_行き来してもループしない()
    {
        if (TryLive() is not { } live)
        {
            return;
        }

        var rig = await BuildLiveAsync(live.Client, live.SiteYmdhm);
        try
        {
            var ev = rig.Google.AddInGoogle(new GoogleEventDraft(
                "実機の会議", "議題", null,
                new TimedTiming(DateTimeOffset.Parse("2031-03-04T09:00:00+09:00"), DateTimeOffset.Parse("2031-03-04T10:30:00+09:00"))));

            var first = await rig.ToPleasanter.RunAsync(rig.Settings);
            Assert.Equal(1, first.Created);

            // Pleasanter → Google: 書いた内容を読み戻したハッシュが一致するので、何も送らない
            var back = await rig.ToGoogle.RunAsync(rig.Settings, fullScan: true);
            Assert.Equal(0, back.Created + back.Updated + back.Deleted);
            Assert.Equal(1, back.Unchanged);
            Assert.Equal(0, rig.Google.WriteCount);

            // Google → Pleasanter をもう一度: 変更なし
            var again = await rig.ToPleasanter.RunAsync(rig.Settings);
            Assert.Equal(0, again.Updated + again.Created);

            // 利用者が Pleasanter で変える → Google へ 1 回。戻ってきても何も書かない
            var link = (await rig.Links.FindByGoogleEventIdAsync("cfg1", ev.Id))!;
            await live.Client.UpdateAsync(link.PleasanterReferenceId, new Dictionary<string, JsonNode?> { ["Title"] = "実機の会議（変更）" });
            var pushed = await rig.ToGoogle.RunAsync(rig.Settings);
            Assert.Equal(1, pushed.Updated);
            Assert.Equal("実機の会議（変更）", rig.Google.Events[ev.Id].Event.Summary);
            var echoed = await rig.ToPleasanter.RunAsync(rig.Settings);
            Assert.Equal(0, echoed.Updated + echoed.Created);
            var settled = await rig.ToGoogle.RunAsync(rig.Settings);
            Assert.Equal(0, settled.Updated + settled.Created);
        }
        finally
        {
            await DeleteAllCreatedAsync(live.Client, rig.Links);
        }
    }

    [Fact]
    public async Task 実機_終日の予定は_終了日を含む日付で書いて読み戻してもハッシュが一致し_ループしない()
    {
        if (TryLive() is not { } live)
        {
            return;
        }

        var rig = await BuildLiveAsync(live.Client, live.SiteYmd);
        try
        {
            // Google の終日: 2031/03/05〜03/07（end.date は排他的な 03/08）
            var ev = rig.Google.AddInGoogle(new GoogleEventDraft(
                "実機の出張", null, null, new AllDayTiming(new DateOnly(2031, 3, 5), new DateOnly(2031, 3, 7))));

            Assert.Equal(1, (await rig.ToPleasanter.RunAsync(rig.Settings)).Created);
            var link = (await rig.Links.FindByGoogleEventIdAsync("cfg1", ev.Id))!;
            var record = (await live.Client.GetAsync(link.PleasanterReferenceId))!;
            // 実機の読み出しは、終了日を含む日付（保存値は翌日だが、API の読み書きは表示値側）
            Assert.Equal(new DateOnly(2031, 3, 5), DateOnly.FromDateTime(PleasanterDateTime.ParseWallClock(record.Get("StartTime"))!.Value));
            Assert.Equal(new DateOnly(2031, 3, 7), DateOnly.FromDateTime(PleasanterDateTime.ParseWallClock(record.Get("CompletionTime"))!.Value));

            var back = await rig.ToGoogle.RunAsync(rig.Settings, fullScan: true);
            Assert.Equal(0, back.Created + back.Updated + back.Deleted);
            Assert.Equal(1, back.Unchanged);
            Assert.Equal(0, rig.Google.WriteCount);

            // Google 側で終了日を伸ばす → Pleasanter へ 1 回。戻しても変わらない
            rig.Google.EditInGoogle(ev.Id, new GoogleEventDraft(
                "実機の出張", null, null, new AllDayTiming(new DateOnly(2031, 3, 5), new DateOnly(2031, 3, 8))));
            Assert.Equal(1, (await rig.ToPleasanter.RunAsync(rig.Settings)).Updated);
            var after = (await live.Client.GetAsync(link.PleasanterReferenceId))!;
            Assert.Equal(new DateOnly(2031, 3, 8), DateOnly.FromDateTime(PleasanterDateTime.ParseWallClock(after.Get("CompletionTime"))!.Value));
            var settled = await rig.ToGoogle.RunAsync(rig.Settings);
            Assert.Equal(0, settled.Updated + settled.Created);
            Assert.Equal(0, rig.Google.WriteCount);
        }
        finally
        {
            await DeleteAllCreatedAsync(live.Client, rig.Links);
        }
    }
}
