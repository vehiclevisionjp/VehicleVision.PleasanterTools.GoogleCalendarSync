using VehicleVision.PleasanterTools.Core.Data;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

/// <summary>管理者の認証・利用者の管理・監査ログの API（Issue #49）。管理 API の本体は #50。</summary>
public static class AdminEndpoints
{
    /// <summary>セッションの Cookie の名前。</summary>
    public const string CookieName = "gcsync_session";

    private const string UserKey = "gcsync.admin.user";
    private const string SessionKey = "gcsync.admin.session";

    /// <summary>ログインの要求。</summary>
    public sealed record LoginRequest(string? LoginId, string? Password);

    /// <summary>最初の管理者の作成の要求。</summary>
    public sealed record SetupRequest(string? SetupToken, string? LoginId, string? Password);

    /// <summary>パスワード変更の要求。</summary>
    public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);

    /// <summary>利用者の作成の要求。</summary>
    public sealed record CreateUserRequest(string? LoginId, string? Password, string? Role);

    /// <summary>役割変更の要求。</summary>
    public sealed record SetRoleRequest(string? Role);

    /// <summary>無効化・有効化の要求。</summary>
    public sealed record SetDisabledRequest(bool Disabled);

    /// <summary>外へ返す利用者の形（パスワードのハッシュなどは含めない）。</summary>
    public sealed record UserView(Guid Id, string LoginId, string Role, bool IsDisabled, DateTimeOffset? LastLoginAt, DateTimeOffset CreatedAt, bool TotpEnabled);

    /// <summary>2 要素の確認のコードの要求(TOTP のコード、または復旧コード)。</summary>
    public sealed record CodeRequest(string? Code);

    /// <summary>パスワードの再入力が要る操作の要求。</summary>
    public sealed record PasswordRequest(string? Password);

    /// <summary>外へ返す監査ログの 1 行。</summary>
    public sealed record AuditView(DateTimeOffset OccurredAt, string Action, bool Succeeded, int? StatusCode, string? ActorLoginId, string? TargetType, string? TargetId, string? DetailJson, string? IpAddress);

    /// <summary>エンドポイントを張る。</summary>
    public static void Map(WebApplication app)
    {
        var auth = app.MapGroup("/api/auth");
        auth.MapGet("/status", async (AdminAuthService service, CancellationToken ct) => Results.Json(new { needsSetup = await service.NeedsSetupAsync(ct) }));
        auth.MapPost("/setup", SetupAsync);
        auth.MapPost("/login", LoginAsync);
        auth.MapPost("/login/totp", (CodeRequest request, HttpContext context, AdminAuthService service, AdminAuthOptions options) =>
            SecondFactorAsync(context, options, (pending, ip, ua) => service.LoginTotpAsync(pending, request.Code, ip, ua, context.RequestAborted)));
        auth.MapPost("/login/recovery", (CodeRequest request, HttpContext context, AdminAuthService service, AdminAuthOptions options) =>
            SecondFactorAsync(context, options, (pending, ip, ua) => service.LoginRecoveryAsync(pending, request.Code, ip, ua, context.RequestAborted)));

        var session = app.MapGroup("/api/auth").AddEndpointFilter(RequireRole(AdminRoles.Viewer));
        session.MapPost("/logout", LogoutAsync);
        session.MapGet("/me", (HttpContext context) => Results.Json(ToView(CurrentUser(context))));
        session.MapPost("/password", ChangePasswordAsync);
        session.MapPost("/totp/begin", BeginTotpAsync);
        session.MapPost("/totp/complete", CompleteTotpAsync);
        session.MapPost("/totp/disable", DisableTotpAsync);

        var admin = app.MapGroup("/api/admin").AddEndpointFilter(RequireRole(AdminRoles.Administrator));
        admin.MapGet("/users", async (AdminAuthService service, CancellationToken ct) => Results.Json((await service.ListUsersAsync(ct)).Select(ToView)));
        admin.MapPost("/users", CreateUserAsync);
        admin.MapPut("/users/{id:guid}/role", SetRoleAsync);
        admin.MapPut("/users/{id:guid}/disabled", SetDisabledAsync);
        admin.MapPost("/users/{id:guid}/totp/reset", ResetTotpAsync);
        admin.MapGet("/audit-logs", ListAuditAsync);
    }

    /// <summary>ログイン中の利用者を取り出す（<see cref="RequireRole"/> を通ったあとで使う）。</summary>
    public static AdminUser CurrentUser(HttpContext context) => (AdminUser)context.Items[UserKey]!;

    /// <summary>ログイン中のセッション ID を取り出す。</summary>
    public static string CurrentSessionId(HttpContext context) => (string)context.Items[SessionKey]!;

    /// <summary>接続元（リバースプロキシの内側なら、プロキシの IP になる）。</summary>
    public static string? ClientIp(HttpContext context) => context.Connection.RemoteIpAddress?.ToString();

    /// <summary>
    /// 指定の役割以上でなければ、API を実行させない。未ログインは 401、権限不足は 403。
    /// 後続の管理 API（#50）も、これを使う。
    /// </summary>
    public static Func<EndpointFilterInvocationContext, EndpointFilterDelegate, ValueTask<object?>> RequireRole(string role) =>
        async (invocation, next) =>
        {
            var context = invocation.HttpContext;
            var service = context.RequestServices.GetRequiredService<AdminAuthService>();
            var sessionId = context.Request.Cookies[CookieName];
            var user = await service.AuthenticateAsync(sessionId, context.RequestAborted).ConfigureAwait(false);
            if (user is null)
            {
                return Results.Json(new { error = "ログインしてください。" }, statusCode: StatusCodes.Status401Unauthorized);
            }

            if (!AdminRoles.Satisfies(user.Role, role))
            {
                await service.AuditAsync("authorization", false, 403, user, "endpoint", AuditText.Safe(context.Request.Path.Value, 100), $"required={role}", ClientIp(context), context.RequestAborted).ConfigureAwait(false);
                return Results.Json(new { error = "この操作の権限がありません。" }, statusCode: StatusCodes.Status403Forbidden);
            }

            context.Items[UserKey] = user;
            context.Items[SessionKey] = sessionId;
            return await next(invocation).ConfigureAwait(false);
        };

    private static async Task<IResult> SetupAsync(SetupRequest request, HttpContext context, AdminAuthService service)
    {
        var result = await service.SetupFirstAdminAsync(request.SetupToken, request.LoginId, request.Password, ClientIp(context), context.RequestAborted).ConfigureAwait(false);
        return result.Status switch
        {
            SetupStatus.Created => Results.StatusCode(StatusCodes.Status201Created),
            SetupStatus.AlreadySetUp => Results.Json(new { error = "すでに管理者が作成されています。" }, statusCode: StatusCodes.Status409Conflict),
            SetupStatus.Forbidden => Results.Json(new { error = "セットアップの合言葉が違うか、設定されていません。" }, statusCode: StatusCodes.Status403Forbidden),
            _ => Results.Json(new { error = result.Message }, statusCode: StatusCodes.Status400BadRequest),
        };
    }

    private static async Task<IResult> LoginAsync(LoginRequest request, HttpContext context, AdminAuthService service, AdminAuthOptions options)
    {
        var result = await service.LoginAsync(request.LoginId, request.Password, ClientIp(context), context.Request.Headers.UserAgent.ToString(), context.RequestAborted).ConfigureAwait(false);
        return LoginResponse(context, options, result);
    }

    private static async Task<IResult> SecondFactorAsync(
        HttpContext context, AdminAuthOptions options, Func<string?, string?, string?, Task<LoginResult>> verify)
    {
        var result = await verify(context.Request.Cookies[CookieName], ClientIp(context), context.Request.Headers.UserAgent.ToString()).ConfigureAwait(false);
        return LoginResponse(context, options, result);
    }

    private static IResult LoginResponse(HttpContext context, AdminAuthOptions options, LoginResult result)
    {
        switch (result.Status)
        {
            case LoginStatus.Succeeded:
                SetCookie(context, options, result.SessionId!, options.SessionLifetime);
                return Results.Json(new { step = "done", user = ToView(result.User!), recoveryCodesLeft = result.RecoveryCodesLeft });
            case LoginStatus.TotpRequired:
                // 短い期限の Pending のセッション。これでは管理 API は使えない
                SetCookie(context, options, result.SessionId!, options.PendingLifetime);
                return Results.Json(new { step = "totp" });
            case LoginStatus.RateLimited:
                return Results.Json(new { error = "試行が多すぎます。しばらくしてからやり直してください。" }, statusCode: StatusCodes.Status429TooManyRequests);
            default:
                return Results.Json(new { error = "ログイン ID・パスワード、またはコードが違います。" }, statusCode: StatusCodes.Status401Unauthorized);
        }
    }

    private static void SetCookie(HttpContext context, AdminAuthOptions options, string value, TimeSpan lifetime) =>
        context.Response.Cookies.Append(CookieName, value, new CookieOptions
        {
            HttpOnly = true,
            Secure = options.SecureCookie,
            SameSite = SameSiteMode.Strict,
            Path = "/",
            MaxAge = lifetime,
        });

    private static async Task<IResult> BeginTotpAsync(PasswordRequest request, HttpContext context, AdminAuthService service)
    {
        var (secret, uri, error) = await service.BeginTotpAsync(CurrentUser(context), request.Password, ClientIp(context), context.RequestAborted).ConfigureAwait(false);
        return error is null ? Results.Json(new { secret, uri }) : Results.Json(new { error }, statusCode: StatusCodes.Status400BadRequest);
    }

    private static async Task<IResult> CompleteTotpAsync(CodeRequest request, HttpContext context, AdminAuthService service)
    {
        var (codes, error) = await service.CompleteTotpAsync(CurrentUser(context), request.Code, ClientIp(context), context.RequestAborted).ConfigureAwait(false);
        return error is null ? Results.Json(new { recoveryCodes = codes }) : Results.Json(new { error }, statusCode: StatusCodes.Status400BadRequest);
    }

    private static async Task<IResult> DisableTotpAsync(PasswordRequest request, HttpContext context, AdminAuthService service)
    {
        var error = await service.DisableTotpAsync(CurrentUser(context), CurrentSessionId(context), request.Password, ClientIp(context), context.RequestAborted).ConfigureAwait(false);
        return error is null ? Results.StatusCode(StatusCodes.Status204NoContent) : Results.Json(new { error }, statusCode: StatusCodes.Status400BadRequest);
    }

    private static async Task<IResult> ResetTotpAsync(Guid id, HttpContext context, AdminAuthService service) =>
        await service.ResetUserTotpAsync(CurrentUser(context), id, ClientIp(context), context.RequestAborted).ConfigureAwait(false)
            ? Results.StatusCode(StatusCodes.Status204NoContent)
            : Results.Json(new { error = "利用者が見つかりません。" }, statusCode: StatusCodes.Status404NotFound);

    private static async Task<IResult> LogoutAsync(HttpContext context, AdminAuthService service)
    {
        await service.LogoutAsync(CurrentSessionId(context), CurrentUser(context), ClientIp(context), context.RequestAborted).ConfigureAwait(false);
        context.Response.Cookies.Delete(CookieName, new CookieOptions { Path = "/" });
        return Results.StatusCode(StatusCodes.Status204NoContent);
    }

    private static async Task<IResult> ChangePasswordAsync(ChangePasswordRequest request, HttpContext context, AdminAuthService service)
    {
        var error = await service.ChangePasswordAsync(CurrentUser(context), CurrentSessionId(context), request.CurrentPassword, request.NewPassword, ClientIp(context), context.RequestAborted).ConfigureAwait(false);
        return error is null ? Results.StatusCode(StatusCodes.Status204NoContent) : Results.Json(new { error }, statusCode: StatusCodes.Status400BadRequest);
    }

    private static async Task<IResult> CreateUserAsync(CreateUserRequest request, HttpContext context, AdminAuthService service)
    {
        var (user, error) = await service.CreateUserAsync(CurrentUser(context), request.LoginId, request.Password, request.Role, ClientIp(context), context.RequestAborted).ConfigureAwait(false);
        return user is null ? Results.Json(new { error }, statusCode: StatusCodes.Status400BadRequest) : Results.Json(ToView(user), statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> SetRoleAsync(Guid id, SetRoleRequest request, HttpContext context, AdminAuthService service) =>
        Change(await service.SetRoleAsync(CurrentUser(context), id, request.Role, ClientIp(context), context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> SetDisabledAsync(Guid id, SetDisabledRequest request, HttpContext context, AdminAuthService service) =>
        Change(await service.SetDisabledAsync(CurrentUser(context), id, request.Disabled, ClientIp(context), context.RequestAborted).ConfigureAwait(false));

    private static IResult Change(AdminChangeResult? result)
    {
        if (result is null)
        {
            return Results.Json(new { error = "役割は Administrator か Viewer を指定してください。" }, statusCode: StatusCodes.Status400BadRequest);
        }

        return result.Value switch
        {
            AdminChangeResult.Updated => Results.StatusCode(StatusCodes.Status204NoContent),
            AdminChangeResult.NotFound => Results.Json(new { error = "利用者が見つかりません。" }, statusCode: StatusCodes.Status404NotFound),
            _ => Results.Json(new { error = "最後の管理者は、役割を変えたり無効にしたりできません。" }, statusCode: StatusCodes.Status409Conflict),
        };
    }

    private static async Task<IResult> ListAuditAsync(AdminAuthService service, HttpContext context, int? limit, int? offset, bool? failedOnly, string? action, CancellationToken ct)
    {
        var query = new AuditLogQuery
        {
            Limit = Math.Clamp(limit ?? 100, 1, AuditLogQuery.MaxLimit),
            Offset = Math.Max(offset ?? 0, 0),
            FailedOnly = failedOnly ?? false,
            ActionContains = string.IsNullOrWhiteSpace(action) ? null : action,
        };
        var entries = await service.ListAuditAsync(query, ct).ConfigureAwait(false);
        return Results.Json(entries.Select(e => new AuditView(e.OccurredAt, e.Action, e.Succeeded, e.StatusCode, e.ActorLoginId, e.TargetType, e.TargetId, e.DetailJson, e.IpAddress)));
    }

    private static UserView ToView(AdminUser user) => new(user.Id, user.LoginId, user.Role, user.IsDisabled, user.LastLoginAt, user.CreatedAt, user.TotpEnabled);
}
