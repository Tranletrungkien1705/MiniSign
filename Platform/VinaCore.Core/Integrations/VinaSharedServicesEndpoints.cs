using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace VinaCore.Core.Integrations;

/// <summary>
/// Cổng tích hợp liên ứng dụng dùng chung (Shared Services Integration Facade) cho toàn hệ sinh thái 40 app VinaCore.
/// Cho phép mọi ứng dụng nghiệp vụ nguồn (MiniHCC, MiniDMS, MiniSales, MiniService, MiniShowroom, MiniParts,
/// MiniBooking, MiniInsurance, MiniPay, MiniAccounting, MiniReconcile, MiniCSKH, MiniHR, MiniContract...)
/// gọi thẳng REST API thật sang các hệ thống lõi dùng chung bằng chính JWT MiniSSO của người dùng hiện tại:
///   - QinvoiceLite (Hóa đơn điện tử TT78 / CQT)   : POST /api/v1/integrations/invoice/issue
///   - MiniContract (Hợp đồng điện tử)             : POST /api/v1/integrations/contract/create
///   - MiniSign     (Ký số HSM / OTP đa người ký)  : POST /api/v1/integrations/sign/envelope
///   - MiniLoyalty  (Hội viên & Tích điểm)         : GET  /api/v1/integrations/loyalty/members
///                                                   POST /api/v1/integrations/loyalty/earn
///   - Nhật ký đẩy liên hệ thống                   : GET  /api/v1/integrations/logs
/// </summary>
public static class VinaSharedServicesEndpoints
{
    private static readonly ConditionalWeakTable<IEndpointRouteBuilder, object> MappedApps = new();
    private static readonly ConcurrentQueue<IntegrationDispatchLog> DispatchLogs = new();
    private const int MaxLogs = 120;

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public static IEndpointRouteBuilder MapVinaSharedServicesEndpoints(this IEndpointRouteBuilder app)
    {
        if (!MappedApps.TryAdd(app, new object()))
            return app;

        var g = app.MapGroup("/api/v1/integrations");

        g.MapGet("/status", (HttpContext ctx) =>
        {
            var urls = ResolveServiceOrigins();
            return Results.Ok(new
            {
                ok = true,
                authenticated = ctx.User.Identity?.IsAuthenticated == true,
                actor = ResolveActorEmail(ctx),
                services = new
                {
                    qinvoice = urls.Qinvoice,
                    contract = urls.Contract,
                    sign = urls.Sign,
                    loyalty = urls.Loyalty,
                },
                recentDispatches = DispatchLogs.Count
            });
        }).AllowAnonymous();

        g.MapGet("/logs", (HttpContext ctx) =>
        {
            if (ctx.User.Identity?.IsAuthenticated != true)
                return Results.Unauthorized();
            var items = DispatchLogs.Reverse().Take(50).ToList();
            return Results.Ok(new { items, total = items.Count });
        });

        // 1. Xuất Hóa đơn điện tử TT78 qua QinvoiceLite (POST /api/invoices + optional POST /api/invoices/{id}/issue)
        g.MapPost("/invoice/issue", async (HttpContext ctx, CrossAppInvoiceReq? dto) =>
        {
            var bearer = ResolveUserBearerToken(ctx);
            if (string.IsNullOrWhiteSpace(bearer))
                return Results.Unauthorized();

            if (dto is null || string.IsNullOrWhiteSpace(dto.BuyerName))
                return Results.BadRequest(new { error = "Vui lòng nhập tên người mua (buyerName)." });

            var lines = (dto.Lines ?? [])
                .Where(l => !string.IsNullOrWhiteSpace(l.Name) && l.Quantity > 0 && l.UnitPrice >= 0)
                .Select(l => new
                {
                    name = l.Name.Trim(),
                    quantity = l.Quantity,
                    unitPrice = l.UnitPrice,
                    vatRate = l.VatRate
                })
                .ToList();

            if (lines.Count == 0)
                return Results.BadRequest(new { error = "Hóa đơn phải có ít nhất 1 dòng hàng hóa/dịch vụ hợp lệ." });

            var urls = ResolveServiceOrigins();
            var buyerLabel = string.IsNullOrWhiteSpace(dto.BuyerTaxCode)
                ? dto.BuyerName.Trim()
                : $"{dto.BuyerName.Trim()} (MST: {dto.BuyerTaxCode.Trim()})";
            if (!string.IsNullOrWhiteSpace(dto.SourceRef))
                buyerLabel = $"{buyerLabel} [{dto.SourceRef.Trim()}]";

            var draftPayload = new
            {
                tenantId = Guid.Empty,
                series = string.IsNullOrWhiteSpace(dto.Series) ? "1C25MQL" : dto.Series.Trim(),
                type = dto.InvoiceType is 1 or 2 or 9 ? dto.InvoiceType : 1,
                buyerName = buyerLabel,
                lines,
                hasAuthorityCode = dto.HasAuthorityCode ?? true
            };

            var (draftResp, draftBody) = await SendWithRetryAsync(
                ctx, HttpMethod.Post, $"{urls.Qinvoice}/api/invoices", bearer, draftPayload);

            if (draftResp is null)
                return Results.Json(new { error = "Không kết nối được hệ thống QInvoice TT78. Vui lòng thử lại sau vài giây." }, statusCode: 502);

            if (!draftResp.IsSuccessStatusCode)
                return Results.Json(new
                {
                    error = ExtractUpstreamError(draftBody, $"QInvoice TT78 trả lỗi HTTP {(int)draftResp.StatusCode}"),
                    upstreamStatus = (int)draftResp.StatusCode
                }, statusCode: (int)draftResp.StatusCode is >= 400 and < 500 ? (int)draftResp.StatusCode : 502);

            string? invoiceId = null;
            string? series = null;
            long? number = null;
            string? status = "Draft";
            string? authorityCode = null;
            decimal total = 0;

            void ParseInvoiceJson(string json)
            {
                try
                {
                    using var doc = JsonDocument.Parse(json);
                    var r = doc.RootElement;
                    if (r.TryGetProperty("id", out var idEl)) invoiceId = idEl.GetString();
                    if (r.TryGetProperty("series", out var sEl)) series = sEl.GetString();
                    if (r.TryGetProperty("number", out var nEl) && nEl.ValueKind == JsonValueKind.Number && nEl.TryGetInt64(out var nv)) number = nv;
                    if (r.TryGetProperty("status", out var stEl)) status = stEl.GetString();
                    if (r.TryGetProperty("authorityCode", out var acEl) && acEl.ValueKind == JsonValueKind.String) authorityCode = acEl.GetString();
                    if (r.TryGetProperty("total", out var tEl) && tEl.TryGetDecimal(out var tv)) total = tv;
                }
                catch { }
            }

            ParseInvoiceJson(draftBody);

            string? issueWarning = null;
            if ((dto.AutoIssue ?? true) && !string.IsNullOrWhiteSpace(invoiceId))
            {
                var (issResp, issBody) = await SendWithRetryAsync(
                    ctx, HttpMethod.Post, $"{urls.Qinvoice}/api/invoices/{invoiceId}/issue", bearer, null);
                if (issResp is not null && issResp.IsSuccessStatusCode && !string.IsNullOrWhiteSpace(issBody))
                {
                    ParseInvoiceJson(issBody);
                }
                else
                {
                    issueWarning = ExtractUpstreamError(issBody, "Đã tạo bản nháp hóa đơn nhưng chưa ký/gửi CQT tự động.");
                }
            }

            var viewUrl = !string.IsNullOrWhiteSpace(invoiceId) ? $"{urls.Qinvoice}/invoices/{invoiceId}" : $"{urls.Qinvoice}/invoices";
            var pdfUrl = !string.IsNullOrWhiteSpace(invoiceId) ? $"{urls.Qinvoice}/api/invoices/{invoiceId}/pdf?inline=1" : null;

            RecordLog(new IntegrationDispatchLog(
                Guid.NewGuid().ToString("N")[..10],
                "QinvoiceLite",
                dto.SourceSystem ?? "VinaCore",
                dto.SourceRef ?? "",
                invoiceId ?? "",
                $"{series ?? "1C25MQL"}{(number.HasValue ? $" #{number.Value:D8}" : " (Nháp)")} · {dto.BuyerName.Trim()}",
                status ?? "Draft",
                viewUrl,
                ResolveActorEmail(ctx),
                DateTimeOffset.UtcNow));

            return Results.Ok(new
            {
                ok = true,
                targetService = "QinvoiceLite",
                invoiceId,
                series,
                number,
                status,
                authorityCode,
                total,
                warning = issueWarning,
                viewUrl,
                pdfUrl
            });
        });

        // 2. Tạo Hợp đồng điện tử sang MiniContract (POST /api/v1/contracts)
        g.MapPost("/contract/create", async (HttpContext ctx, CrossAppContractReq? dto) =>
        {
            var bearer = ResolveUserBearerToken(ctx);
            if (string.IsNullOrWhiteSpace(bearer))
                return Results.Unauthorized();

            if (dto is null || string.IsNullOrWhiteSpace(dto.Title))
                return Results.BadRequest(new { error = "Vui lòng nhập tiêu đề hợp đồng (title)." });

            if (string.IsNullOrWhiteSpace(dto.PartyBName))
                return Results.BadRequest(new { error = "Vui lòng nhập tên đối tác / khách hàng (partyBName)." });

            var urls = ResolveServiceOrigins();
            var sellerName = string.IsNullOrWhiteSpace(dto.PartyAName)
                ? (ctx.User.FindFirstValue("tenant") ?? "Công ty Cổ phần Công nghệ VinaCore")
                : dto.PartyAName.Trim();

            var contractPayload = new
            {
                title = dto.Title.Trim(),
                contractRefNo = dto.SourceRef?.Trim(),
                value = dto.Value,
                currencyCode = string.IsNullOrWhiteSpace(dto.CurrencyCode) ? "VND" : dto.CurrencyCode.Trim(),
                body = string.IsNullOrWhiteSpace(dto.Body)
                    ? $"Hợp đồng điện tử khởi tạo tự động từ hệ thống {dto.SourceSystem ?? "VinaCore"} (Tham chiếu: {dto.SourceRef ?? "N/A"})."
                    : dto.Body.Trim(),
                note = dto.Note?.Trim(),
                contractDate = DateTime.UtcNow,
                effDateStart = DateTime.UtcNow,
                effDateEnd = DateTime.UtcNow.AddYears(1),
                parties = new object[]
                {
                    new
                    {
                        name = sellerName,
                        customerName = sellerName,
                        taxCode = dto.PartyATaxCode ?? "0100109106",
                        email = ResolveActorEmail(ctx),
                        valContract = dto.Value,
                        role = 0 // PartyA
                    },
                    new
                    {
                        name = dto.PartyBName.Trim(),
                        customerName = dto.PartyBName.Trim(),
                        taxCode = dto.PartyBTaxCode?.Trim(),
                        email = dto.PartyBEmail?.Trim(),
                        phone = dto.PartyBPhone?.Trim(),
                        customerAddress = dto.PartyBAddress?.Trim(),
                        representName = dto.PartyBRepresent?.Trim(),
                        valContract = dto.Value,
                        role = 1 // PartyB
                    }
                }
            };

            var (resp, body) = await SendWithRetryAsync(
                ctx, HttpMethod.Post, $"{urls.Contract}/api/v1/contracts", bearer, contractPayload);

            if (resp is null)
                return Results.Json(new { error = "Không kết nối được hệ thống MiniContract. Vui lòng thử lại sau vài giây." }, statusCode: 502);

            if (!resp.IsSuccessStatusCode)
                return Results.Json(new
                {
                    error = ExtractUpstreamError(body, $"MiniContract trả lỗi HTTP {(int)resp.StatusCode}"),
                    upstreamStatus = (int)resp.StatusCode
                }, statusCode: (int)resp.StatusCode is >= 400 and < 500 ? (int)resp.StatusCode : 502);

            string contractId = "";
            string contractNo = "";
            try
            {
                using var doc = JsonDocument.Parse(body);
                var r = doc.RootElement;
                if (r.TryGetProperty("id", out var idEl)) contractId = idEl.ToString();
                if (r.TryGetProperty("contractNo", out var noEl) && noEl.ValueKind == JsonValueKind.String) contractNo = noEl.GetString() ?? "";
                if (string.IsNullOrWhiteSpace(contractNo) && r.TryGetProperty("code", out var cEl) && cEl.ValueKind == JsonValueKind.String) contractNo = cEl.GetString() ?? "";
            }
            catch { }

            var viewUrl = !string.IsNullOrWhiteSpace(contractId) ? $"{urls.Contract}/contracts/{contractId}" : $"{urls.Contract}/contracts";
            RecordLog(new IntegrationDispatchLog(
                Guid.NewGuid().ToString("N")[..10],
                "MiniContract",
                dto.SourceSystem ?? "VinaCore",
                dto.SourceRef ?? "",
                contractId,
                $"{(string.IsNullOrWhiteSpace(contractNo) ? $"HD#{contractId}" : contractNo)} · {dto.Title.Trim()}",
                "Created",
                viewUrl,
                ResolveActorEmail(ctx),
                DateTimeOffset.UtcNow));

            return Results.Ok(new
            {
                ok = true,
                targetService = "MiniContract",
                contractId,
                contractNo,
                title = dto.Title.Trim(),
                value = dto.Value,
                viewUrl
            });
        });

        // 3. Tạo hồ sơ Ký số đa bên sang MiniSign (POST /api/v1/envelopes)
        g.MapPost("/sign/envelope", async (HttpContext ctx, CrossAppSignReq? dto) =>
        {
            var bearer = ResolveUserBearerToken(ctx);
            if (string.IsNullOrWhiteSpace(bearer))
                return Results.Unauthorized();

            if (dto is null || string.IsNullOrWhiteSpace(dto.DocName))
                return Results.BadRequest(new { error = "Vui lòng nhập tên tài liệu cần ký số (docName)." });

            var urls = ResolveServiceOrigins();
            int? defaultCertId = null;
            var (cResp, cBody) = await SendWithRetryAsync(ctx, HttpMethod.Get, $"{urls.Sign}/api/v1/certs", bearer, null);
            if (cResp is not null && cResp.IsSuccessStatusCode && !string.IsNullOrWhiteSpace(cBody))
            {
                try
                {
                    using var cDoc = JsonDocument.Parse(cBody);
                    if (cDoc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in cDoc.RootElement.EnumerateArray())
                        {
                            var isUsable = el.TryGetProperty("usable", out var uEl) && uEl.ValueKind == JsonValueKind.True;
                            if (el.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var cid) && cid > 0)
                            {
                                if (isUsable) { defaultCertId = cid; break; }
                                defaultCertId ??= cid;
                            }
                        }
                    }
                }
                catch { }
            }

            var signers = (dto.Signers ?? [])
                .Where(s => !string.IsNullOrWhiteSpace(s.SignerName))
                .Select(s => new
                {
                    signerName = s.SignerName.Trim(),
                    signerEmail = s.SignerEmail?.Trim() ?? "",
                    certificateId = (s.CertificateId.HasValue && s.CertificateId.Value > 0) ? s.CertificateId.Value : (defaultCertId ?? 1),
                    roleName = string.IsNullOrWhiteSpace(s.RoleName) ? "Người ký" : s.RoleName.Trim(),
                    authMethod = string.IsNullOrWhiteSpace(s.AuthMethod) ? "OTP" : s.AuthMethod.Trim()
                })
                .ToList();

            if (signers.Count == 0)
            {
                signers.Add(new
                {
                    signerName = ctx.User.FindFirstValue("name") ?? ResolveActorEmail(ctx),
                    signerEmail = ResolveActorEmail(ctx),
                    certificateId = defaultCertId ?? 1,
                    roleName = "Đại diện phê duyệt",
                    authMethod = "OTP"
                });
            }

            var signPayload = new
            {
                docName = dto.DocName.Trim(),
                content = string.IsNullOrWhiteSpace(dto.Content)
                    ? $"Hồ sơ trình ký số từ {dto.SourceSystem ?? "VinaCore"} (Tham chiếu: {dto.SourceRef ?? "N/A"})."
                    : dto.Content.Trim(),
                category = string.IsNullOrWhiteSpace(dto.Category) ? "Chứng từ thương mại" : dto.Category.Trim(),
                routingMode = string.IsNullOrWhiteSpace(dto.RoutingMode) ? "Sequential" : dto.RoutingMode.Trim(),
                slaHours = dto.SlaHours > 0 ? dto.SlaHours : 24,
                isDraft = dto.IsDraft ?? false,
                signers
            };

            var (resp, body) = await SendWithRetryAsync(
                ctx, HttpMethod.Post, $"{urls.Sign}/api/v1/envelopes", bearer, signPayload);

            if (resp is null)
                return Results.Json(new { error = "Không kết nối được hệ thống MiniSign. Vui lòng thử lại sau vài giây." }, statusCode: 502);

            if (!resp.IsSuccessStatusCode)
                return Results.Json(new
                {
                    error = ExtractUpstreamError(body, $"MiniSign trả lỗi HTTP {(int)resp.StatusCode}"),
                    upstreamStatus = (int)resp.StatusCode
                }, statusCode: (int)resp.StatusCode is >= 400 and < 500 ? (int)resp.StatusCode : 502);

            string envelopeId = "";
            string msg = "Đã tạo hồ sơ ký số trên MiniSign.";
            try
            {
                using var doc = JsonDocument.Parse(body);
                var r = doc.RootElement;
                if (r.TryGetProperty("id", out var idEl)) envelopeId = idEl.ToString();
                if (r.TryGetProperty("msg", out var mEl) && mEl.ValueKind == JsonValueKind.String) msg = mEl.GetString() ?? msg;
            }
            catch { }

            var viewUrl = !string.IsNullOrWhiteSpace(envelopeId) ? $"{urls.Sign}/envelopes/{envelopeId}" : $"{urls.Sign}/envelopes";
            RecordLog(new IntegrationDispatchLog(
                Guid.NewGuid().ToString("N")[..10],
                "MiniSign",
                dto.SourceSystem ?? "VinaCore",
                dto.SourceRef ?? "",
                envelopeId,
                dto.DocName.Trim(),
                dto.IsDraft == true ? "Draft" : "PendingSign",
                viewUrl,
                ResolveActorEmail(ctx),
                DateTimeOffset.UtcNow));

            return Results.Ok(new
            {
                ok = true,
                targetService = "MiniSign",
                envelopeId,
                msg,
                viewUrl
            });
        });

        // 4a. Tra cứu hội viên Loyalty từ MiniLoyalty (GET /api/v1/members?q=...)
        g.MapGet("/loyalty/members", async (HttpContext ctx, string? q) =>
        {
            var bearer = ResolveUserBearerToken(ctx);
            if (string.IsNullOrWhiteSpace(bearer))
                return Results.Unauthorized();

            var urls = ResolveServiceOrigins();
            var target = $"{urls.Loyalty}/api/v1/members" + (string.IsNullOrWhiteSpace(q) ? "" : $"?q={Uri.EscapeDataString(q.Trim())}");
            var (resp, body) = await SendWithRetryAsync(ctx, HttpMethod.Get, target, bearer, null);

            if (resp is null)
                return Results.Json(new { error = "Không kết nối được hệ thống MiniLoyalty." }, statusCode: 502);
            if (!resp.IsSuccessStatusCode)
                return Results.Json(new { error = ExtractUpstreamError(body, $"MiniLoyalty trả lỗi HTTP {(int)resp.StatusCode}") }, statusCode: 502);

            return Results.Content(string.IsNullOrWhiteSpace(body) ? "[]" : body, "application/json; charset=utf-8");
        });

        // 4b. Tích điểm Loyalty từ giao dịch mua hàng / dịch vụ sang MiniLoyalty (auto-create member if missing + POST /earn)
        g.MapPost("/loyalty/earn", async (HttpContext ctx, CrossAppLoyaltyEarnReq? dto) =>
        {
            var bearer = ResolveUserBearerToken(ctx);
            if (string.IsNullOrWhiteSpace(bearer))
                return Results.Unauthorized();

            if (dto is null || (dto.Amount <= 0 && dto.Points <= 0))
                return Results.BadRequest(new { error = "Cần giá trị giao dịch (amount > 0) hoặc số điểm cộng (points > 0)." });

            var urls = ResolveServiceOrigins();
            int memberId = dto.MemberId ?? 0;
            string memberName = dto.MemberName?.Trim() ?? "";

            // Resolve or auto-register member by phone/email/name when memberId is not supplied
            if (memberId <= 0)
            {
                var query = !string.IsNullOrWhiteSpace(dto.Phone) ? dto.Phone.Trim()
                    : !string.IsNullOrWhiteSpace(dto.Email) ? dto.Email.Trim()
                    : memberName;

                if (!string.IsNullOrWhiteSpace(query))
                {
                    var (sResp, sBody) = await SendWithRetryAsync(
                        ctx, HttpMethod.Get, $"{urls.Loyalty}/api/v1/members?q={Uri.EscapeDataString(query)}", bearer, null);
                    if (sResp is not null && sResp.IsSuccessStatusCode && !string.IsNullOrWhiteSpace(sBody))
                    {
                        try
                        {
                            using var doc = JsonDocument.Parse(sBody);
                            if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
                            {
                                var first = doc.RootElement[0];
                                if (first.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var foundId))
                                {
                                    memberId = foundId;
                                    if (first.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String)
                                        memberName = nEl.GetString() ?? memberName;
                                }
                            }
                        }
                        catch { }
                    }
                }

                if (memberId <= 0)
                {
                    if (string.IsNullOrWhiteSpace(memberName))
                        return Results.BadRequest(new { error = "Chưa tìm thấy hội viên; vui lòng nhập tên khách hàng (memberName) để tự động đăng ký hội viên." });

                    var (cResp, cBody) = await SendWithRetryAsync(
                        ctx, HttpMethod.Post, $"{urls.Loyalty}/api/v1/members", bearer, new
                        {
                            name = memberName,
                            phone = dto.Phone?.Trim(),
                            email = dto.Email?.Trim()
                        });
                    if (cResp is null || !cResp.IsSuccessStatusCode)
                        return Results.Json(new { error = ExtractUpstreamError(cBody, "Không thể tạo hội viên mới trên MiniLoyalty.") }, statusCode: 502);

                    try
                    {
                        using var doc = JsonDocument.Parse(cBody);
                        if (doc.RootElement.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var newId))
                            memberId = newId;
                    }
                    catch { }
                }
            }

            if (memberId <= 0)
                return Results.BadRequest(new { error = "Không xác định được mã hội viên MiniLoyalty." });

            var earnPayload = new
            {
                amount = dto.Amount,
                points = dto.Points,
                refNo = string.IsNullOrWhiteSpace(dto.SourceRef) ? $"REF-{DateTime.UtcNow:yyyyMMddHHmmss}" : dto.SourceRef.Trim(),
                note = string.IsNullOrWhiteSpace(dto.Note)
                    ? $"Tích điểm tự động từ {dto.SourceSystem ?? "VinaCore"}"
                    : dto.Note.Trim()
            };

            var (eResp, eBody) = await SendWithRetryAsync(
                ctx, HttpMethod.Post, $"{urls.Loyalty}/api/v1/members/{memberId}/earn", bearer, earnPayload);

            if (eResp is null)
                return Results.Json(new { error = "Không kết nối được hệ thống MiniLoyalty." }, statusCode: 502);

            if (!eResp.IsSuccessStatusCode)
                return Results.Json(new
                {
                    error = ExtractUpstreamError(eBody, $"MiniLoyalty trả lỗi HTTP {(int)eResp.StatusCode}"),
                    upstreamStatus = (int)eResp.StatusCode
                }, statusCode: (int)eResp.StatusCode is >= 400 and < 500 ? (int)eResp.StatusCode : 502);

            int pointsEarned = 0;
            int balanceAfter = 0;
            try
            {
                using var doc = JsonDocument.Parse(eBody);
                var r = doc.RootElement;
                if (r.TryGetProperty("points", out var pEl) && pEl.TryGetInt32(out var pv)) pointsEarned = pv;
                if (r.TryGetProperty("balance", out var bEl) && bEl.TryGetInt32(out var bv)) balanceAfter = bv;
            }
            catch { }

            var viewUrl = $"{urls.Loyalty}/members/{memberId}";
            RecordLog(new IntegrationDispatchLog(
                Guid.NewGuid().ToString("N")[..10],
                "MiniLoyalty",
                dto.SourceSystem ?? "VinaCore",
                dto.SourceRef ?? "",
                memberId.ToString(),
                $"{(string.IsNullOrWhiteSpace(memberName) ? $"Hội viên #{memberId}" : memberName)} (+{pointsEarned} điểm -> {balanceAfter})",
                "Earned",
                viewUrl,
                ResolveActorEmail(ctx),
                DateTimeOffset.UtcNow));

            return Results.Ok(new
            {
                ok = true,
                targetService = "MiniLoyalty",
                memberId,
                memberName,
                points = pointsEarned,
                balance = balanceAfter,
                viewUrl
            });
        });

        return app;
    }

    private static (string Qinvoice, string Contract, string Sign, string Loyalty) ResolveServiceOrigins()
    {
        static string Pick(string envName, string fallback)
        {
            var v = Environment.GetEnvironmentVariable(envName);
            return string.IsNullOrWhiteSpace(v) ? fallback : v.Trim().TrimEnd('/');
        }
        return (
            Pick("QINVOICE_ORIGIN", "https://qinvoicelite.onrender.com"),
            Pick("CONTRACT_ORIGIN", "https://minicontract-512u.onrender.com"),
            Pick("SIGN_ORIGIN", "https://minisign.onrender.com"),
            Pick("LOYALTY_ORIGIN", "https://miniloyalty-28im.onrender.com")
        );
    }

    private static string? ResolveUserBearerToken(HttpContext ctx)
    {
        var auth = ctx.Request.Headers.Authorization.FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(auth) && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return auth["Bearer ".Length..].Trim();
        if (ctx.Request.Cookies.TryGetValue("vc_access_token", out var cookieJwt) && !string.IsNullOrWhiteSpace(cookieJwt))
            return cookieJwt.Trim();
        return null;
    }

    private static string ResolveActorEmail(HttpContext ctx) =>
        ctx.User.FindFirstValue(ClaimTypes.Email)
        ?? ctx.User.FindFirstValue("email")
        ?? ctx.User.FindFirstValue("name")
        ?? ctx.User.Identity?.Name
        ?? "system@vinacore.vn";

    private static void RecordLog(IntegrationDispatchLog entry)
    {
        DispatchLogs.Enqueue(entry);
        while (DispatchLogs.Count > MaxLogs)
            DispatchLogs.TryDequeue(out _);
    }

    private static string ExtractUpstreamError(string? body, string fallback)
    {
        if (string.IsNullOrWhiteSpace(body)) return fallback;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var eEl) && eEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(eEl.GetString()))
                return eEl.GetString()!;
            if (doc.RootElement.TryGetProperty("message", out var mEl) && mEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(mEl.GetString()))
                return mEl.GetString()!;
            if (doc.RootElement.TryGetProperty("title", out var tEl) && tEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(tEl.GetString()))
                return tEl.GetString()!;
        }
        catch { }
        return fallback;
    }

    private static async Task<(HttpResponseMessage? Response, string Body)> SendWithRetryAsync(
        HttpContext ctx,
        HttpMethod method,
        string url,
        string bearerToken,
        object? jsonBody)
    {
        var factory = ctx.RequestServices.GetService<IHttpClientFactory>();
        var payloadJson = jsonBody is null ? null : JsonSerializer.Serialize(jsonBody, JsonOpts);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using var client = factory is not null ? factory.CreateClient("VinaSharedIntegrations") : new HttpClient();
                client.Timeout = TimeSpan.FromSeconds(25);
                using var req = new HttpRequestMessage(method, url);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                // Also pass cookie for ASP.NET apps checking vc_access_token
                req.Headers.TryAddWithoutValidation("Cookie", $"vc_access_token={bearerToken}");
                if (payloadJson is not null)
                    req.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");

                var resp = await client.SendAsync(req, ctx.RequestAborted);
                var text = await resp.Content.ReadAsStringAsync(ctx.RequestAborted);
                var code = (int)resp.StatusCode;
                if (code < 500 && code != 429)
                    return (resp, text);
                if (attempt == 1)
                    return (resp, text);
            }
            catch
            {
                if (attempt == 1) return (null, "");
            }
            try { await Task.Delay(800, ctx.RequestAborted); } catch { break; }
        }
        return (null, "");
    }
}

