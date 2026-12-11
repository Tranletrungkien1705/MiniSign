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

public static class VinaSsoAuthEndpoints
{
    private const string TxCookieName = "vc_sso_tx";

    public static IEndpointRouteBuilder MapVinaSsoAuthEndpoints(
        this IEndpointRouteBuilder app,
        Action<VinaSsoAuthOptions>? configure = null)
    {
        var opts = new VinaSsoAuthOptions();
        configure?.Invoke(opts);
        var authority = opts.Authority.TrimEnd('/');

        // 1. Start centralized MiniSSO OAuth2 Authorization Code + PKCE S256 login
        app.MapGet("/api/auth/sso/login", (HttpContext ctx, string? returnTo) =>
        {
            var safeReturn = SanitizeLocalReturnTo(returnTo);
            var state = NewUrlSafeRandom(24);
            var verifier = NewUrlSafeRandom(48);
            var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

            var tx = new SsoTxPayload(state, verifier, safeReturn, DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeSeconds());
            var txEncoded = Base64Url(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(tx)));

            ctx.Response.Cookies.Append(TxCookieName, txEncoded, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = ctx.Request.IsHttps,
                Expires = DateTimeOffset.UtcNow.AddMinutes(10),
                Path = "/"
            });

            var origin = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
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

        // 2. OAuth2 / OIDC Callback: exchange code + PKCE verifier with MiniSSO -> set HttpOnly vc_access_token cookie
        app.MapGet(opts.CallbackPath, async (HttpContext ctx, string? code, string? state, string? error) =>
        {
            var txRaw = ctx.Request.Cookies[TxCookieName];
            ctx.Response.Cookies.Delete(TxCookieName, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = ctx.Request.IsHttps,
                Path = "/"
            });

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

            var origin = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
            var redirectUri = $"{origin}{opts.CallbackPath}";
            var tokenUrl = $"{authority}/oauth/token";

            var httpFactory = ctx.RequestServices.GetService<IHttpClientFactory>();
            var (resp, body) = await PostFormWithRetryAsync(httpFactory, tokenUrl, new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = opts.ClientId,
                ["code"] = code,
                ["redirect_uri"] = redirectUri,
                ["code_verifier"] = tx.Verifier
            }, ctx.RequestAborted);

            if (resp is null || !resp.IsSuccessStatusCode)
                return Results.Redirect("/?sso_error=token_exchange_failed");

            string? accessToken = null;
            string? refreshToken = null;
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("access_token", out var at)) accessToken = at.GetString();
                if (doc.RootElement.TryGetProperty("refresh_token", out var rt)) refreshToken = rt.GetString();
            }
            catch { }

            if (string.IsNullOrWhiteSpace(accessToken))
                return Results.Redirect("/?sso_error=missing_token");

            ctx.Response.Cookies.Append(opts.AccessTokenCookieName, accessToken, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = ctx.Request.IsHttps,
                Expires = DateTimeOffset.UtcNow.AddHours(8),
                Path = "/"
            });

            if (!string.IsNullOrWhiteSpace(refreshToken))
            {
                ctx.Response.Cookies.Append(opts.RefreshTokenCookieName, refreshToken, new CookieOptions
                {
                    HttpOnly = true,
                    SameSite = SameSiteMode.Lax,
                    Secure = ctx.Request.IsHttps,
                    Expires = DateTimeOffset.UtcNow.AddDays(14),
                    Path = "/"
                });
            }

            return Results.Redirect(SanitizeLocalReturnTo(tx.ReturnTo));
        }).AllowAnonymous();

        // 3. Session introspection (includes tenant/organization & MiniSSO links)
        app.MapGet("/api/auth/session", (HttpContext ctx, ClaimsPrincipal u) =>
        {
            var auth = u.Identity?.IsAuthenticated == true;
            var roles = auth
                ? u.FindAll(ClaimTypes.Role)
                    .Concat(u.FindAll("role"))
                    .Select(c => c.Value)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray()
                : Array.Empty<string>();

            return Results.Ok(new
            {
                authenticated = auth,
                userId = auth ? (u.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? u.FindFirst("sub")?.Value ?? "") : "",
                name = auth ? (u.Identity?.Name ?? u.FindFirst("name")?.Value ?? u.FindFirst("email")?.Value) : null,
                email = auth ? (u.FindFirst("email")?.Value ?? u.FindFirst(ClaimTypes.Email)?.Value) : null,
                tenant = auth ? (u.FindFirst("tenant")?.Value ?? "VinaCore") : null,
                roles,
                ssoAuthority = authority,
                ssoLoginUrl = "/api/auth/sso/login",
                ssoRegisterUrl = $"{authority}/register",
                ssoPortalUrl = $"{authority}/portal"
            });
        }).AllowAnonymous();

        // 4. Logout (clears local cookies + provides central MiniSSO SLO URL)
        app.MapPost("/api/auth/logout", (HttpContext ctx) =>
        {
            var cookieOpts = new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = ctx.Request.IsHttps,
                Path = "/"
            };
            ctx.Response.Cookies.Delete(opts.AccessTokenCookieName, cookieOpts);
            ctx.Response.Cookies.Delete(opts.RefreshTokenCookieName, cookieOpts);
            ctx.Response.Cookies.Delete(TxCookieName, cookieOpts);

            var origin = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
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
                var (resp, body) = await PostFormWithRetryAsync(httpFactory, tokenUrl, new Dictionary<string, string>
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

                string? accessToken = null;
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("access_token", out var tokEl))
                        accessToken = tokEl.GetString();
                }
                catch { }

                if (string.IsNullOrWhiteSpace(accessToken))
                    return Results.Json(new { error = "MiniSSO không trả về phiên đăng nhập hợp lệ." }, statusCode: 502);

                ctx.Response.Cookies.Append(opts.AccessTokenCookieName, accessToken, new CookieOptions
                {
                    HttpOnly = true,
                    SameSite = SameSiteMode.Lax,
                    Secure = ctx.Request.IsHttps,
                    Expires = DateTimeOffset.UtcNow.AddHours(8),
                    Path = "/"
                });

                return Results.Ok(new { access_token = accessToken, token_type = "Bearer", email });
            }).AllowAnonymous();
        }

        return app;
    }

    private static async Task<(HttpResponseMessage? Response, string Body)> PostFormWithRetryAsync(
        IHttpClientFactory? factory,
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
                var client = factory?.CreateClient() ?? owned!;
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
