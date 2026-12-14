using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Data;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Sync;

/// <summary>チャンネルの管理の結果。</summary>
public enum WatchChannelAction
{
    /// <summary>何もしなかった（まだ有効、または対象外）。</summary>
    None,

    /// <summary>新しく作った（初回）。</summary>
    Created,

    /// <summary>失効が近いので作り直した。</summary>
    Renewed,

    /// <summary><c>webhook</c> でなくなったので止めた。</summary>
    Stopped,
}

/// <summary>
/// <c>events.watch</c> のチャンネルの登録・更新（Issue #18）。<b>設定ごとに 1 つ</b>。
/// </summary>
/// <remarks>
/// <para>
/// 検知方式が <see cref="DetectionMode.Webhook"/> の設定にチャンネルを作り、失効の前に作り直す（失効は約 1 週間）。
/// 作り直しは<b>新しいチャンネルを保存してから、古いチャンネルを止める</b>。止めるのに失敗しても、古いチャンネルは
/// 検証に通らなくなる（保存を置き換えるため）ので、通知としては届かず、失効で消える。
/// </para>
/// <para>
/// <b>通知の検証用のトークンは、ここで作って Google へ渡し、DB には SHA-256 だけを保管する</b>（<see cref="WatchChannelStore"/>）。
/// チャンネルが作れなくても同期は止まらない（<c>polling</c> の保険が動く）。失敗は例外として返す。
/// </para>
/// <para>
/// 宛先は <b>HTTPS の URL だけ</b>（Google の要件。それ以外は作らない）。通知の受信は <see cref="WatchNotificationHandler"/>。
/// <b>実際の Google では未確認</b>（Issue #21）。
/// </para>
/// </remarks>
public sealed class WatchChannelManager(
    ICalendarWatchApi google,
    WatchChannelStore channels,
    Uri notificationUrl,
    TimeSpan? renewBefore = null,
    TimeProvider? time = null)
{
    /// <summary>失効の何前に作り直すかの既定。</summary>
    public static readonly TimeSpan DefaultRenewBefore = TimeSpan.FromDays(1);

    private readonly TimeSpan _renewBefore = renewBefore ?? DefaultRenewBefore;
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>設定のチャンネルを、あるべき状態にする。</summary>
    /// <exception cref="ArgumentException">宛先が HTTPS の URL でない。</exception>
    /// <exception cref="GoogleCallException">Google の呼び出しに失敗した。</exception>
    public async Task<WatchChannelAction> EnsureAsync(SyncSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var existing = await channels.GetAsync(settings.Id, cancellationToken).ConfigureAwait(false);

        if (settings.Detection.Mode != DetectionMode.Webhook)
        {
            if (existing is null)
            {
                return WatchChannelAction.None;
            }

            await StopQuietlyAsync(existing, cancellationToken).ConfigureAwait(false);
            await channels.DeleteAsync(settings.Id, cancellationToken).ConfigureAwait(false);
            return WatchChannelAction.Stopped;
        }

        if (existing is not null && existing.ExpiresAt - _time.GetUtcNow() > _renewBefore)
        {
            return WatchChannelAction.None;
        }

        if (!string.Equals(notificationUrl.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("通知の宛先は HTTPS の URL にしてください（Google の要件）。", nameof(notificationUrl));
        }

        var channelId = Guid.NewGuid().ToString("N");
        var token = WatchChannelStore.GenerateToken();
        var registration = await google.WatchAsync(
            settings.GoogleCalendarId, channelId, notificationUrl.AbsoluteUri, token, cancellationToken).ConfigureAwait(false);
        await channels.SaveAsync(settings.Id, channelId, registration.ResourceId, token, registration.ExpiresAt, cancellationToken)
            .ConfigureAwait(false);

        if (existing is null)
        {
            return WatchChannelAction.Created;
        }

        await StopQuietlyAsync(existing, cancellationToken).ConfigureAwait(false);
        return WatchChannelAction.Renewed;
    }

    /// <summary>古いチャンネルを止める。<b>失敗しても投げない</b>（保存は新しいものへ置き換わっていて、古いものは通知として通らない）。</summary>
    private async Task StopQuietlyAsync(WatchChannel channel, CancellationToken cancellationToken)
    {
        try
        {
            await google.StopAsync(channel.ChannelId, channel.ResourceId, cancellationToken).ConfigureAwait(false);
        }
        catch (GoogleCallException)
        {
            // 既に無い、または一時的な失敗。失効で消える
        }
    }
}
