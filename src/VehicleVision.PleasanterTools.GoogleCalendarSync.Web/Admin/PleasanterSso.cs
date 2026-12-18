using VehicleVision.PleasanterTools.Core.Data;
using VehicleVision.PleasanterTools.SessionLink;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

/// <summary>Pleasanter のログインの確認の結果の種類。</summary>
public enum PleasanterSsoCheckStatus
{
    /// <summary>本人を確かめられ、所属も許可に当てはまった。</summary>
    Authenticated,

    /// <summary>Pleasanter にログインしていない（Cookie が無い・期限切れ・送れない Cookie だけ）。</summary>
    Unauthenticated,

    /// <summary>本人だが、許可した部署・グループに当てはまらない。</summary>
    NotAllowed,

    /// <summary>確かめられなかった（届かない・時間切れ・想定外の応答・API 利用が禁止）。<b>成功とは扱わない。</b></summary>
    UpstreamError,
}

/// <summary>Pleasanter のログインの確認の結果。</summary>
/// <param name="Reason">監査ログとログに残す短い理由（英小文字とハイフン）。<b>画面へは出さない。</b></param>
public sealed record PleasanterSsoCheck(PleasanterSsoCheckStatus Status, int TenantId = 0, int UserId = 0, string LoginId = "", string Reason = "")
{
    /// <summary>確かめられた本人。</summary>
    public static PleasanterSsoCheck Authenticated(int tenantId, int userId, string loginId) =>
        new(PleasanterSsoCheckStatus.Authenticated, tenantId, userId, loginId);

    /// <summary>ログインしていない。</summary>
    public static PleasanterSsoCheck Unauthenticated(string reason) => new(PleasanterSsoCheckStatus.Unauthenticated, Reason: reason);

    /// <summary>所属が許可に当てはまらない。</summary>
    public static PleasanterSsoCheck NotAllowed(string reason) => new(PleasanterSsoCheckStatus.NotAllowed, Reason: reason);

    /// <summary>確かめられなかった。</summary>
    public static PleasanterSsoCheck Error(string reason) => new(PleasanterSsoCheckStatus.UpstreamError, Reason: reason);
}

