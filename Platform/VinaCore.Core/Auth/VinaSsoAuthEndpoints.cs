using System.Collections.Concurrent;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace VinaCore.Core.Auth;

public sealed class VinaSsoAuthOptions
{
    public string Authority { get; set; } =
        Environment.GetEnvironmentVariable("SSO_AUTHORITY") ?? "https://minisso-pw2f.onrender.com";

    public string ClientId { get; set; } =
        Environment.GetEnvironmentVariable("SSO_CLIENT_ID") ?? "vinacore-fleet-sso";

    public string LegacyPasswordClientId { get; set; } = "fleet-service";

    public string LegacyPasswordClientSecret { get; set; } =
        Environment.GetEnvironmentVariable("SSO_CLIENT_SECRET") ?? "";

    public string Scope { get; set; } = "openid profile email roles tenant api";

    public string AccessTokenCookieName { get; set; } = "vc_access_token";

    public string RefreshTokenCookieName { get; set; } = "vc_refresh_token";

    public string CallbackPath { get; set; } = "/auth/callback";

    public string HttpClientName { get; set; } = "VinaSsoAuth";

    /// <summary>Làm mới sớm trước khi access_token hết hạn (mặc định 60 giây) để tránh gián đoạn phiên.</summary>
    public int ProactiveRefreshLeadSeconds { get; set; } = 60;

    // Production: disabled unless ENABLE_LEGACY_PASSWORD_LOGIN=true. Development/Test: enabled for compatibility.
    public bool EnableLegacyPasswordLoginApi { get; set; } = ResolveLegacyLoginDefault();

    private static bool ResolveLegacyLoginDefault()
    {
        var flag = Environment.GetEnvironmentVariable("ENABLE_LEGACY_PASSWORD_LOGIN");
        if (string.Equals(flag, "true", StringComparison.OrdinalIgnoreCase)) return true;
        var env = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
                  ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
                  ?? "Production";
        return !string.Equals(env, "Production", StringComparison.OrdinalIgnoreCase);
    }
}

internal sealed record SsoTxPayload(string State, string Verifier, string ReturnTo, long ExpUnix);

internal sealed record RefreshTokenOutcome(
    bool Succeeded,
    bool PermanentFailure,
    string? AccessToken,
    string? RefreshToken,
    int ExpiresInSeconds);

public static class VinaSsoAuthEndpoints
{
    private const string TxCookieName = "vc_sso_tx";

    // Single-flight deduplication + 15s grace cache ngăn gọi trùng refresh_token gây RFC 9700 Reuse Detection khi mở nhiều tab/API song song
    private static readonly ConcurrentDictionary<string, Lazy<Task<RefreshTokenOutcome>>> InFlightRefreshes = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, (RefreshTokenOutcome Outcome, DateTimeOffset CachedUntil)> RecentRefreshes = new(StringComparer.Ordinal);
    private static readonly TimeSpan RecentRefreshGrace = TimeSpan.FromSeconds(15);

    // Real-time Global Revocation / SLO cache (active=true cached 3s for 0ms burst performance; active=false cached 60s; bypassed on /api/auth/session & /sso-signin)
    private static readonly ConcurrentDictionary<string, (bool Active, string? Reason, DateTimeOffset CachedUntil)> SessionStatusCache = new(StringComparer.Ordinal);
    private static readonly TimeSpan ActiveSessionCacheTtl = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RevokedSessionCacheTtl = TimeSpan.FromSeconds(60);
    private static volatile VinaSsoAuthOptions? _registeredOptions;

