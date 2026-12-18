using System.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MiniSign.Data;
using MiniSign.Models;
using MiniSign.Services;
using QRCoder;

namespace MiniSign.Controllers;

/// <summary>
/// API JSON cho Pure React SPA. DTO phẳng. Dashboard cache Redis 30s theo tenant (X-Cache).
/// Cổng ký số: chứng thư RSA (Active/Revoked/Expired) → hồ sơ trình ký đa bước & ký hàng loạt → xác thực công khai & SLA BI.
/// </summary>
[Authorize]
[ApiController]
[Route("api/v1")]
[Produces("application/json")]
public class ApiV1Controller(ISignService svc, ICache cache, ITenantContext tenant, ISigningOrderService? orderSvc = null) : ControllerBase
{
    private ISigningOrderService OrderSvc => orderSvc
        ?? HttpContext?.RequestServices?.GetService<ISigningOrderService>()
        ?? throw new InvalidOperationException("SigningOrderService is not registered.");
    [HttpGet("dashboard")]
    public async Task<IActionResult> Dashboard()
    {
        var key = $"sign:dash:{tenant.OrgId}";
        var hit = await cache.GetAsync<DashDto>(key);
        if (hit != null) { Response.Headers["X-Cache"] = "HIT"; return Ok(hit); }
        var d = await svc.DashboardAsync();
        var dto = new DashDto(d.Certs, d.Active, d.Signs);
        await cache.SetAsync(key, dto, TimeSpan.FromSeconds(30));
        Response.Headers["X-Cache"] = "MISS";
        return Ok(dto);
    }

    // ── Certificates & Revocation / Expiry Monitor ──────────────────────────
    [HttpGet("certs")]
    public async Task<IActionResult> Certs([FromQuery] string? q = null, [FromQuery] int? status = null, [FromQuery] int? expiringDays = null, [FromQuery] int? page = null, [FromQuery] int? pageSize = null)
    {
        var all = (await svc.CertsAsync())
            .Where(c =>
                (string.IsNullOrWhiteSpace(q) || c.Subject.Contains(q, StringComparison.OrdinalIgnoreCase) || c.Serial.Contains(q, StringComparison.OrdinalIgnoreCase) || c.ProviderName.Contains(q, StringComparison.OrdinalIgnoreCase)) &&
                (!status.HasValue || (int)c.Status == status.Value) &&
                (!expiringDays.HasValue || (c.Status == CertStatus.Active && c.DaysUntilExpiry <= expiringDays.Value && c.DaysUntilExpiry >= 0)))
            .Select(c => new
            {
                c.Id, c.Subject, c.Serial, c.ProviderName, c.TaxCode, c.KeySize, c.Algorithm, c.ThumbprintSha256,
                c.NotBefore, c.NotAfter, c.DaysUntilExpiry,
                status = (int)c.Status, statusText = Ui.Cert(c).text, statusCss = Ui.Cert(c).css, usable = c.IsUsable,
                c.RevokedAt, c.RevocationReasonCode, c.RevocationNote,
                sealImageUrl = c.SealImageUrl,
                sealPreviewUrl = !string.IsNullOrWhiteSpace(c.SealImageUrl) ? c.SealImageUrl : $"/api/v1/certs/{c.Id}/seal.svg",
                hasCustomSeal = !string.IsNullOrWhiteSpace(c.SealImageUrl)
            }).ToList();
        return page.HasValue ? Ok(SignService.Paginate(all, page.Value, pageSize ?? 15)) : Ok(all);
    }