/// <summary>
/// ブラウザが持つ Pleasanter の Cookie で、Pleasanter に誰がログインしているかを確かめ、所属の許可を判定する。
/// 本人確認・Cookie の選別・所属の取得と判定は SessionLink（<see cref="PleasanterSsoClient"/>・<see cref="LoginAccessEvaluator"/>）に任せる。
/// </summary>
/// <remarks>
/// 利用者の API 利用が禁止で Pleasanter が 403 を返したとき（<see cref="SessionCheck.ApiUnavailable"/>）は確かめられず、ログインできない
/// （API キーでの代行は廃止。Issue #98）。理由の印は <c>api-unavailable</c>。管理者へ API 利用の許可を依頼する。
/// Cookie の値はログへ出さない。
/// </remarks>
public sealed class PleasanterSsoVerification(
    PleasanterSsoAdminSettings settings,
    PleasanterSsoClient? client,
    LoginAccessRules accessRules,
    ILogger<PleasanterSsoVerification> logger,
    LoginPolicyRules? loginPolicy = null,
    bool requireTenantManager = false,
    bool tenantManagerOrLoginPolicy = false,
    int? privilegedTenantId = null,
    string[]? privilegedUsers = null) : IDisposable
{
    /// <summary>SessionLink の問い合わせの接続を閉じる。</summary>
    public void Dispose() => client?.Dispose();

    /// <summary>要求の Cookie で Pleasanter に本人を聞き、所属の許可を判定する。</summary>
    public async Task<PleasanterSsoCheck> CheckAsync(HttpContext http, CancellationToken cancellationToken)
    {
        if (!settings.Enabled || client is null)
        {
            return PleasanterSsoCheck.Error("disabled");
        }

        var cookies = http.Request.Headers.Cookie.OfType<string>().ToArray();
        var session = await client.VerifyAsync(cookies, trustedClientIp: null, cancellationToken).ConfigureAwait(false);
        switch (session.Status)
        {
            case SessionCheck.NotLoggedIn:
                // SessionLink 0.6.0 から FailureReason は NoCookie（Cookie が無い）・Unauthorized（HTTP 401）になる。
                // 判定は Status だけで行い、理由の印はどちらも従来どおり not-logged-in にそろえる
                return PleasanterSsoCheck.Unauthenticated("not-logged-in");
            case SessionCheck.ApiUnavailable:
                // 利用者の API 利用が禁止（403）。確かめられないので、ログインさせない
                return Logged(PleasanterSsoCheck.Error("api-unavailable"));
            case SessionCheck.Failed:
                return Logged(PleasanterSsoCheck.Error("verify-" + Code(session.FailureReason)));
        }

        // 厳格な確認（StrictVerification）なので、TenantId の無い応答は Failed になっている。念のため確かめる
        if (session.TenantId is not { } tenantId)
        {
            return Logged(PleasanterSsoCheck.Error("verify-no-tenant"));
        }

        var privileged = privilegedTenantId == tenantId
            && privilegedUsers?.Contains(session.LoginId, StringComparer.Ordinal) == true;
        if (!privileged && requireTenantManager && (session.TenantManager != true || tenantManagerOrLoginPolicy))
        {
            return Logged(PleasanterSsoCheck.NotAllowed("tenant-manager-required"));
        }

        if (!privileged && tenantManagerOrLoginPolicy && session.TenantManager != true && loginPolicy is null)
        {
            return Logged(PleasanterSsoCheck.NotAllowed("login-policy-denied"));
        }

        if (!privileged && loginPolicy is not null && !(tenantManagerOrLoginPolicy && session.TenantManager == true))
        {
            var outcome = await client.EvaluateLoginPolicyAsync(
                cookies, tenantId, session, loginPolicy, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!outcome.Allowed)
            {
                return outcome.Membership switch
                {
                    MembershipCheck.Found => Logged(PleasanterSsoCheck.NotAllowed("login-policy-denied")),
                    MembershipCheck.NotLoggedIn => PleasanterSsoCheck.Unauthenticated("membership-not-logged-in"),
                    MembershipCheck.ApiUnavailable => Logged(PleasanterSsoCheck.Error("membership-api-unavailable")),
                    _ => Logged(PleasanterSsoCheck.Error("membership-failed")),
                };
            }
        }

        if (accessRules.IsEmpty)
        {
            return PleasanterSsoCheck.Authenticated(tenantId, session.UserId, session.LoginId.Trim());
        }

        // 部署は本人確認の応答の DeptId を使う（追加の呼び出しなし）。グループの指定があるときだけ、本人の Cookie でグループを取る
        var scope = accessRules.NeedsGroups ? MembershipScope.DepartmentId | MembershipScope.Groups : MembershipScope.DepartmentId;
        var membership = await client.GetMembershipAsync(cookies, tenantId, session, scope, trustedClientIp: null, cancellationToken).ConfigureAwait(false);
        switch (membership.Status)
        {
            case MembershipCheck.Found when membership.Membership is { } found:
                var decision = LoginAccessEvaluator.Evaluate(accessRules, tenantId, session.UserId, found);
                return decision.Allowed
                    ? PleasanterSsoCheck.Authenticated(tenantId, session.UserId, session.LoginId.Trim())
                    : Logged(PleasanterSsoCheck.NotAllowed(decision.Reason ?? "not-allowed"));
            case MembershipCheck.NotLoggedIn:
                return PleasanterSsoCheck.Unauthenticated("membership-not-logged-in");
            case MembershipCheck.ApiUnavailable:
                return Logged(PleasanterSsoCheck.Error("membership-api-unavailable"));
            default:
                return Logged(PleasanterSsoCheck.Error("membership-failed"));
        }
    }

    private PleasanterSsoCheck Logged(PleasanterSsoCheck check)
    {
        logger.LogWarning("Pleasanter のログインを確かめられないか、許可されませんでした（{Status}、{Reason}）。", check.Status, check.Reason);
        return check;
    }

    /// <summary>SessionLink の失敗の理由を、監査ログの短い印にする。</summary>
    public static string Code(SessionFailureReason reason) => reason switch
    {
        SessionFailureReason.Redirect => "redirect",
        SessionFailureReason.NotJson => "not-json",
        SessionFailureReason.UnexpectedStatus => "unexpected-status",
        SessionFailureReason.ResponseTooLarge => "too-large",
        SessionFailureReason.Timeout => "timeout",
        SessionFailureReason.Unreachable => "unreachable",
        SessionFailureReason.UnexpectedShape => "unexpected-shape",
        SessionFailureReason.NotSingle => "not-single",
        _ => "failed",
    };
}

