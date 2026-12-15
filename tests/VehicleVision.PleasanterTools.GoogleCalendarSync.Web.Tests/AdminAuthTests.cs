using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using VehicleVision.PleasanterTools.Core.Security;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Tests;

/// <summary>管理者の認証・役割・監査ログ（Issue #49）。実際の Kestrel と SQLite の実物で、HTTP から確かめる。</summary>
public sealed class AdminAuthTests : AdminTestBase
{
    [Fact]
    public async Task 最初の管理者は_合言葉を示した者が_管理者がいない間だけ作れる()
    {
        var (_, http) = await StartAsync();
        Assert.True((await JsonOf(await GetAsync(http, "/api/auth/status", null))).GetProperty("needsSetup").GetBoolean());

        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(http, "/api/auth/setup", new { setupToken = "wrong", loginId = "admin", password = AdminPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(http, "/api/auth/setup", new { loginId = "admin", password = AdminPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, "/api/auth/setup", new { setupToken = Token, loginId = "admin", password = "short" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(http, "/api/auth/setup", new { setupToken = Token, loginId = "admin", password = AdminPassword })).StatusCode);

        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(http, "/api/auth/setup", new { setupToken = Token, loginId = "other", password = AdminPassword })).StatusCode);
        Assert.False((await JsonOf(await GetAsync(http, "/api/auth/status", null))).GetProperty("needsSetup").GetBoolean());
    }

    [Fact]
    public async Task 合言葉が未設定なら_最初の管理者は作れない()
    {
        var (_, http) = await StartAsync(token: null);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(http, "/api/auth/setup", new { setupToken = "", loginId = "admin", password = AdminPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(http, "/api/auth/setup", new { loginId = "admin", password = AdminPassword })).StatusCode);
    }

    [Fact]
    public async Task ログインするとCookieが付き_属性は_HttpOnlyとSameSiteStrictとSecure()
    {
        var (_, http) = await StartAsync(secureCookie: true);
        await PostAsync(http, "/api/auth/setup", new { setupToken = Token, loginId = "admin", password = AdminPassword });
        var response = await PostAsync(http, "/api/auth/login", new { loginId = "admin", password = AdminPassword });
        var setCookie = response.Headers.GetValues("Set-Cookie").Single(v => v.StartsWith(AdminEndpoints.CookieName, StringComparison.Ordinal));
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", setCookie, StringComparison.OrdinalIgnoreCase);
        // 本文に、パスワードのハッシュなどを含めない
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("pbkdf2", body, StringComparison.Ordinal);
        Assert.DoesNotContain(AdminPassword, body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 未ログインは401_ログインすれば自分を引ける_ログアウトで使えなくなる()
    {
        var (_, http) = await StartAsync();
        var cookie = await SetupAndLoginAsync(http);

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(http, "/api/auth/me", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(http, "/api/auth/me", AdminEndpoints.CookieName + "=forged")).StatusCode);
        var me = await GetAsync(http, "/api/auth/me", cookie);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal("admin", (await JsonOf(me)).GetProperty("loginId").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(http, "/api/auth/logout", new { }, cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(http, "/api/auth/me", cookie)).StatusCode);
    }

    [Fact]
    public async Task 失敗の応答は_利用者の有無によらず同じ()
    {
        var (_, http) = await StartAsync();
        await SetupAndLoginAsync(http);

        var wrongPassword = await PostAsync(http, "/api/auth/login", new { loginId = "admin", password = "wrong password value" });
        var unknownUser = await PostAsync(http, "/api/auth/login", new { loginId = "nobody", password = "wrong password value" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownUser.StatusCode);
        Assert.Equal(await wrongPassword.Content.ReadAsStringAsync(), await unknownUser.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task 続けて間違えるとロックされ_正しいパスワードでも入れない()
    {
        var (_, http) = await StartAsync(new AdminAuthOptions { SetupToken = Token, SecureCookie = false, LockoutThreshold = 3, LoginAttemptsPerMinutePerIp = 1000, LoginAttemptsPerMinutePerLoginId = 1000 });
        var cookie = await SetupAndLoginAsync(http);
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(http, "/api/auth/logout", new { }, cookie)).StatusCode);

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(http, "/api/auth/login", new { loginId = "admin", password = "wrong password value" })).StatusCode);
        }

        // 上限に達した失敗は 401（理由を区別しない）。その次の試行から、正しいパスワードでも 423
        var locked = await PostAsync(http, "/api/auth/login", new { loginId = "admin", password = AdminPassword });
        Assert.Equal(HttpStatusCode.Locked, locked.StatusCode);
        Assert.Null(CookieOf(locked));
    }

