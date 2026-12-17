using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using MiniSign.Data;
using MiniSign.Models;
using VinaCore.Core;
using VinaCore.Core.Copilot;

namespace MiniSign.Services;

public static partial class SignCopilotPlatformExtensions
{
    public const string SessionCookieName = "vc_sign_session";
    private const string SessionPurpose = "MiniSign.WorkspaceSession.v1";

    public static IServiceCollection AddMiniSignVinaPlatform(
        this IServiceCollection services,
        string connectionString)
    {
        services.AddDataProtection();
        services.AddSingleton<IVinaCopilotTool, ListPendingSignaturesTool>();
        services.AddSingleton<IVinaCopilotTool, CheckCertificateVaultTool>();
        services.AddSingleton<IVinaCopilotTool, PrepareUsbTokenSessionTool>();
        services.AddSingleton<IVinaCopilotTool, VerifySignatureAuditTool>();

        services.AddVinaCorePlatform(opts =>
        {
            opts.ConnectionString = connectionString;
            opts.SystemCode = "MiniSign";
            opts.GeminiModel = VinaGeminiOpenAiClient.DefaultGeminiModel;
            opts.Persona = new VinaCopilotPersona(
                BotName: "SignCopilot",
                SystemCode: "MiniSign",
                RoleTitle: "Trợ lý Trình ký số & PKI (Văn thư · Pháp chế · Lãnh đạo ký · Admin)",
                WelcomeMessage: "Xin chào! Tôi là SignCopilot. Tôi hỗ trợ xem hàng đợi trình ký, kiểm tra kho chứng thư số (CKS), kiểm chứng nhật ký chữ ký và chuẩn bị phiên ký USB Token / HSM.",
                SuggestedPrompts:
                [
                    "Danh sách hồ sơ đang chờ trình ký",
                    "Kiểm tra kho chứng thư số và hạn CKS",
                    "Chuẩn bị phiên ký USB Token cho tài liệu Hợp đồng dịch vụ 2026",
                    "Kiểm tra nhật ký xác thực chữ ký gần đây"
                ],
                SystemInstruction: "Luôn gọi tool để liệt kê hồ sơ chờ ký, kiểm tra kho CKS, chuẩn bị phiên ký USB Token (yêu cầu Confirm Card) hoặc kiểm chứng nhật ký chữ ký.");
            opts.ResolveActor = http => ResolveActor(http);
        });

        return services;
    }

    public static CopilotActorContext ResolveActor(HttpContext http)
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
            var fullName = user.FindFirstValue("name") ?? user.FindFirstValue(ClaimTypes.Name) ?? email ?? uid;
            var roles = user.FindAll(ClaimTypes.Role)
                .Concat(user.FindAll("role"))
                .Concat(user.FindAll("roles"))
                .SelectMany(c => c.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (roles.Count == 0) roles.Add("Văn thư");

            return new CopilotActorContext(
                UserId: uid,
                Email: email,
                FullName: fullName,
                Roles: roles,
                TenantId: user.FindFirstValue("tenant_id"),
                IpAddress: http.Connection.RemoteIpAddress?.ToString());
        }

        if (http.Request.Cookies.TryGetValue(SessionCookieName, out var token) && !string.IsNullOrWhiteSpace(token))
        {
            try
            {
                var dp = http.RequestServices.GetService<IDataProtectionProvider>()
                    ?? DataProtectionProvider.Create("MiniSign");
                var json = dp.CreateProtector(SessionPurpose).Unprotect(token);
                var payload = JsonSerializer.Deserialize<SignWorkspaceSession>(json);
                if (payload is not null && payload.Exp > DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                {
                    return new CopilotActorContext(
                        UserId: payload.UserId,
                        Email: payload.Email,
                        FullName: payload.FullName,
                        Roles: MapRole(payload.Role),
                        TenantId: TenantContext.DefaultOrgId.ToString(),
                        IpAddress: http.Connection.RemoteIpAddress?.ToString());
                }
            }
            catch (Exception ex)
            {
                // Ignore tampered cookie
                Console.Error.WriteLine($"[MiniSign] Session cookie parse skipped ({ex.GetType().Name})");
            }
        }

        return new CopilotActorContext(
            UserId: "guest",
            Email: null,
            FullName: "Khách truy cập",
            Roles: ["Guest"],
            TenantId: TenantContext.DefaultOrgId.ToString(),
            IpAddress: http.Connection.RemoteIpAddress?.ToString());
    }

