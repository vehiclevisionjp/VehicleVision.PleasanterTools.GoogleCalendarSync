using System.Security.Claims;
using ITfoxtec.Identity.Saml2;
using ITfoxtec.Identity.Saml2.Claims;
using ITfoxtec.Identity.Saml2.MvcCore;
using ITfoxtec.Identity.Saml2.Schemas;
using ITfoxtec.Identity.Saml2.Schemas.Metadata;
using Microsoft.IdentityModel.Tokens.Saml2;
using VehicleVision.PleasanterTools.Core.Data;
using SecretProtector = VehicleVision.PleasanterTools.Core.Security.SecretProtector;
using VehicleVision.PleasanterTools.Core.Web;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

/// <summary>SAML 2.0 で管理画面へ入る(SP)。<b>既定は無効。</b></summary>
/// <remarks>
/// <para>
/// 認可は本ツールの役割で行い、IdP が証明するのは「その人が誰か」だけ。
/// <b>応答は必ず署名を検証する</b>(IdP の署名証明書は設定)。宛先・発行者・受信者・有効期間を見る。
/// <b>こちらの出した要求への応答だけを受け付ける</b>(<c>InResponseTo</c> を、要求を出したときに置いた相関 cookie と突き合わせる)。
/// 相関 cookie は IdP からの他サイト POST で戻るので <c>SameSite=None; Secure</c>(HTTPS が前提)で、パスは SAML の入口の下だけ、中身は暗号化する。
/// </para>
/// <para>
/// 失敗は、画面へ戻して <c>?samlError=</c> で伝える(<c>invalid</c> / <c>unknown-user</c> / <c>disabled</c> / <c>locked</c> / <c>setup-required</c> / <c>rate-limited</c>)。
/// 詳しい理由はログと監査ログ。<b>管理者が 0 人・締め出し中・無効の人には、セッションを出さない。</b>
/// </para>
/// </remarks>
public static class SamlEndpoints
{
    private const string RelayCookieName = "gcsync_saml";
    private const string ProtectorContext = "VehicleVision.GoogleCalendarSync.SamlRelay";
    private const string Entry = "/admin/";
    private const string Base = "/api/auth/saml";
    private static readonly TimeSpan RelayLifetime = TimeSpan.FromMinutes(15);

    /// <summary>SAML の入口を登録する。</summary>
    public static void MapSaml(this WebApplication app)
    {
        var group = app.MapGroup(Base);

        // SP のメタデータ(IdP へ渡す。有効なときだけ)
        group.MapGet("/metadata", (HttpContext http, SamlOptions options, AdminAuthOptions auth) =>
        {
            if (!options.Enabled)
            {
                return Results.NotFound();
            }

            var descriptor = new EntityDescriptor(options.ToSaml2Configuration())
            {
                ValidUntil = 365,
                SPSsoDescriptor = new SPSsoDescriptor
                {
                    AuthnRequestsSigned = false,
                    WantAssertionsSigned = true,
                    NameIDFormats = [NameIdentifierFormats.Email],
                    AssertionConsumerServices =
                    [
                        new AssertionConsumerService { Binding = ProtocolBindings.HttpPost, Location = AssertionConsumerServiceUrl(http, auth) },
                    ],
                },
            };
            return Results.Content(new Saml2Metadata(descriptor).CreateMetadata().ToXml(), "application/samlmetadata+xml");
        });

        // ログインの開始: IdP へ AuthnRequest を渡す(リダイレクト結合)
        group.MapGet("/login", async (HttpContext http, SamlOptions options, AdminAuthOptions auth, AdminAuthService service, SecretProtector protection, string? returnUrl) =>
        {
            if (!options.Enabled)
            {
                return Results.NotFound();
            }

            if (await service.ExternalLoginRateLimitedAsync(AdminEndpoints.ClientIp(http), http.RequestAborted).ConfigureAwait(false))
            {
                return Failed(SamlFailure.RateLimited);
            }

            var request = new Saml2AuthnRequest(options.ToSaml2Configuration())
            {
                Destination = options.SingleSignOnUrl,
                AssertionConsumerServiceUrl = AssertionConsumerServiceUrl(http, auth),
                ProtocolBinding = ProtocolBindings.HttpPost,
            };
            var binding = new Saml2RedirectBinding();
            binding.Bind(request);

            // 要求の識別子を、応答の InResponseTo と突き合わせるために、暗号化した cookie へ置く
            SaveRelay(http, protection, request.IdAsString, LocalReturnUrl(returnUrl));
            return Results.Redirect(binding.RedirectLocation.OriginalString);
        });

        // IdP からの応答(POST)
        group.MapPost("/acs", AcsAsync);

        MapSingleLogout(group);
    }

