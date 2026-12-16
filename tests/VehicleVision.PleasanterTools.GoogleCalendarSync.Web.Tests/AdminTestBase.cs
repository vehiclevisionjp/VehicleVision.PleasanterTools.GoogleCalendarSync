using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using VehicleVision.PleasanterTools.Core.Security;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Tests;

/// <summary>管理者まわりの試験の土台。実際の Kestrel と SQLite の実物を、一時のディレクトリで起動する。</summary>
public abstract class AdminTestBase : IDisposable
{
    protected const string Token = "setup-token-for-tests";
    protected const string AdminPassword = "correct horse battery staple";
    protected string Dir => _dir;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"gcsync-admin-{Guid.NewGuid():N}");
    private readonly List<WebApplication> _apps = [];

    protected AdminTestBase() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        foreach (var app in _apps)
        {
            app.StopAsync().GetAwaiter().GetResult();
            app.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // 後始末の失敗は試験の結果にしない
        }
    }

    protected async Task<(WebApplication App, HttpClient Http)> StartAsync(AdminAuthOptions? options = null, bool secureCookie = false, string? token = Token, IEnumerable<string>? extraArgs = null, Action<WebApplicationBuilder>? configure = null)
    {
        string[] args =
        [
            "--urls=http://127.0.0.1:0",
            "--Database:Provider=Sqlite",
            $"--Database:ConnectionString=Data Source={Path.Combine(_dir, "app.db")};Pooling=False",
            $"--Security:SecretKey={SecretProtector.GenerateKey()}",
            "--Worker:Enabled=false",
            $"--Admin:SecureCookie={secureCookie}",
            .. token is null ? Array.Empty<string>() : [$"--Admin:SetupToken={token}"],
            $"--contentRoot={_dir}",
            .. extraArgs ?? [],
        ];
        var app = GoogleCalendarSyncApp.Create(args, b =>
        {
            b.Services.AddSingleton(new PasswordHasher(1000));
            configure?.Invoke(b);
            if (options is not null)
            {
                b.Services.AddSingleton(options);
            }
        });
        _apps.Add(app);
        await app.StartAsync();
        // Cookie は手で扱う（どの属性が付くかも見たい）
        return (app, new HttpClient(new HttpClientHandler { UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) });
    }

    protected static async Task<HttpResponseMessage> PostAsync(HttpClient http, string path, object body, string? cookie = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        return await Send(http, request, cookie);
    }

    protected static async Task<HttpResponseMessage> Send(HttpClient http, HttpRequestMessage request, string? cookie)
    {
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        return await http.SendAsync(request);
    }

    protected static Task<HttpResponseMessage> GetAsync(HttpClient http, string path, string? cookie) =>
        Send(http, new HttpRequestMessage(HttpMethod.Get, path), cookie);

    protected static Task<HttpResponseMessage> PutAsync(HttpClient http, string path, object body, string? cookie) =>
        Send(http, new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(body) }, cookie);

    protected static string? CookieOf(HttpResponseMessage response)
    {
        var header = response.Headers.TryGetValues("Set-Cookie", out var values) ? values.FirstOrDefault(v => v.StartsWith(AdminEndpoints.CookieName + "=", StringComparison.Ordinal)) : null;
        return header?.Split(';')[0];
    }

    protected static string? CookieOf(HttpResponseMessage response, string name)
    {
        var header = response.Headers.TryGetValues("Set-Cookie", out var values) ? values.FirstOrDefault(v => v.StartsWith(name + "=", StringComparison.Ordinal)) : null;
        return header?.Split(';')[0];
    }

    /// <summary>管理者を招待し、招待を受け取ってパスワードを決めさせる（ログインできる状態にする）。作った利用者（JSON）を返す。</summary>
    protected static async Task<JsonElement> CreateUserAsync(HttpClient http, string adminCookie, string loginId, string password, string role)
    {
        var created = await PostAsync(http, "/api/admin/users", new { loginId, role }, adminCookie);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var json = await JsonOf(created);
        var token = json.GetProperty("invitation").GetProperty("token").GetString();
        var accepted = await PostAsync(http, "/api/auth/invitations/accept", new { token, password });
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        return json.GetProperty("user");
    }

    /// <summary>ログイン後の登録（し直し）の開始。秘密鍵と、完了に使う Cookie（Session と Reenroll）を返す。</summary>
    protected static async Task<(string Secret, string Cookies)> BeginTotpAsync(HttpClient http, string session, string password = AdminPassword)
    {
        var begin = await PostAsync(http, "/api/auth/totp/begin", new { password }, session);
        Assert.Equal(HttpStatusCode.OK, begin.StatusCode);
        var reenroll = CookieOf(begin, AdminEndpoints.ReenrollCookieName);
        Assert.NotNull(reenroll);
        return ((await JsonOf(begin)).GetProperty("secret").GetString()!, $"{session}; {reenroll}");
    }

    protected static async Task<string> SetupAndLoginAsync(HttpClient http, string loginId = "admin")
    {
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(http, "/api/auth/setup", new { setupToken = Token, loginId, password = AdminPassword })).StatusCode);
        return await LoginAsync(http, loginId, AdminPassword);
    }

    protected static async Task<string> LoginAsync(HttpClient http, string loginId, string password)
    {
        var response = await PostAsync(http, "/api/auth/login", new { loginId, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return CookieOf(response)!;
    }

    protected static Task<HttpResponseMessage> DeleteAsync(HttpClient http, string path, string? cookie) =>
        Send(http, new HttpRequestMessage(HttpMethod.Delete, path), cookie);

    protected static async Task<JsonElement> JsonOf(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
}
