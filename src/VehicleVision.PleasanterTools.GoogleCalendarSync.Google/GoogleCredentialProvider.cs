using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Calendar.v3;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Data;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Google;

/// <summary>
/// 設定ごとの Google の認証情報を返す。<b>認証の部分を差し替えられるようにするための境界</b>
/// （Calendar API の呼び出しは、この型だけに依存する）。
/// </summary>
public interface IGoogleCredentialProvider
{
    /// <summary>設定の Google の認証情報を返す。未登録・不正なら <see cref="GoogleCredentialException"/>。</summary>
    Task<GoogleCredential> GetCredentialAsync(string configId, CancellationToken cancellationToken = default);
}

/// <summary>設定ごとの鍵（JSON）の取得元。既定の実装は DB の暗号化した鍵を復号して返す（<see cref="SyncConfigKeySource"/>）。</summary>
public interface IGoogleKeySource
{
    /// <summary>鍵の JSON を返す。未登録なら <see langword="null"/>。</summary>
    Task<string?> GetKeyJsonAsync(string configId, CancellationToken cancellationToken = default);
}

/// <summary>鍵を DB から取る（<see cref="SyncConfigStore"/> が暗号化して保管し、ここで復号する）。</summary>
public sealed class SyncConfigKeySource(SyncConfigStore store) : IGoogleKeySource
{
    /// <inheritdoc />
    public Task<string?> GetKeyJsonAsync(string configId, CancellationToken cancellationToken = default) =>
        store.GetGoogleCredentialAsync(configId, cancellationToken);
}

/// <summary>認証情報を作れない。<b>メッセージに鍵の内容は入らない。</b></summary>
public sealed class GoogleCredentialException(string message) : Exception(message);

/// <summary>
/// サービスアカウントの鍵で、Google Calendar API を呼ぶ認証情報を作る。
/// </summary>
/// <remarks>
/// <para>
/// <b>特定の人の Google アカウントに依存しない。</b>ドメイン全体委任（<c>user</c> の代理）も OAuth の同意も使わない。
/// 対象の Google カレンダーを、サービスアカウントのメールアドレスへ「予定の変更」の権限で共有しておく。
/// </para>
/// <para>
/// スコープは <see cref="CalendarService.Scope.CalendarEvents"/>（予定の読み書き。カレンダー自体の設定は触れない）。
/// 鍵は復号したあと、この型の中の認証情報にだけ使い、<b>ファイル・ログ・例外へ出さない</b>。
/// アクセストークンの取得と更新は Google のライブラリが行う。同じ鍵の間は認証情報を使い回し、鍵が変われば作り直す
/// （キャッシュの照合には鍵の SHA-256 だけを持つ）。
/// </para>
/// <para>この認証情報でトークンを取る通信（Google への接続）は、単体テストでは確かめていない（Issue #9・#21 の実環境で確かめる）。</para>
/// </remarks>
public sealed class ServiceAccountCredentialProvider(IGoogleKeySource keySource) : IGoogleCredentialProvider
{
    /// <summary>要求するスコープ。</summary>
    public static readonly string[] Scopes = [CalendarService.Scope.CalendarEvents];

    private readonly ConcurrentDictionary<string, (string KeyHash, GoogleCredential Credential)> _cache = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public async Task<GoogleCredential> GetCredentialAsync(string configId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configId);

        var json = await keySource.GetKeyJsonAsync(configId, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(json))
        {
            _cache.TryRemove(configId, out _);
            throw new GoogleCredentialException($"設定 {configId} に Google の認証情報（サービスアカウントの鍵）が登録されていないか、復号できません。");
        }

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        if (_cache.TryGetValue(configId, out var cached) && cached.KeyHash == hash)
        {
            return cached.Credential;
        }

        if (!ServiceAccountKey.TryValidate(json, out _, out var error))
        {
            throw new GoogleCredentialException(error!);
        }

        GoogleCredential credential;
        try
        {
            credential = CredentialFactory.FromJson<ServiceAccountCredential>(json).ToGoogleCredential().CreateScoped(Scopes);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 鍵の解釈で何が投げられるかは Google のライブラリと鍵の形に依る（NotSupportedException など）。
            // 例外の文言に鍵の断片が入りうるので、型の名前だけを残す
            throw new GoogleCredentialException(
                $"サービスアカウントの鍵から認証情報を作れません（{ex.GetType().Name}）。秘密鍵が壊れていないか確認してください。");
        }

        _cache[configId] = (hash, credential);
        return credential;
    }
}