    [HttpGet("certs/{id:int}/seal.svg")]
    [Produces("image/svg+xml")]
    public async Task<IActionResult> CertSealSvg(int id)
    {
        var c = await svc.GetCertAsync(id);
        if (c == null) return NotFound();

        var (statusText, statusCss) = Ui.Cert(c);
        var isRevoked = c.Status == CertStatus.Revoked;
        var isWarn = statusCss == "warning";
        var isDanger = statusCss == "danger";
        var accent = isDanger ? "#dc2626" : isWarn ? "#d97706" : "#00703c";
        var stampColor = isRevoked ? "#991b1b" : "#dc2626";
        var badgeBg = isDanger ? "#fef2f2" : isWarn ? "#fffbeb" : "#ecfdf5";
        var badgeBorder = isDanger ? "#fecaca" : isWarn ? "#fde68a" : "#a7f3d0";

        static string Esc(string? s, int maxLen = 58)
        {
            var t = (s ?? "").Trim();
            if (t.Length > maxLen) t = t[..(maxLen - 1)] + "…";
            return SecurityElement.Escape(t) ?? "";
        }

        var subj = Esc(c.Subject, 48);
        var subjLine1 = subj;
        var subjLine2 = "";
        if ((c.Subject ?? "").Trim().Length > 34)
        {
            var raw = (c.Subject ?? "").Trim();
            var splitIdx = raw.LastIndexOf(' ', Math.Min(34, raw.Length - 1));
            if (splitIdx < 14) splitIdx = Math.Min(34, raw.Length);
            subjLine1 = Esc(raw[..splitIdx].Trim(), 38);
            subjLine2 = Esc(raw[splitIdx..].Trim(), 42);
        }

        var prov = Esc(c.ProviderName, 32);
        var tax = Esc(string.IsNullOrWhiteSpace(c.TaxCode) ? "Nội bộ PKI" : $"MST: {c.TaxCode}", 28);
        var serial = Esc(c.Serial, 34);
        var validity = Esc($"{c.NotBefore:dd/MM/yyyy} – {c.NotAfter:dd/MM/yyyy}", 34);
        var stText = Esc(statusText.ToUpperInvariant(), 26);
        var stampLabel = isRevoked ? "ĐÃ THU HỒI" : "ĐÃ KÝ SỐ";
        var providerShort = Esc(c.ProviderName.Split(' ')[0].ToUpperInvariant(), 14);

        var svg = $"""
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 600 240" width="600" height="240" role="img" aria-label="Mẫu con dấu chữ ký số {subj}">
  <defs>
    <linearGradient id="bg" x1="0" y1="0" x2="1" y2="1">
      <stop offset="0%" stop-color="#ffffff"/>
      <stop offset="100%" stop-color="#f8fafc"/>
    </linearGradient>
    <pattern id="grid" width="20" height="20" patternUnits="userSpaceOnUse">
      <path d="M 20 0 L 0 0 0 20" fill="none" stroke="#e2e8f0" stroke-width="0.6" opacity="0.55"/>
    </pattern>
  </defs>
  <rect x="2" y="2" width="596" height="236" rx="16" fill="url(#bg)" stroke="{accent}" stroke-width="2.5"/>
  <rect x="10" y="10" width="580" height="220" rx="11" fill="url(#grid)" stroke="#cbd5e1" stroke-width="1" stroke-dasharray="4 3"/>

  <!-- Official Circular Red Digital Seal Stamp -->
  <g transform="translate(106, 120)">
    <circle cx="0" cy="0" r="76" fill="rgba(220,38,38,0.035)" stroke="{stampColor}" stroke-width="3.2"/>
    <circle cx="0" cy="0" r="68" fill="none" stroke="{stampColor}" stroke-width="1.2" stroke-dasharray="3 2"/>
    <circle cx="0" cy="0" r="46" fill="none" stroke="{stampColor}" stroke-width="1.6"/>
    <text x="0" y="-51" text-anchor="middle" font-family="Be Vietnam Pro, Segoe UI, Arial, sans-serif" font-size="9" font-weight="800" fill="{stampColor}" letter-spacing="1.1">{providerShort}</text>
    <text x="0" y="57" text-anchor="middle" font-family="Be Vietnam Pro, Segoe UI, Arial, sans-serif" font-size="7.8" font-weight="700" fill="{stampColor}" letter-spacing="0.6">RSA-{c.KeySize} · PKI</text>
    <g transform="rotate(-10)">
      <rect x="-54" y="-15" width="108" height="30" rx="5" fill="#ffffff" fill-opacity="0.92" stroke="{stampColor}" stroke-width="2"/>
      <text x="0" y="5" text-anchor="middle" font-family="Be Vietnam Pro, Segoe UI, Arial, sans-serif" font-size="13.5" font-weight="800" fill="{stampColor}" letter-spacing="0.9">{stampLabel}</text>
    </g>
    <text x="0" y="-26" text-anchor="middle" font-family="Segoe UI, Arial, sans-serif" font-size="10.5" fill="{stampColor}">★ ★ ★</text>
    <text x="0" y="30" text-anchor="middle" font-family="JetBrains Mono, Consolas, monospace" font-size="7.2" font-weight="700" fill="{stampColor}">{tax}</text>
  </g>

  <!-- Right Panel: Certificate Specimen Details -->
  <g transform="translate(206, 26)">
    <rect x="0" y="0" width="142" height="24" rx="12" fill="{badgeBg}" stroke="{badgeBorder}" stroke-width="1.2"/>
    <circle cx="14" cy="12" r="4.5" fill="{accent}"/>
    <text x="25" y="16" font-family="Be Vietnam Pro, Segoe UI, Arial, sans-serif" font-size="10.5" font-weight="800" fill="{accent}">{stText}</text>

    <text x="372" y="16" text-anchor="end" font-family="JetBrains Mono, Consolas, monospace" font-size="10.5" font-weight="700" fill="#64748b">MINISIGN CA</text>

    <text x="0" y="46" font-family="Be Vietnam Pro, Segoe UI, Arial, sans-serif" font-size="10" font-weight="700" fill="#64748b" letter-spacing="0.7">CHỨNG THƯ SỐ CHỦ THỂ (CN)</text>
    <text x="0" y="69" font-family="Be Vietnam Pro, Segoe UI, Arial, sans-serif" font-size="16" font-weight="800" fill="#0f172a">{subjLine1}</text>
    {(string.IsNullOrEmpty(subjLine2) ? "" : $"<text x=\"0\" y=\"89\" font-family=\"Be Vietnam Pro, Segoe UI, Arial, sans-serif\" font-size=\"15\" font-weight=\"700\" fill=\"#0f172a\">{subjLine2}</text>")}

    <line x1="0" y1="103" x2="372" y2="103" stroke="#e2e8f0" stroke-width="1"/>

    <text x="0" y="123" font-family="Be Vietnam Pro, Segoe UI, Arial, sans-serif" font-size="11" font-weight="600" fill="#64748b">Nhà cung cấp CA:</text>
    <text x="112" y="123" font-family="Be Vietnam Pro, Segoe UI, Arial, sans-serif" font-size="11.5" font-weight="700" fill="#0f172a">{prov}</text>

    <text x="0" y="144" font-family="Be Vietnam Pro, Segoe UI, Arial, sans-serif" font-size="11" font-weight="600" fill="#64748b">Số Serial CTS:</text>
    <text x="112" y="144" font-family="JetBrains Mono, Consolas, monospace" font-size="11.5" font-weight="700" fill="{accent}">{serial}</text>

    <text x="0" y="165" font-family="Be Vietnam Pro, Segoe UI, Arial, sans-serif" font-size="11" font-weight="600" fill="#64748b">Hiệu lực chứng thư:</text>
    <text x="112" y="165" font-family="JetBrains Mono, Consolas, monospace" font-size="11.5" font-weight="600" fill="#0f172a">{validity}</text>

    <text x="0" y="186" font-family="Be Vietnam Pro, Segoe UI, Arial, sans-serif" font-size="10.5" font-weight="600" fill="#64748b">Thuật toán ký số:</text>
    <text x="112" y="186" font-family="JetBrains Mono, Consolas, monospace" font-size="10.5" font-weight="600" fill="#334155">{Esc(c.Algorithm, 24)} · {c.KeySize}-bit</text>
  </g>
</svg>
""";
        Response.Headers["Cache-Control"] = "no-cache";
        return Content(svg, "image/svg+xml; charset=utf-8");
    }

