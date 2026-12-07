using System.Text;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniSign.Controllers;
using MiniSign.Data;
using MiniSign.Services;
using Xunit;

namespace MiniSign.Tests;

public class SignExportTests
{
    private static async Task<(AppDbContext db, ExportController ctrl, SqliteConnection conn)> NewExportContextAsync()
    {
        var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        var opt = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(conn).Options;
        var tenant = new TenantContext { OrgId = TenantContext.DefaultOrgId };
        var db = new AppDbContext(opt, tenant);
        await Seeder.SeedAsync(db);

        var exportService = new SignExportService(db, tenant);
        var ctrl = new ExportController(exportService)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };
        return (db, ctrl, conn);
    }

    [Fact]
    public async Task ExportExcel_ReturnsValidXlsx_WithMagicBytesAndSheets()
    {
        var (db, ctrl, conn) = await NewExportContextAsync();
        using (conn)
        {
            var result = await ctrl.ExportExcel(CancellationToken.None);
            var file = Assert.IsType<FileContentResult>(result);
            Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", file.ContentType);

            var bytes = file.FileContents;
            Assert.True(bytes.Length > 1000);
            Assert.Equal((byte)'P', bytes[0]);
            Assert.Equal((byte)'K', bytes[1]);
            Assert.Equal(0x03, bytes[2]);
            Assert.Equal(0x04, bytes[3]);

            using var ms = new MemoryStream(bytes);
            using var wb = new XLWorkbook(ms);
            Assert.Equal(3, wb.Worksheets.Count);
            Assert.True(wb.Worksheets.Contains("Hồ sơ trình ký"));
            Assert.True(wb.Worksheets.Contains("Chứng thư số"));
            Assert.True(wb.Worksheets.Contains("Nhật ký ký số"));

            var envSheet = wb.Worksheet("Hồ sơ trình ký");
            Assert.Equal(1, envSheet.SheetView.SplitRow);
            Assert.Equal(XLColor.FromHtml("#0F766E"), envSheet.Cell(1, 1).Style.Fill.BackgroundColor);
            Assert.Equal(XLColor.White, envSheet.Cell(1, 1).Style.Font.FontColor);
            Assert.True(envSheet.Cell(1, 1).Style.Font.Bold);
            Assert.False(string.IsNullOrWhiteSpace(envSheet.Cell(2, 1).GetString()));

            var certSheet = wb.Worksheet("Chứng thư số");
            Assert.True(certSheet.RowsUsed().Count() >= await db.Certificates.CountAsync() + 1);
        }
    }

    [Fact]
    public async Task ExportPdf_ReturnsValidPdf_WithMagicBytes()
    {
        var (_, ctrl, conn) = await NewExportContextAsync();
        using (conn)
        {
            var result = await ctrl.ExportPdf(CancellationToken.None);
            var file = Assert.IsType<FileContentResult>(result);
            Assert.Equal("application/pdf", file.ContentType);

            var bytes = file.FileContents;
            Assert.True(bytes.Length > 1000);
            Assert.Equal("%PDF-", Encoding.ASCII.GetString(bytes, 0, 5));
        }
    }

    [Fact]
    public async Task ExportEnvelopeCertificate_ReturnsValidPdf_WhenEnvelopeExists()
    {
        var (db, ctrl, conn) = await NewExportContextAsync();
        using (conn)
        {
            var env = await db.SignEnvelopes.FirstAsync();
            var result = await ctrl.ExportEnvelopeCertificate(env.Id, CancellationToken.None);
            var file = Assert.IsType<FileContentResult>(result);
            Assert.Equal("application/pdf", file.ContentType);

            var bytes = file.FileContents;
            Assert.True(bytes.Length > 1000);
            Assert.Equal("%PDF-", Encoding.ASCII.GetString(bytes, 0, 5));
        }
    }

    [Fact]
    public async Task ExportEnvelopeCertificate_ReturnsNotFound_WhenEnvelopeDoesNotExist()
    {
        var (_, ctrl, conn) = await NewExportContextAsync();
        using (conn)
        {
            var result = await ctrl.ExportEnvelopeCertificate(999999, CancellationToken.None);
            Assert.IsType<NotFoundObjectResult>(result);
        }
    }
}