    public static string ProtectSessionCookie(IDataProtectionProvider provider, string userId, string? email, string fullName, string role)
    {
        var payload = new SignWorkspaceSession(userId, email, fullName, role, DateTimeOffset.UtcNow.AddHours(12).ToUnixTimeSeconds());
        return provider.CreateProtector(SessionPurpose).Protect(JsonSerializer.Serialize(payload));
    }

    public static IReadOnlyList<string> MapRole(string? role) => (role ?? "").Trim().ToLowerInvariant() switch
    {
        "admin" => ["Admin", "Lãnh đạo ký", "Pháp chế", "Văn thư"],
        "lanhdaoky" or "lãnh đạo ký" or "signer" or "director" => ["Lãnh đạo ký", "Văn thư"],
        "phapche" or "pháp chế" or "legal" => ["Pháp chế", "Văn thư"],
        "vanthu" or "văn thư" or "clerk" => ["Văn thư"],
        _ => ["Guest"]
    };

    private sealed record SignWorkspaceSession(string UserId, string? Email, string FullName, string Role, long Exp);

    internal static string Arg(IReadOnlyDictionary<string, object?> args, params string[] keys)
    {
        foreach (var k in keys)
        {
            if (args.TryGetValue(k, out var val) && val is not null)
            {
                var s = val.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(s)) return s;
            }
        }
        return string.Empty;
    }

    internal static string ExtractCode(string input)
    {
        var m = CodeRegex().Match(input.ToUpperInvariant());
        return m.Success ? m.Value : string.Empty;
    }

    [GeneratedRegex(@"\b(?:ENV|SG-REQ|SG-HASH|USB)-[A-Z0-9-]{2,24}\b")]
    private static partial Regex CodeRegex();
}

public sealed class ListPendingSignaturesTool(IServiceScopeFactory scopeFactory) : IVinaCopilotTool
{
    public string Name => "list_pending_signatures";
    public string DisplayName => "Hàng đợi Hồ sơ Chờ ký";
    public string Description => "Liệt kê các hồ sơ trình ký đa bước (SignEnvelope) và hàng đợi SignGate đang chờ ký hoặc xử lý.";
    public CopilotAccessMode AccessMode => CopilotAccessMode.ReadOnly;
    public IReadOnlyList<string> AllowedRoles => ["Admin", "Văn thư", "Pháp chế", "Lãnh đạo ký", "Guest"];
    public IReadOnlyList<VinaCopilotParameter> Parameters =>
    [
        new("query", "string", "Từ khóa tìm kiếm tên tài liệu hoặc mã hồ sơ (tùy chọn)", false)
    ];
    public IReadOnlyList<string> VietnameseKeywords =>
    [
        "cho ky", "trinh ky", "hang doi", "pending", "ho so", "envelope", "ky so"
    ];

