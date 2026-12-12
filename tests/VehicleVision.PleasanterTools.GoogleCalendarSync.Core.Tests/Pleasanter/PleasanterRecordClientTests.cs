using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using VehicleVision.PleasanterTools.DotNetClient;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Pleasanter;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Tests.Pleasanter;

public sealed class PleasanterRecordClientTests
{
    private const string ApiKey = "test-api-key-should-never-leak-0123456789";

    private sealed class FakeHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(string Path, JsonObject Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var text = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.RequestUri!.AbsolutePath, (JsonObject)JsonNode.Parse(text)!));
            return respond(request, text);
        }
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static (PleasanterRecordClient Client, FakeHandler Handler) Create(Func<HttpRequestMessage, string, HttpResponseMessage> respond)
    {
        var handler = new FakeHandler(respond);
        var options = new PleasanterOptions
        {
            BaseUrl = "http://localhost:5000",
            ApiKey = ApiKey,
            DetectServerVersion = false,
        };
        return (new PleasanterRecordClient(new PleasanterApiClient(new HttpClient(handler), options)), handler);
    }

    [Fact]
    public async Task 一覧は更新の昇順で_以降の条件をJSON配列の文字列で送る()
    {
        var (client, handler) = Create((_, _) => Json("""
            {"StatusCode":200,"Response":{"Offset":0,"PageSize":2,"TotalCount":3,"Data":[
              {"IssueId":11,"UpdatedTime":"2026/12/01 10:00:00","Title":"a","DateHash":{"Date001":"2026/12/02 09:00:00"}},
              {"IssueId":12,"UpdatedTime":"2026/12/01 10:00:05","Title":"b"}]}}
            """));

        var page = await client.ListUpdatedAsync(100, new DateTime(2026, 12, 1, 9, 5, 7), 0, 2);

        var (path, body) = Assert.Single(handler.Requests);
        Assert.Equal("/api/items/100/get", path);
        Assert.Equal(ApiKey, body["ApiKey"]!.GetValue<string>());
        Assert.Equal("asc", body["View"]!["ColumnSorterHash"]!["UpdatedTime"]!.GetValue<string>());
        Assert.Equal("""["2026/12/1 9:5:7,"]""", body["View"]!["ColumnFilterHash"]!["UpdatedTime"]!.GetValue<string>());
        Assert.Equal(2, body["PageSize"]!.GetValue<int>());

        Assert.Equal([11L, 12L], page.Records.Select(r => r.Id));
        Assert.Equal("2026/12/02 09:00:00", page.Records[0].Get("Date001"));
        Assert.Equal("b", page.Records[1].Get("Title"));
        Assert.Null(page.Records[1].Get("Date001"));
        Assert.Equal("2026/12/01 10:00:05", page.Records[1].UpdatedTime);
        Assert.Equal(3, page.TotalCount);
        Assert.True(page.HasMore);
        Assert.Equal(2, page.NextOffset);
    }

    [Fact]
    public async Task レコードを1件取る_IDを指して_一覧と同じ形の応答を読む()
    {
        var (client, handler) = Create((_, _) => Json("""
            {"StatusCode":200,"Response":{"Offset":0,"PageSize":200,"TotalCount":1,"Data":[
              {"IssueId":42,"UpdatedTime":"2026/12/12 10:00:20","Title":"会議","ClassHash":{"ClassA":"会議室"}}]}}
            """));

        var record = await client.GetAsync(42);

        var (path, body) = Assert.Single(handler.Requests);
        Assert.Equal("/api/items/42/get", path);
        Assert.Equal(ApiKey, body["ApiKey"]!.GetValue<string>());
        Assert.NotNull(record);
        Assert.Equal(42, record!.Id);
        Assert.Equal("会議室", record.Get("ClassA"));
        Assert.Equal("2026/12/12 10:00:20", record.UpdatedTime);
    }

    [Fact]
    public async Task レコードが無ければnull_404でも空の応答でも()
    {
        var (notFound, _) = Create((_, _) => Json("""{"StatusCode":404,"Message":"Not Found"}""", HttpStatusCode.NotFound));
        Assert.Null(await notFound.GetAsync(42));

        var (empty, _) = Create((_, _) => Json("""{"StatusCode":200,"Response":{"Offset":0,"PageSize":200,"TotalCount":0,"Data":[]}}"""));
        Assert.Null(await empty.GetAsync(42));
    }

    [Fact]
    public async Task レコードの取得の失敗は404以外ならPleasanterCallException_APIキーは載らない()
    {
        var (client, _) = Create((_, _) => Json("""{"StatusCode":503,"Message":"busy"}""", HttpStatusCode.ServiceUnavailable));

        var ex = await Assert.ThrowsAsync<PleasanterCallException>(() => client.GetAsync(42));

        Assert.True(ex.IsTransient);
        Assert.DoesNotContain(ApiKey, ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("update")]
    [InlineData("delete")]
    public async Task 存在しないレコードの更新と削除は_403で返るが_取得して無ければ404のPermanentにそろえる(string action)
    {
        // 実機（Pleasanter 1.5.11.0）: 存在しない ID の更新・削除は 403（権限がありません）、取得は 404
        var (client, handler) = Create((request, _) => request.RequestUri!.AbsolutePath.EndsWith("/get", StringComparison.Ordinal)
            ? Json("""{"Id":7,"StatusCode":404,"Message":"not found"}""", HttpStatusCode.NotFound)
            : Json("""{"Id":7,"StatusCode":403,"Message":"no permission"}""", HttpStatusCode.Forbidden));

        var call = action == "update"
            ? client.UpdateAsync(7, new Dictionary<string, JsonNode?> { ["Title"] = "x" })
            : client.DeleteAsync(7);
        var ex = await Assert.ThrowsAsync<PleasanterCallException>(() => call);

        Assert.Equal(404, ex.StatusCode);
        Assert.Equal(PleasanterErrorKind.Permanent, ex.Kind);
        Assert.Equal([$"/api/items/7/{action}", "/api/items/7/get"], handler.Requests.Select(r => r.Path));
    }

    [Fact]
    public async Task 本当に権限が無いときの403は_そのまま返す()
    {
        var (client, _) = Create((request, _) => request.RequestUri!.AbsolutePath.EndsWith("/get", StringComparison.Ordinal)
            ? Json("""{"Response":{"Offset":0,"PageSize":200,"TotalCount":1,"Data":[{"IssueId":7,"Title":"a"}]}}""")
            : Json("""{"Id":7,"StatusCode":403,"Message":"no permission"}""", HttpStatusCode.Forbidden));

        var ex = await Assert.ThrowsAsync<PleasanterCallException>(() => client.DeleteAsync(7));

        Assert.Equal(403, ex.StatusCode);
    }

    [Fact]
    public async Task 期限付きテーブルのResultIdも読める_全件のときは条件を送らない()
    {
        var (client, handler) = Create((_, _) => Json("""{"StatusCode":200,"Response":{"Offset":0,"PageSize":200,"TotalCount":1,"Data":[{"ResultId":7,"Title":"r"}]}}"""));

        var page = await client.ListUpdatedAsync(5, null, 0, 200);

        Assert.Equal(7, page.Records[0].Id);
        Assert.False(page.HasMore);
        Assert.Null(handler.Requests[0].Body["View"]!["ColumnFilterHash"]);
    }

    [Fact]
    public async Task 作成は標準の列を直下に_拡張列を辞書に置き_IDを返す()
    {
        var (client, handler) = Create((_, _) => Json("""{"Id":321,"StatusCode":200,"Message":"ok"}"""));

        var id = await client.CreateAsync(9, new Dictionary<string, JsonNode?>
        {
            ["Title"] = "会議",
            ["Body"] = null,
            ["StartTime"] = "2026/12/05 10:00:00",
            ["Date001"] = "2026/12/05 10:00:00",
            ["Date150"] = "2026/12/06 00:00:00",
            ["DescriptionA"] = "場所",
            ["ClassA"] = "x",
        });

        Assert.Equal(321, id);
        var (path, body) = Assert.Single(handler.Requests);
        Assert.Equal("/api/items/9/create", path);
        Assert.Equal("会議", body["Title"]!.GetValue<string>());
        Assert.Equal("2026/12/05 10:00:00", body["StartTime"]!.GetValue<string>());
        Assert.True(body.ContainsKey("Body"));
        Assert.Null(body["Body"]);
        Assert.Equal("2026/12/05 10:00:00", body["DateHash"]!["Date001"]!.GetValue<string>());
        Assert.Equal("2026/12/06 00:00:00", body["DateHash"]!["Date150"]!.GetValue<string>());
        Assert.Equal("場所", body["DescriptionHash"]!["DescriptionA"]!.GetValue<string>());
        Assert.Equal("x", body["ClassHash"]!["ClassA"]!.GetValue<string>());
    }

    [Fact]
    public async Task 更新と削除は対象のIDへ送る()
    {
        var (client, handler) = Create((_, _) => Json("""{"Id":5,"StatusCode":200,"Message":"ok"}"""));

        await client.UpdateAsync(5, new Dictionary<string, JsonNode?> { ["Title"] = "新" });
        await client.DeleteAsync(5);

        Assert.Equal("/api/items/5/update", handler.Requests[0].Path);
        Assert.Equal("/api/items/5/delete", handler.Requests[1].Path);
    }

    [Fact]
    public async Task GetSiteは種類とデータを返す()
    {
        var (client, handler) = Create((_, _) => Json("""{"StatusCode":200,"Response":{"Data":{"SiteId":3,"ReferenceType":"Results","SiteSettings":{}}}}"""));

        var site = await client.GetSiteAsync(3);

        Assert.Equal("/api/items/3/getsite", handler.Requests[0].Path);
        Assert.Equal("Results", site.ReferenceType);
        Assert.NotNull(site.Data["SiteSettings"]);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    [InlineData(HttpStatusCode.Unauthorized, false)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    public async Task 失敗は分類を持つ例外になり_APIキーを含まない(HttpStatusCode status, bool transient)
    {
        var (client, _) = Create((_, _) => Json("""{"StatusCode":500,"Message":"サーバーのメッセージ"}""", status));

        var ex = await Assert.ThrowsAsync<PleasanterCallException>(() => client.DeleteAsync(1));

        Assert.Equal(transient, ex.IsTransient);
        Assert.DoesNotContain(ApiKey, ex.ToString());
    }

    [Theory]
    [InlineData("Title", null)]
    [InlineData("StartTime", null)]
    [InlineData("ClassA", "ClassHash")]
    [InlineData("DateZ", "DateHash")]
    [InlineData("Date001", "DateHash")]
    [InlineData("Date999", "DateHash")]
    [InlineData("NumB", "NumHash")]
    [InlineData("DescriptionC", "DescriptionHash")]
    [InlineData("CheckD", "CheckHash")]
    [InlineData("Date1", null)]
    [InlineData("Date1000", null)]
    [InlineData("Datea", null)]
    [InlineData("Description", null)]
    [InlineData("Classification", null)]
    public void 列の置き場を決める(string column, string? expected) =>
        Assert.Equal(expected, PleasanterColumns.HashOf(column));
}
