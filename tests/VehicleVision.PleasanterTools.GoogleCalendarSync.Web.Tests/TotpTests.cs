using System.Text;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Tests;

/// <summary>TOTP と復旧コード(Issue #53)。RFC 6238 付録 B の試験値と、時刻のずれ・形の不正を確かめる。</summary>
public sealed class TotpTests
{
    // RFC 6238 付録 B の SHA-1 の秘密鍵 "12345678901234567890"(ASCII)。8 桁の値の下 6 桁が、6 桁のコード
    private static readonly string RfcSecret = Totp.Base32Encode(Encoding.ASCII.GetBytes("12345678901234567890"));

    [Theory]
    [InlineData(59L, "287082")]
    [InlineData(1111111109L, "081804")]
    [InlineData(1111111111L, "050471")]
    [InlineData(1234567890L, "005924")]
    [InlineData(2000000000L, "279037")]
    [InlineData(20000000000L, "353130")]
    public void RFC6238の試験値と一致する(long unixSeconds, string expected) =>
        Assert.Equal(expected, Totp.Code(RfcSecret, Totp.StepOf(DateTimeOffset.FromUnixTimeSeconds(unixSeconds))));

    [Fact]
    public void Base32は往復でき_不正な文字は拒む()
    {
        var data = new byte[] { 0, 1, 2, 250, 251, 252, 253, 254, 255, 9, 8 };
        Assert.Equal(data, Totp.Base32Decode(Totp.Base32Encode(data)));
        Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", RfcSecret);
        Assert.Throws<FormatException>(() => Totp.Base32Decode("AB1!"));
    }

    [Fact]
    public void 前後1ステップのずれは許し_それより離れたら拒む()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        var step = Totp.StepOf(now);
        Assert.Equal(step, Totp.Verify(RfcSecret, Totp.Code(RfcSecret, step), now));
        Assert.Equal(step - 1, Totp.Verify(RfcSecret, Totp.Code(RfcSecret, step - 1), now));
        Assert.Equal(step + 1, Totp.Verify(RfcSecret, Totp.Code(RfcSecret, step + 1), now));
        Assert.Null(Totp.Verify(RfcSecret, Totp.Code(RfcSecret, step - 2), now));
        Assert.Null(Totp.Verify(RfcSecret, Totp.Code(RfcSecret, step + 2), now));
    }

    [Theory]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("12345a")]
    [InlineData("１２３４５６")]
    public void 形が違うコードは拒む(string code) =>
        Assert.Null(Totp.Verify(RfcSecret, code, DateTimeOffset.FromUnixTimeSeconds(59)));

    [Fact]
    public void 空白の入ったコードは通す()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(59);
        Assert.NotNull(Totp.Verify(RfcSecret, "287 082", now));
    }

    [Fact]
    public void 秘密鍵は毎回違い_URIは認証アプリの形()
    {
        var a = Totp.GenerateSecret();
        Assert.NotEqual(a, Totp.GenerateSecret());
        Assert.Equal(32, a.Length);
        var uri = Totp.ProvisioningUri("Google Calendar Sync", "admin@x", a);
        Assert.StartsWith("otpauth://totp/Google%20Calendar%20Sync:admin%40x?secret=" + a, uri, StringComparison.Ordinal);
        Assert.Contains("digits=6&period=30", uri, StringComparison.Ordinal);
    }

    [Fact]
    public void 復旧コードは10個で重複せず_正規化とハッシュで引ける()
    {
        var codes = Totp.GenerateRecoveryCodes();
        Assert.Equal(10, codes.Count);
        Assert.Equal(10, codes.Distinct().Count());
        foreach (var code in codes)
        {
            Assert.Matches("^[A-Z2-7]{5}-[A-Z2-7]{5}$", code);
            var normalized = Totp.NormalizeRecoveryCode(code.ToLowerInvariant().Replace("-", " ", StringComparison.Ordinal));
            Assert.Equal(code.Replace("-", "", StringComparison.Ordinal), normalized);
            Assert.DoesNotContain(code, Totp.HashRecoveryCode(normalized!), StringComparison.Ordinal);
        }

        Assert.Null(Totp.NormalizeRecoveryCode("short"));
        Assert.Null(Totp.NormalizeRecoveryCode("AAAAA-1AAAA"));
        Assert.NotEqual(Totp.HashRecoveryCode("AAAAAAAAAA"), Totp.HashRecoveryCode("AAAAAAAAAB"));
    }
}
