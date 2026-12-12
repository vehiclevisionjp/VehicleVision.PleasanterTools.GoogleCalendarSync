using System.Globalization;
using Google.Apis.Calendar.v3;
using Google.Apis.Calendar.v3.Data;
using Xunit.Abstractions;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Tests.Live;

/// <summary>
/// 定期イベントと <c>syncToken</c> の挙動を、<b>実機の Google Calendar</b> で観測する（Issue #16）。
/// 結果は <b>テストの出力へ書き出す観測記録</b>で、合否ではなく記録を文書へ移すのが目的。手順は
/// <c>_documents/定期イベントの実機確認.md</c>。
/// </summary>
/// <remarks>
/// ⚠️ <b>環境変数を設定していないと、何も流れずに緑になる。その緑を「確認した」と読まないこと。</b>
/// 環境変数: <c>GOOGLECALENDARSYNC_TEST_GOOGLE_KEY_FILE</c>（サービスアカウントの鍵 JSON のパス。<b>鍵はコミットしない・出力しない</b>）、
/// <c>GOOGLECALENDARSYNC_TEST_GOOGLE_CALENDAR_ID</c>（<b>試験専用のカレンダー</b>。サービスアカウントへ「予定の変更」権限で共有しておく）。
/// 作った予定は最後に削除する。カレンダーは試験専用にすること（既存の予定は読むだけで書き換えないが、件数を数える）。
/// </remarks>
public sealed class GoogleRecurrenceLiveTests(ITestOutputHelper output)
{
    private const string KeyFileVariable = "GOOGLECALENDARSYNC_TEST_GOOGLE_KEY_FILE";
    private const string CalendarVariable = "GOOGLECALENDARSYNC_TEST_GOOGLE_CALENDAR_ID";

    private sealed class FileKeySource(string path) : IGoogleKeySource
    {
        public Task<string?> GetKeyJsonAsync(string configId, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(File.ReadAllText(path));
    }

    [Fact]
    public async Task 無期限の繰り返しとsyncTokenの返り方を観測する()
    {
        var keyFile = Environment.GetEnvironmentVariable(KeyFileVariable);
        var calendarId = Environment.GetEnvironmentVariable(CalendarVariable);
        if (string.IsNullOrEmpty(keyFile) || string.IsNullOrEmpty(calendarId))
        {
            output.WriteLine("環境変数が未設定のため、実機の確認は行っていない（緑でも確認したことにはならない）。");
            return;
        }

        // 本番と同じ経路（資格情報の提供者とサービスの生成）で作る
        var factory = new GoogleCalendarServiceFactory(new ServiceAccountCredentialProvider(new FileKeySource(keyFile)));
        using var service = await factory.CreateAsync("live");
        var created = new List<string>();
        try
        {
            await ObserveAsync(service, calendarId, created);
        }
        finally
        {
            foreach (var id in created)
            {
                try
                {
                    await service.Events.Delete(calendarId, id).ExecuteAsync();
                }
                catch (global::Google.GoogleApiException)
                {
                    // 既に無い
                }
            }
        }
    }