    [HttpGet("certs/monitor")]
    public async Task<IActionResult> CertMonitor() => Ok(await svc.CertMonitorAsync());

    [HttpPost("certs")]
    public async Task<IActionResult> CreateCert([FromBody] CertReq r)
    {
        if (string.IsNullOrWhiteSpace(r.Subject)) return BadRequest(new { error = "Cần chủ thể (CN)." });
        var (ok, msg, id) = await svc.CreateCertAsync(r.Subject.Trim(), r.Years <= 0 ? 3 : r.Years, r.ProviderName, r.TaxCode, r.KeySize, r.SealImageUrl);
        if (ok) await cache.RemoveByPrefixAsync($"sign:dash:{tenant.OrgId}");
        return ok ? Ok(new { id, msg }) : BadRequest(new { error = msg });
    }

    [HttpPut("certs/{id:int}")]
    public async Task<IActionResult> UpdateCert(int id, [FromBody] CertReq r)
    {
        var (ok, msg) = await svc.UpdateCertAsync(id, r.Subject ?? "", r.ProviderName, r.TaxCode, r.NotAfter, r.SealImageUrl, r.SealImageUrl != null || r.ClearSealImage);
        if (ok) await cache.RemoveByPrefixAsync($"sign:dash:{tenant.OrgId}");
        return ok ? Ok(new { ok, msg }) : BadRequest(new { error = msg });
    }

    [HttpDelete("certs/{id:int}")]
    public async Task<IActionResult> DeleteCert(int id)
    {
        var (ok, msg) = await svc.DeleteCertAsync(id);
        if (ok) await cache.RemoveByPrefixAsync($"sign:dash:{tenant.OrgId}");
        return ok ? Ok(new { ok, msg }) : BadRequest(new { error = msg });
    }

    [HttpPost("certs/{id:int}/revoke")]
    public async Task<IActionResult> Revoke(int id, [FromBody] RevokeReq? r = null)
    {
        var (ok, msg) = await svc.RevokeAsync(id, r?.ReasonCode, r?.Note);
        if (ok) await cache.RemoveByPrefixAsync($"sign:dash:{tenant.OrgId}");
        return ok ? Ok(new { ok, msg }) : BadRequest(new { ok, error = msg });
    }

    [HttpPost("certs/{id:int}/renew")]
    public async Task<IActionResult> RenewCert(int id, [FromBody] RenewReq? r = null)
    {
        var (ok, msg) = await svc.RenewCertAsync(id, r?.Years ?? 1);
        if (ok) await cache.RemoveByPrefixAsync($"sign:dash:{tenant.OrgId}");
        return ok ? Ok(new { ok, msg }) : BadRequest(new { ok, error = msg });
    }

    // ── Quick Sign, Public Verification & SignLogs ──────────────────────────
    [HttpPost("sign")]
    public async Task<IActionResult> Sign([FromBody] SignReq r)
    {
        var res = await svc.SignAsync(r.CertId, r.DocName ?? "document", r.Content ?? "");
        if (res.ok) await cache.RemoveByPrefixAsync($"sign:dash:{tenant.OrgId}");
        return res.ok ? Ok(new { ok = true, res.hash, res.signature, res.serial, res.algo }) : BadRequest(new { ok = false, error = res.msg });
    }

    [HttpPost("verify")]
    public async Task<IActionResult> Verify([FromBody] VerifyReq r)
    {
        var res = await svc.VerifyAsync(r.Serial ?? "", r.Content ?? "", r.Signature ?? "");
        return Ok(new { res.valid, res.msg, res.subject, res.serial, res.signedAt, res.certStatus, res.verdictCode });
    }

    [AllowAnonymous]
    [HttpPost("public/verify")]
    public async Task<IActionResult> VerifyPublic([FromBody] PublicVerifyReq r)
        => Ok(await svc.VerifyPublicAsync(r.Query, r.DocumentHash, r.EnvelopeCode, r.Serial, r.Content, r.Signature));

