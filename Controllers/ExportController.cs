using Microsoft.AspNetCore.Mvc;
using MiniSign.Services;

namespace MiniSign.Controllers;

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
}
