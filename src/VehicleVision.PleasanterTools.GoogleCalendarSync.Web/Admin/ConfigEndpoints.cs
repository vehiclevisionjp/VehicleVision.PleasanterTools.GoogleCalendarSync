using System.Text.Json;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Data;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Google;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

/// <summary>
/// 同期の設定の管理 API(Issue #50)。閲覧は <c>Viewer</c> 以上、変更は <c>Administrator</c>。
/// <b>認証情報(Google の鍵・Pleasanter の API キー)は、登録した後は返さない</b>(有無と、Pleasanter の API キーの末尾のヒントだけ)。
/// エラーの文言・監査ログにも、認証情報の内容は入れない。
/// </summary>
public static class ConfigEndpoints
{
    /// <summary>設定の作成の要求。<c>settings</c> は <see cref="SyncSettings"/> の JSON。</summary>
    public sealed record CreateConfigRequest(JsonElement? Settings, string? GoogleCredential, string? PleasanterApiKey);

    /// <summary>設定の更新の要求。ID・Google カレンダー・サイトは変えられない。</summary>
    public sealed record UpdateConfigRequest(JsonElement? Settings);

    /// <summary>有効・無効の要求。</summary>
    public sealed record SetEnabledRequest(bool Enabled);

    /// <summary>認証情報の登録し直し。省略した項目は変えない。</summary>
    public sealed record SetCredentialsRequest(string? GoogleCredential, string? PleasanterApiKey);

    /// <summary>同期の状態(syncToken は返さない)。</summary>
    public sealed record StateView(DateTimeOffset? LastGoogleSyncAt, DateTimeOffset? LastPleasanterSyncAt, string? LastStatus, string? LastMessage, int ConsecutiveFailures);

    /// <summary>通知のチャンネルの状態(チャンネル ID・リソース ID は返さない)。</summary>
    public sealed record ChannelView(DateTimeOffset ExpiresAt);

    /// <summary>外へ返す設定の形。</summary>
    public sealed record ConfigView(
        SyncSettings Settings,
        bool HasGoogleCredential,
        bool HasPleasanterApiKey,
        string? PleasanterApiKeyHint,
        bool IsEnabled,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt,
        StateView? State,
        ChannelView? WatchChannel);

    /// <summary>エンドポイントを張る。</summary>
    public static void Map(WebApplication app)
    {
        var read = app.MapGroup("/api/admin/configs").AddEndpointFilter(AdminEndpoints.RequireRole(AdminRoles.Viewer));
        read.MapGet("/", ListAsync);
        read.MapGet("/{id}", GetAsync);

        var write = app.MapGroup("/api/admin/configs").AddEndpointFilter(AdminEndpoints.RequireRole(AdminRoles.Administrator));
        write.MapPost("/", CreateAsync);
        write.MapPut("/{id}", UpdateAsync);
        write.MapPut("/{id}/enabled", SetEnabledAsync);
        write.MapPut("/{id}/credentials", SetCredentialsAsync);
        write.MapDelete("/{id}", DeleteAsync);
    }

    private static async Task<ConfigView> ViewAsync(SyncConfigRecord record, SyncStateStore states, WatchChannelStore channels, CancellationToken ct)
    {
        var state = await states.GetAsync(record.Settings.Id, ct).ConfigureAwait(false);
        var channel = await channels.GetAsync(record.Settings.Id, ct).ConfigureAwait(false);
        return new ConfigView(
            record.Settings,
            record.HasGoogleCredential,
            record.HasPleasanterApiKey,
            record.PleasanterApiKeyHint,
            record.IsEnabled,
            record.CreatedAt,
            record.UpdatedAt,
            state is null ? null : new StateView(state.LastGoogleSyncAt, state.LastPleasanterSyncAt, state.LastStatus, state.LastMessage, state.ConsecutiveFailures),
            channel is null ? null : new ChannelView(channel.ExpiresAt));
    }

    private static async Task<IResult> ListAsync(SyncConfigStore configs, SyncStateStore states, WatchChannelStore channels, CancellationToken ct)
    {
        var views = new List<ConfigView>();
        foreach (var record in await configs.ListAsync(ct).ConfigureAwait(false))
        {
            views.Add(await ViewAsync(record, states, channels, ct).ConfigureAwait(false));
        }

        return Results.Json(views, SyncSettingsJson.Options);
    }

