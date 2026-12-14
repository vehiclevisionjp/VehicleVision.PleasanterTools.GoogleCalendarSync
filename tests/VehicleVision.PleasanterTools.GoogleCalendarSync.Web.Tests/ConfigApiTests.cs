using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Tests;

/// <summary>設定の管理 API(Issue #50)。認証情報が応答・監査ログに出ないことと、役割ごとの権限を確かめる。</summary>
public sealed class ConfigApiTests : AdminTestBase
{
    private const string Calendar = "team-calendar@group.calendar.google.com";
    private const string ApiKey = "pleasanter-api-key-0123456789abcdef-SECRET";
    private const string ViewerPassword = "another long password";

    private static string KeyJson(string email = "sync-bot@example-project.iam.gserviceaccount.com") =>
        JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["type"] = "service_account",
            ["project_id"] = "example-project",
            ["private_key_id"] = "0123456789abcdef",
            ["private_key"] = RSA.Create(2048).ExportPkcs8PrivateKeyPem(),
            ["client_email"] = email,
            ["client_id"] = "1234567890",
        });

    private static object Settings(string id = "sales", long site = 1234, string calendar = Calendar) => new
    {
        id,
        siteId = site,
        googleCalendarId = calendar,
        apiKeyUserTimeZoneId = "Asia/Tokyo",
        delete = "Physical",
    };

    private async Task<(HttpClient Http, string Admin)> ReadyAsync()
    {
        var (_, http) = await StartAsync();
        return (http, await SetupAndLoginAsync(http));
    }

    [Fact]
    public async Task 設定を作ると_認証情報は返らず_有無とヒントだけが返る()
    {
        var (http, admin) = await ReadyAsync();
        var key = KeyJson();
        var created = await PostAsync(http, "/api/admin/configs", new { settings = Settings(), googleCredential = key, pleasanterApiKey = ApiKey }, admin);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var text = await created.Content.ReadAsStringAsync();
        var json = JsonDocument.Parse(text).RootElement;
        Assert.True(json.GetProperty("hasGoogleCredential").GetBoolean());
        Assert.True(json.GetProperty("hasPleasanterApiKey").GetBoolean());
        Assert.Equal(ApiKey[^4..], json.GetProperty("pleasanterApiKeyHint").GetString());
        Assert.True(json.GetProperty("isEnabled").GetBoolean());
        Assert.Equal("sales", json.GetProperty("settings").GetProperty("id").GetString());
        Assert.Equal(0, json.GetProperty("state").GetProperty("consecutiveFailures").GetInt32());

        // 作成の応答・取得・一覧のどこにも、認証情報の内容は出ない
        var secrets = new[] { ApiKey, "PRIVATE KEY", "sync-bot@example-project", "0123456789abcdef" };
        var all = new List<string> { text, await (await GetAsync(http, "/api/admin/configs/sales", admin)).Content.ReadAsStringAsync(), await (await GetAsync(http, "/api/admin/configs", admin)).Content.ReadAsStringAsync() };
        foreach (var body in all)
        {
            foreach (var secret in secrets)
            {
                Assert.DoesNotContain(secret, body, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public async Task 認証情報の登録し直し_形が不正なら拒み_内容はエラーに出ない()
    {
        var (http, admin) = await ReadyAsync();
        await PostAsync(http, "/api/admin/configs", new { settings = Settings() }, admin);
        Assert.False((await JsonOf(await GetAsync(http, "/api/admin/configs/sales", admin))).GetProperty("hasGoogleCredential").GetBoolean());

        var bad = await PutAsync(http, "/api/admin/configs/sales/credentials", new { googleCredential = "{\"type\":\"authorized_user\",\"client_secret\":\"LEAK-ME-123\"}" }, admin);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.DoesNotContain("LEAK-ME-123", await bad.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(http, "/api/admin/configs/sales/credentials", new { }, admin)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(http, "/api/admin/configs/sales/credentials", new { pleasanterApiKey = "has space" }, admin)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(http, "/api/admin/configs/sales/credentials", new { googleCredential = KeyJson(), pleasanterApiKey = ApiKey }, admin)).StatusCode);
        var view = await JsonOf(await GetAsync(http, "/api/admin/configs/sales", admin));
        Assert.True(view.GetProperty("hasGoogleCredential").GetBoolean());
        Assert.True(view.GetProperty("hasPleasanterApiKey").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await PutAsync(http, "/api/admin/configs/none/credentials", new { pleasanterApiKey = ApiKey }, admin)).StatusCode);
    }

    [Fact]
    public async Task 不正な設定は400_同じカレンダーは409_存在しなければ404()
    {
        var (http, admin) = await ReadyAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, "/api/admin/configs", new { }, admin)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, "/api/admin/configs", new { settings = new { id = "x" } }, admin)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, "/api/admin/configs", new { settings = new { id = "x", direction = "Sideways" } }, admin)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, "/api/admin/configs", new { settings = Settings(), googleCredential = "{not json" }, admin)).StatusCode);

        Assert.Equal(HttpStatusCode.Created, (await PostAsync(http, "/api/admin/configs", new { settings = Settings() }, admin)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(http, "/api/admin/configs", new { settings = Settings("sales2") }, admin)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(http, "/api/admin/configs/none", admin)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await DeleteAsync(http, "/api/admin/configs/none", admin)).StatusCode);
    }

    [Fact]
    public async Task 更新できるが_カレンダーとサイトは変えられない_IDは経路のものが使われる()
    {
        var (http, admin) = await ReadyAsync();
        await PostAsync(http, "/api/admin/configs", new { settings = Settings() }, admin);

        var updated = await PutAsync(http, "/api/admin/configs/sales", new { settings = new { id = "ignored", siteId = 1234, googleCalendarId = Calendar, apiKeyUserTimeZoneId = "Asia/Tokyo", delete = "Logical", logicalDelete = new { column = "ClassA", value = "deleted" } } }, admin);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var view = (await JsonOf(updated)).GetProperty("settings");
        Assert.Equal("sales", view.GetProperty("id").GetString());
        Assert.Equal("logical", view.GetProperty("delete").GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(http, "/api/admin/configs/sales", new { settings = Settings(site: 999) }, admin)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(http, "/api/admin/configs/sales", new { settings = Settings(calendar: "other@group.calendar.google.com") }, admin)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PutAsync(http, "/api/admin/configs/none", new { settings = Settings("none") }, admin)).StatusCode);
    }

    [Fact]
    public async Task 有効無効の切り替えと削除()
    {
        var (http, admin) = await ReadyAsync();
        await PostAsync(http, "/api/admin/configs", new { settings = Settings() }, admin);

        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(http, "/api/admin/configs/sales/enabled", new { enabled = false }, admin)).StatusCode);
        Assert.False((await JsonOf(await GetAsync(http, "/api/admin/configs/sales", admin))).GetProperty("isEnabled").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(http, "/api/admin/configs/sales/enabled", new { enabled = true }, admin)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PutAsync(http, "/api/admin/configs/none/enabled", new { enabled = true }, admin)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync(http, "/api/admin/configs/sales", admin)).StatusCode);
        Assert.Equal(0, (await JsonOf(await GetAsync(http, "/api/admin/configs", admin))).GetArrayLength());
    }

    [Fact]
    public async Task 閲覧者は見られるが変えられず_未ログインは何もできない()
    {
        var (http, admin) = await ReadyAsync();
        await PostAsync(http, "/api/admin/configs", new { settings = Settings() }, admin);
        await PostAsync(http, "/api/admin/users", new { loginId = "viewer1", password = ViewerPassword, role = "Viewer" }, admin);
        var viewer = await LoginAsync(http, "viewer1", ViewerPassword);

        Assert.Equal(HttpStatusCode.OK, (await GetAsync(http, "/api/admin/configs", viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(http, "/api/admin/configs/sales", viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(http, "/api/admin/configs", new { settings = Settings("x1", 1, "x1@group.calendar.google.com") }, viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PutAsync(http, "/api/admin/configs/sales", new { settings = Settings() }, viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PutAsync(http, "/api/admin/configs/sales/enabled", new { enabled = false }, viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PutAsync(http, "/api/admin/configs/sales/credentials", new { pleasanterApiKey = ApiKey }, viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await DeleteAsync(http, "/api/admin/configs/sales", viewer)).StatusCode);
        Assert.True((await JsonOf(await GetAsync(http, "/api/admin/configs/sales", viewer))).GetProperty("isEnabled").GetBoolean());

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(http, "/api/admin/configs", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await DeleteAsync(http, "/api/admin/configs/sales", null)).StatusCode);
    }

    [Fact]
    public async Task 設定の操作は監査ログに残り_認証情報は残らない()
    {
        var (http, admin) = await ReadyAsync();
        await PostAsync(http, "/api/admin/configs", new { settings = Settings(), googleCredential = KeyJson(), pleasanterApiKey = ApiKey }, admin);
        await PutAsync(http, "/api/admin/configs/sales/credentials", new { pleasanterApiKey = ApiKey + "-2" }, admin);
        await PutAsync(http, "/api/admin/configs/sales/enabled", new { enabled = false }, admin);
        await DeleteAsync(http, "/api/admin/configs/sales", admin);
        await PostAsync(http, "/api/admin/configs", new { settings = Settings(), googleCredential = "{\"type\":\"authorized_user\",\"client_secret\":\"LEAK-ME-123\"}" }, admin);

        var text = await (await GetAsync(http, "/api/admin/audit-logs?limit=500", admin)).Content.ReadAsStringAsync();
        var actions = JsonDocument.Parse(text).RootElement.EnumerateArray().Select(e => e.GetProperty("action").GetString()).ToList();
        foreach (var action in new[] { "config.create", "config.credentials", "config.disable", "config.delete" })
        {
            Assert.Contains(action, actions);
        }

        foreach (var secret in new[] { ApiKey, "PRIVATE KEY", "sync-bot@example-project", "LEAK-ME-123" })
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        }
    }
}