    [AllowAnonymous]
    [HttpGet("public/qr.svg")]
    [Produces("image/svg+xml")]
    public IActionResult QrSvg([FromQuery] string text)
    {
        using var qrGen = new QRCodeGenerator();
        using var qrData = qrGen.CreateQrCode(string.IsNullOrWhiteSpace(text) ? "MINISIGN" : text, QRCodeGenerator.ECCLevel.M);
        var svg = new SvgQRCode(qrData).GetGraphic(4, "#00703c", "#ffffff", true);
        return Content(svg, "image/svg+xml; charset=utf-8");
    }

    [HttpGet("signlogs")]
    public async Task<IActionResult> SignLogs([FromQuery] int? certId = null, [FromQuery] string? q = null, [FromQuery] int? page = null, [FromQuery] int? pageSize = null)
    {
        var all = (await svc.SignLogsAsync(certId))
            .Where(l => string.IsNullOrWhiteSpace(q) || l.DocName.Contains(q, StringComparison.OrdinalIgnoreCase) || (l.Certificate?.Subject.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) || (l.EnvelopeCode?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) || l.Hash.Contains(q, StringComparison.OrdinalIgnoreCase))
            .Select(l => new
            {
                l.Id, cert = l.Certificate?.Subject, serial = l.Certificate?.Serial,
                l.EnvelopeId, l.EnvelopeCode, l.SignerName, l.ActionType, l.AuthMethod,
                l.DocName, l.Hash, l.Signature, l.ContentLength, l.CreatedAt
            }).ToList();
        return page.HasValue ? Ok(SignService.Paginate(all, page.Value, pageSize ?? 15)) : Ok(all);
    }

    // ── Multi-Signer Envelopes & Bulk Signing ───────────────────────────────
    [HttpGet("envelopes")]
    public async Task<IActionResult> Envelopes([FromQuery] string? q = null, [FromQuery] int? status = null, [FromQuery] int? stage = null, [FromQuery] int? page = null, [FromQuery] int? pageSize = null)
    {
        var all = (await svc.EnvelopesAsync())
            .Where(e =>
                (!status.HasValue || (int)e.Status == status.Value) &&
                (!stage.HasValue || (int)e.WorkflowStage == stage.Value) &&
                (string.IsNullOrWhiteSpace(q) || e.Code.Contains(q, StringComparison.OrdinalIgnoreCase) || e.DocName.Contains(q, StringComparison.OrdinalIgnoreCase) || e.Category.Contains(q, StringComparison.OrdinalIgnoreCase) || e.Signers.Any(s => s.SignerName.Contains(q, StringComparison.OrdinalIgnoreCase))))
            .Select(ToEnvDto).ToList();
        return page.HasValue ? Ok(SignService.Paginate(all, page.Value, pageSize ?? 15)) : Ok(all);
    }

    [HttpGet("envelopes/{id:int}")]
    public async Task<IActionResult> Envelope(int id)
    {
        var e = await svc.GetEnvelopeAsync(id);
        return e == null ? NotFound(new { error = "Không tìm thấy hồ sơ." }) : Ok(ToEnvDto(e));
    }

    [HttpPost("envelopes")]
    public async Task<IActionResult> CreateEnvelope([FromBody] EnvelopeReq r)
    {
        var signers = (r.Signers ?? new()).Select(s => new CreateSignerInput(s.SignerName ?? "", s.SignerEmail ?? "", s.CertificateId, s.RoleName, s.AuthMethod, s.Role, s.RoutingOrder)).ToList();
        var (ok, msg, id) = await svc.CreateEnvelopeAsync(r.DocName ?? "", r.Content ?? "", signers, r.IsDraft, r.Category, r.RoutingMode, r.SlaHours);
        if (ok) await cache.RemoveByPrefixAsync($"sign:dash:{tenant.OrgId}");
        return ok ? Ok(new { id, msg }) : BadRequest(new { error = msg });
    }

    [HttpPut("envelopes/{id:int}")]
    public async Task<IActionResult> UpdateEnvelope(int id, [FromBody] EnvelopeReq r)
    {
        var signers = r.Signers?.Select(s => new CreateSignerInput(s.SignerName ?? "", s.SignerEmail ?? "", s.CertificateId, s.RoleName, s.AuthMethod, s.Role, s.RoutingOrder)).ToList();
        var (ok, msg) = await svc.UpdateEnvelopeAsync(id, r.DocName ?? "", r.Content ?? "", r.Category, r.RoutingMode, r.SlaHours > 0 ? r.SlaHours : null, signers);
        if (ok) await cache.RemoveByPrefixAsync($"sign:dash:{tenant.OrgId}");
        return ok ? Ok(new { ok, msg }) : BadRequest(new { error = msg });
    }

    [HttpDelete("envelopes/{id:int}")]
    public async Task<IActionResult> DeleteEnvelope(int id)
    {
        var (ok, msg) = await svc.DeleteEnvelopeAsync(id);
        if (ok) await cache.RemoveByPrefixAsync($"sign:dash:{tenant.OrgId}");
        return ok ? Ok(new { ok, msg }) : BadRequest(new { error = msg });
    }

