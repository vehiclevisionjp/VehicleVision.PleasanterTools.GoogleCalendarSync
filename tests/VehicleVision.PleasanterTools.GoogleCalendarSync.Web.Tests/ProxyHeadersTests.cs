using System.Net;
using System.Net.Http.Json;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Tests;

/// <summary>
/// リバースプロキシ越しの接続元 IP（Issue #63）。試験のクライアントは 127.0.0.1 から接続するので、
/// それを「信頼するプロキシ」にした場合と、しない場合を比べる。
/// </summary>
public sealed class ProxyHeadersTests : AdminTestBase
{
    private static async Task<HttpResponseMessage> LoginWithForwardedAsync(HttpClient http, string? forwardedFor, string password = "wrong password value", string loginId = "admin")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login") { Content = JsonContent.Create(new { loginId, password }) };
        if (forwardedFor is not null)
        {
            request.Headers.Add("X-Forwarded-For", forwardedFor);
        }

        return await Send(http, request, null);
    }

    private static async Task<List<string?>> AuditIpsAsync(HttpClient http, string session)
    {
        var json = await JsonOf(await GetAsync(http, "/api/admin/audit-logs?limit=500", session));
        return [.. json.EnumerateArray().Select(e => e.GetProperty("ipAddress").GetString())];
    }

    private static AdminAuthOptions Limited(int perIp) => new()
    {
        SetupToken = Token,
        SecureCookie = false,
        LoginAttemptsPerMinutePerIp = perIp,
        LoginAttemptsPerMinutePerLoginId = 1000,
    };

    [Fact]
    public async Task 信頼するプロキシの転送ヘッダーは_監査ログの接続元になる()
    {
        var (_, http) = await StartAsync(extraArgs: ["--Proxy:KnownProxies=127.0.0.1"]);
        var session = await SetupAndLoginAsync(http);

        await LoginWithForwardedAsync(http, "203.0.113.7");

        var ips = await AuditIpsAsync(http, session);
        Assert.Contains("203.0.113.7", ips);
    }

    [Fact]
    public async Task 信頼するネットワークの指定でも_読む()
    {
        var (_, http) = await StartAsync(extraArgs: ["--Proxy:KnownNetworks=127.0.0.0/8"]);
        var session = await SetupAndLoginAsync(http);

        await LoginWithForwardedAsync(http, "203.0.113.8");

        Assert.Contains("203.0.113.8", await AuditIpsAsync(http, session));
    }

    [Fact]
    public async Task 信頼設定が無ければ_転送ヘッダーは無視され_接続してきた相手のIPのまま()
    {
        var (_, http) = await StartAsync();
        var session = await SetupAndLoginAsync(http);

        await LoginWithForwardedAsync(http, "203.0.113.7");

        var ips = await AuditIpsAsync(http, session);
        Assert.DoesNotContain("203.0.113.7", ips);
        Assert.Contains("127.0.0.1", ips);
    }

    [Fact]
    public async Task 信頼していない相手からの転送ヘッダーは無視される()
    {
        // 信頼するのは別のプロキシ。接続してくる 127.0.0.1 は信頼されない
        var (_, http) = await StartAsync(extraArgs: ["--Proxy:KnownProxies=192.0.2.1"]);
        var session = await SetupAndLoginAsync(http);

        await LoginWithForwardedAsync(http, "203.0.113.7");

        var ips = await AuditIpsAsync(http, session);
        Assert.DoesNotContain("203.0.113.7", ips);
        Assert.Contains("127.0.0.1", ips);
    }

    [Fact]
    public async Task 偽装した転送ヘッダーでは_試行の制限を回避できない()
    {
        // 信頼しない相手: ヘッダーを毎回変えても、同じ接続元として数えられ、制限に達する
        var (_, http) = await StartAsync(Limited(3));
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 6; i++)
        {
            statuses.Add((await LoginWithForwardedAsync(http, $"198.51.100.{i + 1}")).StatusCode);
        }

        Assert.Contains(HttpStatusCode.TooManyRequests, statuses);
    }

    [Fact]
    public async Task 信頼するプロキシの内側では_試行の制限が転送元のIPごとになる()
    {
        var (_, http) = await StartAsync(Limited(3), extraArgs: ["--Proxy:KnownProxies=127.0.0.1"]);

        // 1 つの転送元は、制限に達する
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await LoginWithForwardedAsync(http, "198.51.100.1")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await LoginWithForwardedAsync(http, "198.51.100.1")).StatusCode);
        // 別の転送元は、巻き込まれない
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginWithForwardedAsync(http, "198.51.100.2")).StatusCode);
    }

    [Fact]
    public async Task 多段のヘッダーは_既定では信頼するプロキシが付けた最後の1段だけを読む()
    {
        var (_, http) = await StartAsync(extraArgs: ["--Proxy:KnownProxies=127.0.0.1"]);
        var session = await SetupAndLoginAsync(http);

        // 利用者が偽装して付けた 1.2.3.4 の後ろに、プロキシが実際の接続元を足した形
        await LoginWithForwardedAsync(http, "1.2.3.4, 203.0.113.9");

        var ips = await AuditIpsAsync(http, session);
        Assert.Contains("203.0.113.9", ips);
        Assert.DoesNotContain("1.2.3.4", ips);
    }

    [Theory]
    [InlineData("--Proxy:KnownProxies=not-an-ip-SENTINEL", "Proxy:KnownProxies")]
    [InlineData("--Proxy:KnownNetworks=10.0.0.0/99-SENTINEL", "Proxy:KnownNetworks")]
    [InlineData("--Proxy:KnownProxies=127.0.0.1;--Proxy:ForwardLimit=0", "Proxy:ForwardLimit")]
    public async Task 設定の誤りは_値を出さずに起動を止める(string args, string expectedName)
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(extraArgs: args.Split(';')));
        Assert.Contains(expectedName, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("SENTINEL", ex.Message, StringComparison.Ordinal);
    }
}
