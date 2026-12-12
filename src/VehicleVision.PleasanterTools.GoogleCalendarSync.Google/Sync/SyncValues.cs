using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Pleasanter;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Sync;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Sync;

/// <summary>
/// 予定の内容を、Pleasanter の列へ書く値（<see cref="PleasanterEventValues"/>）にする。
/// <b>両方向の同期と、競合の判定が、同じ作り方でハッシュを作る</b>ための共通部品。
/// </summary>
internal static class SyncValues
{
    /// <summary>Pleasanter のレコードの列から作る（設定で対応づけていない説明・場所は <see langword="null"/>）。</summary>
    public static PleasanterEventValues FromRecord(PleasanterRecord record, ColumnMapping mapping) => new(
        record.Get(mapping.Title) ?? "",
        mapping.Description is null ? null : record.Get(mapping.Description) ?? "",
        mapping.Location is null ? null : record.Get(mapping.Location) ?? "",
        record.Get(mapping.From),
        record.Get(mapping.To));

    /// <summary>Google の予定から、Pleasanter の列へ書く値を作る。</summary>
    public static PleasanterEventValues FromEvent(
        GoogleEvent ev, EventTiming timing, ColumnMapping mapping, ResolvedTiming resolved, TimeZoneInfo timeZone)
    {
        var period = EventTimingConverter.ToPleasanter(timing, resolved.StartFormat, resolved.EndFormat, timeZone);
        return new PleasanterEventValues(
            ev.Summary ?? "",
            mapping.Description is null ? null : ev.Description ?? "",
            mapping.Location is null ? null : ev.Location ?? "",
            period.Start,
            period.End);
    }
}
