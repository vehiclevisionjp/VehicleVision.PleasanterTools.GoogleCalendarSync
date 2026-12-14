using System.Net;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Tests;

/// <summary>管理画面の配信とセキュリティヘッダ(Issue #51)。組み立て済みの成果物は、試験用の一時の wwwroot に置いて確かめる。</summary>
public sealed class AdminUiTests : AdminTestBase
{
    private void Built()
    {
        var admin = Path.Combine(Dir, "wwwroot", "admin");
        Directory.CreateDirectory(Path.Combine(admin, "assets"));
        File.WriteAllText(Path.Combine(admin, "index.html"), "<!doctype html><title>x</title><div id=\"app\"></div>");
        File.WriteAllText(Path.Combine(admin, "assets", "app.js"), "console.log(1)");
        File.WriteAllText(Path.Combine(admin, "assets", "app.css"), "body{}");
    }

    private static string Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? string.Join(",", values) : "";

    [Fact]
    public async Task 組み立て前は404で_組み立て方を返す()
    {
        var (_, http) = await StartAsync();
        var response = await http.GetAsync("/admin/");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("npm", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task 入口とSPAのパスはindexを返し_CSPと枠の禁止が付く()
    {
        Built();
        var (_, http) = await StartAsync();
        foreach (var path in new[] { "/admin", "/admin/", "/admin/users", "/admin/audit" })
        {
            var response = await http.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.StartsWith("text/html", response.Content.Headers.ContentType!.ToString(), StringComparison.Ordinal);
            var csp = Header(response, "Content-Security-Policy");
            Assert.Contains("script-src 'self'", csp, StringComparison.Ordinal);
            Assert.Contains("frame-ancestors 'none'", csp, StringComparison.Ordinal);
            Assert.DoesNotContain("unsafe-inline", csp, StringComparison.Ordinal);
            Assert.Equal("DENY", Header(response, "X-Frame-Options"));
            Assert.Equal("nosniff", Header(response, "X-Content-Type-Options"));
        }
    }

    [Fact]
    public async Task 静的ファイルは種類に合わせて返し_無いファイルは404()
    {
        Built();
        var (_, http) = await StartAsync();
        var js = await http.GetAsync("/admin/assets/app.js");
        Assert.Equal(HttpStatusCode.OK, js.StatusCode);
        Assert.Contains("javascript", js.Content.Headers.ContentType!.ToString(), StringComparison.Ordinal);
        Assert.Equal("text/css", (await http.GetAsync("/admin/assets/app.css")).Content.Headers.ContentType!.MediaType);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/admin/assets/missing.js")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/admin/..%2f..%2fapp.db")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/admin/%2e%2e/app.db")).StatusCode);
    }

    [Fact]
    public async Task APIの応答は保存させず_画面以外にはCSPを付けない()
    {
        Built();
        var (_, http) = await StartAsync();
        var api = await http.GetAsync("/api/auth/status");
        Assert.Contains("no-store", Header(api, "Cache-Control"), StringComparison.Ordinal);
        Assert.Equal("", Header(api, "Content-Security-Policy"));
        Assert.Equal("", Header(await http.GetAsync("/healthz"), "Content-Security-Policy"));
    }

    [Fact]
    public async Task ルートは管理画面へ転送する()
    {
        var (app, _) = await StartAsync();
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri(app.Urls.First()) };
        var response = await http.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/admin/", response.Headers.Location!.OriginalString);
    }
}
