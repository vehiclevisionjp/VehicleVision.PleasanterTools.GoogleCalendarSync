using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using VehicleVision.PleasanterTools.Core.Web;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Tests;

/// <summary>Pleasanter のログインで入る方式（Issue #78）。本人確認は差し替え（Pleasanter への実接続は実機で確認）。</summary>
public sealed class PleasanterSsoTests : AdminTestBase
{
    private sealed class FakeVerifier : IPleasanterSessionVerifier
    {
        public PleasanterSessionResult Result { get; set; } = PleasanterSessionResult.Unauthenticated("no-cookie");

        public Task<PleasanterSessionResult> VerifyAsync(StringValues cookieHeaders, IPleasanterSsoVerificationOptions options, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result);
    }

    private sealed class FakeClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan span) => _now += span;
    }

    private static PleasanterSessionResult Signed(string loginId, int tenant = 1, int user = 7) =>
        new(PleasanterSessionStatus.Authenticated, new PleasanterIdentity(tenant, user, loginId, loginId));

    private static string[] SsoArgs(params string[] more) =>
    [
        "--GOOGLECALENDARSYNC_PLEASANTERSSO_ENABLED=true",
        "--GOOGLECALENDARSYNC_PLEASANTERSSO_INTERNALBASEURL=http://127.0.0.1:9/",
        "--GOOGLECALENDARSYNC_PLEASANTERSSO_LOGINURL=http://pleasanter.example.test/users/login",
        .. more,
    ];

    private async Task<(HttpClient Http, FakeVerifier Verifier, FakeClock Clock)> StartSsoAsync(IEnumerable<string>? args = null, AdminAuthOptions? options = null)
    {
        var verifier = new FakeVerifier();
        var clock = new FakeClock();
        var (_, http) = await StartAsync(options, extraArgs: args ?? SsoArgs(), configure: b =>
        {
            b.Services.AddSingleton<IPleasanterSessionVerifier>(verifier);
            b.Services.AddSingleton<TimeProvider>(clock);
        });
        return (http, verifier, clock);
    }

    private static Task<HttpResponseMessage> CheckAsync(HttpClient http, string? cookie = null, string? site = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/pleasanter-sso/check") { Content = JsonContent.Create(new { }) };
        if (site is not null)
        {
            request.Headers.Add("Sec-Fetch-Site", site);
        }

        return Send(http, request, cookie);
    }

    private static async Task<string?> CodeOf(HttpResponseMessage response) => (await JsonOf(response)).TryGetProperty("code", out var code) ? code.GetString() : null;

    [Fact]
    public async Task 既定は無効で_入口は404_状態にも出ない()
    {
        var (_, http) = await StartAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await CheckAsync(http)).StatusCode);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, JsonValueKindOf(await JsonOf(await GetAsync(http, "/api/auth/status", null)), "pleasanterSso"));
    }

    private static System.Text.Json.JsonValueKind JsonValueKindOf(System.Text.Json.JsonElement element, string name) => element.GetProperty(name).ValueKind;

    [Fact]
    public async Task 有効なら状態に出る_他サイトからの要求は断る_管理者が0人なら409()
    {
        var (http, verifier, _) = await StartSsoAsync();
        verifier.Result = Signed("admin");
        var status = await JsonOf(await GetAsync(http, "/api/auth/status", null));
        Assert.True(status.GetProperty("pleasanterSso").GetProperty("enabled").GetBoolean());

        Assert.Equal(HttpStatusCode.Forbidden, (await CheckAsync(http, site: "cross-site")).StatusCode);
        // 最初の管理者を Pleasanter から作らせない
        var setup = await CheckAsync(http);
        Assert.Equal(HttpStatusCode.Conflict, setup.StatusCode);
        Assert.Equal("setup-required", await CodeOf(setup));
        Assert.Null(CookieOf(setup));
    }

    [Fact]
    public async Task ログインしていない_所属外_Pleasanterに届かない_はセッションを出さない()
    {
        var (http, verifier, _) = await StartSsoAsync();
        await SetupAndLoginAsync(http);

        var wait = await CheckAsync(http);
        Assert.Equal(HttpStatusCode.OK, wait.StatusCode);
        Assert.Equal("unauthenticated", (await JsonOf(wait)).GetProperty("status").GetString());
        Assert.Null(CookieOf(wait));

        verifier.Result = new PleasanterSessionResult(PleasanterSessionStatus.NotAllowed, Reason: "not-in-group");
        var denied = await CheckAsync(http);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("not-allowed", await CodeOf(denied));

        verifier.Result = PleasanterSessionResult.Error("timeout");
        var down = await CheckAsync(http);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, down.StatusCode);
        Assert.Equal("upstream-error", await CodeOf(down));
        Assert.Null(CookieOf(down));
    }

    [Fact]
    public async Task 登録済みの管理者は入れる_居ない人_止めた人_締め出し中の人は入れない()
    {
        var (http, verifier, _) = await StartSsoAsync(options: new AdminAuthOptions { SetupToken = Token, SecureCookie = false, LockoutThreshold = 2, LoginAttemptsPerMinutePerIp = 1000, LoginAttemptsPerMinutePerLoginId = 1000 });
        var admin = await SetupAndLoginAsync(http);
        var viewer = await CreateUserAsync(http, admin, "viewer1", "a fresh long password", "Viewer");

        verifier.Result = Signed("viewer1");
        var ok = await CheckAsync(http);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("done", (await JsonOf(ok)).GetProperty("next").GetString());
        var session = CookieOf(ok)!;
        var me = await JsonOf(await GetAsync(http, "/api/auth/me", session));
        Assert.Equal("viewer1", me.GetProperty("loginId").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(http, "/api/admin/users", session)).StatusCode);

        // 本ツールに居ない人は、既定では通さない
        verifier.Result = Signed("stranger");
        var unknown = await CheckAsync(http);
        Assert.Equal(HttpStatusCode.Forbidden, unknown.StatusCode);
        Assert.Equal("unknown-user", await CodeOf(unknown));

        // 止めた人
        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(http, $"/api/admin/users/{viewer.GetProperty("id").GetGuid()}/disabled", new { disabled = true }, admin)).StatusCode);
        verifier.Result = Signed("viewer1");
        Assert.Equal("disabled", await CodeOf(await CheckAsync(http)));
        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(http, $"/api/admin/users/{viewer.GetProperty("id").GetGuid()}/disabled", new { disabled = false }, admin)).StatusCode);

        // 締め出し中の人は、Pleasanter から来ても、セッションを出さない
        for (var i = 0; i < 2; i++)
        {
            await PostAsync(http, "/api/auth/login", new { loginId = "viewer1", password = "wrong password value" });
        }

        var locked = await CheckAsync(http);
        Assert.Equal(HttpStatusCode.Locked, locked.StatusCode);
        Assert.Equal("locked", await CodeOf(locked));
        Assert.Null(CookieOf(locked));
    }

    [Fact]
    public async Task 登録済みの2要素は省かせない_必須で未登録なら登録へ()
    {
        var (http, verifier, _) = await StartSsoAsync();
        var admin = await SetupAndLoginAsync(http);
        var (secret, cookies) = await BeginTotpAsync(http, admin);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(http, "/api/auth/totp/complete", new { code = TotpTests.CodeAt(secret, DateTimeOffset.UtcNow) }, cookies)).StatusCode);

        verifier.Result = Signed("admin");
        var response = await CheckAsync(http);
        Assert.Equal("totp", (await JsonOf(response)).GetProperty("next").GetString());
        var pending = CookieOf(response)!;
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(http, "/api/auth/me", pending)).StatusCode);

    }

    [Fact]
    public async Task 必須で未登録なら_Pleasanterから来ても登録へ進む()
    {
        var (requiredHttp, requiredVerifier, _) = await StartSsoAsync(options: new AdminAuthOptions { SetupToken = Token, SecureCookie = false, TwoFactor = TwoFactorPolicy.Required });
        await PostAsync(requiredHttp, "/api/auth/setup", new { setupToken = Token, loginId = "admin", password = AdminPassword });
        requiredVerifier.Result = Signed("admin");
        Assert.Equal("enroll", (await JsonOf(await CheckAsync(requiredHttp))).GetProperty("next").GetString());
    }

    [Fact]
    public async Task 自動登録は_許可する所属を決めたときだけ_Viewerで作る()
    {
        var (http2, verifier2, _) = await StartSsoAsync(SsoArgs("--GOOGLECALENDARSYNC_PLEASANTERSSO_UNKNOWNUSER=Register", "--GOOGLECALENDARSYNC_PLEASANTERSSO_ALLOWEDDEPTIDS=3"));
        var admin = await SetupAndLoginAsync(http2);
        verifier2.Result = Signed("newcomer", user: 9);
        var created = await CheckAsync(http2);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var users = await JsonOf(await GetAsync(http2, "/api/admin/users", admin));
        Assert.Equal("Viewer", users.EnumerateArray().Single(u => u.GetProperty("loginId").GetString() == "newcomer").GetProperty("role").GetString());
        // 自動で作った人は、パスワードでは入れない
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(http2, "/api/auth/login", new { loginId = "newcomer", password = "anything long enough 1" })).StatusCode);
    }

    [Fact]
    public async Task 自動登録は_許可する所属が無いと断る()
    {
        var (http, verifier, _) = await StartSsoAsync(SsoArgs("--GOOGLECALENDARSYNC_PLEASANTERSSO_UNKNOWNUSER=Register"));
        await SetupAndLoginAsync(http);
        verifier.Result = Signed("newcomer", user: 9);
        // 許可する所属が無いまま自動登録すると、Pleasanter の全利用者が入れてしまう
        Assert.Equal(HttpStatusCode.Forbidden, (await CheckAsync(http)).StatusCode);
    }

    [Fact]
    public async Task 自動登録の役割にAdministratorは選べず_設定の誤りは起動時に止まる()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => StartSsoAsync(SsoArgs("--GOOGLECALENDARSYNC_PLEASANTERSSO_UNKNOWNUSER=Register", "--GOOGLECALENDARSYNC_PLEASANTERSSO_REGISTERROLE=Administrator")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => StartSsoAsync(["--GOOGLECALENDARSYNC_PLEASANTERSSO_ENABLED=true"]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => StartSsoAsync(SsoArgs("--GOOGLECALENDARSYNC_PLEASANTERSSO_REVALIDATEMINUTES=0")));
    }

    [Fact]
    public async Task 入ったあとも_間隔ごとにPleasanterへ確かめ直し_外れたら落とす()
    {
        var (http, verifier, clock) = await StartSsoAsync(SsoArgs("--GOOGLECALENDARSYNC_PLEASANTERSSO_REVALIDATEMINUTES=5"));
        var admin = await SetupAndLoginAsync(http);
        await CreateUserAsync(http, admin, "viewer1", "a fresh long password", "Viewer");
        verifier.Result = Signed("viewer1");
        var session = CookieOf(await CheckAsync(http))!;

        // 間隔の内は、問い合わせない（Pleasanter がログアウトしても、まだ通る）
        verifier.Result = PleasanterSessionResult.Unauthenticated("logged-out");
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(http, "/api/auth/me", session)).StatusCode);

        // 間隔を過ぎて、同じ人なら通る（時刻を更新する）
        clock.Advance(TimeSpan.FromMinutes(6));
        verifier.Result = Signed("viewer1");
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(http, "/api/auth/me", session)).StatusCode);

        // 別の人に替わった・ログアウトした・届かない、は落とす
        clock.Advance(TimeSpan.FromMinutes(6));
        verifier.Result = Signed("viewer1", user: 99);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(http, "/api/auth/me", session)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(http, "/api/auth/me", session)).StatusCode);

        verifier.Result = Signed("viewer1");
        var second = CookieOf(await CheckAsync(http))!;
        clock.Advance(TimeSpan.FromMinutes(6));
        verifier.Result = PleasanterSessionResult.Error("timeout");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await GetAsync(http, "/api/auth/me", second)).StatusCode);
        verifier.Result = Signed("viewer1");
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(http, "/api/auth/me", second)).StatusCode);

        // パスワードで入ったセッションは、確かめ直しの対象外
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(http, "/api/auth/me", admin)).StatusCode);
    }
}
