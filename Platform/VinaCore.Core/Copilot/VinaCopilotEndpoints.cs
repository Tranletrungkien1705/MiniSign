using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace VinaCore.Core.Copilot;

public static class VinaCopilotEndpoints
{
    public static RouteGroupBuilder MapVinaCopilotEndpoints(
        this IEndpointRouteBuilder endpoints,
        string prefix = "/api/v1/copilot",
        Func<HttpContext, CopilotActorContext>? resolveActor = null)
    {
        var group = endpoints.MapGroup(prefix).WithTags("VinaCore Actionable Copilot");

        group.MapGet("/meta", async (
            HttpContext http,
            VinaCopilotEngine engine,
            CancellationToken ct) =>
        {
            var actor = ResolveTokenBoundActor(http, resolveActor, null);
            var meta = await engine.GetMetaAsync(actor, ct);
            return Results.Ok(meta);
        });

        group.MapGet("/apis", (
            HttpContext http,
            VinaApiCatalogDiscoveryService? catalog) =>
        {
            var actor = ResolveTokenBoundActor(http, resolveActor, null);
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
            CopilotChatRequest request,
            CancellationToken ct) =>
        {
            var actor = ResolveTokenBoundActor(http, resolveActor, request.Role);
            var resp = await engine.ChatAsync(request, actor, ct);
            return ToHttpResult(resp);
        });

        group.MapPost("/confirm/{actionId}", async (
            HttpContext http,
            VinaCopilotEngine engine,
            string actionId,
            CancellationToken ct) =>
        {
            var actor = ResolveTokenBoundActor(http, resolveActor, null);
            var resp = await engine.ConfirmActionAsync(actionId, actor, ct);
            return ToHttpResult(resp);
        });

        group.MapPost("/cancel/{actionId}", async (
            HttpContext http,
            VinaCopilotEngine engine,
            string actionId,
            CancellationToken ct) =>
        {
            var actor = ResolveTokenBoundActor(http, resolveActor, null);
            var resp = await engine.CancelActionAsync(actionId, actor, ct);
            return ToHttpResult(resp);
        });

        group.MapGet("/history", async (
            HttpContext http,
            VinaCopilotEngine engine,
            string? conversationId,
            int? limit,
            CancellationToken ct) =>
        {
            var actor = ResolveTokenBoundActor(http, resolveActor, null);
            var history = await engine.GetHistoryAsync(actor, conversationId, limit ?? 50, ct);
            return Results.Ok(history);
        });

        group.MapGet("/audit", async (
            HttpContext http,
            VinaCopilotEngine engine,
            string? actorUserId,
            int? limit,
            CancellationToken ct) =>
        {
            var actor = ResolveTokenBoundActor(http, resolveActor, null);
            var isAdmin = actor.Roles.Any(r => r.Equals("Admin", StringComparison.OrdinalIgnoreCase)
                || r.Equals("SuperAdmin", StringComparison.OrdinalIgnoreCase)
                || r.Equals("Manager", StringComparison.OrdinalIgnoreCase));

            var scopedUid = isAdmin ? actorUserId : actor.UserId;
            var entries = await engine.GetAuditLogsAsync(scopedUid, limit ?? 50, ct);
            return Results.Ok(entries);
        });

        return group;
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