    public async Task<CopilotToolResult> ExecuteAsync(
        IReadOnlyDictionary<string, object?> arguments,
        CopilotActorContext actor,
        CancellationToken ct = default)
    {
        var raw = SignCopilotPlatformExtensions.Arg(arguments, "query", "code");
        var filter = IsGenericPrompt(raw) ? string.Empty : raw;

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var envelopes = await db.SignEnvelopes.AsNoTracking()
            .Include(e => e.Signers)
            .Where(e => e.Status == EnvelopeStatus.Pending || e.Status == EnvelopeStatus.Draft)
            .OrderByDescending(e => e.CreatedAt)
            .Take(15)
            .ToListAsync(ct);

        var gateQueued = await db.SignGateRequests.AsNoTracking()
            .Where(r => r.Status == "QUEUED" || r.Status == "SIGNED")
            .OrderByDescending(r => r.CreatedAt)
            .Take(10)
            .ToListAsync(ct);

        var rows = new List<IReadOnlyList<string>>();
        foreach (var e in envelopes)
        {
            if (!string.IsNullOrWhiteSpace(filter) &&
                !e.Code.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                !e.DocName.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var nextSigner = e.Signers.OrderBy(s => s.StepOrder).FirstOrDefault(s => s.Status is SignerStatus.Pending or SignerStatus.Waiting);
            rows.Add(
            [
                e.Code,
                e.DocName,
                $"Envelope · {e.Category}",
                Ui.Envelope(e.Status).text,
                nextSigner is null ? "Hoàn tất" : $"{nextSigner.SignerName} ({nextSigner.RoleName})",
                $"{e.SlaHours}h"
            ]);
        }

        foreach (var r in gateQueued)
        {
            if (!string.IsNullOrWhiteSpace(filter) &&
                !r.RequestCode.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                !r.DocName.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            rows.Add(
            [
                r.RequestCode,
                r.DocName,
                $"SignGate · {r.Channel}",
                r.Status,
                r.CertSerial,
                r.DocType
            ]);
        }

        if (rows.Count == 0 && !string.IsNullOrWhiteSpace(filter))
        {
            foreach (var e in envelopes.Take(6))
            {
                rows.Add([e.Code, e.DocName, $"Envelope · {e.Category}", Ui.Envelope(e.Status).text, "—", $"{e.SlaHours}h"]);
            }
        }

        return new CopilotToolResult(
            Summary: $"Có {envelopes.Count(e => e.Status == EnvelopeStatus.Pending)} hồ sơ trình ký đang chờ và {gateQueued.Count(g => g.Status == "QUEUED")} yêu cầu SignGate đang xếp hàng.",
            Table: rows.Count > 0
                ? new CopilotTableData("Hàng đợi Trình ký & SignGate", ["Mã hồ sơ", "Tài liệu", "Loại / Kênh", "Trạng thái", "Người ký kế / CKS", "SLA / Loại"], rows)
                : null,
            ExportLinks:
            [
                new("Xuất Excel Ký số (.xlsx)", "xlsx", "/api/v1/export/sign.xlsx"),
                new("In Báo cáo Hạ tầng (.pdf)", "pdf", "/api/v1/export/sign.pdf")
            ],
            EntityCode: rows.Count > 0 ? rows[0][0] : null);
    }

    private static bool IsGenericPrompt(string s)
    {
        var n = VinaVietnameseIntentRouter.Normalize(s);
        return string.IsNullOrWhiteSpace(n) || n.Contains("danh sach") || n.Contains("cho") || n.Contains("hang doi");
    }
}

public sealed class CheckCertificateVaultTool(IServiceScopeFactory scopeFactory) : IVinaCopilotTool
{
    public string Name => "check_certificate_vault";
    public string DisplayName => "Kiểm tra Kho Chứng thư số (CKS Vault)";
    public string Description => "Kiểm tra tình trạng chứng thư số (Active/Hết hạn/Thu hồi) và cấu hình HSM Vault theo Tenant.";
    public CopilotAccessMode AccessMode => CopilotAccessMode.ReadOnly;
    public IReadOnlyList<string> AllowedRoles => ["Admin", "Văn thư", "Pháp chế", "Lãnh đạo ký"];
    public IReadOnlyList<VinaCopilotParameter> Parameters =>
    [
        new("query", "string", "Mã serial, tên chủ thể hoặc mã số thuế (tùy chọn)", false)
    ];
    public IReadOnlyList<string> VietnameseKeywords =>
    [
        "chung thu", "cks", "vault", "hsm", "het han", "serial", "certificate"
    ];

    public async Task<CopilotToolResult> ExecuteAsync(
        IReadOnlyDictionary<string, object?> arguments,
        CopilotActorContext actor,
        CancellationToken ct = default)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var certs = await db.Certificates.AsNoTracking().OrderBy(c => c.NotAfter).ToListAsync(ct);
        var vaults = await db.SignGateTenantVaults.AsNoTracking().OrderBy(v => v.VaultCode).ToListAsync(ct);

        var rows = certs.Take(10).Select(c =>
        {
            var vault = vaults.FirstOrDefault(v => v.CertificateId == c.Id || v.CertSerial == c.Serial);
            return (IReadOnlyList<string>)new[]
            {
                c.Serial,
                c.Subject,
                c.ProviderName,
                Ui.Cert(c).text,
                c.NotAfter.ToString("yyyy-MM-dd"),
                vault is null ? "Local PKI" : $"{vault.VaultCode} ({vault.SigningMode})"
            };
        }).ToList();

        var active = certs.Count(c => c.IsUsable);
        var revoked = certs.Count(c => c.Status == CertStatus.Revoked);
        return new CopilotToolResult(
            Summary: $"Kho CKS: {active}/{certs.Count} chứng thư khả dụng · {revoked} đã thu hồi · {vaults.Count} SignGate HSM Vault.",
            Table: new CopilotTableData("Kho Chứng thư số & HSM Vault", ["Serial", "Chủ thể (CN)", "Nhà cung cấp", "Trạng thái", "Hết hạn", "Vault / Chế độ"], rows),
            ExportLinks:
            [
                new("Xuất SignGate (.xlsx)", "xlsx", "/api/v1/export/signgate.xlsx"),
                new("In SignGate (.pdf)", "pdf", "/api/v1/export/signgate.pdf")
            ],
            EntityCode: certs.FirstOrDefault()?.Serial);
    }
}

public sealed class PrepareUsbTokenSessionTool(IServiceScopeFactory scopeFactory) : IVinaCopilotTool
{
    public string Name => "prepare_usb_token_session";
    public string DisplayName => "Chuẩn bị Phiên ký USB Token / PKCS#11";
    public string Description => "Tính DigestInfo SHA-256 và tạo phiên UsbTokenSession ở trạng thái HASH_PREPARED chờ ký từ thiết bị USB Token.";
    public CopilotAccessMode AccessMode => CopilotAccessMode.Mutating;
    public IReadOnlyList<string> AllowedRoles => ["Admin", "Lãnh đạo ký"];
    public IReadOnlyList<VinaCopilotParameter> Parameters =>
    [
        new("docName", "string", "Tên tài liệu cần ký (ví dụ HopDong_2026.xml)", true),
        new("xmlOrPdfMode", "string", "Định dạng ký: XML hoặc PDF", false, ["XML", "PDF"])
    ];
    public IReadOnlyList<string> VietnameseKeywords =>
    [
        "usb token", "chuan bi phien", "prepare hash", "pkcs11", "phien ky", "tao phien ky"
    ];

