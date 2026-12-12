using VehicleVision.PleasanterTools.DotNetClient;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Data;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Tests.Sync;

/// <summary>
/// 競合と削除のパターン別のテスト（Issue #12）。差し替え・DB は <see cref="PleasanterToGoogleSyncTests"/> と同じ。
/// 時刻は、Pleasanter（API キー利用者は Asia/Tokyo）の <c>2026/12/12 10:00:20</c> が、Google の <c>2026-12-12T01:00:20Z</c> と同じ瞬間。
/// </summary>
public sealed partial class PleasanterToGoogleSyncTests
{
    private const string GoogleOlder = "2026-12-12T01:00:10Z";
    private const string GoogleSame = "2026-12-12T01:00:20.700Z";
    private const string GoogleNewer = "2026-12-12T01:00:30Z";
    private const string PleasanterAt = "2026/12/12 10:00:20";

    /// <summary>両側へ反映済み（対応表のハッシュが両側の内容と一致）の 1 件を作る。</summary>
    private static async Task<(long RecordId, string EventId)> SyncedAsync(Rig rig)
    {
        var id = rig.Pleasanter.AddByUser("会議", "2026/12/14 9:00:00", "2026/12/14 10:00:00");
        await rig.RoundAsync();
        await rig.RoundAsync();
        var link = (await rig.Links.FindByReferenceIdAsync("cfg1", id))!;
        return (id, link.GoogleEventId);
    }

    private static string GoogleTitle(Rig rig, string eventId) => rig.Google.Events[eventId].Event.Summary!;

    private static string PleasanterTitle(Rig rig, long id) => rig.Pleasanter.Records[id]["Title"]!.GetValue<string>();

    // ---- 編集どうしの競合 ----

    [Theory]
    [InlineData(GoogleOlder, false)]
    [InlineData(GoogleNewer, true)]
    [InlineData(GoogleSame, true)]
    public async Task 両方で編集したら_最終更新が新しい方を採用し_同時刻はGoogle(string googleAt, bool googleWins)
    {
        var rig = await BuildAsync();
        var (id, eventId) = await SyncedAsync(rig);
        rig.Google.EditInGoogle(eventId, Draft("Google の題"), googleAt);
        rig.Pleasanter.EditByUser(id, "Title", "Pleasanter の題", PleasanterAt);

        var (toPleasanter, toGoogle) = await rig.RoundAsync();

        var expected = googleWins ? "Google の題" : "Pleasanter の題";
        Assert.Equal(expected, GoogleTitle(rig, eventId));
        Assert.Equal(expected, PleasanterTitle(rig, id));
        // 競合を最初に見つけるのは Google → Pleasanter。Google を採用すればそこで決着し、Pleasanter → Google は競合を見ない。
        // Pleasanter を採用したときは、Pleasanter → Google が同じ判定で Google へ送る
        Assert.Equal(1, toPleasanter.Conflicts);
        Assert.Equal(googleWins ? 0 : 1, toGoogle.Conflicts);
    }

    [Theory]
    [InlineData(GoogleOlder, false, false)]
    [InlineData(GoogleOlder, false, true)]
    [InlineData(GoogleNewer, true, false)]
    [InlineData(GoogleNewer, true, true)]
    public async Task 競合の結果は_どちらの向きが先に動いても同じで_その後は書き込みが増えない(string googleAt, bool googleWins, bool toGoogleFirst)
    {
        var rig = await BuildAsync();
        var (id, eventId) = await SyncedAsync(rig);
        rig.Google.EditInGoogle(eventId, Draft("Google の題"), googleAt);
        rig.Pleasanter.EditByUser(id, "Title", "Pleasanter の題", PleasanterAt);

        if (toGoogleFirst)
        {
            await rig.ToGoogle.RunAsync(rig.Settings);
            await rig.ToPleasanter.RunAsync(rig.Settings);
        }
        else
        {
            await rig.ToPleasanter.RunAsync(rig.Settings);
            await rig.ToGoogle.RunAsync(rig.Settings);
        }

        var expected = googleWins ? "Google の題" : "Pleasanter の題";
        Assert.Equal(expected, GoogleTitle(rig, eventId));
        Assert.Equal(expected, PleasanterTitle(rig, id));

        // 決着したあとは、何周しても書き込みが増えない
        await rig.RoundAsync();
        var googleWrites = rig.Google.WriteCount;
        var pleasanterWrites = rig.Pleasanter.WriteCount;
        for (var i = 0; i < 3; i++)
        {
            await rig.RoundAsync();
        }

        Assert.Equal(googleWrites, rig.Google.WriteCount);
        Assert.Equal(pleasanterWrites, rig.Pleasanter.WriteCount);
    }

