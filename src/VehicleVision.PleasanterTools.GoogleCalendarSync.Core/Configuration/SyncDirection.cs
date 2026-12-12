namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;

/// <summary>同期の向き。</summary>
public enum SyncDirection
{
    /// <summary>双方向（既定）。</summary>
    Both,

    /// <summary>Google から Pleasanter への片方向。</summary>
    GoogleToPleasanter,

    /// <summary>Pleasanter から Google への片方向。</summary>
    PleasanterToGoogle,
}
