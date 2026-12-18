using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MiniSign.Services;

namespace MiniSign.Controllers;

[Authorize]
[ApiController]
[Route("api/v1/export")]
public sealed class ExportController(ISignExportService exportService) : ControllerBase
{
    private const string ExcelContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private const string PdfContentType = "application/pdf";

    [HttpGet("sign.xlsx")]
    public async Task<IActionResult> ExportExcel(CancellationToken ct)
    {
        var bytes = await exportService.ExportExcelAsync(ct);
        return File(bytes, ExcelContentType, "minisign-bao-cao-ky-so.xlsx");
    }

    [HttpGet("sign.pdf")]
    public async Task<IActionResult> ExportPdf(CancellationToken ct)
    {
        var bytes = await exportService.ExportInfrastructurePdfAsync(ct);
        Response.Headers["Content-Disposition"] = "inline; filename=\"minisign-ha-tang-ky-so.pdf\"";
        return File(bytes, PdfContentType);
    }

    [HttpGet("envelopes/{id:int}/certificate.pdf")]
    public async Task<IActionResult> ExportEnvelopeCertificate(int id, CancellationToken ct)
    {
        var bytes = await exportService.ExportEnvelopeCertificatePdfAsync(id, ct);
        if (bytes == null) return NotFound(new { error = "Không tìm thấy hồ sơ trình ký." });
        Response.Headers["Content-Disposition"] = $"inline; filename=\"chung-nhan-ky-so-{id}.pdf\"";
        return File(bytes, PdfContentType);
    }

    [HttpGet("bi.xlsx")]
    public async Task<IActionResult> ExportBiExcel(CancellationToken ct)
    {
        var bytes = await exportService.ExportBiExcelAsync(ct);
        return File(bytes, ExcelContentType, $"minisign-sla-bi-{DateTime.UtcNow:yyyyMMdd}.xlsx");
    }

    [HttpGet("bi.pdf")]
    public async Task<IActionResult> ExportBiPdf(CancellationToken ct)
    {
        var bytes = await exportService.ExportBiPdfAsync(ct);
        Response.Headers["Content-Disposition"] = $"inline; filename=\"minisign-sla-bi-{DateTime.UtcNow:yyyyMMdd}.pdf\"";
        return File(bytes, PdfContentType);
    }

    [AllowAnonymous]
    [HttpGet("verify-report.pdf")]
    public async Task<IActionResult> ExportVerifyReport([FromQuery] string? q, [FromQuery] string? hash, [FromQuery] string? code, [FromQuery] string? serial, CancellationToken ct)
    {
        var bytes = await exportService.ExportVerificationPdfAsync(q, hash, code, serial, ct);
        if (bytes == null) return NotFound(new { error = "Không tìm thấy hồ sơ hoặc chứng thư để in phiếu xác thực." });
        Response.Headers["Content-Disposition"] = "inline; filename=\"minisign-xac-thuc.pdf\"";
        return File(bytes, PdfContentType);
    }

    [HttpGet("signgate.xlsx")]
    public async Task<IActionResult> ExportSignGateExcel(CancellationToken ct)
    {
        var bytes = await exportService.ExportSignGateExcelAsync(ct);
        return File(bytes, ExcelContentType, $"minisign-signgate-{DateTime.UtcNow:yyyyMMdd}.xlsx");
    }

    [HttpGet("signgate.pdf")]
    public async Task<IActionResult> ExportSignGatePdf(CancellationToken ct)
    {
        var bytes = await exportService.ExportSignGatePdfAsync(ct);
        Response.Headers["Content-Disposition"] = $"inline; filename=\"minisign-signgate-{DateTime.UtcNow:yyyyMMdd}.pdf\"";
        return File(bytes, PdfContentType);
    }

    [HttpGet("usb-token.xlsx")]
    public async Task<IActionResult> ExportUsbTokenExcel(CancellationToken ct)
    {
        var bytes = await exportService.ExportUsbTokenExcelAsync(ct);
        return File(bytes, ExcelContentType, $"minisign-usb-token-{DateTime.UtcNow:yyyyMMdd}.xlsx");
    }

    [HttpGet("usb-token.pdf")]
    public async Task<IActionResult> ExportUsbTokenPdf(CancellationToken ct)
    {
        var bytes = await exportService.ExportUsbTokenPdfAsync(ct);
        Response.Headers["Content-Disposition"] = $"inline; filename=\"minisign-usb-token-{DateTime.UtcNow:yyyyMMdd}.pdf\"";
        return File(bytes, PdfContentType);
    }

    [HttpPost("table.xlsx")]
    public IActionResult ExportTableExcel([FromBody] TableExportRequest req)
    {
        if (req.Headers == null || req.Headers.Count == 0)
            return BadRequest(new { error = "Cần danh sách cột Headers." });
        var bytes = exportService.ExportTableExcel(req);
        var fname = string.IsNullOrWhiteSpace(req.FileName) ? "minisign-export.xlsx" : EnsureExt(req.FileName, ".xlsx");
        return File(bytes, ExcelContentType, fname);
    }

    [HttpPost("table.pdf")]
    public IActionResult ExportTablePdf([FromBody] TableExportRequest req)
    {
        if (req.Headers == null || req.Headers.Count == 0)
            return BadRequest(new { error = "Cần danh sách cột Headers." });
        var bytes = exportService.ExportTablePdf(req);
        var fname = string.IsNullOrWhiteSpace(req.FileName) ? "minisign-export.pdf" : EnsureExt(req.FileName, ".pdf");
        return File(bytes, PdfContentType, fname);
    }

    private static string EnsureExt(string name, string ext)
        => name.EndsWith(ext, StringComparison.OrdinalIgnoreCase) ? name : name + ext;
}
