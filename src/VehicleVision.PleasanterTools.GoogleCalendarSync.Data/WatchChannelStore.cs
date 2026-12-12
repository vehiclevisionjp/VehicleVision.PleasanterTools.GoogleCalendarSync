using System.Security.Cryptography;
using System.Text;
using Dapper;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Data;

/// <summary>Google の通知（<c>events.watch</c>）のチャンネル。</summary>
/// <param name="ConfigId">設定の ID。</param>
/// <param name="ChannelId">チャンネルの ID。通知の <c>X-Goog-Channel-ID</c> と照合する。</param>
/// <param name="ResourceId">Google が返したリソースの ID（チャンネルを止めるときに要る）。</param>
/// <param name="ExpiresAt">失効の時刻（UTC）。期限前に作り直す。</param>
/// <param name="CreatedAt">作成時刻。</param>
public sealed record WatchChannel(
    string ConfigId,
    string ChannelId,
    string ResourceId,
    DateTimeOffset ExpiresAt,
    DateTimeOffset CreatedAt);

/// <summary>
/// 通知のチャンネル（<c>WatchChannels</c>）。1 つの設定に 1 つ。
/// </summary>
/// <remarks>
/// <b>通知の検証に使うトークンは、SHA-256 だけを保管する</b>（平文は置かない）。
/// 通知の <c>X-Goog-Channel-ID</c> と <c>X-Goog-Channel-Token</c> は <see cref="FindVerifiedAsync"/> で照合する。
/// </remarks>
public sealed class WatchChannelStore(IDbConnectionFactory connections, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    private string Sql(string sql) => SqlDialect.Format(connections.Provider, sql);

    /// <summary>トークンを作る（URL や設定に載せて使う。保管は SHA-256 だけ）。</summary>
    public static string GenerateToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    internal static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    /// <summary>チャンネルを保存する。設定に既にあれば置き換える。</summary>
    public async Task SaveAsync(
        string configId,
        string channelId,
        string resourceId,
        string token,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configId);
        ArgumentException.ThrowIfNullOrWhiteSpace(channelId);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceId);
        ArgumentException.ThrowIfNullOrEmpty(token);

        await using var connection = connections.Create();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(
            Sql("DELETE FROM [WatchChannels] WHERE [ConfigId] = @ConfigId"),
            new { ConfigId = configId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(
            Sql("INSERT INTO [WatchChannels] ([ConfigId], [ChannelId], [ResourceId], [TokenHash], [ExpiresAt], [CreatedAt]) "
                + "VALUES (@ConfigId, @ChannelId, @ResourceId, @TokenHash, @ExpiresAt, @CreatedAt)"),
            new
            {
                ConfigId = configId,
                ChannelId = channelId,
                ResourceId = resourceId,
                TokenHash = Hash(token),
                ExpiresAt = DbTime.ForDb(expiresAt.UtcDateTime),
                CreatedAt = DbTime.ForDb(_time.GetUtcNow().UtcDateTime),
            },
            transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>設定のチャンネルを引く。</summary>
    public async Task<WatchChannel?> GetAsync(string configId, CancellationToken cancellationToken = default)
    {
        await using var connection = connections.Create();
        var row = await connection.QuerySingleOrDefaultAsync<Row>(new CommandDefinition(
            Sql("SELECT [ConfigId], [ChannelId], [ResourceId], [TokenHash], [ExpiresAt], [CreatedAt] FROM [WatchChannels] "
                + "WHERE [ConfigId] = @ConfigId"),
            new { ConfigId = configId }, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return row?.ToModel();
    }

    /// <summary>
    /// 通知のチャンネル ID とトークンを照合する。<b>一致し、期限が切れていなければ</b>チャンネルを返す。
    /// トークンの比較は一定時間で行う。
    /// </summary>
    public async Task<WatchChannel?> FindVerifiedAsync(string channelId, string token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(channelId) || string.IsNullOrEmpty(token))
        {
            return null;
        }

        await using var connection = connections.Create();
        var row = await connection.QuerySingleOrDefaultAsync<Row>(new CommandDefinition(
            Sql("SELECT [ConfigId], [ChannelId], [ResourceId], [TokenHash], [ExpiresAt], [CreatedAt] FROM [WatchChannels] "
                + "WHERE [ChannelId] = @ChannelId"),
            new { ChannelId = channelId }, cancellationToken: cancellationToken)).ConfigureAwait(false);
        if (row is null)
        {
            return null;
        }

        var expected = Encoding.ASCII.GetBytes(row.TokenHash);
        var actual = Encoding.ASCII.GetBytes(Hash(token));
        if (!CryptographicOperations.FixedTimeEquals(expected, actual))
        {
            return null;
        }

        var channel = row.ToModel();
        return channel.ExpiresAt > _time.GetUtcNow() ? channel : null;
    }

    /// <summary>失効が近いチャンネル（期限が <paramref name="before"/> より前）を、期限の早い順に返す。作り直しの対象。</summary>
    public async Task<IReadOnlyList<WatchChannel>> ListExpiringAsync(DateTimeOffset before, CancellationToken cancellationToken = default)
    {
        await using var connection = connections.Create();
        var rows = await connection.QueryAsync<Row>(new CommandDefinition(
            Sql("SELECT [ConfigId], [ChannelId], [ResourceId], [TokenHash], [ExpiresAt], [CreatedAt] FROM [WatchChannels] "
                + "WHERE [ExpiresAt] < @Before ORDER BY [ExpiresAt], [ConfigId]"),
            new { Before = DbTime.ForDb(before.UtcDateTime) }, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.Select(r => r.ToModel()).ToList();
    }

    /// <summary>設定のチャンネルを消す。</summary>
    public async Task<bool> DeleteAsync(string configId, CancellationToken cancellationToken = default)
    {
        await using var connection = connections.Create();
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            Sql("DELETE FROM [WatchChannels] WHERE [ConfigId] = @ConfigId"),
            new { ConfigId = configId }, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return affected > 0;
    }

    private sealed class Row
    {
        public string ConfigId { get; set; } = "";
        public string ChannelId { get; set; } = "";
        public string ResourceId { get; set; } = "";
        public string TokenHash { get; set; } = "";
        public DateTime ExpiresAt { get; set; }
        public DateTime CreatedAt { get; set; }

        public WatchChannel ToModel() => new(
            ConfigId, ChannelId, ResourceId,
            new DateTimeOffset(DbTime.AsUtc(ExpiresAt), TimeSpan.Zero),
            new DateTimeOffset(DbTime.AsUtc(CreatedAt), TimeSpan.Zero));
    }
}
