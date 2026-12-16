using System.Runtime.CompilerServices;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace VinaCore.Core.SavedViews;

public static class VinaSavedViewsEndpoints
{
    private static readonly ConditionalWeakTable<IEndpointRouteBuilder, object> Mapped = new();

    public static RouteGroupBuilder MapVinaSavedViews(
        this IEndpointRouteBuilder endpoints,
        string prefix = "/api/v1/saved-views")
    {
        var group = endpoints.MapGroup(prefix).WithTags("VinaCore Saved Views");
        if (Mapped.TryGetValue(endpoints, out _)) return group;
        Mapped.Add(endpoints, new object());

        group.MapGet("/", async (
            HttpContext http,
            VinaSavedViewStore store,
            string? appCode,
            string? screenKey,
            CancellationToken ct) =>
        {
            var owner = ResolveOwnerKey(http);
            var items = await store.ListAsync(owner, appCode, screenKey, ct);
            return Results.Ok(new { items, count = items.Count });
        });

        group.MapPost("/", async (
            HttpContext http,
            VinaSavedViewStore store,
            CreateSavedViewRequest request,
            CancellationToken ct) =>
        {
            try
            {
                var owner = ResolveOwnerKey(http);
                var saved = await store.SaveAsync(owner, request, ct);
                return Results.Created($"{prefix.TrimEnd('/')}/{saved.Id}", saved);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = "INVALID_SAVED_VIEW", message = ex.Message });
            }
        });

        group.MapPatch("/{id}/pin", async (
            HttpContext http,
            VinaSavedViewStore store,
            string id,
            TogglePinSavedViewRequest request,
            CancellationToken ct) =>
        {
            var owner = ResolveOwnerKey(http);
            var isAdmin = IsAdmin(http);
            var updated = await store.SetPinnedAsync(owner, id, request.IsPinned, isAdmin, ct);
            if (!updated)
            {
                return Results.NotFound(new { error = "NOT_FOUND", message = "Không tìm thấy bộ lọc đã lưu." });
            }
            return Results.Ok(new { id, isPinned = request.IsPinned });
        });

        group.MapDelete("/{id}", async (
            HttpContext http,
            VinaSavedViewStore store,
            string id,
            CancellationToken ct) =>
        {
            var owner = ResolveOwnerKey(http);
            var isAdmin = IsAdmin(http);
            var deleted = await store.DeleteAsync(owner, id, isAdmin, ct);
            if (!deleted)
            {
                return Results.NotFound(new { error = "NOT_FOUND", message = "Không tìm thấy bộ lọc đã lưu để xóa." });
            }
            return Results.Ok(new { id, deleted = true });
        });

        return group;
    }

    private static string ResolveOwnerKey(HttpContext http)
    {
        if (http.User.Identity?.IsAuthenticated == true)
        {
            var uid = http.User.FindFirstValue("sub")
                ?? http.User.FindFirstValue(ClaimTypes.NameIdentifier)
                ?? http.User.FindFirstValue("email")
                ?? http.User.FindFirstValue(ClaimTypes.Email);
            if (!string.IsNullOrWhiteSpace(uid)) return uid.Trim().ToLowerInvariant();
        }
        return "anonymous";
    }

    private static bool IsAdmin(HttpContext http)
        => http.User.Identity?.IsAuthenticated == true &&
           (http.User.IsInRole("Admin") || http.User.IsInRole("SuperAdmin"));
}
