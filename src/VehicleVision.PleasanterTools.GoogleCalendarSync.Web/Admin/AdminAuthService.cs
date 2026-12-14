using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VehicleVision.PleasanterTools.Core.Data;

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
    AuditLogStore audit,
    RateLimitStore rateLimits,
    PasswordHasher hasher,
    AdminAuthOptions options,
    TimeProvider time)
{
    /// <summary>画面の言語の既定。</summary>
    public const string DefaultLanguage = "ja";

    private const int LoginIdMaxLength = 64;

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
        if (user.IsDisabled || user.IsLocked(now))
        {
            hasher.SpendTime(password);
            await AuditAsync("login", false, 401, user, "adminUser", user.Id.ToString(), user.IsDisabled ? "disabled" : "locked", ip, cancellationToken).ConfigureAwait(false);
            return new LoginResult(LoginStatus.Failed);
        }

        if (!hasher.Verify(password, hash))
        {
            var failure = await users.RecordFailureAsync(user.Id, options.LockoutThreshold, options.LockoutDuration, cancellationToken).ConfigureAwait(false);
            await AuditAsync("login", false, 401, user, "adminUser", user.Id.ToString(), failure.LockedUntil is null ? "badPassword" : "lockedNow", ip, cancellationToken).ConfigureAwait(false);
            return new LoginResult(LoginStatus.Failed);
        }

        if (user.TotpEnabled)
        {
            // パスワードだけでは、管理 API を使えない。短い期限の Pending のセッションを渡し、コードの確認へ進ませる
            var pending = await sessions.CreateAsync(user.Id, AdminSessionKinds.Pending, options.PendingLifetime, cancellationToken, AuditText.Safe(ip, 64), AuditText.Safe(userAgent, 200), null!).ConfigureAwait(false);
            await AuditAsync("login.password", true, 200, user, "adminUser", user.Id.ToString(), "totpRequired", ip, cancellationToken).ConfigureAwait(false);
            return new LoginResult(LoginStatus.TotpRequired, pending, user);
        }

        return await CompleteLoginAsync(user, ip, userAgent, cancellationToken).ConfigureAwait(false);
    }

    private async Task<LoginResult> CompleteLoginAsync(AdminUser user, string? ip, string? userAgent, CancellationToken cancellationToken)
    {
        await users.RecordSuccessAsync(user.Id, cancellationToken).ConfigureAwait(false);
        var sessionId = await sessions.CreateAsync(user.Id, AdminSessionKinds.Session, options.SessionLifetime, cancellationToken, AuditText.Safe(ip, 64), AuditText.Safe(userAgent, 200), null!).ConfigureAwait(false);
        await AuditAsync("login", true, 200, user, "adminUser", user.Id.ToString(), null, ip, cancellationToken).ConfigureAwait(false);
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
        if (user is null || user.IsDisabled || user.IsLocked(time.GetUtcNow()) || !user.TotpEnabled)
        {
            await sessions.DeleteAsync(pendingSessionId!, cancellationToken).ConfigureAwait(false);
            await AuditAsync(action, false, 401, user, "adminUser", pending.UserId.ToString(), "unavailable", ip, cancellationToken).ConfigureAwait(false);
            return new LoginResult(LoginStatus.Failed);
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

        await sessions.DeleteAsync(pendingSessionId!, cancellationToken).ConfigureAwait(false);
        var done = await CompleteLoginAsync(user, ip, userAgent, cancellationToken).ConfigureAwait(false);
        await AuditAsync(action, true, 200, user, "adminUser", user.Id.ToString(), null, ip, cancellationToken).ConfigureAwait(false);
        return done;
    }

    /// <summary>
    /// TOTP の登録を始める(秘密鍵を作り、認証アプリへ渡す URI を返す)。パスワードの再入力が要る(盗まれたセッションで 2 要素を差し替えられないため)。
    /// コードで確認するまでは有効にならない。
    /// </summary>
    public async Task<(string? Secret, string? Uri, string? Error)> BeginTotpAsync(AdminUser user, string? password, string? ip, CancellationToken cancellationToken)
    {
        if (!await PasswordMatchesAsync(user, password, cancellationToken).ConfigureAwait(false))
        {
            await AuditAsync("totp.begin", false, 403, user, "adminUser", user.Id.ToString(), "badPassword", ip, cancellationToken).ConfigureAwait(false);
            return (null, null, "パスワードが違います。");
        }

        if (user.TotpEnabled)
        {
            return (null, null, "すでに 2 要素認証が有効です。先に無効にしてください。");
        }

        var secret = Totp.GenerateSecret();
        await users.SetTotpPendingAsync(user.Id, secret, cancellationToken).ConfigureAwait(false);
        await AuditAsync("totp.begin", true, 200, user, "adminUser", user.Id.ToString(), null, ip, cancellationToken).ConfigureAwait(false);
        return (secret, Totp.ProvisioningUri(options.TotpIssuer, user.LoginId, secret), null);
    }

    /// <summary>確認のコードが合えば、TOTP を有効にし、復旧コード(この 1 度だけ表示)を返す。</summary>
    public async Task<(IReadOnlyList<string>? RecoveryCodes, string? Error)> CompleteTotpAsync(AdminUser user, string? code, string? ip, CancellationToken cancellationToken)
    {
        var secret = await users.GetTotpPendingAsync(user.Id, cancellationToken).ConfigureAwait(false);
        var step = string.IsNullOrEmpty(secret) ? null : Totp.Verify(secret, code, time.GetUtcNow());
        if (step is null)
        {
            await AuditAsync("totp.enable", false, 400, user, "adminUser", user.Id.ToString(), string.IsNullOrEmpty(secret) ? "notStarted" : "badCode", ip, cancellationToken).ConfigureAwait(false);
            return (null, "コードが合いません。認証アプリに表示されている最新の 6 桁を入力してください。");
        }

        var codes = Totp.GenerateRecoveryCodes();
        await users.EnableTotpAsync(user.Id, secret!, step.Value, codes.Select(Totp.HashRecoveryCode).ToList(), cancellationToken).ConfigureAwait(false);
        await AuditAsync("totp.enable", true, 200, user, "adminUser", user.Id.ToString(), null, ip, cancellationToken).ConfigureAwait(false);
        return (codes, null);
    }

    /// <summary>自分の TOTP を無効にする(パスワードの再入力が要る)。ほかのセッションは消す。</summary>
    public async Task<string?> DisableTotpAsync(AdminUser user, string sessionId, string? password, string? ip, CancellationToken cancellationToken)
    {
        if (!await PasswordMatchesAsync(user, password, cancellationToken).ConfigureAwait(false))
        {
            await AuditAsync("totp.disable", false, 403, user, "adminUser", user.Id.ToString(), "badPassword", ip, cancellationToken).ConfigureAwait(false);
            return "パスワードが違います。";
        }

        await users.DisableTotpAsync(user.Id, cancellationToken).ConfigureAwait(false);
        await sessions.DeleteForUserAsync(user.Id, sessionId, cancellationToken).ConfigureAwait(false);
        await AuditAsync("totp.disable", true, 200, user, "adminUser", user.Id.ToString(), null, ip, cancellationToken).ConfigureAwait(false);
        return null;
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

    private async Task<bool> PasswordMatchesAsync(AdminUser user, string? password, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(password) || password.Length > PasswordPolicy.MaxLength)
        {
            return false;
        }

        var found = await users.FindForLoginAsync(user.LoginId, cancellationToken).ConfigureAwait(false);
        return found is not null && hasher.Verify(password, found.Value.Item2);
    }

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
    public async Task LogoutAsync(string sessionId, AdminUser user, string? ip, CancellationToken cancellationToken)
    {
        await sessions.DeleteAsync(sessionId, cancellationToken).ConfigureAwait(false);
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

    /// <summary>利用者を作る。作れなければ理由を返す。</summary>
    public async Task<(AdminUser? User, string? Error)> CreateUserAsync(AdminUser actor, string? loginId, string? password, string? role, string? ip, CancellationToken cancellationToken)
    {
        var invalid = ValidateNew(loginId, password);
        if (invalid is null && !AdminRoles.IsValid(role))
        {
            invalid = "役割は Administrator か Viewer を指定してください。";
        }

        if (invalid is not null)
        {
            return (null, invalid);
        }

        if (await users.FindForLoginAsync(loginId!.Trim(), cancellationToken).ConfigureAwait(false) is not null)
        {
            return (null, "そのログイン ID は、すでに使われています。");
        }

        var created = await users.CreateAsync(loginId.Trim(), hasher.Hash(password!), role!, DefaultLanguage, cancellationToken).ConfigureAwait(false);
        if (created is null)
        {
            return (null, "そのログイン ID は、すでに使われています。");
        }

        await AuditAsync("user.create", true, 201, actor, "adminUser", created.Id.ToString(), $"role={role}", ip, cancellationToken).ConfigureAwait(false);
        return (created, null);
    }

    /// <summary>役割を変える。最後の管理者は外せない。</summary>
    public async Task<AdminChangeResult?> SetRoleAsync(AdminUser actor, Guid id, string? role, string? ip, CancellationToken cancellationToken)
    {
        if (!AdminRoles.IsValid(role))
        {
            return null;
        }

        var result = await users.SetRoleAsync(id, role!, cancellationToken).ConfigureAwait(false);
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
        if (id.Length is 0 or > LoginIdMaxLength || id.Any(char.IsControl) || id.Any(char.IsWhiteSpace))
        {
            return $"ログイン ID は、空白を含まない 1〜{LoginIdMaxLength} 文字にしてください。";
        }

        return PasswordPolicy.Check(password, id);
    }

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
