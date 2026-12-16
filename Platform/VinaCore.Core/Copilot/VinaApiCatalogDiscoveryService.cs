using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using VinaCore.Core.Security;

namespace VinaCore.Core.Copilot;

public sealed record DiscoveredApiParam(
    string Name,
    string Source,
    string Type,
    bool Required,
    string? Description = null);

public sealed record DiscoveredApiEndpoint(
    string Id,
    string HttpMethod,
    string RouteTemplate,
    string GroupName,
    string Summary,
    bool AllowAnonymous,
    bool RequiresAuth,
    IReadOnlyList<string> AllowedRoles,
    IReadOnlyList<string> Policies,
    IReadOnlyList<DiscoveredApiParam> Parameters,
    IReadOnlyList<string> SearchTokens);

/// <summary>
/// Auto-discovers every MVC Controller and Minimal API endpoint in the running ASP.NET Core host,
/// extracts parameter schemas, semantic Vietnamese/English descriptions, and RBAC metadata
/// ([Authorize], Roles, Policies, [AllowAnonymous]), and filters strictly per-actor account.
/// </summary>
public sealed partial class VinaApiCatalogDiscoveryService
{
    private readonly IEnumerable<EndpointDataSource> _endpointSources;
    private readonly object _cacheLock = new();
    private IReadOnlyList<DiscoveredApiEndpoint>? _cached;
    private int _cachedRawCount = -1;

