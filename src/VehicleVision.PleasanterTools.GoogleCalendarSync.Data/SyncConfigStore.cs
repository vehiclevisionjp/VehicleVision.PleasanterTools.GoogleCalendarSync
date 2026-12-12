using Dapper;
using VehicleVision.PleasanterTools.Core.Security;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Data;

/// <summary>保管した設定 1 件。<b>認証情報（Google の鍵・Pleasanter の API キー）は含まない。</b></summary>
/// <param name="Settings">同期の設定。</param>
/// <param name="HasGoogleCredential">Google の認証情報が登録されているか。</param>
/// <param name="HasPleasanterApiKey">Pleasanter の API キーが登録されているか。</param>
/// <param name="PleasanterApiKeyHint">API キーの見分けのための末尾（短いキーは出さない）。</param>
/// <param name="IsEnabled">同期が有効か。</param>
/// <param name="CreatedAt">作成時刻。</param>
/// <param name="UpdatedAt">更新時刻。</param>
public sealed record SyncConfigRecord(
    SyncSettings Settings,
    bool HasGoogleCredential,
    bool HasPleasanterApiKey,
    string? PleasanterApiKeyHint,
    bool IsEnabled,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>設定の ID か Google カレンダーが、既にほかの設定にある。</summary>
public sealed class DuplicateSyncConfigException(string message) : InvalidOperationException(message);

/// <summary>
/// 同期の設定（<c>SyncConfigs</c>）と、暗号化した認証情報。
/// </summary>
/// <remarks>
/// <para>
/// <b>認証情報は <see cref="SecretProtector"/>（AES-256-GCM）で暗号化して保管し、設定の ID に束縛する。</b>
/// 別の設定の行へ暗号文を差し替えても復号できない。平文は DB・ログに置かない。
/// 一覧・取得が返す <see cref="SyncConfigRecord"/> に認証情報は含まない。
/// <b>鍵を失うと復号できない。</b> その場合は認証情報を登録し直す。
/// </para>
/// <para>
/// <b>同じ Google カレンダーを複数の設定に入れさせない</b>（<c>GoogleCalendarKey</c> の一意索引）。大文字小文字は区別しない。
/// <b>登録後に、Google カレンダーと Pleasanter のサイトは変えられない</b>（ID 対応表と <c>syncToken</c> が合わなくなる）。作り直す。
/// </para>
/// </remarks>
public sealed class SyncConfigStore(IDbConnectionFactory connections, SecretProtector protector, TimeProvider? time = null)
{
    private const string SelectColumns =
        "SELECT [Id], [SettingsJson], [GoogleCredentialCipher], [PleasanterApiKeyCipher], [PleasanterApiKeyHint], "
        + "[IsEnabled], [CreatedAt], [UpdatedAt] FROM [SyncConfigs]";

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    private string Sql(string sql) => SqlDialect.Format(connections.Provider, sql);

    /// <summary>Google の認証情報を暗号文に束縛する文脈。</summary>
    internal static string GoogleCredentialContext(string configId) => $"googlecalendarsync:config:{configId}:google-credential";

    /// <summary>Pleasanter の API キーを暗号文に束縛する文脈。</summary>
    internal static string PleasanterApiKeyContext(string configId) => $"googlecalendarsync:config:{configId}:pleasanter-api-key";

    /// <summary>見分けるための末尾。短い API キーは末尾を出さない。</summary>
    internal static string? HintOf(string? apiKey) =>
        string.IsNullOrEmpty(apiKey) ? null : (apiKey.Length >= 16 ? apiKey[^4..] : string.Empty);

    /// <summary>
    /// 設定を作る。内容は <see cref="SyncSettingsValidator"/> で検証し、問題があれば <see cref="ArgumentException"/>。
    /// 同期の状態（<c>SyncStates</c>）の行も同時に作る。
    /// </summary>
    public async Task<SyncConfigRecord> CreateAsync(
        SyncSettings settings,
        string? googleCredential = null,
        string? pleasanterApiKey = null,
        CancellationToken cancellationToken = default)
    {
        Validate(settings);
        var now = _time.GetUtcNow();
        var calendarKey = CalendarKeyOf(settings);

        await using var connection = connections.Create();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var duplicate = await connection.QueryFirstOrDefaultAsync<string>(new CommandDefinition(
            Sql("SELECT [Id] FROM [SyncConfigs] WHERE [Id] = @Id OR [GoogleCalendarKey] = @CalendarKey"),
            new { settings.Id, CalendarKey = calendarKey }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        if (duplicate is not null)
        {
            throw new DuplicateSyncConfigException(
                "設定の ID、または同じ Google カレンダーが、既にほかの設定にあります。1 つのカレンダーは 1 つの設定にしてください。");
        }

        await connection.ExecuteAsync(new CommandDefinition(
            Sql("INSERT INTO [SyncConfigs] ([Id], [SettingsJson], [GoogleCalendarKey], [GoogleCredentialCipher], "
                + "[PleasanterApiKeyCipher], [PleasanterApiKeyHint], [IsEnabled], [CreatedAt], [UpdatedAt]) "
                + "VALUES (@Id, @SettingsJson, @CalendarKey, @GoogleCredentialCipher, @PleasanterApiKeyCipher, "
                + "@PleasanterApiKeyHint, 1, @Now, @Now)"),
            new
            {
                settings.Id,
                SettingsJson = SyncSettingsJson.Serialize(settings),
                CalendarKey = calendarKey,
                GoogleCredentialCipher = Protect(googleCredential, GoogleCredentialContext(settings.Id)),
                PleasanterApiKeyCipher = Protect(pleasanterApiKey, PleasanterApiKeyContext(settings.Id)),
                PleasanterApiKeyHint = HintOf(pleasanterApiKey),
                Now = DbTime.ForDb(now.UtcDateTime),
            },
            transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);

        await connection.ExecuteAsync(new CommandDefinition(
            Sql("INSERT INTO [SyncStates] ([ConfigId], [ConsecutiveFailures]) VALUES (@Id, 0)"),
            new { settings.Id }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return (await GetAsync(settings.Id, cancellationToken).ConfigureAwait(false))!;
    }

    /// <summary>設定を引く。</summary>
    public async Task<SyncConfigRecord?> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        await using var connection = connections.Create();
        var row = await connection.QuerySingleOrDefaultAsync<Row>(new CommandDefinition(
            Sql($"{SelectColumns} WHERE [Id] = @Id"), new { Id = id }, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return row?.ToRecord();
    }

    /// <summary>設定を作った順に返す。</summary>
    public async Task<IReadOnlyList<SyncConfigRecord>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = connections.Create();
        var rows = await connection.QueryAsync<Row>(new CommandDefinition(
            Sql($"{SelectColumns} ORDER BY [CreatedAt], [Id]"), cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.Select(r => r.ToRecord()).ToList();
    }

    /// <summary>
    /// 設定の内容を更新する。<b>Google カレンダーと Pleasanter のサイトは変えられない</b>（<see cref="InvalidOperationException"/>）。
    /// 認証情報は触らない（<see cref="SetCredentialsAsync"/>）。
    /// </summary>
    /// <returns>設定が見つかって更新したか。</returns>
    public async Task<bool> UpdateAsync(SyncSettings settings, CancellationToken cancellationToken = default)
    {
        Validate(settings);
        var current = await GetAsync(settings.Id, cancellationToken).ConfigureAwait(false);
        if (current is null)
        {
            return false;
        }

        if (!string.Equals(CalendarKeyOf(current.Settings), CalendarKeyOf(settings), StringComparison.Ordinal)
            || current.Settings.SiteId != settings.SiteId)
        {
            throw new InvalidOperationException(
                "登録後に、Google カレンダーと Pleasanter のサイトは変えられません（対応表と syncToken が合わなくなります）。設定を作り直してください。");
        }

        await using var connection = connections.Create();
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            Sql("UPDATE [SyncConfigs] SET [SettingsJson] = @SettingsJson, [UpdatedAt] = @Now WHERE [Id] = @Id"),
            new { settings.Id, SettingsJson = SyncSettingsJson.Serialize(settings), Now = DbTime.ForDb(_time.GetUtcNow().UtcDateTime) },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return affected > 0;
    }

    /// <summary>同期の有効・無効を切り替える。</summary>
    public async Task<bool> SetEnabledAsync(string id, bool enabled, CancellationToken cancellationToken = default)
    {
        await using var connection = connections.Create();
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            Sql("UPDATE [SyncConfigs] SET [IsEnabled] = @IsEnabled, [UpdatedAt] = @Now WHERE [Id] = @Id"),
            new { Id = id, IsEnabled = enabled ? 1 : 0, Now = DbTime.ForDb(_time.GetUtcNow().UtcDateTime) },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return affected > 0;
    }

    /// <summary>
    /// 認証情報を登録し直す。<see langword="null"/> の項目は変えない。
    /// </summary>
    public async Task<bool> SetCredentialsAsync(
        string id, string? googleCredential, string? pleasanterApiKey, CancellationToken cancellationToken = default)
    {
        await using var connection = connections.Create();
        var affected = 0;
        if (googleCredential is not null)
        {
            affected += await connection.ExecuteAsync(new CommandDefinition(
                Sql("UPDATE [SyncConfigs] SET [GoogleCredentialCipher] = @Cipher, [UpdatedAt] = @Now WHERE [Id] = @Id"),
                new { Id = id, Cipher = Protect(googleCredential, GoogleCredentialContext(id)), Now = DbTime.ForDb(_time.GetUtcNow().UtcDateTime) },
                cancellationToken: cancellationToken)).ConfigureAwait(false);
        }

        if (pleasanterApiKey is not null)
        {
            affected += await connection.ExecuteAsync(new CommandDefinition(
                Sql("UPDATE [SyncConfigs] SET [PleasanterApiKeyCipher] = @Cipher, [PleasanterApiKeyHint] = @Hint, [UpdatedAt] = @Now WHERE [Id] = @Id"),
                new
                {
                    Id = id,
                    Cipher = Protect(pleasanterApiKey, PleasanterApiKeyContext(id)),
                    Hint = HintOf(pleasanterApiKey),
                    Now = DbTime.ForDb(_time.GetUtcNow().UtcDateTime),
                },
                cancellationToken: cancellationToken)).ConfigureAwait(false);
        }

        return affected > 0;
    }

    /// <summary>Google の認証情報を復号して返す。未登録、または復号できなければ <see langword="null"/>。</summary>
    public Task<string?> GetGoogleCredentialAsync(string id, CancellationToken cancellationToken = default) =>
        GetSecretAsync(id, "GoogleCredentialCipher", GoogleCredentialContext(id), cancellationToken);

    /// <summary>Pleasanter の API キーを復号して返す。未登録、または復号できなければ <see langword="null"/>。</summary>
    public Task<string?> GetPleasanterApiKeyAsync(string id, CancellationToken cancellationToken = default) =>
        GetSecretAsync(id, "PleasanterApiKeyCipher", PleasanterApiKeyContext(id), cancellationToken);

    /// <summary>設定を消す。同期の状態・対応表・通知のチャンネルも、外部キーの連鎖で消える。</summary>
    public async Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        await using var connection = connections.Create();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // SQLite は接続ごとに外部キーを有効にしないと連鎖しない。RDBMS によらず、明示的に子から消す
        foreach (var table in new[] { "EventLinks", "WatchChannels", "SyncStates" })
        {
            await connection.ExecuteAsync(new CommandDefinition(
                Sql($"DELETE FROM [{table}] WHERE [ConfigId] = @Id"),
                new { Id = id }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        }

        var affected = await connection.ExecuteAsync(new CommandDefinition(
            Sql("DELETE FROM [SyncConfigs] WHERE [Id] = @Id"), new { Id = id }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return affected > 0;
    }

    private async Task<string?> GetSecretAsync(string id, string column, string context, CancellationToken cancellationToken)
    {
        await using var connection = connections.Create();
        var cipher = await connection.QuerySingleOrDefaultAsync<string?>(new CommandDefinition(
            Sql($"SELECT [{column}] FROM [SyncConfigs] WHERE [Id] = @Id"), new { Id = id }, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return protector.Unprotect(cipher, context);
    }

    private string? Protect(string? plaintext, string context) =>
        string.IsNullOrEmpty(plaintext) ? null : protector.Protect(plaintext, context);

    private static string CalendarKeyOf(SyncSettings settings) => settings.GoogleCalendarId.Trim().ToLowerInvariant();

    private static void Validate(SyncSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var errors = SyncSettingsValidator.Validate(settings);
        if (errors.Count > 0)
        {
            var text = string.Join(" / ", errors.Select(e => $"{e.Path}: {e.Message}"));
            throw new ArgumentException($"設定が不正です。{text}", nameof(settings));
        }
    }

    private sealed class Row
    {
        public string Id { get; set; } = "";
        public string SettingsJson { get; set; } = "";
        public string? GoogleCredentialCipher { get; set; }
        public string? PleasanterApiKeyCipher { get; set; }
        public string? PleasanterApiKeyHint { get; set; }
        public int IsEnabled { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }

        public SyncConfigRecord ToRecord() => new(
            SyncSettingsJson.Parse(SettingsJson),
            !string.IsNullOrEmpty(GoogleCredentialCipher),
            !string.IsNullOrEmpty(PleasanterApiKeyCipher),
            PleasanterApiKeyHint,
            IsEnabled != 0,
            new DateTimeOffset(DbTime.AsUtc(CreatedAt), TimeSpan.Zero),
            new DateTimeOffset(DbTime.AsUtc(UpdatedAt), TimeSpan.Zero));
    }
}
