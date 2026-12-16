using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VehicleVision.PleasanterTools.Core.Data;
using VehicleVision.PleasanterTools.Core.Web;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

/// <summary>管理者の認証の設定。</summary>
public sealed class AdminAuthOptions
{
    /// <summary>この回数だけ続けてパスワードを間違えると、ロックする。</summary>
    public int LockoutThreshold { get; init; } = 5;

    /// <summary>ロックする時間。</summary>
    public TimeSpan LockoutDuration { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>セッションの寿命。</summary>
    public TimeSpan SessionLifetime { get; init; } = TimeSpan.FromHours(8);

    /// <summary>1 分あたりの、同じ接続元からのログインの試行の上限。</summary>
    public int LoginAttemptsPerMinutePerIp { get; init; } = 20;

    /// <summary>パスワードの後の、2 要素の確認の期限(この間に、コードを入力する)。</summary>
    public TimeSpan PendingLifetime { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>認証アプリに表示する名前。</summary>
    public string TotpIssuer { get; init; } = "Google Calendar Sync";

    /// <summary>1 分あたりの、同じログイン ID へのログインの試行の上限。</summary>
    public int LoginAttemptsPerMinutePerLoginId { get; init; } = 10;

    /// <summary>最初の管理者を作るときに示す合言葉。<b>未設定なら、最初の管理者は作れない</b>（誰かに先を越されないため）。</summary>
    public string? SetupToken { get; init; }

    /// <summary>Cookie に <c>Secure</c> を付ける。既定は付ける（HTTPS の前提）。HTTP の試験でだけ外す。</summary>
    public bool SecureCookie { get; init; } = true;

    /// <summary>2 要素の方針（外部設定 <c>Admin:TwoFactor</c>。画面から変えない）。既定は <see cref="TwoFactorPolicy.Optional"/>。</summary>
    public TwoFactorPolicy TwoFactor { get; init; } = TwoFactorPolicy.Optional;

    /// <summary>招待の有効期間（1 回限り）。</summary>
    public TimeSpan InvitationLifetime { get; init; } = TimeSpan.FromHours(48);

    /// <summary>登録し直しの途中（Reenroll）の有効期間。延長しない。</summary>
    public TimeSpan ReenrollLifetime { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>外部設定から読む。<b>知らない 2 要素の方針は、起動時に止める</b>（誤記で保護を外さない）。</summary>
    /// <exception cref="InvalidOperationException">2 要素の方針の値が不正。</exception>
    /// <summary>
    /// 外から見た本ツールの URL(SAML の ACS の宛先を作るのに使う)。<b>設定すれば要求の Host を信じない</b>(リバースプロキシの後ろでは設定する)。
    /// 空なら要求から作る。<c>http(s)</c> の絶対 URL だけ。
    /// </summary>
    public string? PublicBaseUrl { get; init; }

    private static string? NormalizePublicBaseUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) || !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new InvalidOperationException("Admin:PublicBaseUrl は http(s) の絶対 URL で書いてください(問い合わせ文字列・資格情報は不可)。");
        }

        return uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }

    public static AdminAuthOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var raw = configuration["Admin:TwoFactor"]?.Trim();
        var policy = TwoFactorPolicy.Optional;
        if (!string.IsNullOrEmpty(raw) && !Enum.TryParse(raw, ignoreCase: true, out policy))
        {
            throw new InvalidOperationException("Admin:TwoFactor の値が不正です。Required / Optional / Disabled のいずれかを指定してください。");
        }

        if (!Enum.IsDefined(policy))
        {
            throw new InvalidOperationException("Admin:TwoFactor の値が不正です。Required / Optional / Disabled のいずれかを指定してください。");
        }

        return new AdminAuthOptions
        {
            SetupToken = configuration["Admin:SetupToken"],
            SecureCookie = configuration.GetValue("Admin:SecureCookie", true),
            TwoFactor = policy,
            PublicBaseUrl = NormalizePublicBaseUrl(configuration["Admin:PublicBaseUrl"]),
        };
    }
}

/// <summary>2 要素の方針。<b>登録済みの人には、どの方針でも 2 要素を求める</b>（設定 1 つで既存の保護を外さない）。</summary>
public enum TwoFactorPolicy
{
    /// <summary>任意（既定）。登録は本人が選ぶ。</summary>
    Optional = 0,

    /// <summary>必須。未登録の人は、ログイン直後に登録へ進ませる（登録するまで管理 API は使えない）。</summary>
    Required = 1,

    /// <summary>新しい登録を受け付けない（登録済みの人の 2 要素は残る）。</summary>
    Disabled = 2,
}

/// <summary>ログインの結果の種類。</summary>
public enum LoginStatus
{
    /// <summary>成功。</summary>
    Succeeded,

    /// <summary>ID かパスワードが違う、無効化、ロック中。<b>外へは区別せず、同じ応答にする</b>（利用者の有無を教えない）。</summary>
    Failed,

    /// <summary>試行が多すぎる。</summary>
    RateLimited,

    /// <summary>締め出し中（5 回の失敗の次の試行から。正しい資格情報でも通さない）。</summary>
    Locked,

    /// <summary>入れるが、2 要素を<b>必須</b>にしているのに未登録。Pending のまま、登録へ進ませる。</summary>
    EnrollRequired,

    /// <summary>パスワードは合った。2 要素の確認(TOTP か復旧コード)が要る。まだ管理 API は使えない。</summary>
    TotpRequired,
}

/// <summary>ログインの結果。</summary>
public sealed record LoginResult(LoginStatus Status, string? SessionId = null, AdminUser? User = null, int RecoveryCodesLeft = 0);

/// <summary>最初の管理者の作成の結果。</summary>
public enum SetupStatus
{
    /// <summary>作成した。</summary>
    Created,

    /// <summary>すでに管理者がいる。</summary>
    AlreadySetUp,

    /// <summary>合言葉が未設定か、違う。</summary>
    Forbidden,

    /// <summary>入力が不正（理由は <see cref="SetupResult.Message"/>）。</summary>
    Invalid,
}

/// <summary>最初の管理者の作成の結果。</summary>
public sealed record SetupResult(SetupStatus Status, string? Message = null);

