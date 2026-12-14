using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Data;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Sync;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web;

/// <summary>
/// 有効な設定の同期を回す常駐のジョブ（<see cref="PollingScheduler"/>）と、通知のチャンネルの維持（<see cref="WatchChannelManager"/>）。
/// </summary>
/// <remarks>
/// 設定は周回ごとに読み直すので、変更・有効/無効の切り替えは次の周回で反映される。
/// <b>ログには設定の ID と例外の種類だけを出す</b>（認証情報・URL の鍵・例外の本文を出さない）。
/// </remarks>
public sealed class SyncWorker(
    PollingScheduler scheduler,
    SyncConfigStore configs,
    SyncComposer composer,
    WatchChannelStore channels,
    WebSettings settings,
    ILogger<SyncWorker> logger) : BackgroundService
{
    /// <summary>チャンネルの維持の間隔。</summary>
    public static readonly TimeSpan ChannelMaintenanceInterval = TimeSpan.FromMinutes(30);

    /// <summary>同期の対象になる（有効で、認証情報がそろった）設定を読む。</summary>
    public async Task<IReadOnlyList<SyncSettings>> LoadRunnableAsync(CancellationToken cancellationToken)
    {
        var all = await configs.ListAsync(cancellationToken).ConfigureAwait(false);
        return all.Where(c => c.IsEnabled && c.HasGoogleCredential && c.HasPleasanterApiKey).Select(c => c.Settings).ToList();
    }

    /// <summary><c>webhook</c> の設定のチャンネルを、あるべき状態にする（1 回分）。失敗しても同期は止めない。</summary>
    public async Task MaintainChannelsAsync(CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(settings.WebhookPublicUrl, UriKind.Absolute, out var url))
        {
            return;
        }

        foreach (var config in await LoadRunnableAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                var api = await composer.GetWatchApiAsync(config, cancellationToken).ConfigureAwait(false);
                var action = await new WatchChannelManager(api, channels, url).EnsureAsync(config, cancellationToken).ConfigureAwait(false);
                if (action != WatchChannelAction.None)
                {
                    logger.LogInformation("通知のチャンネル: {ConfigId} {Action}", config.Id, action);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("通知のチャンネルを維持できませんでした: {ConfigId} {Kind}", config.Id, ex.GetType().Name);
            }
        }
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var maintenance = MaintainLoopAsync(stoppingToken);
        try
        {
            await scheduler.RunAsync(LoadRunnableAsync, stoppingToken).ConfigureAwait(false);
        }
        finally
        {
            await maintenance.ConfigureAwait(false);
        }
    }

    private async Task MaintainLoopAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await MaintainChannelsAsync(stoppingToken).ConfigureAwait(false);
                await Task.Delay(ChannelMaintenanceInterval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
