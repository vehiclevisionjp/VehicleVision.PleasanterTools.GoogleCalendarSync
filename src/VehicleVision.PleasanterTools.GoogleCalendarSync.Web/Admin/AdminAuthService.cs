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
}

/// <summary>ログインの結果。</summary>
public sealed record LoginResult(LoginStatus Status, string? SessionId = null, AdminUser? User = null);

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

        await users.RecordSuccessAsync(user.Id, cancellationToken).ConfigureAwait(false);
        var sessionId = await sessions.CreateAsync(user.Id, AdminSessionKinds.Session, options.SessionLifetime, cancellationToken, AuditText.Safe(ip, 64), AuditText.Safe(userAgent, 200), null!).ConfigureAwait(false);
        await AuditAsync("login", true, 200, user, "adminUser", user.Id.ToString(), null, ip, cancellationToken).ConfigureAwait(false);
        return new LoginResult(LoginStatus.Succeeded, sessionId, user);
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
