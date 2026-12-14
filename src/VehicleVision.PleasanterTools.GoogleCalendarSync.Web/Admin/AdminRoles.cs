using VehicleVision.PleasanterTools.Core.Data;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

/// <summary>
/// 役割。<b>Administrator</b> は全操作（設定の変更・利用者の管理・監査ログ）、<b>Viewer</b> は閲覧だけ。
/// </summary>
public static class AdminRoles
{
    /// <summary>管理者（Core.Data の標準の役割名）。</summary>
    public const string Administrator = AdminRoleNames.Administrator;

    /// <summary>閲覧者。設定・同期の状態を見られるが、変更できない。</summary>
    public const string Viewer = "Viewer";

    /// <summary>有効な役割か。</summary>
    public static bool IsValid(string? role) => role is Administrator or Viewer;

    /// <summary><paramref name="actual"/> が、<paramref name="required"/> 以上の権限か。</summary>
    public static bool Satisfies(string actual, string required) => required switch
    {
        Viewer => actual is Viewer or Administrator,
        Administrator => actual == Administrator,
        _ => false,
    };
}
