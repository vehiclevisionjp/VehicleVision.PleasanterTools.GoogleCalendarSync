using VehicleVision.PleasanterTools.Core.Web;
using VehicleVision.PleasanterTools.SessionLink;
using SessionLinkOptions = VehicleVision.PleasanterTools.SessionLink.PleasanterSsoOptions;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

/// <summary>
/// 管理画面の外部ログイン（Pleasanter SSO・SAML）の設定。読み取りへ、本ツールの値（接頭辞・自動登録の役割）を渡す。Pleasanter SSO は SessionLink、SAML は Core.Web。
/// <b>自動登録（JIT）の役割は <c>Viewer</c> だけ</b>（管理者の権限を、外部の利用者へ自動で与えない。Core の決定 U8）。
/// </summary>
public static class AdminAuthSettings
{
    /// <summary>設定名の接頭辞（環境変数 <c>GOOGLECALENDARSYNC_PLEASANTERSSO_*</c>・<c>GOOGLECALENDARSYNC_SAML_*</c>）。</summary>
    public const string Prefix = "GOOGLECALENDARSYNC_";

    /// <summary>転送しない本ツールの Cookie の接頭辞。</summary>
    public const string OwnCookiePrefix = "gcsync_";

    private static readonly string[] JitRoles = [AdminRoles.Viewer];

    /// <summary>SAML の設定を登録する(既定は無効)。設定の誤りは起動時に止める。</summary>
    public static void AddSaml(IServiceCollection services, IConfiguration configuration) =>
        services.AddSingleton(ReadSaml(configuration));

    /// <summary>Pleasanter SSO の管理画面の設定を読む。誤りは <see cref="InvalidOperationException"/>（起動時に止める）。</summary>
    public static PleasanterSsoAdminSettings ReadSso(IConfiguration configuration)
    {
        try
        {
            return PleasanterSsoAdminSettings.FromValues(key => configuration[key], Prefix, JitRoles, AdminRoles.Viewer);
        }
        catch (PleasanterSsoSettingException exception)
        {
            throw new InvalidOperationException(exception.Message, exception);
        }
    }

    /// <summary>SAML の設定を読む。誤りは <see cref="InvalidOperationException"/>（起動時に止める）。</summary>
    public static SamlOptions ReadSaml(IConfiguration configuration)
    {
        try
        {
            return SamlOptions.FromValues(key => configuration[key], new SamlSettingKeys(Prefix), JitRoles, AdminRoles.Viewer);
        }
        catch (AuthenticationSettingException exception)
        {
            throw new InvalidOperationException(exception.Message, exception);
        }
    }

    /// <summary>
    /// Pleasanter のログインで入る方式（既定は無効）。設定の誤りは起動時に止める。
    /// 設定の読み取り・本人確認・Cookie の選別・所属の判定は、すべて SessionLink（Issue #88・#98）。
    /// 利用者の API 利用が禁止（Pleasanter が 403）の場合は確かめられず、ログインできない（API キーでの代行は廃止）。
    /// </summary>
    public static void AddPleasanterSso(IServiceCollection services, IConfiguration configuration)
    {
        var settings = ReadSso(configuration);
        // 本人確認の設定の誤りも、起動時に止める
        _ = ReadSessionLinkOptions(configuration, settings);
        services.AddSingleton(settings);
        services.AddSingleton(sp => CreateVerification(sp, configuration));
        services.AddSingleton<PleasanterSsoSessionRevalidator>();
    }

    /// <summary>
    /// 確認の部品を組む。<paramref name="handler"/> は試験で Pleasanter の応答を差し替えるときだけ渡す（本番は <c>null</c>）。
    /// </summary>
    public static PleasanterSsoVerification CreateVerification(IServiceProvider services, IConfiguration configuration, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var settings = services.GetRequiredService<PleasanterSsoAdminSettings>();
        var sessionLink = ReadSessionLinkOptions(configuration, settings);
        var loginPolicy = configuration.GetSection("PleasanterSso:LoginPolicy")
            .Get<LoginPolicyRules>(o => o.ErrorOnUnknownConfiguration = true);
        var requireTenantManager = configuration.GetValue<bool>("PleasanterSso:RequireTenantManager");
        return new PleasanterSsoVerification(
            settings,
            sessionLink is null ? null : new PleasanterSsoClient(sessionLink, handler),
            settings.ToLoginAccessRules(),
            services.GetRequiredService<ILogger<PleasanterSsoVerification>>(),
            loginPolicy,
            requireTenantManager,
            configuration.GetValue<bool>("PleasanterSso:TenantManagerOrLoginPolicy"),
            configuration.GetValue<int?>("PleasanterSso:PrivilegedTenantId"),
            configuration.GetSection("PleasanterSso:PrivilegedUsers").Get<string[]>());
    }

    /// <summary>
    /// 本人確認の設定を SessionLink で読む。無効なら <c>null</c>（無効のときは内部 URL が無くてよい）。誤りは <see cref="InvalidOperationException"/>。
    /// 本人確認は厳格（JSON でない応答・TenantId の無い応答は失敗）。<c>COOKIENAMES</c> は SessionLink の規則（完全一致。既定は <c>.AspNetCore.Cookies</c> だけ）。
    /// </summary>
    public static SessionLinkOptions? ReadSessionLinkOptions(IConfiguration configuration, PleasanterSsoAdminSettings settings)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.Enabled)
        {
            return null;
        }

        try
        {
            return SessionLinkOptions.FromValues(key => configuration[key], Prefix, OwnCookiePrefix) with { StrictVerification = true };
        }
        catch (PleasanterSsoSettingException exception)
        {
            throw new InvalidOperationException(exception.Message, exception);
        }
    }
}