    [HttpPost("envelopes/{id:int}/publish")]
    public async Task<IActionResult> PublishEnvelope(int id)
    {
        var (ok, msg) = await svc.PublishEnvelopeAsync(id);
        if (ok) await cache.RemoveByPrefixAsync($"sign:dash:{tenant.OrgId}");
        return ok ? Ok(new { ok, msg }) : BadRequest(new { error = msg });
    }

    [HttpPost("envelopes/{id:int}/remind")]
    public async Task<IActionResult> RemindEnvelope(int id)
    {
        var (ok, msg) = await svc.RemindEnvelopeAsync(id);
        return ok ? Ok(new { ok, msg }) : BadRequest(new { error = msg });
    }

    [HttpPost("envelopes/expire-overdue")]
    public async Task<IActionResult> ExpireOverdue()
    {
        var count = await svc.ExpireOverdueEnvelopesAsync();
        return Ok(new { ok = true, expiredCount = count, msg = $"Đã kiểm tra và chuyển {count} hồ sơ quá hạn SLA sang Expired." });
    }

    [HttpPost("envelopes/bulk-sign")]
    public async Task<IActionResult> BulkSign([FromBody] BulkSignReq r)
    {
        var res = await svc.BulkSignAsync(r.EnvelopeIds ?? new(), r.CertificateId, r.ConfirmPin);
        if (res.SignedCount > 0) await cache.RemoveByPrefixAsync($"sign:dash:{tenant.OrgId}");
        return res.Ok ? Ok(res) : BadRequest(new { ok = false, error = res.Msg, res.SignedCount, res.FailedCount, res.Results });
    }

    [HttpPost("envelopes/{id:int}/signers/{signerId:int}/send-otp")]
    public async Task<IActionResult> SendEnvelopeOtp(int id, int signerId)
    {
        var (ok, msg, _, expiresAt, maskedEmail) = await svc.SendSignerOtpAsync(id, signerId);
        // Never leak raw OTP in HTTP response JSON
        return ok ? Ok(new { ok, msg, otpExpiresAt = expiresAt, maskedEmail }) : BadRequest(new { ok, error = msg });
    }

    [HttpPost("envelopes/{id:int}/signers/{signerId:int}/sign")]
    public async Task<IActionResult> SignEnvelopeStep(int id, int signerId, [FromBody] OtpReq r)
    {
        var (ok, msg) = string.Equals(r.AuthMode, "cert", StringComparison.OrdinalIgnoreCase)
            ? await svc.SignEnvelopeStepWithCertAsync(id, signerId, r.CertificateId, r.ConfirmPin)
            : await svc.SignEnvelopeStepAsync(id, signerId, r.Otp ?? "");
        if (ok) await cache.RemoveByPrefixAsync($"sign:dash:{tenant.OrgId}");
        return ok ? Ok(new { ok, msg }) : BadRequest(new { ok, error = msg });
    }

    [HttpPost("envelopes/{id:int}/signers/{signerId:int}/reject")]
    public async Task<IActionResult> RejectEnvelopeStep(int id, int signerId, [FromBody] RejectReq r)
    {
        var (ok, msg) = await svc.RejectEnvelopeStepAsync(id, signerId, r.Reason);
        return ok ? Ok(new { ok, msg }) : BadRequest(new { ok, error = msg });
    }

    // ── Signing Order, Visual PDF Fields, Templates & Bulk Send, Reminders ──
    [HttpGet("envelopes/{id:int}/routing-order")]
    public async Task<IActionResult> GetRoutingOrder(int id, CancellationToken ct)
    {
        var (ok, msg, data) = await OrderSvc.GetRoutingOrderAsync(id, ct);
        return ok ? Ok(data) : NotFound(new { error = msg });
    }

    [HttpPut("envelopes/{id:int}/routing-order")]
    public async Task<IActionResult> UpdateRoutingOrder(int id, [FromBody] RoutingOrderReq r, CancellationToken ct)
    {
        var recipients = (r.Recipients ?? new())
            .Select(x => new RoutingRecipientInput(x.RecipientId, x.Role, x.RoutingOrder, x.SignerName, x.SignerEmail, x.RoleName, x.CertificateId))
            .ToList();
        var (ok, msg, data) = await OrderSvc.UpdateRoutingOrderAsync(id, r.RoutingMode, recipients, r.AutoRemindHours, ct);
        if (ok) await cache.RemoveByPrefixAsync($"sign:dash:{tenant.OrgId}");
        return ok ? Ok(data) : BadRequest(new { error = msg });
    }

    [HttpGet("envelopes/{id:int}/fields")]
    public async Task<IActionResult> GetEnvelopeFields(int id, CancellationToken ct)
    {
        var (ok, msg, data) = await OrderSvc.GetFieldsAsync(id, ct);
        return ok ? Ok(data) : NotFound(new { error = msg });
    }

    [HttpPut("envelopes/{id:int}/fields")]
    public async Task<IActionResult> SaveEnvelopeFields(int id, [FromBody] SaveEnvelopeFieldsReq r, CancellationToken ct)
    {
        var items = (r.Fields ?? new())
            .Select(f => new EnvelopeFieldInput(
                f.PageNumber > 0 ? f.PageNumber : (f.Page > 0 ? f.Page : 1),
                f.X,
                f.Y,
                f.Width,
                f.Height,
                f.FieldType ?? "Signature",
                f.RecipientId,
                f.Label,
                f.Required ?? true,
                f.SignerName,
                f.SignerRole,
                f.TextValue))
            .ToList();
        var (ok, msg, data) = await OrderSvc.SaveFieldsAsync(id, items, ct);
        return ok ? Ok(data) : BadRequest(new { error = msg });
    }

