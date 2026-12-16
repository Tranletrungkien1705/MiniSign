using System.Net;
using System.Text;
using System.Text.Json;

namespace VinaCore.Core.Copilot;

/// <summary>
/// Built-in ReadOnly Copilot tool: discovers and explains all APIs of the current application
/// that the logged-in user's account &amp; roles are authorized to invoke.
/// </summary>
public sealed class VinaListAvailableApisTool : IVinaCopilotTool
{
    private readonly VinaApiCatalogDiscoveryService _catalog;

    public VinaListAvailableApisTool(VinaApiCatalogDiscoveryService catalog)
    {
        _catalog = catalog;
    }

    public string Name => "list_available_apis";
    public string DisplayName => "Danh mục API theo phân quyền tài khoản";
    public string Description => "Liệt kê và giải thích chức năng, tham số của các API trong ứng dụng hiện tại mà tài khoản người dùng đang đăng nhập được phép truy cập (lọc theo từ khóa hoặc HTTP method).";
    public CopilotAccessMode AccessMode => CopilotAccessMode.ReadOnly;
    public IReadOnlyList<string> AllowedRoles => ["*"];

    public IReadOnlyList<VinaCopilotParameter> Parameters =>
    [
        new("keyword", "string", "Từ khóa tìm kiếm API (vd: users, orders, contracts, inventory, reports...)", false),
        new("method", "string", "Lọc theo phương thức HTTP (GET, POST, PUT, PATCH, DELETE)", false, ["GET", "POST", "PUT", "PATCH", "DELETE"])
    ];

    public IReadOnlyList<string> VietnameseKeywords =>
    [
        "danh sach api", "liet ke api", "co nhung api nao", "api nao", "quyen api",
        "duoc goi api", "endpoint", "api he thong", "tra cuu api", "tim api"
    ];

    public Task<CopilotToolResult> ExecuteAsync(
        IReadOnlyDictionary<string, object?> arguments,
        CopilotActorContext actor,
        CancellationToken ct = default)
    {
        var keyword = arguments.TryGetValue("keyword", out var kwObj) ? kwObj?.ToString()?.Trim() : null;
        if (string.IsNullOrWhiteSpace(keyword) && arguments.TryGetValue("query", out var qObj))
        {
            keyword = qObj?.ToString()?.Trim();
        }
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            // Avoid treating generic "liệt kê danh sách api ..." prompt as a restrictive filter
            var norm = VinaVietnameseIntentRouter.Normalize(keyword);
            if (norm.Contains("danh sach api") || norm.Contains("liet ke api") ||
                norm.Contains("tat ca api") || norm.Contains("all api") ||
                norm.Contains("quyen api") || norm.Contains("api nao"))
            {
                keyword = null;
            }
        }

        var method = arguments.TryGetValue("method", out var mObj) ? mObj?.ToString()?.Trim() : null;
        var allAuthorized = _catalog.GetAuthorizedApis(actor);
        var matched = _catalog.SearchAuthorizedApis(actor, keyword, method, 25);
        var allCount = _catalog.GetAllDiscoveredApis().Count;
        var hiddenByRbac = Math.Max(0, allCount - allAuthorized.Count);

        var rows = matched.Select(ep => (IReadOnlyList<string>)new[]
        {
            ep.HttpMethod,
            ep.RouteTemplate,
            ep.Summary,
            ep.Parameters.Count > 0
                ? string.Join(", ", ep.Parameters.Take(4).Select(p => $"{p.Name}({p.Source})"))
                : "Không cần",
            ep.AllowedRoles.Count > 0 ? string.Join(", ", ep.AllowedRoles) : (ep.RequiresAuth ? "Đã đăng nhập" : "Công khai")
        }).ToList();

        var roleText = actor.Roles.Count > 0 ? string.Join(", ", actor.Roles) : "Guest";
        var summary = matched.Count == 0
            ? $"Không tìm thấy API nào khớp với điều kiện lọc trong phạm vi phân quyền [{roleText}] của tài khoản bạn (tổng {allAuthorized.Count}/{allCount} API được cấp quyền)."
            : $"Tài khoản hiện tại (vai trò **{roleText}**) được phép truy cập **{allAuthorized.Count}/{allCount} API** của hệ thống" +
              (hiddenByRbac > 0 ? $" (đã ẩn **{hiddenByRbac}** API thuộc quyền cao hơn)." : ".") +
              $" Hiển thị **{matched.Count}** API phù hợp nhất bên dưới — mọi lệnh gọi API đều gắn trực tiếp token phiên đăng nhập của tài khoản bạn.";