    private async Task ObserveAsync(CalendarService service, string calendarId, List<string> created)
    {
        var start = DateTime.UtcNow.Date.AddDays(7); // 来週の 09:00（JST）= 00:00 UTC
        EventDateTime At(DateTime d) => new() { DateTimeDateTimeOffset = new DateTimeOffset(d, TimeSpan.Zero), TimeZone = "Asia/Tokyo" };
        var master = await service.Events.Insert(
            new Event
            {
                Summary = "gcs-live 定期",
                Start = At(start),
                End = At(start.AddHours(1)),
                Recurrence = ["RRULE:FREQ=WEEKLY"],
                ExtendedProperties = new Event.ExtendedPropertiesData
                {
                    Private__ = new Dictionary<string, string> { ["gcsLive"] = "1" },
                },
            },
            calendarId).ExecuteAsync();
        created.Add(master.Id);
        output.WriteLine($"[1] 親を作成: id={master.Id}（RRULE:FREQ=WEEKLY・終わり無し）");

        // 全件（期間指定なし）: 無期限の繰り返しが何回分返るか
        var (first, token) = await ListAsync(service, calendarId, null);
        var mine = first.Where(e => e.RecurringEventId == master.Id).OrderBy(e => e.Start.DateTimeDateTimeOffset).ToList();
        output.WriteLine($"[2] singleEvents=true・期間指定なしの全件: 自分の各回 {mine.Count} 件（全体 {first.Count} 件）、"
            + $"最初 {mine.FirstOrDefault()?.Start.DateTimeRaw}、最後 {mine.LastOrDefault()?.Start.DateTimeRaw}");
        output.WriteLine($"    各回の id の例: {mine.FirstOrDefault()?.Id}（親 id + 開始時刻の形か）");
        var props = mine.FirstOrDefault()?.ExtendedProperties?.Private__;
        output.WriteLine($"[3] 各回の extendedProperties.private が親から引き継がれるか: {(props is not null && props.ContainsKey("gcsLive") ? "引き継がれる" : "引き継がれない")}");
        if (token is null || mine.Count < 3)
        {
            output.WriteLine("    syncToken が取れない、または各回が少ないため、以降は中断。");
            return;
        }

        var (afterNoChange, token2) = await ListAsync(service, calendarId, token);
        output.WriteLine($"[4] 変更なしで syncToken: {afterNoChange.Count} 件");

        // 1 回だけ変更
        var target = mine[1];
        target.Summary = "gcs-live この回だけ変更";
        await service.Events.Patch(new Event { Summary = target.Summary }, calendarId, target.Id).ExecuteAsync();
        var (afterInstance, token3) = await ListAsync(service, calendarId, token2);
        output.WriteLine($"[5] 1 回だけ変更後の差分: {Describe(afterInstance)}");

        // 1 回だけ取り消し
        await service.Events.Delete(calendarId, mine[2].Id).ExecuteAsync();
        var (afterCancel, token4) = await ListAsync(service, calendarId, token3);
        output.WriteLine($"[6] 1 回だけ取り消し後の差分: {Describe(afterCancel)}");

        // シリーズ全体の変更（親のタイトル）
        await service.Events.Patch(new Event { Summary = "gcs-live 定期（全体変更）" }, calendarId, master.Id).ExecuteAsync();
        var (afterSeries, token5) = await ListAsync(service, calendarId, token4);
        output.WriteLine($"[7] 親のタイトル変更後の差分: {Describe(afterSeries)}（各回が何件返るか、上の [5] の例外の回は含まれるか）");

        // 「このイベント以降すべて」の分割: 親の RRULE へ UNTIL を付け、新しい親を作る
        var until = mine[3].Start.DateTimeDateTimeOffset!.Value.UtcDateTime.AddSeconds(-1).ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        await service.Events.Patch(new Event { Recurrence = [$"RRULE:FREQ=WEEKLY;UNTIL={until}"] }, calendarId, master.Id).ExecuteAsync();
        var second = await service.Events.Insert(
            new Event
            {
                Summary = "gcs-live 定期（分割後）",
                Start = At(mine[3].Start.DateTimeDateTimeOffset!.Value.UtcDateTime),
                End = At(mine[3].Start.DateTimeDateTimeOffset!.Value.UtcDateTime.AddHours(1)),
                Recurrence = ["RRULE:FREQ=WEEKLY"],
            },
            calendarId).ExecuteAsync();
        created.Add(second.Id);
        var (afterSplit, _) = await ListAsync(service, calendarId, token5);
        output.WriteLine($"[8] シリーズの分割後の差分: {Describe(afterSplit)}（旧シリーズの後ろの回は cancelled で届くか、新シリーズの各回は何件か）");
    }

    private static string Describe(IReadOnlyList<Event> events)
    {
        var cancelled = events.Count(e => e.Status == "cancelled");
        return $"{events.Count} 件（cancelled {cancelled}）: "
            + string.Join(" / ", events.Take(6).Select(e => $"{e.Id}[{e.Status}]"))
            + (events.Count > 6 ? " …" : "");
    }

    /// <summary>本番の読み取りと同じ条件（<c>singleEvents=true</c>）で、全ページを取る。</summary>
    private static async Task<(List<Event> Events, string? NextSyncToken)> ListAsync(CalendarService service, string calendarId, string? syncToken)
    {
        var all = new List<Event>();
        string? page = null;
        while (true)
        {
            var request = service.Events.List(calendarId);
            request.SingleEvents = true;
            request.MaxResults = 250;
            request.PageToken = page;
            request.SyncToken = syncToken;
            var response = await request.ExecuteAsync();
            all.AddRange(response.Items ?? []);
            if (response.NextPageToken is not null)
            {
                page = response.NextPageToken;
                continue;
            }

            return (all, response.NextSyncToken);
        }
    }
}
