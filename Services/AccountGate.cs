using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;

namespace MiniSign.Services;

/// <summary>Lớp chặn thứ hai sau MiniSSO: tài khoản chưa được gán tổ chức, vai máy hoặc vai lạ không dùng được API nội bộ.</summary>
public static class AccountGate
{
    public const string Message = "Tài khoản chưa được gán tổ chức, nhờ quản trị cấp quyền.";

    // Vai của MiniSSO và tên tiếng Việt, rồi vai riêng của app này. Thêm vai mới thì thêm ở đây.
    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        "admin", "superadmin", "systemtenantadmin", "networkadmin", "companyadmin", "manager", "director", "hr", "sales", "accountant", "warehouse", "kho", "dropshipmanager", "dealer", "user",
        "quản trị", "quản trị viên", "quản lý", "giám đốc", "kế toán", "kế toán trưởng", "nhân viên", "kinh doanh", "thủ kho",
        "lãnh đạo ký", "văn thư", "pháp chế", "giám đốc cntt"
    };
    private static readonly string[] Open = ["/api/auth", "/api/v1/auth", "/api/v1/consent", "/api/whoami", "/api/me"];
    // Tự kiểm phiên bên trong hoặc chưa khai báo quyền: chặn ngay tại đây.
    private static readonly string[] SelfChecked = ["/api/v1/copilot/chat", "/api/v1/copilot/confirm", "/api/v1/copilot/cancel", "/SignGate", "/Signature"];
    // Để mở bằng chính sách chung chứ không gắn AllowAnonymous.
    private static readonly string[] Public = ["/api/verify", "/api/v1/public", "/api/v1/export/verify-report.pdf"];

    public static bool IsBlocked(ClaimsPrincipal user) => user.Identity?.IsAuthenticated == true
        && (user.Claims.Any(c => c.Type == "tenant" && c.Value.Equals("CHUA-GAN", StringComparison.OrdinalIgnoreCase))
            || !user.Claims.Where(c => c.Type is "role" or "roles" or ClaimTypes.Role)
                .SelectMany(c => c.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Any(Known.Contains));

    public static async Task InvokeAsync(HttpContext ctx, RequestDelegate next)
    {
        bool In(string[] paths) => paths.Any(p => ctx.Request.Path.StartsWithSegments(p));
        if (IsBlocked(ctx.User) && !In(Open))
        {
            if (In(SelfChecked) || !await IsPublicAsync(ctx))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                await ctx.Response.WriteAsJsonAsync(new { error = Message });
                return;
            }
            // Trang công khai vẫn mở, nhưng tài khoản bị khóa chỉ là khách: bỏ phiên để phía sau không đọc được vai hay tổ chức.
            ctx.User = new ClaimsPrincipal(new ClaimsIdentity());
            ctx.Request.Headers.Remove("Authorization");
            ctx.Request.Headers.Cookie = string.Join("; ", ctx.Request.Headers.Cookie.ToString()
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(c => !c.StartsWith("vc_access_token=")));
        }
        await next(ctx);
    }

    // Đường dẫn mà khách chưa đăng nhập cũng vào được thì không chặn.
    private static async Task<bool> IsPublicAsync(HttpContext ctx)
    {
        if (ctx.GetEndpoint()?.Metadata is not { } meta || Public.Any(p => ctx.Request.Path.StartsWithSegments(p)) || meta.GetMetadata<IAllowAnonymous>() is not null) return true;
        return meta.GetMetadata<IAuthorizeData>() is null
            && (!ctx.Request.Path.StartsWithSegments("/api")
                || await ctx.RequestServices.GetRequiredService<IAuthorizationPolicyProvider>().GetFallbackPolicyAsync() is null);
    }
}
