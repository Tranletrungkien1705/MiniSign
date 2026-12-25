using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using MiniSign.Data;

namespace MiniSign.Services;

/// <summary>Tài khoản MiniSSO chỉ thấy dữ liệu của tổ chức ghi trong phiên. Tổ chức chưa có trong app thì không thấy và không ghi được gì.</summary>
public static class SessionTenant
{
    public const string Message = "Tổ chức của tài khoản chưa có trong hệ thống này nên chưa ghi được dữ liệu. Hãy nhờ quản trị viên thêm tổ chức.";

    // Tổ chức trong MiniSSO đang sở hữu dữ liệu có sẵn của app. Đổi chủ dữ liệu thì chỉ sửa dòng này.
    private static readonly string[] Home = ["VinaCore"];
    private static readonly string[] Open = ["/api/auth", "/api/v1/auth", "/api/v1/consent"];

    public const string HomeMessage = "Dữ liệu này thuộc tổ chức chủ quản hệ thống nên tài khoản của bạn không dùng được.";

    /// <summary>Gắn vào nhóm API đọc bảng không có cột tổ chức: không lọc được nên chỉ tổ chức gốc được dùng.</summary>
    public static async ValueTask<object?> HomeOnly(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next) =>
        ctx.HttpContext.RequestServices.GetRequiredService<ITenantContext>().OrgId == TenantContext.DefaultOrgId
            ? await next(ctx)
            : Results.Json(new { error = HomeMessage }, statusCode: StatusCodes.Status403Forbidden);

    /// <summary>Đặt sau bước xác thực và bước nhận khóa tổ chức, trước mọi chỗ dùng AppDbContext.</summary>
    public static async Task InvokeAsync(HttpContext ctx, RequestDelegate next)
    {
        var name = (ctx.User.FindFirst("tenant")?.Value ?? "").Trim();
        var tenant = ctx.RequestServices.GetRequiredService<ITenantContext>();
        // Đã chọn tổ chức khác bằng khóa riêng thì giữ. Khóa của tổ chức có sẵn nằm trong mã nguồn nên không được tính.
        if (ctx.User.Identity?.IsAuthenticated == true && name.Length > 0 && !Home.Contains(name, StringComparer.OrdinalIgnoreCase)
            && tenant.OrgId == TenantContext.DefaultOrgId && !await IsPublicAsync(ctx))
        {
            using var lookup = ctx.RequestServices.CreateScope();
            tenant.OrgId = await FindOrgAsync(lookup.ServiceProvider.GetRequiredService<AppDbContext>(), name, ctx.RequestAborted);
            if (tenant.OrgId == Guid.Empty && !HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method)
                && ctx.Request.Path.StartsWithSegments("/api") && !Open.Any(p => ctx.Request.Path.StartsWithSegments(p)))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                await ctx.Response.WriteAsJsonAsync(new { error = Message });
                return;
            }
        }
        await next(ctx);
    }

    // Khớp theo mã hoặc đúng tên. Trùng tên thì không đoán.
    private static async Task<Guid> FindOrgAsync(AppDbContext db, string name, CancellationToken ct)
    {
        var isId = Guid.TryParse(name, out var id);
        var lower = name.ToLowerInvariant();
        var found = await db.Orgs.AsNoTracking().Where(o => isId ? o.Id == id : o.Name.ToLower() == lower).Select(o => o.Id).Take(2).ToListAsync(ct);
        return found.Count == 1 ? found[0] : Guid.Empty;
    }

    // Trang khách chưa đăng nhập cũng xem được thì giữ như khách.
    private static async Task<bool> IsPublicAsync(HttpContext ctx)
    {
        if (ctx.GetEndpoint()?.Metadata is not { } meta || meta.GetMetadata<IAllowAnonymous>() is not null) return true;
        return meta.GetMetadata<IAuthorizeData>() is null
            && (!ctx.Request.Path.StartsWithSegments("/api")
                || await ctx.RequestServices.GetRequiredService<IAuthorizationPolicyProvider>().GetFallbackPolicyAsync() is null);
    }
}