    [Fact]
    public async Task 片方だけの編集は競合ではない_Googleだけ変えればPleasanterへ_Pleasanterだけ変えればGoogleへ()
    {
        var rig = await BuildAsync();
        var (id, eventId) = await SyncedAsync(rig);

        rig.Google.EditInGoogle(eventId, Draft("Google だけ"), GoogleNewer);
        var first = await rig.RoundAsync();
        Assert.Equal(0, first.ToPleasanter.Conflicts + first.ToGoogle.Conflicts);
        Assert.Equal("Google だけ", PleasanterTitle(rig, id));

        rig.Pleasanter.EditByUser(id, "Title", "Pleasanter だけ", "2026/12/12 10:01:00");
        var second = await rig.RoundAsync();
        Assert.Equal(0, second.ToPleasanter.Conflicts + second.ToGoogle.Conflicts);
        Assert.Equal("Pleasanter だけ", GoogleTitle(rig, eventId));
    }

    [Fact]
    public async Task 両方で同じ内容に編集したら_書き込まない()
    {
        var rig = await BuildAsync();
        var (id, eventId) = await SyncedAsync(rig);
        rig.Google.EditInGoogle(eventId, Draft("同じ題"), GoogleOlder);
        rig.Pleasanter.EditByUser(id, "Title", "同じ題", PleasanterAt);
        var googleWrites = rig.Google.WriteCount;
        var pleasanterWrites = rig.Pleasanter.WriteCount;

        var (toPleasanter, toGoogle) = await rig.RoundAsync();

        Assert.Equal(0, toPleasanter.Conflicts + toGoogle.Conflicts);
        Assert.Equal(googleWrites, rig.Google.WriteCount);
        Assert.Equal(pleasanterWrites, rig.Pleasanter.WriteCount);
        Assert.Equal(1, toPleasanter.Unchanged);
    }

    [Fact]
    public async Task 片方向の設定では_競合を調べず_常に送り元の内容で上書きする()
    {
        // Google → Pleasanter だけ: Pleasanter のほうが新しくても Google で上書き。レコードを読みに行かない
        var toPleasanterOnly = await BuildAsync(Settings(direction: SyncDirection.GoogleToPleasanter));
        var googleEvent = toPleasanterOnly.Google.AddInGoogle(Draft("最初"));
        await toPleasanterOnly.RoundAsync();
        var link = (await toPleasanterOnly.Links.FindByGoogleEventIdAsync("cfg1", googleEvent.Id))!;
        toPleasanterOnly.Pleasanter.EditByUser(link.PleasanterReferenceId, "Title", "Pleasanter の編集", PleasanterAt);
        toPleasanterOnly.Google.EditInGoogle(googleEvent.Id, Draft("Google の編集"), GoogleOlder);
        toPleasanterOnly.Pleasanter.Calls.Clear();

        var result = await toPleasanterOnly.ToPleasanter.RunAsync(toPleasanterOnly.Settings);

        Assert.Equal("Google の編集", PleasanterTitle(toPleasanterOnly, link.PleasanterReferenceId));
        Assert.Equal(0, result.Conflicts);
        Assert.DoesNotContain("get", toPleasanterOnly.Pleasanter.Calls);
        Dispose();
        File.Delete(_path);

        // Pleasanter → Google だけ: Google のほうが新しくても Pleasanter で上書き。予定を読みに行かない
        var toGoogleOnly = await BuildAsync(Settings(direction: SyncDirection.PleasanterToGoogle));
        var id = toGoogleOnly.Pleasanter.AddByUser("最初", "2026/12/14 9:00:00", "2026/12/14 10:00:00");
        await toGoogleOnly.ToGoogle.RunAsync(toGoogleOnly.Settings);
        var eventId = (await toGoogleOnly.Links.FindByReferenceIdAsync("cfg1", id))!.GoogleEventId;
        toGoogleOnly.Google.EditInGoogle(eventId, Draft("Google の編集"), GoogleNewer);
        toGoogleOnly.Pleasanter.EditByUser(id, "Title", "Pleasanter の編集", PleasanterAt);
        toGoogleOnly.Google.Calls.Clear();

        var other = await toGoogleOnly.ToGoogle.RunAsync(toGoogleOnly.Settings);

        Assert.Equal("Pleasanter の編集", GoogleTitle(toGoogleOnly, eventId));
        Assert.Equal(0, other.Conflicts);
        Assert.DoesNotContain("get", toGoogleOnly.Google.Calls);
    }

    // ---- 削除 ----

    [Fact]
    public async Task Googleで削除され_Pleasanterで新しく編集されていても_物理削除の設定なら削除を採用する()
    {
        var rig = await BuildAsync();
        var (id, eventId) = await SyncedAsync(rig);
        rig.Pleasanter.EditByUser(id, "Title", "削除後の編集", PleasanterAt);
        rig.Google.CancelInGoogle(eventId);

        var (toPleasanter, toGoogle) = await rig.RoundAsync();

        Assert.Equal(1, toPleasanter.Deleted);
        Assert.DoesNotContain(id, rig.Pleasanter.Records.Keys);
        Assert.Equal(0, toPleasanter.Conflicts + toGoogle.Conflicts);
        Assert.Equal(EventLinkState.Deleted, (await rig.Links.FindByReferenceIdAsync("cfg1", id))!.State);
        Assert.Empty(toGoogle.Failures);
    }