        return Task.FromResult(new CopilotToolResult(
            Summary: summary,
            Table: rows.Count > 0
                ? new CopilotTableData("Danh mục API được cấp quyền cho tài khoản hiện tại", ["Method", "Endpoint", "Chức năng", "Tham số", "Phân quyền"], rows)
                : null,
            EntityCode: $"APIS:{allAuthorized.Count}/{allCount}"));
    }
}

/// <summary>
/// Built-in ReadOnly Copilot tool: calls ANY authorized GET API of the running app
/// forwarding the current user's exact Authorization Bearer token, Cookie, and Tenant header
/// over local loopback so ASP.NET Core enforces real per-account RBAC &amp; tenant isolation.
/// </summary>
public sealed class VinaQueryAppApiTool : IVinaCopilotTool
{
    private readonly VinaApiCatalogDiscoveryService _catalog;
    private readonly IHttpClientFactory _httpFactory;

    public VinaQueryAppApiTool(VinaApiCatalogDiscoveryService catalog, IHttpClientFactory httpFactory)
    {
        _catalog = catalog;
        _httpFactory = httpFactory;
    }

    public string Name => "query_app_api";
    public string DisplayName => "Gọi API tra cứu dữ liệu (Token tài khoản)";
    public string Description => "Gọi trực tiếp bất kỳ API GET nào trong danh mục API được cấp quyền của ứng dụng hiện tại, tự động gắn JWT/Cookie token của người dùng đang đăng nhập để đảm bảo phân quyền chuẩn xác.";
    public CopilotAccessMode AccessMode => CopilotAccessMode.ReadOnly;
    public IReadOnlyList<string> AllowedRoles => ["*"];

    public IReadOnlyList<VinaCopilotParameter> Parameters =>
    [
        new("path", "string", "Đường dẫn tương đối bắt đầu bằng /api/... (vd: /api/v1/users, /api/v1/orders)", true),
        new("query", "string", "Chuỗi query string tùy chọn (vd: search=abc&pageSize=10) hoặc JSON object tham số lọc", false),
        new("reason", "string", "Mục đích nghiệp vụ khi gọi API này", false)
    ];

    public IReadOnlyList<string> VietnameseKeywords =>
    [
        "goi api", "call api", "lay du lieu api", "truy van api", "get /api/"
    ];

    public async Task<CopilotToolResult> ExecuteAsync(
        IReadOnlyDictionary<string, object?> arguments,
        CopilotActorContext actor,
        CancellationToken ct = default)
    {
        var path = arguments.TryGetValue("path", out var pObj) ? pObj?.ToString()?.Trim() : null;
        var query = arguments.TryGetValue("query", out var qObj) ? qObj?.ToString()?.Trim() : null;
        var reason = arguments.TryGetValue("reason", out var rObj) ? rObj?.ToString()?.Trim() : null;

        if (string.IsNullOrWhiteSpace(path))
        {
            return new CopilotToolResult("Thiếu tham số `path` (ví dụ `/api/v1/...`). Hãy dùng `list_available_apis` để chọn đúng endpoint cần tra cứu.");
        }

        return await VinaDynamicApiExecutor.ExecuteLoopbackAsync(
            _catalog,
            _httpFactory,
            httpMethod: "GET",
            rawPath: path,
            rawQuery: query,
            rawBody: null,
            reason: reason,
            actor: actor,
            ct: ct);
    }
}

/// <summary>
/// Built-in Mutating Copilot tool: calls ANY authorized POST/PUT/PATCH/DELETE API of the running app
/// strictly gated by VinaCopilotEngine's 2-step Confirm-Before-Write workflow and executed using
/// the confirming user's live Authorization/Cookie token.
/// </summary>
public sealed class VinaMutateAppApiTool : IVinaCopilotTool
{
    private readonly VinaApiCatalogDiscoveryService _catalog;
    private readonly IHttpClientFactory _httpFactory;

