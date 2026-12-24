using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MiniSign.Data;
using MiniSign.Models;

namespace MiniSign.Controllers;

public record MediaBundleReq(string? Scope, string? Images, string? Videos, string? Pdfs);

/// <summary>Trước đây đường dẫn tệp chỉ nằm trong trình duyệt nên máy khác không thấy.</summary>
[Authorize]
[ApiController]
[Route("api/v1/media-bundles")]
public sealed class MediaBundlesController(AppDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] string scope, CancellationToken ct = default)
    {
        var x = await db.SignMediaBundles.AsNoTracking().FirstOrDefaultAsync(b => b.Scope == scope, ct);
        return Ok(new { found = x != null, images = x?.Images ?? "", videos = x?.Videos ?? "", pdfs = x?.Pdfs ?? "" });
    }

    [HttpPut]
    public async Task<IActionResult> Save([FromBody] MediaBundleReq r, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(r.Scope) || r.Scope.Length > 300) return BadRequest(new { error = "Thiếu mã bản ghi cần gắn tệp." });
        if ((r.Images + r.Videos + r.Pdfs).Contains("javascript:", StringComparison.OrdinalIgnoreCase)) return BadRequest(new { error = "Đường dẫn tệp không hợp lệ." });
        var row = await db.SignMediaBundles.FirstOrDefaultAsync(b => b.Scope == r.Scope, ct);
        if (row == null) db.SignMediaBundles.Add(row = new SignMediaBundle { Scope = r.Scope });
        (row.Images, row.Videos, row.Pdfs) = (r.Images ?? "", r.Videos ?? "", r.Pdfs ?? "");
        await db.SaveChangesAsync(ct);
        return Ok(new { ok = true });
    }
}