    [HttpPost("envelopes/{id:int}/remind-pending")]
    public async Task<IActionResult> RemindPending(int id, [FromBody] RemindPendingReq? r = null, CancellationToken ct = default)
    {
        var (ok, msg, data) = await OrderSvc.RemindPendingSignersAsync(id, r?.Channel, r?.Note, ct);
        return ok ? Ok(data) : BadRequest(new { ok = false, error = msg });
    }

    [HttpGet("envelopes/{id:int}/reminders")]
    public async Task<IActionResult> GetEnvelopeReminders(int id, CancellationToken ct)
        => Ok(await OrderSvc.GetRemindersAsync(id, ct));

    [HttpGet("templates")]
    public async Task<IActionResult> GetTemplates(CancellationToken ct)
        => Ok(await OrderSvc.GetTemplatesAsync(ct));

    [HttpPost("templates")]
    public async Task<IActionResult> CreateTemplate([FromBody] CreateTemplateRequest r, CancellationToken ct)
    {
        var (ok, msg, id) = await OrderSvc.CreateTemplateAsync(r, ct);
        return ok ? Ok(new { ok, id, msg }) : BadRequest(new { error = msg });
    }

    [HttpPost("templates/{id:int}/bulk-send")]
    public async Task<IActionResult> BulkSendFromTemplate(int id, [FromBody] BulkSendTemplateRequest r, CancellationToken ct)
    {
        var (ok, msg, data) = await OrderSvc.BulkSendFromTemplateAsync(id, r, ct);
        if (ok) await cache.RemoveByPrefixAsync($"sign:dash:{tenant.OrgId}");
        return ok ? Ok(data) : BadRequest(new { ok = false, error = msg });
    }

    [HttpGet("templates/bulk-batches")]
    public async Task<IActionResult> GetBulkBatches(CancellationToken ct)
        => Ok(await OrderSvc.GetBulkBatchesAsync(ct));

    // ── Signer Contacts Master CRUD ─────────────────────────────────────────
    [HttpGet("contacts")]
    public async Task<IActionResult> Contacts([FromQuery] string? q = null, [FromQuery] string? group = null, [FromQuery] int? page = null, [FromQuery] int? pageSize = null)
    {
        var all = (await svc.ContactsAsync())
            .Where(c =>
                (string.IsNullOrWhiteSpace(group) || string.Equals(c.ContactGroup, group, StringComparison.OrdinalIgnoreCase)) &&
                (string.IsNullOrWhiteSpace(q) || c.FullName.Contains(q, StringComparison.OrdinalIgnoreCase) || c.Email.Contains(q, StringComparison.OrdinalIgnoreCase) || c.ContactCode.Contains(q, StringComparison.OrdinalIgnoreCase) || (c.CompanyName?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)))
            .Select(c => new
            {
                c.Id, c.ContactCode, c.FullName, c.Email, c.PhoneNumber, c.CompanyName, c.TaxCode,
                c.JobTitle, c.ContactGroup, c.DefaultAuthMethod, c.DefaultCertificateId, c.IsActive, c.CreatedAt
            }).ToList();
        return page.HasValue ? Ok(SignService.Paginate(all, page.Value, pageSize ?? 15)) : Ok(all);
    }

    [HttpPost("contacts")]
    public async Task<IActionResult> CreateContact([FromBody] ContactReq r)
    {
        var (ok, msg, id) = await svc.CreateContactAsync(new SignerContact
        {
            ContactCode = r.ContactCode ?? "",
            FullName = r.FullName ?? "",
            Email = r.Email ?? "",
            PhoneNumber = r.PhoneNumber,
            CompanyName = r.CompanyName,
            TaxCode = r.TaxCode,
            JobTitle = r.JobTitle,
            ContactGroup = r.ContactGroup ?? "Nội bộ",
            DefaultAuthMethod = r.DefaultAuthMethod ?? "EmailOTP",
            DefaultCertificateId = r.DefaultCertificateId,
            IsActive = r.IsActive
        });
        return ok ? Ok(new { ok, msg, id }) : BadRequest(new { error = msg });
    }

    [HttpPut("contacts/{id:int}")]
    public async Task<IActionResult> UpdateContact(int id, [FromBody] ContactReq r)
    {
        var (ok, msg) = await svc.UpdateContactAsync(id, new SignerContact
        {
            FullName = r.FullName ?? "",
            Email = r.Email ?? "",
            PhoneNumber = r.PhoneNumber,
            CompanyName = r.CompanyName,
            TaxCode = r.TaxCode,
            JobTitle = r.JobTitle,
            ContactGroup = r.ContactGroup ?? "Nội bộ",
            DefaultAuthMethod = r.DefaultAuthMethod ?? "EmailOTP",
            DefaultCertificateId = r.DefaultCertificateId,
            IsActive = r.IsActive
        });
        return ok ? Ok(new { ok, msg }) : BadRequest(new { error = msg });
    }