    public VinaMutateAppApiTool(VinaApiCatalogDiscoveryService catalog, IHttpClientFactory httpFactory)
    {
        _catalog = catalog;
        _httpFactory = httpFactory;
    }

    public string Name => "mutate_app_api";
    public string DisplayName => "Gọi API ghi/cập nhật dữ liệu (Xác nhận 2 bước + Token tài khoản)";
    public string Description => "Gọi bất kỳ API POST, PUT, PATCH hoặc DELETE nào mà tài khoản hiện tại được phép truy cập. Bắt buộc hiển thị Thẻ Xác Nhận để người dùng duyệt trước khi thực thi bằng chính token đăng nhập của tài khoản.";
    public CopilotAccessMode AccessMode => CopilotAccessMode.Mutating;
    public IReadOnlyList<string> AllowedRoles => ["*"];

    public IReadOnlyList<VinaCopilotParameter> Parameters =>
    [
        new("method", "string", "Phương thức HTTP thay đổi dữ liệu: POST, PUT, PATCH hoặc DELETE", true, ["POST", "PUT", "PATCH", "DELETE"]),
        new("path", "string", "Đường dẫn tương đối bắt đầu bằng /api/... (vd: /api/v1/orders)", true),
        new("body", "string", "Payload JSON gửi lên API (vd: {\"title\":\"...\"})", false),
        new("summary", "string", "Tóm tắt tiếng Việt dễ hiểu về thay đổi sẽ thực hiện", false)
    ];

    public IReadOnlyList<string> VietnameseKeywords =>
    [
        "post /api/", "put /api/", "delete /api/", "patch /api/", "cap nhat qua api", "tao moi qua api"
    ];

    public async Task<CopilotToolResult> ExecuteAsync(
        IReadOnlyDictionary<string, object?> arguments,
        CopilotActorContext actor,
        CancellationToken ct = default)
    {
        var method = arguments.TryGetValue("method", out var mObj) ? mObj?.ToString()?.Trim().ToUpperInvariant() : "POST";
        var path = arguments.TryGetValue("path", out var pObj) ? pObj?.ToString()?.Trim() : null;
        var body = arguments.TryGetValue("body", out var bObj) ? bObj?.ToString()?.Trim() : null;
        var summary = arguments.TryGetValue("summary", out var sObj) ? sObj?.ToString()?.Trim() : null;

        if (method is not ("POST" or "PUT" or "PATCH" or "DELETE"))
        {
            return new CopilotToolResult($"Phương thức HTTP '{method}' không hợp lệ cho thao tác ghi dữ liệu (chỉ hỗ trợ POST, PUT, PATCH, DELETE).");
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            return new CopilotToolResult("Thiếu đường dẫn `path` (/api/...) cho thao tác API.");
        }

        return await VinaDynamicApiExecutor.ExecuteLoopbackAsync(
            _catalog,
            _httpFactory,
            httpMethod: method,
            rawPath: path,
            rawQuery: null,
            rawBody: body,
            reason: summary,
            actor: actor,
            ct: ct);
    }
}

internal static class VinaDynamicApiExecutor
{
    public const string LoopbackClientName = "VinaCopilotLoopback";