/// <summary>再検証の結果。</summary>
public enum PleasanterSsoRevalidation
{
    /// <summary>Pleasanter のログインで入ったセッションではない。何もしない。</summary>
    NotApplicable,

    /// <summary>まだ間隔内、または問い合わせて同じ人だった。<b>通す。</b></summary>
    Valid,

    /// <summary>Pleasanter でログアウト済み・別人・所属が外れた・機能が無効。<b>本ツールからも落とす。</b></summary>
    Rejected,

    /// <summary>Pleasanter に問い合わせられなかった。<b>本ツールからも落とし、503 を返す。</b></summary>
    UpstreamError,
}

/// <summary>
/// Pleasanter のログインで入ったセッションを、一定間隔で Pleasanter に確かめ直す。
/// 最後に確かめた時刻は<b>セッションの行</b>に持つので、複数台でも・再起動しても揃う。
/// ⚠️ <b>問い合わせられなかったときにセッションを延ばさない。</b>
/// </summary>
public sealed class PleasanterSsoSessionRevalidator(
    PleasanterSsoAdminSettings settings,
    PleasanterSsoVerification verification,
    AdminSessionStore sessions,
    TimeProvider time,
    ILogger<PleasanterSsoSessionRevalidator> logger)
{
    /// <summary>要求のセッションを必要なら確かめ直す。通らなければ、セッションを消す。</summary>
    public async Task<PleasanterSsoRevalidation> RevalidateAsync(HttpContext http, string sessionId, CancellationToken cancellationToken)
    {
        var session = await sessions.FindAsync(sessionId, cancellationToken).ConfigureAwait(false);
        if (session?.Pleasanter is not { } keys)
        {
            return PleasanterSsoRevalidation.NotApplicable;
        }

        var outcome = await CheckAsync(http, sessionId, keys, cancellationToken).ConfigureAwait(false);
        if (outcome is PleasanterSsoRevalidation.Rejected or PleasanterSsoRevalidation.UpstreamError)
        {
            await sessions.DeleteAsync(sessionId, cancellationToken).ConfigureAwait(false);
        }

        return outcome;
    }

    private async Task<PleasanterSsoRevalidation> CheckAsync(HttpContext http, string sessionId, PleasanterSsoKeys keys, CancellationToken cancellationToken)
    {
        if (!settings.Enabled)
        {
            // 確かめる手段が無いセッションは残さない。機能を止めたら、それで入った人も落とす
            logger.LogInformation("Pleasanter のログインが無効になったため、それで入ったセッションを終了します。");
            return PleasanterSsoRevalidation.Rejected;
        }

        var now = time.GetUtcNow();
        if (now - keys.VerifiedAt < settings.RevalidateInterval)
        {
            return PleasanterSsoRevalidation.Valid;
        }

        var result = await verification.CheckAsync(http, cancellationToken).ConfigureAwait(false);
        switch (result.Status)
        {
            case PleasanterSsoCheckStatus.Authenticated when result.TenantId == keys.TenantId && result.UserId == keys.UserId:
                await sessions.TouchPleasanterVerifiedAsync(sessionId, now, cancellationToken).ConfigureAwait(false);
                return PleasanterSsoRevalidation.Valid;

            case PleasanterSsoCheckStatus.Authenticated:
                logger.LogWarning("Pleasanter のログインが別の利用者に替わったため、セッションを終了します。");
                return PleasanterSsoRevalidation.Rejected;

            case PleasanterSsoCheckStatus.NotAllowed:
            case PleasanterSsoCheckStatus.Unauthenticated:
                logger.LogInformation("Pleasanter でのログインまたは所属が許可されないため、セッションを終了します（{Reason}）。", result.Reason);
                return PleasanterSsoRevalidation.Rejected;

            default:
                logger.LogWarning("Pleasanter に確かめ直せなかったため、セッションを終了します（{Reason}）。", result.Reason);
                return PleasanterSsoRevalidation.UpstreamError;
        }
    }
}

