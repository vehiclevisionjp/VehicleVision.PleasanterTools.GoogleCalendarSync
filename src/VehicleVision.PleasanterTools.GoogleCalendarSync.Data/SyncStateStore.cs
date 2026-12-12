using Dapper;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Data;

/// <summary>設定ごとの同期の状態。</summary>
/// <param name="ConfigId">設定の ID。</param>
/// <param name="GoogleSyncToken">Google の <c>syncToken</c>。<see langword="null"/> なら、次は全件取得する。</param>
/// <param name="LastGoogleSyncAt">Google から最後に取得した時刻。</param>
/// <param name="LastPleasanterUpdated">Pleasanter の差分取得の起点（最後に見た <c>Updated</c>）。秒未満は保持しない。</param>
/// <param name="LastPleasanterSyncAt">Pleasanter から最後に取得した時刻。</param>
/// <param name="LastStatus">最後の結果（<c>ok</c> / <c>error</c>）。</param>
/// <param name="LastMessage">最後の結果の説明。秘密情報は入れない。</param>
/// <param name="ConsecutiveFailures">連続した失敗の回数。</param>
public sealed record SyncState(
    string ConfigId,
    string? GoogleSyncToken,
    DateTimeOffset? LastGoogleSyncAt,
    DateTimeOffset? LastPleasanterUpdated,
    DateTimeOffset? LastPleasanterSyncAt,
    string? LastStatus,
    string? LastMessage,
    int ConsecutiveFailures);

/// <summary>
/// 設定ごとの同期の状態（<c>SyncStates</c>）。行は設定を作るときに <see cref="SyncConfigStore"/> が作る。
/// </summary>
public sealed class SyncStateStore(IDbConnectionFactory connections, TimeProvider? time = null)
{
    /// <summary>説明の最大の長さ。超えた分は切る。</summary>
    public const int MaxMessageLength = 500;

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    private string Sql(string sql) => SqlDialect.Format(connections.Provider, sql);

