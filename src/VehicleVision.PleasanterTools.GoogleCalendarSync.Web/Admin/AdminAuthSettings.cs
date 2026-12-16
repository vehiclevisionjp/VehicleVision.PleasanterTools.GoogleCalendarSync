using VehicleVision.PleasanterTools.Core.Web;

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

    /// <summary>Pleasanter の API キー（利用者の API 利用が禁止のときと、グループの所属を確かめるときだけ使う）の設定名。</summary>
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
    /// 本人確認は Core.Web の <c>PleasanterSessionVerifier</c>。URL と API キー（API 利用が禁止の人・グループの所属の確認だけに使う）は、本ツールの接続設定を渡す。
    /// </summary>
    public static void AddPleasanterSso(IServiceCollection services, IConfiguration configuration)
    {
        var options = ReadSso(configuration);
        services.AddSingleton(options);
        services.AddSingleton<IPleasanterApiConnectionSource>(new AdminPleasanterConnectionSource(
            configuration["Pleasanter:BaseUrl"], configuration[PleasanterApiKeySetting]));
        services.AddPleasanterSessionVerifier(new PleasanterSessionVerifierSettings
        {
            SessionProbeKey = "VehicleVision.GoogleCalendarSync.SsoProbe",
            BaseUrlSettingName = "GOOGLECALENDARSYNC_Pleasanter__BaseUrl",
            ApiKeySettingName = PleasanterApiKeySetting,
        });
        services.AddSingleton<PleasanterSsoSessionRevalidator>();
    }
}

/// <summary>Core.Web の本人確認へ、本ツールの Pleasanter 接続設定（URL と API キー）を渡す。</summary>
public sealed class AdminPleasanterConnectionSource(string? baseUrl, string? apiKey) : IPleasanterApiConnectionSource
{
    /// <inheritdoc />
    public Task<PleasanterApiConnectionSettings> GetAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new PleasanterApiConnectionSettings(baseUrl, apiKey));
}