    [HttpDelete("contacts/{id:int}")]
    public async Task<IActionResult> DeleteContact(int id)
    {
        var (ok, msg) = await svc.DeleteContactAsync(id);
        return ok ? Ok(new { ok, msg }) : BadRequest(new { error = msg });
    }

    // ── Orgs & Multi-Tenant Switcher ────────────────────────────────────────
    [HttpGet("orgs")]
    public async Task<IActionResult> Orgs([FromQuery] string? q = null, [FromQuery] int? page = null, [FromQuery] int? pageSize = null)
    {
        var all = (await svc.OrgsAsync())
            .Where(o => string.IsNullOrWhiteSpace(q) || o.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || o.Code.Contains(q, StringComparison.OrdinalIgnoreCase) || (o.TaxCode?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false))
            .Select(o => new
            {
                o.Id, o.Code, o.Name, o.TaxCode, o.LegalRepresentative, o.Address, o.WebhookUrl, o.OtpChannel,
                apiKeyMasked = MaskKey(o.ApiKey), o.IsActive, o.CreatedAt, current = o.Id == tenant.OrgId
            }).ToList();
        return page.HasValue ? Ok(SignService.Paginate(all, page.Value, pageSize ?? 15)) : Ok(new { currentOrgId = tenant.OrgId, items = all });
    }

    [HttpPost("orgs")]
    public async Task<IActionResult> CreateOrg([FromBody] OrgReq r)
    {
        var (ok, msg, org) = await svc.CreateOrgAsync(new Org
        {
            Code = r.Code ?? "", Name = r.Name ?? "", TaxCode = r.TaxCode,
            LegalRepresentative = r.LegalRepresentative, Address = r.Address,
            WebhookUrl = r.WebhookUrl, OtpChannel = r.OtpChannel ?? "Email", IsActive = r.IsActive
        });
        return ok ? Ok(new { ok, msg, id = org!.Id, apiKeyMasked = MaskKey(org.ApiKey) }) : BadRequest(new { error = msg });
    }

    [HttpPut("orgs/{id:guid}")]
    public async Task<IActionResult> UpdateOrg(Guid id, [FromBody] OrgReq r)
    {
        var (ok, msg, org) = await svc.UpdateOrgAsync(id, new Org
        {
            Code = r.Code ?? "", Name = r.Name ?? "", TaxCode = r.TaxCode,
            LegalRepresentative = r.LegalRepresentative, Address = r.Address,
            WebhookUrl = r.WebhookUrl, OtpChannel = r.OtpChannel ?? "Email", IsActive = r.IsActive
        });
        return ok ? Ok(new { ok, msg, id = org!.Id }) : BadRequest(new { error = msg });
    }

    [HttpDelete("orgs/{id:guid}")]
    public async Task<IActionResult> DeleteOrg(Guid id)
    {
        var (ok, msg) = await svc.DeleteOrgAsync(id);
        return ok ? Ok(new { ok, msg }) : BadRequest(new { error = msg });
    }

    [HttpPost("orgs/{id:guid}/switch")]
    public async Task<IActionResult> SwitchOrg(Guid id)
    {
        var org = (await svc.OrgsAsync()).FirstOrDefault(o => o.Id == id && o.IsActive);
        if (org == null) return NotFound(new { error = "Không tìm thấy tổ chức hoặc tổ chức đang tạm khóa." });
        var opts = new CookieOptions { IsEssential = true, HttpOnly = false, SameSite = SameSiteMode.Lax, Path = "/", Expires = DateTimeOffset.UtcNow.AddDays(30) };
        Response.Cookies.Append(TenantContext.CookieName, org.ApiKey, opts);
        Response.Cookies.Append("org_name", org.Name, opts);
        return Ok(new { ok = true, msg = $"Đã chuyển sang {org.Name}.", orgId = org.Id, orgName = org.Name });
    }

    [HttpPost("orgs/{id:guid}/rotate-key")]
    public async Task<IActionResult> RotateOrgKey(Guid id)
    {
        var (ok, msg, org) = await svc.RotateOrgKeyAsync(id);
        return ok ? Ok(new { ok, msg, apiKey = org!.ApiKey, apiKeyMasked = MaskKey(org.ApiKey) }) : BadRequest(new { error = msg });
    }

    // ── Signing Turnaround SLA BI Report ────────────────────────────────────
    [HttpGet("reports/sign-bi")]
    public async Task<IActionResult> SignBi() => Ok(await svc.SigningSlaBiAsync());

    private static string MaskKey(string key) => string.IsNullOrEmpty(key) ? "" : key.Length <= 8 ? "****" : $"{key[..6]}****{key[^4..]}";