    private static readonly HashSet<string> SupportedMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "GET", "POST", "PUT", "PATCH", "DELETE"
    };

    private static readonly string[] BlockedRoutePrefixes =
    [
        "/api/v1/copilot",
        "/api/copilot",
        "/api/auth/logout",
        "/api/auth/callback",
        "/api/auth/login",
        "/api/v1/auth/logout",
        "/api/v1/auth/callback",
        "/api/v1/auth/login",
        "/api/v1/auth/token",
        "/api/v1/auth/refresh",
        "/api/v1/auth/register",
        "/api/v1/consent/revoke",
        "/api/health",
        "/api/ping",
        "/api/ready"
    ];

    private static readonly string[] SensitiveKeywords =
    [
        "password", "secret", "private-key", "privatekey", "signing-key", "jwks-private", "reset-db", "drop-db"
    ];

    private static readonly string[] PrivilegedGuestBlockedSegments =
    [
        "admin", "users", "user", "roles", "role", "permissions", "tenants", "tenant",
        "audit", "logs", "security", "sessions", "tokens", "pat", "secrets", "config",
        "settings", "payroll", "salary", "luong", "org-chart", "organizations", "clients",
        "licenses", "consent", "webhooks", "smtp", "email", "backup", "export-all"
    ];

    private static readonly Dictionary<string, string> SegmentVietnameseMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["users"] = "người dùng / tài khoản",
        ["user"] = "người dùng / tài khoản",
        ["roles"] = "vai trò phân quyền",
        ["permissions"] = "quyền hạn hệ thống",
        ["tenants"] = "đơn vị / tenant",
        ["organizations"] = "tổ chức / công ty",
        ["org"] = "sơ đồ tổ chức",
        ["org-chart"] = "sơ đồ tổ chức & lịch sử",
        ["customers"] = "khách hàng",
        ["customer"] = "khách hàng",
        ["tickets"] = "phiếu hỗ trợ / eTicket",
        ["etickets"] = "phiếu hỗ trợ / eTicket",
        ["orders"] = "đơn hàng",
        ["order"] = "đơn hàng",
        ["invoices"] = "hóa đơn điện tử",
        ["invoice"] = "hóa đơn điện tử",
        ["contracts"] = "hợp đồng điện tử",
        ["contract"] = "hợp đồng điện tử",
        ["products"] = "sản phẩm / vật phẩm",
        ["items"] = "vật phẩm / SKU",
        ["skus"] = "mã hàng hóa SKU",
        ["inventory"] = "tồn kho",
        ["stock"] = "tồn kho",
        ["warehouse"] = "kho hàng",
        ["warehouses"] = "kho hàng",
        ["vehicles"] = "xe ô tô / phương tiện",
        ["dealers"] = "đại lý",
        ["parts"] = "phụ tùng",
        ["suppliers"] = "nhà cung cấp",
        ["service"] = "dịch vụ sửa chữa",
        ["workshop"] = "xưởng dịch vụ",
        ["bookings"] = "lịch hẹn",
        ["appointments"] = "lịch hẹn",
        ["payments"] = "thanh toán",
        ["reconcile"] = "đối soát công nợ",
        ["accounting"] = "kế toán tổng hợp",
        ["vouchers"] = "chứng từ kế toán",
        ["ledger"] = "sổ cái kế toán",
        ["payroll"] = "bảng lương nhân sự",
        ["employees"] = "nhân sự",
        ["hr"] = "nhân sự",
        ["certs"] = "chứng thư số / HSM",
        ["certificates"] = "chứng thư số / HSM",
        ["signatures"] = "chữ ký số",
        ["sign"] = "ký số tài liệu",
        ["stamps"] = "tem chống giả",
        ["trace"] = "truy xuất nguồn gốc",
        ["batches"] = "lô hàng sản xuất",
        ["promotions"] = "khuyến mãi",
        ["campaigns"] = "chiến dịch",
        ["loyalty"] = "khách hàng thân thiết / điểm thưởng",
        ["notifications"] = "thông báo hệ thống",
        ["audit"] = "nhật ký kiểm toán",
        ["sessions"] = "phiên đăng nhập SSO",
        ["licenses"] = "bản quyền SaaS",
        ["portal"] = "cổng ứng dụng",
        ["reports"] = "báo cáo thống kê",
        ["dashboard"] = "tổng quan KPI",
        ["summary"] = "tổng hợp số liệu",
        ["sourcing"] = "nguồn hàng & dropship",
        ["video"] = "studio tạo video AI",
        ["macro"] = "dữ liệu kinh tế vĩ mô",
        ["flows"] = "dòng chảy kinh tế / dự báo",
        ["policies"] = "chính sách bảo hiểm",
        ["claims"] = "bồi thường bảo hiểm",
        ["forms"] = "biểu mẫu động",
        ["submissions"] = "dữ liệu biểu mẫu đã gửi",
        ["pricing"] = "bảng giá & chiết khấu",
        ["vina-media"] = "thư viện media (ảnh, PDF, video)",
        ["media"] = "thư viện media (ảnh, PDF, video)",
        ["files"] = "tệp tin & tài liệu",
        ["documents"] = "tài liệu & hồ sơ",
        ["leads"] = "khách hàng tiềm năng",
        ["clients"] = "khách hàng / ứng dụng",
        ["tvan"] = "hóa đơn điện tử TVAN",
        ["eqr"] = "hóa đơn điện tử / QR",
        ["promos"] = "chương trình khuyến mãi",
        ["cases"] = "hồ sơ hỗ trợ CSKH"
    };

    public VinaApiCatalogDiscoveryService(IEnumerable<EndpointDataSource> endpointSources)
    {
        _endpointSources = endpointSources;
    }

    public IReadOnlyList<DiscoveredApiEndpoint> GetAllDiscoveredApis()
    {
        var allRaw = _endpointSources.SelectMany(s => s.Endpoints).ToList();
        lock (_cacheLock)
        {
            if (_cached is not null && _cachedRawCount == allRaw.Count)
            {
                return _cached;
            }

            var discovered = new List<DiscoveredApiEndpoint>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var endpoint in allRaw)
            {
                if (endpoint is not RouteEndpoint routeEndpoint) continue;
                var rawTemplate = NormalizeTemplate(routeEndpoint.RoutePattern.RawText);
                if (string.IsNullOrEmpty(rawTemplate)) continue;
                if (!rawTemplate.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)) continue;
                if (IsBlockedRoute(rawTemplate)) continue;

                var httpMeta = routeEndpoint.Metadata.GetMetadata<HttpMethodMetadata>();
                var methods = httpMeta?.HttpMethods?.Where(m => SupportedMethods.Contains(m)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (methods is null || methods.Count == 0) continue;

                var allowAnonymous = routeEndpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null;
                var authorizeData = routeEndpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
                var requiresAuth = !allowAnonymous && authorizeData.Count > 0;

                var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var policies = new List<string>();
                foreach (var auth in authorizeData)
                {
                    if (!string.IsNullOrWhiteSpace(auth.Roles))
                    {
                        foreach (var r in auth.Roles.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            roles.Add(r);
                        }
                    }
                    if (!string.IsNullOrWhiteSpace(auth.Policy))
                    {
                        policies.Add(auth.Policy.Trim());
                        if (auth.Roles is null && auth.Policy.Contains("Admin", StringComparison.OrdinalIgnoreCase))
                        {
                            roles.Add("Admin");
                            roles.Add("SuperAdmin");
                            roles.Add("GlobalAdmin");
                        }
                    }
                }

                var parameters = ExtractParameters(routeEndpoint);
                var groupName = ExtractGroupName(routeEndpoint, rawTemplate);

                foreach (var method in methods)
                {
                    var key = $"{method.ToUpperInvariant()} {rawTemplate}";
                    if (!seen.Add(key)) continue;

                    var summary = BuildSummary(routeEndpoint, method.ToUpperInvariant(), rawTemplate, groupName);
                    var tokens = BuildSearchTokens(method, rawTemplate, groupName, summary, parameters);

                    discovered.Add(new DiscoveredApiEndpoint(
                        Id: key,
                        HttpMethod: method.ToUpperInvariant(),
                        RouteTemplate: rawTemplate,
                        GroupName: groupName,
                        Summary: summary,
                        AllowAnonymous: allowAnonymous,
                        RequiresAuth: requiresAuth,
                        AllowedRoles: roles.OrderBy(r => r, StringComparer.OrdinalIgnoreCase).ToList(),
                        Policies: policies.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                        Parameters: parameters,
                        SearchTokens: tokens));
                }
            }

            _cached = discovered
                .OrderBy(e => e.GroupName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(e => e.RouteTemplate, StringComparer.OrdinalIgnoreCase)
                .ThenBy(e => e.HttpMethod, StringComparer.OrdinalIgnoreCase)
                .ToList();
            _cachedRawCount = allRaw.Count;
            return _cached;
        }
    }

    public IReadOnlyList<DiscoveredApiEndpoint> GetAuthorizedApis(CopilotActorContext actor)
    {
        var all = GetAllDiscoveredApis();
        return all.Where(ep => IsAuthorized(ep, actor)).ToList();
    }

    /// <summary>
    /// Unified strict RBAC gate checking BOTH endpoint metadata ([Authorize], Roles, Policies, /admin/ guard)
    /// AND VinaScreenRbac (AppCode isolation + role/user ScreenRbacPolicy strict categories &amp; denied paths).
    /// </summary>
    public bool IsAuthorized(DiscoveredApiEndpoint endpoint, CopilotActorContext actor) =>
        CheckAuthorization(endpoint, actor).Allowed;

    public (bool Allowed, string? Reason) CheckAuthorization(DiscoveredApiEndpoint endpoint, CopilotActorContext actor)
    {
        var isGuest = IsGuestActor(actor);

        // Guests can never invoke mutating APIs or sensitive/admin routes via Copilot
        if (isGuest)
        {
            if (endpoint.RequiresAuth)
                return (false, "Endpoint yêu cầu đăng nhập tài khoản hợp lệ.");
            if (!endpoint.HttpMethod.Equals("GET", StringComparison.OrdinalIgnoreCase))
                return (false, "Khách chưa đăng nhập không được phép gọi API ghi dữ liệu.");
            if (!endpoint.AllowAnonymous && LooksPrivilegedRoute(endpoint.RouteTemplate))
                return (false, "Endpoint thuộc phạm vi quản trị/nội bộ, không mở cho khách.");
            return (true, null);
        }

        // 1. Check explicit [Authorize(Roles=...)] / policy-derived roles
        if (endpoint.AllowedRoles.Count > 0)
        {
            var actorRoles = new HashSet<string>(
                actor.Roles.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim()),
                StringComparer.OrdinalIgnoreCase);

            if (!endpoint.AllowedRoles.Any(r => actorRoles.Contains(r)))
            {
                return (false, $"Yêu cầu vai trò: {string.Join(", ", endpoint.AllowedRoles)}.");
            }
        }

        // 2. Heuristic fallback for legacy /admin/ routes without explicit Roles attribute
        if (endpoint.RouteTemplate.Contains("/admin/", StringComparison.OrdinalIgnoreCase) ||
            endpoint.RouteTemplate.EndsWith("/admin", StringComparison.OrdinalIgnoreCase))
        {
            var isAdminRole = actor.Roles.Any(r =>
                r.Equals("Admin", StringComparison.OrdinalIgnoreCase) ||
                r.Equals("SuperAdmin", StringComparison.OrdinalIgnoreCase) ||
                r.Equals("GlobalAdmin", StringComparison.OrdinalIgnoreCase));
            if (!isAdminRole)
            {
                return (false, "Endpoint quản trị chỉ dành cho Admin / SuperAdmin.");
            }
        }

        // 3. Enforce VinaScreenRbac (AppCode + StrictMode role/user matrix)
        var principal = BuildPrincipalForActor(actor);
        var (appOk, appReason) = VinaScreenRbacEndpoints.CheckAppAccess(principal);
        if (!appOk)
        {
            return (false, appReason ?? "Tài khoản không có quyền truy cập ứng dụng hiện tại.");
        }

        var path = endpoint.RouteTemplate.ToLowerInvariant();
        if (!IsExemptInfraRoute(path))
        {
            var policy = VinaScreenRbacEndpoints.GetPolicy();
            if (policy.StrictMode)
            {
                var eff = VinaScreenRbacEndpoints.EvaluateEffectivePermissions(principal, policy);
                if (!eff.IsAdmin && !eff.AllowAll)
                {
                    var screenAlias = StripApiPrefix(path);
                    foreach (var dp in eff.DeniedPaths)
                    {
                        if (dp.Length > 1 &&
                            (path.StartsWith(dp, StringComparison.OrdinalIgnoreCase) ||
                             screenAlias.StartsWith(dp, StringComparison.OrdinalIgnoreCase)))
                        {
                            return (false, $"Đường dẫn {dp} đã bị thu hồi quyền truy cập cho vai trò của bạn.");
                        }
                    }

                    var isReportApi = path.StartsWith("/api/reports", StringComparison.Ordinal) ||
                                      path.StartsWith("/api/v1/reports", StringComparison.Ordinal) ||
                                      path.StartsWith("/api/eqr/reports", StringComparison.Ordinal) ||
                                      path.StartsWith("/api/v1/bi", StringComparison.Ordinal) ||
                                      path.StartsWith("/api/bi/", StringComparison.Ordinal);
                    if (isReportApi && eff.DeniedCategories.Contains("reports", StringComparer.OrdinalIgnoreCase))
                    {
                        var granted = eff.AllowedGroups.Any(g => g.Contains("report", StringComparison.OrdinalIgnoreCase) || g.Contains("bao", StringComparison.OrdinalIgnoreCase))
                            || eff.AllowedPaths.Any(p => p.Contains("report", StringComparison.OrdinalIgnoreCase));
                        if (!granted)
                        {
                            return (false, "Vai trò hiện tại không có quyền truy cập nhóm Báo cáo quản trị.");
                        }
                    }

                    var isAdminApi = path.StartsWith("/api/v1/audit", StringComparison.Ordinal) ||
                                     path.StartsWith("/api/audit", StringComparison.Ordinal) ||
                                     path.StartsWith("/api/v1/security", StringComparison.Ordinal) ||
                                     path.StartsWith("/api/v1/admin", StringComparison.Ordinal) ||
                                     path.StartsWith("/api/v1/rbac/screen-matrix", StringComparison.Ordinal);
                    if (isAdminApi && eff.DeniedCategories.Contains("admin_system", StringComparer.OrdinalIgnoreCase))
                    {
                        var granted = eff.AllowedGroups.Any(g => g.Contains("admin", StringComparison.OrdinalIgnoreCase) || g.Contains("system", StringComparison.OrdinalIgnoreCase))
                            || eff.AllowedPaths.Any(p => p.Contains("admin", StringComparison.OrdinalIgnoreCase) || p.Contains("audit", StringComparison.OrdinalIgnoreCase));
                        if (!granted)
                        {
                            return (false, "Vai trò hiện tại không có quyền truy cập nhóm Quản trị & An ninh hệ thống.");
                        }
                    }

                    if (endpoint.HttpMethod.Equals("DELETE", StringComparison.OrdinalIgnoreCase) &&
                        eff.Actions.Count == 1 &&
                        eff.Actions[0].Equals("view", StringComparison.OrdinalIgnoreCase))
                    {
                        return (false, "Tài khoản ở chế độ Chỉ xem (Read-only), không được phép xóa dữ liệu.");
                    }
                }
            }
        }

        return (true, null);
    }

    public bool IsActorAuthorizedForEndpoint(CopilotActorContext actor, DiscoveredApiEndpoint endpoint) =>
        IsAuthorized(endpoint, actor);

    private static ClaimsPrincipal BuildPrincipalForActor(CopilotActorContext actor)
    {
        if (!string.IsNullOrWhiteSpace(actor.AuthorizationHeader) &&
            actor.AuthorizationHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var jwt = actor.AuthorizationHeader["Bearer ".Length..].Trim();
            var parsed = VinaScreenRbacEndpoints.TryBuildPrincipalFromJwt(jwt);
            if (parsed is not null) return parsed;
        }

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, actor.UserId),
            new("sub", actor.UserId)
        };
        if (!string.IsNullOrWhiteSpace(actor.Email))
        {
            claims.Add(new Claim(ClaimTypes.Email, actor.Email));
            claims.Add(new Claim("email", actor.Email));
            claims.Add(new Claim(ClaimTypes.Name, actor.Email));
        }
        else if (!string.IsNullOrWhiteSpace(actor.FullName))
        {
            claims.Add(new Claim(ClaimTypes.Name, actor.FullName));
        }

        foreach (var role in actor.Roles.Where(r => !string.IsNullOrWhiteSpace(r)))
        {
            claims.Add(new Claim(ClaimTypes.Role, role.Trim()));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "CopilotActor"));
    }

    private static bool IsExemptInfraRoute(string lowerPath) =>
        lowerPath.StartsWith("/api/auth/", StringComparison.Ordinal) ||
        lowerPath.StartsWith("/api/v1/rbac/my-permissions", StringComparison.Ordinal) ||
        lowerPath.StartsWith("/api/v1/rbac/check", StringComparison.Ordinal) ||
        lowerPath.StartsWith("/api/v1/i18n", StringComparison.Ordinal) ||
        lowerPath.StartsWith("/api/v1/system/config", StringComparison.Ordinal) ||
        lowerPath.StartsWith("/api/v1/system/notifications", StringComparison.Ordinal) ||
        lowerPath.StartsWith("/api/v1/health", StringComparison.Ordinal) ||
        lowerPath.StartsWith("/api/v1/consent", StringComparison.Ordinal) ||
        lowerPath.StartsWith("/api/whoami", StringComparison.Ordinal) ||
        lowerPath.StartsWith("/api/info", StringComparison.Ordinal);

    private static string StripApiPrefix(string lowerPath)
    {
        if (lowerPath.StartsWith("/api/v1/", StringComparison.Ordinal)) return lowerPath[7..];
        if (lowerPath.StartsWith("/api/v2/", StringComparison.Ordinal)) return lowerPath[7..];
        if (lowerPath.StartsWith("/api/", StringComparison.Ordinal)) return lowerPath[4..];
        return lowerPath;
    }

    /// <summary>
    /// Matches a concrete request path (e.g. "/api/v1/orders/ORD-123") and HTTP method against the discovered catalog.
    /// </summary>
    public DiscoveredApiEndpoint? MatchEndpoint(string httpMethod, string concretePath)
    {
        var cleanPath = StripQuery(concretePath);
        if (string.IsNullOrWhiteSpace(cleanPath)) return null;

        var candidates = GetAllDiscoveredApis()
            .Where(e => e.HttpMethod.Equals(httpMethod, StringComparison.OrdinalIgnoreCase))
            .ToList();

        // 1. Exact literal match first
        var exact = candidates.FirstOrDefault(e =>
            e.RouteTemplate.Equals(cleanPath, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;

        // 2. Parameterized route template match (e.g. /api/v1/users/{id})
        var reqSegs = cleanPath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        DiscoveredApiEndpoint? best = null;
        var bestLiteralCount = -1;

        foreach (var ep in candidates)
        {
            var tplSegs = ep.RouteTemplate.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (tplSegs.Length != reqSegs.Length) continue;

            var matched = true;
            var literalCount = 0;
            for (var i = 0; i < tplSegs.Length; i++)
            {
                var tpl = tplSegs[i];
                if (tpl.StartsWith('{') && tpl.EndsWith('}'))
                {
                    continue;
                }
                if (!tpl.Equals(reqSegs[i], StringComparison.OrdinalIgnoreCase))
                {
                    matched = false;
                    break;
                }
                literalCount++;
            }

            if (matched && literalCount > bestLiteralCount)
            {
                bestLiteralCount = literalCount;
                best = ep;
            }
        }

        return best;
    }

    private static readonly HashSet<string> SearchStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "cho", "toi", "co", "bao", "nhieu", "quet", "xem", "lay", "kiem", "tra", "tim",
        "liet", "ke", "tat", "ca", "hien", "thi", "cua", "trong", "nay", "la", "gi",
        "cac", "nhung", "mot", "duoc", "khong", "hay", "giup", "voi", "dang", "ve",
        "tu", "den", "theo", "va", "hoac", "nhu", "nao", "may", "so", "luong", "tong",
        "active", "hoat", "dong", "he", "thong", "du", "lieu", "danh", "sach", "thong",
        "how", "many", "list", "get", "show", "all", "the", "for", "me", "are", "is", "of", "in", "by"
    };

    private static readonly Dictionary<string, string[]> QuerySynonymExpansions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["user"] = ["users", "account", "accounts"],
        ["users"] = ["user", "account", "accounts"],
        ["nguoi"] = ["users", "user"],
        ["taikhoan"] = ["users", "user", "accounts"],
        ["order"] = ["orders"],
        ["orders"] = ["order"],
        ["don"] = ["orders", "order"],
        ["invoice"] = ["invoices"],
        ["invoices"] = ["invoice"],
        ["session"] = ["sessions"],
        ["sessions"] = ["session"],
        ["phien"] = ["sessions", "session"],
        ["license"] = ["licenses"],
        ["licenses"] = ["license"],
        ["client"] = ["clients"],
        ["clients"] = ["client"],
        ["tenant"] = ["tenants"],
        ["tenants"] = ["tenant"],
        ["product"] = ["products"],
        ["products"] = ["product"],
        ["stamp"] = ["stamps"],
        ["stamps"] = ["stamp"],
        ["tem"] = ["stamps", "stamp"],
        ["ticket"] = ["tickets", "etickets"],
        ["tickets"] = ["ticket", "etickets"],
        ["employee"] = ["employees"],
        ["employees"] = ["employee"],
        ["customer"] = ["customers"],
        ["customers"] = ["customer"],
        ["notification"] = ["notifications"],
        ["notifications"] = ["notification"],
        ["thongbao"] = ["notifications", "notification"],
        ["audit"] = ["audit", "logs"],
        ["role"] = ["roles"],
        ["roles"] = ["role"],
        ["app"] = ["apps", "portal"],
        ["apps"] = ["app", "portal"]
    };

    private static string Singularize(string token) =>
        token.Length > 3 && token.EndsWith('s') && !token.EndsWith("ss", StringComparison.Ordinal)
            ? token[..^1]
            : token;

    /// <summary>
    /// Finds the most relevant authorized GET endpoints for a Vietnamese/English natural language prompt.
    /// </summary>
    public IReadOnlyList<DiscoveredApiEndpoint> SearchAuthorizedApis(
        CopilotActorContext actor,
        string? keyword,
        string? httpMethod = null,
        int maxResults = 30)
    {
        var authorized = GetAuthorizedApis(actor);
        IEnumerable<DiscoveredApiEndpoint> filtered = authorized;

        if (!string.IsNullOrWhiteSpace(httpMethod))
        {
            filtered = filtered.Where(e => e.HttpMethod.Equals(httpMethod.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        if (string.IsNullOrWhiteSpace(keyword))
        {
            return filtered.Take(maxResults).ToList();
        }

        var normQuery = VinaVietnameseIntentRouter.Normalize(keyword);
        var rawWords = normQuery.Split([' ', '/', '-', '_', '.', ',', '?', '!'], StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length >= 2)
            .ToArray();

        // Preserve meaningful Vietnamese bigrams before stripping single stop words
        var expandedTerms = new HashSet<string>(StringComparer.Ordinal);
        if (normQuery.Contains("tai khoan", StringComparison.Ordinal) || normQuery.Contains("nguoi dung", StringComparison.Ordinal))
        {
            expandedTerms.Add("users");
            expandedTerms.Add("user");
        }
        if (normQuery.Contains("thong bao", StringComparison.Ordinal))
        {
            expandedTerms.Add("notifications");
            expandedTerms.Add("notification");
        }
        if (normQuery.Contains("hoa don", StringComparison.Ordinal))
        {
            expandedTerms.Add("invoices");
            expandedTerms.Add("invoice");
        }
        if (normQuery.Contains("don hang", StringComparison.Ordinal))
        {
            expandedTerms.Add("orders");
            expandedTerms.Add("order");
        }
        if (normQuery.Contains("phien dang nhap", StringComparison.Ordinal))
        {
            expandedTerms.Add("sessions");
            expandedTerms.Add("session");
        }
        if (normQuery.Contains("ban quyen", StringComparison.Ordinal))
        {
            expandedTerms.Add("licenses");
            expandedTerms.Add("license");
        }
        if (normQuery.Contains("to chuc", StringComparison.Ordinal))
        {
            expandedTerms.Add("tenants");
            expandedTerms.Add("org");
        }
        if (normQuery.Contains("nhat ky", StringComparison.Ordinal))
        {
            expandedTerms.Add("audit");
            expandedTerms.Add("logs");
        }
        if (normQuery.Contains("san pham", StringComparison.Ordinal))
        {
            expandedTerms.Add("products");
            expandedTerms.Add("product");
        }
        if (normQuery.Contains("khach hang", StringComparison.Ordinal))
        {
            expandedTerms.Add("customers");
            expandedTerms.Add("customer");
        }
        if (normQuery.Contains("nhan su", StringComparison.Ordinal) || normQuery.Contains("nhan vien", StringComparison.Ordinal))
        {
            expandedTerms.Add("employees");
            expandedTerms.Add("employee");
        }

        var queryWords = rawWords
            .Where(w => !SearchStopWords.Contains(w))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        foreach (var w in queryWords)
        {
            expandedTerms.Add(w);
            var sing = Singularize(w);
            if (sing != w) expandedTerms.Add(sing);
            if (QuerySynonymExpansions.TryGetValue(w, out var syns))
            {
                foreach (var s in syns) expandedTerms.Add(s);
            }
        }

        if (expandedTerms.Count == 0)
        {
            return filtered.Take(maxResults).ToList();
        }

        var scored = new List<(DiscoveredApiEndpoint Endpoint, int Score)>();
        foreach (var ep in filtered)
        {
            var score = 0;
            var normRoute = VinaVietnameseIntentRouter.Normalize(ep.RouteTemplate);
            var routeSegs = normRoute.Split(['/', '-', '_'], StringSplitOptions.RemoveEmptyEntries)
                .Where(s => s is not ("api" or "v1" or "v2") && !s.StartsWith('{'))
                .ToArray();
            var routeSegStems = routeSegs.Select(Singularize).ToHashSet(StringComparer.Ordinal);
            var summaryTokens = VinaVietnameseIntentRouter.Normalize(ep.Summary)
                .Split([' ', '.', ',', ':', ';', '[', ']', '(', ')', '{', '}', '·', '/', '-', '_'], StringSplitOptions.RemoveEmptyEntries)
                .ToHashSet(StringComparer.Ordinal);
            var paramTokens = ep.Parameters
                .Select(p => VinaVietnameseIntentRouter.Normalize(p.Name))
                .ToHashSet(StringComparer.Ordinal);

            if (normRoute.Contains(normQuery, StringComparison.Ordinal))
            {
                score += 18;
            }

            foreach (var term in expandedTerms)
            {
                var termStem = Singularize(term);
                if (routeSegs.Contains(term, StringComparer.Ordinal))
                {
                    score += 15;
                }
                else if (routeSegStems.Contains(termStem))
                {
                    score += 12;
                }
                else if (summaryTokens.Contains(term) || summaryTokens.Contains(termStem))
                {
                    score += 5;
                }
                else if (paramTokens.Contains(term))
                {
                    // Generic query params (e.g. active, status, page) must never outweigh resource route matches
                    score += 1;
                }
            }

            if (score >= 5)
            {
                scored.Add((ep, score));
            }
        }

        return scored
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Endpoint.RouteTemplate.Contains('{') ? 1 : 0)
            .ThenBy(x => x.Endpoint.RouteTemplate.Length)
            .Take(maxResults)
            .Select(x => x.Endpoint)
            .ToList();
    }

    /// <summary>
    /// Builds a compact, token-efficient API catalog summary strictly scoped to the current actor's RBAC permissions
    /// for injection into the LLM system prompt so the AI understands every API before calling it.
    /// </summary>
    public string BuildCompactPromptCatalog(CopilotActorContext actor, int maxRoutes = 55)
    {
        var authorized = GetAuthorizedApis(actor);
        if (authorized.Count == 0)
        {
            return "Tài khoản hiện tại không có API nội bộ nào khả dụng.";
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Danh mục API được phép truy cập theo phân quyền tài khoản hiện tại ({authorized.Count} endpoint, tự động gắn token phiên đăng nhập của người dùng):");
        foreach (var ep in authorized.Take(maxRoutes))
        {
            var paramList = ep.Parameters.Count > 0
                ? $" | Params: {string.Join(", ", ep.Parameters.Take(6).Select(p => $"{p.Name}({p.Source}:{p.Type})"))}"
                : string.Empty;
            var roleTag = ep.AllowedRoles.Count > 0 ? $" [Roles:{string.Join(",", ep.AllowedRoles)}]" : string.Empty;
            sb.AppendLine($"- {ep.HttpMethod} {ep.RouteTemplate}{roleTag}: {ep.Summary}{paramList}");
        }

        if (authorized.Count > maxRoutes)
        {
            sb.AppendLine($"(... còn {authorized.Count - maxRoutes} API khác — hãy gọi tool `list_available_apis` với từ khóa để tra cứu thêm).");
        }
        return sb.ToString();
    }

    public static bool IsGuestActor(CopilotActorContext actor) =>
        string.IsNullOrWhiteSpace(actor.UserId)
        || actor.UserId.Equals("guest", StringComparison.OrdinalIgnoreCase)
        || (actor.Roles.Count > 0 && actor.Roles.All(r => r.Equals("Guest", StringComparison.OrdinalIgnoreCase)));

    public static bool IsBlockedRoute(string path)
    {
        var clean = StripQuery(path).TrimEnd('/');
        if (string.IsNullOrEmpty(clean)) return true;

        foreach (var prefix in BlockedRoutePrefixes)
        {
            if (clean.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                clean.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        foreach (var kw in SensitiveKeywords)
        {
            if (clean.Contains(kw, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool LooksPrivilegedRoute(string routeTemplate)
    {
        var segs = routeTemplate.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var seg in segs)
        {
            if (PrivilegedGuestBlockedSegments.Any(b => b.Equals(seg, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }
        return false;
    }

    private static string NormalizeTemplate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var clean = raw.Trim();
        if (!clean.StartsWith('/')) clean = "/" + clean;
        // Strip route constraints like {id:guid} -> {id} for readable/clean matching
        clean = RouteConstraintRegex().Replace(clean, "{$1}");
        return clean;
    }

    private static string StripQuery(string path)
    {
        var qIdx = path.IndexOf('?');
        return (qIdx >= 0 ? path[..qIdx] : path).Trim();
    }

    private static string ExtractGroupName(RouteEndpoint endpoint, string routeTemplate)
    {
        var tags = endpoint.Metadata.GetMetadata<ITagsMetadata>();
        if (tags?.Tags is { Count: > 0 } && !string.IsNullOrWhiteSpace(tags.Tags[0]))
        {
            return tags.Tags[0].Trim();
        }

        var cad = endpoint.Metadata.GetMetadata<ControllerActionDescriptor>();
        if (cad is not null && !string.IsNullOrWhiteSpace(cad.ControllerName))
        {
            return cad.ControllerName;
        }

        var segs = routeTemplate.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var seg in segs)
        {
            if (seg.Equals("api", StringComparison.OrdinalIgnoreCase)) continue;
            if (seg.Length == 2 && (seg[0] == 'v' || seg[0] == 'V') && char.IsDigit(seg[1])) continue;
            if (seg.StartsWith('{')) continue;
            return char.ToUpperInvariant(seg[0]) + seg[1..];
        }
        return "API";
    }

    private static string BuildSummary(RouteEndpoint endpoint, string method, string routeTemplate, string groupName)
    {
        var explicitSummary = endpoint.Metadata.GetMetadata<IEndpointSummaryMetadata>()?.Summary
            ?? endpoint.Metadata.GetMetadata<IEndpointDescriptionMetadata>()?.Description;
        if (!string.IsNullOrWhiteSpace(explicitSummary))
        {
            return explicitSummary.Trim();
        }

        var verbVi = method switch
        {
            "GET" => routeTemplate.Contains('{') ? "Xem chi tiết" : "Tra cứu danh sách / thống kê",
            "POST" => "Tạo mới / thực thi",
            "PUT" => "Cập nhật toàn bộ",
            "PATCH" => "Cập nhật một phần",
            "DELETE" => "Xóa",
            _ => method
        };

        var segs = routeTemplate.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(s => !s.Equals("api", StringComparison.OrdinalIgnoreCase)
                && !(s.Length == 2 && (s[0] == 'v' || s[0] == 'V') && char.IsDigit(s[1]))
                && !s.StartsWith('{'))
            .ToList();

        var viParts = new List<string>();
        foreach (var seg in segs)
        {
            if (SegmentVietnameseMap.TryGetValue(seg, out var vi))
            {
                viParts.Add(vi);
            }
            else
            {
                viParts.Add(seg.Replace('-', ' ').Replace('_', ' '));
            }
        }

        var cad = endpoint.Metadata.GetMetadata<ControllerActionDescriptor>();
        var actionHint = cad is not null && !string.IsNullOrWhiteSpace(cad.ActionName)
            ? $" [{cad.ControllerName}.{cad.ActionName}]"
            : string.Empty;

        var subject = viParts.Count > 0 ? string.Join(" · ", viParts.Distinct(StringComparer.OrdinalIgnoreCase)) : groupName;
        return $"{verbVi} {subject}{actionHint}";
    }

    private static IReadOnlyList<DiscoveredApiParam> ExtractParameters(RouteEndpoint endpoint)
    {
        var list = new List<DiscoveredApiParam>();
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rp in endpoint.RoutePattern.Parameters)
        {
            if (added.Add(rp.Name))
            {
                list.Add(new DiscoveredApiParam(rp.Name, "route", "string", !rp.IsOptional));
            }
        }

        MethodInfo? methodInfo = endpoint.Metadata.GetMetadata<ControllerActionDescriptor>()?.MethodInfo
            ?? endpoint.Metadata.GetMetadata<MethodInfo>();

        if (methodInfo is null) return list;

        foreach (var p in methodInfo.GetParameters())
        {
            if (p.Name is null) continue;
            var pType = p.ParameterType;
            if (IsFrameworkInjectedType(pType)) continue;
            if (p.GetCustomAttribute<FromServicesAttribute>() is not null) continue;

            var isFromBody = p.GetCustomAttribute<FromBodyAttribute>() is not null
                || (!IsSimpleType(pType) && p.GetCustomAttribute<FromQueryAttribute>() is null && p.GetCustomAttribute<FromRouteAttribute>() is null);

            if (isFromBody && !IsSimpleType(pType))
            {
                var props = pType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(pr => pr.CanWrite && pr.GetIndexParameters().Length == 0)
                    .Take(10)
                    .ToList();

                if (props.Count > 0)
                {
                    foreach (var pr in props)
                    {
                        if (added.Add("body." + pr.Name))
                        {
                            list.Add(new DiscoveredApiParam(
                                pr.Name,
                                "body",
                                FriendlyTypeName(pr.PropertyType),
                                Required: false));
                        }
                    }
                }
                else if (added.Add(p.Name))
                {
                    list.Add(new DiscoveredApiParam(p.Name, "body", "object", !p.HasDefaultValue));
                }
            }
            else if (added.Add(p.Name))
            {
                var src = p.GetCustomAttribute<FromRouteAttribute>() is not null ? "route" : "query";
                list.Add(new DiscoveredApiParam(p.Name, src, FriendlyTypeName(pType), !p.HasDefaultValue && !IsNullableType(pType)));
            }
        }

        return list;
    }

    private static IReadOnlyList<string> BuildSearchTokens(
        string method,
        string routeTemplate,
        string groupName,
        string summary,
        IReadOnlyList<DiscoveredApiParam> parameters)
    {
        var raw = $"{method} {routeTemplate.Replace('/', ' ').Replace('-', ' ').Replace('_', ' ')} {groupName} {summary} {string.Join(' ', parameters.Select(p => p.Name))}";
        var norm = VinaVietnameseIntentRouter.Normalize(raw);
        return norm.Split([' ', '.', ',', ':', ';', '[', ']', '(', ')', '{', '}', '·', '/'], StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length >= 2)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private static bool IsFrameworkInjectedType(Type t)
    {
        if (t == typeof(HttpContext) || t == typeof(HttpRequest) || t == typeof(HttpResponse) ||
            t == typeof(CancellationToken) || t == typeof(IServiceProvider) || t == typeof(System.Security.Claims.ClaimsPrincipal))
        {
            return true;
        }
        var ns = t.Namespace ?? string.Empty;
        if (ns.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) ||
            ns.StartsWith("Microsoft.Extensions", StringComparison.Ordinal) ||
            ns.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) ||
            ns.StartsWith("VinaCore.Core", StringComparison.Ordinal))
        {
            return true;
        }
        return t.IsInterface;
    }

    private static bool IsSimpleType(Type t)
    {
        var u = Nullable.GetUnderlyingType(t) ?? t;
        return u.IsPrimitive || u.IsEnum || u == typeof(string) || u == typeof(decimal) ||
               u == typeof(DateTime) || u == typeof(DateTimeOffset) || u == typeof(Guid) || u == typeof(DateOnly);
    }

    private static bool IsNullableType(Type t) =>
        !t.IsValueType || Nullable.GetUnderlyingType(t) is not null;

    private static string FriendlyTypeName(Type t)
    {
        var u = Nullable.GetUnderlyingType(t) ?? t;
        if (u == typeof(string)) return "string";
        if (u == typeof(int) || u == typeof(long) || u == typeof(short)) return "int";
        if (u == typeof(decimal) || u == typeof(double) || u == typeof(float)) return "number";
        if (u == typeof(bool)) return "bool";
        if (u == typeof(Guid)) return "guid";
        if (u == typeof(DateTime) || u == typeof(DateTimeOffset) || u == typeof(DateOnly)) return "date";
        return u.Name;
    }

    [GeneratedRegex(@"\{([^:}]+):[^}]+\}")]
    private static partial Regex RouteConstraintRegex();
}
