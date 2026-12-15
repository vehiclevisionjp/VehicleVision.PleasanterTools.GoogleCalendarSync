using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Tests;

/// <summary>SAML 2.0 で管理画面へ入る(Issue #79)。IdP は <see cref="FakeIdp"/>(署名した応答を作る)。実際の IdP(Keycloak)での往復は実機で確認する。</summary>
public sealed class SamlTests : AdminTestBase
{
    private const string Prefix = "--GOOGLECALENDARSYNC_SAML_";
    private const string AdminLogin = "admin@example.jp";
    private readonly FakeIdp _idp = new();

    /// <summary>手で扱う cookie の入れ物(Secure の cookie は http では自動で送られないので、自分で持つ)。</summary>
    private sealed class Jar
    {
        public Dictionary<string, string> Cookies { get; } = [];

        public void Absorb(HttpResponseMessage response)
        {
            if (!response.Headers.TryGetValues("Set-Cookie", out var lines))
            {
                return;
            }

            foreach (var line in lines)
            {
                var pair = line.Split(';', 2)[0];
                var at = pair.IndexOf('=');
                var name = pair[..at];
                var value = pair[(at + 1)..];
                if (value.Length == 0 || line.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase))
                {
                    Cookies.Remove(name);
                }
                else
                {
                    Cookies[name] = value;
                }
            }
        }

