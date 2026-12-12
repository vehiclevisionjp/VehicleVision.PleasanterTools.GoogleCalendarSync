namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Sync;

/// <summary>
/// 取得の失敗を管理者へ知らせる窓口（任意）。実際の送信（メールなど）は差し替える（Issue #44）。
/// <b>実装は、認証情報・URL の鍵・メールアドレスなどを本文へ入れない。</b>渡すのは設定の ID・失敗の回数・安全な説明だけ。
/// </summary>
public interface ISyncFailureNotifier
{
    /// <summary>連続した失敗が閾値に達したときに呼ぶ（以後の失敗では、復旧するまで呼ばない）。</summary>
    Task NotifyFailureAsync(string configId, int consecutiveFailures, string message, CancellationToken cancellationToken = default);

    /// <summary>失敗の通知をしたあとで、成功に戻ったときに呼ぶ。</summary>
    Task NotifyRecoveredAsync(string configId, CancellationToken cancellationToken = default);
}

/// <summary>何もしない通知（既定）。</summary>
public sealed class NullSyncFailureNotifier : ISyncFailureNotifier
{
    /// <inheritdoc />
    public Task NotifyFailureAsync(string configId, int consecutiveFailures, string message, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    /// <inheritdoc />
    public Task NotifyRecoveredAsync(string configId, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