    public static async Task<CopilotToolResult> ExecuteLoopbackAsync(
        VinaApiCatalogDiscoveryService catalog,
        IHttpClientFactory httpFactory,
        string httpMethod,
        string rawPath,
        string? rawQuery,
        string? rawBody,
        string? reason,
        CopilotActorContext actor,
        CancellationToken ct)
    {
        // 1. Strict SSRF & path validation — ONLY local relative /api/... routes
        if (!TrySanitizeRelativeApiPath(rawPath, out var cleanPath, out var embeddedQuery, out var pathError))
        {
            return new CopilotToolResult($"Từ chối gọi API: {pathError}");
        }

        if (VinaApiCatalogDiscoveryService.IsBlockedRoute(cleanPath))
        {
            return new CopilotToolResult($"Từ chối bảo mật: Endpoint `{cleanPath}` nằm trong danh sách bảo vệ hệ thống, không được phép gọi qua Copilot.");
        }

        // 2. Layer-1 RBAC verification against discovered endpoint metadata
        var matchedEndpoint = catalog.MatchEndpoint(httpMethod, cleanPath);
        if (matchedEndpoint is null)
        {
            var suggestions = catalog.SearchAuthorizedApis(actor, cleanPath.Replace("/api/", " ").Replace('/', ' '), httpMethod, 5);
            var hint = suggestions.Count > 0
                ? " Các API gần nhất bạn được phép gọi: " + string.Join(", ", suggestions.Select(s => $"`{s.HttpMethod} {s.RouteTemplate}`")) + "."
                : " Hãy yêu cầu \"Liệt kê danh sách API\" để xem các endpoint khả dụng.";
            return new CopilotToolResult($"Không tìm thấy endpoint `{httpMethod} {cleanPath}` trong ứng dụng hiện tại.{hint}");
        }

        var (authorized, denyReason) = catalog.CheckAuthorization(matchedEndpoint, actor);
        if (!authorized)
        {
            var requiredRoles = matchedEndpoint.AllowedRoles.Count > 0
                ? string.Join(", ", matchedEndpoint.AllowedRoles)
                : (denyReason ?? "Tài khoản đã đăng nhập có phân quyền phù hợp");
            return new CopilotToolResult(
                $"Từ chối phân quyền (RBAC): Tài khoản hiện tại [{string.Join(", ", actor.Roles)}] không có quyền gọi `{httpMethod} {matchedEndpoint.RouteTemplate}` ({matchedEndpoint.Summary}). {requiredRoles}",
                EntityCode: "RBAC_DENIED");
        }

        if (string.IsNullOrWhiteSpace(actor.OriginBaseUrl))
        {
            return new CopilotToolResult("Không xác định được địa chỉ loopback cục bộ của máy chủ để gọi API nội bộ.");
        }

        // 3. Build full loopback URL with sanitized query string
        var queryString = MergeQueryStrings(embeddedQuery, rawQuery);
        var fullUrl = actor.OriginBaseUrl.TrimEnd('/') + cleanPath + (string.IsNullOrEmpty(queryString) ? string.Empty : "?" + queryString);

        using var req = new HttpRequestMessage(new HttpMethod(httpMethod), fullUrl);
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        req.Headers.TryAddWithoutValidation("X-Vina-Copilot-Internal", "1");

        // 4. Token-Bound Forwarding: attach the EXACT live Authorization & Cookie headers of the current user!
        if (!string.IsNullOrWhiteSpace(actor.AuthorizationHeader))
        {
            req.Headers.TryAddWithoutValidation("Authorization", actor.AuthorizationHeader);
        }
        if (!string.IsNullOrWhiteSpace(actor.CookieHeader))
        {
            req.Headers.TryAddWithoutValidation("Cookie", actor.CookieHeader);
        }
        if (!string.IsNullOrWhiteSpace(actor.TenantId))
        {
            req.Headers.TryAddWithoutValidation("X-Tenant-Id", actor.TenantId);
        }

        if (httpMethod is "POST" or "PUT" or "PATCH")
        {
            var jsonBody = string.IsNullOrWhiteSpace(rawBody) ? "{}" : rawBody.Trim();
            req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        }

        using var client = httpFactory.CreateClient(LoopbackClientName);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));

        HttpResponseMessage resp;
        try
        {
            resp = await client.SendAsync(req, timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            return new CopilotToolResult($"API `{httpMethod} {cleanPath}` phản hồi quá thời gian chờ (15 giây).");
        }
        catch (Exception ex)
        {
            return new CopilotToolResult($"Không thể kết nối nội bộ tới `{httpMethod} {cleanPath}` ({ex.GetType().Name}).");
        }

        using (resp)
        {
            var statusCode = (int)resp.StatusCode;

            // Layer-2 Real ASP.NET Core Token-Bound AuthZ enforcement result!
            if (resp.StatusCode == HttpStatusCode.Unauthorized ||
                ((int)resp.StatusCode is 301 or 302 or 303 or 307 &&
                 resp.Headers.Location?.ToString().Contains("login", StringComparison.OrdinalIgnoreCase) == true))
            {
                return new CopilotToolResult(
                    $"Từ chối xác thực từ API (HTTP 401): Endpoint `{httpMethod} {cleanPath}` yêu cầu phiên đăng nhập hợp lệ. Token hiện tại không có hoặc đã hết hạn — vui lòng đăng nhập lại MiniSSO.",
                    EntityCode: "HTTP_401");
            }

            if (resp.StatusCode == HttpStatusCode.Forbidden)
            {
                return new CopilotToolResult(
                    $"Từ chối phân quyền từ API (HTTP 403 Forbidden): Tài khoản hiện tại (**{actor.Email ?? actor.UserId}**, vai trò [{string.Join(", ", actor.Roles)}]) không được cấp quyền truy cập `{httpMethod} {cleanPath}`.",
                    EntityCode: "HTTP_403");
            }

            var contentType = resp.Content.Headers.ContentType?.MediaType ?? string.Empty;
            var rawText = await resp.Content.ReadAsStringAsync(timeoutCts.Token);

            if (!resp.IsSuccessStatusCode)
            {
                var snippet = ExtractReadableError(rawText);
                return new CopilotToolResult(
                    $"API `{httpMethod} {cleanPath}` trả về lỗi HTTP {statusCode}: {snippet}",
                    EntityCode: $"HTTP_{statusCode}");
            }

            if (contentType.Contains("pdf", StringComparison.OrdinalIgnoreCase) ||
                contentType.Contains("spreadsheet", StringComparison.OrdinalIgnoreCase) ||
                contentType.Contains("octet-stream", StringComparison.OrdinalIgnoreCase))
            {
                var fmt = contentType.Contains("pdf", StringComparison.OrdinalIgnoreCase) ? "pdf"
                    : contentType.Contains("spreadsheet", StringComparison.OrdinalIgnoreCase) ? "xlsx" : "file";
                return new CopilotToolResult(
                    Summary: $"API `{httpMethod} {cleanPath}` trả về tệp tải xuống ({contentType}). Bấm nút bên dưới để mở.",
                    ExportLinks: [new CopilotExportLink($"Mở {matchedEndpoint.Summary}", fmt, cleanPath + (string.IsNullOrEmpty(queryString) ? "" : "?" + queryString))],
                    EntityCode: $"FILE:{cleanPath}");
            }

            return FormatJsonResponse(httpMethod, cleanPath, matchedEndpoint, reason, actor, rawText);
        }
    }

    private static bool TrySanitizeRelativeApiPath(string raw, out string cleanPath, out string? embeddedQuery, out string error)
    {
        cleanPath = string.Empty;
        embeddedQuery = null;
        error = string.Empty;

        var trimmed = raw.Trim();
        if (trimmed.Contains("://", StringComparison.Ordinal) ||
            trimmed.StartsWith("//", StringComparison.Ordinal) ||
            trimmed.Contains("..", StringComparison.Ordinal) ||
            trimmed.Contains('\\') ||
            trimmed.Contains('\r') ||
            trimmed.Contains('\n'))
        {
            error = "Đường dẫn API phải là đường dẫn tương đối nội bộ bắt đầu bằng `/api/` (không cho phép URL ngoài hoặc `..`).";
            return false;
        }

        var qIdx = trimmed.IndexOf('?');
        if (qIdx >= 0)
        {
            cleanPath = trimmed[..qIdx];
            embeddedQuery = trimmed[(qIdx + 1)..];
        }
        else
        {
            cleanPath = trimmed;
        }

        if (!cleanPath.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
        {
            error = "Chỉ cho phép gọi các endpoint thuộc `/api/...` của ứng dụng hiện tại.";
            return false;
        }

        return true;
    }

    private static string MergeQueryStrings(string? embeddedQuery, string? extraQuery)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(embeddedQuery))
        {
            parts.Add(embeddedQuery.TrimStart('?'));
        }

        if (!string.IsNullOrWhiteSpace(extraQuery))
        {
            var trimmed = extraQuery.Trim();
            if (trimmed.StartsWith('{') && trimmed.EndsWith('}'))
            {
                try
                {
                    using var doc = JsonDocument.Parse(trimmed);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in doc.RootElement.EnumerateObject())
                        {
                            var val = prop.Value.ValueKind == JsonValueKind.String
                                ? prop.Value.GetString()
                                : prop.Value.ToString();
                            if (!string.IsNullOrWhiteSpace(val))
                            {
                                parts.Add($"{Uri.EscapeDataString(prop.Name)}={Uri.EscapeDataString(val)}");
                            }
                        }
                    }
                }
                catch
                {
                    parts.Add(trimmed.TrimStart('?'));
                }
            }
            else
            {
                parts.Add(trimmed.TrimStart('?'));
            }
        }

        return string.Join("&", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
    }

    private static CopilotToolResult FormatJsonResponse(
        string method,
        string path,
        DiscoveredApiEndpoint ep,
        string? reason,
        CopilotActorContext actor,
        string rawText)
    {
        var actorBadge = !string.IsNullOrWhiteSpace(actor.Email) ? actor.Email : actor.UserId;
        var headerLine = $"Đã gọi `{method} {path}` ({ep.Summary}) theo token của **{actorBadge}**" +
                         (!string.IsNullOrWhiteSpace(reason) ? $" — {reason}" : string.Empty) + ".";

        if (string.IsNullOrWhiteSpace(rawText))
        {
            return new CopilotToolResult($"{headerLine}\nKết quả: Thành công (không có nội dung trả về).", EntityCode: $"{method}:{path}");
        }

        try
        {
            using var doc = JsonDocument.Parse(rawText);
            var root = doc.RootElement;

            // Unwrap common envelope patterns: { items: [...] }, { data: [...] }, { results: [...] }, { records: [...] }
            JsonElement? arrayEl = null;
            int? totalCount = null;
            if (root.ValueKind == JsonValueKind.Array)
            {
                arrayEl = root;
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("total", out var totEl) && totEl.ValueKind == JsonValueKind.Number && totEl.TryGetInt32(out var tVal))
                    totalCount = tVal;
                else if (root.TryGetProperty("totalCount", out var tcEl) && tcEl.ValueKind == JsonValueKind.Number && tcEl.TryGetInt32(out var tcVal))
                    totalCount = tcVal;

                foreach (var propName in new[] { "items", "data", "results", "records", "rows", "list", "users", "orders", "contracts", "tickets", "customers" })
                {
                    if (root.TryGetProperty(propName, out var cand) && cand.ValueKind == JsonValueKind.Array)
                    {
                        arrayEl = cand;
                        break;
                    }
                }
            }

            if (arrayEl is { ValueKind: JsonValueKind.Array } arr)
            {
                var count = arr.GetArrayLength();
                var totalDisplay = totalCount.HasValue && totalCount.Value > count ? $"{count}/{totalCount.Value}" : count.ToString();
                var table = BuildTableFromJsonArray(ep.Summary, arr, maxRows: 12, maxCols: 6);
                var mediaLinks = ExtractMediaExportLinks(arr, maxLinks: 8);
                return new CopilotToolResult(
                    Summary: $"{headerLine}\nTìm thấy **{totalDisplay}** bản ghi.",
                    Table: table,
                    ExportLinks: mediaLinks.Count > 0 ? mediaLinks : null,
                    EntityCode: $"{method}:{path}");
            }

            if (root.ValueKind == JsonValueKind.Object)
            {
                var kvRows = new List<IReadOnlyList<string>>();
                foreach (var prop in root.EnumerateObject().Take(15))
                {
                    if (IsSecretFieldName(prop.Name)) continue;
                    var valStr = FormatScalar(prop.Value);
                    kvRows.Add([prop.Name, valStr]);
                }

                var table = kvRows.Count > 0
                    ? new CopilotTableData(ep.Summary, ["Trường dữ liệu", "Giá trị"], kvRows)
                    : null;

                return new CopilotToolResult(
                    Summary: $"{headerLine}\nDữ liệu chi tiết trả về ({kvRows.Count} trường):",
                    Table: table,
                    EntityCode: $"{method}:{path}");
            }

            var textVal = root.ToString();
            if (textVal.Length > 500) textVal = textVal[..500] + "...";
            return new CopilotToolResult($"{headerLine}\nKết quả: `{textVal}`", EntityCode: $"{method}:{path}");
        }
        catch
        {
            var trimmed = rawText.Trim();
            if (trimmed.Length > 600) trimmed = trimmed[..600] + "...";
            return new CopilotToolResult($"{headerLine}\nPhản hồi: {trimmed}", EntityCode: $"{method}:{path}");
        }
    }

    private static CopilotTableData? BuildTableFromJsonArray(string title, JsonElement arr, int maxRows, int maxCols)
    {
        var items = arr.EnumerateArray().Take(maxRows).ToList();
        if (items.Count == 0) return null;

        if (items[0].ValueKind != JsonValueKind.Object)
        {
            var simpleRows = items.Select((el, idx) => (IReadOnlyList<string>)new[] { (idx + 1).ToString(), FormatScalar(el) }).ToList();
            return new CopilotTableData(title, ["#", "Giá trị"], simpleRows);
        }

        // Choose clean scalar columns (skip secrets, blobs, large nested objects)
        var cols = new List<string>();
        foreach (var prop in items[0].EnumerateObject())
        {
            if (IsSecretFieldName(prop.Name)) continue;
            if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) continue;
            cols.Add(prop.Name);
            if (cols.Count >= maxCols) break;
        }

        if (cols.Count == 0)
        {
            foreach (var prop in items[0].EnumerateObject().Take(maxCols))
            {
                if (!IsSecretFieldName(prop.Name)) cols.Add(prop.Name);
            }
        }

        var rows = new List<IReadOnlyList<string>>();
        foreach (var item in items)
        {
            var row = new List<string>(cols.Count);
            foreach (var col in cols)
            {
                row.Add(item.TryGetProperty(col, out var val) ? FormatScalar(val) : "");
            }
            rows.Add(row);
        }

        return new CopilotTableData(title, cols, rows);
    }

    private static List<CopilotExportLink> ExtractMediaExportLinks(JsonElement arr, int maxLinks)
    {
        var links = new List<CopilotExportLink>();
        foreach (var item in arr.EnumerateArray())
        {
            if (links.Count >= maxLinks) break;
            if (item.ValueKind != JsonValueKind.Object) continue;

            string? url = null;
            if (item.TryGetProperty("url", out var urlEl) && urlEl.ValueKind == JsonValueKind.String)
            {
                url = urlEl.GetString()?.Trim();
            }
            if (string.IsNullOrWhiteSpace(url)) continue;
            if (!url.StartsWith("/", StringComparison.Ordinal) &&
                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var label = item.TryGetProperty("title", out var tEl) && tEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(tEl.GetString())
                ? tEl.GetString()!.Trim()
                : (item.TryGetProperty("fileName", out var fEl) && fEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(fEl.GetString())
                    ? fEl.GetString()!.Trim()
                    : "Mở tệp media");

            var format = "file";
            if (item.TryGetProperty("mediaType", out var mtEl) && mtEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(mtEl.GetString()))
            {
                format = mtEl.GetString()!.Trim().ToLowerInvariant();
            }
            else if (item.TryGetProperty("contentType", out var ctEl) && ctEl.ValueKind == JsonValueKind.String)
            {
                var ctVal = ctEl.GetString() ?? "";
                if (ctVal.Contains("pdf", StringComparison.OrdinalIgnoreCase)) format = "pdf";
                else if (ctVal.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) format = "image";
                else if (ctVal.StartsWith("video/", StringComparison.OrdinalIgnoreCase)) format = "video";
            }

            links.Add(new CopilotExportLink(label, format, url));
        }
        return links;
    }

    private static string FormatScalar(JsonElement el)
    {
        var s = el.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => "—",
            JsonValueKind.String => el.GetString() ?? "",
            JsonValueKind.True => "Có",
            JsonValueKind.False => "Không",
            JsonValueKind.Array => $"[{el.GetArrayLength()} mục]",
            JsonValueKind.Object => "{...}",
            _ => el.ToString()
        };
        return s.Length > 100 ? s[..100] + "…" : s;
    }

    private static bool IsSecretFieldName(string name)
    {
        var lower = name.ToLowerInvariant();
        return lower.Contains("password") || lower.Contains("secret") || lower.Contains("privatekey")
            || lower.Contains("hash") || lower.Contains("salt") || lower.Contains("refresh_token")
            || lower.Contains("access_token") || lower.Contains("apikey");
    }

    private static string ExtractReadableError(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "Yêu cầu không hợp lệ hoặc không có quyền thực hiện.";
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var k in new[] { "message", "error", "title", "detail" })
                {
                    if (doc.RootElement.TryGetProperty(k, out var el) && el.ValueKind == JsonValueKind.String)
                    {
                        var val = el.GetString();
                        if (!string.IsNullOrWhiteSpace(val)) return val;
                    }
                }
            }
        }
        catch { }

        var clean = raw.Trim();
        return clean.Length > 240 ? clean[..240] + "…" : clean;
    }
}
