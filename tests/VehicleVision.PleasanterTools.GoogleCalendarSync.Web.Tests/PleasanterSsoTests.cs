using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Tests;

/// <summary>
/// Pleasanter のログインで入る方式（Issue #78。本人確認は SessionLink、Issue #88）。
/// 本人確認は本物の SessionLink を通し、Pleasanter の応答だけを疑似にする。
/// </summary>
public sealed class PleasanterSsoTests : AdminTestBase
{
    private const string BaseUrl = "http://127.0.0.1:9/";

    private sealed class FakeClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan span) => _now += span;
    }

    private static string[] SsoArgs(params string[] more) =>
    [
        "--GOOGLECALENDARSYNC_PLEASANTERSSO_ENABLED=true",
        $"--GOOGLECALENDARSYNC_PLEASANTERSSO_INTERNALBASEURL={BaseUrl}",
        "--GOOGLECALENDARSYNC_PLEASANTERSSO_ALLOWINTERNALHTTP=true",
        "--GOOGLECALENDARSYNC_PLEASANTERSSO_LOGINURL=http://pleasanter.example.test/users/login",
        .. more,
    ];

    private async Task<(HttpClient Http, FakePleasanter Pleasanter, FakeClock Clock)> StartSsoAsync(IEnumerable<string>? args = null, AdminAuthOptions? options = null)
    {
        var pleasanter = new FakePleasanter();
        var clock = new FakeClock();
        var (_, http) = await StartAsync(options, extraArgs: args ?? SsoArgs(), configure: b =>
        {
            b.Services.AddSingleton<TimeProvider>(clock);
            b.Services.AddSingleton(sp => AdminAuthSettings.CreateVerification(sp, b.Configuration, pleasanter));
        });
        return (http, pleasanter, clock);
    }

    private static Task<HttpResponseMessage> CheckAsync(HttpClient http, string? cookie = FakePleasanter.AuthCookie, string? site = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/pleasanter-sso/check") { Content = JsonContent.Create(new { }) };
        if (site is not null)
        {
            request.Headers.Add("Sec-Fetch-Site", site);
        }

        return Send(http, request, cookie);
    }

    /// <summary>本ツールのセッションと、Pleasanter の Cookie の両方（ブラウザは両方を送る）。</summary>
    private static string WithPleasanter(string session) => $"{session}; {FakePleasanter.AuthCookie}";

    private static async Task<string?> CodeOf(HttpResponseMessage response) => (await JsonOf(response)).TryGetProperty("code", out var code) ? code.GetString() : null;

    private static async Task<string?> StatusOf(HttpResponseMessage response) => (await JsonOf(response)).TryGetProperty("status", out var status) ? status.GetString() : null;

    [Fact]
    public async Task 既定は無効で_入口は404_状態にも出ない()
    {
        var (_, http) = await StartAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await CheckAsync(http)).StatusCode);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, (await JsonOf(await GetAsync(http, "/api/auth/status", null))).GetProperty("pleasanterSso").ValueKind);
    }

    [Fact]
    public async Task 有効なら状態に出る_他サイトからの要求は断る_管理者が0人なら409()
    {
        var (http, pleasanter, _) = await StartSsoAsync();
        pleasanter.SignIn("admin");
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
    public async Task ログインしていない_Pleasanterに届かない_HTMLが返る_はセッションを出さない()
    {
        var (http, pleasanter, _) = await StartSsoAsync();
        await SetupAndLoginAsync(http);

        // Cookie が無ければ、Pleasanter へ問い合わせずに「未ログイン」
        pleasanter.ClearRequests();
        var none = await CheckAsync(http, cookie: null);
        Assert.Equal("unauthenticated", await StatusOf(none));
        Assert.Empty(pleasanter.Requests);

        // Pleasanter が 401
        var wait = await CheckAsync(http);
        Assert.Equal(HttpStatusCode.OK, wait.StatusCode);
        Assert.Equal("unauthenticated", await StatusOf(wait));
        Assert.Null(CookieOf(wait));

        pleasanter.State = FakePleasanter.Mode.Down;
        var down = await CheckAsync(http);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, down.StatusCode);
        Assert.Equal("upstream-error", await CodeOf(down));
        Assert.Null(CookieOf(down));

        // 200 でも JSON でなければ（ログイン画面の HTML など）、本人確認の成功にしない（厳格な確認）
        pleasanter.State = FakePleasanter.Mode.Html;
        var html = await CheckAsync(http);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, html.StatusCode);
        Assert.Null(CookieOf(html));
    }

    [Fact]
    public async Task 未ログインの理由は_Cookieが無くても401でも_同じ印not_logged_inにする()
    {
        // SessionLink 0.7.0 から、未ログインの FailureReason が None ではなく NoCookie（Cookie が無い）・Unauthorized（HTTP 401）になる。
        // 本ツールは Status で判定し、どちらも従来と同じ「not-logged-in」の印にそろえる
        var pleasanter = new FakePleasanter();
        var (app, _) = await StartAsync(extraArgs: SsoArgs(), configure: b =>
            b.Services.AddSingleton(sp => AdminAuthSettings.CreateVerification(sp, b.Configuration, pleasanter)));
        var verification = app.Services.GetRequiredService<PleasanterSsoVerification>();

        var noCookie = await verification.CheckAsync(new Microsoft.AspNetCore.Http.DefaultHttpContext(), CancellationToken.None);
        Assert.Equal(PleasanterSsoCheckStatus.Unauthenticated, noCookie.Status);
        Assert.Equal("not-logged-in", noCookie.Reason);
        Assert.Empty(pleasanter.Requests);

        var withCookie = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        withCookie.Request.Headers.Cookie = FakePleasanter.AuthCookie;
        var unauthorized = await verification.CheckAsync(withCookie, CancellationToken.None);
        Assert.Equal(PleasanterSsoCheckStatus.Unauthenticated, unauthorized.Status);
        Assert.Equal("not-logged-in", unauthorized.Reason);
        Assert.Contains(pleasanter.Requests, r => r.Path == "/api/users/get");
    }

    [Fact]
    public async Task SessionLinkは未ログインの理由をNoCookieとUnauthorizedで返す()
    {
        // 本ツールが前提にする SessionLink 0.7.0 の値を確かめる（版を上げて値が変わったら、ここで気付く）
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["GOOGLECALENDARSYNC_PLEASANTERSSO_ENABLED"] = "true",
                ["GOOGLECALENDARSYNC_PLEASANTERSSO_INTERNALBASEURL"] = BaseUrl,
                ["GOOGLECALENDARSYNC_PLEASANTERSSO_ALLOWINTERNALHTTP"] = "true",
                ["GOOGLECALENDARSYNC_PLEASANTERSSO_LOGINURL"] = "http://pleasanter.example.test/users/login",
            }).Build();
        using var client = new SessionLink.PleasanterSsoClient(AdminAuthSettings.ReadSessionLinkOptions(configuration, AdminAuthSettings.ReadSso(configuration))!, new FakePleasanter());

        var noCookie = await client.VerifyAsync(Array.Empty<string>());
        Assert.Equal(SessionLink.SessionCheck.NotLoggedIn, noCookie.Status);
        Assert.Equal(SessionLink.SessionFailureReason.NoCookie, noCookie.FailureReason);

        var unauthorized = await client.VerifyAsync([FakePleasanter.AuthCookie]);
        Assert.Equal(SessionLink.SessionCheck.NotLoggedIn, unauthorized.Status);
        Assert.Equal(SessionLink.SessionFailureReason.Unauthorized, unauthorized.FailureReason);
    }

    [Fact]
    public async Task 転送するのはPleasanterの認証Cookieだけ_本ツールのCookieとSessionGuidは送らない()
    {
        var (http, pleasanter, _) = await StartSsoAsync();
        await SetupAndLoginAsync(http);
        pleasanter.SignIn("admin");
        pleasanter.ClearRequests();

        await CheckAsync(http, cookie: $"gcsync_session=own-secret; Pleasanter_SessionGuid=guid; other=x; {FakePleasanter.AuthCookie}; .AspNetCore.CookiesC1=chunk");
        var sent = Assert.Single(pleasanter.Requests, r => r.Path == "/api/users/get").Cookie!;
        Assert.Contains(FakePleasanter.AuthCookie, sent, StringComparison.Ordinal);
        Assert.Contains(".AspNetCore.CookiesC1=chunk", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("gcsync_", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("Pleasanter_SessionGuid", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("other=", sent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 長すぎるCookieは送らず_未ログインとして扱う()
    {
        var (http, pleasanter, _) = await StartSsoAsync();
        await SetupAndLoginAsync(http);
        pleasanter.SignIn("admin");
        pleasanter.ClearRequests();

        var response = await CheckAsync(http, cookie: $"{FakePleasanter.AuthCookie}; .AspNetCore.CookiesC1={new string('a', 4097)}");
        Assert.Equal("unauthenticated", await StatusOf(response));
        Assert.Empty(pleasanter.Requests);
    }

    [Fact]
    public async Task COOKIENAMESは名前として扱う()
    {
        var (http, pleasanter, _) = await StartSsoAsync(SsoArgs("--GOOGLECALENDARSYNC_PLEASANTERSSO_COOKIENAMES=.AspNetCore.Cookies,Custom"));
        await SetupAndLoginAsync(http);
        pleasanter.SignIn("admin");
        pleasanter.ClearRequests();

        await CheckAsync(http, cookie: $"{FakePleasanter.AuthCookie}; Custom=c; CustomSuffix=s");
        var sent = Assert.Single(pleasanter.Requests, r => r.Path == "/api/users/get").Cookie!;
        Assert.Contains("Custom=c", sent, StringComparison.Ordinal);
        // 前方一致ではない
        Assert.DoesNotContain("CustomSuffix", sent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 登録済みの管理者は入れる_居ない人_止めた人_締め出し中の人は入れない()
    {
        var (http, pleasanter, _) = await StartSsoAsync(options: new AdminAuthOptions { SetupToken = Token, SecureCookie = false, LockoutThreshold = 2, LoginAttemptsPerMinutePerIp = 1000, LoginAttemptsPerMinutePerLoginId = 1000 });
        var admin = await SetupAndLoginAsync(http);
        var viewer = await CreateUserAsync(http, admin, "viewer1", "a fresh long password", "Viewer");

        pleasanter.SignIn("viewer1");
        var ok = await CheckAsync(http);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("done", (await JsonOf(ok)).GetProperty("next").GetString());
        var session = CookieOf(ok)!;
        var me = await JsonOf(await GetAsync(http, "/api/auth/me", WithPleasanter(session)));
        Assert.Equal("viewer1", me.GetProperty("loginId").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(http, "/api/admin/users", WithPleasanter(session))).StatusCode);

        // 本ツールに居ない人は、既定では通さない
        pleasanter.SignIn("stranger", userId: 8);
        var unknown = await CheckAsync(http);
        Assert.Equal(HttpStatusCode.Forbidden, unknown.StatusCode);
        Assert.Equal("unknown-user", await CodeOf(unknown));

        // 止めた人
        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(http, $"/api/admin/users/{viewer.GetProperty("id").GetGuid()}/disabled", new { disabled = true }, admin)).StatusCode);
        pleasanter.SignIn("viewer1");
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
    public async Task 部署の許可は本人確認の応答だけで判定する_外れたら403()
    {
        var (http, pleasanter, _) = await StartSsoAsync(SsoArgs("--GOOGLECALENDARSYNC_PLEASANTERSSO_ALLOWEDDEPTIDS=3"));
        await SetupAndLoginAsync(http);

        pleasanter.SignIn("admin", deptId: 3);
        pleasanter.ClearRequests();
        Assert.Equal("signedIn", await StatusOf(await CheckAsync(http)));
        // グループの指定が無いので、グループは取らない（本人確認の 1 回だけ）
        Assert.Single(pleasanter.Requests);

        pleasanter.SignIn("admin", deptId: 4);
        var denied = await CheckAsync(http);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("not-allowed", await CodeOf(denied));
        Assert.Null(CookieOf(denied));
    }

    [Fact]
    public async Task 権限ツリーのユーザー指定はテナントの許可を上書きする()
    {
        var (http, pleasanter, _) = await StartSsoAsync(SsoArgs(
            "--PleasanterSso:LoginPolicy:Tenant=Allow",
            "--PleasanterSso:LoginPolicy:Users:7=Deny"));
        await SetupAndLoginAsync(http);

        pleasanter.SignIn("admin", userId: 7);
        Assert.Equal(HttpStatusCode.Forbidden, (await CheckAsync(http)).StatusCode);

        pleasanter.SignIn("admin", userId: 8);
        Assert.Equal("signedIn", await StatusOf(await CheckAsync(http)));
    }

    [Fact]
    public async Task グループの許可は本人のCookieで取ったグループで判定する()
    {
        var (http, pleasanter, _) = await StartSsoAsync(SsoArgs("--GOOGLECALENDARSYNC_PLEASANTERSSO_ALLOWEDGROUPIDS=10"));
        await SetupAndLoginAsync(http);

        pleasanter.SignIn("admin", deptId: 4);
        pleasanter.Groups.Add(10);
        pleasanter.ClearRequests();
        Assert.Equal("signedIn", await StatusOf(await CheckAsync(http)));
        var groups = Assert.Single(pleasanter.Requests, r => r.Path == "/api/groups/get");
        Assert.Contains(FakePleasanter.AuthCookie, groups.Cookie!, StringComparison.Ordinal);
        // API キーは使わない
        Assert.DoesNotContain("ApiKey", groups.Body, StringComparison.Ordinal);

        pleasanter.Groups.Clear();
        pleasanter.Groups.Add(11);
        Assert.Equal("not-allowed", await CodeOf(await CheckAsync(http)));
    }

    [Fact]
    public async Task API利用が禁止の人は_ログインできず_管理者へ依頼する案内の印になる()
    {
        var (http, pleasanter, _) = await StartSsoAsync();
        await SetupAndLoginAsync(http);
        pleasanter.SignIn("admin");
        pleasanter.State = FakePleasanter.Mode.ApiDisabled;
        pleasanter.ClearRequests();
        var response = await CheckAsync(http);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("api-unavailable", await CodeOf(response));
        Assert.Null(CookieOf(response));
        // API キーによる代わりの確認はしない（本人確認の 1 回だけ）
        Assert.Single(pleasanter.Requests);
    }

    [Fact]
    public async Task 登録済みの2要素は省かせない_必須で未登録なら登録へ()
    {
        var (http, pleasanter, _) = await StartSsoAsync();
        var admin = await SetupAndLoginAsync(http);
        var (secret, cookies) = await BeginTotpAsync(http, admin);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(http, "/api/auth/totp/complete", new { code = TotpTests.CodeAt(secret, DateTimeOffset.UtcNow) }, cookies)).StatusCode);

        pleasanter.SignIn("admin");
        var response = await CheckAsync(http);
        Assert.Equal("totp", (await JsonOf(response)).GetProperty("next").GetString());
        var pending = CookieOf(response)!;
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(http, "/api/auth/me", WithPleasanter(pending))).StatusCode);
    }

    [Fact]
    public async Task 必須で未登録なら_Pleasanterから来ても登録へ進む()
    {
        var (http, pleasanter, _) = await StartSsoAsync(options: new AdminAuthOptions { SetupToken = Token, SecureCookie = false, TwoFactor = TwoFactorPolicy.Required });
        await PostAsync(http, "/api/auth/setup", new { setupToken = Token, loginId = "admin", password = AdminPassword });
        pleasanter.SignIn("admin");
        Assert.Equal("enroll", (await JsonOf(await CheckAsync(http))).GetProperty("next").GetString());
    }

    [Fact]
    public async Task 自動登録は_許可する所属を決めたときだけ_Viewerで作る()
    {
        var (http, pleasanter, _) = await StartSsoAsync(SsoArgs("--GOOGLECALENDARSYNC_PLEASANTERSSO_UNKNOWNUSER=Register", "--GOOGLECALENDARSYNC_PLEASANTERSSO_ALLOWEDDEPTIDS=3"));
        var admin = await SetupAndLoginAsync(http);
        pleasanter.SignIn("newcomer", userId: 9, deptId: 3);
        var created = await CheckAsync(http);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var users = await JsonOf(await GetAsync(http, "/api/admin/users", admin));
        Assert.Equal("Viewer", users.EnumerateArray().Single(u => u.GetProperty("loginId").GetString() == "newcomer").GetProperty("role").GetString());
        // 自動で作った人は、パスワードでは入れない
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(http, "/api/auth/login", new { loginId = "newcomer", password = "anything long enough 1" })).StatusCode);
    }

    [Fact]
    public async Task 自動登録は_許可する所属が無いと断る()
    {
        var (http, pleasanter, _) = await StartSsoAsync(SsoArgs("--GOOGLECALENDARSYNC_PLEASANTERSSO_UNKNOWNUSER=Register"));
        await SetupAndLoginAsync(http);
        pleasanter.SignIn("newcomer", userId: 9);
        // 許可する所属が無いまま自動登録すると、Pleasanter の全利用者が入れてしまう
        Assert.Equal(HttpStatusCode.Forbidden, (await CheckAsync(http)).StatusCode);
    }

    [Fact]
    public async Task 自動登録の役割にAdministratorは選べず_設定の誤りは起動時に止まる()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => StartSsoAsync(SsoArgs("--GOOGLECALENDARSYNC_PLEASANTERSSO_UNKNOWNUSER=Register", "--GOOGLECALENDARSYNC_PLEASANTERSSO_REGISTERROLE=Administrator")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => StartSsoAsync(["--GOOGLECALENDARSYNC_PLEASANTERSSO_ENABLED=true"]));
        // http の内部 URL には ALLOWINTERNALHTTP=true が要る
        await Assert.ThrowsAsync<InvalidOperationException>(() => StartSsoAsync(["--GOOGLECALENDARSYNC_PLEASANTERSSO_ENABLED=true", $"--GOOGLECALENDARSYNC_PLEASANTERSSO_INTERNALBASEURL={BaseUrl}", "--GOOGLECALENDARSYNC_PLEASANTERSSO_LOGINURL=/users/login"]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => StartSsoAsync(SsoArgs("--GOOGLECALENDARSYNC_PLEASANTERSSO_REVALIDATEMINUTES=0")));
        // 本ツールの Cookie と重なる名前は送らせない
        await Assert.ThrowsAsync<InvalidOperationException>(() => StartSsoAsync(SsoArgs("--GOOGLECALENDARSYNC_PLEASANTERSSO_COOKIENAMES=gcsync_session")));
    }

    [Fact]
    public async Task 入ったあとも_間隔ごとにPleasanterへ確かめ直し_外れたら落とす()
    {
        var (http, pleasanter, clock) = await StartSsoAsync(SsoArgs("--GOOGLECALENDARSYNC_PLEASANTERSSO_REVALIDATEMINUTES=5"));
        var admin = await SetupAndLoginAsync(http);
        await CreateUserAsync(http, admin, "viewer1", "a fresh long password", "Viewer");
        pleasanter.SignIn("viewer1");
        var session = CookieOf(await CheckAsync(http))!;

        // 間隔の内は、問い合わせない（Pleasanter がログアウトしても、まだ通る）
        pleasanter.State = FakePleasanter.Mode.LoggedOut;
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(http, "/api/auth/me", WithPleasanter(session))).StatusCode);

        // 間隔を過ぎて、同じ人なら通る（時刻を更新する）
        clock.Advance(TimeSpan.FromMinutes(6));
        pleasanter.SignIn("viewer1");
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(http, "/api/auth/me", WithPleasanter(session))).StatusCode);

        // 別の人に替わった・ログアウトした・届かない、は落とす
        clock.Advance(TimeSpan.FromMinutes(6));
        pleasanter.SignIn("viewer1", userId: 99);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(http, "/api/auth/me", WithPleasanter(session))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(http, "/api/auth/me", WithPleasanter(session))).StatusCode);

        pleasanter.SignIn("viewer1");
        var second = CookieOf(await CheckAsync(http))!;
        clock.Advance(TimeSpan.FromMinutes(6));
        pleasanter.State = FakePleasanter.Mode.Down;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await GetAsync(http, "/api/auth/me", WithPleasanter(second))).StatusCode);
        pleasanter.SignIn("viewer1");
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(http, "/api/auth/me", WithPleasanter(second))).StatusCode);

        // ログアウト済み（Pleasanter の Cookie が届かない）も落とす
        var third = CookieOf(await CheckAsync(http))!;
        clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(http, "/api/auth/me", third)).StatusCode);

        // パスワードで入ったセッションは、確かめ直しの対象外
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(http, "/api/auth/me", admin)).StatusCode);
    }

    [Fact]
    public void 設定はSessionLinkで読む()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["GOOGLECALENDARSYNC_PLEASANTERSSO_ENABLED"] = "true",
                ["GOOGLECALENDARSYNC_PLEASANTERSSO_INTERNALBASEURL"] = "https://pleasanter.internal.test/sub",
                ["GOOGLECALENDARSYNC_PLEASANTERSSO_LOGINURL"] = "/users/login",
                ["GOOGLECALENDARSYNC_PLEASANTERSSO_TIMEOUTSECONDS"] = "7",
                ["GOOGLECALENDARSYNC_PLEASANTERSSO_ALLOWEDDEPTIDS"] = "3,4",
                ["GOOGLECALENDARSYNC_PLEASANTERSSO_ALLOWEDGROUPIDS"] = "10",
            }).Build();
        var settings = AdminAuthSettings.ReadSso(configuration);

        var link = AdminAuthSettings.ReadSessionLinkOptions(configuration, settings)!;
        Assert.Equal(new Uri("https://pleasanter.internal.test/sub/"), link.BaseUrl);
        Assert.Equal(".AspNetCore.Cookies", link.CookieName);
        Assert.Empty(link.AdditionalCookieNames);
        Assert.True(link.StrictVerification);
        Assert.False(link.AllowInternalHttp);
        Assert.Equal(TimeSpan.FromSeconds(7), link.Timeout);

        var rules = settings.ToLoginAccessRules();
        Assert.Equal(new long[] { 3, 4 }, rules.Allow.Depts);
        Assert.Equal(new long[] { 10 }, rules.Allow.Groups);
        Assert.True(rules.Deny.IsEmpty);

        var empty = new ConfigurationBuilder().Build();
        var disabled = AdminAuthSettings.ReadSso(empty);
        Assert.Null(AdminAuthSettings.ReadSessionLinkOptions(empty, disabled));
        Assert.True(disabled.ToLoginAccessRules().IsEmpty);
    }
}