    private static async Task<IResult> AcsAsync(
        HttpContext http,
        SamlOptions options,
        AdminAuthOptions authOptions,
        AdminAuthService auth,
        ExternalSignIn external,
        AdminSessionStore sessions,
        SecretProtector protection,
        ILogger<ExternalSignIn> logger)
    {
        var ct = http.RequestAborted;
        if (!options.Enabled)
        {
            return Results.NotFound();
        }

        var ip = AdminEndpoints.ClientIp(http);
        if (await auth.ExternalLoginRateLimitedAsync(ip, ct).ConfigureAwait(false))
        {
            return Failed(SamlFailure.RateLimited);
        }

        var relay = ReadRelay(http, protection);
        ClearRelay(http);
        if (relay is null)
        {
            logger.LogWarning("SAML の応答に、対応する要求が見つかりませんでした。");
            await auth.AuditAsync("login.saml", false, 400, null, null, null, "no-relay", ip, ct).ConfigureAwait(false);
            return Failed(SamlFailure.Invalid);
        }

        var response = new Saml2AuthnResponse(options.ToSaml2Configuration());
        try
        {
            var httpRequest = http.Request.ToGenericHttpRequest(validate: true);
            httpRequest.Binding.ReadSamlResponse(httpRequest, response);
            if (response.Status != Saml2StatusCodes.Success)
            {
                logger.LogWarning("IdP が認証を断りました: {Status}", response.Status);
                await auth.AuditAsync("login.saml", false, 401, null, null, null, $"idp-status={response.Status}", ip, ct).ConfigureAwait(false);
                return Failed(SamlFailure.Invalid);
            }

            // 署名・発行者・受信者・有効期間の検証は、ここで行われる
            httpRequest.Binding.Unbind(httpRequest, response);
        }
        catch (Exception ex) when (IsSamlFailure(ex))
        {
            logger.LogWarning(ex, "SAML の応答を受け取れませんでした。");
            await auth.AuditAsync("login.saml", false, 401, null, null, null, "invalid-response", ip, ct).ConfigureAwait(false);
            return Failed(SamlFailure.Invalid);
        }

        // 宛先(Destination)が、こちらの ACS の URL か。**ライブラリは宛先を見ないので、ここで確かめる**
        // (別のサービス宛ての応答を、こちらへ持ち込んで使わせない)
        if (response.Destination is null
            || Uri.Compare(response.Destination, AssertionConsumerServiceUrl(http, authOptions), UriComponents.AbsoluteUri, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) != 0)
        {
            logger.LogWarning("SAML の応答の宛先が、こちらの ACS ではありませんでした。");
            await auth.AuditAsync("login.saml", false, 401, null, null, null, "destination-mismatch", ip, ct).ConfigureAwait(false);
            return Failed(SamlFailure.Invalid);
        }

        // こちらの出した要求への応答か(他の人の応答・古い応答の使い回しを断つ)
        if (!string.Equals(response.InResponseToAsString, relay.RequestId, StringComparison.Ordinal))
        {
            logger.LogWarning("SAML の応答が、こちらの出した要求のものではありませんでした。");
            await auth.AuditAsync("login.saml", false, 401, null, null, null, "in-response-to-mismatch", ip, ct).ConfigureAwait(false);
            return Failed(SamlFailure.Invalid);
        }

        var loginId = ReadLoginId(response.ClaimsIdentity, options);
        if (string.IsNullOrWhiteSpace(loginId))
        {
            logger.LogWarning("SAML の応答にログイン ID として使える値がありませんでした。");
            await auth.AuditAsync("login.saml", false, 401, null, null, null, "no-login-id", ip, ct).ConfigureAwait(false);
            return Failed(SamlFailure.Invalid);
        }

        var resolved = await external.ResolveAsync(loginId, options.UnknownUser == SamlUnknownUserPolicy.Register, options.RegisterRole, ct).ConfigureAwait(false);
        switch (resolved.Outcome)
        {
            case ExternalResolveOutcome.SetupRequired:
                return Failed(SamlFailure.SetupRequired);
            case ExternalResolveOutcome.Unknown:
            case ExternalResolveOutcome.NotAllowed:
                await auth.AuditAsync("login.saml", false, 403, null, null, null, "unknown-user", ip, ct).ConfigureAwait(false);
                return Failed(SamlFailure.UnknownUser);
            case ExternalResolveOutcome.Disabled:
                await auth.AuditAsync("login.saml", false, 403, resolved.User, "adminUser", resolved.User!.Id.ToString(), "disabled", ip, ct).ConfigureAwait(false);
                return Failed(SamlFailure.Disabled);
            case ExternalResolveOutcome.Locked:
                await auth.AuditAsync("login.saml", false, 423, resolved.User, "adminUser", resolved.User!.Id.ToString(), "locked", ip, ct).ConfigureAwait(false);
                return Failed(SamlFailure.Locked);
        }

        var user = resolved.User!;
        if (resolved.Registered)
        {
            await auth.AuditAsync("user.jit", true, 201, user, "adminUser", user.Id.ToString(), $"via=saml;role={user.Role}", ip, ct).ConfigureAwait(false);
        }

        await AdminEndpoints.DiscardPreviousSessionsAsync(http, sessions, ct).ConfigureAwait(false);

        // 登録済みの 2 要素は省かせない。必須で未登録なら登録させる。それ以外はそのまま入れる(続きは画面が /api/auth/status の pendingStep で知る)
        var result = await auth.SignInAsync(user, SessionVia.Saml, new SessionSso(Saml: ReadSessionKeys(response.ClaimsIdentity)), ip, http.Request.Headers.UserAgent.ToString(), ct).ConfigureAwait(false);
        _ = AdminEndpoints.ApplySignIn(http, authOptions, result);
        return Results.Redirect(relay.ReturnUrl);
    }

