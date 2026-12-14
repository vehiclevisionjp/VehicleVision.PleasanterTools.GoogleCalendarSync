using System.Net;
using System.Text.Json;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Tests;

/// <summary>2 要素認証(TOTP・復旧コード。Issue #53)。実際の Kestrel と SQLite で、登録・ログイン・再利用の拒否・ロック・解除を確かめる。</summary>
public sealed class TotpApiTests : AdminTestBase
{
    private static string CodeAt(string secret, int stepOffset = 0) =>
        TotpTests.CodeAt(secret, DateTimeOffset.UtcNow.AddSeconds(30 * stepOffset));

    private record Enrolled(HttpClient Http, string Session, string Secret, IReadOnlyList<string> RecoveryCodes);

    /// <summary>管理者を作ってログインし、TOTP を登録する(登録時の確認のコードは、いまのステップ)。</summary>
    private async Task<Enrolled> EnrollAsync(AdminAuthOptions? options = null)
    {
        var (_, http) = await StartAsync(options);
        var session = await SetupAndLoginAsync(http);
        var begin = await PostAsync(http, "/api/auth/totp/begin", new { password = AdminPassword }, session);
        Assert.Equal(HttpStatusCode.OK, begin.StatusCode);
        var json = await JsonOf(begin);
        var secret = json.GetProperty("secret").GetString()!;
        Assert.StartsWith("otpauth://totp/", json.GetProperty("uri").GetString(), StringComparison.Ordinal);

        var complete = await PostAsync(http, "/api/auth/totp/complete", new { code = CodeAt(secret) }, session);
        Assert.Equal(HttpStatusCode.OK, complete.StatusCode);
        var codes = (await JsonOf(complete)).GetProperty("recoveryCodes").EnumerateArray().Select(e => e.GetString()!).ToList();
        return new Enrolled(http, session, secret, codes);
    }

    private static async Task<(string Pending, JsonElement Body)> PasswordStepAsync(HttpClient http, string password = AdminPassword)
    {
        var response = await PostAsync(http, "/api/auth/login", new { loginId = "admin", password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (CookieOf(response)!, await JsonOf(response));
    }

    [Fact]
    public async Task 登録は_パスワードの再入力と確認のコードが要り_確認するまで有効にならない()
    {
        var (_, http) = await StartAsync();
        var session = await SetupAndLoginAsync(http);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, "/api/auth/totp/begin", new { password = "wrong password value" }, session)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(http, "/api/auth/totp/begin", new { password = AdminPassword })).StatusCode);

        var secret = (await JsonOf(await PostAsync(http, "/api/auth/totp/begin", new { password = AdminPassword }, session))).GetProperty("secret").GetString()!;
        Assert.False((await JsonOf(await GetAsync(http, "/api/auth/me", session))).GetProperty("totpEnabled").GetBoolean());

