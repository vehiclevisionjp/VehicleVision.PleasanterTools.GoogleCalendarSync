using System.Text;
using VehicleVision.PleasanterTools.Core.Mail;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Sync;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Notifications;

/// <summary>
/// 取得の失敗・復旧を、メールで管理者へ知らせる（Issue #44）。
/// <b>件名・本文は、設定の ID・失敗の回数・固定の説明だけ</b>。認証情報・URL の鍵・メールアドレス・例外の文言（<c>message</c>）は入れない。
/// 設定の ID は利用者の入力なので、ヘッダーへ入れる前に、英数字と <c>._-</c> 以外を <c>?</c> に置き換え、長さを切る（ヘッダーの注入を防ぐ）。
/// </summary>
public sealed class MailFailureNotifier(IMailTransport transport, IReadOnlyList<string> recipients, string subjectPrefix) : ISyncFailureNotifier
{
    private const int MaxIdLength = 64;

    private readonly string _prefix = SanitizePrefix(subjectPrefix);

    /// <inheritdoc />
    public Task NotifyFailureAsync(string configId, int consecutiveFailures, string message, CancellationToken cancellationToken = default)
    {
        // message は使わない（例外の文言に、URL や鍵が混ざるおそれがあるため）
        var id = SafeId(configId);
        var subject = $"{_prefix} 取得が続けて失敗しています（設定 {id}）";
        var body = $"""
            設定「{id}」の同期が、{consecutiveFailures} 回続けて失敗しています。
            失敗が続く間、この通知は繰り返しません。成功に戻ったときに、復旧をお知らせします。

            管理画面の「同期設定」で、この設定の状態を確認してください。
            Google カレンダー・Pleasanter の認証情報や接続先、共有の設定が変わっていないかを確認します。

            このメールには、認証情報・URL・メールアドレスなどの詳細は含めていません。
            """;
        return SendAsync(subject, body, cancellationToken);
    }

    /// <inheritdoc />
    public Task NotifyRecoveredAsync(string configId, CancellationToken cancellationToken = default)
    {
        var id = SafeId(configId);
        var subject = $"{_prefix} 取得が復旧しました（設定 {id}）";
        var body = $"""
            設定「{id}」の同期が、成功に戻りました。対応は要りません。
            """;
        return SendAsync(subject, body, cancellationToken);
    }

    /// <summary>宛先ごとに 1 通送る（宛先同士のアドレスを、互いに見せない）。1 通が失敗しても、残りへは送る。</summary>
    private async Task SendAsync(string subject, string body, CancellationToken cancellationToken)
    {
        List<Exception>? failures = null;
        foreach (var to in recipients)
        {
            try
            {
                await transport.SendAsync(new OutgoingMail(to, subject, body, null, null, null), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                (failures ??= []).Add(ex);
            }
        }

        if (failures is not null)
        {
            // 呼び出し側（スケジューラ）が、通知の失敗として握りつぶす。例外の文言は、ここでは足さない
            throw new AggregateException(failures);
        }
    }

    /// <summary>ヘッダーと本文へ入れてよい形にする。</summary>
    internal static string SafeId(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "?";
        }

        var builder = new StringBuilder();
        foreach (var c in value.Length > MaxIdLength ? value[..MaxIdLength] : value)
        {
            builder.Append(c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '.' or '_' or '-' ? c : '?');
        }

        return builder.ToString();
    }

    private static string SanitizePrefix(string value)
    {
        var cleaned = new string([.. value.Where(c => !char.IsControl(c))]).Trim();
        return cleaned.Length > 64 ? cleaned[..64] : cleaned;
    }
}