    private static async Task<IResult> GetAsync(string id, SyncConfigStore configs, SyncStateStore states, WatchChannelStore channels, CancellationToken ct)
    {
        var record = await configs.GetAsync(id, ct).ConfigureAwait(false);
        return record is null ? NotFound() : Results.Json(await ViewAsync(record, states, channels, ct).ConfigureAwait(false), SyncSettingsJson.Options);
    }

    private static async Task<IResult> CreateAsync(
        CreateConfigRequest request, HttpContext context, SyncConfigStore configs, SyncStateStore states, WatchChannelStore channels, AdminAuthService auth)
    {
        var ct = context.RequestAborted;
        var actor = AdminEndpoints.CurrentUser(context);
        var ip = AdminEndpoints.ClientIp(context);
        var (settings, error) = ReadSettings(request.Settings, null);
        error ??= CheckCredentials(request.GoogleCredential, request.PleasanterApiKey);
        if (error is not null || settings is null)
        {
            await auth.AuditAsync("config.create", false, 400, actor, "syncConfig", settings?.Id, "invalid", ip, ct).ConfigureAwait(false);
            return BadRequest(error);
        }

        try
        {
            var record = await configs.CreateAsync(settings, request.GoogleCredential, request.PleasanterApiKey, ct).ConfigureAwait(false);
            await auth.AuditAsync("config.create", true, 201, actor, "syncConfig", settings.Id, Fields(request.GoogleCredential, request.PleasanterApiKey), ip, ct).ConfigureAwait(false);
            return Results.Json(await ViewAsync(record, states, channels, ct).ConfigureAwait(false), SyncSettingsJson.Options, statusCode: StatusCodes.Status201Created);
        }
        catch (DuplicateSyncConfigException ex)
        {
            await auth.AuditAsync("config.create", false, 409, actor, "syncConfig", settings.Id, "duplicate", ip, ct).ConfigureAwait(false);
            return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status409Conflict);
        }
        catch (ArgumentException ex)
        {
            await auth.AuditAsync("config.create", false, 400, actor, "syncConfig", settings.Id, "invalid", ip, ct).ConfigureAwait(false);
            return BadRequest(ex.Message);
        }
    }

    private static async Task<IResult> UpdateAsync(
        string id, UpdateConfigRequest request, HttpContext context, SyncConfigStore configs, SyncStateStore states, WatchChannelStore channels, AdminAuthService auth)
    {
        var ct = context.RequestAborted;
        var actor = AdminEndpoints.CurrentUser(context);
        var ip = AdminEndpoints.ClientIp(context);
        var (settings, error) = ReadSettings(request.Settings, id);
        if (error is not null || settings is null)
        {
            await auth.AuditAsync("config.update", false, 400, actor, "syncConfig", id, "invalid", ip, ct).ConfigureAwait(false);
            return BadRequest(error);
        }

        try
        {
            if (!await configs.UpdateAsync(settings, ct).ConfigureAwait(false))
            {
                await auth.AuditAsync("config.update", false, 404, actor, "syncConfig", id, "notFound", ip, ct).ConfigureAwait(false);
                return NotFound();
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            await auth.AuditAsync("config.update", false, 400, actor, "syncConfig", id, "invalid", ip, ct).ConfigureAwait(false);
            return BadRequest(ex.Message);
        }

        await auth.AuditAsync("config.update", true, 200, actor, "syncConfig", id, null, ip, ct).ConfigureAwait(false);
        var record = (await configs.GetAsync(id, ct).ConfigureAwait(false))!;
        return Results.Json(await ViewAsync(record, states, channels, ct).ConfigureAwait(false), SyncSettingsJson.Options);
    }

    private static async Task<IResult> SetEnabledAsync(string id, SetEnabledRequest request, HttpContext context, SyncConfigStore configs, AdminAuthService auth)
    {
        var found = await configs.SetEnabledAsync(id, request.Enabled, context.RequestAborted).ConfigureAwait(false);
        await auth.AuditAsync(request.Enabled ? "config.enable" : "config.disable", found, found ? 200 : 404, AdminEndpoints.CurrentUser(context), "syncConfig", id, null, AdminEndpoints.ClientIp(context), context.RequestAborted).ConfigureAwait(false);
        return found ? Results.StatusCode(StatusCodes.Status204NoContent) : NotFound();
    }

    private static async Task<IResult> SetCredentialsAsync(string id, SetCredentialsRequest request, HttpContext context, SyncConfigStore configs, AdminAuthService auth)
    {
        var ct = context.RequestAborted;
        var actor = AdminEndpoints.CurrentUser(context);
        var ip = AdminEndpoints.ClientIp(context);
        var error = CheckCredentials(request.GoogleCredential, request.PleasanterApiKey);
        if (error is null && request.GoogleCredential is null && request.PleasanterApiKey is null)
        {
            error = "更新する認証情報がありません。";
        }

        if (error is not null)
        {
            await auth.AuditAsync("config.credentials", false, 400, actor, "syncConfig", id, "invalid", ip, ct).ConfigureAwait(false);
            return BadRequest(error);
        }

        var found = await configs.SetCredentialsAsync(id, request.GoogleCredential, request.PleasanterApiKey, ct).ConfigureAwait(false);
        await auth.AuditAsync("config.credentials", found, found ? 200 : 404, actor, "syncConfig", id, found ? Fields(request.GoogleCredential, request.PleasanterApiKey) : "notFound", ip, ct).ConfigureAwait(false);
        return found ? Results.StatusCode(StatusCodes.Status204NoContent) : NotFound();
    }

    private static async Task<IResult> DeleteAsync(string id, HttpContext context, SyncConfigStore configs, AdminAuthService auth)
    {
        var found = await configs.DeleteAsync(id, context.RequestAborted).ConfigureAwait(false);
        await auth.AuditAsync("config.delete", found, found ? 204 : 404, AdminEndpoints.CurrentUser(context), "syncConfig", id, null, AdminEndpoints.ClientIp(context), context.RequestAborted).ConfigureAwait(false);
        return found ? Results.StatusCode(StatusCodes.Status204NoContent) : NotFound();
    }

    /// <summary>設定を読む。<paramref name="routeId"/> があれば、ID はそれで上書きする。</summary>
    private static (SyncSettings? Settings, string? Error) ReadSettings(JsonElement? json, string? routeId)
    {
        if (json is null || json.Value.ValueKind != JsonValueKind.Object)
        {
            return (null, "settings(設定の JSON)を指定してください。");
        }

        SyncSettings settings;
        try
        {
            settings = SyncSettingsJson.Parse(json.Value.GetRawText());
        }
        catch (JsonException)
        {
            return (null, "settings の形式が不正です。項目名と値(列挙は文字列)を確認してください。");
        }

        return (routeId is null ? settings : settings with { Id = routeId }, null);
    }

    /// <summary>認証情報の形を検査する。エラーの文言に内容は含めない。</summary>
    private static string? CheckCredentials(string? googleCredential, string? pleasanterApiKey)
    {
        if (googleCredential is not null && !ServiceAccountKey.TryValidate(googleCredential, out _, out var error))
        {
            return error;
        }

        if (pleasanterApiKey is not null && (pleasanterApiKey.Length == 0 || pleasanterApiKey.Length > 512 || pleasanterApiKey.Any(char.IsWhiteSpace)))
        {
            return "Pleasanter の API キーの形式が不正です(空・空白を含む・長すぎる)。";
        }

        return null;
    }

    /// <summary>監査ログに残す、どの認証情報を登録したか(内容は残さない)。</summary>
    private static string Fields(string? googleCredential, string? pleasanterApiKey) =>
        $"google={(googleCredential is null ? "no" : "set")};pleasanter={(pleasanterApiKey is null ? "no" : "set")}";

    private static IResult NotFound() => Results.Json(new { error = "設定が見つかりません。" }, statusCode: StatusCodes.Status404NotFound);

    private static IResult BadRequest(string? error) => Results.Json(new { error }, statusCode: StatusCodes.Status400BadRequest);
}