        // 間違ったコードでは有効にならず、ログインはパスワードだけで入れる
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, "/api/auth/totp/complete", new { code = "000000" }, session)).StatusCode);
        Assert.Equal("done", (await JsonOf(await PostAsync(http, "/api/auth/login", new { loginId = "admin", password = AdminPassword }))).GetProperty("step").GetString());

        Assert.Equal(HttpStatusCode.OK, (await PostAsync(http, "/api/auth/totp/complete", new { code = CodeAt(secret) }, session)).StatusCode);
        Assert.True((await JsonOf(await GetAsync(http, "/api/auth/me", session))).GetProperty("totpEnabled").GetBoolean());

        // すでに有効なら、もう一度は始められない
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, "/api/auth/totp/begin", new { password = AdminPassword }, session)).StatusCode);
    }

    [Fact]
    public async Task 有効にすると_パスワードだけでは入れず_Pendingでは管理APIを使えない()
    {
        var e = await EnrollAsync();
        Assert.Equal(10, e.RecoveryCodes.Count);

        var (pending, body) = await PasswordStepAsync(e.Http);
        Assert.Equal("totp", body.GetProperty("step").GetString());
        Assert.False(body.TryGetProperty("user", out _));

        // パスワードの段階のセッションでは、何もできない
        foreach (var path in new[] { "/api/auth/me", "/api/admin/users", "/api/admin/configs", "/api/admin/audit-logs" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(e.Http, path, pending)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(e.Http, "/api/auth/totp/begin", new { password = AdminPassword }, pending)).StatusCode);

        // コードを通すと、本物のセッションになる(登録時のステップは使用済みなので、次のステップのコード)
        var done = await PostAsync(e.Http, "/api/auth/login/totp", new { code = CodeAt(e.Secret, 1) }, pending);
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        var session = CookieOf(done)!;
        Assert.NotEqual(pending, session);
        Assert.Equal("done", (await JsonOf(done)).GetProperty("step").GetString());
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(e.Http, "/api/admin/users", session)).StatusCode);

        // Pending は、使った後は使えない
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(e.Http, "/api/auth/login/totp", new { code = CodeAt(e.Secret, 1) }, pending)).StatusCode);
    }

    [Fact]
    public async Task 間違ったコードは401_同じステップのコードの再利用は拒む_時計のずれは許す()
    {
        var e = await EnrollAsync();

        var (p1, _) = await PasswordStepAsync(e.Http);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(e.Http, "/api/auth/login/totp", new { code = "000000" }, p1)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(e.Http, "/api/auth/login/totp", new { code = "abc" }, p1)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(e.Http, "/api/auth/login/totp", new { }, p1)).StatusCode);
        // 前後 1 ステップより離れたコードは通らない
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(e.Http, "/api/auth/login/totp", new { code = CodeAt(e.Secret, 5) }, p1)).StatusCode);

        // 1 ステップ先(時計が進んでいる端末)は通る
        var used = CodeAt(e.Secret, 1);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(e.Http, "/api/auth/login/totp", new { code = used }, p1)).StatusCode);

        // 同じコード(同じステップ)は、合っていても 2 度は通らない
        var (p2, _) = await PasswordStepAsync(e.Http);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(e.Http, "/api/auth/login/totp", new { code = used }, p2)).StatusCode);
        // それより古いステップも通らない(登録時のステップと同じ)
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(e.Http, "/api/auth/login/totp", new { code = CodeAt(e.Secret) }, p2)).StatusCode);
    }

    [Fact]
    public async Task 復旧コードで入れ_使ったコードは使えず_残りの数が減る()
    {
        var e = await EnrollAsync();
        var first = e.RecoveryCodes[0];

        var (p1, _) = await PasswordStepAsync(e.Http);
        // 小文字・区切りなしでも通る
        var ok = await PostAsync(e.Http, "/api/auth/login/recovery", new { code = first.Replace("-", "", StringComparison.Ordinal).ToLowerInvariant() }, p1);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(9, (await JsonOf(ok)).GetProperty("recoveryCodesLeft").GetInt32());

        var (p2, _) = await PasswordStepAsync(e.Http);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(e.Http, "/api/auth/login/recovery", new { code = first }, p2)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(e.Http, "/api/auth/login/recovery", new { code = "AAAAA-AAAAA" }, p2)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(e.Http, "/api/auth/login/recovery", new { code = e.RecoveryCodes[1] }, p2)).StatusCode);
    }

    [Fact]
    public async Task 復旧コードを使い切ると_コードでは入れなくなる()
    {
        var e = await EnrollAsync(new AdminAuthOptions { SetupToken = Token, SecureCookie = false, LoginAttemptsPerMinutePerIp = 1000, LoginAttemptsPerMinutePerLoginId = 1000 });
        foreach (var code in e.RecoveryCodes)
        {
            var (pending, _) = await PasswordStepAsync(e.Http);
            Assert.Equal(HttpStatusCode.OK, (await PostAsync(e.Http, "/api/auth/login/recovery", new { code }, pending)).StatusCode);
        }

        var (last, _) = await PasswordStepAsync(e.Http);
        foreach (var code in e.RecoveryCodes)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(e.Http, "/api/auth/login/recovery", new { code }, last)).StatusCode);
        }
    }

    [Fact]
    public async Task コードを続けて間違えるとロックされ_正しいコードでも入れない()
    {
        var e = await EnrollAsync(new AdminAuthOptions { SetupToken = Token, SecureCookie = false, LockoutThreshold = 3, LoginAttemptsPerMinutePerIp = 1000, LoginAttemptsPerMinutePerLoginId = 1000 });
        var (pending, _) = await PasswordStepAsync(e.Http);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(e.Http, "/api/auth/login/totp", new { code = "000000" }, pending)).StatusCode);
        }

        // ロックされた Pending は捨てられ、正しいコードでも通らない。パスワードからやり直しても、ロック中は入れない
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(e.Http, "/api/auth/login/totp", new { code = CodeAt(e.Secret, 1) }, pending)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(e.Http, "/api/auth/login", new { loginId = "admin", password = AdminPassword })).StatusCode);
    }

    [Fact]
    public async Task Pendingは期限が切れると使えない()
    {
        var e = await EnrollAsync(new AdminAuthOptions { SetupToken = Token, SecureCookie = false, PendingLifetime = TimeSpan.FromMilliseconds(1) });
        var (pending, _) = await PasswordStepAsync(e.Http);
        await Task.Delay(100);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(e.Http, "/api/auth/login/totp", new { code = CodeAt(e.Secret, 1) }, pending)).StatusCode);
    }

    [Fact]
    public async Task ふつうのセッションや偽のCookieでは_コードの確認の入口を通れない()
    {
        var e = await EnrollAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(e.Http, "/api/auth/login/totp", new { code = CodeAt(e.Secret, 1) }, e.Session)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(e.Http, "/api/auth/login/totp", new { code = CodeAt(e.Secret, 1) }, AdminEndpoints.CookieName + "=forged")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(e.Http, "/api/auth/login/recovery", new { code = e.RecoveryCodes[0] })).StatusCode);
    }

    [Fact]
    public async Task 自分で無効にするには_パスワードが要り_無効にすると他のセッションは消える()
    {
        var e = await EnrollAsync();
        var other = CookieOf(await PostAsync(e.Http, "/api/auth/login/totp", new { code = CodeAt(e.Secret, 1) }, (await PasswordStepAsync(e.Http)).Pending))!;

        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(e.Http, "/api/auth/totp/disable", new { password = "wrong password value" }, e.Session)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(e.Http, "/api/auth/totp/disable", new { password = AdminPassword }, e.Session)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await GetAsync(e.Http, "/api/auth/me", e.Session)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(e.Http, "/api/auth/me", other)).StatusCode);
        Assert.Equal("done", (await JsonOf(await PostAsync(e.Http, "/api/auth/login", new { loginId = "admin", password = AdminPassword }))).GetProperty("step").GetString());
    }

    [Fact]
    public async Task 管理者は_ほかの管理者の2要素を解除でき_その利用者のセッションは消える()
    {
        var e = await EnrollAsync();
        // 2 人目(Administrator)を作り、TOTP を登録させる
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(e.Http, "/api/admin/users", new { loginId = "second", password = "another long password", role = "Administrator" }, e.Session)).StatusCode);
        var second = await LoginAsync(e.Http, "second", "another long password");
        var secret = (await JsonOf(await PostAsync(e.Http, "/api/auth/totp/begin", new { password = "another long password" }, second))).GetProperty("secret").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(e.Http, "/api/auth/totp/complete", new { code = CodeAt(secret) }, second)).StatusCode);

        var users = await JsonOf(await GetAsync(e.Http, "/api/admin/users", e.Session));
        var id = users.EnumerateArray().Single(u => u.GetProperty("loginId").GetString() == "second").GetProperty("id").GetGuid();
        Assert.True(users.EnumerateArray().Single(u => u.GetProperty("loginId").GetString() == "second").GetProperty("totpEnabled").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(e.Http, $"/api/admin/users/{id}/totp/reset", new { }, e.Session)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(e.Http, $"/api/admin/users/{Guid.NewGuid()}/totp/reset", new { }, e.Session)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(e.Http, "/api/auth/me", second)).StatusCode);
        var again = await PostAsync(e.Http, "/api/auth/login", new { loginId = "second", password = "another long password" });
        Assert.Equal("done", (await JsonOf(again)).GetProperty("step").GetString());

        // Viewer は解除できない
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(e.Http, "/api/admin/users", new { loginId = "viewer1", password = "another long password", role = "Viewer" }, e.Session)).StatusCode);
        var viewer = await LoginAsync(e.Http, "viewer1", "another long password");
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(e.Http, $"/api/admin/users/{id}/totp/reset", new { }, viewer)).StatusCode);
    }

    [Fact]
    public async Task 監査ログに_秘密鍵_コード_復旧コードは残らない()
    {
        var e = await EnrollAsync();
        var code = CodeAt(e.Secret, 1);
        var (pending, _) = await PasswordStepAsync(e.Http);
        await PostAsync(e.Http, "/api/auth/login/totp", new { code = "123456" }, pending);
        await PostAsync(e.Http, "/api/auth/login/totp", new { code }, pending);
        var (p2, _) = await PasswordStepAsync(e.Http);
        await PostAsync(e.Http, "/api/auth/login/recovery", new { code = e.RecoveryCodes[0] }, p2);

        var text = await (await GetAsync(e.Http, "/api/admin/audit-logs?limit=500", e.Session)).Content.ReadAsStringAsync();
        var actions = JsonDocument.Parse(text).RootElement.EnumerateArray().Select(a => a.GetProperty("action").GetString()).ToList();
        foreach (var action in new[] { "totp.begin", "totp.enable", "login.password", "login.totp", "login.recovery" })
        {
            Assert.Contains(action, actions);
        }

        var secrets = new List<string> { e.Secret, code, "123456", pending.Split('=')[1] };
        secrets.AddRange(e.RecoveryCodes);
        secrets.AddRange(e.RecoveryCodes.Select(c => c.Replace("-", "", StringComparison.Ordinal)));
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        }
    }
}
