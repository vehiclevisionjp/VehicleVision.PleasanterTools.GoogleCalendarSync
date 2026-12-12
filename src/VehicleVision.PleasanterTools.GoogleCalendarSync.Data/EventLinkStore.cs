using Dapper;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Data;

/// <summary>
/// Google のイベント ID と Pleasanter の <c>ReferenceId</c> の対応表（<c>EventLinks</c>）。
/// </summary>
/// <remarks>
/// <para>
/// SQL は <see cref="SqlDialect.Format"/> を通して書く（識別子は角括弧で囲む）。<b>方言差を持ち込まない。</b>
/// 時刻は <see cref="DbTime"/> を通す（<b>秒未満は保持しない</b>。競合の判定は秒の単位で行う）。
/// </para>
/// <para>
/// 一意制約は (設定 ID, Google のイベント ID) と (設定 ID, <c>ReferenceId</c>) の 2 つ。作る前に確かめて
/// <see cref="EventLinkConflictException"/> にするが、<b>同時に作る競合は DB の一意索引が最後に止める</b>（その例外は RDBMS ごとに違う）。
/// </para>
/// </remarks>
public sealed class EventLinkStore(IDbConnectionFactory connections, TimeProvider? time = null)
{
    /// <summary><c>GoogleEventId</c> の最大の長さ。一意索引の長さの上限に収めるための制限（<c>M0003_EventLinks</c>）。</summary>
    public const int MaxGoogleEventIdLength = 255;

    private const string SelectColumns =
        "SELECT [Id], [ConfigId], [GoogleEventId], [PleasanterReferenceId], [RecurringEventId], [Origin], "
        + "[GoogleUpdated], [PleasanterUpdated], [ContentHash], [State], [LastSyncedAt], [CreatedAt] FROM [EventLinks]";

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    private string Sql(string sql) => SqlDialect.Format(connections.Provider, sql);

