using System.Security.Cryptography;
using System.Text;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

/// <summary>
/// TOTP(RFC 6238。HMAC-SHA1・30 秒・6 桁。認証アプリの標準)と、復旧コード(Issue #53)。.NET 標準ライブラリだけで、追加の依存はない。
/// </summary>
public static class Totp
{
    /// <summary>1 ステップの秒数。</summary>
    public const int PeriodSeconds = 30;

    /// <summary>コードの桁数。</summary>
    public const int Digits = 6;

    /// <summary>許容するステップのずれ(前後 1 ステップ = 約 ±30 秒。時計のずれを許す)。</summary>
    public const int Window = 1;

    /// <summary>秘密鍵の長さ(バイト。RFC 4226 の推奨 160 ビット)。</summary>
    public const int SecretBytes = 20;

    /// <summary>復旧コードの個数。</summary>
    public const int RecoveryCodeCount = 10;

    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>新しい秘密鍵(Base32。認証アプリへ渡す形)。</summary>
    public static string GenerateSecret() => Base32Encode(RandomNumberGenerator.GetBytes(SecretBytes));

    /// <summary>時刻に対応するステップ。</summary>
    public static long StepOf(DateTimeOffset time) => time.ToUnixTimeSeconds() / PeriodSeconds;

    /// <summary>あるステップのコード。</summary>
    public static string Code(string base32Secret, long step)
    {
        var key = Base32Decode(base32Secret);
        Span<byte> counter = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(counter, step);
        var hash = HMACSHA1.HashData(key, counter);
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % (int)Math.Pow(10, Digits)).ToString(new string('0', Digits), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// コードを検証する。前後 <see cref="Window"/> ステップまで許す。合えば、合ったステップ(再利用の拒否に使う)を返す。
    /// 桁数・数字以外は、計算せずに拒む。
    /// </summary>
    public static long? Verify(string base32Secret, string? code, DateTimeOffset now)
    {
        var text = (code ?? "").Replace(" ", "", StringComparison.Ordinal);
        if (text.Length != Digits || !text.All(char.IsAsciiDigit))
        {
            return null;
        }

        var current = StepOf(now);
        long? matched = null;
        for (var delta = -Window; delta <= Window; delta++)
        {
            // どのステップで合っても、全部を同じだけ計算する(早く返さない)
            var step = current + delta;
            var expected = Encoding.ASCII.GetBytes(Code(base32Secret, step));
            if (CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(text)))
            {
                matched = step;
            }
        }

        return matched;
    }

    /// <summary>認証アプリへ渡す URI(<c>otpauth://</c>。QR コードにする)。</summary>
    public static string ProvisioningUri(string issuer, string account, string base32Secret) =>
        $"otpauth://totp/{Uri.EscapeDataString(issuer)}:{Uri.EscapeDataString(account)}"
        + $"?secret={base32Secret}&issuer={Uri.EscapeDataString(issuer)}&algorithm=SHA1&digits={Digits}&period={PeriodSeconds}";

    /// <summary>復旧コードを作る(<c>XXXXX-XXXXX</c>。10 文字 = 50 ビット)。</summary>
    public static IReadOnlyList<string> GenerateRecoveryCodes(int count = RecoveryCodeCount) =>
        Enumerable.Range(0, count).Select(_ => NewRecoveryCode()).ToList();

    /// <summary>入力された復旧コードを、比較できる形へ(大文字・区切りや空白の除去)。形が違えば <see langword="null"/>。</summary>
    public static string? NormalizeRecoveryCode(string? input)
    {
        var text = new string((input ?? "").Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant();
        return text.Length == 10 && text.All(c => Base32Alphabet.Contains(c, StringComparison.Ordinal)) ? text : null;
    }

    /// <summary>
    /// 復旧コードの保管用のハッシュ(SHA-256)。乱数の 50 ビットなので、PBKDF2 のような遅い計算は要らない。
    /// 平文は保管せず、使うと消える。
    /// </summary>
    public static string HashRecoveryCode(string normalizedCode) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("googlecalendarsync:recovery:" + normalizedCode))).ToLowerInvariant();

    private static string NewRecoveryCode()
    {
        var chars = new char[10];
        var bytes = RandomNumberGenerator.GetBytes(10);
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = Base32Alphabet[bytes[i] & 31];
        }

        return new string(chars, 0, 5) + "-" + new string(chars, 5, 5);
    }

    /// <summary>Base32(RFC 4648。パディングなし)へ。</summary>
    public static string Base32Encode(ReadOnlySpan<byte> data)
    {
        var sb = new StringBuilder((data.Length * 8 + 4) / 5);
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                sb.Append(Base32Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }

        if (bits > 0)
        {
            sb.Append(Base32Alphabet[(buffer << (5 - bits)) & 31]);
        }

        return sb.ToString();
    }

    /// <summary>Base32 から戻す。不正な文字は <see cref="FormatException"/>。</summary>
    public static byte[] Base32Decode(string text)
    {
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in text.TrimEnd('=').ToUpperInvariant())
        {
            var value = Base32Alphabet.IndexOf(c, StringComparison.Ordinal);
            if (value < 0)
            {
                throw new FormatException("Base32 ではない文字があります。");
            }

            buffer = (buffer << 5) | value;
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)((buffer >> (bits - 8)) & 0xFF));
                bits -= 8;
            }
        }

        return [.. bytes];
    }
}