        public HttpRequestMessage Request(HttpMethod method, string url, HttpContent? content = null)
        {
            var request = new HttpRequestMessage(method, url) { Content = content };
            if (Cookies.Count > 0)
            {
                request.Headers.Add("Cookie", string.Join("; ", Cookies.Select(c => $"{c.Key}={c.Value}")));
            }

            return request;
        }
    }

    private static string[] SamlArgs(FakeIdp idp, params string[] more) =>
    [
        "--Admin:PublicBaseUrl=http://feed.test",
        Prefix + "ENABLED=true",
        Prefix + "ENTITYID=" + FakeIdp.SpEntityId,
        Prefix + "IDPENTITYID=" + FakeIdp.EntityId,
        Prefix + "SINGLESIGNONURL=" + FakeIdp.SingleSignOnUrl,
        Prefix + "IDPCERTIFICATE=" + idp.CertificatePem,
        .. more,
    ];

    private static AdminAuthOptions Options(TwoFactorPolicy policy = TwoFactorPolicy.Optional, int lockout = 5) =>
        new() { SetupToken = Token, SecureCookie = false, PublicBaseUrl = "http://feed.test", TwoFactor = policy, LockoutThreshold = lockout, LoginAttemptsPerMinutePerIp = 1000, LoginAttemptsPerMinutePerLoginId = 1000 };

    private async Task<(HttpClient Http, string Admin)> StartSamlAsync(IEnumerable<string>? more = null, AdminAuthOptions? options = null, bool setup = true)
    {
        var (app, _) = await StartAsync(options ?? Options(), extraArgs: SamlArgs(_idp, [.. more ?? []]));
        var http = NoRedirectClient(app);
        return (http, setup ? await SetupAndLoginAsync(http, AdminLogin) : string.Empty);
    }

    /// <summary>リダイレクトを追わない(IdP への転送先は見るだけで、本当には行かない)。</summary>
    private static HttpClient NoRedirectClient(Microsoft.AspNetCore.Builder.WebApplication app) =>
        new(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false }) { BaseAddress = new Uri(app.Urls.First()) };

    private static StringContent Form(string field, string value) =>
        new($"{field}={Uri.EscapeDataString(value)}", System.Text.Encoding.UTF8, "application/x-www-form-urlencoded");

    private static string LocationOf(HttpResponseMessage response) => response.Headers.Location!.OriginalString;

    /// <summary>ログインを始める。相関 cookie と、AuthnRequest の ID を返す。</summary>
    private static async Task<(Jar Jar, string RequestId, HttpResponseMessage Response)> StartLoginAsync(HttpClient http, string? returnUrl = null)
    {
        var jar = new Jar();
        var response = await http.SendAsync(jar.Request(HttpMethod.Get, "/api/auth/saml/login" + (returnUrl is null ? "" : "?returnUrl=" + Uri.EscapeDataString(returnUrl))));
        jar.Absorb(response);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return (jar, FakeIdp.RequestIdOf(LocationOf(response)), response);
    }

    private static async Task<HttpResponseMessage> PostAcsAsync(HttpClient http, Jar jar, string samlResponse)
    {
        var response = await http.SendAsync(jar.Request(HttpMethod.Post, "/api/auth/saml/acs", Form("SAMLResponse", samlResponse)));
        jar.Absorb(response);
        return response;
    }

    private static async Task<HttpStatusCode> MeStatusAsync(HttpClient http, Jar jar) =>
        (await http.SendAsync(jar.Request(HttpMethod.Get, "/api/auth/me"))).StatusCode;

    private static async Task<JsonElement> StatusAsync(HttpClient http, Jar? jar = null) =>
        await JsonOf(await http.SendAsync((jar ?? new Jar()).Request(HttpMethod.Get, "/api/auth/status")));

    private async Task<Jar> SignInAsync(HttpClient http, string nameId, string sessionIndex = "session-1")
    {
        var (jar, requestId, _) = await StartLoginAsync(http);
        var acs = await PostAcsAsync(http, jar, _idp.Response(requestId, nameId, sessionIndex));
        Assert.Equal(HttpStatusCode.Redirect, acs.StatusCode);
        return jar;
    }

    // ---- 無効・設定 ------------------------------------------------------------------

    [Fact]
    public async Task 既定では無効で_入口はどれも404_状態にも出ない()
    {
        var (_, http) = await StartAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/auth/saml/metadata")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/auth/saml/login")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsync("/api/auth/saml/acs", Form("SAMLResponse", "x"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/auth/saml/slo")).StatusCode);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, (await StatusAsync(http)).GetProperty("saml").ValueKind);
    }

    [Fact]
    public async Task 設定の誤りは起動時に止まる()
    {
        // 有効なのに必要な設定が無い
        await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(extraArgs: [Prefix + "ENABLED=true"]));
        // 証明書が読めない
        await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(extraArgs: SamlArgs(_idp, Prefix + "IDPCERTIFICATE=-----BEGIN CERTIFICATE-----\nnot a certificate\n-----END CERTIFICATE-----")));
        // 自動登録の役割に Administrator は選べない
        await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(extraArgs: SamlArgs(_idp, Prefix + "UNKNOWNUSER=Register", Prefix + "REGISTERROLE=Administrator")));
        // 属性から取るのに属性名が無い・知らない値・URL
        await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(extraArgs: SamlArgs(_idp, Prefix + "LOGINIDSOURCE=Claim")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(extraArgs: SamlArgs(_idp, Prefix + "UNKNOWNUSER=Maybe")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(extraArgs: SamlArgs(_idp, Prefix + "SINGLESIGNONURL=ftp://idp")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(extraArgs: ["--Admin:PublicBaseUrl=not-a-url"]));
    }

    [Fact]
    public async Task 有効にするとメタデータが出て_ログイン画面の釦の情報が公開される()
    {
        var (http, _) = await StartSamlAsync([Prefix + "BUTTONLABEL=社内アカウントでログイン"], setup: false);

        var metadata = await http.GetAsync("/api/auth/saml/metadata");

        Assert.Equal(HttpStatusCode.OK, metadata.StatusCode);
        Assert.Contains("samlmetadata+xml", metadata.Content.Headers.ContentType!.MediaType);
        var xml = await metadata.Content.ReadAsStringAsync();
        Assert.Contains(FakeIdp.SpEntityId, xml);
        Assert.Contains("http://feed.test/api/auth/saml/acs", xml);
        Assert.Contains("HTTP-POST", xml);

        var saml = (await StatusAsync(http)).GetProperty("saml");
        Assert.True(saml.GetProperty("enabled").GetBoolean());
        Assert.Equal("社内アカウントでログイン", saml.GetProperty("buttonLabel").GetString());
        Assert.False(saml.GetProperty("logout").GetBoolean());
    }

    // ---- ログインの開始 ----------------------------------------------------------------

    [Fact]
    public async Task ログインはIdPへ要求を渡し_相関cookieはSameSite_None_Secure_HttpOnlyで入口の下だけ()
    {
        var (http, _) = await StartSamlAsync();

        var (_, requestId, response) = await StartLoginAsync(http);

        Assert.StartsWith(FakeIdp.SingleSignOnUrl, LocationOf(response));
        Assert.StartsWith("_", requestId);
        var cookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("gcsync_saml=", StringComparison.Ordinal));
        Assert.Contains("samesite=none", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/api/auth/saml", cookie, StringComparison.OrdinalIgnoreCase);
        // 要求の識別子を平文で置かない(暗号化している)
        Assert.DoesNotContain(requestId, cookie);
    }

    // ---- 成功 ------------------------------------------------------------------------

    [Fact]
    public async Task 登録済みの管理者はIdPの応答で入れ_管理画面へ戻り_セッションにSAMLの鍵が残る()
    {
        var (http, _) = await StartSamlAsync([Prefix + "SINGLELOGOUTURL=" + FakeIdp.SingleLogoutUrl]);
        var (jar, requestId, _) = await StartLoginAsync(http, "/admin/users");

        var acs = await PostAcsAsync(http, jar, _idp.Response(requestId, AdminLogin));

        Assert.Equal(HttpStatusCode.Redirect, acs.StatusCode);
        Assert.Equal("/admin/users", LocationOf(acs));
        Assert.False(jar.Cookies.ContainsKey("gcsync_saml"));
        var me = await JsonOf(await http.SendAsync(jar.Request(HttpMethod.Get, "/api/auth/me")));
        Assert.Equal(AdminLogin, me.GetProperty("loginId").GetString());
        Assert.True(me.GetProperty("viaSaml").GetBoolean());
        Assert.True((await StatusAsync(http)).GetProperty("saml").GetProperty("logout").GetBoolean());

        var admin = jar.Cookies[AdminEndpoints.CookieName];
        var audit = await (await http.SendAsync(jar.Request(HttpMethod.Get, "/api/admin/audit-logs?action=login&limit=50"))).Content.ReadAsStringAsync();
        Assert.Contains("via=Saml", audit, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(admin);
    }

    [Fact]
    public async Task 戻り先は管理画面の中の絶対パスだけ()
    {
        var (http, _) = await StartSamlAsync();

        foreach (var bad in new[] { "https://evil.test/", "//evil.test/", "/\\evil.test", "/other" })
        {
            var (jar, requestId, _) = await StartLoginAsync(http, bad);
            var acs = await PostAcsAsync(http, jar, _idp.Response(requestId, AdminLogin));
            Assert.Equal("/admin/", LocationOf(acs));
        }
    }

    [Fact]
    public async Task ログインIDを属性から取れる()
    {
        var (http, _) = await StartSamlAsync([Prefix + "LOGINIDSOURCE=Claim", Prefix + "LOGINIDCLAIM=urn:mail"]);
        var (jar, requestId, _) = await StartLoginAsync(http);

        await PostAcsAsync(http, jar, _idp.Response(requestId, "opaque-name-id", extraClaims: [new System.Security.Claims.Claim("urn:mail", AdminLogin)]));

        Assert.Equal(HttpStatusCode.OK, await MeStatusAsync(http, jar));
    }

    // ---- 本ツールに居ない・無効・締め出し・管理者 0 人 ----------------------------------------

    [Fact]
    public async Task 居ない利用者は既定では通さない()
    {
        var (http, _) = await StartSamlAsync();
        var (jar, requestId, _) = await StartLoginAsync(http);

        var acs = await PostAcsAsync(http, jar, _idp.Response(requestId, "stranger@example.com"));

        Assert.Equal("/admin/?samlError=unknown-user", LocationOf(acs));
        Assert.False(jar.Cookies.ContainsKey(AdminEndpoints.CookieName));
    }

    [Fact]
    public async Task 管理者が0人なら_IdPで来ても最初の管理者は作らせない()
    {
        var (http, _) = await StartSamlAsync([Prefix + "UNKNOWNUSER=Register"], setup: false);
        var (jar, requestId, _) = await StartLoginAsync(http);

        var acs = await PostAcsAsync(http, jar, _idp.Response(requestId, "first@example.com"));

        Assert.Equal("/admin/?samlError=setup-required", LocationOf(acs));
        Assert.False(jar.Cookies.ContainsKey(AdminEndpoints.CookieName));
        Assert.True((await StatusAsync(http)).GetProperty("needsSetup").GetBoolean());
    }

    [Fact]
    public async Task 自動登録は_Viewerで作る_パスワードでは入れず_2回目は作り直さない()
    {
        var (http, admin) = await StartSamlAsync([Prefix + "UNKNOWNUSER=Register"]);
        var (jar, requestId, _) = await StartLoginAsync(http);

        var acs = await PostAcsAsync(http, jar, _idp.Response(requestId, "newbie@example.com"));

        Assert.Equal("/admin/", LocationOf(acs));
        var me = await JsonOf(await http.SendAsync(jar.Request(HttpMethod.Get, "/api/auth/me")));
        Assert.Equal("Viewer", me.GetProperty("role").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(jar.Request(HttpMethod.Get, "/api/admin/users"))).StatusCode);

        // 誰も知らないパスワードなので、パスワードでは入れない
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(http, "/api/auth/login", new { loginId = "newbie@example.com", password = "anything long enough 1" })).StatusCode);

        var (jar2, requestId2, _) = await StartLoginAsync(http);
        await PostAcsAsync(http, jar2, _idp.Response(requestId2, "newbie@example.com"));
        var users = await JsonOf(await GetAsync(http, "/api/admin/users", admin));
        Assert.Equal(1, users.EnumerateArray().Count(u => u.GetProperty("loginId").GetString() == "newbie@example.com"));
        var actions = await (await GetAsync(http, "/api/admin/audit-logs?action=user.jit&limit=50", admin)).Content.ReadAsStringAsync();
        Assert.Contains("via=saml;role=Viewer", actions);
    }

    [Fact]
    public async Task 無効にした人と締め出し中の人は_セッションを出さずに断る()
    {
        var (http, admin) = await StartSamlAsync(options: Options(lockout: 2));
        var viewer = await CreateUserAsync(http, admin, "off@example.com", "a fresh long password", "Viewer");

        // 締め出し中
        for (var i = 0; i < 2; i++)
        {
            await PostAsync(http, "/api/auth/login", new { loginId = "off@example.com", password = "wrong password value" });
        }

        var (lockedJar, id1, _) = await StartLoginAsync(http);
        var locked = await PostAcsAsync(http, lockedJar, _idp.Response(id1, "off@example.com"));
        Assert.Equal("/admin/?samlError=locked", LocationOf(locked));
        Assert.False(lockedJar.Cookies.ContainsKey(AdminEndpoints.CookieName));

        // 無効
        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(http, $"/api/admin/users/{viewer.GetProperty("id").GetGuid()}/disabled", new { disabled = true }, admin)).StatusCode);
        var (offJar, id2, _) = await StartLoginAsync(http);
        var off = await PostAcsAsync(http, offJar, _idp.Response(id2, "off@example.com"));
        Assert.Equal("/admin/?samlError=disabled", LocationOf(off));
        Assert.False(offJar.Cookies.ContainsKey(AdminEndpoints.CookieName));
    }

    // ---- 応答の検証 ------------------------------------------------------------------

    [Fact]
    public async Task 応答の署名_受信者_発行者_宛先_要求との対応_相関cookie_IdPのエラーのどれが違っても入れない()
    {
        var (http, _) = await StartSamlAsync();
        using var otherIdp = new FakeIdp("CN=other-idp");

        async Task<string> AttemptAsync(Func<string, string> response, string name, bool dropRelay = false)
        {
            var (jar, requestId, _) = await StartLoginAsync(http);
            if (dropRelay)
            {
                jar.Cookies.Clear();
            }

            var acs = await PostAcsAsync(http, jar, response(requestId));
            Assert.False(jar.Cookies.ContainsKey(AdminEndpoints.CookieName), $"セッションが張られた: {name}");
            return LocationOf(acs);
        }

        const string Invalid = "/admin/?samlError=invalid";
        Assert.Equal(Invalid, await AttemptAsync(id => _idp.Response(id, AdminLogin, signWith: otherIdp.Certificate), "別の IdP の署名"));
        Assert.Equal(Invalid, await AttemptAsync(id => _idp.Response(id, AdminLogin, audience: "https://someone-else.test/"), "受信者違い"));
        Assert.Equal(Invalid, await AttemptAsync(id => _idp.Response(id, AdminLogin, issuer: "https://evil-idp.test/"), "発行者違い"));
        Assert.Equal(Invalid, await AttemptAsync(id => _idp.Response(id, AdminLogin, destination: new Uri("http://feed.test/elsewhere")), "宛先違い"));
        Assert.Equal(Invalid, await AttemptAsync(_ => _idp.Response("_someone-elses-request", AdminLogin), "別の要求への応答"));
        Assert.Equal(Invalid, await AttemptAsync(id => _idp.Response(id, AdminLogin), "相関 cookie なし", dropRelay: true));
        Assert.Equal(Invalid, await AttemptAsync(id => _idp.Response(id, AdminLogin, success: false), "IdP のエラー"));
        Assert.Equal(Invalid, await AttemptAsync(_ => "not-base64-at-all!!", "壊れた応答"));
        Assert.Equal(Invalid, await AttemptAsync(id => _idp.Response(id, " "), "空の NameID"));
    }

    [Fact]
    public async Task 改ざんした応答は署名の検証で落ちる_失敗は監査ログへ残る()
    {
        var (http, admin) = await StartSamlAsync();
        var (jar, requestId, _) = await StartLoginAsync(http);
        var xml = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(_idp.Response(requestId, "stranger@example.com"))).Replace("stranger@example.com", AdminLogin);

        var acs = await PostAcsAsync(http, jar, Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(xml)));

        Assert.Equal("/admin/?samlError=invalid", LocationOf(acs));
        Assert.False(jar.Cookies.ContainsKey(AdminEndpoints.CookieName));
        var audit = await (await GetAsync(http, "/api/admin/audit-logs?action=login.saml&limit=50", admin)).Content.ReadAsStringAsync();
        Assert.Contains("invalid-response", audit);
    }

    // ---- 2 要素 ----------------------------------------------------------------------

    [Fact]
    public async Task 登録済みの2要素は_SAMLで来ても省かせない_コードを通すとSAMLの鍵が引き継がれる()
    {
        var (http, admin) = await StartSamlAsync();
        var (secret, cookies) = await BeginTotpAsync(http, admin);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(http, "/api/auth/totp/complete", new { code = TotpTests.CodeAt(secret, DateTimeOffset.UtcNow) }, cookies)).StatusCode);

        var jar = await SignInAsync(http, AdminLogin);

        // まだ入れていない(途中の段階)。画面は status の pendingStep で続きを知る
        Assert.Equal(HttpStatusCode.Unauthorized, await MeStatusAsync(http, jar));
        Assert.Equal("totp", (await StatusAsync(http, jar)).GetProperty("pendingStep").GetString());

        var totp = await http.SendAsync(jar.Request(HttpMethod.Post, "/api/auth/login/totp", JsonContent.Create(new { code = TotpTests.CodeAt(secret, DateTimeOffset.UtcNow.AddSeconds(30)) })));
        jar.Absorb(totp);
        Assert.Equal(HttpStatusCode.OK, totp.StatusCode);
        var me = await JsonOf(await http.SendAsync(jar.Request(HttpMethod.Get, "/api/auth/me")));
        Assert.True(me.GetProperty("viaSaml").GetBoolean());
    }

    [Fact]
    public async Task 必須の方針では_SAMLで来た未登録の人も登録へ進ませる()
    {
        var (http, _) = await StartSamlAsync([Prefix + "UNKNOWNUSER=Register"], Options(TwoFactorPolicy.Required), setup: false);
        await PostAsync(http, "/api/auth/setup", new { setupToken = Token, loginId = AdminLogin, password = AdminPassword });

        var (jar, requestId, _) = await StartLoginAsync(http);
        await PostAcsAsync(http, jar, _idp.Response(requestId, "newbie@example.com"));

        Assert.Equal(HttpStatusCode.Unauthorized, await MeStatusAsync(http, jar));
        Assert.Equal("enroll", (await StatusAsync(http, jar)).GetProperty("pendingStep").GetString());
        var begin = await http.SendAsync(jar.Request(HttpMethod.Post, "/api/auth/enroll/begin", JsonContent.Create(new { })));
        Assert.Equal(HttpStatusCode.OK, begin.StatusCode);
    }

    // ---- 単一ログアウト -----------------------------------------------------------------

    [Fact]
    public async Task 自分からのログアウトは_セッションを捨て_単一ログアウトが有効ならIdPへ頼む()
    {
        var (http, _) = await StartSamlAsync([Prefix + "SINGLELOGOUTURL=" + FakeIdp.SingleLogoutUrl]);
        var jar = await SignInAsync(http, AdminLogin);
        Assert.Equal(HttpStatusCode.OK, await MeStatusAsync(http, jar));

        var logout = await http.SendAsync(jar.Request(HttpMethod.Get, "/api/auth/saml/logout"));
        jar.Absorb(logout);

        Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        Assert.StartsWith(FakeIdp.SingleLogoutUrl, LocationOf(logout));
        Assert.Contains("SAMLRequest=", LocationOf(logout));
        Assert.Equal(HttpStatusCode.Unauthorized, await MeStatusAsync(http, jar));
    }

    [Fact]
    public async Task 単一ログアウトが無ければ_こちらのセッションだけを捨てて画面へ戻る()
    {
        var (http, _) = await StartSamlAsync();
        var jar = await SignInAsync(http, AdminLogin);

        var logout = await http.SendAsync(jar.Request(HttpMethod.Get, "/api/auth/saml/logout"));
        jar.Absorb(logout);

        Assert.Equal("/admin/", LocationOf(logout));
        Assert.Equal(HttpStatusCode.Unauthorized, await MeStatusAsync(http, jar));
    }

    [Fact]
    public async Task IdPからの単一ログアウトは_署名を検証して_cookieなしでも対応するセッションだけを失効させる()
    {
        var (http, _) = await StartSamlAsync([Prefix + "SINGLELOGOUTURL=" + FakeIdp.SingleLogoutUrl]);
        var first = await SignInAsync(http, AdminLogin, "s-1");
        var second = await SignInAsync(http, AdminLogin, "s-2");

        // 別の IdP の要求では何も起きない
        using var other = new FakeIdp("CN=other-idp");
        var rejected = await http.PostAsync("/api/auth/saml/slo", Form("SAMLRequest", other.LogoutRequest(AdminLogin, "s-1")));
        Assert.StartsWith("/admin/", LocationOf(rejected));
        Assert.Equal(HttpStatusCode.OK, await MeStatusAsync(http, first));
        Assert.Equal(HttpStatusCode.OK, await MeStatusAsync(http, second));

        // 本物の IdP の要求(cookie は付かない)。セッション索引で、その 1 つだけが失効する
        var slo = await http.PostAsync("/api/auth/saml/slo", Form("SAMLRequest", _idp.LogoutRequest(AdminLogin, "s-1")));
        Assert.StartsWith(FakeIdp.SingleLogoutUrl, LocationOf(slo));
        Assert.Contains("SAMLResponse=", LocationOf(slo));
        Assert.Equal(HttpStatusCode.Unauthorized, await MeStatusAsync(http, first));
        Assert.Equal(HttpStatusCode.OK, await MeStatusAsync(http, second));

        // セッション索引が無ければ、その NameID のセッションをすべて失効させる
        await http.PostAsync("/api/auth/saml/slo", Form("SAMLRequest", _idp.LogoutRequest(AdminLogin, null)));
        Assert.Equal(HttpStatusCode.Unauthorized, await MeStatusAsync(http, second));
    }
}
