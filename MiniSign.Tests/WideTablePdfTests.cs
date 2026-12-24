using MiniSign.Services;
using Xunit;

namespace MiniSign.Tests;

public sealed class WideTablePdfTests
{
    [Theory]
    [InlineData(24)]
    [InlineData(50)]
    public void Bang_nhieu_cot_van_xuat_duoc_pdf(int columns)
    {
        var headers = Enumerable.Range(1, columns).Select(i => i == 1 ? "1" : new string('a', 60)).ToList();
        var rows = new List<List<object?>> { headers.Select(h => (object?)h).ToList() };
        var widths = headers.Select(h => (double)h.Length).ToList();
        var bytes = new SignExportService(null!, null!).ExportTablePdf(new TableExportRequest("Bảng rộng", null, null, headers, rows, widths));
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
    }
}
