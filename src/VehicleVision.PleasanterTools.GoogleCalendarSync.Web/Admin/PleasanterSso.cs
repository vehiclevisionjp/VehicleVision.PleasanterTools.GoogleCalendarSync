using Microsoft.Extensions.Primitives;
using VehicleVision.PleasanterTools.Core.Data;
using VehicleVision.PleasanterTools.Core.Web;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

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
    PleasanterSsoOptions options,
    IPleasanterSessionVerifier verifier,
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
        if (!options.Enabled)
        {
            // 確かめる手段が無いセッションは残さない。機能を止めたら、それで入った人も落とす
            logger.LogInformation("Pleasanter のログインが無効になったため、それで入ったセッションを終了します。");
            return PleasanterSsoRevalidation.Rejected;
        }

        var now = time.GetUtcNow();
        if (now - keys.VerifiedAt < options.RevalidateInterval)
        {
            return PleasanterSsoRevalidation.Valid;
        }

        var result = await verifier.VerifyAsync(http.Request.Headers.Cookie, options, cancellationToken).ConfigureAwait(false);
        switch (result.Status)
        {
            case PleasanterSessionStatus.Authenticated
                when result.Identity is { } identity && identity.TenantId == keys.TenantId && identity.UserId == keys.UserId:
                await sessions.TouchPleasanterVerifiedAsync(sessionId, now, cancellationToken).ConfigureAwait(false);
                return PleasanterSsoRevalidation.Valid;

            case PleasanterSessionStatus.Authenticated:
                logger.LogWarning("Pleasanter のログインが別の利用者に替わったため、セッションを終了します。");
                return PleasanterSsoRevalidation.Rejected;

            case PleasanterSessionStatus.NotAllowed:
            case PleasanterSessionStatus.Unauthenticated:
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
        PleasanterSsoOptions options,
        IPleasanterSessionVerifier verifier,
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

        if (!options.Enabled)
        {
            return Results.NotFound();
        }

        // 最初の管理者を Pleasanter から作らせない（誰でも全権を取れてしまう）
        if (await auth.NeedsSetupAsync(ct).ConfigureAwait(false))
        {
            return Results.Json(new { code = "setup-required" }, statusCode: StatusCodes.Status409Conflict);
        }

        var verification = await verifier.VerifyAsync(http.Request.Headers.Cookie, options, ct).ConfigureAwait(false);
        switch (verification.Status)
        {
            case PleasanterSessionStatus.Unauthenticated:
                // まだログインしていないだけ。画面は待つ間これを繰り返すので記録しない
                return Results.Json(new { status = "unauthenticated" });
            case PleasanterSessionStatus.NotAllowed:
                await auth.AuditAsync("login.pleasanter", false, 403, null, null, null, $"not-allowed:{verification.Reason}", ip, ct).ConfigureAwait(false);
                return Results.Json(new { code = "not-allowed" }, statusCode: StatusCodes.Status403Forbidden);
            case PleasanterSessionStatus.UpstreamError:
                await auth.AuditAsync("login.pleasanter", false, 503, null, null, null, $"upstream-error:{verification.Reason}", ip, ct).ConfigureAwait(false);
                return Results.Json(new { code = "upstream-error" }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var identity = verification.Identity!;
        var register = options.UnknownUser == PleasanterSsoUnknownUserPolicy.Register;
        if (register && !options.HasMembershipRestriction)
        {
            // 許可する所属を決めないまま自動登録すると、Pleasanter の全利用者が入れてしまう
            await auth.AuditAsync("login.pleasanter", false, 403, null, null, null, "membership-not-configured", ip, ct).ConfigureAwait(false);
            return Results.Json(new { code = "not-allowed" }, statusCode: StatusCodes.Status403Forbidden);
        }

        var resolved = await external.ResolveAsync(identity.LoginId, register, options.RegisterRole, ct).ConfigureAwait(false);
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
        var sso = new SessionSso(Pleasanter: new PleasanterSsoKeys(identity.TenantId, identity.UserId, time.GetUtcNow()));
        var result = await auth.SignInAsync(user, SessionVia.Pleasanter, sso, ip, http.Request.Headers.UserAgent.ToString(), ct).ConfigureAwait(false);
        var step = AdminEndpoints.ApplySignIn(http, authOptions, result);
        return Results.Json(new { status = "signedIn", next = step });
    }

    /// <summary>確認の入口の本文。中身は使わない（JSON で送らせるためだけにある）。</summary>
    public sealed record PleasanterSsoCheckRequest;
}