    private static void MapSingleLogout(RouteGroupBuilder group)
    {
        // 自分からのログアウト: こちらのセッションを捨て、IdP が単一ログアウトを持っていれば IdP へも頼む
        group.MapGet("/logout", async (HttpContext http, SamlOptions options, AdminAuthOptions authOptions, AdminSessionStore sessions, SecretProtector protection, ILogger<ExternalSignIn> logger) =>
        {
            var ct = http.RequestAborted;
            SamlSessionKeys? keys = null;
            foreach (var name in new[] { AdminEndpoints.CookieName, AdminEndpoints.ReenrollCookieName })
            {
                if (http.Request.Cookies.TryGetValue(name, out var id) && !string.IsNullOrEmpty(id) && id.Length <= 256)
                {
                    keys ??= await sessions.GetSamlKeysAsync(id, ct).ConfigureAwait(false);
                    await sessions.DeleteAsync(id, ct).ConfigureAwait(false);
                }

                AdminEndpoints.ClearCookie(http, authOptions, name);
            }

            if (!options.SingleLogoutEnabled || keys is null)
            {
                return Results.Redirect(Entry);
            }

            var request = new Saml2LogoutRequest(options.ToSaml2Configuration())
            {
                Destination = options.SingleLogoutUrl,
                NameId = new Saml2NameIdentifier(keys.NameId),
                SessionIndex = keys.SessionIndex,
            };
            var binding = new Saml2RedirectBinding();
            binding.Bind(request);
            SaveRelay(http, protection, request.IdAsString, Entry);
            logger.LogInformation("IdP へ単一ログアウトを頼みました。");
            return Results.Redirect(binding.RedirectLocation.OriginalString);
        });

        // IdP からの単一ログアウト(要求と、こちらが頼んだ応答の両方がここへ来る)
        var slo = async (HttpContext http, SamlOptions options, AdminSessionStore sessions, SecretProtector protection, ILogger<ExternalSignIn> logger) =>
        {
            var ct = http.RequestAborted;
            if (!options.SingleLogoutEnabled)
            {
                return Results.NotFound();
            }

            var configuration = options.ToSaml2Configuration();
            var httpRequest = http.Request.ToGenericHttpRequest(validate: true);

            if (http.Request.Query.ContainsKey("SAMLResponse") || (http.Request.HasFormContentType && http.Request.Form.ContainsKey("SAMLResponse")))
            {
                // こちらが頼んだ単一ログアウトへの応答。確かめるだけで、画面へ戻す
                var relay = ReadRelay(http, protection);
                ClearRelay(http);
                try
                {
                    var response = new Saml2LogoutResponse(configuration);
                    httpRequest.Binding.Unbind(httpRequest, response);
                    if (relay is null || !string.Equals(response.InResponseToAsString, relay.RequestId, StringComparison.Ordinal))
                    {
                        logger.LogWarning("単一ログアウトの応答が、こちらの出した要求のものではありませんでした。");
                    }
                }
                catch (Exception ex) when (IsSamlFailure(ex))
                {
                    logger.LogWarning(ex, "単一ログアウトの応答を受け取れませんでした。");
                }

                return Results.Redirect(Entry);
            }

            try
            {
                // IdP が出した要求。**署名を検証してから**、その NameID・セッション索引のセッションを捨てる。
                // IdP からの他サイト POST では SameSite の cookie は届かないので、cookie ではなく鍵で探す
                var request = new Saml2LogoutRequest(configuration);
                httpRequest.Binding.Unbind(httpRequest, request);
                var nameId = request.NameId?.Value;
                if (!string.IsNullOrEmpty(nameId))
                {
                    var revoked = await sessions.DeleteBySamlKeysAsync(nameId, request.SessionIndex, ct).ConfigureAwait(false);
                    logger.LogInformation("IdP からの単一ログアウトを受け取りました({Count} 件のセッションを失効)。", revoked);
                }

                var logoutResponse = new Saml2LogoutResponse(configuration)
                {
                    InResponseTo = request.Id,
                    Status = Saml2StatusCodes.Success,
                    Destination = options.SingleLogoutUrl,
                };
                var binding = new Saml2RedirectBinding();
                binding.Bind(logoutResponse);
                return Results.Redirect(binding.RedirectLocation.OriginalString);
            }
            catch (Exception ex) when (IsSamlFailure(ex))
            {
                logger.LogWarning(ex, "単一ログアウトの要求を受け取れませんでした。");
                return Results.Redirect(Entry);
            }
        };

        group.MapGet("/slo", slo);
        group.MapPost("/slo", slo);
    }

