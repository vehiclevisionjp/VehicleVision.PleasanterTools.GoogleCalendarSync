using System.Security.Cryptography;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

/// <summary>
/// パスワードのハッシュ化（PBKDF2-HMAC-SHA256。.NET の標準ライブラリだけで、追加の依存はない）。
/// 保管の形式は <c>pbkdf2-sha256$反復回数$salt(base64)$hash(base64)</c>。パスワードそのものは、どこにも残さない。
/// </summary>
public sealed class PasswordHasher
{
    /// <summary>反復回数の既定（OWASP の推奨値 600,000 以上）。</summary>
    public const int DefaultIterations = 600_000;

    private const string Prefix = "pbkdf2-sha256";
    private const int SaltSize = 16;
    private const int HashSize = 32;

    /// <summary>保管された値の反復回数の上限（改ざんされた値で CPU を使い切らされないため）。</summary>
    private const int MaxIterations = 10_000_000;

    private readonly int _iterations;

    /// <summary>反復回数を指定して作る（試験では小さくして速くする）。</summary>
    public PasswordHasher(int iterations = DefaultIterations)
    {
        if (iterations < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(iterations));
        }

        _iterations = iterations;
    }

    /// <summary>ハッシュ化する。同じパスワードでも、毎回 salt が違うので、結果が違う。</summary>
    public string Hash(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, _iterations, HashAlgorithmName.SHA256, HashSize);
        return $"{Prefix}${_iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    /// <summary>照合する（定数時間の比較）。形式が壊れていれば <see langword="false"/>。</summary>
    public bool Verify(string password, string stored)
    {
        ArgumentNullException.ThrowIfNull(password);
        if (!TryParse(stored, out var iterations, out var salt, out var expected))
        {
            return false;
        }

        var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    /// <summary>
    /// 存在しないユーザーへのログインでも、実在するユーザーと同じだけ時間をかける（応答時間でユーザーの有無を探られないため）。
    /// </summary>
    public void SpendTime(string password) => _ = Hash(password);

    private static bool TryParse(string? stored, out int iterations, out byte[] salt, out byte[] hash)
    {
        iterations = 0;
        salt = [];
        hash = [];
        var parts = (stored ?? "").Split('$');
        if (parts.Length != 4 || parts[0] != Prefix || !int.TryParse(parts[1], out iterations) || iterations < 1 || iterations > MaxIterations)
        {
            return false;
        }

        try
        {
            salt = Convert.FromBase64String(parts[2]);
            hash = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }

        return salt.Length > 0 && hash.Length > 0;
    }
}