    /// <summary>対応を作る。同じ設定の中で、ID が既にあれば <see cref="EventLinkConflictException"/>。</summary>
    public async Task<EventLink> CreateAsync(NewEventLink input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.ConfigId);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.GoogleEventId);
        if (input.GoogleEventId.Length > MaxGoogleEventIdLength)
        {
            throw new ArgumentException($"Google のイベント ID は {MaxGoogleEventIdLength} 文字までです。", nameof(input));
        }

        var now = _time.GetUtcNow();
        var id = Guid.NewGuid();
        await using var connection = connections.Create();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var existing = await connection.QueryFirstOrDefaultAsync<string>(new CommandDefinition(
            Sql("SELECT [GoogleEventId] FROM [EventLinks] WHERE [ConfigId] = @ConfigId "
                + "AND ([GoogleEventId] = @GoogleEventId OR [PleasanterReferenceId] = @PleasanterReferenceId)"),
            new { input.ConfigId, input.GoogleEventId, input.PleasanterReferenceId },
            transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        if (existing is not null)
        {
            throw new EventLinkConflictException(
                "同じ設定の中で、Google のイベント ID か Pleasanter のレコード ID が、既に別の対応にあります。");
        }

        await connection.ExecuteAsync(new CommandDefinition(
            Sql("INSERT INTO [EventLinks] ([Id], [ConfigId], [GoogleEventId], [PleasanterReferenceId], [RecurringEventId], "
                + "[Origin], [GoogleUpdated], [PleasanterUpdated], [ContentHash], [State], [LastSyncedAt], [CreatedAt]) "
                + "VALUES (@Id, @ConfigId, @GoogleEventId, @PleasanterReferenceId, @RecurringEventId, "
                + "@Origin, @GoogleUpdated, @PleasanterUpdated, @ContentHash, @State, @LastSyncedAt, @CreatedAt)"),
            new
            {
                Id = id.ToString("D"),
                input.ConfigId,
                input.GoogleEventId,
                input.PleasanterReferenceId,
                input.RecurringEventId,
                Origin = ToText(input.Origin),
                GoogleUpdated = ForDb(input.GoogleUpdated),
                PleasanterUpdated = ForDb(input.PleasanterUpdated),
                input.ContentHash,
                State = ToText(EventLinkState.Active),
                LastSyncedAt = ForDb(now),
                CreatedAt = ForDb(now),
            },
            transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        return new EventLink(
            id, input.ConfigId, input.GoogleEventId, input.PleasanterReferenceId, input.RecurringEventId, input.Origin,
            Truncate(input.GoogleUpdated), Truncate(input.PleasanterUpdated), input.ContentHash, EventLinkState.Active,
            Truncate(now), Truncate(now)!.Value);
    }

    /// <summary>Google のイベント ID から引く。</summary>
    public async Task<EventLink?> FindByGoogleEventIdAsync(
        string configId, string googleEventId, CancellationToken cancellationToken = default)
    {
        await using var connection = connections.Create();
        var row = await connection.QuerySingleOrDefaultAsync<Row>(new CommandDefinition(
            Sql($"{SelectColumns} WHERE [ConfigId] = @ConfigId AND [GoogleEventId] = @GoogleEventId"),
            new { ConfigId = configId, GoogleEventId = googleEventId },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return row?.ToModel();
    }

    /// <summary>Pleasanter のレコード ID から引く。</summary>
    public async Task<EventLink?> FindByReferenceIdAsync(
        string configId, long pleasanterReferenceId, CancellationToken cancellationToken = default)
    {
        await using var connection = connections.Create();
        var row = await connection.QuerySingleOrDefaultAsync<Row>(new CommandDefinition(
            Sql($"{SelectColumns} WHERE [ConfigId] = @ConfigId AND [PleasanterReferenceId] = @ReferenceId"),
            new { ConfigId = configId, ReferenceId = pleasanterReferenceId },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return row?.ToModel();
    }

    /// <summary>定期の親の ID に属する各回の対応を、Google のイベント ID の順に返す。</summary>
    public async Task<IReadOnlyList<EventLink>> ListByRecurringEventIdAsync(
        string configId, string recurringEventId, CancellationToken cancellationToken = default)
    {
        await using var connection = connections.Create();
        var rows = await connection.QueryAsync<Row>(new CommandDefinition(
            Sql($"{SelectColumns} WHERE [ConfigId] = @ConfigId AND [RecurringEventId] = @RecurringEventId "
                + "ORDER BY [GoogleEventId]"),
            new { ConfigId = configId, RecurringEventId = recurringEventId },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.Select(r => r.ToModel()).ToList();
    }

    /// <summary>設定の対応を、作った順に返す。</summary>
    /// <param name="configId">設定の ID。</param>
    /// <param name="includeDeleted"><see langword="true"/> なら削除済みも含める。</param>
    public async Task<IReadOnlyList<EventLink>> ListAsync(
        string configId, bool includeDeleted = false, CancellationToken cancellationToken = default)
    {
        await using var connection = connections.Create();
        var where = includeDeleted ? "" : " AND [State] = @Active";
        var rows = await connection.QueryAsync<Row>(new CommandDefinition(
            Sql($"{SelectColumns} WHERE [ConfigId] = @ConfigId{where} ORDER BY [CreatedAt], [Id]"),
            new { ConfigId = configId, Active = ToText(EventLinkState.Active) },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.Select(r => r.ToModel()).ToList();
    }

    /// <summary>同期した結果を記録する（更新時刻・内容のハッシュ・最後に同期した時刻）。</summary>
    /// <returns>行が見つかって更新したか。</returns>
    public async Task<bool> RecordSyncAsync(
        Guid id,
        DateTimeOffset? googleUpdated,
        DateTimeOffset? pleasanterUpdated,
        string? contentHash,
        CancellationToken cancellationToken = default)
    {
        await using var connection = connections.Create();
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            Sql("UPDATE [EventLinks] SET [GoogleUpdated] = @GoogleUpdated, [PleasanterUpdated] = @PleasanterUpdated, "
                + "[ContentHash] = @ContentHash, [LastSyncedAt] = @LastSyncedAt WHERE [Id] = @Id"),
            new
            {
                Id = id.ToString("D"),
                GoogleUpdated = ForDb(googleUpdated),
                PleasanterUpdated = ForDb(pleasanterUpdated),
                ContentHash = contentHash,
                LastSyncedAt = ForDb(_time.GetUtcNow()),
            },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return affected > 0;
    }

    /// <summary>削除済みにする（論理削除。行は残す）。</summary>
    /// <returns>行が見つかって更新したか。</returns>
    public async Task<bool> MarkDeletedAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = connections.Create();
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            Sql("UPDATE [EventLinks] SET [State] = @State, [LastSyncedAt] = @LastSyncedAt WHERE [Id] = @Id"),
            new
            {
                Id = id.ToString("D"),
                State = ToText(EventLinkState.Deleted),
                LastSyncedAt = ForDb(_time.GetUtcNow()),
            },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return affected > 0;
    }

    internal static string ToText(EventLinkOrigin origin) => origin switch
    {
        EventLinkOrigin.Google => "google",
        EventLinkOrigin.Pleasanter => "pleasanter",
        _ => throw new ArgumentOutOfRangeException(nameof(origin)),
    };

    internal static string ToText(EventLinkState state) => state switch
    {
        EventLinkState.Active => "active",
        EventLinkState.Deleted => "deleted",
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };

    private static DateTime? ForDb(DateTimeOffset? value) =>
        value is { } present ? DbTime.ForDb(present.UtcDateTime) : null;

    private static DateTimeOffset? Truncate(DateTimeOffset? value) =>
        value is { } present ? new DateTimeOffset(DbTime.Truncate(present.UtcDateTime), TimeSpan.Zero) : null;

    private static DateTimeOffset? FromDb(DateTime? value) =>
        DbTime.AsUtc(value) is { } utc ? new DateTimeOffset(utc, TimeSpan.Zero) : null;

    private sealed class Row
    {
        public string Id { get; set; } = "";
        public string ConfigId { get; set; } = "";
        public string GoogleEventId { get; set; } = "";
        public long PleasanterReferenceId { get; set; }
        public string? RecurringEventId { get; set; }
        public string Origin { get; set; } = "";
        public DateTime? GoogleUpdated { get; set; }
        public DateTime? PleasanterUpdated { get; set; }
        public string? ContentHash { get; set; }
        public string State { get; set; } = "";
        public DateTime? LastSyncedAt { get; set; }
        public DateTime CreatedAt { get; set; }

        public EventLink ToModel() => new(
            Guid.Parse(Id), ConfigId, GoogleEventId, PleasanterReferenceId, RecurringEventId,
            Origin == "pleasanter" ? EventLinkOrigin.Pleasanter : EventLinkOrigin.Google,
            FromDb(GoogleUpdated), FromDb(PleasanterUpdated), ContentHash,
            State == "deleted" ? EventLinkState.Deleted : EventLinkState.Active,
            FromDb(LastSyncedAt), FromDb(CreatedAt)!.Value);
    }
}
