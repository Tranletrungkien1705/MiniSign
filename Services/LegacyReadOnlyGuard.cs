using VinaCore.Core.Security;

namespace MiniSign.Services;

/// <summary>
/// Chặn vai chỉ xem gọi lệnh ghi ở các đường cũ nằm ngoài /api/ (đường /api/ đã có VinaScreenRbacEndpoints chặn).
/// Mặc định chặn. Danh sách dưới là các POST đã rà mã ngày 24/12/2026 (thân hàm và mọi hàm được gọi) không ghi dữ liệu.
/// Lệnh mới chỉ đọc thì đọc hết mã rồi mới thêm vào đây, khớp nguyên đường dẫn.
/// </summary>
public static class LegacyReadOnlyGuard
{
    private static readonly HashSet<string> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        // Tìm, xem, tính, xuất
        "/Signature/CheckApp",
        "/Signature/CheckCertificateInfo",
        "/Signature/GetCertificateInfo",
    };

    /// <summary>Đặt ngay sau bước nhận diện người dùng.</summary>
    public static IApplicationBuilder UseLegacyReadOnlyGuard(this IApplicationBuilder app) => app.Use(async (ctx, next) =>
    {
        if (IsBlocked(ctx))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            await ctx.Response.WriteAsJsonAsync(new
            {
                error = "FORBIDDEN_BY_RBAC",
                message = "Tài khoản ở chế độ Chỉ xem (Read-only), không được phép thay đổi dữ liệu."
            });
            return;
        }
        await next();
    });

    private static bool IsBlocked(HttpContext ctx)
    {
        var method = ctx.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method)) return false;
        if (ctx.User.Identity?.IsAuthenticated != true) return false;

        var path = (ctx.Request.Path.Value ?? "").TrimEnd('/');
        if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)) return false;
        if (HttpMethods.IsPost(method) && Allowed.Contains(path)) return false;

        var eff = VinaScreenRbacEndpoints.EvaluateEffectivePermissions(ctx.User);
        return eff.StrictMode && !eff.IsAdmin && !eff.AllowAll
            && eff.Actions.Count == 1 && eff.Actions[0].Equals("view", StringComparison.OrdinalIgnoreCase);
    }
}