    [Fact]
    public async Task 試行が多すぎると429()
    {
        var (_, http) = await StartAsync(new AdminAuthOptions { SetupToken = Token, SecureCookie = false, LoginAttemptsPerMinutePerIp = 3, LockoutThreshold = 1000 });
        await PostAsync(http, "/api/auth/setup", new { setupToken = Token, loginId = "admin", password = AdminPassword });

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 6; i++)
        {
            statuses.Add((await PostAsync(http, "/api/auth/login", new { loginId = "admin", password = "wrong password value" })).StatusCode);
        }

        Assert.Contains(HttpStatusCode.TooManyRequests, statuses);
        Assert.Equal(HttpStatusCode.Unauthorized, statuses[0]);
    }

    [Fact]
    public async Task 閲覧者は管理操作ができず_管理者は利用者を作れる()
    {
        var (_, http) = await StartAsync();
        var admin = await SetupAndLoginAsync(http);

        // 追加は招待（パスワードは受け取らない）。受け取るまで、パスワードでは入れない
        var created = await PostAsync(http, "/api/admin/users", new { loginId = "viewer1", password = "ignored password value", role = "Viewer" }, admin);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(http, "/api/auth/login", new { loginId = "viewer1", password = "ignored password value" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, "/api/admin/users", new { loginId = "x1", role = "Root" }, admin)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, "/api/admin/users", new { loginId = "viewer1", role = "Viewer" }, admin)).StatusCode);

        var token = (await JsonOf(created)).GetProperty("invitation").GetProperty("token").GetString();
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(http, "/api/auth/invitations/accept", new { token, password = "another long password" })).StatusCode);
        var viewer = await LoginAsync(http, "viewer1", "another long password");
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(http, "/api/auth/me", viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(http, "/api/admin/users", viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(http, "/api/admin/audit-logs", viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(http, "/api/admin/users", new { loginId = "viewer2", role = "Viewer" }, viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(http, "/api/admin/users", admin)).StatusCode);

        // 権限不足は、監査ログに残る
        var audit = await JsonOf(await GetAsync(http, "/api/admin/audit-logs?action=authorization", admin));
        Assert.True(audit.GetArrayLength() >= 3);
    }

    [Fact]
    public async Task 最後の管理者は_役割を変えられず_無効にできない()
    {
        var (_, http) = await StartAsync();
        var admin = await SetupAndLoginAsync(http);
        var me = await JsonOf(await GetAsync(http, "/api/auth/me", admin));
        var id = me.GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.Conflict, (await PutAsync(http, $"/api/admin/users/{id}/role", new { role = "Viewer" }, admin)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PutAsync(http, $"/api/admin/users/{id}/disabled", new { disabled = true }, admin)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PutAsync(http, $"/api/admin/users/{Guid.NewGuid()}/disabled", new { disabled = true }, admin)).StatusCode);
    }

    [Fact]
    public async Task 無効にした利用者は_すぐに使えなくなり_ログインもできない()
    {
        var (_, http) = await StartAsync();
        var admin = await SetupAndLoginAsync(http);
        var created = await CreateUserAsync(http, admin, "viewer1", "another long password", "Viewer");
        var viewer = await LoginAsync(http, "viewer1", "another long password");

        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(http, $"/api/admin/users/{created.GetProperty("id").GetGuid()}/disabled", new { disabled = true }, admin)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(http, "/api/auth/me", viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(http, "/api/auth/login", new { loginId = "viewer1", password = "another long password" })).StatusCode);
    }

    [Fact]
    public async Task パスワードを変えると_ほかのセッションは無効になり_新しいパスワードで入れる()
    {
        var (_, http) = await StartAsync();
        var first = await SetupAndLoginAsync(http);
        var second = await LoginAsync(http, "admin", AdminPassword);
        const string next = "a brand new password 123";

        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, "/api/auth/password", new { currentPassword = "wrong", newPassword = next }, first)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, "/api/auth/password", new { currentPassword = AdminPassword, newPassword = "short" }, first)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(http, "/api/auth/password", new { currentPassword = AdminPassword, newPassword = next }, first)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await GetAsync(http, "/api/auth/me", first)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(http, "/api/auth/me", second)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(http, "/api/auth/login", new { loginId = "admin", password = AdminPassword })).StatusCode);
        await LoginAsync(http, "admin", next);
    }

    [Fact]
    public async Task 監査ログに_パスワードや合言葉やセッションIDは残らない()
    {
        var (_, http) = await StartAsync();
        const string typed = "typed-wrong-password-XYZ";
        var admin = await SetupAndLoginAsync(http);
        await PostAsync(http, "/api/auth/login", new { loginId = "admin", password = typed });
        await PostAsync(http, "/api/auth/login", new { loginId = typed, password = typed });
        await PostAsync(http, "/api/auth/setup", new { setupToken = "wrong-token-ABC", loginId = "x", password = typed });
        var invited = await JsonOf(await PostAsync(http, "/api/admin/users", new { loginId = "viewer1", role = "Viewer" }, admin));
        var inviteToken = invited.GetProperty("invitation").GetProperty("token").GetString()!;
        await PostAsync(http, "/api/auth/invitations/accept", new { token = inviteToken, password = "another long password" });

        var response = await GetAsync(http, "/api/admin/audit-logs?limit=500", admin);
        var text = await response.Content.ReadAsStringAsync();
        var entries = JsonDocument.Parse(text).RootElement;
        var actions = entries.EnumerateArray().Select(e => e.GetProperty("action").GetString()).ToList();
        Assert.Contains("setup", actions);
        Assert.Contains("login", actions);
        Assert.Contains("user.invite", actions);
        Assert.Contains("invitation.accept", actions);

        foreach (var secret in new[] { typed, AdminPassword, "another long password", inviteToken, Token, "wrong-token-ABC", admin.Split('=')[1], "pbkdf2" })
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        }

        // 失敗だけに絞れる
        var failed = await JsonOf(await GetAsync(http, "/api/admin/audit-logs?failedOnly=true", admin));
        Assert.All(failed.EnumerateArray(), e => Assert.False(e.GetProperty("succeeded").GetBoolean()));
        Assert.True(failed.GetArrayLength() >= 2);
    }

    [Fact]
    public void パスワードのハッシュは_毎回違い_照合でき_壊れた値や過大な反復回数は拒む()
    {
        var hasher = new PasswordHasher(1000);
        var a = hasher.Hash("password-123456");
        var b = hasher.Hash("password-123456");
        Assert.NotEqual(a, b);
        Assert.DoesNotContain("password-123456", a, StringComparison.Ordinal);
        Assert.True(hasher.Verify("password-123456", a));
        Assert.False(hasher.Verify("password-1234567", a));
        Assert.False(hasher.Verify("x", ""));
        Assert.False(hasher.Verify("x", "v1$abc$AAAA$AAAA"));
        Assert.False(hasher.Verify("x", "v1$999999999$AAAA$AAAA"));
        Assert.False(hasher.Verify("x", "v1$1000$!!$!!"));
        Assert.False(hasher.Verify("x", "pbkdf2-sha256$1000$AAAA$AAAA"));
        Assert.False(hasher.Verify("x", "bcrypt$1000$AAAA$AAAA"));
    }

    [Fact]
    public void 既定の反復回数は_推奨値以上()
    {
        // PBKDF2-HMAC-SHA512 の OWASP の推奨値（210,000）以上
        Assert.True(PasswordHasher.DefaultIterations >= 210_000);
        Assert.Contains($"${PasswordHasher.DefaultIterations}$", new PasswordHasher().Hash("password-123456"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("short", "admin", false)]
    [InlineData("aaaaaaaaaaaaaaaa", "admin", false)]
    [InlineData("my-admin-password-1", "admin", false)]
    [InlineData("correct horse battery", "admin", true)]
    public void パスワードの方針(string password, string loginId, bool ok) =>
        Assert.Equal(ok, PasswordPolicy.Check(password, loginId) is null);

    [Fact]
    public void パスワードが長すぎれば拒む() =>
        Assert.NotNull(PasswordPolicy.Check(new string('a', 100) + new string('b', 100), "admin"));
}