    /// <summary>
    /// 応答・要求の解析と検証で起きた失敗。**検証ライブラリが投げる例外の種類は多い(署名・有効期間・受信者・XML の不正など)ので、
    /// 中断以外はすべて「受け付けない」側へ倒す**(例外を見落として 500 にしたり、通したりしない)。
    /// </summary>
    private static bool IsSamlFailure(Exception exception) => exception is not OperationCanceledException;

    private static SamlSessionKeys? ReadSessionKeys(ClaimsIdentity? identity)
    {
        if (identity is null)
        {
            return null;
        }

        var nameId = identity.FindFirst(Saml2ClaimTypes.NameId)?.Value ?? identity.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return string.IsNullOrWhiteSpace(nameId) ? null : new SamlSessionKeys(nameId, identity.FindFirst(Saml2ClaimTypes.SessionIndex)?.Value);
    }

    private static string? ReadLoginId(ClaimsIdentity? identity, SamlOptions options)
    {
        if (identity is null)
        {
            return null;
        }

        return options.LoginIdSource == SamlLoginIdSource.Claim
            ? identity.FindFirst(options.LoginIdClaim)?.Value
            : identity.FindFirst(Saml2ClaimTypes.NameId)?.Value ?? identity.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    }

    /// <summary>ACS の URL。<b>公開 URL の設定があればそれから作る</b>(要求の Host を信じない)。無ければ要求から。</summary>
    private static Uri AssertionConsumerServiceUrl(HttpContext http, AdminAuthOptions auth)
    {
        var baseUrl = auth.PublicBaseUrl
            ?? $"{http.Request.Scheme}://{http.Request.Host.ToUriComponent()}{http.Request.PathBase.ToUriComponent()}";
        return new Uri($"{baseUrl}{Base}/acs");
    }

