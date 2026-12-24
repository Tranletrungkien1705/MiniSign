using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using VinaCore.Core.Media;
using VinaCore.Core.Mesh;
using VinaCore.Core.SavedViews;

namespace VinaCore.Core.Copilot;

public static class VinaCopilotEndpoints
{
    public static RouteGroupBuilder MapVinaCopilotEndpoints(
        this IEndpointRouteBuilder endpoints,
        string prefix = "/api/v1/copilot",
        Func<HttpContext, CopilotActorContext>? resolveActor = null)
    {
        // Auto-wire idempotent universal Media Vault (PNG/PDF/MP4), Saved Views & Cross-App Event Mesh for apps that map Copilot directly
        endpoints.MapVinaMediaVault();
        endpoints.MapVinaSavedViews();
        endpoints.MapVinaEventMesh();

        var group = endpoints.MapGroup(prefix).WithTags("VinaCore Actionable Copilot");

        group.MapGet("/meta", async (
            HttpContext http,
            VinaCopilotEngine engine,
            VinaCopilotOptions? opts,
            CancellationToken ct) =>
        {
            var actor = ResolveTokenBoundActor(http, resolveActor, null);
            var isGuest = VinaApiCatalogDiscoveryService.IsGuestActor(actor);
            var requireAuth = IsAuthRequiredForCopilot(opts);
            if (requireAuth && isGuest)
            {
                var guestMeta = await engine.GetMetaAsync(actor, ct);
                return Results.Ok(guestMeta with
                {
                    Persona = guestMeta.Persona with { SuggestedPrompts = Array.Empty<string>() },
                    ActorRoles = ["Guest"],
                    AllowedTools = Array.Empty<VinaCopilotToolDescriptor>(),
                    AuthorizedApiCount = 0,
                    HistoryConsentGranted = false,
                    Authenticated = false,
                    SuggestedPrompts = Array.Empty<string>(),
                    FollowUpPrompts = Array.Empty<string>()
                });
            }
            var meta = await engine.GetMetaAsync(actor, ct);
            return Results.Ok(meta with { Authenticated = !isGuest });
        }).AllowAnonymous();

        group.MapGet("/apis", (
            HttpContext http,
            VinaApiCatalogDiscoveryService? catalog,
            VinaCopilotOptions? opts) =>
        {
            var actor = ResolveTokenBoundActor(http, resolveActor, null);
            var denied = EnforceCopilotAuthAndRole(actor, opts);
            if (denied is not null) return denied;

            var all = catalog?.GetAllDiscoveredApis() ?? Array.Empty<DiscoveredApiEndpoint>();
            var allowed = catalog?.GetAuthorizedApis(actor) ?? Array.Empty<DiscoveredApiEndpoint>();
            return Results.Ok(new
            {
                actorUserId = actor.UserId,
                actorEmail = actor.Email,
                actorRoles = actor.Roles,
                tokenBound = true,
                totalAppApis = all.Count,
                authorizedCount = allowed.Count,
                hiddenByRbac = Math.Max(0, all.Count - allowed.Count),
                apis = allowed.Select(ep => new
                {
                    ep.HttpMethod,
                    ep.RouteTemplate,
                    ep.GroupName,
                    ep.Summary,
                    ep.RequiresAuth,
                    ep.AllowAnonymous,
                    ep.AllowedRoles,
                    parameters = ep.Parameters
                })
            });
        });

        group.MapPost("/chat", async (
            HttpContext http,
            VinaCopilotEngine engine,
            VinaCopilotOptions? opts,
            CopilotChatRequest request,
            CancellationToken ct) =>
        {
            var actor = ResolveTokenBoundActor(http, resolveActor, request.Role);
            var denied = EnforceCopilotAuthAndRole(actor, opts);
            if (denied is not null) return denied;

            var resp = await engine.ChatAsync(request, actor, ct);
            return ToHttpResult(resp);
        });

        group.MapPost("/confirm/{actionId}", async (
            HttpContext http,
            VinaCopilotEngine engine,
            VinaCopilotOptions? opts,
            string actionId,
            CancellationToken ct) =>
        {
            var actor = ResolveTokenBoundActor(http, resolveActor, null);
            var denied = EnforceCopilotAuthAndRole(actor, opts);
            if (denied is not null) return denied;

            var resp = await engine.ConfirmActionAsync(actionId, actor, ct);
            return ToHttpResult(resp);
        });

        group.MapPost("/cancel/{actionId}", async (
            HttpContext http,
            VinaCopilotEngine engine,
            VinaCopilotOptions? opts,
            string actionId,
            CancellationToken ct) =>
        {
            var actor = ResolveTokenBoundActor(http, resolveActor, null);
            var denied = EnforceCopilotAuthAndRole(actor, opts);
            if (denied is not null) return denied;

            var resp = await engine.CancelActionAsync(actionId, actor, ct);
            return ToHttpResult(resp);
        });

        group.MapGet("/history", async (
            HttpContext http,
            VinaCopilotEngine engine,
            VinaCopilotOptions? opts,
            string? conversationId,
            int? limit,
            CancellationToken ct) =>
        {
            var actor = ResolveTokenBoundActor(http, resolveActor, null);
            var denied = EnforceCopilotAuthAndRole(actor, opts);
            if (denied is not null) return denied;

            var history = await engine.GetHistoryAsync(actor, conversationId, limit ?? 50, ct);
            return Results.Ok(history);
        });

        group.MapGet("/audit", async (
            HttpContext http,
            VinaCopilotEngine engine,
            VinaCopilotOptions? opts,
            string? actorUserId,
            int? limit,
            CancellationToken ct) =>
        {
            var actor = ResolveTokenBoundActor(http, resolveActor, null);
            var denied = EnforceCopilotAuthAndRole(actor, opts);
            if (denied is not null) return denied;

            var isAdmin = actor.Roles.Any(r => r.Equals("Admin", StringComparison.OrdinalIgnoreCase)
                || r.Equals("SuperAdmin", StringComparison.OrdinalIgnoreCase)
                || r.Equals("Manager", StringComparison.OrdinalIgnoreCase));

            var scopedUid = isAdmin ? actorUserId : actor.UserId;
            var entries = await engine.GetAuditLogsAsync(scopedUid, limit ?? 50, ct, actor.TenantId ?? string.Empty);
            return Results.Ok(entries);
        });

        return group;
    }