    [Fact]
    public async Task Googleで削除されたら_論理削除の設定ではレコードを残して列を変え_Googleへ送り返さない()
    {
        var rig = await BuildAsync(Settings(DeleteMode.Logical));
        var (id, eventId) = await SyncedAsync(rig);
        rig.Pleasanter.EditByUser(id, "Title", "削除後の編集", PleasanterAt);
        rig.Google.CancelInGoogle(eventId);
        rig.Google.Calls.Clear();

        await rig.RoundAsync();
        await rig.RoundAsync();

        Assert.Equal("900", rig.Pleasanter.Records[id]["Status"]!.GetValue<string>());
        Assert.DoesNotContain("insert", rig.Google.Calls);
        Assert.DoesNotContain("patch", rig.Google.Calls);
        Assert.Equal(EventLinkState.Deleted, (await rig.Links.FindByReferenceIdAsync("cfg1", id))!.State);
    }

    [Theory]
    [InlineData(DeleteMode.Physical)]
    [InlineData(DeleteMode.Logical)]
    public async Task Pleasanterで削除され_Googleで新しく編集されていても_削除を採用してGoogleの予定を消す(DeleteMode mode)
    {
        var rig = await BuildAsync(Settings(mode));
        var (id, eventId) = await SyncedAsync(rig);
        // 全件の読み取りで、レコードが 0 件だと突き合わせない（不具合を疑う）ので、別のレコードを置いておく
        rig.Pleasanter.AddByUser("別の予定", "2026/12/20 9:00:00", "2026/12/20 10:00:00");
        rig.Google.EditInGoogle(eventId, Draft("削除後の編集"), GoogleNewer);
        if (mode == DeleteMode.Logical)
        {
            rig.Pleasanter.EditByUser(id, "Status", "900", PleasanterAt);
        }
        else
        {
            rig.Pleasanter.RemoveByUser(id);
        }

        // 論理削除は差分で見える。物理削除は全件の読み取りで見つかる
        await rig.ToPleasanter.RunAsync(rig.Settings);
        var result = await rig.ToGoogle.RunAsync(rig.Settings, fullScan: mode == DeleteMode.Physical);

        Assert.Equal(1, result.Deleted);
        Assert.Empty(result.Failures);
        Assert.True(rig.Google.Events[eventId].Event.IsCancelled);
        Assert.Equal(EventLinkState.Deleted, (await rig.Links.FindByGoogleEventIdAsync("cfg1", eventId))!.State);
    }

    [Fact]
    public async Task 両方で削除されても失敗にならない()
    {
        var rig = await BuildAsync();
        var (id, eventId) = await SyncedAsync(rig);
        rig.Pleasanter.RemoveByUser(id);
        rig.Google.CancelInGoogle(eventId);

        var toPleasanter = await rig.ToPleasanter.RunAsync(rig.Settings);
        var toGoogle = await rig.ToGoogle.RunAsync(rig.Settings, fullScan: true);

        Assert.Empty(toPleasanter.Failures);
        Assert.Empty(toGoogle.Failures);
        Assert.Equal(EventLinkState.Deleted, (await rig.Links.FindByReferenceIdAsync("cfg1", id))!.State);
        Assert.Equal("ok", (await rig.States.GetAsync("cfg1"))!.LastStatus);
    }

    [Fact]
    public async Task 削除済みの予定を送り直さない_Pleasanterで編集されても対象外()
    {
        var rig = await BuildAsync();
        var (id, eventId) = await SyncedAsync(rig);
        rig.Google.CancelInGoogle(eventId);
        await rig.ToPleasanter.RunAsync(rig.Settings); // 物理削除の設定: レコードごと消える
        Assert.DoesNotContain(id, rig.Pleasanter.Records.Keys);

        // 同じ ID のレコードが再び現れても（利用者がまた作ったのではなく、取り込み直しなど）、削除済みの対応へは送らない
        rig.Pleasanter.Records[id] = new System.Text.Json.Nodes.JsonObject
        {
            ["Title"] = "復活",
            ["StartTime"] = "2026/12/14 9:00:00",
            ["CompletionTime"] = "2026/12/14 10:00:00",
            ["UpdatedTime"] = "2026/12/12 10:05:00",
        };
        rig.Google.Calls.Clear();

        var result = await rig.ToGoogle.RunAsync(rig.Settings);

        Assert.Equal(1, result.Skipped);
        Assert.Equal(0, rig.Google.WriteCount);
    }
}
