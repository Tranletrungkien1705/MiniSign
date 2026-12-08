using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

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
            var actor = resolveActor is not null ? resolveActor(http) : DefaultResolveActor(http, null);
            var meta = await engine.GetMetaAsync(actor, ct);
            return Results.Ok(meta);
        });

        group.MapPost("/chat", async (
            HttpContext http,
            VinaCopilotEngine engine,
            CopilotChatRequest request,
            CancellationToken ct) =>
        {
            var actor = resolveActor is not null ? resolveActor(http) : DefaultResolveActor(http, request.Role);
            var resp = await engine.ChatAsync(request, actor, ct);
            return ToHttpResult(resp);
        });

        group.MapPost("/confirm/{actionId}", async (
            HttpContext http,
            VinaCopilotEngine engine,
            string actionId,
            CancellationToken ct) =>
        {
            var actor = resolveActor is not null ? resolveActor(http) : DefaultResolveActor(http, null);
            var resp = await engine.ConfirmActionAsync(actionId, actor, ct);
            return ToHttpResult(resp);
        });

        group.MapPost("/cancel/{actionId}", async (
            HttpContext http,
            VinaCopilotEngine engine,
            string actionId,
            CancellationToken ct) =>
        {
            var actor = resolveActor is not null ? resolveActor(http) : DefaultResolveActor(http, null);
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
            var actor = resolveActor is not null ? resolveActor(http) : DefaultResolveActor(http, null);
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
            var actor = resolveActor is not null ? resolveActor(http) : DefaultResolveActor(http, null);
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
