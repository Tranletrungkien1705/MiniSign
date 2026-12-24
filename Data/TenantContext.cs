using Microsoft.EntityFrameworkCore;

namespace MiniSign.Data;
public interface ITenantContext { Guid OrgId { get; set; } }
public sealed class TenantContext : ITenantContext
{
    public static readonly Guid DefaultOrgId = new("dddddddd-0000-4000-8000-000000000001");
    // Khóa mẫu từng ghi trong mã nguồn công khai: chỉ dùng được trên máy dev.
    private static readonly string[] SampleApiKeys = ["demo-sign", "demo-sign-south"];
    public static bool IsSampleKey(string? key) => SampleApiKeys.Contains(key?.Trim(), StringComparer.OrdinalIgnoreCase);
    public static string NewApiKey() => "sign_" + Guid.NewGuid().ToString("N");
    public const string CookieName = "org_key";
    public Guid OrgId { get; set; } = DefaultOrgId;

    /// <summary>Tổ chức của khóa API trong header X-Api-Key hoặc cookie org_key; khóa mẫu bị bỏ qua ngoài Development kể cả khi còn trong DB.</summary>
    public static async Task<Models.Org?> FindOrgByKeyAsync(HttpRequest request, AppDbContext db, bool isDevelopment)
    {
        var key = request.Headers["X-Api-Key"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(key)) request.Cookies.TryGetValue(CookieName, out key);
        if (string.IsNullOrWhiteSpace(key) || (!isDevelopment && IsSampleKey(key))) return null;
        return await db.Orgs.FirstOrDefaultAsync(o => o.ApiKey == key && o.IsActive);
    }
}