    private static object ToEnvDto(SignEnvelope e) => new
    {
        e.Id, e.Code, e.DocName, e.Category, e.RoutingMode, e.Content, e.ContentHash,
        status = (int)e.Status, statusText = Ui.Envelope(e.Status).text, statusCss = Ui.Envelope(e.Status).css,
        workflowStage = (int)e.WorkflowStage, workflowStageText = Ui.Stage(e.WorkflowStage).text, workflowStageCss = Ui.Stage(e.WorkflowStage).css,
        e.SlaHours, e.AutoRemindHours, e.TemplateId, e.BulkSendBatchId, e.CreatedAt, e.SentAt, e.ExpiresAt, e.CompletedAt, e.DeclinedAt, e.DeclineReason,
        signers = e.Signers.OrderBy(s => s.RoutingOrder > 0 ? s.RoutingOrder : s.StepOrder).ThenBy(s => s.StepOrder).Select(s => new
        {
            s.Id, s.StepOrder, routingOrder = s.RoutingOrder > 0 ? s.RoutingOrder : s.StepOrder,
            role = string.IsNullOrWhiteSpace(s.Role) ? SigningOrderService.NormalizeRecipientRole(null, s.RoleName) : s.Role,
            s.SignerName, s.SignerEmail, s.RoleName, s.AuthMethod, s.CertificateId,
            certSubject = s.Certificate?.Subject, certSerial = s.Certificate?.Serial,
            hasActiveOtp = !string.IsNullOrEmpty(s.OtpCode) && (!s.OtpExpiresAt.HasValue || s.OtpExpiresAt.Value > DateTime.UtcNow),
            otpExpiresAt = s.OtpExpiresAt,
            status = (int)s.Status, statusText = Ui.Signer(s.Status).text, statusCss = Ui.Signer(s.Status).css,
            s.Signature, s.ActivatedAt, s.SignedAt, s.LastRemindedAt,
            lastRemindedAtUtc = s.LastRemindedAtUtc ?? s.LastRemindedAt,
            s.ReminderCount, s.RejectReason
        })
    };
}

public record DashDto(int Certs, int Active, int Signs);

public class CertReq { public string Subject { get; set; } = ""; public int Years { get; set; } = 3; public string? ProviderName { get; set; } public string? TaxCode { get; set; } public int KeySize { get; set; } = 2048; public DateTime? NotAfter { get; set; } public string? SealImageUrl { get; set; } public bool ClearSealImage { get; set; } }
public class RevokeReq { public string? ReasonCode { get; set; } public string? Note { get; set; } }
public class RenewReq { public int Years { get; set; } = 1; }
public class SignReq { public int CertId { get; set; } public string? DocName { get; set; } public string? Content { get; set; } }
public class VerifyReq { public string? Serial { get; set; } public string? Content { get; set; } public string? Signature { get; set; } }
public class PublicVerifyReq { public string? Query { get; set; } public string? DocumentHash { get; set; } public string? EnvelopeCode { get; set; } public string? Serial { get; set; } public string? Content { get; set; } public string? Signature { get; set; } }
public class EnvelopeSignerReq { public string? SignerName { get; set; } public string? SignerEmail { get; set; } public int CertificateId { get; set; } public string? RoleName { get; set; } public string? AuthMethod { get; set; } public string? Role { get; set; } public int? RoutingOrder { get; set; } }
public class EnvelopeReq { public string? DocName { get; set; } public string? Content { get; set; } public bool IsDraft { get; set; } public string? Category { get; set; } public string? RoutingMode { get; set; } public int SlaHours { get; set; } = 72; public List<EnvelopeSignerReq>? Signers { get; set; } }
public class RoutingRecipientReq { public int RecipientId { get; set; } public string? Role { get; set; } public int RoutingOrder { get; set; } = 1; public string? SignerName { get; set; } public string? SignerEmail { get; set; } public string? RoleName { get; set; } public int? CertificateId { get; set; } }
public class RoutingOrderReq { public string? RoutingMode { get; set; } public int? AutoRemindHours { get; set; } public List<RoutingRecipientReq>? Recipients { get; set; } }
public class EnvelopeFieldReq { public int PageNumber { get; set; } = 1; public int Page { get; set; } public double X { get; set; } public double Y { get; set; } public double Width { get; set; } = 176; public double Height { get; set; } = 68; public string? FieldType { get; set; } public string? RecipientId { get; set; } public string? Label { get; set; } public bool? Required { get; set; } = true; public string? SignerName { get; set; } public string? SignerRole { get; set; } public string? TextValue { get; set; } }
public class SaveEnvelopeFieldsReq { public List<EnvelopeFieldReq>? Fields { get; set; } }
public class RemindPendingReq { public string? Channel { get; set; } public string? Note { get; set; } }
public class OtpReq { public string? Otp { get; set; } public string? AuthMode { get; set; } public int? CertificateId { get; set; } public string? ConfirmPin { get; set; } }
public class RejectReq { public string? Reason { get; set; } }
public class BulkSignReq { public List<int>? EnvelopeIds { get; set; } public int CertificateId { get; set; } public string? ConfirmPin { get; set; } }
public class ContactReq { public string? ContactCode { get; set; } public string? FullName { get; set; } public string? Email { get; set; } public string? PhoneNumber { get; set; } public string? CompanyName { get; set; } public string? TaxCode { get; set; } public string? JobTitle { get; set; } public string? ContactGroup { get; set; } public string? DefaultAuthMethod { get; set; } public int? DefaultCertificateId { get; set; } public bool IsActive { get; set; } = true; }
public class OrgReq { public string? Code { get; set; } public string? Name { get; set; } public string? TaxCode { get; set; } public string? LegalRepresentative { get; set; } public string? Address { get; set; } public string? WebhookUrl { get; set; } public string? OtpChannel { get; set; } public bool IsActive { get; set; } = true; }
