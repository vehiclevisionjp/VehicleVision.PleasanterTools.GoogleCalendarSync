using System.Security.Cryptography;
using System.Text;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Pleasanter;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Sync;

/// <summary>
/// 予定の内容を、<b>Pleasanter の列へ書く値</b>で表したもの。対応表の <c>ContentHash</c> の元になる。
/// </summary>
/// <remarks>
/// <para>
/// ハッシュを Google 側の値ではなく<b>Pleasanter の列の値</b>から作るのは、反対の向き（Pleasanter → Google）が、
/// レコードの列をそのまま読んで同じハッシュを作れるようにするため。終日・時間指定の変換で情報が欠ける列
/// （時間指定を日付のみの列へ書くなど）でも、書き戻しと読み取りで値が一致する。
/// </para>
/// <para>
/// <b>ループの防止</b>: 本ツールが書いた内容のハッシュを対応表へ残す。戻ってきた変更のハッシュが同じなら、自分の反映なので無視する。
/// 日時は書式のゆれ（<c>2026/12/1 9:0:0</c> と <c>2026/12/01 09:00:00</c>）を吸収するため、
/// 読み取れる値は <see cref="PleasanterDateTime.Format"/> の書式へそろえてからハッシュにする。
/// 空の文字列と未設定（<see langword="null"/>）は同じものとして扱う。
/// </para>
/// </remarks>
/// <param name="Title">タイトルの列の値。</param>
/// <param name="Description">説明の列の値。<b>設定で対応づけていないとき</b>は <see langword="null"/>。</param>
/// <param name="Location">場所の列の値。対応づけていないときは <see langword="null"/>。</param>
/// <param name="Start">開始の列の値。</param>
/// <param name="End">終了の列の値。</param>
public sealed record PleasanterEventValues(string? Title, string? Description, string? Location, string? Start, string? End)
{
    private const char Separator = '\u001f';

    /// <summary>内容のハッシュ（SHA-256 の 16 進、小文字 64 文字）。</summary>
    public string ComputeHash()
    {
        var text = string.Join(
            Separator,
            Normalize(Title),
            Normalize(Description),
            Normalize(Location),
            NormalizeTime(Start),
            NormalizeTime(End));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private static string Normalize(string? value) =>
        (value ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static string NormalizeTime(string? value)
    {
        try
        {
            return PleasanterDateTime.ParseWallClock(value) is { } wall ? PleasanterDateTime.Format(wall) : "";
        }
        catch (FormatException)
        {
            // 読めない値は、そのまま比べる（同じ値どうしなら一致する）
            return Normalize(value);
        }
    }
}