    /// <summary>戻り先。<b>管理画面の中の絶対パスだけ</b>(オープンリダイレクトにしない)。</summary>
    private static string LocalReturnUrl(string? returnUrl) =>
        string.IsNullOrWhiteSpace(returnUrl)
        || !returnUrl.StartsWith("/admin", StringComparison.Ordinal)
        || returnUrl.StartsWith("//", StringComparison.Ordinal)
        || returnUrl.StartsWith("/\\", StringComparison.Ordinal)
        || returnUrl.Contains("://", StringComparison.Ordinal)
            ? Entry
            : returnUrl;

    private static IResult Failed(string failure) => Results.Redirect($"{Entry}?samlError={failure}");

    private static class SamlFailure
    {
        public const string Invalid = "invalid";
        public const string UnknownUser = "unknown-user";
        public const string Disabled = "disabled";
        public const string Locked = "locked";
        public const string SetupRequired = "setup-required";
        public const string RateLimited = "rate-limited";
    }

    private sealed record Relay(string RequestId, string ReturnUrl);

    private static void SaveRelay(HttpContext http, SecretProtector protection, string requestId, string returnUrl) =>
        http.Response.Cookies.Append(
            RelayCookieName,
            protection.Protect($"{requestId}\n{returnUrl}", ProtectorContext),
            RelayCookieOptions(http, RelayLifetime));

    private static Relay? ReadRelay(HttpContext http, SecretProtector protection)
    {
        if (!http.Request.Cookies.TryGetValue(RelayCookieName, out var payload) || string.IsNullOrEmpty(payload))
        {
            return null;
        }

        string? plain;
        try
        {
            plain = protection.Unprotect(payload, ProtectorContext);
        }
        catch (Exception ex) when (ex is FormatException or System.Security.Cryptography.CryptographicException or InvalidOperationException)
        {
            return null;
        }

        if (plain is null)
        {
            return null;
        }

        var parts = plain.Split('\n', 2);
        return parts.Length == 2 && parts[0].Length > 0 ? new Relay(parts[0], LocalReturnUrl(parts[1])) : null;
    }

    private static void ClearRelay(HttpContext http) => http.Response.Cookies.Delete(RelayCookieName, RelayCookieOptions(http, null));

    /// <summary>IdP からの他サイト POST で戻るので <c>SameSite=None</c>(<c>Secure</c> が前提)。パスは SAML の入口の下だけ。</summary>
    private static CookieOptions RelayCookieOptions(HttpContext http, TimeSpan? lifetime) => new()
    {
        HttpOnly = true,
        SameSite = SameSiteMode.None,
        Secure = true,
        IsEssential = true,
        Path = http.Request.PathBase.Add(Base).ToUriComponent(),
        MaxAge = lifetime,
    };
}
