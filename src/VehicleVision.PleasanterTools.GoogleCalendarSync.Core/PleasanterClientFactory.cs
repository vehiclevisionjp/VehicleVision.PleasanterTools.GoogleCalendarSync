using VehicleVision.PleasanterTools.DotNetClient;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Core;

/// <summary>
/// 安全な既定の <see cref="HttpClient"/>（リダイレクトを辿らない）で <see cref="PleasanterApiClient"/> を作る。
/// </summary>
/// <remarks>
/// <para>API キーはリクエストの本文に載る。既定の <see cref="HttpClient"/> は 3xx を自動で辿り、
/// 307・308 では本文をリダイレクト先へ再送するため、<see cref="PleasanterHttp"/> で作った <see cref="HttpClient"/> を使う。</para>
/// <para>このクラスを 1 つ作って使い回し、終わったら破棄する（<see cref="HttpClient"/> を呼び出しごとに作らない）。
/// DI と IHttpClientFactory を使うツールは、このクラスの代わりに
/// <c>ConfigurePrimaryHttpMessageHandler(PleasanterHttp.CreateHandler)</c> を登録する。</para>
/// </remarks>
public sealed class PleasanterClientFactory : IDisposable
{
    private readonly HttpClient httpClient = PleasanterHttp.CreateClient();

    /// <summary>固定の接続設定でクライアントを作る。<see cref="PleasanterOptions.BaseUrl"/> は呼び出しの前に検査される。</summary>
    public PleasanterApiClient Create(PleasanterOptions options) => new(httpClient, options);

    /// <summary>呼び出し時に接続設定を解決するクライアントを作る。</summary>
    public PleasanterApiClient Create(IPleasanterOptionsProvider optionsProvider) => new(httpClient, optionsProvider);

    /// <inheritdoc />
    public void Dispose() => httpClient.Dispose();
}