/// <summary>Pleasanter のログインで管理画面へ入る入口。<b>既定は無効。</b>無効な間、入口は 404。</summary>
/// <remarks>
/// 流れ: 画面が <c>POST /api/auth/pleasanter-sso/check</c> を呼ぶ。サーバはブラウザから届いた Pleasanter の cookie を Pleasanter の API へ転送し、
/// 本人が返れば本ツールの管理者へ結び付けて cookie を出す。ログインしていなければ、画面は Pleasanter のログイン画面を別窓で開き、済むまで繰り返し呼ぶ。
/// 失敗の理由は決まった印（<c>code</c>）だけを返す。詳しい理由はログと監査ログ。API キーはブラウザへ渡さない。
/// SessionLink の <c>PleasanterSessionHandoff</c> は使わない（ClaimsPrincipal と自動ログインの流れが前提で、2 要素・<c>code</c> を返す本ツールの流れに合わない）。
/// </remarks>
public static class PleasanterSsoEndpoints
{
    /// <summary>入口を登録する。</summary>
    public static void MapPleasanterSso(this WebApplication app)
    {
        // 本文は JSON で受ける（中身は空でよい）。他所の form からは application/json を送れないので、別サイトから勝手にログインさせられない
        app.MapPost("/api/auth/pleasanter-sso/check", CheckAsync);
    }

