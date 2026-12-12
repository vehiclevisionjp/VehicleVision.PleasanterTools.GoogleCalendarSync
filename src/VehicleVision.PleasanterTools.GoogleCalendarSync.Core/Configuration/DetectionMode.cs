namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;

/// <summary>Google 側の変更の検知方式。どちらも <c>syncToken</c> の差分取得が本体。</summary>
public enum DetectionMode
{
    /// <summary>一定間隔で差分を取得する。外部へ公開できない環境の既定。</summary>
    Polling,

    /// <summary><c>events.watch</c> の通知を合図に差分を取得する。公開できる環境向け。低頻度のポーリングを併用する。</summary>
    Webhook,
}
