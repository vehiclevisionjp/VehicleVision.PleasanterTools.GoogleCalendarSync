using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web;

/// <summary>
/// リバースプロキシの内側で動かすときの、転送ヘッダー（<c>X-Forwarded-For</c>・<c>X-Forwarded-Proto</c>）の信頼設定（Issue #63）。
/// <b>信頼するプロキシを明示したときだけ</b>転送ヘッダーを読む。既定（無指定）は、ヘッダーを読まず、接続してきた相手の IP をそのまま使う
/// （ヘッダーは誰でも付けられるので、信頼しないと、ログインの試行制限や監査ログの接続元を詐称される）。
/// 環境変数（接頭辞 <c>GOOGLECALENDARSYNC_</c>）: <c>Proxy__KnownProxies</c>（IP アドレス。<c>,</c> か <c>;</c> 区切り）、
/// <c>Proxy__KnownNetworks</c>（CIDR。例 <c>10.0.0.0/8</c>）、<c>Proxy__ForwardLimit</c>（読む段数。既定 1。プロキシが多段のときだけ増やす）。
/// </summary>
public sealed class ProxySettings
{
    /// <summary>読む段数の既定（1 段のプロキシ）。</summary>
    public const int DefaultForwardLimit = 1;

    /// <summary>読む段数の上限。</summary>
    public const int MaxForwardLimit = 10;

    /// <summary>信頼するプロキシの IP アドレス。</summary>
    public IReadOnlyList<IPAddress> KnownProxies { get; init; } = [];

    /// <summary>信頼するプロキシのネットワーク（CIDR）。</summary>
    public IReadOnlyList<System.Net.IPNetwork> KnownNetworks { get; init; } = [];

    /// <summary>転送ヘッダーから読む段数。</summary>
    public int ForwardLimit { get; init; } = DefaultForwardLimit;

    /// <summary>信頼するプロキシがあるか（無ければ、転送ヘッダーは読まない）。</summary>
    public bool Enabled => KnownProxies.Count > 0 || KnownNetworks.Count > 0;

    /// <summary>
    /// 設定から読む。誤りがあれば、<b>設定名だけ</b>を含む例外（値は含めない）。
    /// </summary>
    public static ProxySettings From(IConfiguration configuration)
    {
        var proxies = new List<IPAddress>();
        foreach (var item in Split(configuration["Proxy:KnownProxies"]))
        {
            if (!IPAddress.TryParse(item, out var address))
            {
                throw new InvalidOperationException("Proxy:KnownProxies に、IP アドレスとして正しくない値があります。");
            }

            proxies.Add(address);
        }

        var networks = new List<System.Net.IPNetwork>();
        foreach (var item in Split(configuration["Proxy:KnownNetworks"]))
        {
            if (!System.Net.IPNetwork.TryParse(item, out var network))
            {
                throw new InvalidOperationException("Proxy:KnownNetworks に、CIDR（例 10.0.0.0/8）として正しくない値があります。");
            }

            networks.Add(network);
        }

        var limit = configuration.GetValue("Proxy:ForwardLimit", DefaultForwardLimit);
        if (limit is < 1 or > MaxForwardLimit)
        {
            throw new InvalidOperationException($"Proxy:ForwardLimit は 1 以上 {MaxForwardLimit} 以下にしてください。");
        }

        return new ProxySettings { KnownProxies = proxies, KnownNetworks = networks, ForwardLimit = limit };
    }

    /// <summary>転送ヘッダーの読み取りを、信頼したプロキシだけに限って有効にする。無指定なら何もしない。</summary>
    public void Apply(WebApplication app)
    {
        if (!Enabled)
        {
            return;
        }

        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = ForwardLimit,
        };
        // 既定の信頼先（ループバック）も外し、指定したものだけにする
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (var proxy in KnownProxies)
        {
            options.KnownProxies.Add(proxy);
        }

        foreach (var network in KnownNetworks)
        {
            options.KnownIPNetworks.Add(network);
        }

        app.UseForwardedHeaders(options);
    }

    private static string[] Split(string? value) =>
        (value ?? string.Empty).Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