    private static bool IsAuthRequiredForCopilot(VinaCopilotOptions? opts)
    {
        var envAllowGuest = Environment.GetEnvironmentVariable("COPILOT_ALLOW_GUEST");
        if (string.Equals(envAllowGuest, "true", StringComparison.OrdinalIgnoreCase) || envAllowGuest == "1")
        {
            return false;
        }
        return opts?.RequireAuthenticatedUser ?? true;
    }

    private static IResult? EnforceCopilotAuthAndRole(CopilotActorContext actor, VinaCopilotOptions? opts)
    {
        if (!IsAuthRequiredForCopilot(opts))
        {
            return null;
        }

        if (VinaApiCatalogDiscoveryService.IsGuestActor(actor))
        {
            var unauth = new CopilotChatResponse(
                ConversationId: "unauthenticated",
                BotName: opts?.Persona?.BotName ?? "VinaCore Copilot",
                ProviderUsed: "auth-guard",
                Reply: "Bạn chưa đăng nhập hoặc đã đăng xuất (không có token hợp lệ). Vui lòng đăng nhập MiniSSO để sử dụng trợ lý AI Copilot.",
                BlockedByRbac: true,
                HttpStatusCode: StatusCodes.Status401Unauthorized);
            return Results.Json(unauth, statusCode: StatusCodes.Status401Unauthorized);
        }

        var hasValidRole = actor.Roles.Any(r =>
            !string.IsNullOrWhiteSpace(r) &&
            !r.Equals("Guest", StringComparison.OrdinalIgnoreCase) &&
            !r.Equals("Locked", StringComparison.OrdinalIgnoreCase) &&
            !r.Equals("Suspended", StringComparison.OrdinalIgnoreCase) &&
            !r.Equals("Disabled", StringComparison.OrdinalIgnoreCase) &&
            !r.Equals("None", StringComparison.OrdinalIgnoreCase));

        if (!hasValidRole)
        {
            var forbidden = new CopilotChatResponse(
                ConversationId: "forbidden",
                BotName: opts?.Persona?.BotName ?? "VinaCore Copilot",
                ProviderUsed: "rbac-guard",
                Reply: "Tài khoản hiện tại không có phân quyền sử dụng trợ lý AI Copilot. Vui lòng liên hệ Quản trị viên để được cấp quyền.",
                BlockedByRbac: true,
                HttpStatusCode: StatusCodes.Status403Forbidden);
            return Results.Json(forbidden, statusCode: StatusCodes.Status403Forbidden);
        }

        return null;
    }

