using VehicleVision.PleasanterTools.Core.Web;
using VehicleVision.PleasanterTools.SessionLink;
using PleasanterSsoOptions = VehicleVision.PleasanterTools.Core.Web.PleasanterSsoOptions;
using SessionLinkOptions = VehicleVision.PleasanterTools.SessionLink.PleasanterSsoOptions;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

/// <summary>
/// 管理画面の外部ログイン（Pleasanter SSO・SAML）の設定。Core.Web の読み取りへ、本ツールの値（接頭辞・自動登録の役割）を渡す。
/// <b>自動登録（JIT）の役割は <c>Viewer</c> だけ</b>（管理者の権限を、外部の利用者へ自動で与えない。Core の決定 U8）。
/// </summary>
public static class AdminAuthSettings
{
    /// <summary>設定名の接頭辞（環境変数 <c>GOOGLECALENDARSYNC_PLEASANTERSSO_*</c>・<c>GOOGLECALENDARSYNC_SAML_*</c>）。</summary>
    public const string Prefix = "GOOGLECALENDARSYNC_";

    /// <summary>転送しない本ツールの Cookie の接頭辞。</summary>
    public const string OwnCookiePrefix = "gcsync_";

    /// <summary>Pleasanter の API キー（利用者の API 利用が禁止のときだけ使う。SessionLink に無い経路）の設定名。</summary>
    public const string PleasanterApiKeySetting = Prefix + "PLEASANTERSSO_APIKEY";

    private static readonly string[] JitRoles = [AdminRoles.Viewer];

    /// <summary>SAML の設定を登録する(既定は無効)。設定の誤りは起動時に止める。</summary>
    public static void AddSaml(IServiceCollection services, IConfiguration configuration) =>
        services.AddSingleton(ReadSaml(configuration));

    /// <summary>Pleasanter SSO の設定を読む。誤りは <see cref="InvalidOperationException"/>（起動時に止める）。</summary>
    public static PleasanterSsoOptions ReadSso(IConfiguration configuration)
    {
        try
        {
            return PleasanterSsoOptions.FromValues(key => configuration[key], new PleasanterSsoSettingKeys(Prefix), OwnCookiePrefix, JitRoles, AdminRoles.Viewer);
        }
        catch (AuthenticationSettingException exception)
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
    /// 本人確認・Cookie の選別・所属の判定は SessionLink（Issue #88）。設定の読み取りは Core.Web の <see cref="PleasanterSsoOptions"/>。
    /// API 利用が禁止の利用者だけは、SessionLink に経路が無いため、Core.Web の <c>PleasanterSessionVerifier</c> と本ツールの API キーで確かめる。
    /// </summary>
    public static void AddPleasanterSso(IServiceCollection services, IConfiguration configuration)
    {
        var options = ReadSso(configuration);
        services.AddSingleton(options);

        // SessionLink に無い経路（API 利用が禁止の利用者）だけに使う。API キーは Pleasanter:BaseUrl の先へだけ送る
        services.AddSingleton<IPleasanterApiConnectionSource>(new AdminPleasanterConnectionSource(
            configuration["Pleasanter:BaseUrl"], configuration[PleasanterApiKeySetting]));
        services.AddPleasanterSessionVerifier(new PleasanterSessionVerifierSettings
        {
            SessionProbeKey = "VehicleVision.GoogleCalendarSync.SsoProbe",
            BaseUrlSettingName = "GOOGLECALENDARSYNC_Pleasanter__BaseUrl",
            ApiKeySettingName = PleasanterApiKeySetting,
        });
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
        var options = services.GetRequiredService<PleasanterSsoOptions>();
        var sessionLink = CreateSessionLinkOptions(options, configuration[new PleasanterSsoSettingKeys(Prefix).CookieNamesKey]);
        return new PleasanterSsoVerification(
            options,
            sessionLink is null ? null : new PleasanterSsoClient(sessionLink, handler),
            CreateAccessRules(options),
            !string.IsNullOrWhiteSpace(configuration[PleasanterApiKeySetting]),
            services.GetRequiredService<IPleasanterSessionVerifier>(),
            services.GetRequiredService<ILogger<PleasanterSsoVerification>>());
    }

    /// <summary>
    /// 本ツールの設定を SessionLink の設定へ移す。無効なら <c>null</c>。
    /// <list type="bullet">
    /// <item><c>COOKIENAMES</c> は<b>名前（完全一致と分割の C1…）</b>として扱う。未設定なら <c>.AspNetCore.Cookies</c> だけ（<c>Pleasanter_SessionGuid</c> は送らない）。</item>
    /// <item>本人確認は厳格（JSON でない応答・TenantId の無い応答は失敗）。内部 URL が http なら、http を許す。</item>
    /// </list>
    /// </summary>
    /// <param name="rawCookieNames">設定の <c>COOKIENAMES</c> の生値（未設定と既定を区別するため）。</param>
    public static SessionLinkOptions? CreateSessionLinkOptions(PleasanterSsoOptions options, string? rawCookieNames)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Enabled || options.InternalBaseUrl is not { } baseUrl)
        {
            return null;
        }

        // 名前の検証（使えない文字・本ツールの Cookie と重なる指定）は Core.Web の読み取りで済んでいる
        string[] names = string.IsNullOrWhiteSpace(rawCookieNames) ? [DefaultPleasanterCookieName] : [.. options.CookieNamePrefixes];
        return new SessionLinkOptions
        {
            BaseUrl = baseUrl,
            CookieName = names[0],
            AdditionalCookieNames = names[1..],
            StrictVerification = true,
            Timeout = options.Timeout,
            AllowInternalHttp = baseUrl.Scheme == Uri.UriSchemeHttp,
        };
    }

    /// <summary>許可する部署・グループを、SessionLink の許可の一覧にする。どちらも空なら、所属では絞らない（空の規則）。</summary>
    public static LoginAccessRules CreateAccessRules(PleasanterSsoOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new LoginAccessRules
        {
            Allow = new LoginAccessRule
            {
                Depts = [.. options.AllowedDeptIds.IsDefault ? [] : options.AllowedDeptIds.Select(id => (long)id)],
                Groups = [.. options.AllowedGroupIds.IsDefault ? [] : options.AllowedGroupIds.Select(id => (long)id)],
            },
        };
    }

    /// <summary>Pleasanter の認証 Cookie の既定の名前。</summary>
    public const string DefaultPleasanterCookieName = ".AspNetCore.Cookies";
}

/// <summary>Core.Web の本人確認へ、本ツールの Pleasanter 接続設定（URL と API キー）を渡す。</summary>
public sealed class AdminPleasanterConnectionSource(string? baseUrl, string? apiKey) : IPleasanterApiConnectionSource
{
    /// <inheritdoc />
    public Task<PleasanterApiConnectionSettings> GetAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new PleasanterApiConnectionSettings(baseUrl, apiKey));
}
