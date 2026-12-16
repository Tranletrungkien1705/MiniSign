using System.Text.Json;
using System.Text.RegularExpressions;

namespace VinaCore.Core.Copilot;

public enum VinaIntentResolutionKind
{
    NoMatch = 0,
    ReadApi = 1,
    MutateApi = 2,
    RbacDenied = 3
}

public sealed record VinaDynamicIntentResolution(
    VinaIntentResolutionKind Kind,
    DiscoveredApiEndpoint? Endpoint = null,
    string? ConcretePath = null,
    string? QueryString = null,
    string? JsonBody = null,
    string? Reason = null,
    string? DenialMessage = null,
    int MatchScore = 0,
    IReadOnlyList<string>? MatchedConcepts = null);

/// <summary>
/// Dynamic RBAC-aware natural-language intent resolver for VinaCore Copilot.
/// Expands Vietnamese/English business vocabulary into route/entity concept buckets,
/// scores EVERY discovered endpoint in the running app, enforces strict RBAC (catalog + VinaScreenRbac)
/// before returning a ReadApi or MutateApi (Confirmation Card) plan, and generates dynamic role-scoped follow-up chips.
/// </summary>
public sealed partial class VinaDynamicIntentResolver
{
    private sealed record ConceptRule(
        string ConceptId,
        string[] Phrases,
        string[] SingleWords,
        string[] RouteSynonyms);

