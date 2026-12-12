using Google.Apis.Calendar.v3;
using Google.Apis.Http;
using Google.Apis.Services;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Google;

/// <summary>設定ごとの <see cref="CalendarService"/> を作る。</summary>
public sealed class GoogleCalendarServiceFactory(IGoogleCredentialProvider credentials, HttpClientFactory? httpClientFactory = null)
{
    /// <summary>User-Agent に載せるアプリ名（固定。利用者・設定の情報は載せない）。</summary>
    public const string ApplicationName = "VehicleVision.PleasanterTools.GoogleCalendarSync";

    /// <summary>設定の認証情報で <see cref="CalendarService"/> を作る。破棄は呼び出し側。</summary>
    public async Task<CalendarService> CreateAsync(string configId, CancellationToken cancellationToken = default)
    {
        var credential = await credentials.GetCredentialAsync(configId, cancellationToken).ConfigureAwait(false);
        var initializer = new BaseClientService.Initializer
        {
            HttpClientInitializer = credential,
            ApplicationName = ApplicationName,
            // 再試行は GoogleCalendarChangeReader が行う（分類と待ち時間をこちらで決める）。ライブラリの自動の再試行は切る
            DefaultExponentialBackOffPolicy = ExponentialBackOffPolicy.None,
        };
        if (httpClientFactory is not null)
        {
            initializer.HttpClientFactory = httpClientFactory;
        }

        return new CalendarService(initializer);
    }
}
