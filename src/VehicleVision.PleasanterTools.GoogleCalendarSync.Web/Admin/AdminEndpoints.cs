using VehicleVision.PleasanterTools.SessionLink;
using VehicleVision.PleasanterTools.Core.Web;
using VehicleVision.PleasanterTools.Core.Data;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

/// <summary>管理者の認証・利用者の管理・監査ログの API（Issue #49）。管理 API の本体は #50。</summary>
public static class AdminEndpoints
{
    /// <summary>セッションの Cookie の名前。</summary>
    public const string CookieName = "gcsync_session";

    /// <summary>登録し直しの途中（Reenroll）の Cookie の名前。ログイン後の登録し直しのときだけ、短い間、持つ。</summary>
    public const string ReenrollCookieName = "gcsync_reenroll";

    private const string UserKey = "gcsync.admin.user";
    private const string SessionKey = "gcsync.admin.session";

    /// <summary>ログインの要求。</summary>
    public sealed record LoginRequest(string? LoginId, string? Password);

    /// <summary>最初の管理者の作成の要求。</summary>
    public sealed record SetupRequest(string? SetupToken, string? LoginId, string? Password);

    /// <summary>パスワード変更の要求。</summary>
    public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);

    /// <summary>管理者の追加（招待）の要求。<b>パスワードは受け取らない</b>。</summary>
    public sealed record InviteUserRequest(string? LoginId, string? Role);

    /// <summary>招待の受け取りの要求。</summary>
    public sealed record AcceptInvitationRequest(string? Token, string? Password);

    /// <summary>外へ返す招待（トークンはこの 1 度だけ）。</summary>
    public sealed record InvitationView(string Token, DateTimeOffset ExpiresAt);

    /// <summary>役割変更の要求。</summary>
    public sealed record SetRoleRequest(string? Role);

    /// <summary>無効化・有効化の要求。</summary>
    public sealed record SetDisabledRequest(bool Disabled);

    /// <summary>外へ返す利用者の形（パスワードのハッシュなどは含めない）。</summary>
    public sealed record UserView(Guid Id, string LoginId, string Role, bool IsDisabled, DateTimeOffset? LastLoginAt, DateTimeOffset CreatedAt, bool TotpEnabled, bool InvitationPending = false, bool ViaSaml = false);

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
        auth.MapGet("/status", async (HttpContext context, AdminAuthService service, AdminAuthOptions options, PleasanterSsoAdminSettings sso, SamlOptions saml, CancellationToken ct) =>
            Results.Json(new
            {
                needsSetup = await service.NeedsSetupAsync(ct),
                twoFactor = options.TwoFactor.ToString(),
                pleasanterSso = sso.Enabled ? new { enabled = true, loginUrl = sso.LoginUrl, buttonLabel = sso.ButtonLabel } : null,
                saml = saml.Enabled ? new { enabled = true, buttonLabel = saml.ButtonLabel, logout = saml.SingleLogoutEnabled } : null,
                // 外部ログイン(SAML)のあと、2 要素の途中で画面へ戻ってきたときの続き
                pendingStep = await service.PendingStepAsync(context.Request.Cookies[CookieName], ct),
            }));
        auth.MapPost("/setup", SetupAsync);
        auth.MapPost("/login", LoginAsync);
        auth.MapPost("/login/totp", (CodeRequest request, HttpContext context, AdminAuthService service, AdminAuthOptions options) =>
            SecondFactorAsync(context, options, (pending, ip, ua) => service.LoginTotpAsync(pending, request.Code, ip, ua, context.RequestAborted)));
        auth.MapPost("/login/recovery", (CodeRequest request, HttpContext context, AdminAuthService service, AdminAuthOptions options) =>
            SecondFactorAsync(context, options, (pending, ip, ua) => service.LoginRecoveryAsync(pending, request.Code, ip, ua, context.RequestAborted)));

        auth.MapPost("/enroll/begin", BeginPendingEnrollAsync);
        auth.MapPost("/enroll/complete", (CodeRequest request, HttpContext context, AdminAuthService service, AdminAuthOptions options) =>
            CompletePendingEnrollAsync(request, context, service, options));
        auth.MapPost("/invitations/accept", AcceptInvitationAsync);

        var session = app.MapGroup("/api/auth").AddEndpointFilter(RequireRole(AdminRoles.Viewer));
        session.MapPost("/logout", LogoutAsync);
        session.MapGet("/me", async (HttpContext context, AdminSessionStore sessions) =>
            Results.Json(ToView(CurrentUser(context)) with { ViaSaml = await sessions.GetSamlKeysAsync(CurrentSessionId(context), context.RequestAborted).ConfigureAwait(false) is not null }));
        session.MapPost("/password", ChangePasswordAsync);
        session.MapPost("/totp/begin", BeginTotpAsync);
        session.MapPost("/totp/complete", CompleteTotpAsync);
        session.MapPost("/totp/disable", DisableTotpAsync);

        var admin = app.MapGroup("/api/admin").AddEndpointFilter(RequireRole(AdminRoles.Administrator));
        admin.MapGet("/users", async (AdminAuthService service, CancellationToken ct) =>
        {
            var invited = (await service.ListInvitedAsync(ct)).ToHashSet();
            return Results.Json((await service.ListUsersAsync(ct)).Select(u => ToView(u) with { InvitationPending = invited.Contains(u.Id) }));
        });
        admin.MapPost("/users", InviteUserAsync);
        admin.MapPost("/users/{id:guid}/invitation", ReinviteAsync);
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

            // Pleasanter のログインで入ったセッションは、一定間隔で Pleasanter に確かめ直す（外れていたら、ここからも落とす）
            switch (await context.RequestServices.GetRequiredService<PleasanterSsoSessionRevalidator>().RevalidateAsync(context, sessionId!, context.RequestAborted).ConfigureAwait(false))
            {
                case PleasanterSsoRevalidation.Rejected:
                    return Results.Json(new { error = "ログインしてください。" }, statusCode: StatusCodes.Status401Unauthorized);
                case PleasanterSsoRevalidation.UpstreamError:
                    return Results.Json(new { error = "Pleasanter に確かめられませんでした。しばらくしてからやり直してください。" }, statusCode: StatusCodes.Status503ServiceUnavailable);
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

    /// <summary>外部ログインの結果を、Cookie に反映する。次の段階（done / totp / enroll）を返す。</summary>
    public static string ApplySignIn(HttpContext context, AdminAuthOptions options, LoginResult result)
    {
        switch (result.Status)
        {
            case LoginStatus.TotpRequired:
                SetCookie(context, options, result.SessionId!, options.PendingLifetime);
                return "totp";
            case LoginStatus.EnrollRequired:
                SetCookie(context, options, result.SessionId!, options.PendingLifetime);
                return "enroll";
            default:
                SetCookie(context, options, result.SessionId!, options.SessionLifetime);
                return "done";
        }
    }

    /// <summary>ログインし直したら、前の Cookie のセッション（通常・途中・登録し直し）は使えなくする。</summary>
    public static async Task DiscardPreviousSessionsAsync(HttpContext context, AdminSessionStore sessions, CancellationToken cancellationToken)
    {
        foreach (var name in new[] { CookieName, ReenrollCookieName })
        {
            if (context.Request.Cookies.TryGetValue(name, out var existing) && !string.IsNullOrEmpty(existing) && existing.Length <= 256)
            {
                await sessions.DeleteAsync(existing, cancellationToken).ConfigureAwait(false);
            }
        }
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
            case LoginStatus.EnrollRequired:
                // 2 要素が必須なのに未登録。Pending のまま、登録（enroll）へ進ませる
                SetCookie(context, options, result.SessionId!, options.PendingLifetime);
                return Results.Json(new { step = "enroll" });
            case LoginStatus.Locked:
                return Results.Json(new { error = "ログインが一時的にできません。しばらくしてからやり直してください。" }, statusCode: StatusCodes.Status423Locked);
            case LoginStatus.RateLimited:
                return Results.Json(new { error = "試行が多すぎます。しばらくしてからやり直してください。" }, statusCode: StatusCodes.Status429TooManyRequests);
            default:
                return Results.Json(new { error = "ログイン ID・パスワード、またはコードが違います。" }, statusCode: StatusCodes.Status401Unauthorized);
        }
    }

    /// <summary>Cookie を消す。</summary>
    public static void ClearCookie(HttpContext context, AdminAuthOptions options, string name) =>
        context.Response.Cookies.Delete(name, new CookieOptions { Path = "/", Secure = options.SecureCookie, SameSite = SameSiteMode.Strict, HttpOnly = true });

    private static void SetCookie(HttpContext context, AdminAuthOptions options, string value, TimeSpan lifetime, string name = CookieName) =>
        context.Response.Cookies.Append(name, value, new CookieOptions
        {
            HttpOnly = true,
            Secure = options.SecureCookie,
            SameSite = SameSiteMode.Strict,
            Path = "/",
            MaxAge = lifetime,
        });

    private static async Task<IResult> BeginTotpAsync(PasswordRequest request, HttpContext context, AdminAuthService service, AdminAuthOptions options)
    {
        var result = await service.BeginTotpAsync(CurrentUser(context), request.Password, ClientIp(context), context.RequestAborted).ConfigureAwait(false);
        if (result.Status != AdminAuthService.EnrollStatus.Ok)
        {
            return EnrollError(result.Status);
        }

        // 登録の完了には、同じ人の Reenroll（短い期限・延長なし）が要る
        SetCookie(context, options, result.ReenrollId!, options.ReenrollLifetime, ReenrollCookieName);
        return Results.Json(new { secret = result.Secret, uri = result.Uri });
    }

    private static async Task<IResult> CompleteTotpAsync(CodeRequest request, HttpContext context, AdminAuthService service)
    {
        var result = await service.CompleteTotpAsync(CurrentUser(context), context.Request.Cookies[ReenrollCookieName], request.Code, ClientIp(context), context.RequestAborted).ConfigureAwait(false);
        if (result.Status != AdminAuthService.EnrollStatus.Ok)
        {
            return EnrollError(result.Status);
        }

        context.Response.Cookies.Delete(ReenrollCookieName, new CookieOptions { Path = "/" });
        return Results.Json(new { recoveryCodes = result.RecoveryCodes });
    }

    private static async Task<IResult> BeginPendingEnrollAsync(HttpContext context, AdminAuthService service)
    {
        var result = await service.BeginPendingEnrollAsync(context.Request.Cookies[CookieName], ClientIp(context), context.RequestAborted).ConfigureAwait(false);
        return result.Status == AdminAuthService.EnrollStatus.Ok ? Results.Json(new { secret = result.Secret, uri = result.Uri }) : EnrollError(result.Status);
    }

    private static async Task<IResult> CompletePendingEnrollAsync(CodeRequest request, HttpContext context, AdminAuthService service, AdminAuthOptions options)
    {
        var result = await service.CompletePendingEnrollAsync(context.Request.Cookies[CookieName], request.Code, ClientIp(context), context.Request.Headers.UserAgent.ToString(), context.RequestAborted).ConfigureAwait(false);
        if (result.Status != AdminAuthService.EnrollStatus.Ok)
        {
            return EnrollError(result.Status);
        }

        // Pending を、本物のセッションへ替える
        SetCookie(context, options, result.SessionId!, options.SessionLifetime);
        return Results.Json(new { recoveryCodes = result.RecoveryCodes, user = ToView(result.User!) });
    }

    private static async Task<IResult> AcceptInvitationAsync(AcceptInvitationRequest request, HttpContext context, AdminAuthService service, AdminAuthOptions options)
    {
        var result = await service.AcceptInvitationAsync(request.Token, request.Password, ClientIp(context), context.Request.Headers.UserAgent.ToString(), context.RequestAborted).ConfigureAwait(false);
        switch (result.Status)
        {
            case AdminAuthService.AcceptStatus.Accepted:
                // 受け取ったあとは、2 要素の方針に従う（done / totp / enroll）
                return LoginResponse(context, options, result.Login!);
            case AdminAuthService.AcceptStatus.PasswordRejected:
                return Results.Json(new { error = result.Message }, statusCode: StatusCodes.Status400BadRequest);
            case AdminAuthService.AcceptStatus.RateLimited:
                return Results.Json(new { error = "試行が多すぎます。しばらくしてからやり直してください。" }, statusCode: StatusCodes.Status429TooManyRequests);
            default:
                // 無い・期限切れ・使用済みを区別しない
                return Results.Json(new { error = "招待が無効か、期限が切れています。" }, statusCode: StatusCodes.Status401Unauthorized);
        }
    }

    private static IResult EnrollError(AdminAuthService.EnrollStatus status) => status switch
    {
        AdminAuthService.EnrollStatus.NoPending => Results.Json(new { error = "ログインしてください。" }, statusCode: StatusCodes.Status401Unauthorized),
        AdminAuthService.EnrollStatus.AlreadyEnrolled => Results.Json(new { error = "すでに 2 要素認証を登録済みです。" }, statusCode: StatusCodes.Status403Forbidden),
        AdminAuthService.EnrollStatus.PolicyDisabled => Results.Json(new { error = "2 要素認証の新しい登録は、受け付けていません。" }, statusCode: StatusCodes.Status400BadRequest),
        AdminAuthService.EnrollStatus.PolicyRequired => Results.Json(new { error = "2 要素認証は必須のため、無効にできません。" }, statusCode: StatusCodes.Status400BadRequest),
        AdminAuthService.EnrollStatus.PasswordRejected => Results.Json(new { error = "パスワードが違います。" }, statusCode: StatusCodes.Status401Unauthorized),
        AdminAuthService.EnrollStatus.Locked => Results.Json(new { error = "操作が一時的にできません。しばらくしてからやり直してください。" }, statusCode: StatusCodes.Status423Locked),
        AdminAuthService.EnrollStatus.RateLimited => Results.Json(new { error = "試行が多すぎます。しばらくしてからやり直してください。" }, statusCode: StatusCodes.Status429TooManyRequests),
        AdminAuthService.EnrollStatus.RestartRequired => Results.Json(new { error = "最初からやり直してください(パスワードの再確認から)。" }, statusCode: StatusCodes.Status400BadRequest),
        AdminAuthService.EnrollStatus.CodeMismatch => Results.Json(new { error = "コードが合いません。認証アプリに表示されている最新の 6 桁を入力してください。" }, statusCode: StatusCodes.Status400BadRequest),
        _ => Results.Json(new { error = "操作できません。" }, statusCode: StatusCodes.Status400BadRequest),
    };

    private static async Task<IResult> DisableTotpAsync(PasswordRequest request, HttpContext context, AdminAuthService service)
    {
        var status = await service.DisableTotpAsync(CurrentUser(context), CurrentSessionId(context), request.Password, ClientIp(context), context.RequestAborted).ConfigureAwait(false);
        return status == AdminAuthService.EnrollStatus.Ok ? Results.StatusCode(StatusCodes.Status204NoContent) : EnrollError(status);
    }

    private static async Task<IResult> ResetTotpAsync(Guid id, HttpContext context, AdminAuthService service) =>
        await service.ResetUserTotpAsync(CurrentUser(context), id, ClientIp(context), context.RequestAborted).ConfigureAwait(false)
            ? Results.StatusCode(StatusCodes.Status204NoContent)
            : Results.Json(new { error = "利用者が見つかりません。" }, statusCode: StatusCodes.Status404NotFound);

    private static async Task<IResult> LogoutAsync(HttpContext context, AdminAuthService service)
    {
        await service.LogoutAsync(CurrentSessionId(context), CurrentUser(context), ClientIp(context), context.Request.Cookies[ReenrollCookieName], context.RequestAborted).ConfigureAwait(false);
        context.Response.Cookies.Delete(CookieName, new CookieOptions { Path = "/" });
        context.Response.Cookies.Delete(ReenrollCookieName, new CookieOptions { Path = "/" });
        return Results.StatusCode(StatusCodes.Status204NoContent);
    }

    private static async Task<IResult> ChangePasswordAsync(ChangePasswordRequest request, HttpContext context, AdminAuthService service)
    {
        var error = await service.ChangePasswordAsync(CurrentUser(context), CurrentSessionId(context), request.CurrentPassword, request.NewPassword, ClientIp(context), context.RequestAborted).ConfigureAwait(false);
        return error is null ? Results.StatusCode(StatusCodes.Status204NoContent) : Results.Json(new { error }, statusCode: StatusCodes.Status400BadRequest);
    }

    private static async Task<IResult> InviteUserAsync(InviteUserRequest request, HttpContext context, AdminAuthService service)
    {
        var (issued, error) = await service.InviteUserAsync(CurrentUser(context), request.LoginId, request.Role, ClientIp(context), context.RequestAborted).ConfigureAwait(false);
        return issued is null
            ? Results.Json(new { error }, statusCode: StatusCodes.Status400BadRequest)
            : Results.Json(new { user = ToView(issued.User) with { InvitationPending = true }, invitation = new InvitationView(issued.Token, issued.ExpiresAt) }, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> ReinviteAsync(Guid id, HttpContext context, AdminAuthService service)
    {
        var (issued, found) = await service.ReinviteAsync(CurrentUser(context), id, ClientIp(context), context.RequestAborted).ConfigureAwait(false);
        return issued is null
            ? Results.Json(new { error = "招待を出し直せる利用者が見つかりません（受け取り済みの人には使えません）。" }, statusCode: found ? StatusCodes.Status400BadRequest : StatusCodes.Status404NotFound)
            : Results.Json(new { user = ToView(issued.User) with { InvitationPending = true }, invitation = new InvitationView(issued.Token, issued.ExpiresAt) });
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