public sealed record IntegrationDispatchLog(
    string DispatchId,
    string TargetService,
    string SourceSystem,
    string SourceRef,
    string TargetId,
    string Summary,
    string Status,
    string ViewUrl,
    string Actor,
    DateTimeOffset CreatedAtUtc);

public sealed class CrossAppInvoiceLineReq
{
    public string Name { get; set; } = "";
    public decimal Quantity { get; set; } = 1;
    public decimal UnitPrice { get; set; }
    public decimal VatRate { get; set; } = 8;
}

public sealed class CrossAppInvoiceReq
{
    public string? SourceSystem { get; set; }
    public string? SourceRef { get; set; }
    public string? Series { get; set; }
    public int InvoiceType { get; set; } = 1;
    public string BuyerName { get; set; } = "";
    public string? BuyerTaxCode { get; set; }
    public bool? HasAuthorityCode { get; set; } = true;
    public bool? AutoIssue { get; set; } = true;
    public List<CrossAppInvoiceLineReq> Lines { get; set; } = [];
}

public sealed class CrossAppContractReq
{
    public string? SourceSystem { get; set; }
    public string? SourceRef { get; set; }
    public string Title { get; set; } = "";
    public decimal Value { get; set; }
    public string? CurrencyCode { get; set; } = "VND";
    public string? Body { get; set; }
    public string? Note { get; set; }
    public string? PartyAName { get; set; }
    public string? PartyATaxCode { get; set; }
    public string PartyBName { get; set; } = "";
    public string? PartyBTaxCode { get; set; }
    public string? PartyBEmail { get; set; }
    public string? PartyBPhone { get; set; }
    public string? PartyBAddress { get; set; }
    public string? PartyBRepresent { get; set; }
}

public sealed class CrossAppSignerReq
{
    public string SignerName { get; set; } = "";
    public string? SignerEmail { get; set; }
    public int? CertificateId { get; set; }
    public string? RoleName { get; set; }
    public string? AuthMethod { get; set; } = "OTP";
}

public sealed class CrossAppSignReq
{
    public string? SourceSystem { get; set; }
    public string? SourceRef { get; set; }
    public string DocName { get; set; } = "";
    public string? Content { get; set; }
    public string? Category { get; set; }
    public string? RoutingMode { get; set; } = "Sequential";
    public int SlaHours { get; set; } = 24;
    public bool? IsDraft { get; set; } = false;
    public List<CrossAppSignerReq> Signers { get; set; } = [];
}

public sealed class CrossAppLoyaltyEarnReq
{
    public string? SourceSystem { get; set; }
    public string? SourceRef { get; set; }
    public int? MemberId { get; set; }
    public string? MemberName { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public decimal Amount { get; set; }
    public int Points { get; set; }
    public string? Note { get; set; }
}