    /// <summary>同一オリジンの要求か（<c>Sec-Fetch-Site</c>、無ければ <c>Origin</c> と Host の突き合わせ）。</summary>
    public static bool IsSameOrigin(HttpContext http)
    {
        var site = http.Request.Headers["Sec-Fetch-Site"].ToString();
        if (site.Length > 0)
        {
            return site is "same-origin" or "none";
        }

        var origin = http.Request.Headers.Origin.ToString();
        return origin.Length == 0
            || (Uri.TryCreate(origin, UriKind.Absolute, out var uri) && string.Equals(uri.Authority, http.Request.Host.Value, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<IResult> CheckAsync(
        HttpContext http,
        PleasanterSsoCheckRequest request,
        PleasanterSsoAdminSettings settings,
        PleasanterSsoVerification verification,
        ExternalSignIn external,
        AdminAuthService auth,
        AdminAuthOptions authOptions,
        AdminSessionStore sessions,
        TimeProvider time)
    {
        _ = request;
        var ct = http.RequestAborted;
        var ip = AdminEndpoints.ClientIp(http);
        if (!IsSameOrigin(http))
        {
            return Results.Json(new { error = "他のサイトからの要求は受け付けません。" }, statusCode: StatusCodes.Status403Forbidden);
        }

        if (!settings.Enabled)
        {
            return Results.NotFound();
        }

        // 最初の管理者を Pleasanter から作らせない（誰でも全権を取れてしまう）
        if (await auth.NeedsSetupAsync(ct).ConfigureAwait(false))
        {
            return Results.Json(new { code = "setup-required" }, statusCode: StatusCodes.Status409Conflict);
        }

        var verified = await verification.CheckAsync(http, ct).ConfigureAwait(false);
        switch (verified.Status)
        {
            case PleasanterSsoCheckStatus.Unauthenticated:
                // まだログインしていないだけ。画面は待つ間これを繰り返すので記録しない
                return Results.Json(new { status = "unauthenticated" });
            case PleasanterSsoCheckStatus.NotAllowed:
                await auth.AuditAsync("login.pleasanter", false, 403, null, null, null, $"not-allowed:{verified.Reason}", ip, ct).ConfigureAwait(false);
                return Results.Json(new { code = "not-allowed" }, statusCode: StatusCodes.Status403Forbidden);
            case PleasanterSsoCheckStatus.UpstreamError when verified.Reason is "api-unavailable" or "membership-api-unavailable":
                // 利用者の API 利用が禁止。再試行では直らないので、画面は管理者への依頼を案内する
                await auth.AuditAsync("login.pleasanter", false, 403, null, null, null, $"api-unavailable:{verified.Reason}", ip, ct).ConfigureAwait(false);
                return Results.Json(new { code = "api-unavailable" }, statusCode: StatusCodes.Status403Forbidden);
            case PleasanterSsoCheckStatus.UpstreamError:
                await auth.AuditAsync("login.pleasanter", false, 503, null, null, null, $"upstream-error:{verified.Reason}", ip, ct).ConfigureAwait(false);
                return Results.Json(new { code = "upstream-error" }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var register = settings.UnknownUser == PleasanterSsoUnknownUserPolicy.Register;
        if (register && !settings.HasMembershipRestriction)
        {
            // 許可する所属を決めないまま自動登録すると、Pleasanter の全利用者が入れてしまう
            await auth.AuditAsync("login.pleasanter", false, 403, null, null, null, "membership-not-configured", ip, ct).ConfigureAwait(false);
            return Results.Json(new { code = "not-allowed" }, statusCode: StatusCodes.Status403Forbidden);
        }

        var resolved = await external.ResolveAsync(verified.LoginId, register, settings.RegisterRole, ct).ConfigureAwait(false);
        switch (resolved.Outcome)
        {
            case ExternalResolveOutcome.SetupRequired:
                return Results.Json(new { code = "setup-required" }, statusCode: StatusCodes.Status409Conflict);
            case ExternalResolveOutcome.Unknown:
            case ExternalResolveOutcome.NotAllowed:
                await auth.AuditAsync("login.pleasanter", false, 403, null, null, null, "unknown-user", ip, ct).ConfigureAwait(false);
                return Results.Json(new { code = "unknown-user" }, statusCode: StatusCodes.Status403Forbidden);
            case ExternalResolveOutcome.Disabled:
                await auth.AuditAsync("login.pleasanter", false, 403, resolved.User, "adminUser", resolved.User!.Id.ToString(), "disabled", ip, ct).ConfigureAwait(false);
                return Results.Json(new { code = "disabled" }, statusCode: StatusCodes.Status403Forbidden);
            case ExternalResolveOutcome.Locked:
                await auth.AuditAsync("login.pleasanter", false, 423, resolved.User, "adminUser", resolved.User!.Id.ToString(), "locked", ip, ct).ConfigureAwait(false);
                return Results.Json(new { code = "locked" }, statusCode: StatusCodes.Status423Locked);
        }

        var user = resolved.User!;
        if (resolved.Registered)
        {
            await auth.AuditAsync("user.jit", true, 201, user, "adminUser", user.Id.ToString(), $"via=pleasanter;role={user.Role}", ip, ct).ConfigureAwait(false);
        }

        await AdminEndpoints.DiscardPreviousSessionsAsync(http, sessions, ct).ConfigureAwait(false);

        // 登録済みの 2 要素は省かせない。必須で未登録なら登録させる。それ以外はそのまま入れる
        var sso = new SessionSso(Pleasanter: new PleasanterSsoKeys(verified.TenantId, verified.UserId, time.GetUtcNow()));
        var result = await auth.SignInAsync(user, SessionVia.Pleasanter, sso, ip, http.Request.Headers.UserAgent.ToString(), ct).ConfigureAwait(false);
        var step = AdminEndpoints.ApplySignIn(http, authOptions, result);
        return Results.Json(new { status = "signedIn", next = step });
    }

    /// <summary>確認の入口の本文。中身は使わない（JSON で送らせるためだけにある）。</summary>
    public sealed record PleasanterSsoCheckRequest;
}
