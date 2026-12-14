using System.Net.Mail;
using VehicleVision.PleasanterTools.Core.Mail;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Notifications;

/// <summary>
/// 失敗のメール通知（Issue #44）の設定。送信そのもの（SMTP・Amazon SES・Azure Communication Services）は共通部品
/// <c>Core.Mail</c> の <see cref="MailOptions"/> を使う。<b>環境変数</b>（接頭辞 <c>GOOGLECALENDARSYNC_</c>）で渡す:
/// <c>MAIL_ENABLED</c>・<c>MAIL_TRANSPORT</c>・<c>MAIL_SMTP_HOST</c>・<c>MAIL_SMTP_PORT</c>・<c>MAIL_SMTP_SECURITY</c>（<c>StartTls</c> 既定・<c>ImplicitTls</c>・<c>None</c>）・
/// <c>MAIL_SMTP_USER</c>・<c>MAIL_SMTP_PASSWORD</c>・<c>MAIL_FROM_ADDRESS</c> など。
/// 宛先は本ツールの設定 <c>Notification__To</c>（<c>,</c> か <c>;</c> 区切り）。
/// <b>パスワードはコード・Git のファイル・ログへ置かない。</b>
/// </summary>
/// <remarks>
/// <see cref="MailOptions.ToString"/> は、パスワードを含む（record の既定の出力）。<b>このオブジェクトを文字列にして記録しない。</b>
/// </remarks>
public sealed class FailureMailOptions
{
    /// <summary>Core.Mail の設定の接頭辞（環境変数の接頭辞を除いたあと）。</summary>
    public const string MailPrefix = "MAIL_";

    /// <summary>メール送信の設定。</summary>
    public required MailOptions Mail { get; init; }

    /// <summary>宛先（<c>,</c> か <c>;</c> 区切り）。</summary>
    public string? To { get; init; }

    /// <summary>件名の先頭に付ける文字列。</summary>
    public string SubjectPrefix { get; init; } = "[Google カレンダー同期]";

    /// <summary>使う設定か（送信が有効で、接続先・送信元がそろい、宛先がある）。</summary>
    public bool IsConfigured => Mail.IsReady && Recipients().Count > 0;

    /// <summary>設定から読む。</summary>
    public static FailureMailOptions FromConfiguration(IConfiguration configuration) => new()
    {
        Mail = MailOptions.FromConfiguration(configuration, MailPrefix),
        To = configuration["Notification:To"],
        SubjectPrefix = configuration["Notification:SubjectPrefix"] ?? "[Google カレンダー同期]",
    };

    /// <summary>宛先を分ける。</summary>
    public IReadOnlyList<string> Recipients() =>
        (To ?? string.Empty).Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// 設定を検査する。メール送信が有効なときだけ。問題があれば、<b>設定名だけ</b>を含む例外（アドレス・パスワードの値は含めない）。
    /// </summary>
    public void Validate()
    {
        if (!Mail.Enabled)
        {
            return;
        }

        if (!Mail.IsReady)
        {
            throw new InvalidOperationException("メール送信が有効（MAIL_ENABLED）ですが、接続先・送信元（MAIL_SMTP_HOST・MAIL_FROM_ADDRESS など）が足りません。");
        }

        var recipients = Recipients();
        if (recipients.Count == 0 || recipients.Any(r => !MailAddress.TryCreate(r, out _)))
        {
            throw new InvalidOperationException("Notification:To（宛先）が空か、メールアドレスとして正しくありません。");
        }
    }
}