    /// <summary>
    /// Middleware đồng bộ phiên tập trung & cưỡng chế thu hồi tức thì (Global SLO + Refresh Token Revoke/Expire) trước khi JwtBearer chạy:
    /// - Kiểm tra trạng thái phiên/refresh token với MiniSSO (cache 3s cho API burst, kiểm tra trực tiếp 0ms trên /api/auth/session & /sso-signin).
    /// - Nếu user đã đăng xuất ở BẤT KỲ app nào, hoặc refresh token hết hạn/bị chặn, hoặc tài khoản bị khóa:
    ///   xóa sạch cookie cục bộ + gỡ Authorization/Cookie ngay lập tức -> chặn 401 đồng loạt trên cả 40 app!
    /// - Nếu vc_access_token còn hợp lệ nhưng sắp hết hạn (< 60s) và vc_refresh_token còn sống: âm thầm gia hạn (single-flight).
    /// </summary>
    public static IApplicationBuilder UseVinaSsoSilentRefresh(
        this IApplicationBuilder app,
        Action<VinaSsoAuthOptions>? configure = null)
    {
        var fallbackOpts = new VinaSsoAuthOptions();
        configure?.Invoke(fallbackOpts);

        return app.Use(async (ctx, next) =>
        {
            if (ctx.Items.ContainsKey("vc_sso_mw_ran"))
            {
                await next();
                return;
            }
            ctx.Items["vc_sso_mw_ran"] = true;

            var opts = _registeredOptions ?? fallbackOpts;
            var authority = opts.Authority.TrimEnd('/');
            var path = ctx.Request.Path.Value ?? "";
            var isStaticAsset = path.StartsWith("/assets/", StringComparison.OrdinalIgnoreCase) ||
                                path.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ||
                                path.EndsWith(".css", StringComparison.OrdinalIgnoreCase) ||
                                path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ||
                                path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                                path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) ||
                                path.EndsWith(".woff2", StringComparison.OrdinalIgnoreCase);

            var isAuthMgmtPath = path.StartsWith("/api/auth/logout", StringComparison.OrdinalIgnoreCase) ||
                                 path.StartsWith("/api/auth/sso/direct-", StringComparison.OrdinalIgnoreCase) ||
                                 path.StartsWith("/sso-handoff", StringComparison.OrdinalIgnoreCase) ||
                                 path.StartsWith(opts.CallbackPath, StringComparison.OrdinalIgnoreCase) ||
                                 path.StartsWith("/health", StringComparison.OrdinalIgnoreCase) ||
                                 path.StartsWith("/api/v1/health", StringComparison.OrdinalIgnoreCase);

            if (!isStaticAsset && !isAuthMgmtPath)
            {
                var authHeader = ctx.Request.Headers.Authorization.FirstOrDefault();
                var bearerJwt = !string.IsNullOrWhiteSpace(authHeader) && authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                    ? authHeader["Bearer ".Length..].Trim()
                    : null;
                ctx.Request.Cookies.TryGetValue(opts.AccessTokenCookieName, out var cookieJwt);
                ctx.Request.Cookies.TryGetValue(opts.RefreshTokenCookieName, out var refreshTok);
                var activeJwt = !string.IsNullOrWhiteSpace(bearerJwt) ? bearerJwt : cookieJwt;

                // 1. Real-time Global SLO & Refresh-Token Revocation/Expiry Check
                if (!string.IsNullOrWhiteSpace(activeJwt) || !string.IsNullOrWhiteSpace(refreshTok))
                {
                    var parsed = !string.IsNullOrWhiteSpace(activeJwt) ? TryReadJwtClaims(activeJwt) : null;
                    var uid = parsed?.UserId;
                    var sid = parsed?.SessionId;
                    var rth = !string.IsNullOrWhiteSpace(refreshTok) ? Sha256HexLower(refreshTok.Trim()) : null;

                    if (!string.IsNullOrWhiteSpace(uid) || !string.IsNullOrWhiteSpace(sid) || !string.IsNullOrWhiteSpace(rth))
                    {
                        var forceFresh = path.Equals("/api/auth/session", StringComparison.OrdinalIgnoreCase) ||
                                         path.Equals("/sso-signin", StringComparison.OrdinalIgnoreCase) ||
                                         path.Equals("/api/auth/sso/login", StringComparison.OrdinalIgnoreCase);

                        var (isActive, reason) = await CheckCentralSessionActiveAsync(ctx, authority, opts, uid, sid, rth, forceFresh);
                        if (!isActive)
                        {
                            DeleteCookie(ctx, opts.AccessTokenCookieName);
                            DeleteCookie(ctx, opts.RefreshTokenCookieName);
                            StripAuthFromIncomingRequest(ctx, opts.AccessTokenCookieName, opts.RefreshTokenCookieName);
                            ctx.Items["vc_session_revoked"] = true;
                            ctx.Items["vc_session_revoked_reason"] = reason ?? "session_revoked";
                            await next();
                            return;
                        }
                    }
                }

                // 2. Silent access_token refresh when access_token is missing or expiring soon
                if (string.IsNullOrWhiteSpace(bearerJwt) &&
                    !string.IsNullOrWhiteSpace(refreshTok))
                {
                    if (string.IsNullOrWhiteSpace(cookieJwt) || IsJwtExpiredOrExpiringSoon(cookieJwt, opts.ProactiveRefreshLeadSeconds))
                    {
                        var outcome = await TryRefreshSingleFlightAsync(ctx, authority, opts, refreshTok.Trim());
                        if (outcome.Succeeded && !string.IsNullOrWhiteSpace(outcome.AccessToken))
                        {
                            WriteAuthCookies(ctx, opts, outcome.AccessToken, outcome.RefreshToken, outcome.ExpiresInSeconds);
                            ctx.Request.Headers.Authorization = $"Bearer {outcome.AccessToken}";
                            ctx.Items["vc_token_refreshed"] = true;
                        }
                        else if (outcome.PermanentFailure)
                        {
                            DeleteCookie(ctx, opts.AccessTokenCookieName);
                            DeleteCookie(ctx, opts.RefreshTokenCookieName);
                            StripAuthFromIncomingRequest(ctx, opts.AccessTokenCookieName, opts.RefreshTokenCookieName);
                            ctx.Items["vc_session_revoked"] = true;
                            ctx.Items["vc_session_revoked_reason"] = "refresh_token_revoked_or_expired";
                        }
                    }
                }
                // 3. Hard API-layer Screen RBAC 403 Enforcement (chặn user thường gọi thẳng API Báo cáo / Quản trị khi không có quyền)
                var effectiveJwtForRbac = ctx.Request.Headers.Authorization.FirstOrDefault() is { } ah && ah.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                    ? ah["Bearer ".Length..].Trim()
                    : activeJwt;
                var (rbacAllowed, rbacReason) = VinaCore.Core.Security.VinaScreenRbacEndpoints.CheckApiRequestAllowed(ctx, effectiveJwtForRbac);
                if (!rbacAllowed)
                {
                    ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                    ctx.Response.ContentType = "application/json; charset=utf-8";
                    await ctx.Response.WriteAsync(JsonSerializer.Serialize(new
                    {
                        error = "FORBIDDEN_BY_RBAC",
                        message = rbacReason ?? "Bạn không có quyền truy cập chức năng này."
                    }));
                    return;
                }
            }

            await next();
        });
    }

    public static IEndpointRouteBuilder MapVinaSsoAuthEndpoints(
        this IEndpointRouteBuilder app,
        Action<VinaSsoAuthOptions>? configure = null)
    {
        var opts = new VinaSsoAuthOptions();
        configure?.Invoke(opts);
        _registeredOptions = opts;
        var authority = opts.Authority.TrimEnd('/');

        // 1. Centralized MiniSSO Sign-In (Safe-Browsing-Clean Edge Broker + 60s Handoff Ticket + Same-Origin Login)
        //    - Đã có cookie app này -> vào thẳng (0 click).
        //    - Đã login ở BẤT KỲ app nào khác -> Edge SSO Broker cấp Handoff Ticket 60s dùng 1 lần -> vào thẳng (0 click, 0 báo đỏ!).
        //    - Chưa login ở đâu cả -> hiện form đăng nhập same-origin -> tự đồng bộ phiên lên Edge Broker cho 39 app còn lại.
        var useBrowserRedirect = string.Equals(
            Environment.GetEnvironmentVariable("SSO_BROWSER_REDIRECT"),
            "true",
            StringComparison.OrdinalIgnoreCase);

        var edgeBrokerUrl = ResolveEdgeBrokerUrl(authority);

        async Task<string?> TryBuildEdgeEstablishUrlAsync(HttpContext ctx, string? refreshToken, string safeReturn, string? explicitOrigin = null)
        {
            if (useBrowserRedirect || string.IsNullOrWhiteSpace(edgeBrokerUrl) || string.IsNullOrWhiteSpace(refreshToken))
                return null;
            try
            {
                var httpFactory = ctx.RequestServices.GetService<IHttpClientFactory>();
                var mintPayload = JsonSerializer.Serialize(new
                {
                    refreshToken,
                    targetOrigin = edgeBrokerUrl
                });
                var (mintResp, mintBody) = await PostJsonWithAuthorityFallbackAsync(
                    httpFactory, opts.HttpClientName, authority, "/api/auth/handoff/mint", mintPayload, ctx.RequestAborted);
                if (mintResp is not null && mintResp.IsSuccessStatusCode && !string.IsNullOrWhiteSpace(mintBody))
                {
                    using var mDoc = JsonDocument.Parse(mintBody);
                    if (mDoc.RootElement.TryGetProperty("ticket", out var tkEl) && tkEl.GetString() is { Length: > 0 } brokerTicket)
                    {
                        var origin = ResolvePublicOrigin(ctx, explicitOrigin);
                        var fullReturn = $"{origin}{safeReturn}";
                        return $"{edgeBrokerUrl}/edge/sso/establish" +
                               $"?ticket={Uri.EscapeDataString(brokerTicket)}" +
                               $"&returnTo={Uri.EscapeDataString(fullReturn)}";
                    }
                }
            }
            catch { }
            return null;
        }

        async Task<IResult> HandleSsoSignInAsync(HttpContext ctx, string? returnTo, bool? force)
        {
            var safeReturn = SanitizeLocalReturnTo(returnTo);
            var isHttps = IsEffectivelyHttps(ctx);
            var origin = ResolvePublicOrigin(ctx);
            var displayHost = Uri.TryCreate(origin, UriKind.Absolute, out var originUri) ? originUri.Host : ctx.Request.Host.Host;

            if (force != true)
            {
                if (ctx.User.Identity?.IsAuthenticated == true)
                {
                    return Results.Redirect(safeReturn);
                }

                if (ctx.Request.Cookies.TryGetValue(opts.RefreshTokenCookieName, out var existingRt) &&
                    !string.IsNullOrWhiteSpace(existingRt))
                {
                    var refreshed = await TryRefreshSingleFlightAsync(ctx, authority, opts, existingRt.Trim());
                    if (refreshed.Succeeded && !string.IsNullOrWhiteSpace(refreshed.AccessToken))
                    {
                        WriteAuthCookies(ctx, opts, refreshed.AccessToken, refreshed.RefreshToken, refreshed.ExpiresInSeconds);
                        return Results.Redirect(safeReturn);
                    }
                    if (refreshed.PermanentFailure)
                    {
                        DeleteCookie(ctx, opts.RefreshTokenCookieName);
                    }
                }
            }

            if (!useBrowserRedirect)
            {
                var alreadyChecked = string.Equals(ctx.Request.Query["checked"].FirstOrDefault(), "1", StringComparison.Ordinal);
                if (!alreadyChecked && force != true && !string.IsNullOrWhiteSpace(edgeBrokerUrl))
                {
                    var checkUrl =
                        $"{edgeBrokerUrl}/edge/sso/check" +
                        $"?target={Uri.EscapeDataString(origin)}" +
                        $"&returnTo={Uri.EscapeDataString(safeReturn)}";
                    return Results.Redirect(checkUrl);
                }

                ctx.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
                return Results.Content(RenderSameOriginSsoHtml(safeReturn, displayHost), "text/html; charset=utf-8");
            }

            var state = NewUrlSafeRandom(24);
            var verifier = NewUrlSafeRandom(48);
            var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

            var tx = new SsoTxPayload(state, verifier, safeReturn, DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeSeconds());
            var txEncoded = Base64Url(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(tx)));

            ctx.Response.Cookies.Append(TxCookieName, txEncoded, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = isHttps,
                Expires = DateTimeOffset.UtcNow.AddMinutes(10),
                Path = "/"
            });

            var redirectUri = $"{origin}{opts.CallbackPath}";
            var authorizeUrl =
                $"{authority}/oauth/authorize" +
                $"?response_type=code" +
                $"&client_id={Uri.EscapeDataString(opts.ClientId)}" +
                $"&redirect_uri={Uri.EscapeDataString(redirectUri)}" +
                $"&scope={Uri.EscapeDataString(opts.Scope)}" +
                $"&state={Uri.EscapeDataString(state)}" +
                $"&code_challenge={Uri.EscapeDataString(challenge)}" +
                $"&code_challenge_method=S256";

            return Results.Redirect(authorizeUrl);
        }

        app.MapGet("/sso-signin", (HttpContext ctx, string? returnTo, bool? force) => HandleSsoSignInAsync(ctx, returnTo, force)).AllowAnonymous();
        app.MapGet("/api/auth/sso/login", (HttpContext ctx, string? returnTo, bool? force) => HandleSsoSignInAsync(ctx, returnTo, force)).AllowAnonymous();

        // 1a. Single-Use 60s Handoff Ticket Exchange (called via silent Edge SSO Broker -> 0-click cross-app login!)
        app.MapGet("/sso-handoff", async (HttpContext ctx, string? ticket, string? returnTo) =>
        {
            var safeReturn = SanitizeLocalReturnTo(returnTo);
            var fallback = $"/sso-signin?checked=1&returnTo={Uri.EscapeDataString(safeReturn)}";
            if (string.IsNullOrWhiteSpace(ticket))
                return Results.Redirect(fallback);

            var origin = ResolvePublicOrigin(ctx);
            var httpFactory = ctx.RequestServices.GetService<IHttpClientFactory>();
            var exPayload = JsonSerializer.Serialize(new { ticket = ticket.Trim(), targetOrigin = origin });
            var (exResp, exBody) = await PostJsonWithAuthorityFallbackAsync(
                httpFactory, opts.HttpClientName, authority, "/api/auth/handoff/exchange", exPayload, ctx.RequestAborted);

            if (exResp is null || !exResp.IsSuccessStatusCode || string.IsNullOrWhiteSpace(exBody))
                return Results.Redirect(fallback);

            try
            {
                using var doc = JsonDocument.Parse(exBody);
                var root = doc.RootElement;
                var at = root.TryGetProperty("accessToken", out var atEl) ? atEl.GetString() : null;
                var rt = root.TryGetProperty("refreshToken", out var rtEl) ? rtEl.GetString() : null;
                var exp = root.TryGetProperty("expiresIn", out var expEl) && expEl.TryGetInt32(out var expVal) ? expVal : 7200;
                if (string.IsNullOrWhiteSpace(at))
                    return Results.Redirect(fallback);

                WriteAuthCookies(ctx, opts, at, rt, exp);
                return Results.Redirect(safeReturn);
            }
            catch
            {
                return Results.Redirect(fallback);
            }
        }).AllowAnonymous();

        // 1b. Same-Origin Server-to-Server MiniSSO Login & MFA Verify (Zero cross-domain browser redirect -> Zero Chrome Safe Browsing red warning!)
        app.MapPost("/api/auth/sso/direct-login", async (VinaSsoDirectLoginReq dto, HttpContext ctx) =>
        {
            var email = (dto?.Email ?? "").Trim();
            var password = dto?.Password ?? "";
            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
                return Results.BadRequest(new { error = "Vui lòng nhập đầy đủ email và mật khẩu tài khoản VinaCore." });

            var httpFactory = ctx.RequestServices.GetService<IHttpClientFactory>();
            var payload = JsonSerializer.Serialize(new
            {
                email,
                password,
                rememberMe = dto?.RememberMe ?? true,
                mfaCode = string.IsNullOrWhiteSpace(dto?.MfaCode) ? null : dto!.MfaCode!.Trim()
            });
            var (resp, body) = await PostJsonWithAuthorityFallbackAsync(httpFactory, opts.HttpClientName, authority, "/api/auth/login", payload, ctx.RequestAborted);
            if (resp is null)
                return Results.Json(new { error = "Không kết nối được máy chủ xác thực MiniSSO. Vui lòng thử lại sau vài giây." }, statusCode: 502);

            var statusCode = (int)resp.StatusCode;
            if (statusCode == 429)
                return Results.Json(new { error = "Máy chủ MiniSSO đang quá tải tạm thời. Vui lòng thử lại sau 2 giây." }, statusCode: 503);
            if (statusCode >= 500)
                return Results.Json(new { error = $"Máy chủ MiniSSO đang khởi động (HTTP {statusCode}). Vui lòng bấm Đăng nhập lại sau vài giây." }, statusCode: 503);

            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                var root = doc.RootElement;
                if (!resp.IsSuccessStatusCode)
                {
                    var errMsg = root.TryGetProperty("error", out var eEl) ? eEl.GetString() : null;
                    return Results.Json(new { error = string.IsNullOrWhiteSpace(errMsg) ? "Sai email hoặc mật khẩu." : errMsg }, statusCode: statusCode);
                }

                if (root.TryGetProperty("mfaRequired", out var mfaEl) && mfaEl.ValueKind == JsonValueKind.True)
                {
                    var chTok = root.TryGetProperty("challengeToken", out var cEl) ? cEl.GetString() : "";
                    return Results.Ok(new { ok = false, mfaRequired = true, challengeToken = chTok, email });
                }

                var at = root.TryGetProperty("accessToken", out var atEl) ? atEl.GetString() : null;
                var rt = root.TryGetProperty("refreshToken", out var rtEl) ? rtEl.GetString() : null;
                var exp = root.TryGetProperty("expiresIn", out var expEl) && expEl.TryGetInt32(out var expVal) ? expVal : 7200;
                if (string.IsNullOrWhiteSpace(at))
                    return Results.Json(new { error = "MiniSSO không trả về phiên đăng nhập hợp lệ." }, statusCode: 502);

                WriteAuthCookies(ctx, opts, at, rt, exp);
                var safeReturn = SanitizeLocalReturnTo(dto?.ReturnTo);
                var establishUrl = await TryBuildEdgeEstablishUrlAsync(ctx, rt, safeReturn, dto?.PublicOrigin);
                return Results.Ok(new { ok = true, returnTo = establishUrl ?? safeReturn });
            }
            catch
            {
                return Results.Json(new { error = "Phản hồi từ MiniSSO không hợp lệ. Vui lòng thử lại." }, statusCode: 502);
            }
        }).AllowAnonymous();

        app.MapPost("/api/auth/sso/direct-mfa", async (VinaSsoDirectMfaReq dto, HttpContext ctx) =>
        {
            if (string.IsNullOrWhiteSpace(dto?.ChallengeToken) || string.IsNullOrWhiteSpace(dto?.Code))
                return Results.BadRequest(new { error = "Vui lòng nhập mã xác thực MFA." });

            var httpFactory = ctx.RequestServices.GetService<IHttpClientFactory>();
            var payload = JsonSerializer.Serialize(new { challengeToken = dto.ChallengeToken, code = dto.Code.Trim() });
            var (resp, body) = await PostJsonWithAuthorityFallbackAsync(httpFactory, opts.HttpClientName, authority, "/api/auth/mfa-verify", payload, ctx.RequestAborted);
            if (resp is null)
                return Results.Json(new { error = "Không kết nối được máy chủ MiniSSO." }, statusCode: 502);

            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                var root = doc.RootElement;
                if (!resp.IsSuccessStatusCode)
                {
                    var errMsg = root.TryGetProperty("error", out var eEl) ? eEl.GetString() : "Mã MFA không hợp lệ.";
                    return Results.Json(new { error = errMsg }, statusCode: (int)resp.StatusCode);
                }

                var at = root.TryGetProperty("accessToken", out var atEl) ? atEl.GetString() : null;
                var rt = root.TryGetProperty("refreshToken", out var rtEl) ? rtEl.GetString() : null;
                var exp = root.TryGetProperty("expiresIn", out var expEl) && expEl.TryGetInt32(out var expVal) ? expVal : 7200;
                if (string.IsNullOrWhiteSpace(at))
                    return Results.Json(new { error = "MiniSSO không trả về phiên hợp lệ sau MFA." }, statusCode: 502);

                WriteAuthCookies(ctx, opts, at, rt, exp);
                var safeReturn = SanitizeLocalReturnTo(dto.ReturnTo);
                var establishUrl = await TryBuildEdgeEstablishUrlAsync(ctx, rt, safeReturn, dto.PublicOrigin);
                return Results.Ok(new { ok = true, returnTo = establishUrl ?? safeReturn });
            }
            catch
            {
                return Results.Json(new { error = "Phản hồi xác thực MFA không hợp lệ." }, statusCode: 502);
            }
        }).AllowAnonymous();

        // 2. OAuth2 / OIDC Callback: exchange code + PKCE verifier with MiniSSO -> set HttpOnly vc_access_token & vc_refresh_token cookies
        app.MapGet(opts.CallbackPath, async (HttpContext ctx, string? code, string? state, string? error) =>
        {
            var isHttps = IsEffectivelyHttps(ctx);
            var txRaw = ctx.Request.Cookies[TxCookieName];
            DeleteCookie(ctx, TxCookieName);

            if (!string.IsNullOrWhiteSpace(error))
                return Results.Redirect($"/?sso_error={Uri.EscapeDataString(error)}");

            if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(state) || string.IsNullOrWhiteSpace(txRaw))
                return Results.Redirect("/?sso_error=invalid_callback");

            SsoTxPayload? tx = null;
            try
            {
                var json = Encoding.UTF8.GetString(FromBase64Url(txRaw));
                tx = JsonSerializer.Deserialize<SsoTxPayload>(json);
            }
            catch { }

            if (tx is null || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(tx.State), Encoding.UTF8.GetBytes(state))
                || DateTimeOffset.UtcNow.ToUnixTimeSeconds() > tx.ExpUnix)
            {
                return Results.Redirect("/?sso_error=state_expired");
            }

            var origin = ResolvePublicOrigin(ctx);
            var redirectUri = $"{origin}{opts.CallbackPath}";

            var httpFactory = ctx.RequestServices.GetService<IHttpClientFactory>();
            var (resp, body) = await PostFormWithAuthorityFallbackAsync(httpFactory, opts.HttpClientName, authority, "/oauth/token", new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = opts.ClientId,
                ["code"] = code,
                ["redirect_uri"] = redirectUri,
                ["code_verifier"] = tx.Verifier
            }, ctx.RequestAborted);

            if (resp is null || !resp.IsSuccessStatusCode)
                return Results.Redirect("/?sso_error=token_exchange_failed");

            var (accessToken, refreshToken, expiresIn) = ParseTokenResponse(body);
            if (string.IsNullOrWhiteSpace(accessToken))
                return Results.Redirect("/?sso_error=missing_token");

            WriteAuthCookies(ctx, opts, accessToken, refreshToken, expiresIn);
            return Results.Redirect(SanitizeLocalReturnTo(tx.ReturnTo));
        }).AllowAnonymous();

        // 3. Session introspection (tái sử dụng token còn hạn ngay lập tức; nếu hết hạn thì âm thầm đổi refresh_token lấy token mới)
        app.MapGet("/api/auth/session", async (HttpContext ctx, ClaimsPrincipal u) =>
        {
            var wasRevoked = ctx.Items.TryGetValue("vc_session_revoked", out var revFlag) && revFlag is true;
            var revokedReason = ctx.Items.TryGetValue("vc_session_revoked_reason", out var rr) ? rr?.ToString() : null;
            var auth = !wasRevoked && u.Identity?.IsAuthenticated == true;
            var tokenRefreshed = !wasRevoked && ctx.Items.TryGetValue("vc_token_refreshed", out var flag) && flag is true;
            var userId = auth ? (u.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? u.FindFirst("sub")?.Value ?? "") : "";
            var name = auth ? (u.Identity?.Name ?? u.FindFirst("name")?.Value ?? u.FindFirst("email")?.Value) : null;
            var email = auth ? (u.FindFirst("email")?.Value ?? u.FindFirst(ClaimTypes.Email)?.Value) : null;
            var tenant = auth ? (u.FindFirst("tenant")?.Value ?? "VinaCore") : null;
            var roles = auth
                ? u.FindAll(ClaimTypes.Role)
                    .Concat(u.FindAll("role"))
                    .Select(c => c.Value)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray()
                : Array.Empty<string>();
            var appAccess = auth
                ? u.FindAll("app_access")
                    .Select(c => VinaCore.Core.Security.VinaScreenRbacEndpoints.NormalizeAppCode(c.Value))
                    .Where(v => v.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray()
                : Array.Empty<string>();

            if (!auth && !wasRevoked &&
                ctx.Request.Cookies.TryGetValue(opts.RefreshTokenCookieName, out var refreshTok) &&
                !string.IsNullOrWhiteSpace(refreshTok))
            {
                var outcome = await TryRefreshSingleFlightAsync(ctx, authority, opts, refreshTok.Trim());
                if (outcome.Succeeded && !string.IsNullOrWhiteSpace(outcome.AccessToken))
                {
                    WriteAuthCookies(ctx, opts, outcome.AccessToken, outcome.RefreshToken, outcome.ExpiresInSeconds);
                    var parsed = TryReadJwtClaims(outcome.AccessToken);
                    if (parsed is not null)
                    {
                        auth = true;
                        tokenRefreshed = true;
                        userId = parsed.UserId;
                        name = parsed.Name;
                        email = parsed.Email;
                        tenant = parsed.Tenant;
                        roles = parsed.Roles;
                        appAccess = parsed.AppAccess;
                    }
                }
                else if (outcome.PermanentFailure)
                {
                    DeleteCookie(ctx, opts.AccessTokenCookieName);
                    DeleteCookie(ctx, opts.RefreshTokenCookieName);
                    wasRevoked = true;
                    revokedReason = "refresh_token_revoked_or_expired";
                }
            }

            return Results.Ok(new
            {
                authenticated = auth,
                tokenRefreshed,
                revoked = wasRevoked,
                revokedReason,
                userId,
                name,
                email,
                tenant,
                roles,
                appAccess,
                ssoAuthority = authority,
                ssoLoginUrl = useBrowserRedirect ? "/api/auth/sso/login" : "/sso-signin",
                ssoRegisterUrl = $"{authority}/register",
                ssoPortalUrl = $"{authority}/portal"
            });
        }).AllowAnonymous();

        // 3b. Explicit silent refresh endpoint cho SPA gọi lại khi gặp 401 giữa phiên
        app.MapPost("/api/auth/refresh", async (HttpContext ctx) =>
        {
            if (!ctx.Request.Cookies.TryGetValue(opts.RefreshTokenCookieName, out var refreshTok) ||
                string.IsNullOrWhiteSpace(refreshTok))
            {
                return Results.Json(new { refreshed = false, error = "missing_refresh_token" }, statusCode: 401);
            }

            var outcome = await TryRefreshSingleFlightAsync(ctx, authority, opts, refreshTok.Trim());
            if (!outcome.Succeeded || string.IsNullOrWhiteSpace(outcome.AccessToken))
            {
                if (outcome.PermanentFailure)
                    DeleteCookie(ctx, opts.RefreshTokenCookieName);
                return Results.Json(new { refreshed = false, error = "refresh_failed" }, statusCode: 401);
            }

            WriteAuthCookies(ctx, opts, outcome.AccessToken, outcome.RefreshToken, outcome.ExpiresInSeconds);
            var parsed = TryReadJwtClaims(outcome.AccessToken);
            return Results.Ok(new
            {
                refreshed = true,
                authenticated = parsed is not null,
                userId = parsed?.UserId ?? "",
                name = parsed?.Name,
                email = parsed?.Email,
                tenant = parsed?.Tenant,
                roles = parsed?.Roles ?? Array.Empty<string>()
            });
        }).AllowAnonymous();

        // 4. Global Single Logout: thu hồi phiên & toàn bộ refresh token trên MiniSSO ngay lập tức + xóa cookie cục bộ + xóa Edge Broker cookie
        app.MapPost("/api/auth/logout", async (HttpContext ctx) =>
        {
            var isHttps = IsEffectivelyHttps(ctx);
            ctx.Request.Cookies.TryGetValue(opts.AccessTokenCookieName, out var currentAt);
            ctx.Request.Cookies.TryGetValue(opts.RefreshTokenCookieName, out var currentRt);
            if (string.IsNullOrWhiteSpace(currentAt))
            {
                var authHdr = ctx.Request.Headers.Authorization.FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(authHdr) && authHdr.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                    currentAt = authHdr["Bearer ".Length..].Trim();
            }

            // Immediately cascade-revoke the entire SSO session + all 40 apps' refresh tokens in MiniSSO DB!
            if (!string.IsNullOrWhiteSpace(currentRt) || !string.IsNullOrWhiteSpace(currentAt))
            {
                var parsed = !string.IsNullOrWhiteSpace(currentAt) ? TryReadJwtClaims(currentAt) : null;
                var rth = !string.IsNullOrWhiteSpace(currentRt) ? Sha256HexLower(currentRt.Trim()) : null;
                if (parsed is not null || !string.IsNullOrWhiteSpace(rth))
                {
                    var cacheKey = $"{authority}|{parsed?.UserId ?? ""}|{parsed?.SessionId ?? ""}|{rth ?? ""}";
                    SessionStatusCache[cacheKey] = (false, "global_logout", DateTimeOffset.UtcNow.Add(RevokedSessionCacheTtl));
                }

                try
                {
                    var httpFactory = ctx.RequestServices.GetService<IHttpClientFactory>();
                    var revokePayload = JsonSerializer.Serialize(new
                    {
                        refreshToken = string.IsNullOrWhiteSpace(currentRt) ? null : currentRt.Trim(),
                        accessToken = string.IsNullOrWhiteSpace(currentAt) ? null : currentAt.Trim(),
                        reason = "GlobalAppLogout"
                    });
                    await PostJsonWithAuthorityFallbackAsync(httpFactory, opts.HttpClientName, authority, "/api/auth/handoff/revoke", revokePayload, ctx.RequestAborted);
                }
                catch { }
            }

            DeleteCookie(ctx, opts.AccessTokenCookieName);
            DeleteCookie(ctx, opts.RefreshTokenCookieName);
            DeleteCookie(ctx, TxCookieName);

            var origin = ResolvePublicOrigin(ctx);
            var ssoLogoutUrl = useBrowserRedirect
                ? $"{authority}/oauth/logout?post_logout_redirect_uri={Uri.EscapeDataString(origin + "/")}"
                : (!string.IsNullOrWhiteSpace(edgeBrokerUrl)
                    ? $"{edgeBrokerUrl}/edge/sso/logout?returnTo={Uri.EscapeDataString(origin + "/sso-signin?checked=1")}"
                    : "/sso-signin?checked=1&returnTo=%2F");
            return Results.Ok(new { ok = true, globalLoggedOut = true, ssoLogoutUrl });
        }).AllowAnonymous();

        // 5. Optional legacy/API password login proxy (accurate error codes — never hides 429/502 as wrong password)
        if (opts.EnableLegacyPasswordLoginApi)
        {
            app.MapPost("/api/auth/login", async (VinaSsoPasswordLoginReq dto, HttpContext ctx) =>
            {
                if (string.IsNullOrWhiteSpace(dto?.Email) || string.IsNullOrWhiteSpace(dto.Password))
                    return Results.BadRequest(new { error = "Vui lòng nhập đầy đủ email và mật khẩu." });

                var email = dto.Email.Trim();
                var httpFactory = ctx.RequestServices.GetService<IHttpClientFactory>();
                var (resp, body) = await PostFormWithAuthorityFallbackAsync(httpFactory, opts.HttpClientName, authority, "/oauth/token", new Dictionary<string, string>
                {
                    ["grant_type"] = "password",
                    ["username"] = email,
                    ["password"] = dto.Password,
                    ["client_id"] = opts.LegacyPasswordClientId,
                    ["client_secret"] = opts.LegacyPasswordClientSecret,
                    ["scope"] = "openid profile email roles api"
                }, ctx.RequestAborted);

                if (resp is null)
                    return Results.Json(new { error = "Không kết nối được máy chủ MiniSSO. Vui lòng thử lại sau vài giây." }, statusCode: 502);

                var statusCode = (int)resp.StatusCode;
                if (statusCode == 429)
                    return Results.Json(new { error = "Máy chủ MiniSSO đang quá tải tạm thời (HTTP 429). Vui lòng thử lại sau 2 giây." }, statusCode: 503);
                if (statusCode >= 500)
                    return Results.Json(new { error = $"Máy chủ MiniSSO đang khởi động (HTTP {statusCode}). Vui lòng thử lại sau vài giây." }, statusCode: 503);
                if (!resp.IsSuccessStatusCode)
                    return Results.Json(new { error = "Sai email hoặc mật khẩu." }, statusCode: 401);

                var (accessToken, refreshToken, expiresIn) = ParseTokenResponse(body);
                if (string.IsNullOrWhiteSpace(accessToken))
                    return Results.Json(new { error = "MiniSSO không trả về phiên đăng nhập hợp lệ." }, statusCode: 502);

                WriteAuthCookies(ctx, opts, accessToken, refreshToken, expiresIn);
                return Results.Ok(new { access_token = accessToken, token_type = "Bearer", email });
            }).AllowAnonymous();
        }

        // Auto-wire Shared Cross-App Integration Facade & Screen RBAC Matrix across all apps
        VinaCore.Core.Integrations.VinaSharedServicesEndpoints.MapVinaSharedServicesEndpoints(app);
        VinaCore.Core.Security.VinaScreenRbacEndpoints.MapVinaScreenRbacEndpoints(app);

        return app;
    }

    private static async Task<RefreshTokenOutcome> TryRefreshSingleFlightAsync(
        HttpContext ctx,
        string authority,
        VinaSsoAuthOptions opts,
        string refreshToken)
    {
        var key = $"{authority}|{opts.ClientId}|{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(refreshToken)))}";
        var now = DateTimeOffset.UtcNow;

        if (RecentRefreshes.TryGetValue(key, out var cached) && cached.CachedUntil > now)
        {
            return cached.Outcome;
        }

        PruneRecentRefreshes(now);

        var httpFactory = ctx.RequestServices.GetService<IHttpClientFactory>();
        var lazy = InFlightRefreshes.GetOrAdd(key, k => new Lazy<Task<RefreshTokenOutcome>>(async () =>
        {
            try
            {
                var (resp, body) = await PostFormWithAuthorityFallbackAsync(httpFactory, opts.HttpClientName, authority, "/oauth/token", new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["client_id"] = opts.ClientId,
                    ["refresh_token"] = refreshToken
                }, CancellationToken.None);

                if (resp is not null && resp.IsSuccessStatusCode)
                {
                    var (newAt, newRt, expiresIn) = ParseTokenResponse(body);
                    if (!string.IsNullOrWhiteSpace(newAt))
                    {
                        var okOutcome = new RefreshTokenOutcome(true, false, newAt, newRt, expiresIn);
                        RecentRefreshes[k] = (okOutcome, DateTimeOffset.UtcNow.Add(RecentRefreshGrace));
                        return okOutcome;
                    }
                }

                var code = resp is not null ? (int)resp.StatusCode : 0;
                var permanent = code is 400 or 401 or 403;
                return new RefreshTokenOutcome(false, permanent, null, null, 0);
            }
            finally
            {
                InFlightRefreshes.TryRemove(k, out _);
            }
        }, LazyThreadSafetyMode.ExecutionAndPublication));

        return await lazy.Value;
    }

    private static void PruneRecentRefreshes(DateTimeOffset now)
    {
        if (RecentRefreshes.Count < 64) return;
        foreach (var kv in RecentRefreshes)
        {
            if (kv.Value.CachedUntil <= now)
                RecentRefreshes.TryRemove(kv.Key, out _);
        }
    }

    private static (string? AccessToken, string? RefreshToken, int ExpiresIn) ParseTokenResponse(string body)
    {
        string? accessToken = null;
        string? refreshToken = null;
        var expiresIn = 28800; // 8h default
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("access_token", out var atEl)) accessToken = atEl.GetString();
            if (doc.RootElement.TryGetProperty("refresh_token", out var rtEl)) refreshToken = rtEl.GetString();
            if (doc.RootElement.TryGetProperty("expires_in", out var expEl) && expEl.TryGetInt32(out var secs) && secs > 60)
                expiresIn = secs;
        }
        catch { }
        return (accessToken, refreshToken, expiresIn);
    }

    private static void WriteAuthCookies(
        HttpContext ctx,
        VinaSsoAuthOptions opts,
        string accessToken,
        string? refreshToken,
        int expiresInSeconds)
    {
        var isHttps = IsEffectivelyHttps(ctx);
        var accessTtl = expiresInSeconds > 60 ? TimeSpan.FromSeconds(expiresInSeconds) : TimeSpan.FromHours(8);
        ctx.Response.Cookies.Append(opts.AccessTokenCookieName, accessToken, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Secure = isHttps,
            Expires = DateTimeOffset.UtcNow.Add(accessTtl),
            Path = "/"
        });

        if (!string.IsNullOrWhiteSpace(refreshToken))
        {
            ctx.Response.Cookies.Append(opts.RefreshTokenCookieName, refreshToken, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = isHttps,
                Expires = DateTimeOffset.UtcNow.AddDays(14),
                Path = "/"
            });
        }
    }

    private static void DeleteCookie(HttpContext ctx, string cookieName)
    {
        ctx.Response.Cookies.Delete(cookieName, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Secure = IsEffectivelyHttps(ctx),
            Path = "/"
        });
    }

    public static bool IsJwtExpiredOrExpiringSoon(string jwt, int leadSeconds = 60)
    {
        try
        {
            var parts = jwt.Split('.');
            if (parts.Length < 2) return true;
            var json = Encoding.UTF8.GetString(FromBase64Url(parts[1]));
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("exp", out var expEl) || !expEl.TryGetInt64(out var expUnix))
                return false;
            var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return expUnix <= nowUnix + Math.Max(0, leadSeconds);
        }
        catch
        {
            return true;
        }
    }

    private static async Task<(HttpResponseMessage? Response, string Body)> PostFormWithRetryAsync(
        IHttpClientFactory? factory,
        string clientName,
        string url,
        Dictionary<string, string> fields,
        CancellationToken ct)
    {
        HttpResponseMessage? resp = null;
        string body = "";
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var owned = factory is null ? new HttpClient() : null;
                var client = factory is not null
                    ? (string.IsNullOrWhiteSpace(clientName) ? factory.CreateClient() : factory.CreateClient(clientName))
                    : owned!;
                client.Timeout = TimeSpan.FromSeconds(30);
                using var form = new FormUrlEncodedContent(fields);
                resp = await client.PostAsync(url, form, ct);
                body = await resp.Content.ReadAsStringAsync(ct);
                var code = (int)resp.StatusCode;
                if (code < 500 && code != 429) return (resp, body);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                resp = null;
            }
            if (attempt < 2)
                await Task.Delay(1200 * (attempt + 1), ct);
        }
        return (resp, body);
    }

    private static async Task<(bool Active, string? Reason)> CheckCentralSessionActiveAsync(
        HttpContext ctx,
        string authority,
        VinaSsoAuthOptions opts,
        string? uid,
        string? sid,
        string? rth,
        bool forceFresh)
    {
        // Skip self-call if this process IS MiniSSO itself handling its own requests
        if (Uri.TryCreate(authority, UriKind.Absolute, out var authUri) &&
            string.Equals(authUri.Authority, ctx.Request.Host.Value, StringComparison.OrdinalIgnoreCase))
        {
            return (true, null);
        }

        var cacheKey = $"{authority}|{uid ?? ""}|{sid ?? ""}|{rth ?? ""}";
        var now = DateTimeOffset.UtcNow;
        if (!forceFresh && SessionStatusCache.TryGetValue(cacheKey, out var cached) && cached.CachedUntil > now)
        {
            return (cached.Active, cached.Reason);
        }

        if (SessionStatusCache.Count > 512)
        {
            foreach (var kv in SessionStatusCache)
                if (kv.Value.CachedUntil <= now) SessionStatusCache.TryRemove(kv.Key, out _);
        }

        var qs = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(sid)) qs.Add($"sid={Uri.EscapeDataString(sid)}");
        if (!string.IsNullOrWhiteSpace(uid)) qs.Add($"uid={Uri.EscapeDataString(uid)}");
        if (!string.IsNullOrWhiteSpace(rth)) qs.Add($"rth={Uri.EscapeDataString(rth)}");
        if (qs.Count == 0) return (true, null);

        var queryPart = $"/api/auth/session-status?{string.Join('&', qs)}";
        foreach (var candidateAuthority in ResolveHotAuthAuthorities(authority))
        {
            var statusUrl = $"{candidateAuthority}{queryPart}";
            try
            {
                var factory = ctx.RequestServices.GetService<IHttpClientFactory>();
                using var owned = factory is null ? new HttpClient() : null;
                var client = factory is not null
                    ? (string.IsNullOrWhiteSpace(opts.HttpClientName) ? factory.CreateClient() : factory.CreateClient(opts.HttpClientName))
                    : owned!;
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
                cts.CancelAfter(TimeSpan.FromSeconds(4));

                using var resp = await client.GetAsync(statusUrl, cts.Token);
                if (!resp.IsSuccessStatusCode)
                    continue;

                var body = await resp.Content.ReadAsStringAsync(cts.Token);
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                var active = !doc.RootElement.TryGetProperty("active", out var actEl) || actEl.ValueKind != JsonValueKind.False;
                var reason = doc.RootElement.TryGetProperty("reason", out var rEl) ? rEl.GetString() : null;
                var ttl = active ? ActiveSessionCacheTtl : RevokedSessionCacheTtl;
                SessionStatusCache[cacheKey] = (active, reason, DateTimeOffset.UtcNow.Add(ttl));
                return (active, reason);
            }
            catch
            {
                // Try next authority (e.g., Render fallback if Vercel Edge transiently unreachable)
            }
        }
        // Transient timeout/network blip -> fail-open briefly rather than falsely logging out active user
        return (true, null);
    }

    private static void StripAuthFromIncomingRequest(HttpContext ctx, string accessCookieName, string refreshCookieName)
    {
        ctx.Request.Headers.Remove("Authorization");
        if (ctx.Request.Headers.TryGetValue("Cookie", out var rawCookies) && rawCookies.Count > 0)
        {
            var filtered = new List<string>();
            foreach (var hdr in rawCookies)
            {
                if (string.IsNullOrWhiteSpace(hdr)) continue;
                var kept = hdr.Split(';', StringSplitOptions.RemoveEmptyEntries)
                    .Select(p => p.Trim())
                    .Where(p =>
                        !p.StartsWith(accessCookieName + "=", StringComparison.OrdinalIgnoreCase) &&
                        !p.StartsWith(refreshCookieName + "=", StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                if (kept.Length > 0) filtered.Add(string.Join("; ", kept));
            }
            if (filtered.Count > 0)
                ctx.Request.Headers.Cookie = string.Join("; ", filtered);
            else
                ctx.Request.Headers.Remove("Cookie");
        }
    }

    private static string Sha256HexLower(string input) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();

    private static readonly System.Text.RegularExpressions.Regex AllowedPublicVinaHostRegex =
        new(@"^(vinacore-[a-z0-9-]+|mini[a-z0-9-]+|qinvoicelite|macroflowatlas|dropshipopsvn|personalopshub)(-[a-z0-9-]+)?\.(onrender\.com|vercel\.app)$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static string ExtractAppFamilyToken(string host)
    {
        var firstLabel = (host ?? "").Trim().ToLowerInvariant().Split('.')[0];
        if (firstLabel.StartsWith("vinacore-", StringComparison.Ordinal))
            firstLabel = firstLabel["vinacore-".Length..];
        var dash = firstLabel.IndexOf('-');
        return dash > 0 ? firstLabel[..dash] : firstLabel;
    }

    private static bool TryNormalizeVercelOrigin(string? rawOriginOrUrl, string requestHost, out string normalizedOrigin)
    {
        normalizedOrigin = "";
        if (string.IsNullOrWhiteSpace(rawOriginOrUrl)) return false;
        if (!Uri.TryCreate(rawOriginOrUrl.Trim(), UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        var host = uri.Host.ToLowerInvariant();
        var isVinaVercel = host.EndsWith(".vercel.app", StringComparison.Ordinal) && AllowedPublicVinaHostRegex.IsMatch(host);
        if (!isVinaVercel && host != "vinacore-portal.pages.dev") return false;
        if (!string.IsNullOrWhiteSpace(requestHost) && requestHost.EndsWith(".onrender.com", StringComparison.OrdinalIgnoreCase))
        {
            var candFamily = ExtractAppFamilyToken(host);
            var reqFamily = ExtractAppFamilyToken(requestHost);
            if (!string.IsNullOrEmpty(candFamily) && !string.IsNullOrEmpty(reqFamily) &&
                !string.Equals(candFamily, reqFamily, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        normalizedOrigin = uri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
        return true;
    }

    /// <summary>
    /// Resolves the browser-facing public origin (prioritizing Vercel Edge `*.vercel.app` when
    /// requests are rewritten through Vercel proxy to a Render origin).
    /// </summary>
    public static string ResolvePublicOrigin(HttpContext ctx, string? explicitOrigin = null)
    {
        var isHttps = IsEffectivelyHttps(ctx);
        var reqHost = ctx.Request.Host.Host ?? "";
        var fallback = $"{(isHttps ? "https" : ctx.Request.Scheme)}://{ctx.Request.Host}".TrimEnd('/');

        if (TryNormalizeVercelOrigin(explicitOrigin, reqHost, out var fromExplicit))
            return fromExplicit;

        var vcOriginQuery = ctx.Request.Query["vcOrigin"].FirstOrDefault();
        if (TryNormalizeVercelOrigin(vcOriginQuery, reqHost, out var fromQuery))
            return fromQuery;

        var forwardedHosts = ctx.Request.Headers["X-Forwarded-Host"].ToString();
        if (!string.IsNullOrWhiteSpace(forwardedHosts))
        {
            foreach (var part in forwardedHosts.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (TryNormalizeVercelOrigin($"https://{part}", reqHost, out var fromFwd))
                    return fromFwd;
            }
        }

        var originHeader = ctx.Request.Headers["Origin"].FirstOrDefault();
        if (TryNormalizeVercelOrigin(originHeader, reqHost, out var fromHeader))
            return fromHeader;

        var refererHeader = ctx.Request.Headers["Referer"].FirstOrDefault();
        if (TryNormalizeVercelOrigin(refererHeader, reqHost, out var fromReferer))
            return fromReferer;

        return fallback;
    }

    private static bool IsEffectivelyHttps(HttpContext ctx) =>
        ctx.Request.IsHttps ||
        string.Equals(ctx.Request.Headers["X-Forwarded-Proto"].FirstOrDefault(), "https", StringComparison.OrdinalIgnoreCase);

    private sealed record ParsedJwtSession(string UserId, string? SessionId, string? Name, string? Email, string Tenant, string[] Roles, string[] AppAccess);

    private static ParsedJwtSession? TryReadJwtClaims(string jwt)
    {
        try
        {
            var parts = jwt.Split('.');
            if (parts.Length < 2) return null;
            var json = Encoding.UTF8.GetString(FromBase64Url(parts[1]));
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var sub = root.TryGetProperty("sub", out var sEl) ? sEl.GetString() ?? "" : "";
            var sid = root.TryGetProperty("sid", out var sidEl) ? sidEl.GetString() : null;
            var email = root.TryGetProperty("email", out var eEl) ? eEl.GetString() : null;
            var name = root.TryGetProperty("name", out var nEl) ? nEl.GetString() : email;
            var tenant = root.TryGetProperty("tenant", out var tEl) ? tEl.GetString() ?? "VinaCore" : "VinaCore";
            var roleList = new List<string>();
            if (root.TryGetProperty("role", out var rEl))
            {
                if (rEl.ValueKind == JsonValueKind.Array)
                    foreach (var item in rEl.EnumerateArray()) { if (item.GetString() is { Length: > 0 } rv) roleList.Add(rv); }
                else if (rEl.ValueKind == JsonValueKind.String && rEl.GetString() is { Length: > 0 } rv)
                    roleList.Add(rv);
            }
            if (roleList.Count == 0) roleList.Add("User");
            var appList = new List<string>();
            if (root.TryGetProperty("app_access", out var aaEl))
            {
                if (aaEl.ValueKind == JsonValueKind.Array)
                    foreach (var item in aaEl.EnumerateArray()) { if (item.GetString() is { Length: > 0 } av) appList.Add(VinaCore.Core.Security.VinaScreenRbacEndpoints.NormalizeAppCode(av)); }
                else if (aaEl.ValueKind == JsonValueKind.String && aaEl.GetString() is { Length: > 0 } av)
                    foreach (var part in av.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        appList.Add(VinaCore.Core.Security.VinaScreenRbacEndpoints.NormalizeAppCode(part));
            }
            return new ParsedJwtSession(sub, sid, name, email, tenant, roleList.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), appList.Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        }
        catch { return null; }
    }

    private static string ResolveEdgeBrokerUrl(string authority)
    {
        var configured = Environment.GetEnvironmentVariable("SSO_EDGE_BROKER_URL");
        if (configured is not null)
        {
            var trimmed = configured.Trim().TrimEnd('/');
            if (string.IsNullOrEmpty(trimmed) ||
                string.Equals(trimmed, "off", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "none", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase))
            {
                return "";
            }
            return trimmed;
        }
        return authority.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? "https://vinacore-edge-gateway.kientlt59.workers.dev"
            : "";
    }

    private static string SanitizeLocalReturnTo(string? returnTo)
    {
        if (string.IsNullOrWhiteSpace(returnTo)) return "/";
        var trimmed = returnTo.Trim();
        if (!trimmed.StartsWith('/') || trimmed.StartsWith("//", StringComparison.Ordinal) || trimmed.StartsWith("/\\", StringComparison.Ordinal))
            return "/";
        return trimmed;
    }

    private static string NewUrlSafeRandom(int byteCount) => Base64Url(RandomNumberGenerator.GetBytes(byteCount));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private const string VercelHotSsoAuthority = "https://vinacore-minisso.vercel.app";

    /// <summary>
    /// Resolves ordered Hot Auth authorities: when the ecosystem uses Render MiniSSO as canonical Authority,
    /// try Vercel Serverless Hot Auth (`https://vinacore-minisso.vercel.app`) first and fail over to Render.
    /// </summary>
    public static IReadOnlyList<string> ResolveHotAuthAuthorities(string configuredAuthority)
    {
        var clean = (configuredAuthority ?? "").Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(clean)) clean = VercelHotSsoAuthority;
        var hotVercelFirst = !string.Equals(
            Environment.GetEnvironmentVariable("SSO_HOT_VERCEL_FIRST"),
            "false",
            StringComparison.OrdinalIgnoreCase);
        if (hotVercelFirst && string.Equals(clean, "https://minisso-pw2f.onrender.com", StringComparison.OrdinalIgnoreCase))
        {
            return new[] { VercelHotSsoAuthority, clean };
        }
        return new[] { clean };
    }

    private static async Task<(HttpResponseMessage? Response, string Body)> PostJsonWithAuthorityFallbackAsync(
        IHttpClientFactory? factory,
        string clientName,
        string configuredAuthority,
        string relativePath,
        string jsonPayload,
        CancellationToken ct)
    {
        HttpResponseMessage? lastResp = null;
        string lastBody = "";
        foreach (var baseUrl in ResolveHotAuthAuthorities(configuredAuthority))
        {
            var (resp, body) = await PostJsonWithRetryAsync(factory, clientName, $"{baseUrl}{relativePath}", jsonPayload, ct);
            if (resp is not null && (int)resp.StatusCode < 500 && (int)resp.StatusCode != 429)
                return (resp, body);
            lastResp = resp;
            lastBody = body;
        }
        return (lastResp, lastBody);
    }

    private static async Task<(HttpResponseMessage? Response, string Body)> PostFormWithAuthorityFallbackAsync(
        IHttpClientFactory? factory,
        string clientName,
        string configuredAuthority,
        string relativePath,
        Dictionary<string, string> fields,
        CancellationToken ct)
    {
        HttpResponseMessage? lastResp = null;
        string lastBody = "";
        foreach (var baseUrl in ResolveHotAuthAuthorities(configuredAuthority))
        {
            var (resp, body) = await PostFormWithRetryAsync(factory, clientName, $"{baseUrl}{relativePath}", fields, ct);
            if (resp is not null && (int)resp.StatusCode < 500 && (int)resp.StatusCode != 429)
                return (resp, body);
            lastResp = resp;
            lastBody = body;
        }
        return (lastResp, lastBody);
    }

    private static async Task<(HttpResponseMessage? Response, string Body)> PostJsonWithRetryAsync(
        IHttpClientFactory? factory,
        string clientName,
        string url,
        string jsonPayload,
        CancellationToken ct)
    {
        HttpResponseMessage? resp = null;
        string body = "";
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var owned = factory is null ? new HttpClient() : null;
                var client = factory is not null
                    ? (string.IsNullOrWhiteSpace(clientName) ? factory.CreateClient() : factory.CreateClient(clientName))
                    : owned!;
                client.Timeout = TimeSpan.FromSeconds(30);
                using var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
                resp = await client.PostAsync(url, content, ct);
                body = await resp.Content.ReadAsStringAsync(ct);
                var code = (int)resp.StatusCode;
                if (code < 500 && code != 429) return (resp, body);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                resp = null;
            }
            if (attempt < 2)
                await Task.Delay(1200 * (attempt + 1), ct);
        }
        return (resp, body);
    }

    private static string RenderSameOriginSsoHtml(string returnTo, string hostName)
    {
        var safeReturnJson = JsonSerializer.Serialize(returnTo);
        var safeHost = System.Net.WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(hostName) ? "VinaCore Cloud" : hostName);
        return $$"""
<!DOCTYPE html>
<html lang="vi">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1" />
<title>Đăng nhập VinaCore Cloud — {{safeHost}}</title>
<style>
  * { box-sizing: border-box; }
  body { margin: 0; min-height: 100vh; display: flex; align-items: center; justify-content: center; padding: 20px; background: #f1f5f9; font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif; color: #0f172a; }
  .card { width: 100%; max-width: 420px; background: #fff; border: 1px solid #e2e8f0; border-radius: 16px; box-shadow: 0 18px 40px -14px rgba(15,23,42,.18); overflow: hidden; }
  .hd { background: #00703c; color: #fff; padding: 20px 24px; }
  .hd h1 { margin: 0; font-size: 18px; font-weight: 700; }
  .hd p { margin: 4px 0 0; font-size: 12.5px; opacity: .9; }
  .bd { padding: 22px 24px 24px; }
  label { display: block; font-size: 12.5px; font-weight: 600; color: #334155; margin-bottom: 5px; }
  input { width: 100%; padding: 10px 12px; border: 1px solid #cbd5e1; border-radius: 9px; font-size: 14px; outline: none; margin-bottom: 14px; }
  input:focus { border-color: #00703c; box-shadow: 0 0 0 3px rgba(0,112,60,.16); }
  .btn { width: 100%; padding: 11px 16px; border: 0; border-radius: 9px; background: #00703c; color: #fff; font-size: 14px; font-weight: 700; cursor: pointer; }
  .btn:hover { background: #005a30; }
  .btn:disabled { opacity: .6; cursor: not-allowed; }
  .err { display: none; margin-bottom: 14px; padding: 10px 12px; border-radius: 9px; background: #fef2f2; border: 1px solid #fecaca; color: #b91c1c; font-size: 13px; }
  .ft { margin-top: 14px; font-size: 12px; color: #64748b; text-align: center; }
  .hide { display: none; }
</style>
</head>
<body>
  <div class="card">
    <div class="hd">
      <h1>VinaCore Cloud SSO</h1>
      <p>Đăng nhập tập trung an toàn cho {{safeHost}}</p>
    </div>
    <div class="bd">
      <div id="err" class="err"></div>
      <form id="loginForm">
        <label for="email">Email tài khoản VinaCore</label>
        <input id="email" type="email" autocomplete="username" required placeholder="kientlt59@gmail.com" />
        <label for="password">Mật khẩu</label>
        <input id="password" type="password" autocomplete="current-password" required placeholder="••••••••" />
        <button id="submitBtn" type="submit" class="btn">Đăng nhập</button>
      </form>
      <form id="mfaForm" class="hide">
        <label for="mfaCode">Mã xác thực 2 lớp (MFA / TOTP)</label>
        <input id="mfaCode" type="text" inputmode="numeric" autocomplete="one-time-code" required placeholder="Nhập mã 6 chữ số" />
        <button id="mfaBtn" type="submit" class="btn">Xác nhận MFA</button>
      </form>
      <div class="ft">Xác thực trực tiếp tới MiniSSO qua kênh máy chủ bảo mật (không chuyển hướng tên miền ngoài).</div>
    </div>
  </div>
<script>
const RETURN_TO = {{safeReturnJson}};
let challengeToken = '';
const errBox = document.getElementById('err');
const loginForm = document.getElementById('loginForm');
const mfaForm = document.getElementById('mfaForm');
const submitBtn = document.getElementById('submitBtn');
const mfaBtn = document.getElementById('mfaBtn');
function showErr(msg) { errBox.textContent = msg; errBox.style.display = msg ? 'block' : 'none'; }

loginForm.addEventListener('submit', async (e) => {
  e.preventDefault();
  showErr('');
  submitBtn.disabled = true;
  submitBtn.textContent = 'Đang xác thực với MiniSSO...';
  try {
    const res = await fetch('/api/auth/sso/direct-login', {
      method: 'POST',
      credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        email: document.getElementById('email').value.trim(),
        password: document.getElementById('password').value,
        rememberMe: true,
        returnTo: RETURN_TO,
        publicOrigin: window.location.origin
      })
    });
    const data = await res.json().catch(() => ({}));
    if (!res.ok) { showErr(data.error || ('Đăng nhập thất bại (HTTP ' + res.status + ')')); return; }
    if (data.mfaRequired) {
      challengeToken = data.challengeToken || '';
      loginForm.classList.add('hide');
      mfaForm.classList.remove('hide');
      document.getElementById('mfaCode').focus();
      return;
    }
    window.location.replace(data.returnTo || RETURN_TO || '/');
  } catch (ex) {
    showErr('Không thể kết nối máy chủ. Vui lòng thử lại.');
  } finally {
    submitBtn.disabled = false;
    submitBtn.textContent = 'Đăng nhập';
  }
});

mfaForm.addEventListener('submit', async (e) => {
  e.preventDefault();
  showErr('');
  mfaBtn.disabled = true;
  mfaBtn.textContent = 'Đang xác minh MFA...';
  try {
    const res = await fetch('/api/auth/sso/direct-mfa', {
      method: 'POST',
      credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ challengeToken, code: document.getElementById('mfaCode').value.trim(), returnTo: RETURN_TO, publicOrigin: window.location.origin })
    });
    const data = await res.json().catch(() => ({}));
    if (!res.ok) { showErr(data.error || 'Mã MFA không hợp lệ.'); return; }
    window.location.replace(data.returnTo || RETURN_TO || '/');
  } catch (ex) {
    showErr('Lỗi kết nối khi xác minh MFA.');
  } finally {
    mfaBtn.disabled = false;
    mfaBtn.textContent = 'Xác nhận MFA';
  }
});
</script>
</body>
</html>
""";
    }

    private static byte[] FromBase64Url(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        switch (padded.Length % 4)
        {
            case 2: padded += "=="; break;
            case 3: padded += "="; break;
        }
        return Convert.FromBase64String(padded);
    }
}

public sealed record VinaSsoPasswordLoginReq(string? Email, string? Password);
public sealed record VinaSsoDirectLoginReq(string? Email, string? Password, bool? RememberMe, string? MfaCode, string? ReturnTo, string? PublicOrigin = null);
public sealed record VinaSsoDirectMfaReq(string? ChallengeToken, string? Code, string? ReturnTo, string? PublicOrigin = null);
