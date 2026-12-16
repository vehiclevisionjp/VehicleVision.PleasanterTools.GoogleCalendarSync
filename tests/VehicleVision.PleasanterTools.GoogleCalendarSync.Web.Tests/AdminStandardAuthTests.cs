using System.Net;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Tests;

/// <summary>管理者認証の Core 標準への揃え（Issue #77）。招待・2 要素の方針・ログイン途中の登録・Reenroll。実際の Kestrel と SQLite で、HTTP から確かめる。</summary>
public sealed class AdminStandardAuthTests : AdminTestBase
{
    private static AdminAuthOptions Options(TwoFactorPolicy policy = TwoFactorPolicy.Optional, TimeSpan? invitation = null) => new()
    {
        SetupToken = Token,
        SecureCookie = false,
        TwoFactor = policy,
        InvitationLifetime = invitation ?? TimeSpan.FromHours(48),
        LoginAttemptsPerMinutePerIp = 1000,
        LoginAttemptsPerMinutePerLoginId = 1000,
    };

    private static string CodeAt(string secret, int stepOffset = 0) =>
        TotpTests.CodeAt(secret, DateTimeOffset.UtcNow.AddSeconds(30 * stepOffset));

    private static async Task<string> InviteAsync(HttpClient http, string admin, string loginId, string role = "Viewer")
    {
        var response = await PostAsync(http, "/api/admin/users", new { loginId, role }, admin);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonOf(response)).GetProperty("invitation").GetProperty("token").GetString()!;
    }

    [Fact]
    public async Task 招待は_受け取るまでパスワードで入れず_受け取ると1回だけ使える()
    {
        var (_, http) = await StartAsync(Options());
        var admin = await SetupAndLoginAsync(http);
        var token = await InviteAsync(http, admin, "newbie");

        // 招待中の印が付く
        var listed = await JsonOf(await GetAsync(http, "/api/admin/users", admin));
        Assert.True(listed.EnumerateArray().Single(u => u.GetProperty("loginId").GetString() == "newbie").GetProperty("invitationPending").GetBoolean());

        // パスワードの方針に合わなければ、招待は使い切らない
        var weak = await PostAsync(http, "/api/auth/invitations/accept", new { token, password = "short" });
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);

        var accepted = await PostAsync(http, "/api/auth/invitations/accept", new { token, password = "a fresh long password" });
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Equal("done", (await JsonOf(accepted)).GetProperty("step").GetString());
        var session = CookieOf(accepted)!;
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(http, "/api/auth/me", session)).StatusCode);

        // 2 度目は、無い・期限切れ・使用済みと同じ応答
        var again = await PostAsync(http, "/api/auth/invitations/accept", new { token, password = "another fresh password" });
        var unknown = await PostAsync(http, "/api/auth/invitations/accept", new { token = "A".PadRight(43, 'b'), password = "another fresh password" });
        Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal(await unknown.Content.ReadAsStringAsync(), await again.Content.ReadAsStringAsync());
        Assert.False((await JsonOf(await GetAsync(http, "/api/admin/users", admin))).EnumerateArray().Single(u => u.GetProperty("loginId").GetString() == "newbie").GetProperty("invitationPending").GetBoolean());
    }

    [Fact]
    public async Task 招待を出し直すと_前の招待は死ぬ_期限が切れた招待も使えない_止めた人宛ての招待は取り消される()
    {
        var (_, http) = await StartAsync(Options());
        var admin = await SetupAndLoginAsync(http);
        var first = await InviteAsync(http, admin, "newbie");
        var id = (await JsonOf(await GetAsync(http, "/api/admin/users", admin))).EnumerateArray().Single(u => u.GetProperty("loginId").GetString() == "newbie").GetProperty("id").GetGuid();

        var reissued = await PostAsync(http, $"/api/admin/users/{id}/invitation", new { }, admin);
        Assert.Equal(HttpStatusCode.OK, reissued.StatusCode);
        var second = (await JsonOf(reissued)).GetProperty("invitation").GetProperty("token").GetString()!;
        Assert.NotEqual(first, second);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(http, "/api/auth/invitations/accept", new { token = first, password = "a fresh long password" })).StatusCode);

        // 止めると、未使用の招待は取り消される
        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(http, $"/api/admin/users/{id}/disabled", new { disabled = true }, admin)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(http, "/api/auth/invitations/accept", new { token = second, password = "a fresh long password" })).StatusCode);

        // 受け取り済みの人には、出し直せない
        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(http, $"/api/admin/users/{id}/disabled", new { disabled = false }, admin)).StatusCode);
        var third = await InviteAsync(http, admin, "other");
        await PostAsync(http, "/api/auth/invitations/accept", new { token = third, password = "a fresh long password" });
        var otherId = (await JsonOf(await GetAsync(http, "/api/admin/users", admin))).EnumerateArray().Single(u => u.GetProperty("loginId").GetString() == "other").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(http, $"/api/admin/users/{otherId}/invitation", new { }, admin)).StatusCode);
    }

    [Fact]
    public async Task 期限が切れた招待は使えない()
    {
        var (_, http) = await StartAsync(Options(invitation: TimeSpan.FromMilliseconds(1)));
        var admin = await SetupAndLoginAsync(http);
        var token = await InviteAsync(http, admin, "newbie");
        await Task.Delay(100);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(http, "/api/auth/invitations/accept", new { token, password = "a fresh long password" })).StatusCode);
    }

    [Fact]
    public async Task 招待の受け取りは_管理者の権限を要らず_追加は管理者だけ()
    {
        var (_, http) = await StartAsync(Options());
        var admin = await SetupAndLoginAsync(http);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(http, "/api/admin/users", new { loginId = "x", role = "Viewer" })).StatusCode);
        var viewer = await CreateUserAsync(http, admin, "viewer1", "a fresh long password", "Viewer");
        Assert.Equal("viewer1", viewer.GetProperty("loginId").GetString());
        var cookie = await LoginAsync(http, "viewer1", "a fresh long password");
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(http, "/api/admin/users", new { loginId = "x", role = "Viewer" }, cookie)).StatusCode);
    }

    [Fact]
    public async Task 方針が必須なら_未登録の人はログイン直後に登録へ進み_登録するまで何もできない()
    {
        var (_, http) = await StartAsync(Options(TwoFactorPolicy.Required));
        await PostAsync(http, "/api/auth/setup", new { setupToken = Token, loginId = "admin", password = AdminPassword });
        Assert.Equal("Required", (await JsonOf(await GetAsync(http, "/api/auth/status", null))).GetProperty("twoFactor").GetString());

        var login = await PostAsync(http, "/api/auth/login", new { loginId = "admin", password = AdminPassword });
        Assert.Equal("enroll", (await JsonOf(login)).GetProperty("step").GetString());
        var pending = CookieOf(login)!;
        foreach (var path in new[] { "/api/auth/me", "/api/admin/users", "/api/admin/configs" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(http, path, pending)).StatusCode);
        }

        // Pending の cookie が無い・偽なら、登録の口は使えない
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(http, "/api/auth/enroll/begin", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(http, "/api/auth/enroll/begin", new { }, AdminEndpoints.CookieName + "=forged")).StatusCode);

        var begin = await PostAsync(http, "/api/auth/enroll/begin", new { }, pending);
        Assert.Equal(HttpStatusCode.OK, begin.StatusCode);
        var secret = (await JsonOf(begin)).GetProperty("secret").GetString()!;

        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, "/api/auth/enroll/complete", new { code = "000000" }, pending)).StatusCode);
        var done = await PostAsync(http, "/api/auth/enroll/complete", new { code = CodeAt(secret) }, pending);
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        var body = await JsonOf(done);
        Assert.Equal(10, body.GetProperty("recoveryCodes").GetArrayLength());
        var session = CookieOf(done)!;
        Assert.NotEqual(pending, session);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(http, "/api/admin/users", session)).StatusCode);

        // Pending は使い切り
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(http, "/api/auth/enroll/complete", new { code = CodeAt(secret, 1) }, pending)).StatusCode);

        // 登録後は、方針が必須でも 2 要素を省かない。解除もできない
        var again = await PostAsync(http, "/api/auth/login", new { loginId = "admin", password = AdminPassword });
        Assert.Equal("totp", (await JsonOf(again)).GetProperty("step").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, "/api/auth/totp/disable", new { password = AdminPassword }, session)).StatusCode);
    }

    [Fact]
    public async Task 登録済みの人は_ログイン途中の登録の口を使えない()
    {
        var (_, http) = await StartAsync(Options());
        var session = await SetupAndLoginAsync(http);
        var (secret, cookies) = await BeginTotpAsync(http, session);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(http, "/api/auth/totp/complete", new { code = CodeAt(secret) }, cookies)).StatusCode);

        var login = await PostAsync(http, "/api/auth/login", new { loginId = "admin", password = AdminPassword });
        Assert.Equal("totp", (await JsonOf(login)).GetProperty("step").GetString());
        var pending = CookieOf(login)!;
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(http, "/api/auth/enroll/begin", new { }, pending)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(http, "/api/auth/enroll/complete", new { code = CodeAt(secret, 1) }, pending)).StatusCode);
        // 元の TOTP のログインは、続けて使える
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(http, "/api/auth/login/totp", new { code = CodeAt(secret, 1) }, pending)).StatusCode);
    }

    [Fact]
    public async Task 方針が任意なら_ログイン途中の登録はできず_パスワードだけで入れる()
    {
        var (_, http) = await StartAsync(Options());
        await PostAsync(http, "/api/auth/setup", new { setupToken = Token, loginId = "admin", password = AdminPassword });
        var login = await PostAsync(http, "/api/auth/login", new { loginId = "admin", password = AdminPassword });
        Assert.Equal("done", (await JsonOf(login)).GetProperty("step").GetString());
        // Session では、ログイン途中の登録の口は使えない（段階が違う）
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(http, "/api/auth/enroll/begin", new { }, CookieOf(login))).StatusCode);
    }

    [Fact]
    public async Task 方針が無効なら_新しい登録は受け付けない_登録済みの人の2要素は残る()
    {
        var (_, http) = await StartAsync(Options(TwoFactorPolicy.Disabled));
        var session = await SetupAndLoginAsync(http);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, "/api/auth/totp/begin", new { password = AdminPassword }, session)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, "/api/auth/totp/complete", new { code = "123456" }, session)).StatusCode);
    }

    [Fact]
    public async Task 登録の完了には同じ人のReenrollが要り_Reenrollはセッションとして使えない()
    {
        var (_, http) = await StartAsync(Options());
        var session = await SetupAndLoginAsync(http);
        var other = await CreateUserAsync(http, session, "second", "a fresh long password", "Administrator");
        Assert.Equal("second", other.GetProperty("loginId").GetString());
        var second = await LoginAsync(http, "second", "a fresh long password");

        var (_, firstCookies) = await BeginTotpAsync(http, session);
        var reenroll = firstCookies.Split("; ")[1];
        var (secondSecret, _) = await BeginTotpAsync(http, second, "a fresh long password");

        // 別の人の Reenroll では、完了できない
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, "/api/auth/totp/complete", new { code = CodeAt(secondSecret) }, $"{second}; {reenroll}")).StatusCode);
        // Reenroll を Session の cookie 名へ付け替えても、通らない
        var swapped = AdminEndpoints.CookieName + "=" + reenroll.Split('=')[1];
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(http, "/api/auth/me", swapped)).StatusCode);
        // ログアウトで、Reenroll も失効する
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(http, "/api/auth/logout", new { }, firstCookies)).StatusCode);
        var relogin = await LoginAsync(http, "admin", AdminPassword);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, "/api/auth/totp/complete", new { code = CodeAt(secondSecret) }, $"{relogin}; {reenroll}")).StatusCode);
    }

    [Fact]
    public async Task 登録し直しのパスワードの再確認を続けて間違えると_締め出される()
    {
        var (_, http) = await StartAsync(new AdminAuthOptions { SetupToken = Token, SecureCookie = false, LockoutThreshold = 3, LoginAttemptsPerMinutePerIp = 1000, LoginAttemptsPerMinutePerLoginId = 1000 });
        var session = await SetupAndLoginAsync(http);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(http, "/api/auth/totp/begin", new { password = "wrong password value" }, session)).StatusCode);
        }

        // 正しいパスワードでも 423
        Assert.Equal(HttpStatusCode.Locked, (await PostAsync(http, "/api/auth/totp/begin", new { password = AdminPassword }, session)).StatusCode);
    }

    [Fact]
    public async Task 知らない2要素の方針は_起動時に止める()
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(extraArgs: ["--Admin:TwoFactor=Sometimes"]));
        Assert.Contains("Admin:TwoFactor", exception.Message, StringComparison.Ordinal);

        var (_, http) = await StartAsync(extraArgs: ["--Admin:TwoFactor=required"]);
        Assert.Equal("Required", (await JsonOf(await GetAsync(http, "/api/auth/status", null))).GetProperty("twoFactor").GetString());
    }

    [Fact]
    public async Task 役割を変えると_その人の全セッションが失効する()
    {
        var (_, http) = await StartAsync(Options());
        var admin = await SetupAndLoginAsync(http);
        var user = await CreateUserAsync(http, admin, "second", "a fresh long password", "Administrator");
        var cookie = await LoginAsync(http, "second", "a fresh long password");
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(http, "/api/auth/me", cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(http, $"/api/admin/users/{user.GetProperty("id").GetGuid()}/role", new { role = "Viewer" }, admin)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(http, "/api/auth/me", cookie)).StatusCode);
    }
}