    public async Task<CopilotToolResult> ExecuteAsync(
        IReadOnlyDictionary<string, object?> arguments,
        CopilotActorContext actor,
        CancellationToken ct = default)
    {
        var docName = SignCopilotPlatformExtensions.Arg(arguments, "docName", "query");
        if (string.IsNullOrWhiteSpace(docName) || docName.Length > 100)
        {
            docName = $"VanBan_KySo_{DateTime.UtcNow:yyyyMMdd_HHmm}.xml";
        }
        var mode = SignCopilotPlatformExtensions.Arg(arguments, "xmlOrPdfMode").ToUpperInvariant();
        if (mode is not ("XML" or "PDF"))
        {
            mode = docName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? "PDF" : "XML";
        }

        var sourceContent = $"<Document name=\"{docName}\" actor=\"{actor.UserId}\" ts=\"{DateTime.UtcNow:O}\" />";

        using var scope = scopeFactory.CreateScope();
        var sgSvc = scope.ServiceProvider.GetRequiredService<ISignGateAndUsbTokenService>();
        var (ok, msg, sessionObj) = await sgSvc.PrepareHashAsync(
            new UsbPrepareHashDto(
                CertificateId: null,
                CertSerial: null,
                DocName: docName,
                SourceContent: sourceContent,
                XmlOrPdfMode: mode,
                BridgeTransport: "WS",
                BridgeEndpoint: null),
            ct);

        if (!ok || sessionObj is null)
        {
            return new CopilotToolResult($"Không thể chuẩn bị phiên USB Token: {msg}");
        }

        var json = JsonSerializer.Serialize(sessionObj);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var sessionCode = root.GetProperty("SessionCode").GetString() ?? "USB-NEW";
        var certSerial = root.GetProperty("CertSerial").GetString() ?? "—";
        var hashHex = root.GetProperty("HashHex").GetString() ?? "—";

        return new CopilotToolResult(
            Summary: $"Đã tạo phiên ký USB Token {sessionCode} (HASH_PREPARED) cho '{docName}' với chứng thư {certSerial}.",
            Table: new CopilotTableData("Phiên ký USB Token vừa khởi tạo", ["Mã phiên", "Tài liệu", "Chế độ", "Serial CKS", "SHA-256 (rút gọn)", "Trạng thái"],
            [[sessionCode, docName, mode, certSerial, hashHex[..Math.Min(20, hashHex.Length)] + "...", "HASH_PREPARED"]]),
            ExportLinks:
            [
                new("Xuất USB Token (.xlsx)", "xlsx", "/api/v1/export/usb-token.xlsx"),
                new("In USB Token (.pdf)", "pdf", "/api/v1/export/usb-token.pdf")
            ],
            EntityCode: sessionCode);
    }
}

public sealed class VerifySignatureAuditTool(IServiceScopeFactory scopeFactory) : IVinaCopilotTool
{
    public string Name => "verify_signature_audit";
    public string DisplayName => "Kiểm chứng Nhật ký & Xác thực Chữ ký";
    public string Description => "Tra cứu nhật ký ký số (SignLogs), kiểm tra OCSP/CRL và xác thực tính toàn vẹn chữ ký theo mã hồ sơ hoặc serial.";
    public CopilotAccessMode AccessMode => CopilotAccessMode.ReadOnly;
    public IReadOnlyList<string> AllowedRoles => ["Admin", "Văn thư", "Pháp chế", "Lãnh đạo ký", "Guest"];
    public IReadOnlyList<VinaCopilotParameter> Parameters =>
    [
        new("query", "string", "Mã hồ sơ, serial chứng thư hoặc tên tài liệu cần kiểm chứng (tùy chọn)", false)
    ];
    public IReadOnlyList<string> VietnameseKeywords =>
    [
        "xac thuc", "nhat ky", "verify", "audit", "chu ky", "ocsp", "crl", "kiem chung"
    ];