    /// <summary>状態を引く。設定が無ければ <see langword="null"/>。</summary>
    public async Task<SyncState?> GetAsync(string configId, CancellationToken cancellationToken = default)
    {
        await using var connection = connections.Create();
        var row = await connection.QuerySingleOrDefaultAsync<Row>(new CommandDefinition(
            Sql("SELECT [ConfigId], [GoogleSyncToken], [LastGoogleSyncAt], [LastPleasanterUpdated], [LastPleasanterSyncAt], "
                + "[LastStatus], [LastMessage], [ConsecutiveFailures] FROM [SyncStates] WHERE [ConfigId] = @ConfigId"),
            new { ConfigId = configId }, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return row?.ToModel();
    }

    /// <summary>Google の <c>syncToken</c> を保存し、取得した時刻を記録する。</summary>
    public Task<bool> SaveGoogleSyncTokenAsync(string configId, string syncToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(syncToken);
        return ExecuteAsync(
            "UPDATE [SyncStates] SET [GoogleSyncToken] = @Token, [LastGoogleSyncAt] = @Now WHERE [ConfigId] = @ConfigId",
            new { ConfigId = configId, Token = syncToken, Now = Now() }, cancellationToken);
    }

    /// <summary><c>syncToken</c> を捨てる（<c>410 Gone</c> のとき。次は全件取得する）。</summary>
    public Task<bool> ClearGoogleSyncTokenAsync(string configId, CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            "UPDATE [SyncStates] SET [GoogleSyncToken] = NULL WHERE [ConfigId] = @ConfigId",
            new { ConfigId = configId }, cancellationToken);

    /// <summary>Pleasanter の差分取得の起点を保存し、取得した時刻を記録する。</summary>
    public Task<bool> SavePleasanterCursorAsync(string configId, DateTimeOffset updated, CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            "UPDATE [SyncStates] SET [LastPleasanterUpdated] = @Updated, [LastPleasanterSyncAt] = @Now WHERE [ConfigId] = @ConfigId",
            new { ConfigId = configId, Updated = DbTime.ForDb(updated.UtcDateTime), Now = Now() }, cancellationToken);

    /// <summary>成功を記録する。連続した失敗の回数を 0 に戻す。</summary>
    public Task<bool> RecordSuccessAsync(string configId, string? message = null, CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            "UPDATE [SyncStates] SET [LastStatus] = 'ok', [LastMessage] = @Message, [ConsecutiveFailures] = 0 WHERE [ConfigId] = @ConfigId",
            new { ConfigId = configId, Message = Cut(message) }, cancellationToken);

    /// <summary>失敗を記録する。連続した失敗の回数を 1 増やす。<b>説明に認証情報・URL の鍵などを入れないこと。</b></summary>
    public Task<bool> RecordFailureAsync(string configId, string message, CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            "UPDATE [SyncStates] SET [LastStatus] = 'error', [LastMessage] = @Message, "
            + "[ConsecutiveFailures] = [ConsecutiveFailures] + 1 WHERE [ConfigId] = @ConfigId",
            new { ConfigId = configId, Message = Cut(message) }, cancellationToken);

    /// <summary>
    /// 設定の同期を行う権利を借りる（複数台の二重実行の防止）。<b>1 回の UPDATE で、空いているか、自分のものか、期限切れのときだけ</b>取れる。
    /// 借りられたら <see langword="true"/>。他が持っていて期限内なら <see langword="false"/>。
    /// </summary>
    /// <param name="configId">設定の ID。</param>
    /// <param name="owner">持ち主（実行しているプロセスごとに一意）。</param>
    /// <param name="duration">貸し出しの長さ。<b>1 回の実行より長くする</b>（実行中に期限が切れると、他が始められる）。</param>
    /// <param name="cancellationToken">取り消し。</param>
    public Task<bool> TryAcquireLeaseAsync(string configId, string owner, TimeSpan duration, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(owner);
        var now = _time.GetUtcNow().UtcDateTime;
        return ExecuteAsync(
            "UPDATE [SyncStates] SET [LeaseOwner] = @Owner, [LeaseExpiresAt] = @Expires WHERE [ConfigId] = @ConfigId "
            + "AND ([LeaseOwner] IS NULL OR [LeaseOwner] = @Owner OR [LeaseExpiresAt] IS NULL OR [LeaseExpiresAt] < @Now)",
            new { ConfigId = configId, Owner = owner, Expires = DbTime.ForDb(now + duration), Now = DbTime.ForDb(now) },
            cancellationToken);
    }

    /// <summary>貸し出しを延ばす。自分のものでなければ <see langword="false"/>（期限が切れて他が取った）。</summary>
    public Task<bool> RenewLeaseAsync(string configId, string owner, TimeSpan duration, CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            "UPDATE [SyncStates] SET [LeaseExpiresAt] = @Expires WHERE [ConfigId] = @ConfigId AND [LeaseOwner] = @Owner",
            new { ConfigId = configId, Owner = owner, Expires = DbTime.ForDb(_time.GetUtcNow().UtcDateTime + duration) },
            cancellationToken);

    /// <summary>貸し出しを返す。自分のものでなければ何もしない。</summary>
    public Task<bool> ReleaseLeaseAsync(string configId, string owner, CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            "UPDATE [SyncStates] SET [LeaseOwner] = NULL, [LeaseExpiresAt] = NULL WHERE [ConfigId] = @ConfigId AND [LeaseOwner] = @Owner",
            new { ConfigId = configId, Owner = owner }, cancellationToken);

    private async Task<bool> ExecuteAsync(string sql, object parameters, CancellationToken cancellationToken)
    {
        await using var connection = connections.Create();
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            Sql(sql), parameters, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return affected > 0;
    }

    private DateTime Now() => DbTime.ForDb(_time.GetUtcNow().UtcDateTime);

    private static string? Cut(string? message) =>
        message is { Length: > MaxMessageLength } ? message[..MaxMessageLength] : message;

    private sealed class Row
    {
        public string ConfigId { get; set; } = "";
        public string? GoogleSyncToken { get; set; }
        public DateTime? LastGoogleSyncAt { get; set; }
        public DateTime? LastPleasanterUpdated { get; set; }
        public DateTime? LastPleasanterSyncAt { get; set; }
        public string? LastStatus { get; set; }
        public string? LastMessage { get; set; }
        public int ConsecutiveFailures { get; set; }

        public SyncState ToModel() => new(
            ConfigId, GoogleSyncToken, FromDb(LastGoogleSyncAt), FromDb(LastPleasanterUpdated), FromDb(LastPleasanterSyncAt),
            LastStatus, LastMessage, ConsecutiveFailures);

        private static DateTimeOffset? FromDb(DateTime? value) =>
            DbTime.AsUtc(value) is { } utc ? new DateTimeOffset(utc, TimeSpan.Zero) : null;
    }
}
