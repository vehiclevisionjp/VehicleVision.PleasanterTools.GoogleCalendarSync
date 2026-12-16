using System.Collections.Concurrent;
using Google.Apis.Calendar.v3;
using VehicleVision.PleasanterTools.DotNetClient;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Pleasanter;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Data;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Google;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Sync;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web;

/// <summary>
/// 設定ごとの接続先・認証情報から、同期の部品（Pleasanter・Google のクライアント）を組み立てる。
/// </summary>
/// <remarks>
/// <b>Pleasanter の API キーは、呼び出しのたびに DB から読んで復号する</b>（鍵を差し替えても、次の呼び出しから効く。メモリに長く持たない）。
/// Google のサービスは、設定と鍵の組が変わらない間は使い回し、一定時間（<see cref="Lifetime"/>）で作り直す（鍵の差し替えに追随する）。
/// 組み立てに失敗したときの文言は、認証情報を含まない（<see cref="GoogleCredentialException"/> などは、元から含めない作り）。
/// </remarks>
public sealed class SyncComposer(
    SyncConfigStore configs,
    SyncStateStore states,
    EventLinkStore links,
    GoogleCalendarServiceFactory googleFactory,
    PleasanterClientFactory pleasanterFactory,
    string pleasanterBaseUrl,
    bool allowInsecureHttp,
    TimeProvider? time = null) : IDisposable
{
    /// <summary>Google のサービスを使い回す時間。</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1, 1);

    private sealed record Entry(SyncSettings Settings, DateTimeOffset CreatedAt, CalendarService Service, CalendarEventsApi Api, SyncPair Pair);

    /// <summary>その設定の同期の組を返す（なければ作る）。</summary>
    public async Task<SyncPair> GetPairAsync(SyncSettings settings, CancellationToken cancellationToken)
    {
        var entry = await GetEntryAsync(settings, cancellationToken).ConfigureAwait(false);
        return entry.Pair;
    }

    /// <summary>その設定の Google の通知のチャンネルの API を返す。</summary>
    public async Task<ICalendarWatchApi> GetWatchApiAsync(SyncSettings settings, CancellationToken cancellationToken)
    {
        var entry = await GetEntryAsync(settings, cancellationToken).ConfigureAwait(false);
        return entry.Api;
    }

    private async Task<Entry> GetEntryAsync(SyncSettings settings, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        if (_entries.TryGetValue(settings.Id, out var existing) && existing.Settings == settings && now - existing.CreatedAt < Lifetime)
        {
            return existing;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_entries.TryGetValue(settings.Id, out existing) && existing.Settings == settings && now - existing.CreatedAt < Lifetime)
            {
                return existing;
            }

            var service = await googleFactory.CreateAsync(settings.Id, cancellationToken).ConfigureAwait(false);
            var api = new CalendarEventsApi(service);
            var pleasanter = new PleasanterRecordClient(
                pleasanterFactory.Create(new ConfigOptionsProvider(configs, settings.Id, pleasanterBaseUrl, allowInsecureHttp)));
            var pair = new SyncPair(
                new GoogleToPleasanterSync(new GoogleCalendarChangeReader(api), pleasanter, links, states, _time),
                new PleasanterToGoogleSync(api, pleasanter, links, states));
            var created = new Entry(settings, now, service, api, pair);
            if (_entries.TryGetValue(settings.Id, out var old))
            {
                old.Service.Dispose();
            }

            _entries[settings.Id] = created;
            return created;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var entry in _entries.Values)
        {
            entry.Service.Dispose();
        }

        _gate.Dispose();
    }

    /// <summary>設定の API キーを、呼び出しのたびに DB から解決する。</summary>
    /// <remarks>
    /// 空白だけのキーも「未登録」として、ここで止める（DotNetClient 0.6.0 以降は空白だけを未設定とみなし、
    /// 通信の前に <see cref="ArgumentException"/> を出す。その前に、本ツールの文言で止めるため）。
    /// </remarks>
    internal sealed class ConfigOptionsProvider(SyncConfigStore configs, string configId, string baseUrl, bool allowInsecureHttp)
        : IPleasanterOptionsProvider
    {
        public async Task<PleasanterOptions> GetAsync(CancellationToken cancellationToken)
        {
            var apiKey = await configs.GetPleasanterApiKeyAsync(configId, cancellationToken).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(apiKey)
                ? throw new InvalidOperationException("Pleasanter の API キーが登録されていないか、復号できません。")
                : new PleasanterOptions { BaseUrl = baseUrl, ApiKey = apiKey, AllowInsecureHttp = allowInsecureHttp };
        }
    }
}
