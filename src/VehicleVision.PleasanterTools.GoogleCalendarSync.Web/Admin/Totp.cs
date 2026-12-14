using VehicleVision.PleasanterTools.Core.Web;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

/// <summary>
/// TOTP(RFC 6238。HMAC-SHA1・30 秒・6 桁。認証アプリの標準)と復旧コード(Issue #53・#58)。
/// <b>計算は共通部品 <c>Core.Web</c> の <see cref="TotpService"/> と <see cref="RecoveryCode"/> に任せる</b>(コピーしない)。
/// ここは、本ツールの管理者の流れ(ステップの再利用の拒否・保管の形)へつなぐ薄い層。
/// </summary>
public static class Totp
{
    /// <summary>復旧コードの個数。</summary>
    public static int RecoveryCodeCount => RecoveryCode.Count;

    private static readonly TotpService Service = new();

    /// <summary>新しい秘密鍵(Base32。認証アプリへ渡す形)。</summary>
    public static string GenerateSecret() => Service.GenerateSecret();

    /// <summary>
    /// コードを確かめ、合えば、そのコードのステップを返す(合わなければ <see langword="null"/>)。
    /// 前後 1 ステップ(約 ±30 秒)の時計のずれを許す。<b>同じステップの再利用の拒否は呼び出し側</b>(<c>TryUseTotpStepAsync</c>)。
    /// </summary>
    public static long? Verify(string secret, string? code, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        var (valid, step) = Service.Verify(secret, code, now.UtcDateTime);
        return valid ? step : null;
    }

    /// <summary>認証アプリへ渡す <c>otpauth://</c> の URI。</summary>
    public static string ProvisioningUri(string issuer, string account, string secret) => Service.BuildUri(issuer, account, secret);

    /// <summary>新しい復旧コード(<c>XXXXX-XXXXX</c>)。</summary>
    public static IReadOnlyList<string> GenerateRecoveryCodes() => RecoveryCode.Generate();

    /// <summary>保管する形(salt 付きの遅いハッシュ。同じコードでも毎回違う値になる)。</summary>
    public static string HashRecoveryCode(string code) => RecoveryCode.Hash(code);

    /// <summary>入力された復旧コードが、保管されたハッシュのどれかに合うか。合うものがあれば、そのハッシュを返す。</summary>
    public static string? FindRecoveryHash(string? code, IEnumerable<string> storedHashes)
    {
        // 長すぎる入力は、ハッシュの計算に入れない(照合は保管の個数だけ遅い計算をするため)
        if (string.IsNullOrWhiteSpace(code) || code.Length > 32)
        {
            return null;
        }

        var normalized = RecoveryCode.Normalize(code);
        foreach (var stored in storedHashes)
        {
            if (RecoveryCode.Verify(normalized, stored))
            {
                return stored;
            }
        }

        return null;
    }
}
