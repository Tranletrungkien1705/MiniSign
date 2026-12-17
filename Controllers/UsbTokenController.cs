using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MiniSign.Services;

namespace MiniSign.Controllers;

[Authorize]
[ApiController]
[Route("api/v1/usb-token")]
[Produces("application/json")]
public sealed class UsbTokenController(ISignGateAndUsbTokenService svc) : ControllerBase
{
    [HttpGet("bridge-spec")]
    public async Task<IActionResult> BridgeSpec(CancellationToken ct = default)
        => Ok(await svc.GetUsbBridgeSpecAsync(ct));

    [HttpPost("check-app")]
    [HttpPost("/Signature/CheckApp")]
    public async Task<IActionResult> CheckApp([FromBody] UsbBridgeAppDto? dto = null, CancellationToken ct = default)
        => Ok(await svc.CheckBridgeAppAsync(dto ?? new UsbBridgeAppDto("DEMO", "1001", "0108998877", "QCONTRACT", null, null), ct));

    [HttpPost("read-cert")]
    [HttpPost("/Signature/GetCertificateInfo")]
    [HttpPost("/Signature/CheckCertificateInfo")]
    public async Task<IActionResult> ReadCert([FromBody] UsbBridgeAppDto? dto = null, CancellationToken ct = default)
    {
        var (ok, msg, cert) = await svc.ReadBridgeCertAsync(dto ?? new UsbBridgeAppDto("DEMO", "1001", "0108998877", "QCONTRACT", null, null), ct);
        return ok ? Ok(cert) : BadRequest(new { Success = false, error = msg, cert });
    }

    [HttpPost("prepare-hash")]
    public async Task<IActionResult> PrepareHash([FromBody] UsbPrepareHashDto dto, CancellationToken ct)
    {
        var (ok, msg, session) = await svc.PrepareHashAsync(dto, ct);
        return ok ? Ok(new { ok, msg, session }) : BadRequest(new { ok = false, error = msg });
    }

    [HttpPost("prepare-digest")]
    public async Task<IActionResult> PrepareDigest([FromBody] UsbPrepareHashDto dto, CancellationToken ct)
    {
        var (ok, msg, session) = await svc.PrepareHashAsync(dto, ct);
        if (!ok || session == null) return BadRequest(new { ok = false, error = msg });
        var hashHex = session.GetType().GetProperty("HashHex")?.GetValue(session)?.ToString() ?? "";
        var digestBase64 = !string.IsNullOrWhiteSpace(hashHex)
            ? Convert.ToBase64String(Convert.FromHexString(hashHex))
            : "";
        return Ok(new
        {
            ok = true,
            msg,
            digestBase64,
            digestAlgorithm = "SHA-256",
            bridgeSignUrl = "http://127.0.0.1:18443/pkcs11/sign",
            session
        });
    }

    [HttpPost("finalize-signature")]
    public async Task<IActionResult> FinalizeSignature([FromBody] UsbFinalizeSignatureDto dto, CancellationToken ct)
    {
        var (ok, msg, session) = await svc.FinalizeSignatureAsync(dto, ct);
        return ok ? Ok(new { ok, msg, session }) : BadRequest(new { ok = false, error = msg });
    }

    [HttpPost("/Signature/SignData")]
    [HttpPost("/Signature/SignPdfDigital")]
    public async Task<IActionResult> LegacyBridgeSignData([FromBody] LegacyESignSignDataDto dto, CancellationToken ct)
    {
        var rawData = dto.Data ?? "";
        if (dto.Type == "0" && TryBase64Decode(rawData, out var decoded))
            rawData = decoded;

        var mode = dto.Type == "3" || Request.Path.Value?.Contains("SignPdf", StringComparison.OrdinalIgnoreCase) == true
            ? "PDF"
            : "XML";
        var prep = await svc.PrepareHashAsync(new UsbPrepareHashDto(
            dto.CertificateId,
            dto.CertSerial,
            string.IsNullOrWhiteSpace(dto.FileName) ? (mode == "PDF" ? "signed-contract.pdf" : "signed-invoice.xml") : dto.FileName,
            string.IsNullOrWhiteSpace(rawData) ? "<Document>MiniSign USB Token Bridge</Document>" : rawData,
            mode,
            "HTTP",
            "http://localhost:19898/api/Signature"), ct);
        if (!prep.ok || prep.session == null)
            return BadRequest(new { Success = false, error = prep.msg });

        var sessionCode = prep.session.GetType().GetProperty("SessionCode")?.GetValue(prep.session)?.ToString() ?? "";
        var fin = await svc.FinalizeSignatureAsync(new UsbFinalizeSignatureDto(sessionCode, null, UseServerFallback: true), ct);
        return fin.ok
            ? Ok(new { Success = true, msg = fin.msg, Data = fin.session })
            : BadRequest(new { Success = false, error = fin.msg });
    }

    [HttpGet("sessions")]
    public async Task<IActionResult> ListSessions([FromQuery] string? q = null, [FromQuery] string? status = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 15, CancellationToken ct = default)
        => Ok(await svc.ListUsbSessionsAsync(q, status, page, pageSize, ct));

    private static bool TryBase64Decode(string s, out string decoded)
    {
        decoded = "";
        if (string.IsNullOrWhiteSpace(s) || s.TrimStart().StartsWith('<')) return false;
        try
        {
            decoded = Encoding.UTF8.GetString(Convert.FromBase64String(s));
            return true;
        }
        catch { return false; }
    }
}

public sealed record LegacyESignSignDataDto(
    string? Type,
    string? Data,
    string? CertSerial,
    int? CertificateId,
    string? FileName,
    string? SolutionCode,
    string? NetworkID);