    private static readonly ConceptRule[] ConceptRules =
    [
        new("users",
            ["tai khoan", "nguoi dung", "thanh vien", "user active", "danh sach user", "quan tri user", "phien dang nhap"],
            ["user", "users", "account", "accounts", "member", "members", "taikhoan"],
            ["users", "user", "accounts", "account", "members", "member", "sessions", "session"]),

        new("customers",
            ["khach hang", "khach tiem nang", "khach le", "khach doanh nghiep", "co hoi ban hang"],
            ["customer", "customers", "lead", "leads", "client", "clients", "crm"],
            ["customers", "customer", "leads", "lead", "clients", "client"]),

        new("orders",
            ["don hang", "don ban", "don mua", "don dat hang", "dat hang"],
            ["order", "orders", "so", "po", "don"],
            ["orders", "order", "so", "po", "sales-orders", "purchase-orders"]),

        new("invoices",
            ["hoa don", "hoa don dien tu", "chua phat hanh", "phat hanh hoa don", "tra cuu hoa don"],
            ["invoice", "invoices", "tvan", "eqr", "einvoice", "einvoices", "hoadon"],
            ["invoices", "invoice", "tvan", "eqr", "einvoices", "einvoice"]),

        new("contracts",
            ["hop dong", "hop dong dien tu", "sap het han", "gia han hop dong"],
            ["contract", "contracts", "econtract", "econtracts", "hopdong"],
            ["contracts", "contract", "econtracts", "econtract"]),

        new("products",
            ["san pham", "hang hoa", "mat hang", "danh muc hang", "bang gia san pham"],
            ["product", "products", "item", "items", "sku", "skus", "catalog", "hang"],
            ["products", "product", "items", "item", "sku", "skus", "catalog", "public-catalog"]),

        new("inventory",
            ["ton kho", "kho hang", "nhap kho", "xuat kho", "kiem ke kho", "so luong ton"],
            ["inventory", "warehouse", "warehouses", "stock", "stocks", "kho", "ton"],
            ["inventory", "warehouse", "warehouses", "stock", "stocks"]),

        new("reports",
            ["bao cao", "thong ke", "tong quan", "doanh thu", "phan tich", "chi so kpi"],
            ["report", "reports", "summary", "dashboard", "kpi", "analytics", "bi"],
            ["reports", "report", "summary", "dashboard", "kpi", "analytics", "bi"]),

        new("hr",
            ["nhan su", "nhan vien", "bang luong", "tien luong", "cham cong", "nghi phep", "ho so nhan su"],
            ["employee", "employees", "hr", "payroll", "salary", "staff", "luong", "nhansu"],
            ["employees", "employee", "hr", "payroll", "salary", "staff"]),

        new("bookings",
            ["lich hen", "dat lich", "cuoc hen", "lich bao duong", "lich kham"],
            ["booking", "bookings", "appointment", "appointments", "schedule"],
            ["bookings", "booking", "appointments", "appointment", "schedule"]),

        new("tickets",
            ["phieu ho tro", "cham soc khach hang", "yeu cau ho tro", "khieu nai", "su co"],
            ["ticket", "tickets", "eticket", "etickets", "case", "cases", "cskh", "support"],
            ["tickets", "ticket", "etickets", "eticket", "cases", "case", "support"]),

        new("stamps",
            ["tem chong gia", "truy xuat nguon goc", "truy xuat", "lo hang", "ma qr", "tem qr"],
            ["stamp", "stamps", "batch", "batches", "trace", "qr", "tem", "lo"],
            ["stamps", "stamp", "batches", "batch", "trace", "qr"]),

        new("campaigns",
            ["chien dich", "khuyen mai", "uu dai", "ma giam gia", "chuong trinh khuyen mai"],
            ["campaign", "campaigns", "promo", "promos", "promotion", "promotions", "voucher", "vouchers"],
            ["campaigns", "campaign", "promos", "promo", "promotions", "promotion", "vouchers", "voucher"]),

        new("media",
            ["thu vien media", "thu vien tep", "xem media", "anh pdf", "pdf video", "hinh anh", "tai lieu pdf", "tap tin", "tep dinh kem", "clip video"],
            ["media", "anh", "pdf", "video", "tep", "file", "files", "document", "documents", "png", "jpg", "mp4", "webm", "image", "images", "vina-media"],
            ["vina-media", "media", "files", "file", "documents", "document", "assets"]),

        new("notifications",
            ["thong bao", "canh bao he thong"],
            ["notification", "notifications", "alert", "alerts", "thongbao"],
            ["notifications", "notification", "alerts"]),

        new("audit",
            ["nhat ky", "kiem toan", "lich su thao tac", "log he thong"],
            ["audit", "logs", "log"],
            ["audit", "logs", "audit-logs"]),

        new("sessions",
            ["phien dang nhap", "phien sso", "dang nhap dang song"],
            ["session", "sessions", "sso", "phien"],
            ["sessions", "session", "sso"]),

        new("licenses",
            ["ban quyen", "goi dich vu", "gia han ban quyen"],
            ["license", "licenses", "subscription", "subscriptions"],
            ["licenses", "license", "subscriptions"]),

        new("roles",
            ["phan quyen", "vai tro", "ma tran quyen", "quyen truy cap"],
            ["role", "roles", "permission", "permissions", "rbac"],
            ["roles", "role", "permissions", "rbac", "screen-matrix"]),

        new("finance",
            ["ke toan", "cong no", "doi soat", "thanh toan", "chung tu", "so cai", "tai chinh"],
            ["payment", "payments", "reconcile", "accounting", "ledger", "finance"],
            ["payments", "payment", "reconcile", "accounting", "ledger", "finance"]),

        new("tenants",
            ["to chuc", "don vi", "cong ty", "so do to chuc"],
            ["tenant", "tenants", "organization", "organizations", "org"],
            ["tenants", "tenant", "organizations", "org", "org-chart"]),

        new("vehicles",
            ["xe o to", "phuong tien", "dai ly", "phu tung", "xuong dich vu"],
            ["vehicle", "vehicles", "dealer", "dealers", "part", "parts", "workshop"],
            ["vehicles", "vehicle", "dealers", "dealer", "parts", "part", "workshop", "service"]),

        new("insurance",
            ["bao hiem", "boi thuong"],
            ["policy", "policies", "claim", "claims"],
            ["policies", "policy", "claims", "claim"]),

        new("forms",
            ["bieu mau", "du lieu gui len"],
            ["form", "forms", "submission", "submissions"],
            ["forms", "form", "submissions", "submission"]),

        new("pricing",
            ["bang gia", "chiet khau"],
            ["pricing", "price", "prices", "discount", "discounts"],
            ["pricing", "discounts"]),

        new("portal",
            ["cong ung dung", "danh muc ung dung", "39 ung dung", "40 ung dung"],
            ["portal", "app", "apps"],
            ["portal", "apps", "app"])
    ];

    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "cho", "toi", "co", "bao", "nhieu", "quet", "xem", "lay", "kiem", "tra", "tim",
        "liet", "ke", "tat", "ca", "hien", "thi", "cua", "trong", "nay", "la", "gi",
        "cac", "nhung", "mot", "duoc", "khong", "hay", "giup", "voi", "dang", "ve",
        "tu", "den", "theo", "va", "hoac", "nhu", "nao", "may", "so", "luong", "tong",
        "active", "hoat", "dong", "he", "thong", "du", "lieu", "danh", "sach", "hom",
        "ngay", "mai", "tuan", "thang", "nam", "chua", "sap", "het", "han", "tiem", "nang",
        "moi", "nhat", "gan", "day", "can", "muon", "vui", "long", "oi", "nha", "nhe",
        "how", "many", "list", "get", "show", "all", "the", "for", "me", "are", "is",
        "of", "in", "by", "today", "now", "please", "find", "check", "count", "view"
    };

    private static readonly string[] PolitePrefixes =
    [
        "hay ", "vui long ", "giup toi ", "giup minh ", "toi muon ", "minh muon ",
        "muon ", "cho toi ", "lam on ", "xin hay ", "please ", "can you "
    ];

    private static readonly string[] DeletePrefixes = ["xoa ", "huy ", "go bo ", "delete ", "remove "];
    private static readonly string[] UpdatePrefixes = ["cap nhat ", "chinh sua ", "sua ", "doi trang thai ", "duyet ", "phe duyet ", "update ", "edit ", "patch ", "approve "];
    private static readonly string[] CreatePrefixes = ["tao moi ", "tao ", "them moi ", "them ", "lap ", "dang ky ", "create ", "add ", "new "];

    private static readonly string[] LowPriorityPromptRoutes =
    [
        "/api/v1/system/",
        "/api/v1/rbac/my-permissions",
        "/api/v1/rbac/check",
        "/api/v1/rbac/register-screens",
        "/api/v1/consent",
        "/api/v1/saved-views",
        "/api/v1/i18n",
        "/api/whoami",
        "/api/info"
    ];

    private readonly VinaApiCatalogDiscoveryService _catalog;

    public VinaDynamicIntentResolver(VinaApiCatalogDiscoveryService catalog)
    {
        _catalog = catalog;
    }

    public VinaDynamicIntentResolution Resolve(string prompt, CopilotActorContext actor)
    {
        var norm = VinaVietnameseIntentRouter.Normalize(prompt);
        if (string.IsNullOrWhiteSpace(norm))
        {
            return new VinaDynamicIntentResolution(VinaIntentResolutionKind.NoMatch);
        }

        // Let VinaListAvailableApisTool handle explicit API catalog listing requests
        if (norm.Contains("danh sach api", StringComparison.Ordinal) ||
            norm.Contains("liet ke api", StringComparison.Ordinal) ||
            norm.Contains("co nhung api nao", StringComparison.Ordinal) ||
            norm.Contains("quyen api", StringComparison.Ordinal))
        {
            return new VinaDynamicIntentResolution(VinaIntentResolutionKind.NoMatch);
        }

        var desiredIntentMethod = DetectIntentMethod(norm);
        var (concepts, rawDomainTokens) = ExtractConceptsAndTokens(norm);
        if (concepts.Count == 0 && rawDomainTokens.Count == 0)
        {
            return new VinaDynamicIntentResolution(VinaIntentResolutionKind.NoMatch);
        }

        var extractedCode = ExtractEntityCode(prompt);
        var allApis = _catalog.GetAllDiscoveredApis();
        if (allApis.Count == 0)
        {
            return new VinaDynamicIntentResolution(VinaIntentResolutionKind.NoMatch);
        }

        var scored = new List<(DiscoveredApiEndpoint Endpoint, int Score, List<string> MatchedConcepts, bool HasRouteParams)>();

        foreach (var ep in allApis)
        {
            if (!MethodMatchesIntent(ep.HttpMethod, desiredIntentMethod))
            {
                continue;
            }

            var hasRouteParams = ep.RouteTemplate.Contains('{');
            // Skip parameterized GET routes when no concrete ID/code is present in the prompt
            if (desiredIntentMethod == "GET" && hasRouteParams && string.IsNullOrWhiteSpace(extractedCode))
            {
                continue;
            }

            var (score, matchedConcepts) = ScoreEndpoint(ep, norm, concepts, rawDomainTokens);
            if (score < 12)
            {
                continue;
            }

            // Prefer collection endpoints over parameterized endpoints for general reads
            if (!hasRouteParams)
            {
                score += 4;
            }
            else if (!string.IsNullOrWhiteSpace(extractedCode))
            {
                score += 3;
            }

            scored.Add((ep, score, matchedConcepts, hasRouteParams));
        }

        if (scored.Count == 0)
        {
            return new VinaDynamicIntentResolution(VinaIntentResolutionKind.NoMatch);
        }

        var ranked = scored
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.HasRouteParams ? 1 : 0)
            .ThenBy(x => x.Endpoint.RouteTemplate.Length)
            .ToList();

        var topOverall = ranked[0];
        var (topAllowed, topDenyReason) = _catalog.CheckAuthorization(topOverall.Endpoint, actor);

        // STRICT RBAC GATE:
        // If top-matching endpoint is unauthorized, only pick an alternative authorized endpoint if it matches
        // the EXACT same core resource (score within 4 points and overlapping matched concept).
        // Otherwise NEVER fall back to an unrelated endpoint (like /api/v1/system/notifications) — return strict HTTP 403!
        DiscoveredApiEndpoint? chosen = null;
        int chosenScore = 0;
        List<string> chosenConcepts = [];

        if (topAllowed)
        {
            chosen = topOverall.Endpoint;
            chosenScore = topOverall.Score;
            chosenConcepts = topOverall.MatchedConcepts;
        }
        else
        {
            var sameResourceAuthorized = ranked
                .Skip(1)
                .FirstOrDefault(x =>
                    x.Score >= topOverall.Score - 4 &&
                    (topOverall.MatchedConcepts.Count == 0 ||
                     x.MatchedConcepts.Any(c => topOverall.MatchedConcepts.Contains(c, StringComparer.OrdinalIgnoreCase))) &&
                    _catalog.IsAuthorized(x.Endpoint, actor));

            if (sameResourceAuthorized.Endpoint is not null)
            {
                chosen = sameResourceAuthorized.Endpoint;
                chosenScore = sameResourceAuthorized.Score;
                chosenConcepts = sameResourceAuthorized.MatchedConcepts;
            }
            else
            {
                var detail = !string.IsNullOrWhiteSpace(topDenyReason)
                    ? $" ({topDenyReason})"
                    : (topOverall.Endpoint.AllowedRoles.Count > 0
                        ? $" (Yêu cầu vai trò: {string.Join(", ", topOverall.Endpoint.AllowedRoles)})."
                        : string.Empty);

                var denial = $"Tài khoản của bạn chưa được cấp quyền truy cập API/màn hình này (HTTP 403). Endpoint `{topOverall.Endpoint.HttpMethod} {topOverall.Endpoint.RouteTemplate}`{detail}";
                return new VinaDynamicIntentResolution(
                    Kind: VinaIntentResolutionKind.RbacDenied,
                    Endpoint: topOverall.Endpoint,
                    ConcretePath: topOverall.Endpoint.RouteTemplate,
                    DenialMessage: denial,
                    MatchScore: topOverall.Score,
                    MatchedConcepts: topOverall.MatchedConcepts);
            }
        }

        var concretePath = SubstituteRouteParams(chosen.RouteTemplate, extractedCode);

        if (desiredIntentMethod == "GET")
        {
            var queryString = BuildReadQueryString(chosen, norm, prompt);
            return new VinaDynamicIntentResolution(
                Kind: VinaIntentResolutionKind.ReadApi,
                Endpoint: chosen,
                ConcretePath: concretePath,
                QueryString: queryString,
                Reason: chosen.Summary,
                MatchScore: chosenScore,
                MatchedConcepts: chosenConcepts);
        }

        var jsonBody = BuildWriteJsonBody(chosen, prompt, norm, extractedCode);
        return new VinaDynamicIntentResolution(
            Kind: VinaIntentResolutionKind.MutateApi,
            Endpoint: chosen,
            ConcretePath: concretePath,
            JsonBody: jsonBody,
            Reason: $"Chuẩn bị {chosen.HttpMethod} {concretePath} ({chosen.Summary})",
            MatchScore: chosenScore,
            MatchedConcepts: chosenConcepts);
    }

    /// <summary>
    /// Generates dynamic role-scoped suggested / follow-up prompt chips purely from the actor's
    /// actually authorized endpoints in the API catalog (+ allowed domain tools). Zero hardcoded irrelevant chips.
    /// </summary>
    public IReadOnlyList<string> BuildDynamicPrompts(
        CopilotActorContext actor,
        string? lastPrompt = null,
        string? executedRoute = null,
        IReadOnlyList<IVinaCopilotTool>? allowedTools = null,
        int maxChips = 4)
    {
        if (VinaApiCatalogDiscoveryService.IsGuestActor(actor))
        {
            return Array.Empty<string>();
        }

        var normLast = VinaVietnameseIntentRouter.Normalize(lastPrompt ?? string.Empty);
        var normExecRoute = (executedRoute ?? string.Empty).Trim().ToLowerInvariant();
        var suggestions = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddIfNew(string? s)
        {
            if (string.IsNullOrWhiteSpace(s) || suggestions.Count >= maxChips) return;
            var clean = s.Trim();
            if (!string.IsNullOrEmpty(normLast) && VinaVietnameseIntentRouter.Normalize(clean) == normLast) return;
            if (seen.Add(clean)) suggestions.Add(clean);
        }

        var authorizedGetApis = _catalog.GetAuthorizedApis(actor)
            .Where(ep => ep.HttpMethod.Equals("GET", StringComparison.OrdinalIgnoreCase) && !ep.RouteTemplate.Contains('{'))
            .ToList();

        // Separate high-value business/role-specific endpoints from low-priority plumbing routes
        var businessApis = authorizedGetApis
            .Where(ep => !IsLowPriorityPromptRoute(ep.RouteTemplate))
            .OrderByDescending(ep => ep.AllowedRoles.Count > 0 ? 2 : (ep.RouteTemplate.Contains("/admin/", StringComparison.OrdinalIgnoreCase) ? 2 : 0))
            .ThenByDescending(ep => ep.RouteTemplate.Contains("vina-media", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenBy(ep => ep.RouteTemplate.Length)
            .ToList();

        // 1. Contextual follow-ups first: prioritize OTHER authorized endpoints in a related or complementary domain
        foreach (var ep in businessApis)
        {
            if (suggestions.Count >= maxChips) break;
            if (!string.IsNullOrEmpty(normExecRoute) &&
                ep.RouteTemplate.Equals(normExecRoute, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            AddIfNew(BuildNaturalPromptForEndpoint(ep));
        }

        // 2. Include allowed custom domain tools if slots remain
        if (allowedTools is not null && suggestions.Count < maxChips)
        {
            foreach (var t in allowedTools.Where(t =>
                t.Name is not ("list_available_apis" or "query_app_api" or "mutate_app_api")))
            {
                if (suggestions.Count >= maxChips) break;
                AddIfNew($"Tra cứu {t.DisplayName.ToLowerInvariant()}");
            }
        }

        // 3. Fallback to remaining authorized endpoints (e.g. if app only has system endpoints)
        if (suggestions.Count < maxChips)
        {
            foreach (var ep in authorizedGetApis)
            {
                if (suggestions.Count >= maxChips) break;
                if (!string.IsNullOrEmpty(normExecRoute) &&
                    ep.RouteTemplate.Equals(normExecRoute, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                AddIfNew(BuildNaturalPromptForEndpoint(ep));
            }
        }

        // 4. Final universal authorized-catalog prompt if room remains
        if (suggestions.Count < maxChips && authorizedGetApis.Count > 0)
        {
            AddIfNew("Liệt kê danh sách API tài khoản tôi được phép gọi");
        }

        return suggestions;
    }

    private static string BuildNaturalPromptForEndpoint(DiscoveredApiEndpoint ep)
    {
        var lower = ep.RouteTemplate.ToLowerInvariant();
        if (lower.Contains("/vina-media") || lower.Contains("/media"))
            return "Xem thư viện media ảnh, PDF và video";
        if (lower.Contains("/users"))
            return "Quét danh sách tài khoản người dùng đang hoạt động";
        if (lower.Contains("/payroll") || lower.Contains("/hr"))
            return "Tra cứu bảng lương và nhân sự";
        if (lower.Contains("/orders"))
            return "Xem danh sách đơn hàng hôm nay";
        if (lower.Contains("/invoices") || lower.Contains("/tvan"))
            return "Kiểm tra danh sách hóa đơn điện tử";
        if (lower.Contains("/customers") || lower.Contains("/leads"))
            return "Xem danh sách khách hàng tiềm năng";
        if (lower.Contains("/contracts"))
            return "Kiểm tra hợp đồng sắp hết hạn";
        if (lower.Contains("/inventory") || lower.Contains("/stock") || lower.Contains("/warehouse"))
            return "Kiểm tra số liệu tồn kho hiện tại";
        if (lower.Contains("/reports") || lower.Contains("/dashboard") || lower.Contains("/summary"))
            return "Xem báo cáo thống kê tổng quan";
        if (lower.Contains("/bookings") || lower.Contains("/appointments"))
            return "Xem lịch hẹn sắp tới";
        if (lower.Contains("/tickets") || lower.Contains("/etickets"))
            return "Tra cứu phiếu hỗ trợ CSKH";
        if (lower.Contains("/stamps") || lower.Contains("/trace") || lower.Contains("/batches"))
            return "Tra cứu lô hàng và tem truy xuất QR";
        if (lower.Contains("/campaigns") || lower.Contains("/promos") || lower.Contains("/promotions"))
            return "Xem chiến dịch khuyến mãi đang chạy";
        if (lower.Contains("/products") || lower.Contains("/catalog") || lower.Contains("/items"))
            return "Xem danh mục sản phẩm hiện có";
        if (lower.Contains("/audit"))
            return "Kiểm tra nhật ký kiểm toán hệ thống";
        if (lower.Contains("/sessions"))
            return "Xem các phiên đăng nhập đang hoạt động";
        if (lower.Contains("/licenses"))
            return "Xem danh sách bản quyền SaaS";

        var cleanSummary = ep.Summary;
        var bracketIdx = cleanSummary.IndexOf('[');
        if (bracketIdx > 0) cleanSummary = cleanSummary[..bracketIdx].Trim();
        return string.IsNullOrWhiteSpace(cleanSummary)
            ? $"Xem dữ liệu từ {ep.RouteTemplate}"
            : cleanSummary;
    }

    private static bool IsLowPriorityPromptRoute(string routeTemplate)
    {
        var lower = routeTemplate.ToLowerInvariant();
        return LowPriorityPromptRoutes.Any(p => lower.StartsWith(p, StringComparison.Ordinal));
    }

    private static string DetectIntentMethod(string normPrompt)
    {
        var trimmed = normPrompt.TrimStart();
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var pref in PolitePrefixes)
            {
                if (trimmed.StartsWith(pref, StringComparison.Ordinal))
                {
                    trimmed = trimmed[pref.Length..].TrimStart();
                    changed = true;
                    break;
                }
            }
        }

        if (DeletePrefixes.Any(p => trimmed.StartsWith(p, StringComparison.Ordinal)))
            return "DELETE";
        if (UpdatePrefixes.Any(p => trimmed.StartsWith(p, StringComparison.Ordinal)))
            return "PUT";
        if (CreatePrefixes.Any(p => trimmed.StartsWith(p, StringComparison.Ordinal)))
            return "POST";
        return "GET";
    }

    private static bool MethodMatchesIntent(string endpointMethod, string desiredMethod) =>
        desiredMethod switch
        {
            "GET" => endpointMethod.Equals("GET", StringComparison.OrdinalIgnoreCase),
            "POST" => endpointMethod.Equals("POST", StringComparison.OrdinalIgnoreCase),
            "DELETE" => endpointMethod.Equals("DELETE", StringComparison.OrdinalIgnoreCase),
            "PUT" => endpointMethod.Equals("PUT", StringComparison.OrdinalIgnoreCase)
                  || endpointMethod.Equals("PATCH", StringComparison.OrdinalIgnoreCase),
            _ => false
        };

    private static (List<ConceptRule> Concepts, HashSet<string> RawDomainTokens) ExtractConceptsAndTokens(string normPrompt)
    {
        var words = normPrompt.Split([' ', '/', '-', '_', '.', ',', '?', '!', ':', ';', '(', ')'], StringSplitOptions.RemoveEmptyEntries);
        var wordSet = new HashSet<string>(words, StringComparer.Ordinal);

        var matchedConcepts = new List<ConceptRule>();
        var matchedIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var rule in ConceptRules)
        {
            var hit = false;
            foreach (var phrase in rule.Phrases)
            {
                if (normPrompt.Contains(phrase, StringComparison.Ordinal))
                {
                    hit = true;
                    break;
                }
            }

            if (!hit)
            {
                foreach (var sw in rule.SingleWords)
                {
                    if (wordSet.Contains(sw))
                    {
                        hit = true;
                        break;
                    }
                }
            }

            if (hit && matchedIds.Add(rule.ConceptId))
            {
                matchedConcepts.Add(rule);
            }
        }

        var rawTokens = new HashSet<string>(StringComparer.Ordinal);
        foreach (var w in words)
        {
            if (w.Length < 2) continue;
            if (StopWords.Contains(w)) continue;
            rawTokens.Add(w);
            var sing = Singularize(w);
            if (sing != w) rawTokens.Add(sing);
        }

        return (matchedConcepts, rawTokens);
    }

    private static (int Score, List<string> MatchedConcepts) ScoreEndpoint(
        DiscoveredApiEndpoint ep,
        string normPrompt,
        List<ConceptRule> concepts,
        HashSet<string> rawDomainTokens)
    {
        var normRoute = VinaVietnameseIntentRouter.Normalize(ep.RouteTemplate);
        var routeSegments = normRoute
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(s => s is not ("api" or "v1" or "v2") && !s.StartsWith('{'))
            .ToArray();

        var routeSubTokens = routeSegments
            .SelectMany(s => s.Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries))
            .ToHashSet(StringComparer.Ordinal);

        var routeStems = routeSegments.Select(Singularize)
            .Concat(routeSubTokens.Select(Singularize))
            .ToHashSet(StringComparer.Ordinal);

        var groupTokens = VinaVietnameseIntentRouter.Normalize(ep.GroupName)
            .Split([' ', '-', '_', '/', '.'], StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.Ordinal);

        var summaryTokens = VinaVietnameseIntentRouter.Normalize(ep.Summary)
            .Split([' ', '.', ',', ':', ';', '[', ']', '(', ')', '{', '}', '·', '/', '-', '_'], StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.Ordinal);

        var paramTokens = ep.Parameters
            .Select(p => VinaVietnameseIntentRouter.Normalize(p.Name))
            .ToHashSet(StringComparer.Ordinal);

        var totalScore = 0;
        var matchedConcepts = new List<string>();
        var routeMatched = false;

        // 1. Score concept buckets (each concept contributes at most its BEST match once per endpoint)
        foreach (var concept in concepts)
        {
            var bestConceptScore = 0;
            foreach (var syn in concept.RouteSynonyms)
            {
                var synStem = Singularize(syn);
                if (routeSegments.Contains(syn, StringComparer.Ordinal))
                {
                    bestConceptScore = Math.Max(bestConceptScore, 24);
                    routeMatched = true;
                }
                else if (routeSubTokens.Contains(syn) || routeStems.Contains(synStem))
                {
                    bestConceptScore = Math.Max(bestConceptScore, 18);
                    routeMatched = true;
                }
                else if (groupTokens.Contains(syn) || groupTokens.Contains(synStem))
                {
                    bestConceptScore = Math.Max(bestConceptScore, 12);
                }
                else if (summaryTokens.Contains(syn) || summaryTokens.Contains(synStem))
                {
                    bestConceptScore = Math.Max(bestConceptScore, 8);
                }
            }

            if (bestConceptScore > 0)
            {
                totalScore += bestConceptScore;
                matchedConcepts.Add(concept.ConceptId);
            }
        }

        // 2. Score remaining direct domain tokens (handles custom/app-specific routes not in ConceptRules)
        foreach (var token in rawDomainTokens)
        {
            var stem = Singularize(token);
            if (routeSegments.Contains(token, StringComparer.Ordinal))
            {
                totalScore += 18;
                routeMatched = true;
            }
            else if (routeSubTokens.Contains(token) || routeStems.Contains(stem))
            {
                totalScore += 13;
                routeMatched = true;
            }
            else if (groupTokens.Contains(token))
            {
                totalScore += 7;
            }
            else if (summaryTokens.Contains(token))
            {
                totalScore += 4;
            }
            else if (paramTokens.Contains(token))
            {
                // Generic query param match alone is tiny (+1) and NEVER outweighs a resource match
                totalScore += 1;
            }
        }

        // Exact literal route phrase mention boost
        if (normPrompt.Contains(normRoute, StringComparison.Ordinal))
        {
            totalScore += 20;
            routeMatched = true;
        }

        // Prevent pure parameter-only noise matches (e.g. "active" matching ?active= on /notifications)
        if (!routeMatched && matchedConcepts.Count == 0 && totalScore < 14)
        {
            return (0, matchedConcepts);
        }

        return (totalScore, matchedConcepts);
    }

    private static string? ExtractEntityCode(string prompt)
    {
        var guid = GuidRegex().Match(prompt);
        if (guid.Success) return guid.Value;

        var code = EntityCodeRegex().Match(prompt);
        if (code.Success)
        {
            var val = code.Value;
            // Ignore common HTTP verbs or generic acronyms
            if (val is not ("GET" or "POST" or "PUT" or "PATCH" or "DELETE" or "API" or "PDF" or "PNG" or "MP4" or "RBAC" or "SSO" or "KPI" or "CRM" or "ERP" or "HR"))
            {
                return val;
            }
        }
        return null;
    }

    private static string SubstituteRouteParams(string routeTemplate, string? extractedCode)
    {
        if (!routeTemplate.Contains('{') || string.IsNullOrWhiteSpace(extractedCode))
        {
            return routeTemplate;
        }

        var replaced = false;
        return RouteParamRegex().Replace(routeTemplate, m =>
        {
            if (!replaced)
            {
                replaced = true;
                return Uri.EscapeDataString(extractedCode);
            }
            return m.Value;
        });
    }

    private static string? BuildReadQueryString(DiscoveredApiEndpoint ep, string normPrompt, string rawPrompt)
    {
        var parts = new List<string>();
        var queryParams = ep.Parameters
            .Where(p => p.Source.Equals("query", StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Media vault type filter: only filter by specific type when user asks for ONE specific media kind
        if (ep.RouteTemplate.Contains("vina-media", StringComparison.OrdinalIgnoreCase))
        {
            var wantsImg = normPrompt.Contains("anh", StringComparison.Ordinal) || normPrompt.Contains("png", StringComparison.Ordinal) || normPrompt.Contains("jpg", StringComparison.Ordinal) || normPrompt.Contains("image", StringComparison.Ordinal);
            var wantsPdf = normPrompt.Contains("pdf", StringComparison.Ordinal);
            var wantsVid = normPrompt.Contains("video", StringComparison.Ordinal) || normPrompt.Contains("mp4", StringComparison.Ordinal) || normPrompt.Contains("webm", StringComparison.Ordinal) || normPrompt.Contains("clip", StringComparison.Ordinal);
            var kinds = (wantsImg ? 1 : 0) + (wantsPdf ? 1 : 0) + (wantsVid ? 1 : 0);
            if (kinds == 1)
            {
                parts.Add(wantsImg ? "type=image" : wantsPdf ? "type=pdf" : "type=video");
            }
        }

        if (queryParams.Contains("active") && (normPrompt.Contains("active", StringComparison.Ordinal) || normPrompt.Contains("dang hoat dong", StringComparison.Ordinal)))
        {
            parts.Add("active=true");
        }

        if (queryParams.Contains("date") && normPrompt.Contains("hom nay", StringComparison.Ordinal))
        {
            parts.Add($"date={DateTime.UtcNow.AddHours(7):yyyy-MM-dd}");
        }

        if (queryParams.Contains("status"))
        {
            if (normPrompt.Contains("chua phat hanh", StringComparison.Ordinal)) parts.Add("status=Draft");
            else if (normPrompt.Contains("sap het han", StringComparison.Ordinal)) parts.Add("status=ExpiringSoon");
            else if (normPrompt.Contains("cho duyet", StringComparison.Ordinal)) parts.Add("status=Pending");
        }

        return parts.Count > 0 ? string.Join("&", parts) : null;
    }

    private static string BuildWriteJsonBody(
        DiscoveredApiEndpoint ep,
        string rawPrompt,
        string normPrompt,
        string? extractedCode)
    {
        var jsonMatch = InlineJsonRegex().Match(rawPrompt);
        if (jsonMatch.Success)
        {
            return jsonMatch.Groups[1].Value;
        }

        var payload = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var phoneMatch = PhoneRegex().Match(rawPrompt);
        var qtyMatch = QuantityRegex().Match(rawPrompt);
        var customerMatch = CustomerNameRegex().Match(rawPrompt);

        var bodyParams = ep.Parameters
            .Where(p => p.Source.Equals("body", StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var bp in bodyParams)
        {
            var lower = bp.Name.ToLowerInvariant();
            if (lower is "phone" or "sdt" or "mobile" or "customerphone" && phoneMatch.Success)
            {
                payload[bp.Name] = phoneMatch.Value;
            }
            else if (lower is "qty" or "quantity" or "soluong" or "count" && TryParseQty(qtyMatch, out var q))
            {
                payload[bp.Name] = q;
            }
            else if (lower is "code" or "sku" or "ordercode" or "doccode" && !string.IsNullOrWhiteSpace(extractedCode))
            {
                payload[bp.Name] = extractedCode;
            }
            else if (lower is "customername" or "customer" or "name" or "fullname" && customerMatch.Success)
            {
                payload[bp.Name] = customerMatch.Groups[1].Value.Trim();
            }
            else if (lower is "item" or "title" or "description" or "note" or "subject")
            {
                payload[bp.Name] = ExtractCleanSubject(rawPrompt);
            }
            else if (lower is "date" or "ngay" && normPrompt.Contains("hom nay", StringComparison.Ordinal))
            {
                payload[bp.Name] = DateTime.UtcNow.AddHours(7).ToString("yyyy-MM-dd");
            }
        }

        if (payload.Count == 0)
        {
            payload["summary"] = ExtractCleanSubject(rawPrompt);
            if (TryParseQty(qtyMatch, out var q)) payload["qty"] = q;
            if (phoneMatch.Success) payload["phone"] = phoneMatch.Value;
            if (!string.IsNullOrWhiteSpace(extractedCode)) payload["code"] = extractedCode;
        }

        return JsonSerializer.Serialize(payload);
    }

    private static bool TryParseQty(Match m, out int qty)
    {
        qty = 0;
        if (!m.Success) return false;
        var raw = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
        return int.TryParse(raw, out qty);
    }

    private static string ExtractCleanSubject(string rawPrompt)
    {
        var clean = rawPrompt.Trim();
        return clean.Length > 120 ? clean[..120] : clean;
    }

    private static string Singularize(string token) =>
        token.Length > 3 && token.EndsWith('s') && !token.EndsWith("ss", StringComparison.Ordinal)
            ? token[..^1]
            : token;

    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b")]
    private static partial Regex GuidRegex();

    [GeneratedRegex(@"\b[A-Z]{2,5}[-_][A-Z0-9]{2,14}\b")]
    private static partial Regex EntityCodeRegex();

    [GeneratedRegex(@"\{[^}]+\}")]
    private static partial Regex RouteParamRegex();

    [GeneratedRegex(@"(\{[\s\S]*\})")]
    private static partial Regex InlineJsonRegex();

    [GeneratedRegex(@"\b0[35789]\d{8}\b")]
    private static partial Regex PhoneRegex();

    [GeneratedRegex(@"(?:(?:so luong|sl|qty)\s*[:=]?\s*(\d{1,5})\b|\b(\d{1,5})\s*(?:cai|chiec|xe|don|bo|hop|sp|san pham|dong)\b)", RegexOptions.IgnoreCase)]
    private static partial Regex QuantityRegex();

    [GeneratedRegex(@"(?:anh|chi|co|chu|khach|kh)\s+([A-Za-zÀ-ỹ\s]{2,30}?)(?=\s+0\d|\s+\d|$|,|\.)", RegexOptions.IgnoreCase)]
    private static partial Regex CustomerNameRegex();
}
