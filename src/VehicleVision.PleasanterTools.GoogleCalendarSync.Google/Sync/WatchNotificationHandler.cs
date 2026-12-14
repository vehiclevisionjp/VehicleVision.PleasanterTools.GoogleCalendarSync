using VehicleVision.PleasanterTools.GoogleCalendarSync.Data;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Sync;

/// <summary>設定の同期を「今すぐ」に近づける合図の受け口。</summary>
public interface ISyncTrigger
{
    /// <summary>設定の次の実行を早める。受け付けたら <see langword="true"/>（その設定が知られていない・待ちの最中なら <see langword="false"/>）。</summary>
    bool Trigger(string configId);
}

/// <summary>通知の扱いの結果。<b>呼び出し側（HTTP の入口）は、結果によらず同じ応答（200）を返す</b>（検証の成否を外へ教えない）。</summary>
public enum WatchNotificationOutcome
{
    /// <summary>検証に通らなかったので無視した（チャンネル ID・トークンの不一致、期限切れ、ヘッダーの欠け）。</summary>
    Rejected,

    /// <summary>チャンネル作成の確認（<c>sync</c>）。差分取得の合図にはしない。</summary>
    Acknowledged,

    /// <summary>差分取得の合図として受け付けた。</summary>
    Triggered,
}

/// <summary>
/// Google からの通知（<c>events.watch</c> の宛先への POST）の検証と、差分取得の合図（Issue #18）。
/// </summary>
/// <remarks>
/// <para>
/// <b>通知の本文は空で、変更の内容は含まない。</b>だから通知は<b>差分取得の合図にしか使わない</b>。内容を信じて反映することはしない。
/// 検証は、<c>X-Goog-Channel-ID</c> と <c>X-Goog-Channel-Token</c> の照合（<see cref="WatchChannelStore.FindVerifiedAsync"/>。
/// トークンは SHA-256 だけを保管し、一定時間で比較する）。<b>検証に通らない通知は、何も起こさず無視する。</b>
/// </para>
/// <para>
/// 通知は取りこぼし得るので、<c>polling</c> の保険は止めない。通知が重なっても、次の実行を 1 回早めるだけ（スケジューラが束ねる）。
/// </para>
/// </remarks>
public sealed class WatchNotificationHandler(WatchChannelStore channels, ISyncTrigger trigger)
{
    /// <summary>
    /// 通知を受けるパスの既定。<b>外へ公開するのは、このパスの POST だけ</b>
    /// （リバースプロキシの設定は <c>_documents/外部公開の構成と運用手順.md</c>）。
    /// </summary>
    public const string DefaultPath = "/webhooks/google-calendar";

    /// <summary>通知を処理する。</summary>
    /// <param name="channelId"><c>X-Goog-Channel-ID</c>。</param>
    /// <param name="token"><c>X-Goog-Channel-Token</c>。</param>
    /// <param name="resourceState"><c>X-Goog-Resource-State</c>（<c>sync</c> / <c>exists</c> / <c>not_exists</c>）。</param>
    /// <param name="cancellationToken">取り消し。</param>
    public async Task<WatchNotificationOutcome> HandleAsync(
        string? channelId, string? token, string? resourceState, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(channelId) || string.IsNullOrEmpty(token))
        {
            return WatchNotificationOutcome.Rejected;
        }

        var channel = await channels.FindVerifiedAsync(channelId, token, cancellationToken).ConfigureAwait(false);
        if (channel is null)
        {
            return WatchNotificationOutcome.Rejected;
        }

        if (string.Equals(resourceState, "sync", StringComparison.OrdinalIgnoreCase))
        {
            return WatchNotificationOutcome.Acknowledged;
        }

        trigger.Trigger(channel.ConfigId);
        return WatchNotificationOutcome.Triggered;
    }
}