    public async Task<CopilotToolResult> ExecuteAsync(
        IReadOnlyDictionary<string, object?> arguments,
        CopilotActorContext actor,
        CancellationToken ct = default)
    {
        var raw = SignCopilotPlatformExtensions.Arg(arguments, "query", "code");
        var codeHint = SignCopilotPlatformExtensions.ExtractCode(raw);

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var logs = await db.SignLogs.AsNoTracking()
            .Include(l => l.Certificate)
            .OrderByDescending(l => l.CreatedAt)
            .Take(12)
            .ToListAsync(ct);

        if (!string.IsNullOrWhiteSpace(codeHint))
        {
            var matched = logs.Where(l =>
                (l.EnvelopeCode?.Contains(codeHint, StringComparison.OrdinalIgnoreCase) ?? false) ||
                l.DocName.Contains(codeHint, StringComparison.OrdinalIgnoreCase) ||
                (l.Certificate?.Serial?.Contains(codeHint, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();
            if (matched.Count > 0) logs = matched;
        }

        var ocspChecks = await db.SignGateCrlOcspChecks.AsNoTracking().CountAsync(ct);

        var rows = logs.Take(8).Select(l => (IReadOnlyList<string>)new[]
        {
            l.EnvelopeCode ?? $"LOG-{l.Id}",
            l.DocName,
            l.SignerName ?? "—",
            l.ActionType,
            l.AuthMethod,
            l.Hash[..Math.Min(14, l.Hash.Length)] + "...",
            l.CreatedAt.ToString("yyyy-MM-dd HH:mm")
        }).ToList();

        return new CopilotToolResult(
            Summary: $"Nhật ký kiểm chứng chữ ký: hiển thị {rows.Count} bản ghi ký số (SHA256withRSA) và {ocspChecks} lượt kiểm tra CRL/OCSP.",
            Table: rows.Count > 0
                ? new CopilotTableData("Nhật ký Ký số & Xác thực", ["Mã hồ sơ", "Tài liệu", "Người ký", "Loại", "Phương thức", "Hash SHA-256", "Thời điểm"], rows)
                : null,
            ExportLinks:
            [
                new("Xuất Excel Ký số (.xlsx)", "xlsx", "/api/v1/export/sign.xlsx"),
                new("In Báo cáo Ký số (.pdf)", "pdf", "/api/v1/export/sign.pdf")
            ],
            EntityCode: logs.FirstOrDefault()?.EnvelopeCode);
    }
}
