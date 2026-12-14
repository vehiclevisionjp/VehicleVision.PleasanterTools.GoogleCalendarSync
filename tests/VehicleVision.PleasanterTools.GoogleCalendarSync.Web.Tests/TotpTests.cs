using OtpBase32 = OtpNet.Base32Encoding;
using OtpTotp = OtpNet.Totp;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Tests;

/// <summary>
/// TOTP と復旧コード（Issue #53・#58）。計算は共通部品 <c>Core.Web</c> に任せているので、ここは<b>本ツールが前提にする性質</b>
/// （RFC 6238 付録 B の値・前後 1 ステップだけ許す・形が違うコードを拒む・復旧コードの保管の形）の契約試験。
/// コードの生成は、実装とは別の部品（Otp.NET）を使う。
/// </summary>
public sealed class TotpTests
{
    /// <summary>RFC 6238 付録 B の鍵（ASCII の <c>12345678901234567890</c>）の Base32。</summary>
    private const string RfcSecret = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";

    /// <summary>その時刻のステップのコード（実装とは別の部品で作る）。</summary>
    internal static string CodeAt(string base32Secret, DateTimeOffset time) =>
        new OtpTotp(OtpBase32.ToBytes(base32Secret)).ComputeTotp(time.UtcDateTime);

    [Theory]
    [InlineData(59L, "287082")]
    [InlineData(1111111109L, "081804")]
    [InlineData(1111111111L, "050471")]
    [InlineData(1234567890L, "005924")]
    [InlineData(2000000000L, "279037")]
    [InlineData(20000000000L, "353130")]
    public void RFC6238付録Bの値を受け付け_ステップを返す(long unixSeconds, string expected)
    {
        var time = DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
        Assert.Equal(unixSeconds / 30, Totp.Verify(RfcSecret, expected, time));
        Assert.Equal(expected, CodeAt(RfcSecret, time));
    }

    [Fact]
    public void 前後1ステップだけ許し_2ステップ離れたコードは拒む()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_015);
        var step = now.ToUnixTimeSeconds() / 30;
        Assert.Equal(step, Totp.Verify(RfcSecret, CodeAt(RfcSecret, now), now));
        Assert.Equal(step - 1, Totp.Verify(RfcSecret, CodeAt(RfcSecret, now.AddSeconds(-30)), now));
        Assert.Equal(step + 1, Totp.Verify(RfcSecret, CodeAt(RfcSecret, now.AddSeconds(30)), now));
        Assert.Null(Totp.Verify(RfcSecret, CodeAt(RfcSecret, now.AddSeconds(-60)), now));
        Assert.Null(Totp.Verify(RfcSecret, CodeAt(RfcSecret, now.AddSeconds(60)), now));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("12345a")]
    [InlineData("１２３４５６")]
    public void 形が違うコードは拒む(string code) =>
        Assert.Null(Totp.Verify(RfcSecret, code, DateTimeOffset.FromUnixTimeSeconds(59)));

    [Fact]
    public void コードが無い_空白の入ったコードの扱い()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(59);
        Assert.Null(Totp.Verify(RfcSecret, null, now));
        Assert.NotNull(Totp.Verify(RfcSecret, "287 082", now));
    }

    [Fact]
    public void 秘密鍵は毎回違い_URIは認証アプリの形()
    {
        var a = Totp.GenerateSecret();
        Assert.NotEqual(a, Totp.GenerateSecret());
        Assert.Equal(32, a.Length);
        Assert.Equal(20, OtpBase32.ToBytes(a).Length);
        var uri = Totp.ProvisioningUri("Google Calendar Sync", "admin@x", a);
        Assert.StartsWith("otpauth://totp/", uri, StringComparison.Ordinal);
        Assert.Contains("secret=" + a, uri, StringComparison.Ordinal);
        Assert.Contains("algorithm=SHA1", uri, StringComparison.Ordinal);
        Assert.Contains("digits=6", uri, StringComparison.Ordinal);
        Assert.Contains("period=30", uri, StringComparison.Ordinal);
    }

    [Fact]
    public void 復旧コードは10個で重複せず_保管は平文を含まず_入力の揺れを許す()
    {
        var codes = Totp.GenerateRecoveryCodes();
        Assert.Equal(10, Totp.RecoveryCodeCount);
        Assert.Equal(10, codes.Count);
        Assert.Equal(10, codes.Distinct().Count());
        Assert.All(codes, code => Assert.Matches("^[A-Z2-9]{5}-[A-Z2-9]{5}$", code));

        var hashes = codes.Select(Totp.HashRecoveryCode).ToList();
        Assert.Equal(10, hashes.Distinct().Count());
        foreach (var code in codes)
        {
            Assert.DoesNotContain(hashes, hash => hash.Contains(code.Replace("-", "", StringComparison.Ordinal), StringComparison.Ordinal));
        }

        // 小文字・ハイフン無し・空白でも、保管のハッシュに合う。別のコードや長すぎる入力は合わない
        var target = codes[3];
        Assert.Equal(hashes[3], Totp.FindRecoveryHash(target.ToLowerInvariant().Replace("-", "", StringComparison.Ordinal), hashes));
        Assert.Equal(hashes[3], Totp.FindRecoveryHash(target.Replace("-", " ", StringComparison.Ordinal), hashes));
        Assert.Null(Totp.FindRecoveryHash("AAAAA-AAAAA", hashes));
        Assert.Null(Totp.FindRecoveryHash(new string('A', 500), hashes));
        Assert.Null(Totp.FindRecoveryHash("", hashes));
        Assert.Null(Totp.FindRecoveryHash(null, hashes));
        Assert.Null(Totp.FindRecoveryHash(target, []));
    }
}
