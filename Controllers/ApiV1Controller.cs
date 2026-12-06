using Microsoft.AspNetCore.Mvc;
using MiniSign.Data;
using MiniSign.Models;
using MiniSign.Services;

namespace MiniSign.Controllers;

/// <summary>
/// API JSON cho SPA React. DTO phẳng. Dashboard cache Redis 30s theo tenant (X-Cache).
/// Cổng ký số: chứng thư RSA (Active/Revoked/Expired) → ký tài liệu (SHA256withRSA) → xác thực chữ ký công khai theo serial.
/// </summary>
[ApiController]
[Route("api/v1")]
[Produces("application/json")]
public class ApiV1Controller(ISignService svc, ICache cache, ITenantContext tenant) : ControllerBase
{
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

    [HttpGet("certs")]
    public async Task<IActionResult> Certs()
        => Ok((await svc.CertsAsync()).Select(c => new
        {
            c.Id, c.Subject, c.Serial, c.Algorithm, c.NotBefore, c.NotAfter,
            status = (int)c.Status, statusText = Ui.Cert(c).text, statusCss = Ui.Cert(c).css, usable = c.IsUsable
        }));

    [HttpPost("certs")]
    public async Task<IActionResult> CreateCert([FromBody] CertReq r)
    {
        if (string.IsNullOrWhiteSpace(r.Subject)) return BadRequest(new { error = "Cần chủ thể (CN)." });
        var (ok, msg, id) = await svc.CreateCertAsync(r.Subject.Trim(), r.Years <= 0 ? 3 : r.Years);
        if (ok) await cache.RemoveByPrefixAsync($"sign:dash:{tenant.OrgId}");
        return ok ? Ok(new { id }) : BadRequest(new { error = msg });
    }

    [HttpPost("certs/{id:int}/revoke")]
    public async Task<IActionResult> Revoke(int id)
    {
        var (ok, msg) = await svc.RevokeAsync(id);
        if (ok) await cache.RemoveByPrefixAsync($"sign:dash:{tenant.OrgId}");
        return ok ? Ok(new { ok, msg }) : BadRequest(new { ok, error = msg });
    }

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
        return Ok(new { res.valid, res.msg, res.subject, res.serial, res.signedAt, res.certStatus });
    }

    [HttpGet("signlogs")]
    public async Task<IActionResult> SignLogs([FromQuery] int? certId)
        => Ok((await svc.SignLogsAsync(certId)).Select(l => new { l.Id, cert = l.Certificate?.Subject, serial = l.Certificate?.Serial, l.DocName, l.Hash, l.Signature, l.ContentLength, l.CreatedAt }));

    [HttpGet("envelopes")]
    public async Task<IActionResult> Envelopes()
        => Ok((await svc.EnvelopesAsync()).Select(ToEnvDto));

    [HttpGet("envelopes/{id:int}")]
    public async Task<IActionResult> Envelope(int id)
    {
        var e = await svc.GetEnvelopeAsync(id);
        return e == null ? NotFound(new { error = "Không tìm thấy hồ sơ." }) : Ok(ToEnvDto(e));
    }

    [HttpPost("envelopes")]
    public async Task<IActionResult> CreateEnvelope([FromBody] EnvelopeReq r)
    {
        var signers = (r.Signers ?? new()).Select(s => new CreateSignerInput(s.SignerName ?? "", s.SignerEmail ?? "", s.CertificateId)).ToList();
        var (ok, msg, id) = await svc.CreateEnvelopeAsync(r.DocName ?? "", r.Content ?? "", signers);
        if (ok) await cache.RemoveByPrefixAsync($"sign:dash:{tenant.OrgId}");
        return ok ? Ok(new { id, msg }) : BadRequest(new { error = msg });
    }

    [HttpPost("envelopes/{id:int}/signers/{signerId:int}/send-otp")]
    public async Task<IActionResult> SendEnvelopeOtp(int id, int signerId)
    {
        var (ok, msg, otp, expiresAt, maskedEmail) = await svc.SendSignerOtpAsync(id, signerId);
        return ok ? Ok(new { ok, msg, otp, otpExpiresAt = expiresAt, maskedEmail }) : BadRequest(new { ok, error = msg });
    }

    [HttpPost("envelopes/{id:int}/signers/{signerId:int}/sign")]
    public async Task<IActionResult> SignEnvelopeStep(int id, int signerId, [FromBody] OtpReq r)
    {
        var (ok, msg) = await svc.SignEnvelopeStepAsync(id, signerId, r.Otp ?? "");
        if (ok) await cache.RemoveByPrefixAsync($"sign:dash:{tenant.OrgId}");
        return ok ? Ok(new { ok, msg }) : BadRequest(new { ok, error = msg });
    }

    [HttpPost("envelopes/{id:int}/signers/{signerId:int}/reject")]
    public async Task<IActionResult> RejectEnvelopeStep(int id, int signerId, [FromBody] RejectReq r)
    {
        var (ok, msg) = await svc.RejectEnvelopeStepAsync(id, signerId, r.Reason);
        return ok ? Ok(new { ok, msg }) : BadRequest(new { ok, error = msg });
    }

    private static object ToEnvDto(SignEnvelope e) => new
    {
        e.Id, e.Code, e.DocName, e.Content, e.ContentHash,
        status = (int)e.Status, statusText = Ui.Envelope(e.Status).text, statusCss = Ui.Envelope(e.Status).css,
        e.CreatedAt, e.CompletedAt,
        signers = e.Signers.OrderBy(s => s.StepOrder).Select(s => new
        {
            s.Id, s.StepOrder, s.SignerName, s.SignerEmail, s.CertificateId,
            certSubject = s.Certificate?.Subject, certSerial = s.Certificate?.Serial,
            hasActiveOtp = !string.IsNullOrEmpty(s.OtpCode) && (!s.OtpExpiresAt.HasValue || s.OtpExpiresAt.Value > DateTime.UtcNow),
            otpExpiresAt = s.OtpExpiresAt,
            status = (int)s.Status, statusText = Ui.Signer(s.Status).text, statusCss = Ui.Signer(s.Status).css,
            s.Signature, s.SignedAt, s.RejectReason
        })
    };
}

public record DashDto(int Certs, int Active, int Signs);

public class CertReq { public string Subject { get; set; } = ""; public int Years { get; set; } }
public class SignReq { public int CertId { get; set; } public string? DocName { get; set; } public string? Content { get; set; } }
public class VerifyReq { public string? Serial { get; set; } public string? Content { get; set; } public string? Signature { get; set; } }
public class EnvelopeSignerReq { public string? SignerName { get; set; } public string? SignerEmail { get; set; } public int CertificateId { get; set; } }
public class EnvelopeReq { public string? DocName { get; set; } public string? Content { get; set; } public List<EnvelopeSignerReq>? Signers { get; set; } }
public class OtpReq { public string? Otp { get; set; } }
public class RejectReq { public string? Reason { get; set; } }
