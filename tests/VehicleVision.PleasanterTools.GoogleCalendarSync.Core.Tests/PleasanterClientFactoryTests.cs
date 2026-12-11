using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using VehicleVision.PleasanterTools.DotNetClient;
using VehicleVision.PleasanterTools.DotNetClient.Models;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Tests;

/// <summary>
/// DotNetClient を、このテンプレートの組み方（<see cref="PleasanterClientFactory"/>）で使ったときの確認。
/// 分類・版の判定など DotNetClient 自身の挙動は、DotNetClient 側のテストが持つ。
/// </summary>
public sealed class PleasanterClientFactoryTests
{
    private const string SecretKey = "secret-key";

    // 版の問い合わせは接続先ごとにプロセスで共通に覚えるので、ここでは問い合わせない設定にする
    private static PleasanterOptions OptionsFor(string baseUrl) => new()
    {
        BaseUrl = baseUrl,
        ApiKey = SecretKey,
        DetectServerVersion = false,
    };

    [Fact]
    public async Task リダイレクトを辿らず_本文_API_キーを別の接続先へ再送しない()
    {
        using var target = new LoopbackServer(_ => (HttpStatusCode.OK, "{}", null));
        using var origin = new LoopbackServer(_ => (HttpStatusCode.TemporaryRedirect, "", target.BaseUrl + "api/items/1/Get"));
        using var factory = new PleasanterClientFactory();
        var client = factory.Create(OptionsFor(origin.BaseUrl));

        var response = await client.PostJsonAsync("api/items/1/Get", null);

        Assert.Equal(1, origin.RequestCount);
        Assert.Equal(0, target.RequestCount);
        Assert.Equal(307, response.StatusCode);
        Assert.Equal(PleasanterErrorKind.Permanent, response.ErrorKind);
    }

    [Theory]
    [InlineData("http://example.invalid")]
    [InlineData("ftp://example.invalid")]
    [InlineData("https://user:pass@example.invalid")]
    [InlineData("https://example.invalid/?x=1")]
    [InlineData("https://example.invalid/#f")]
    public async Task BaseUrl_が不正なら送らずに_ArgumentException_を投げ_文言に秘密を出さない(string baseUrl)
    {
        var handler = new StubHandler();
        var client = new PleasanterApiClient(new HttpClient(handler), OptionsFor(baseUrl));

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => client.CheckConnectionAsync());

        Assert.Equal(0, handler.RequestCount);
        Assert.DoesNotContain(SecretKey, ex.Message);
        Assert.DoesNotContain("example.invalid", ex.Message);
    }

    [Theory]
    [InlineData("https://example.invalid")]
    [InlineData("https://example.invalid/pleasanter/")]
    [InlineData("http://localhost:8080")]
    [InlineData("http://127.0.0.1:8080")]
    [InlineData("http://[::1]:8080")]
    public async Task BaseUrl_は_https_とループバックの_http_を受け付ける(string baseUrl)
    {
        var handler = new StubHandler();
        var client = new PleasanterApiClient(new HttpClient(handler), OptionsFor(baseUrl));

        Assert.True(await client.CheckConnectionAsync());
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task CreateAsync_は_ApiKey_と_ApiVersion_をボディへ載せる()
    {
        var handler = new StubHandler(HttpStatusCode.OK, """{"Id":42,"Message":"ok"}""");
        var client = new PleasanterApiClient(new HttpClient(handler), OptionsFor("https://example.invalid/"));

        var response = await client.Items.CreateAsync(100, new IssueApiModel { Title = "t" });

        Assert.True(response.IsSuccess);
        Assert.Equal(42, response.Id);
        Assert.Equal("https://example.invalid/api/Items/100/Create", handler.RequestUri);
        var body = JsonNode.Parse(handler.RequestBody!)!;
        Assert.Equal(SecretKey, (string?)body["ApiKey"]);
        Assert.Equal(1.1m, (decimal?)body["ApiVersion"]);
        Assert.Equal("t", (string?)body["Title"]);
    }

    [Fact]
    public async Task 接続確認は版を問い合わせず_1_回だけ送る()
    {
        var handler = new StubHandler();
        var options = new PleasanterOptions { BaseUrl = "https://version-probe.invalid", ApiKey = SecretKey };
        var client = new PleasanterApiClient(new HttpClient(handler), options);

        await client.CheckConnectionAsync();

        Assert.Equal(1, handler.RequestCount);
        Assert.EndsWith("/api/users/Get", handler.RequestUri);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, PleasanterErrorKind.Unauthorized)]
    [InlineData(HttpStatusCode.BadRequest, PleasanterErrorKind.Permanent)]
    [InlineData(HttpStatusCode.TooManyRequests, PleasanterErrorKind.Transient)]
    [InlineData(HttpStatusCode.InternalServerError, PleasanterErrorKind.Transient)]
    public async Task 失敗は例外にせず_ErrorKind_で分類する(HttpStatusCode status, PleasanterErrorKind expected)
    {
        var client = new PleasanterApiClient(
            new HttpClient(new StubHandler(status)),
            OptionsFor("https://example.invalid"));

        var response = await client.PostJsonAsync("api/items/1/Get", null);

        Assert.Equal(expected, response.ErrorKind);
        Assert.False(response.IsSuccess);
    }

    [Fact]
    public async Task 通信に失敗したら_Unknown_を返し_秘密を含めない()
    {
        var client = new PleasanterApiClient(
            new HttpClient(new StubHandler(throwOnSend: true)),
            OptionsFor("https://example.invalid"));

        var response = await client.PostJsonAsync("api/items/1/Get", null);

        Assert.Equal(PleasanterErrorKind.Unknown, response.ErrorKind);
        Assert.Null(response.StatusCode);
        Assert.DoesNotContain(SecretKey, response.ToString());
    }

    private sealed class StubHandler(
        HttpStatusCode status = HttpStatusCode.OK,
        string body = "{}",
        bool throwOnSend = false) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        public string? RequestUri { get; private set; }

        public string? RequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            if (throwOnSend)
            {
                throw new HttpRequestException("stub failure");
            }

            RequestUri = request.RequestUri?.ToString();
            RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
        }
    }

    /// <summary>ループバックで待ち受け、受けた回数を数える（リダイレクトを辿るかの確認用）。</summary>
    private sealed class LoopbackServer : IDisposable
    {
        private readonly HttpListener listener = new();
        private readonly Func<HttpListenerRequest, (HttpStatusCode Status, string Body, string? Location)> respond;
        private int requestCount;

        public LoopbackServer(Func<HttpListenerRequest, (HttpStatusCode, string, string?)> respond)
        {
            this.respond = respond;
            BaseUrl = $"http://127.0.0.1:{FreePort()}/";
            listener.Prefixes.Add(BaseUrl);
            listener.Start();
            _ = Task.Run(LoopAsync);
        }

        public string BaseUrl { get; }

        public int RequestCount => Volatile.Read(ref requestCount);

        public void Dispose() => listener.Close();

        private static int FreePort()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        private async Task LoopAsync()
        {
            while (listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await listener.GetContextAsync();
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
                {
                    return;
                }

                using (var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8))
                {
                    await reader.ReadToEndAsync();
                }

                Interlocked.Increment(ref requestCount);
                var (status, body, location) = respond(context.Request);
                context.Response.StatusCode = (int)status;
                if (location is not null)
                {
                    context.Response.RedirectLocation = location;
                }

                var bytes = Encoding.UTF8.GetBytes(body);
                context.Response.ContentType = "application/json";
                await context.Response.OutputStream.WriteAsync(bytes);
                context.Response.Close();
            }
        }
    }
}