/// <summary>
/// 管理者の認証・セッション・利用者の管理（Issue #49）。Core.Data の共有部品（利用者・セッション・監査ログ・試行回数の制限）の上に載せる。
/// <b>パスワード・合言葉・セッション ID は、監査ログにもログにも書かない。</b>
/// </summary>
public sealed class AdminAuthService(
    AdminUserStore users,
    AdminSessionStore sessions,
    AdminInvitationStore invitations,
    AuditLogStore audit,
    RateLimitStore rateLimits,
    PasswordHasher hasher,
    AdminAuthOptions options,
    TimeProvider time)
{
    /// <summary>画面の言語の既定。</summary>
    public const string DefaultLanguage = "ja";

    /// <summary>登録し直しの途中のセッションの段階名（<c>Core_AdminSessions.Kind</c>。Core の標準の段階（Pending・Session）に足す）。</summary>
    public const string ReenrollKind = "Reenroll";

    private const int LoginIdMaxLength = 64;

    /// <summary>外部ログイン(SAML)の入口を、同じ接続元から 1 分に叩ける回数で絞る。超えたら <c>true</c>。</summary>
    public async Task<bool> ExternalLoginRateLimitedAsync(string? ip, CancellationToken cancellationToken)
    {
        var window = time.GetUtcNow().ToUnixTimeSeconds() / 60;
        return await rateLimits.HitAsync("external:ip:" + Digest(ip ?? "unknown"), window, cancellationToken).ConfigureAwait(false) > options.LoginAttemptsPerMinutePerIp;
    }

    /// <summary>ログインの途中(Pending)なら、続きの段階。<c>totp</c>(登録済みでコード待ち)・<c>enroll</c>(登録待ち)。途中でなければ <c>null</c>。</summary>
    public async Task<string?> PendingStepAsync(string? sessionId, CancellationToken cancellationToken)
    {
        var found = await FindPendingUserAsync(sessionId, cancellationToken).ConfigureAwait(false);
        return found is null ? null : found.Value.User.TotpEnabled ? "totp" : "enroll";
    }

    /// <summary>いまの時刻（外部ログインの締め出しの判定用）。</summary>
    public DateTimeOffset Now => time.GetUtcNow();

    /// <summary>まだ管理者が 1 人もいないか。</summary>
    public async Task<bool> NeedsSetupAsync(CancellationToken cancellationToken) =>
        await users.CountAsync(cancellationToken).ConfigureAwait(false) == 0;

    /// <summary>最初の管理者を作る。管理者がいない間だけ、合言葉を示した者に許す。</summary>
    public async Task<SetupResult> SetupFirstAdminAsync(string? setupToken, string? loginId, string? password, string? ip, CancellationToken cancellationToken)
    {
        if (!await NeedsSetupAsync(cancellationToken).ConfigureAwait(false))
        {
            return new SetupResult(SetupStatus.AlreadySetUp);
        }

        if (!TokenMatches(options.SetupToken, setupToken))
        {
            await AuditAsync("setup", false, 403, null, null, null, "forbidden", ip, cancellationToken).ConfigureAwait(false);
            return new SetupResult(SetupStatus.Forbidden);
        }

        var invalid = ValidateNew(loginId, password);
        if (invalid is not null)
        {
            return new SetupResult(SetupStatus.Invalid, invalid);
        }

        // 同時に 2 人が作ろうとした場合は、片方だけが作れる（もう一方は null）
        var created = await users.CreateFirstAsync(loginId!.Trim(), hasher.Hash(password!), DefaultLanguage, cancellationToken).ConfigureAwait(false);
        if (created is null)
        {
            return new SetupResult(SetupStatus.AlreadySetUp);
        }

        await AuditAsync("setup", true, 201, created, "adminUser", created.Id.ToString(), null, ip, cancellationToken).ConfigureAwait(false);
        return new SetupResult(SetupStatus.Created);
    }

    /// <summary>ログインする。成功するとセッションを作る。</summary>
    public async Task<LoginResult> LoginAsync(string? loginId, string? password, string? ip, string? userAgent, CancellationToken cancellationToken)
    {
        loginId = (loginId ?? "").Trim();
        password ??= "";
        if (loginId.Length is 0 or > LoginIdMaxLength || password.Length is 0 or > PasswordPolicy.MaxLength)
        {
            // 入口で弾く（長大な入力でハッシュ計算を重くされない）
            await AuditAsync("login", false, 401, null, null, null, "malformed", ip, cancellationToken).ConfigureAwait(false);
            return new LoginResult(LoginStatus.Failed);
        }

        var window = time.GetUtcNow().ToUnixTimeSeconds() / 60;
        var byIp = await rateLimits.HitAsync("login:ip:" + Digest(ip ?? "unknown"), window, cancellationToken).ConfigureAwait(false);
        var byId = await rateLimits.HitAsync("login:id:" + Digest(loginId.ToLowerInvariant()), window, cancellationToken).ConfigureAwait(false);
        if (byIp > options.LoginAttemptsPerMinutePerIp || byId > options.LoginAttemptsPerMinutePerLoginId)
        {
            await AuditAsync("login", false, 429, null, null, null, "rateLimited", ip, cancellationToken).ConfigureAwait(false);
            return new LoginResult(LoginStatus.RateLimited);
        }

        var found = await users.FindForLoginAsync(loginId, cancellationToken).ConfigureAwait(false);
        if (found is null)
        {
            hasher.SpendTime(password);
            await AuditAsync("login", false, 401, null, null, null, "unknownUser", ip, cancellationToken).ConfigureAwait(false);
            return new LoginResult(LoginStatus.Failed);
        }

        var (user, hash) = found.Value;
        var now = time.GetUtcNow();
        if (user.IsDisabled)
        {
            hasher.SpendTime(password);
            await AuditAsync("login", false, 401, user, "adminUser", user.Id.ToString(), "disabled", ip, cancellationToken).ConfigureAwait(false);
            return new LoginResult(LoginStatus.Failed);
        }

        if (user.IsLocked(now))
        {
            // 上限に達した失敗は 401（理由を区別しない）。その次の試行から、正しい資格情報でも 423
            hasher.SpendTime(password);
            await AuditAsync("login", false, 423, user, "adminUser", user.Id.ToString(), "locked", ip, cancellationToken).ConfigureAwait(false);
            return new LoginResult(LoginStatus.Locked);
        }

        if (!hasher.Verify(password, hash))
        {
            var failure = await users.RecordFailureAsync(user.Id, options.LockoutThreshold, options.LockoutDuration, cancellationToken).ConfigureAwait(false);
            await AuditAsync("login", false, 401, user, "adminUser", user.Id.ToString(), failure.LockedUntil is null ? "badPassword" : "lockedNow", ip, cancellationToken).ConfigureAwait(false);
            return new LoginResult(LoginStatus.Failed);
        }

        return await SignInAsync(user, SessionVia.Password, null, ip, userAgent, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 本人が確かめられたあとの共通の入口（パスワード・招待の受け取り・外部ログイン）。<b>2 要素の方針をここで当てる</b>。
    /// 登録済みの人は、どの経路で来ても 2 要素を省かせない。必須で未登録なら、Pending のまま登録へ進ませる。
    /// それ以外は、そのままセッションを作る。外部ログインの値（<paramref name="sso"/>）は、Pending から Session へ引き継ぐ。
    /// </summary>
    public async Task<LoginResult> SignInAsync(AdminUser user, string via, SessionSso? sso, string? ip, string? userAgent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (user.TotpEnabled || options.TwoFactor == TwoFactorPolicy.Required)
        {
            // 資格情報だけでは、管理 API を使えない。短い期限の Pending のセッションを渡し、コードの確認（か登録）へ進ませる
            var pending = await sessions.CreateWithViaAsync(user.Id, AdminSessionKinds.Pending, options.PendingLifetime, via, cancellationToken, AuditText.Safe(ip, 64), AuditText.Safe(userAgent, 200), sso).ConfigureAwait(false);
            var step = user.TotpEnabled ? LoginStatus.TotpRequired : LoginStatus.EnrollRequired;
            await AuditAsync($"login.{via}", true, 200, user, "adminUser", user.Id.ToString(), step == LoginStatus.TotpRequired ? "totpRequired" : "enrollRequired", ip, cancellationToken).ConfigureAwait(false);
            return new LoginResult(step, pending, user);
        }

        return await CompleteLoginAsync(user, via, sso, ip, userAgent, cancellationToken).ConfigureAwait(false);
    }

    private async Task<LoginResult> CompleteLoginAsync(AdminUser user, string via, SessionSso? sso, string? ip, string? userAgent, CancellationToken cancellationToken)
    {
        await users.RecordSuccessAsync(user.Id, cancellationToken).ConfigureAwait(false);
        var sessionId = await sessions.CreateWithViaAsync(user.Id, AdminSessionKinds.Session, options.SessionLifetime, via, cancellationToken, AuditText.Safe(ip, 64), AuditText.Safe(userAgent, 200), sso).ConfigureAwait(false);
        await AuditAsync("login", true, 200, user, "adminUser", user.Id.ToString(), via == SessionVia.Password ? null : $"via={via}", ip, cancellationToken).ConfigureAwait(false);
        return new LoginResult(LoginStatus.Succeeded, sessionId, user);
    }

    /// <summary>
    /// 2 要素の確認(TOTP のコード)。<paramref name="pendingSessionId"/> は、パスワードの後に渡した Pending のセッション。
    /// 通れば Pending を消して、本物のセッションを作る。コードの間違いは、パスワードの間違いと同じロックアウトに数える。
    /// 同じステップのコードの再利用は、合っていても拒む。
    /// </summary>
    public async Task<LoginResult> LoginTotpAsync(string? pendingSessionId, string? code, string? ip, string? userAgent, CancellationToken cancellationToken) =>
        await SecondFactorAsync(pendingSessionId, "login.totp", ip, userAgent, cancellationToken, async user =>
        {
            var secret = await users.GetTotpSecretAsync(user.Id, cancellationToken).ConfigureAwait(false);
            var step = string.IsNullOrEmpty(secret) ? null : Totp.Verify(secret, code, time.GetUtcNow());
            return step is not null && await users.TryUseTotpStepAsync(user.Id, step.Value, cancellationToken).ConfigureAwait(false);
        }).ConfigureAwait(false);

    /// <summary>2 要素の確認(復旧コード)。使ったコードは消える。</summary>
    public async Task<LoginResult> LoginRecoveryAsync(string? pendingSessionId, string? code, string? ip, string? userAgent, CancellationToken cancellationToken)
    {
        var result = await SecondFactorAsync(pendingSessionId, "login.recovery", ip, userAgent, cancellationToken, async user =>
        {
            // 保管はハッシュ(salt 付き)なので、未使用のものと 1 つずつ照合し、合ったものを(1 回だけ)使用済みにする
            var unused = await users.ListUnusedRecoveryCodeHashesAsync(user.Id, cancellationToken).ConfigureAwait(false);
            var matched = Totp.FindRecoveryHash(code, unused);
            return matched is not null
                && await users.TryUseRecoveryCodeAsync(user.Id, matched, cancellationToken).ConfigureAwait(false);
        }).ConfigureAwait(false);
        if (result is { Status: LoginStatus.Succeeded, User: not null })
        {
            var left = await users.CountRecoveryCodesAsync(result.User.Id, cancellationToken).ConfigureAwait(false);
            return result with { RecoveryCodesLeft = left };
        }

        return result;
    }

    private async Task<LoginResult> SecondFactorAsync(
        string? pendingSessionId, string action, string? ip, string? userAgent, CancellationToken cancellationToken, Func<AdminUser, Task<bool>> verify)
    {
        var pending = string.IsNullOrEmpty(pendingSessionId) || pendingSessionId.Length > 256
            ? null
            : await sessions.FindAsync(pendingSessionId, cancellationToken).ConfigureAwait(false);
        if (pending is null || pending.Kind != AdminSessionKinds.Pending || pending.ExpiresAt <= time.GetUtcNow())
        {
            await AuditAsync(action, false, 401, null, null, null, "noPending", ip, cancellationToken).ConfigureAwait(false);
            return new LoginResult(LoginStatus.Failed);
        }

        var user = await users.FindByIdAsync(pending.UserId, cancellationToken).ConfigureAwait(false);
        var window = time.GetUtcNow().ToUnixTimeSeconds() / 60;
        var attempts = await rateLimits.HitAsync("totp:" + pending.UserId.ToString("N"), window, cancellationToken).ConfigureAwait(false);
        if (user is null || user.IsDisabled || !user.TotpEnabled)
        {
            await sessions.DeleteAsync(pendingSessionId!, cancellationToken).ConfigureAwait(false);
            await AuditAsync(action, false, 401, user, "adminUser", pending.UserId.ToString(), "unavailable", ip, cancellationToken).ConfigureAwait(false);
            return new LoginResult(LoginStatus.Failed);
        }

        if (user.IsLocked(time.GetUtcNow()))
        {
            // 締め出し中。Pending を消し、パスワードからやり直させる
            await sessions.DeleteAsync(pendingSessionId!, cancellationToken).ConfigureAwait(false);
            await AuditAsync(action, false, 423, user, "adminUser", user.Id.ToString(), "locked", ip, cancellationToken).ConfigureAwait(false);
            return new LoginResult(LoginStatus.Locked);
        }

        if (attempts > options.LoginAttemptsPerMinutePerLoginId)
        {
            await AuditAsync(action, false, 429, user, "adminUser", user.Id.ToString(), "rateLimited", ip, cancellationToken).ConfigureAwait(false);
            return new LoginResult(LoginStatus.RateLimited);
        }

        if (!await verify(user).ConfigureAwait(false))
        {
            var failure = await users.RecordFailureAsync(user.Id, options.LockoutThreshold, options.LockoutDuration, cancellationToken).ConfigureAwait(false);
            if (failure.LockedUntil is not null)
            {
                // ロックされたら、Pending も捨てる(パスワードから、やり直させる)
                await sessions.DeleteAsync(pendingSessionId!, cancellationToken).ConfigureAwait(false);
            }

            await AuditAsync(action, false, 401, user, "adminUser", user.Id.ToString(), failure.LockedUntil is null ? "badCode" : "lockedNow", ip, cancellationToken).ConfigureAwait(false);
            return new LoginResult(LoginStatus.Failed);
        }

        var carried = await sessions.GetSsoAsync(pendingSessionId!, cancellationToken).ConfigureAwait(false);
        await sessions.DeleteAsync(pendingSessionId!, cancellationToken).ConfigureAwait(false);
        var done = await CompleteLoginAsync(user, ViaOf(carried), carried, ip, userAgent, cancellationToken).ConfigureAwait(false);
        await AuditAsync(action, true, 200, user, "adminUser", user.Id.ToString(), null, ip, cancellationToken).ConfigureAwait(false);
        return done;
    }

    /// <summary>外へ返す、登録の開始の結果。</summary>
    public enum EnrollStatus
    {
        /// <summary>始めた。</summary>
        Ok,

        /// <summary>Pending（ログイン途中）が無い・期限切れ・別の段階。</summary>
        NoPending,

        /// <summary>すでに登録済みの人は、ログイン途中の登録は使えない（パスワードだけで自分の鍵へ差し替えて入れてしまうため）。</summary>
        AlreadyEnrolled,

        /// <summary>方針が <see cref="TwoFactorPolicy.Disabled"/>。</summary>
        PolicyDisabled,

        /// <summary>パスワードの再確認が違う。</summary>
        PasswordRejected,

        /// <summary>締め出し中。</summary>
        Locked,

        /// <summary>試行が多すぎる。</summary>
        RateLimited,

        /// <summary>登録し直しの途中（Reenroll）が無い・期限切れ・別の人。</summary>
        RestartRequired,

        /// <summary>途中の鍵が無い、またはコードが合わない。</summary>
        CodeMismatch,

        /// <summary>方針が必須のため、解除できない。</summary>
        PolicyRequired,
    }

    /// <summary>登録の開始の結果。<paramref name="ReenrollId"/> はログイン後の登録し直しで返す Reenroll の ID。</summary>
    public sealed record EnrollBegin(EnrollStatus Status, string? Secret = null, string? Uri = null, string? ReenrollId = null);

    /// <summary>登録の完了の結果。ログイン途中の登録では <paramref name="SessionId"/> に本物のセッションが入る。</summary>
    public sealed record EnrollComplete(EnrollStatus Status, IReadOnlyList<string>? RecoveryCodes = null, string? SessionId = null, AdminUser? User = null);

    private async Task<(AdminSession Pending, AdminUser User)?> FindPendingUserAsync(string? pendingSessionId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(pendingSessionId) || pendingSessionId.Length > 256)
        {
            return null;
        }

        var pending = await sessions.FindAsync(pendingSessionId, cancellationToken).ConfigureAwait(false);
        if (pending is null || pending.Kind != AdminSessionKinds.Pending || pending.ExpiresAt <= time.GetUtcNow())
        {
            return null;
        }

        var user = await users.FindByIdAsync(pending.UserId, cancellationToken).ConfigureAwait(false);
        return user is null || user.IsDisabled ? null : (pending, user);
    }

    private async Task<bool> RateLimitedAsync(string kind, Guid userId, CancellationToken cancellationToken)
    {
        var window = time.GetUtcNow().ToUnixTimeSeconds() / 60;
        var attempts = await rateLimits.HitAsync($"{kind}:{userId:N}", window, cancellationToken).ConfigureAwait(false);
        return attempts > options.LoginAttemptsPerMinutePerLoginId;
    }

    /// <summary>
    /// ログイン途中（Pending）の登録の開始。<b>2 要素を必須にしていて、まだ登録していない人</b>だけが使える。
    /// 登録済みの人は使えない（T2）。秘密鍵はサーバが作って預け、画面から受け取らない（T6）。
    /// </summary>
    public async Task<EnrollBegin> BeginPendingEnrollAsync(string? pendingSessionId, string? ip, CancellationToken cancellationToken)
    {
        var found = await FindPendingUserAsync(pendingSessionId, cancellationToken).ConfigureAwait(false);
        if (found is null)
        {
            await AuditAsync("totp.begin", false, 401, null, null, null, "noPending", ip, cancellationToken).ConfigureAwait(false);
            return new EnrollBegin(EnrollStatus.NoPending);
        }

        var user = found.Value.User;
        if (user.TotpEnabled)
        {
            await AuditAsync("totp.begin", false, 403, user, "adminUser", user.Id.ToString(), "alreadyEnrolled", ip, cancellationToken).ConfigureAwait(false);
            return new EnrollBegin(EnrollStatus.AlreadyEnrolled);
        }

        if (options.TwoFactor == TwoFactorPolicy.Disabled)
        {
            return new EnrollBegin(EnrollStatus.PolicyDisabled);
        }

        if (await RateLimitedAsync("enroll", user.Id, cancellationToken).ConfigureAwait(false))
        {
            return new EnrollBegin(EnrollStatus.RateLimited);
        }

        var secret = Totp.GenerateSecret();
        await users.SetTotpPendingAsync(user.Id, secret, cancellationToken).ConfigureAwait(false);
        await AuditAsync("totp.begin", true, 200, user, "adminUser", user.Id.ToString(), "pending", ip, cancellationToken).ConfigureAwait(false);
        return new EnrollBegin(EnrollStatus.Ok, secret, Totp.ProvisioningUri(options.TotpIssuer, user.LoginId, secret));
    }

    /// <summary>ログイン途中の登録の完了。コードが合えば有効にし、復旧コードを返し、Pending を本物のセッションへ替える。</summary>
    public async Task<EnrollComplete> CompletePendingEnrollAsync(string? pendingSessionId, string? code, string? ip, string? userAgent, CancellationToken cancellationToken)
    {
        var found = await FindPendingUserAsync(pendingSessionId, cancellationToken).ConfigureAwait(false);
        if (found is null)
        {
            await AuditAsync("totp.enable", false, 401, null, null, null, "noPending", ip, cancellationToken).ConfigureAwait(false);
            return new EnrollComplete(EnrollStatus.NoPending);
        }

        var user = found.Value.User;
        if (user.TotpEnabled)
        {
            return new EnrollComplete(EnrollStatus.AlreadyEnrolled);
        }

        if (options.TwoFactor == TwoFactorPolicy.Disabled)
        {
            return new EnrollComplete(EnrollStatus.PolicyDisabled);
        }

        if (await RateLimitedAsync("enroll", user.Id, cancellationToken).ConfigureAwait(false))
        {
            return new EnrollComplete(EnrollStatus.RateLimited);
        }

        var secret = await users.GetTotpPendingAsync(user.Id, cancellationToken).ConfigureAwait(false);
        var step = string.IsNullOrEmpty(secret) ? null : Totp.Verify(secret, code, time.GetUtcNow());
        if (step is null)
        {
            await AuditAsync("totp.enable", false, 400, user, "adminUser", user.Id.ToString(), string.IsNullOrEmpty(secret) ? "notStarted" : "badCode", ip, cancellationToken).ConfigureAwait(false);
            return new EnrollComplete(EnrollStatus.CodeMismatch);
        }

        var codes = Totp.GenerateRecoveryCodes();
        await users.EnableTotpAsync(user.Id, secret!, step.Value, codes.Select(Totp.HashRecoveryCode).ToList(), cancellationToken).ConfigureAwait(false);
        await AuditAsync("totp.enable", true, 200, user, "adminUser", user.Id.ToString(), "enroll", ip, cancellationToken).ConfigureAwait(false);

        var carried = await sessions.GetSsoAsync(pendingSessionId!, cancellationToken).ConfigureAwait(false);
        await sessions.DeleteAsync(pendingSessionId!, cancellationToken).ConfigureAwait(false);
        var done = await CompleteLoginAsync(user, ViaOf(carried), carried, ip, userAgent, cancellationToken).ConfigureAwait(false);
        return new EnrollComplete(EnrollStatus.Ok, codes, done.SessionId, done.User);
    }

    /// <summary>
    /// ログイン後の TOTP の登録(し直し)の開始。<b>パスワードの再確認が要る</b>(盗まれたセッションで 2 要素を差し替えられないため)。
    /// 間違いは失敗回数に数え、締め出し中は通さない。通ると、短い期限の Reenroll を返す(<see cref="CompleteTotpAsync"/> が要る)。
    /// 登録済みの鍵と復旧コードは、ここでは変わらない(完了で置き換わる)。
    /// </summary>
    public async Task<EnrollBegin> BeginTotpAsync(AdminUser user, string? password, string? ip, CancellationToken cancellationToken)
    {
        if (options.TwoFactor == TwoFactorPolicy.Disabled)
        {
            return new EnrollBegin(EnrollStatus.PolicyDisabled);
        }

        var confirmed = await ConfirmPasswordAsync(user, password, "totp.begin", ip, cancellationToken).ConfigureAwait(false);
        if (confirmed != EnrollStatus.Ok)
        {
            return new EnrollBegin(confirmed);
        }

        if (await RateLimitedAsync("enroll", user.Id, cancellationToken).ConfigureAwait(false))
        {
            return new EnrollBegin(EnrollStatus.RateLimited);
        }

        var secret = Totp.GenerateSecret();
        await users.SetTotpPendingAsync(user.Id, secret, cancellationToken).ConfigureAwait(false);
        var reenroll = await sessions.CreateAsync(user.Id, ReenrollKind, options.ReenrollLifetime, cancellationToken).ConfigureAwait(false);
        await AuditAsync("totp.begin", true, 200, user, "adminUser", user.Id.ToString(), null, ip, cancellationToken).ConfigureAwait(false);
        return new EnrollBegin(EnrollStatus.Ok, secret, Totp.ProvisioningUri(options.TotpIssuer, user.LoginId, secret), reenroll);
    }

    /// <summary>
    /// 確認のコードが合えば、TOTP を(置き換えて)有効にし、新しい復旧コード(この 1 度だけ表示)を返す。
    /// <b>同じ人の Reenroll が要る</b>(T4)。使った Reenroll は消す。
    /// </summary>
    public async Task<EnrollComplete> CompleteTotpAsync(AdminUser user, string? reenrollId, string? code, string? ip, CancellationToken cancellationToken)
    {
        if (options.TwoFactor == TwoFactorPolicy.Disabled)
        {
            return new EnrollComplete(EnrollStatus.PolicyDisabled);
        }

        var reenroll = string.IsNullOrEmpty(reenrollId) || reenrollId.Length > 256
            ? null
            : await sessions.FindAsync(reenrollId, cancellationToken).ConfigureAwait(false);
        if (reenroll is null || reenroll.Kind != ReenrollKind || reenroll.UserId != user.Id || reenroll.ExpiresAt <= time.GetUtcNow())
        {
            await AuditAsync("totp.enable", false, 400, user, "adminUser", user.Id.ToString(), "restartRequired", ip, cancellationToken).ConfigureAwait(false);
            return new EnrollComplete(EnrollStatus.RestartRequired);
        }

        if (await RateLimitedAsync("enroll", user.Id, cancellationToken).ConfigureAwait(false))
        {
            return new EnrollComplete(EnrollStatus.RateLimited);
        }

        var secret = await users.GetTotpPendingAsync(user.Id, cancellationToken).ConfigureAwait(false);
        var step = string.IsNullOrEmpty(secret) ? null : Totp.Verify(secret, code, time.GetUtcNow());
        if (step is null)
        {
            await AuditAsync("totp.enable", false, 400, user, "adminUser", user.Id.ToString(), string.IsNullOrEmpty(secret) ? "notStarted" : "badCode", ip, cancellationToken).ConfigureAwait(false);
            return new EnrollComplete(EnrollStatus.CodeMismatch);
        }

        var codes = Totp.GenerateRecoveryCodes();
        await users.EnableTotpAsync(user.Id, secret!, step.Value, codes.Select(Totp.HashRecoveryCode).ToList(), cancellationToken).ConfigureAwait(false);
        await sessions.DeleteAsync(reenrollId!, cancellationToken).ConfigureAwait(false);
        await AuditAsync("totp.enable", true, 200, user, "adminUser", user.Id.ToString(), null, ip, cancellationToken).ConfigureAwait(false);
        return new EnrollComplete(EnrollStatus.Ok, codes);
    }

    /// <summary>自分の TOTP を無効にする(パスワードの再入力が要る)。ほかのセッションは消す。<b>方針が必須なら解除できない</b>。</summary>
    public async Task<EnrollStatus> DisableTotpAsync(AdminUser user, string sessionId, string? password, string? ip, CancellationToken cancellationToken)
    {
        if (options.TwoFactor == TwoFactorPolicy.Required)
        {
            return EnrollStatus.PolicyRequired;
        }

        var confirmed = await ConfirmPasswordAsync(user, password, "totp.disable", ip, cancellationToken).ConfigureAwait(false);
        if (confirmed != EnrollStatus.Ok)
        {
            return confirmed;
        }

        await users.DisableTotpAsync(user.Id, cancellationToken).ConfigureAwait(false);
        await sessions.DeleteForUserAsync(user.Id, sessionId, cancellationToken).ConfigureAwait(false);
        await AuditAsync("totp.disable", true, 200, user, "adminUser", user.Id.ToString(), null, ip, cancellationToken).ConfigureAwait(false);
        return EnrollStatus.Ok;
    }

    /// <summary>
    /// パスワードの再確認。間違いは、ログインと同じ失敗回数に数える(未入力は数えない)。上限に達した失敗は拒否(401)、
    /// 次の試行からは締め出し(423)。
    /// </summary>
    private async Task<EnrollStatus> ConfirmPasswordAsync(AdminUser user, string? password, string action, string? ip, CancellationToken cancellationToken)
    {
        if (user.IsLocked(time.GetUtcNow()))
        {
            await AuditAsync(action, false, 423, user, "adminUser", user.Id.ToString(), "locked", ip, cancellationToken).ConfigureAwait(false);
            return EnrollStatus.Locked;
        }

        if (string.IsNullOrEmpty(password) || password.Length > PasswordPolicy.MaxLength)
        {
            return EnrollStatus.PasswordRejected;
        }

        var found = await users.FindForLoginAsync(user.LoginId, cancellationToken).ConfigureAwait(false);
        if (found is not null && hasher.Verify(password, found.Value.Item2))
        {
            return EnrollStatus.Ok;
        }

        var failure = await users.RecordFailureAsync(user.Id, options.LockoutThreshold, options.LockoutDuration, cancellationToken).ConfigureAwait(false);
        await AuditAsync(action, false, 401, user, "adminUser", user.Id.ToString(), failure.LockedUntil is null ? "badPassword" : "lockedNow", ip, cancellationToken).ConfigureAwait(false);
        return EnrollStatus.PasswordRejected;
    }

    /// <summary>ほかの管理者の TOTP を解除する(認証アプリを失い、復旧コードも無い場合)。その利用者のセッションも消す。</summary>
    public async Task<bool> ResetUserTotpAsync(AdminUser actor, Guid id, string? ip, CancellationToken cancellationToken)
    {
        var target = await users.FindByIdAsync(id, cancellationToken).ConfigureAwait(false);
        if (target is null)
        {
            await AuditAsync("totp.reset", false, 404, actor, "adminUser", id.ToString(), "notFound", ip, cancellationToken).ConfigureAwait(false);
            return false;
        }

        await users.DisableTotpAsync(id, cancellationToken).ConfigureAwait(false);
        await sessions.DeleteForUserAsync(id, null!, cancellationToken).ConfigureAwait(false);
        await AuditAsync("totp.reset", true, 200, actor, "adminUser", id.ToString(), null, ip, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>残りの復旧コードの数。</summary>
    public Task<int> CountRecoveryCodesAsync(AdminUser user, CancellationToken cancellationToken) => users.CountRecoveryCodesAsync(user.Id, cancellationToken);

    /// <summary>セッション ID から、ログイン中の利用者を引く。期限切れ・無効化・別の種類のセッションは <see langword="null"/>。</summary>
    public async Task<AdminUser?> AuthenticateAsync(string? sessionId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(sessionId) || sessionId.Length > 256)
        {
            return null;
        }

        var session = await sessions.FindAsync(sessionId, cancellationToken).ConfigureAwait(false);
        if (session is null || session.Kind != AdminSessionKinds.Session || session.ExpiresAt <= time.GetUtcNow())
        {
            return null;
        }

        var user = await users.FindByIdAsync(session.UserId, cancellationToken).ConfigureAwait(false);
        return user is null || user.IsDisabled ? null : user;
    }

    /// <summary>ログアウトする（セッションを消す）。</summary>
    public async Task LogoutAsync(string sessionId, AdminUser user, string? ip, string? reenrollId, CancellationToken cancellationToken)
    {
        await sessions.DeleteAsync(sessionId, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(reenrollId) && reenrollId.Length <= 256)
        {
            await sessions.DeleteAsync(reenrollId, cancellationToken).ConfigureAwait(false);
        }

        await AuditAsync("logout", true, 200, user, "adminUser", user.Id.ToString(), null, ip, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>自分のパスワードを変える。成功すると、ほかのセッションは無効にする。</summary>
    public async Task<string?> ChangePasswordAsync(AdminUser user, string sessionId, string? current, string? next, string? ip, CancellationToken cancellationToken)
    {
        var found = await users.FindForLoginAsync(user.LoginId, cancellationToken).ConfigureAwait(false);
        if (found is null || string.IsNullOrEmpty(current) || current.Length > PasswordPolicy.MaxLength || !hasher.Verify(current, found.Value.Item2))
        {
            await AuditAsync("password.change", false, 403, user, "adminUser", user.Id.ToString(), "badCurrentPassword", ip, cancellationToken).ConfigureAwait(false);
            return "現在のパスワードが違います。";
        }

        var invalid = PasswordPolicy.Check(next, user.LoginId);
        if (invalid is not null)
        {
            return invalid;
        }

        await users.SetPasswordHashAsync(user.Id, hasher.Hash(next!), cancellationToken).ConfigureAwait(false);
        await sessions.DeleteForUserAsync(user.Id, sessionId, cancellationToken).ConfigureAwait(false);
        await AuditAsync("password.change", true, 200, user, "adminUser", user.Id.ToString(), null, ip, cancellationToken).ConfigureAwait(false);
        return null;
    }

    /// <summary>利用者の一覧。</summary>
    public Task<IReadOnlyList<AdminUser>> ListUsersAsync(CancellationToken cancellationToken) => users.ListAsync(cancellationToken);

    /// <summary>外へ返す、招待の結果。トークンの現物は、この 1 度だけ返す(DB には SHA-256 しか残さない)。</summary>
    public sealed record InvitationIssued(AdminUser User, string Token, DateTimeOffset ExpiresAt);

    /// <summary>
    /// 管理者を追加する。<b>パスワードは受け取らず、招待を出す</b>(本人がパスワードを決める)。
    /// 作れなければ理由を返す。パスワードは誰も知らない値で作り、招待を受け取るまでは、パスワードでは入れない。
    /// </summary>
    public async Task<(InvitationIssued? Issued, string? Error)> InviteUserAsync(AdminUser actor, string? loginId, string? role, string? ip, CancellationToken cancellationToken)
    {
        var id = (loginId ?? "").Trim();
        var invalid = ValidateLoginId(id);
        if (invalid is null && !AdminRoles.IsValid(role))
        {
            invalid = "役割は Administrator か Viewer を指定してください。";
        }

        if (invalid is not null)
        {
            return (null, invalid);
        }

        // 誰にも渡さない値。招待を受け取るまで、パスワードでは入れない
        var created = await users.CreateAsync(id, hasher.Hash(Unknowable()), role!, DefaultLanguage, cancellationToken).ConfigureAwait(false);
        if (created is null)
        {
            return (null, "そのログイン ID は、すでに使われています。");
        }

        var issued = await IssueInvitationAsync(actor, created, cancellationToken).ConfigureAwait(false);
        await AuditAsync("user.invite", true, 201, actor, "adminUser", created.Id.ToString(), $"role={role}", ip, cancellationToken).ConfigureAwait(false);
        return (issued, null);
    }

    /// <summary>招待を出し直す。<b>前の未使用の招待は死ぬ</b>。まだ招待を受け取っていない(パスワードを決めていない)人にだけ使える。</summary>
    public async Task<(InvitationIssued? Issued, bool Found)> ReinviteAsync(AdminUser actor, Guid id, string? ip, CancellationToken cancellationToken)
    {
        var target = await users.FindByIdAsync(id, cancellationToken).ConfigureAwait(false);
        var pending = await invitations.ListPendingAdminUserIdsAsync(cancellationToken).ConfigureAwait(false);
        if (target is null || target.IsDisabled || !pending.Contains(id) && target.LastLoginAt is not null)
        {
            await AuditAsync("user.invite", false, 404, actor, "adminUser", id.ToString(), "notFound", ip, cancellationToken).ConfigureAwait(false);
            return (null, false);
        }

        var issued = await IssueInvitationAsync(actor, target, cancellationToken).ConfigureAwait(false);
        await AuditAsync("user.invite", true, 200, actor, "adminUser", id.ToString(), "reissue", ip, cancellationToken).ConfigureAwait(false);
        return (issued, true);
    }

    private async Task<InvitationIssued> IssueInvitationAsync(AdminUser actor, AdminUser target, CancellationToken cancellationToken)
    {
        var token = InvitationToken.Create();
        var expires = time.GetUtcNow() + options.InvitationLifetime;
        await invitations.ReplaceAsync(new AdminInvitation(Guid.NewGuid(), target.Id, InvitationToken.Hash(token, trim: true), expires, CreatedBy: actor.Id), cancellationToken).ConfigureAwait(false);
        return new InvitationIssued(target, token, expires);
    }

    /// <summary>招待の受け取りの結果。</summary>
    public enum AcceptStatus
    {
        /// <summary>受け取った。</summary>
        Accepted,

        /// <summary>招待が無い・期限切れ・使用済み・止められた人宛て。<b>区別せず、同じ応答にする</b>。</summary>
        Invalid,

        /// <summary>パスワードが方針に合わない(招待は使い切らない)。</summary>
        PasswordRejected,

        /// <summary>試行が多すぎる。</summary>
        RateLimited,
    }

    /// <summary>招待の受け取り。<paramref name="Login"/> は、受け取った人のその後(done / totp / enroll)。</summary>
    public sealed record AcceptResult(AcceptStatus Status, string? Message = null, LoginResult? Login = null);

    /// <summary>
    /// 招待を受け取り、パスワードを決める。<b>パスワードの条件に合わなければ、招待を使い切る前に断る</b>。
    /// 受け取ると、その人の既存のセッション(通常・途中)をすべて失効させ、2 要素の方針に従って進める。
    /// </summary>
    public async Task<AcceptResult> AcceptInvitationAsync(string? token, string? password, string? ip, string? userAgent, CancellationToken cancellationToken)
    {
        var window = time.GetUtcNow().ToUnixTimeSeconds() / 60;
        if (await rateLimits.HitAsync("invite:ip:" + Digest(ip ?? "unknown"), window, cancellationToken).ConfigureAwait(false) > options.LoginAttemptsPerMinutePerIp)
        {
            return new AcceptResult(AcceptStatus.RateLimited);
        }

        if (!InvitationToken.LooksValid(token?.Trim()))
        {
            await AuditAsync("invitation.accept", false, 401, null, null, null, "malformed", ip, cancellationToken).ConfigureAwait(false);
            return new AcceptResult(AcceptStatus.Invalid);
        }

        var invitation = await invitations.FindByTokenHashAsync(InvitationToken.Hash(token!, trim: true), cancellationToken).ConfigureAwait(false);
        var user = invitation is null ? null : await users.FindByIdAsync(invitation.AdminUserId, cancellationToken).ConfigureAwait(false);
        if (invitation is null || user is null || user.IsDisabled || invitation.UsedAt is not null || invitation.ExpiresAt <= time.GetUtcNow())
        {
            await AuditAsync("invitation.accept", false, 401, user, "adminUser", user?.Id.ToString(), "invalid", ip, cancellationToken).ConfigureAwait(false);
            return new AcceptResult(AcceptStatus.Invalid);
        }

        var invalid = PasswordPolicy.Check(password, user.LoginId);
        if (invalid is not null)
        {
            return new AcceptResult(AcceptStatus.PasswordRejected, invalid);
        }

        // 使い切るのは 1 回だけ(同時に来た 2 つの片方だけが通る)
        if (!await invitations.TryConsumeAsync(invitation.InvitationId, cancellationToken).ConfigureAwait(false))
        {
            await AuditAsync("invitation.accept", false, 401, user, "adminUser", user.Id.ToString(), "used", ip, cancellationToken).ConfigureAwait(false);
            return new AcceptResult(AcceptStatus.Invalid);
        }

        await users.SetPasswordHashAsync(user.Id, hasher.Hash(password!), cancellationToken).ConfigureAwait(false);
        await sessions.DeleteForUserAsync(user.Id, null, cancellationToken).ConfigureAwait(false);
        await AuditAsync("invitation.accept", true, 200, user, "adminUser", user.Id.ToString(), null, ip, cancellationToken).ConfigureAwait(false);
        var login = await SignInAsync(user, SessionVia.Password, null, ip, userAgent, cancellationToken).ConfigureAwait(false);
        return new AcceptResult(AcceptStatus.Accepted, Login: login);
    }

    /// <summary>招待中(まだ受け取っていない)の管理者の ID。</summary>
    public Task<IReadOnlyList<Guid>> ListInvitedAsync(CancellationToken cancellationToken) => invitations.ListPendingAdminUserIdsAsync(cancellationToken);

    /// <summary>役割を変える。最後の管理者は外せない。</summary>
    public async Task<AdminChangeResult?> SetRoleAsync(AdminUser actor, Guid id, string? role, string? ip, CancellationToken cancellationToken)
    {
        if (!AdminRoles.IsValid(role))
        {
            return null;
        }

        var result = await users.SetRoleAsync(id, role!, cancellationToken).ConfigureAwait(false);
        if (result == AdminChangeResult.Updated)
        {
            // 役割を変えたら、その人の全セッションを失効させる(古い権限のまま使わせない)
            await sessions.DeleteForUserAsync(id, null, cancellationToken).ConfigureAwait(false);
        }
        await AuditAsync("user.role", result == AdminChangeResult.Updated, result == AdminChangeResult.Updated ? 200 : 409, actor, "adminUser", id.ToString(), $"role={role};result={result}", ip, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>無効化・有効化。最後の管理者は無効にできない。無効にすると、その利用者のセッションを消す。</summary>
    public async Task<AdminChangeResult> SetDisabledAsync(AdminUser actor, Guid id, bool disabled, string? ip, CancellationToken cancellationToken)
    {
        var result = await users.SetDisabledAsync(id, disabled, cancellationToken).ConfigureAwait(false);
        if (result == AdminChangeResult.Updated && disabled)
        {
            await sessions.DeleteForUserAsync(id, null!, cancellationToken).ConfigureAwait(false);
            // 止めた人宛ての未使用の招待は取り消す(止めたのにパスワードを決められては困る)
            await invitations.RevokeUnusedAsync(id, cancellationToken).ConfigureAwait(false);
        }

        await AuditAsync(disabled ? "user.disable" : "user.enable", result == AdminChangeResult.Updated, result == AdminChangeResult.Updated ? 200 : 409, actor, "adminUser", id.ToString(), $"result={result}", ip, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>監査ログを引く。</summary>
    public Task<IReadOnlyList<AuditEntry>> ListAuditAsync(AuditLogQuery query, CancellationToken cancellationToken) =>
        audit.ListAsync(query, cancellationToken);

    /// <summary>管理 API の操作を、監査ログへ書く（#50 以降が使う）。<paramref name="detail"/> に秘密を入れないこと。</summary>
    public Task AuditAsync(string action, bool succeeded, int? status, AdminUser? actor, string? targetType, string? targetId, string? detail, string? ip, CancellationToken cancellationToken) =>
        audit.WriteAsync(
            new AuditEntry(
                time.GetUtcNow(),
                action,
                succeeded,
                status,
                actor?.Id.ToString(),
                actor?.LoginId,
                targetType,
                targetId,
                detail is null ? null : JsonSerializer.Serialize(new { detail = AuditText.Safe(detail, 200) }),
                AuditText.Safe(ip, 64)),
            cancellationToken);

    private static string? ValidateNew(string? loginId, string? password)
    {
        var id = (loginId ?? "").Trim();
        return ValidateLoginId(id) ?? PasswordPolicy.Check(password, id);
    }

    private static string? ValidateLoginId(string id) =>
        id.Length is 0 or > LoginIdMaxLength || id.Any(char.IsControl) || id.Any(char.IsWhiteSpace)
            ? $"ログイン ID は、空白を含まない 1〜{LoginIdMaxLength} 文字にしてください。"
            : null;

    /// <summary>誰にも渡さない、推測できない値(パスワードでは入れない利用者に持たせる)。</summary>
    internal static string Unknowable() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));

    /// <summary>引き継いだ外部ログインの値から、入った方式を決める。</summary>
    private static string ViaOf(SessionSso? sso) => sso switch
    {
        { Saml: not null } => SessionVia.Saml,
        { Pleasanter: not null } => SessionVia.Pleasanter,
        _ => SessionVia.Password,
    };

    private static bool TokenMatches(string? expected, string? actual)
    {
        if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(actual))
        {
            return false;
        }

        var a = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        var b = SHA256.HashData(Encoding.UTF8.GetBytes(actual));
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..32];
}
