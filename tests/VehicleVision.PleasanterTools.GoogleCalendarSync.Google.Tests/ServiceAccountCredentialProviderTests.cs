using System.Security.Cryptography;
using System.Text.Json;
using Google.Apis.Auth.OAuth2;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Google;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Google.Tests;

public sealed class ServiceAccountCredentialProviderTests
{
    private const string Email = "sync-bot@example-project.iam.gserviceaccount.com";

    /// <summary>テストのたびに作る使い捨ての鍵。実在の鍵・秘密は含まない。</summary>
    private static string NewKeyJson(string email = Email, string type = "service_account", string? privateKey = null)
    {
        privateKey ??= RSA.Create(2048).ExportPkcs8PrivateKeyPem();
        return JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["type"] = type,
            ["project_id"] = "example-project",
            ["private_key_id"] = "0123456789abcdef",
            ["private_key"] = privateKey,
            ["client_email"] = email,
            ["client_id"] = "1234567890",
            ["token_uri"] = "https://oauth2.googleapis.com/token",
        });
    }

    private sealed class FakeKeySource(Func<string, string?> lookup) : IGoogleKeySource
    {
        public int Calls { get; private set; }

        public Task<string?> GetKeyJsonAsync(string configId, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(lookup(configId));
        }
    }

    [Fact]
    public void 正しい鍵は通り_メールとプロジェクトだけを返す()
    {
        var json = NewKeyJson();

        Assert.True(ServiceAccountKey.TryValidate(json, out var info, out var error));

        Assert.Null(error);
        Assert.Equal(Email, info!.ClientEmail);
        Assert.Equal("example-project", info.ProjectId);
        Assert.DoesNotContain("PRIVATE KEY", info.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("[1,2]")]
    [InlineData("{\"type\":\"service_account\"")]
    [InlineData("not json")]
    public void 空や壊れたJSONは拒否する(string? json)
    {
        Assert.False(ServiceAccountKey.TryValidate(json, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Theory]
    [InlineData("authorized_user")]
    [InlineData("external_account")]
    [InlineData("impersonated_service_account")]
    public void OAuthの資格情報などサービスアカウント以外は拒否する(string type)
    {
        Assert.False(ServiceAccountKey.TryValidate(NewKeyJson(type: type), out _, out var error));
        Assert.Contains("サービスアカウント", error, StringComparison.Ordinal);
    }

    [Fact]
    public void typeが無い鍵_メールが不正_PEMでない秘密鍵は拒否する()
    {
        Assert.False(ServiceAccountKey.TryValidate("""{"client_email":"a@b","private_key":"x"}""", out _, out _));
        Assert.False(ServiceAccountKey.TryValidate(NewKeyJson(email: "no-at-sign"), out _, out _));
        Assert.False(ServiceAccountKey.TryValidate(NewKeyJson(privateKey: "not a pem"), out _, out _));
    }

    [Fact]
    public void エラーの文言に鍵の内容もメールも含めない()
    {
        var pem = RSA.Create(2048).ExportPkcs8PrivateKeyPem();
        var body = pem.Split('\n')[1];
        var inputs = new[]
        {
            NewKeyJson(type: "authorized_user", privateKey: pem),
            NewKeyJson(email: "secret-name-without-at", privateKey: pem),
            NewKeyJson(privateKey: "BROKEN-" + body),
            "{\"private_key\":\"" + body + "\"",
        };

        foreach (var json in inputs)
        {
            ServiceAccountKey.TryValidate(json, out _, out var error);
            Assert.DoesNotContain(body, error, StringComparison.Ordinal);
            Assert.DoesNotContain("secret-name-without-at", error, StringComparison.Ordinal);
            Assert.DoesNotContain(Email, error, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task 認証情報はカレンダーの予定のスコープで作り_サービスアカウント本人として動く()
    {
        var provider = new ServiceAccountCredentialProvider(new FakeKeySource(_ => NewKeyJson()));

        var credential = await provider.GetCredentialAsync("cfg1");

        Assert.False(credential.IsCreateScopedRequired);
        var account = Assert.IsType<ServiceAccountCredential>(credential.UnderlyingCredential);
        Assert.Equal(Email, account.Id);
        Assert.Equal(["https://www.googleapis.com/auth/calendar.events"], account.Scopes);
        // 人の代理（ドメイン全体委任）はしない
        Assert.Null(account.User);
    }

    [Fact]
    public async Task 同じ鍵の間は使い回し_鍵が変われば作り直す()
    {
        var current = NewKeyJson();
        var provider = new ServiceAccountCredentialProvider(new FakeKeySource(_ => current));

        var first = await provider.GetCredentialAsync("cfg1");
        var again = await provider.GetCredentialAsync("cfg1");
        current = NewKeyJson(email: "other-bot@example-project.iam.gserviceaccount.com");
        var rotated = await provider.GetCredentialAsync("cfg1");

        Assert.Same(first, again);
        Assert.NotSame(first, rotated);
        Assert.Equal("other-bot@example-project.iam.gserviceaccount.com", ((ServiceAccountCredential)rotated.UnderlyingCredential).Id);
    }

    [Fact]
    public async Task 設定が違えば別の認証情報()
    {
        var provider = new ServiceAccountCredentialProvider(new FakeKeySource(_ => NewKeyJson()));

        Assert.NotSame(await provider.GetCredentialAsync("a"), await provider.GetCredentialAsync("b"));
    }

    [Fact]
    public async Task 未登録なら例外_キャッシュも捨てる()
    {
        string? key = NewKeyJson();
        var provider = new ServiceAccountCredentialProvider(new FakeKeySource(_ => key));
        await provider.GetCredentialAsync("cfg1");
        key = null;

        var ex = await Assert.ThrowsAsync<GoogleCredentialException>(() => provider.GetCredentialAsync("cfg1"));

        Assert.Contains("cfg1", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 壊れた秘密鍵の例外に鍵の内容は含まない()
    {
        // PEM の枠はあるが、中身が鍵として読めない
        var broken = "-----BEGIN PRIVATE KEY-----\nQUJDREVGR0hJSktMTU5PUFFSU1RVVldYWVo=\n-----END PRIVATE KEY-----\n";
        var provider = new ServiceAccountCredentialProvider(new FakeKeySource(_ => NewKeyJson(privateKey: broken)));

        var ex = await Assert.ThrowsAsync<GoogleCredentialException>(() => provider.GetCredentialAsync("cfg1"));

        Assert.DoesNotContain("QUJDREVGR0hJSktMTU5PUFFSU1RVVldYWVo", ex.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Email, ex.ToString(), StringComparison.Ordinal);
    }
}