    private static IResult ToHttpResult(CopilotChatResponse resp)
    {
        if (resp.HttpStatusCode != StatusCodes.Status200OK)
        {
            return Results.Json(resp, statusCode: resp.HttpStatusCode);
        }
        return resp.BlockedByRbac
            ? Results.Json(resp, statusCode: StatusCodes.Status403Forbidden)
            : Results.Ok(resp);
    }

    private static CopilotActorContext ResolveTokenBoundActor(
        HttpContext http,
        Func<HttpContext, CopilotActorContext>? resolveActor,
        string? requestedRole)
    {
        var baseActor = resolveActor is not null
            ? resolveActor(http)
            : DefaultResolveActor(http, requestedRole);

        var authHeader = http.Request.Headers.Authorization.ToString();
        var cookieHeader = http.Request.Headers.Cookie.ToString();
        var tenantHeader = http.Request.Headers["X-Tenant-Id"].ToString();
        var originBase = ResolveLocalLoopbackBaseUrl(http);

        return baseActor with
        {
            TenantId = !string.IsNullOrWhiteSpace(baseActor.TenantId)
                ? baseActor.TenantId
                : (!string.IsNullOrWhiteSpace(tenantHeader) ? tenantHeader : null),
            AuthorizationHeader = !string.IsNullOrWhiteSpace(authHeader) ? authHeader : baseActor.AuthorizationHeader,
            CookieHeader = !string.IsNullOrWhiteSpace(cookieHeader) ? cookieHeader : baseActor.CookieHeader,
            OriginBaseUrl = !string.IsNullOrWhiteSpace(originBase) ? originBase : baseActor.OriginBaseUrl
        };
    }

    private static string ResolveLocalLoopbackBaseUrl(HttpContext http)
    {
        var server = http.RequestServices.GetService<IServer>();
        var addresses = server?.Features.Get<IServerAddressesFeature>()?.Addresses;
        if (addresses is not null)
        {
            foreach (var addr in addresses)
            {
                if (Uri.TryCreate(addr.Replace("://+:", "://127.0.0.1:").Replace("://*:", "://127.0.0.1:").Replace("://[::]:", "://127.0.0.1:").Replace("://0.0.0.0:", "://127.0.0.1:"), UriKind.Absolute, out var uri) &&
                    uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) && uri.Port > 0)
                {
                    return $"http://127.0.0.1:{uri.Port}";
                }
            }
        }

        if (http.Connection.LocalPort > 0)
        {
            return $"http://127.0.0.1:{http.Connection.LocalPort}";
        }

        var portEnv = Environment.GetEnvironmentVariable("PORT");
        if (int.TryParse(portEnv, out var envPort) && envPort > 0)
        {
            return $"http://127.0.0.1:{envPort}";
        }

        return "http://127.0.0.1:8080";
    }

    public static CopilotActorContext DefaultResolveActor(HttpContext http, string? requestedRole)
    {
        var user = http.User;
        if (user.Identity?.IsAuthenticated == true)
        {
            var uid = user.FindFirstValue("sub")
                ?? user.FindFirstValue(ClaimTypes.NameIdentifier)
                ?? user.FindFirstValue("email")
                ?? user.Identity.Name
                ?? "authenticated-user";
            var email = user.FindFirstValue("email") ?? user.FindFirstValue(ClaimTypes.Email);
            var fullName = user.FindFirstValue("name") ?? user.FindFirstValue(ClaimTypes.Name) ?? email;
            var roles = user.FindAll(ClaimTypes.Role)
                .Concat(user.FindAll("role"))
                .Concat(user.FindAll("roles"))
                .SelectMany(c => c.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (roles.Count == 0)
            {
                roles.Add("User");
            }

            return new CopilotActorContext(
                UserId: uid,
                Email: email,
                FullName: fullName,
                Roles: roles,
                TenantId: user.FindFirstValue("tenant_id"),
                IpAddress: http.Connection.RemoteIpAddress?.ToString());
        }

        // Unauthenticated fallback stays strictly scoped to non-privileged default role
        var safeRole = string.Equals(requestedRole, "Sales", StringComparison.OrdinalIgnoreCase)
            ? "Sales"
            : "Guest";

        return new CopilotActorContext(
            UserId: "guest",
            Email: null,
            FullName: "Khách truy cập",
            Roles: [safeRole],
            IpAddress: http.Connection.RemoteIpAddress?.ToString());
    }
}
