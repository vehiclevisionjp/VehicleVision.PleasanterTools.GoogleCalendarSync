using VehicleVision.PleasanterTools.Core.Data;
using VehicleVision.PleasanterTools.Core.Web;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

/// <summary>外部のログイン（Pleasanter SSO・SAML）で来た人を、本ツールの管理者へ結び付けた結果の種類。</summary>
public enum ExternalResolveOutcome
{
    /// <summary>管理者が決まった（既存、または自動で作った）。続きは 2 要素の方針に従う。</summary>
    Resolved,

    /// <summary>本ツールに居ない（自動で作らない設定）。</summary>
    Unknown,

    /// <summary>止められている。</summary>
    Disabled,

    /// <summary>締め出し中。<b>Pending・Session を発行しない</b>（外部ログインで、締め出しを迂回させない。Core の決定 U8）。</summary>
    Locked,

    /// <summary>許可する所属を設定していないため、自動登録しない（Pleasanter SSO）。</summary>
    NotAllowed,

    /// <summary>管理者が 0 人（最初の管理者は、外部ログインから作らせない）。</summary>
    SetupRequired,
}

/// <param name="Outcome">結果。</param>
/// <param name="User">管理者。<see cref="ExternalResolveOutcome.Unknown"/> などでは <c>null</c>。</param>
/// <param name="Registered">この回に自動で作ったか（監査ログへ残す）。</param>
public sealed record ExternalResolveResult(ExternalResolveOutcome Outcome, AdminUser? User = null, bool Registered = false);

/// <summary>
/// 外部ログインで来た人を、ログイン ID で本ツールの管理者へ結び付ける（Pleasanter SSO と SAML で共通）。
/// 認可は本ツールの役割で行う（外部が証明するのは「誰か」だけ）。居ない人は既定では通さず、自動登録（JIT）は
/// <c>Viewer</c> でだけ作る（パスワードは誰も知らない値）。<b>管理者が 0 人なら拒む。締め出し中・無効は、セッションを出さずに拒む。</b>
/// </summary>
public sealed class ExternalSignIn(AdminUserStore users, AdminAuthService auth, PasswordHasher hasher, ILogger<ExternalSignIn> logger)
{
    /// <summary>ログイン ID から管理者を決める。</summary>
    /// <param name="loginId">外部が証明したログイン ID。</param>
    /// <param name="register">未登録のとき自動で作るか。</param>
    /// <param name="registerRole">自動で作るときの役割。</param>
    /// <param name="cancellationToken">取り消し。</param>
    public async Task<ExternalResolveResult> ResolveAsync(string loginId, bool register, string registerRole, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(loginId);
        if (await users.CountAsync(cancellationToken).ConfigureAwait(false) == 0)
        {
            return new ExternalResolveResult(ExternalResolveOutcome.SetupRequired);
        }

        var trimmed = loginId.Trim();
        var registered = false;
        var user = (await users.FindForLoginAsync(trimmed, cancellationToken).ConfigureAwait(false))?.User;
        if (user is null)
        {
            if (!register)
            {
                logger.LogInformation("外部ログインで来た利用者は本ツールに居ないため通しませんでした。");
                return new ExternalResolveResult(ExternalResolveOutcome.Unknown);
            }

            if (registerRole == AdminRoles.Administrator || !AdminRoles.IsValid(registerRole))
            {
                // 実行時の最終確認（設定の読み取りでも弾いている）
                return new ExternalResolveResult(ExternalResolveOutcome.NotAllowed);
            }

            user = await users.CreateAsync(trimmed, hasher.Hash(AdminAuthService.Unknowable()), registerRole, AdminAuthService.DefaultLanguage, cancellationToken).ConfigureAwait(false);
            if (user is null)
            {
                // 同時に同じ人が来て、先に作られた。作られた方を使う
                user = (await users.FindForLoginAsync(trimmed, cancellationToken).ConfigureAwait(false))?.User;
                if (user is null)
                {
                    return new ExternalResolveResult(ExternalResolveOutcome.Unknown);
                }
            }
            else
            {
                registered = true;
                logger.LogInformation("外部ログインで来た利用者を {Role} として作りました。", registerRole);
            }
        }

        if (user.IsDisabled)
        {
            return new ExternalResolveResult(ExternalResolveOutcome.Disabled, user);
        }

        return user.IsLocked(auth.Now)
            ? new ExternalResolveResult(ExternalResolveOutcome.Locked, user)
            : new ExternalResolveResult(ExternalResolveOutcome.Resolved, user, registered);
    }
}
