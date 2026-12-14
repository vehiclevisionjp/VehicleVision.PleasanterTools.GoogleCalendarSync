namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

/// <summary>パスワードの方針。長さを重視し（NIST SP 800-63B）、文字種の強制はしない。</summary>
public static class PasswordPolicy
{
    /// <summary>最小の長さ。</summary>
    public const int MinLength = 12;

    /// <summary>最大の長さ（ハッシュ計算の負荷を抑える）。</summary>
    public const int MaxLength = 128;

    /// <summary>方針に合わなければ、理由（利用者へ見せてよい文）を返す。合えば <see langword="null"/>。</summary>
    public static string? Check(string? password, string? loginId)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinLength)
        {
            return $"パスワードは {MinLength} 文字以上にしてください。";
        }

        if (password.Length > MaxLength)
        {
            return $"パスワードは {MaxLength} 文字以下にしてください。";
        }

        if (password.Distinct().Count() < 4)
        {
            return "同じ文字の繰り返しは使えません。";
        }

        if (!string.IsNullOrEmpty(loginId) && password.Contains(loginId, StringComparison.OrdinalIgnoreCase))
        {
            return "パスワードにログイン ID を含めないでください。";
        }

        return null;
    }
}
