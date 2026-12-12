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

    /// <summary>
    /// Middleware tự động làm mới vc_access_token bằng vc_refresh_token trước khi JwtBearer chạy.
    /// - Nếu vc_access_token còn hạn (> 60s): đi thẳng vào app, 0 round-trip.
    /// - Nếu vc_access_token hết hạn/thiếu nhưng có vc_refresh_token (14 ngày): đổi token mới ngầm (single-flight),
    ///   ghi cookie mới và bơm Authorization: Bearer vào request hiện tại để không bị đẩy ra màn hình đăng nhập.
    /// </summary>
    public static IApplicationBuilder UseVinaSsoSilentRefresh(
        this IApplicationBuilder app,
        Action<VinaSsoAuthOptions>? configure = null)
    {
        var opts = new VinaSsoAuthOptions();
        configure?.Invoke(opts);
        var authority = opts.Authority.TrimEnd('/');

        return app.Use(async (ctx, next) =>
        {
            var path = ctx.Request.Path.Value ?? "";
            if (!path.StartsWith("/api/auth/logout", StringComparison.OrdinalIgnoreCase) &&
                !path.StartsWith(opts.CallbackPath, StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrWhiteSpace(ctx.Request.Headers.Authorization.FirstOrDefault()) &&
                ctx.Request.Cookies.TryGetValue(opts.RefreshTokenCookieName, out var refreshTok) &&
                !string.IsNullOrWhiteSpace(refreshTok))
            {
                ctx.Request.Cookies.TryGetValue(opts.AccessTokenCookieName, out var currentAccess);
                if (string.IsNullOrWhiteSpace(currentAccess) || IsJwtExpiredOrExpiringSoon(currentAccess, opts.ProactiveRefreshLeadSeconds))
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
                        DeleteCookie(ctx, opts.RefreshTokenCookieName);
                    }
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
        var authority = opts.Authority.TrimEnd('/');

        // 1. Start centralized MiniSSO OAuth2 Authorization Code + PKCE S256 login
        //    Ưu tiên tái sử dụng token còn hạn hoặc tự động đổi refresh_token -> vào thẳng giao diện, KHÔNG bắt đăng nhập lại!
        app.MapGet("/api/auth/sso/login", async (HttpContext ctx, string? returnTo, bool? force) =>
        {
            var safeReturn = SanitizeLocalReturnTo(returnTo);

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

            var state = NewUrlSafeRandom(24);
            var verifier = NewUrlSafeRandom(48);
            var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

            var tx = new SsoTxPayload(state, verifier, safeReturn, DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeSeconds());
            var txEncoded = Base64Url(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(tx)));

            var isHttps = IsEffectivelyHttps(ctx);
            ctx.Response.Cookies.Append(TxCookieName, txEncoded, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = isHttps,
                Expires = DateTimeOffset.UtcNow.AddMinutes(10),
                Path = "/"
            });

            var origin = $"{(isHttps ? "https" : ctx.Request.Scheme)}://{ctx.Request.Host}";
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

            var origin = $"{(isHttps ? "https" : ctx.Request.Scheme)}://{ctx.Request.Host}";
            var redirectUri = $"{origin}{opts.CallbackPath}";
            var tokenUrl = $"{authority}/oauth/token";

            var httpFactory = ctx.RequestServices.GetService<IHttpClientFactory>();
            var (resp, body) = await PostFormWithRetryAsync(httpFactory, opts.HttpClientName, tokenUrl, new Dictionary<string, string>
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
            var auth = u.Identity?.IsAuthenticated == true;
            var tokenRefreshed = ctx.Items.TryGetValue("vc_token_refreshed", out var flag) && flag is true;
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

            if (!auth &&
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
                    }
                }
                else if (outcome.PermanentFailure)
                {
                    DeleteCookie(ctx, opts.RefreshTokenCookieName);
                }
            }

            return Results.Ok(new
            {
                authenticated = auth,
                tokenRefreshed,
                userId,
                name,
                email,
                tenant,
                roles,
                ssoAuthority = authority,
                ssoLoginUrl = "/api/auth/sso/login",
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

        // 4. Logout (clears local cookies + provides central MiniSSO SLO URL)
        app.MapPost("/api/auth/logout", (HttpContext ctx) =>
        {
            var isHttps = IsEffectivelyHttps(ctx);
            DeleteCookie(ctx, opts.AccessTokenCookieName);
            DeleteCookie(ctx, opts.RefreshTokenCookieName);
            DeleteCookie(ctx, TxCookieName);

            var origin = $"{(isHttps ? "https" : ctx.Request.Scheme)}://{ctx.Request.Host}";
            var ssoLogoutUrl = $"{authority}/oauth/logout?post_logout_redirect_uri={Uri.EscapeDataString(origin + "/")}";
            return Results.Ok(new { ok = true, ssoLogoutUrl });
        }).AllowAnonymous();

        // 5. Optional legacy/API password login proxy (accurate error codes — never hides 429/502 as wrong password)
        if (opts.EnableLegacyPasswordLoginApi)
        {
            app.MapPost("/api/auth/login", async (VinaSsoPasswordLoginReq dto, HttpContext ctx) =>
            {
                if (string.IsNullOrWhiteSpace(dto?.Email) || string.IsNullOrWhiteSpace(dto.Password))
                    return Results.BadRequest(new { error = "Vui lòng nhập đầy đủ email và mật khẩu." });

                var email = dto.Email.Trim();
                var tokenUrl = $"{authority}/oauth/token";
                var httpFactory = ctx.RequestServices.GetService<IHttpClientFactory>();
                var (resp, body) = await PostFormWithRetryAsync(httpFactory, opts.HttpClientName, tokenUrl, new Dictionary<string, string>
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
                var (resp, body) = await PostFormWithRetryAsync(httpFactory, opts.HttpClientName, $"{authority}/oauth/token", new Dictionary<string, string>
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

    private static bool IsEffectivelyHttps(HttpContext ctx) =>
        ctx.Request.IsHttps ||
        string.Equals(ctx.Request.Headers["X-Forwarded-Proto"].FirstOrDefault(), "https", StringComparison.OrdinalIgnoreCase);

    private sealed record ParsedJwtSession(string UserId, string? Name, string? Email, string Tenant, string[] Roles);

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
            return new ParsedJwtSession(sub, name, email, tenant, roleList.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        }
        catch { return null; }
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
