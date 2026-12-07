using System.Globalization;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using MiniSign.Data;
using MiniSign.Models;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace MiniSign.Services;

public interface ISignExportService
{
    Task<byte[]> ExportExcelAsync(CancellationToken ct = default);
    Task<byte[]> ExportInfrastructurePdfAsync(CancellationToken ct = default);
    Task<byte[]?> ExportEnvelopeCertificatePdfAsync(int envelopeId, CancellationToken ct = default);
}

public sealed class SignExportService(AppDbContext db, ITenantContext tenant) : ISignExportService
{
    private static readonly string PdfFont = OperatingSystem.IsLinux() ? "DejaVu Sans" : "Arial";
    private const string TealHex = "#0F766E";
    private const string TealSoftHex = "#F0FDFA";
    private const string SlateHex = "#0F172A";
    private const string MutedHex = "#475569";
    private const string BorderHex = "#CBD5E1";
    private const string ZebraHex = "#F8FAFC";

    static SignExportService()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public async Task<byte[]> ExportExcelAsync(CancellationToken ct = default)
    {
        var envelopes = await db.SignEnvelopes
            .AsNoTracking()
            .Include(e => e.Signers.OrderBy(s => s.StepOrder))
            .ThenInclude(s => s.Certificate)
            .OrderByDescending(e => e.Id)
            .ToListAsync(ct);

        var certs = await db.Certificates
            .AsNoTracking()
            .OrderByDescending(c => c.Id)
            .ToListAsync(ct);

        var logs = await db.SignLogs
            .AsNoTracking()
            .Include(l => l.Certificate)
            .OrderByDescending(l => l.Id)
            .Take(1000)
            .ToListAsync(ct);

        using var wb = new XLWorkbook();

        BuildEnvelopesSheet(wb, envelopes);
        BuildCertificatesSheet(wb, certs);
        BuildSignLogsSheet(wb, logs);

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public async Task<byte[]> ExportInfrastructurePdfAsync(CancellationToken ct = default)
    {
        var org = await db.Orgs.AsNoTracking().FirstOrDefaultAsync(o => o.Id == tenant.OrgId, ct);
        var orgName = org?.Name ?? "Tổ chức mặc định";

        var certs = await db.Certificates
            .AsNoTracking()
            .OrderByDescending(c => c.Id)
            .ToListAsync(ct);

        var envelopes = await db.SignEnvelopes
            .AsNoTracking()
            .Include(e => e.Signers.OrderBy(s => s.StepOrder))
            .OrderByDescending(e => e.Id)
            .ToListAsync(ct);

        var logs = await db.SignLogs
            .AsNoTracking()
            .Include(l => l.Certificate)
            .OrderByDescending(l => l.Id)
            .Take(25)
            .ToListAsync(ct);

        var totalSignCount = await db.SignLogs.CountAsync(ct);
        var activeCerts = certs.Count(c => c.IsUsable);
        var revokedOrExpired = certs.Count - activeCerts;
        var completedEnvs = envelopes.Count(e => e.Status == EnvelopeStatus.Completed);
        var pendingEnvs = envelopes.Count(e => e.Status == EnvelopeStatus.Pending);
        var exportedAt = FormatDateTime(DateTime.UtcNow);

        var doc = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(24);
                page.DefaultTextStyle(x => x.FontFamily(PdfFont).FontSize(8.5f).FontColor(SlateHex));

                page.Header().Column(col =>
                {
                    col.Item().Background(TealHex).Padding(12).Row(row =>
                    {
                        row.RelativeItem().Column(left =>
                        {
                            left.Item().Text("MINISIGN PKI — BÁO CÁO HẠ TẦNG KÝ SỐ & CHỨNG THƯ SỐ")
                                .FontSize(13).Bold().FontColor("#FFFFFF");
                            left.Item().PaddingTop(3).Text($"Đơn vị: {orgName}  •  Thời điểm xuất: {exportedAt} UTC")
                                .FontSize(8.5f).FontColor("#CCFBF1");
                        });
                        row.ConstantItem(90).AlignRight().AlignMiddle()
                            .Text("SHA256withRSA\nRSA-2048")
                            .FontSize(8).Bold().FontColor("#FFFFFF");
                    });
                });

                page.Content().PaddingTop(12).Column(col =>
                {
                    col.Spacing(12);

                    // KPI Summary Row
                    col.Item().Row(row =>
                    {
                        row.Spacing(8);
                        AddKpiBox(row, "Chứng thư số", certs.Count.ToString(CultureInfo.InvariantCulture), $"Hiệu lực: {activeCerts} | Khác: {revokedOrExpired}");
                        AddKpiBox(row, "Hồ sơ trình ký", envelopes.Count.ToString(CultureInfo.InvariantCulture), $"Hoàn tất: {completedEnvs} | Đang chờ: {pendingEnvs}");
                        AddKpiBox(row, "Tổng lượt ký số", totalSignCount.ToString(CultureInfo.InvariantCulture), "Chuẩn PKCS#1 v1.5");
                    });

                    // Section 1: Certificates
                    col.Item().Element(c => SectionHeading(c, $"1. Danh sách Chứng thư số (CA) — {certs.Count} chứng thư"));
                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(cols =>
                        {
                            cols.ConstantColumn(26);
                            cols.RelativeColumn(3.0f);
                            cols.RelativeColumn(2.1f);
                            cols.RelativeColumn(1.4f);
                            cols.RelativeColumn(1.7f);
                            cols.RelativeColumn(1.2f);
                        });

                        AddTableHeader(table, new[] { "#", "Chủ thể (CN)", "Số Serial", "Thuật toán", "Hiệu lực", "Trạng thái" });

                        for (var i = 0; i < certs.Count; i++)
                        {
                            var cert = certs[i];
                            var bg = i % 2 == 1 ? ZebraHex : "#FFFFFF";
                            var status = Ui.Cert(cert).text;
                            AddTableRow(table, bg, new[]
                            {
                                (i + 1).ToString(CultureInfo.InvariantCulture),
                                cert.Subject,
                                cert.Serial,
                                cert.Algorithm,
                                $"{FormatDate(cert.NotBefore)} - {FormatDate(cert.NotAfter)}",
                                status
                            });
                        }

                        if (certs.Count == 0)
                        {
                            AddEmptyRow(table, 6, "Chưa có chứng thư số nào trong hệ thống.");
                        }
                    });

                    // Section 2: Envelopes
                    col.Item().Element(c => SectionHeading(c, $"2. Hồ sơ trình ký đa bước — {envelopes.Count} hồ sơ"));
                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(cols =>
                        {
                            cols.RelativeColumn(1.5f);
                            cols.RelativeColumn(2.8f);
                            cols.RelativeColumn(1.1f);
                            cols.RelativeColumn(1.4f);
                            cols.RelativeColumn(1.6f);
                        });

                        AddTableHeader(table, new[] { "Mã hồ sơ", "Tên tài liệu", "Tiến độ", "Trạng thái", "Ngày tạo (UTC)" });

                        for (var i = 0; i < envelopes.Count; i++)
                        {
                            var env = envelopes[i];
                            var bg = i % 2 == 1 ? ZebraHex : "#FFFFFF";
                            var signedCount = env.Signers.Count(s => s.Status == SignerStatus.Signed);
                            AddTableRow(table, bg, new[]
                            {
                                env.Code,
                                env.DocName,
                                $"{signedCount}/{env.Signers.Count} ký",
                                Ui.Envelope(env.Status).text,
                                FormatDateTime(env.CreatedAt)
                            });
                        }

                        if (envelopes.Count == 0)
                        {
                            AddEmptyRow(table, 5, "Chưa có hồ sơ trình ký nào.");
                        }
                    });

                    // Section 3: Recent Signing Logs
                    col.Item().Element(c => SectionHeading(c, $"3. Nhật ký ký số gần nhất (Hiển thị {logs.Count}/{totalSignCount} lượt)"));
                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(cols =>
                        {
                            cols.RelativeColumn(2.4f);
                            cols.RelativeColumn(2.4f);
                            cols.RelativeColumn(1.8f);
                            cols.RelativeColumn(1.8f);
                            cols.RelativeColumn(1.5f);
                        });

                        AddTableHeader(table, new[] { "Tài liệu", "Chủ thể ký", "Serial CTS", "SHA-256", "Thời điểm (UTC)" });

                        for (var i = 0; i < logs.Count; i++)
                        {
                            var log = logs[i];
                            var bg = i % 2 == 1 ? ZebraHex : "#FFFFFF";
                            AddTableRow(table, bg, new[]
                            {
                                log.DocName,
                                log.Certificate?.Subject ?? "—",
                                log.Certificate?.Serial ?? "—",
                                Shorten(log.Hash, 18),
                                FormatDateTime(log.CreatedAt)
                            });
                        }

                        if (logs.Count == 0)
                        {
                            AddEmptyRow(table, 5, "Chưa có nhật ký ký số.");
                        }
                    });
                });

                page.Footer().PaddingTop(8).BorderTop(1).BorderColor(BorderHex).PaddingTop(4).Row(row =>
                {
                    row.RelativeItem().Text("MiniSign PKI — Báo cáo tổng hợp hạ tầng ký số").FontSize(7.5f).FontColor(MutedHex);
                    row.ConstantItem(100).AlignRight().Text(txt =>
                    {
                        txt.DefaultTextStyle(s => s.FontSize(7.5f).FontColor(MutedHex));
                        txt.Span("Trang ");
                        txt.CurrentPageNumber();
                        txt.Span(" / ");
                        txt.TotalPages();
                    });
                });
            });
        });

        return doc.GeneratePdf();
    }

    public async Task<byte[]?> ExportEnvelopeCertificatePdfAsync(int envelopeId, CancellationToken ct = default)
    {
        var env = await db.SignEnvelopes
            .AsNoTracking()
            .Include(e => e.Signers.OrderBy(s => s.StepOrder))
            .ThenInclude(s => s.Certificate)
            .FirstOrDefaultAsync(e => e.Id == envelopeId, ct);

        if (env == null) return null;

        var org = await db.Orgs.AsNoTracking().FirstOrDefaultAsync(o => o.Id == tenant.OrgId, ct);
        var orgName = org?.Name ?? "Tổ chức mặc định";
        var statusText = Ui.Envelope(env.Status).text;
        var exportedAt = FormatDateTime(DateTime.UtcNow);
        var signedCount = env.Signers.Count(s => s.Status == SignerStatus.Signed);

        var doc = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(26);
                page.DefaultTextStyle(x => x.FontFamily(PdfFont).FontSize(9f).FontColor(SlateHex));

                page.Header().Column(col =>
                {
                    col.Item().Background(TealHex).Padding(14).Row(row =>
                    {
                        row.RelativeItem().Column(left =>
                        {
                            left.Item().Text("CHỨNG NHẬN KÝ SỐ ĐIỆN TỬ").FontSize(15).Bold().FontColor("#FFFFFF");
                            left.Item().PaddingTop(2).Text("ELECTRONIC SIGNATURE AUDIT CERTIFICATE — MINISIGN PKI")
                                .FontSize(8.5f).FontColor("#CCFBF1");
                        });
                        row.ConstantItem(140).AlignRight().AlignMiddle().Column(right =>
                        {
                            right.Item().AlignRight().Text(env.Code).FontSize(12).Bold().FontColor("#FFFFFF");
                            right.Item().AlignRight().Text(statusText).FontSize(9).Bold().FontColor("#CCFBF1");
                        });
                    });
                });

                page.Content().PaddingTop(14).Column(col =>
                {
                    col.Spacing(12);

                    // Envelope Summary Metadata
                    col.Item().Border(1).BorderColor(BorderHex).Background(ZebraHex).Padding(12).Column(meta =>
                    {
                        meta.Spacing(6);
                        meta.Item().Text("THÔNG TIN HỒ SƠ & TOÀN VẸN DỮ LIỆU").FontSize(10).Bold().FontColor(TealHex);

                        meta.Item().Row(r =>
                        {
                            r.RelativeItem().Text(t =>
                            {
                                t.Span("Mã hồ sơ: ").Bold();
                                t.Span(env.Code);
                            });
                            r.RelativeItem().Text(t =>
                            {
                                t.Span("Đơn vị phát hành: ").Bold();
                                t.Span(orgName);
                            });
                        });

                        meta.Item().Row(r =>
                        {
                            r.RelativeItem().Text(t =>
                            {
                                t.Span("Tên tài liệu: ").Bold();
                                t.Span(env.DocName);
                            });
                            r.RelativeItem().Text(t =>
                            {
                                t.Span("Tiến độ ký: ").Bold();
                                t.Span($"{signedCount}/{env.Signers.Count} người ký ({statusText})");
                            });
                        });

                        meta.Item().Row(r =>
                        {
                            r.RelativeItem().Text(t =>
                            {
                                t.Span("Khởi tạo (UTC): ").Bold();
                                t.Span(FormatDateTime(env.CreatedAt));
                            });
                            r.RelativeItem().Text(t =>
                            {
                                t.Span("Hoàn tất (UTC): ").Bold();
                                t.Span(env.CompletedAt.HasValue ? FormatDateTime(env.CompletedAt.Value) : "Chưa hoàn tất");
                            });
                        });

                        meta.Item().PaddingTop(2).Column(hashBox =>
                        {
                            hashBox.Item().Text("Mã băm toàn vẹn tài liệu (SHA-256 Content Hash):").FontSize(8.5f).Bold().FontColor(MutedHex);
                            hashBox.Item().PaddingTop(2).Background("#FFFFFF").Border(1).BorderColor(BorderHex).Padding(6)
                                .Text(env.ContentHash).FontSize(8.5f).Bold();
                        });
                    });

                    // Document content preview
                    col.Item().Column(box =>
                    {
                        box.Item().Text("NỘI DUNG TÀI LIỆU GỐC").FontSize(10).Bold().FontColor(TealHex);
                        box.Item().PaddingTop(4).Border(1).BorderColor(BorderHex).Background("#FFFFFF").Padding(10)
                            .Text(Truncate(env.Content, 1500)).FontSize(8.5f).LineHeight(1.35f);
                    });

                    // Audit Trail Table
                    col.Item().Column(audit =>
                    {
                        audit.Item().Text("NHẬT KÝ XÁC THỰC NGƯỜI KÝ (AUDIT TRAIL)").FontSize(10).Bold().FontColor(TealHex);
                        audit.Item().PaddingTop(5).Table(table =>
                        {
                            table.ColumnsDefinition(cols =>
                            {
                                cols.ConstantColumn(34);
                                cols.RelativeColumn(2.1f);
                                cols.RelativeColumn(2.2f);
                                cols.RelativeColumn(1.2f);
                                cols.RelativeColumn(1.5f);
                                cols.RelativeColumn(2.0f);
                            });

                            AddTableHeader(table, new[] { "Bước", "Người ký", "Chứng thư số / Serial", "Trạng thái", "Thời gian (UTC)", "Chữ ký / Ghi chú" });

                            foreach (var signer in env.Signers.OrderBy(s => s.StepOrder))
                            {
                                var bg = signer.StepOrder % 2 == 0 ? ZebraHex : "#FFFFFF";
                                var certInfo = signer.Certificate != null
                                    ? $"{signer.Certificate.Subject}\nSerial: {signer.Certificate.Serial}"
                                    : $"Cert #{signer.CertificateId}";
                                var signerDisplay = string.IsNullOrWhiteSpace(signer.SignerEmail)
                                    ? signer.SignerName
                                    : $"{signer.SignerName}\n{signer.SignerEmail}";
                                var sigOrNote = !string.IsNullOrWhiteSpace(signer.Signature)
                                    ? $"RSA: {Shorten(signer.Signature, 28)}"
                                    : !string.IsNullOrWhiteSpace(signer.RejectReason)
                                        ? $"Lý do: {signer.RejectReason}"
                                        : "Chờ ký xác thực";

                                AddTableRow(table, bg, new[]
                                {
                                    $"#{signer.StepOrder}",
                                    signerDisplay,
                                    certInfo,
                                    Ui.Signer(signer.Status).text,
                                    signer.SignedAt.HasValue ? FormatDateTime(signer.SignedAt.Value) : "—",
                                    sigOrNote
                                });
                            }
                        });
                    });

                    // Cryptographic Attestation Box
                    col.Item().Border(1).BorderColor(TealHex).Background(TealSoftHex).Padding(10).Column(note =>
                    {
                        note.Item().Text("XÁC NHẬN KỸ THUẬT").FontSize(9.5f).Bold().FontColor(TealHex);
                        note.Item().PaddingTop(3).Text(
                            "Chứng nhận này được sinh tự động từ hệ thống MiniSign PKI. Mọi chữ ký số RSA-2048 (SHA256withRSA) " +
                            "có thể được đối chiếu công khai qua mã băm SHA-256 và số Serial chứng thư số trên cổng xác thực."
                        ).FontSize(8.2f).FontColor(SlateHex).LineHeight(1.3f);
                    });
                });

                page.Footer().PaddingTop(8).BorderTop(1).BorderColor(BorderHex).PaddingTop(4).Row(row =>
                {
                    row.RelativeItem().Text($"MiniSign PKI — Chứng nhận hồ sơ {env.Code} • Xuất lúc {exportedAt} UTC")
                        .FontSize(7.5f).FontColor(MutedHex);
                    row.ConstantItem(90).AlignRight().Text(txt =>
                    {
                        txt.DefaultTextStyle(s => s.FontSize(7.5f).FontColor(MutedHex));
                        txt.Span("Trang ");
                        txt.CurrentPageNumber();
                        txt.Span(" / ");
                        txt.TotalPages();
                    });
                });
            });
        });

        return doc.GeneratePdf();
    }

    private static void BuildEnvelopesSheet(XLWorkbook wb, List<SignEnvelope> envelopes)
    {
        var ws = wb.Worksheets.Add("Hồ sơ trình ký");
        var cols = new (string Title, double Width)[]
        {
            ("Mã hồ sơ", 18),
            ("Tên tài liệu", 38),
            ("Trạng thái", 16),
            ("Số người ký", 14),
            ("Đã ký", 12),
            ("Mã băm SHA-256", 44),
            ("Ngày tạo (UTC)", 20),
            ("Hoàn tất (UTC)", 20),
            ("Chi tiết luồng ký", 52)
        };
        StyleHeaderRow(ws, cols);

        for (var i = 0; i < envelopes.Count; i++)
        {
            var e = envelopes[i];
            var r = i + 2;
            var signedCount = e.Signers.Count(s => s.Status == SignerStatus.Signed);
            var flow = string.Join(" -> ", e.Signers.OrderBy(s => s.StepOrder)
                .Select(s => $"#{s.StepOrder} {s.SignerName} ({Ui.Signer(s.Status).text})"));

            ws.Cell(r, 1).Value = e.Code;
            ws.Cell(r, 2).Value = e.DocName;
            ws.Cell(r, 3).Value = Ui.Envelope(e.Status).text;
            ws.Cell(r, 4).Value = e.Signers.Count;
            ws.Cell(r, 5).Value = signedCount;
            ws.Cell(r, 6).Value = e.ContentHash;
            ws.Cell(r, 7).Value = FormatDateTime(e.CreatedAt);
            ws.Cell(r, 8).Value = e.CompletedAt.HasValue ? FormatDateTime(e.CompletedAt.Value) : "—";
            ws.Cell(r, 9).Value = flow;

            ApplyDataRowStyle(ws, r, cols.Length, i % 2 == 1);
        }
    }

    private static void BuildCertificatesSheet(XLWorkbook wb, List<Certificate> certs)
    {
        var ws = wb.Worksheets.Add("Chứng thư số");
        var cols = new (string Title, double Width)[]
        {
            ("ID", 10),
            ("Chủ thể (CN)", 44),
            ("Số Serial", 26),
            ("Thuật toán", 18),
            ("Hiệu lực từ", 16),
            ("Hiệu lực đến", 16),
            ("Trạng thái", 16),
            ("Khả dụng", 14)
        };
        StyleHeaderRow(ws, cols);

        for (var i = 0; i < certs.Count; i++)
        {
            var c = certs[i];
            var r = i + 2;

            ws.Cell(r, 1).Value = c.Id;
            ws.Cell(r, 2).Value = c.Subject;
            ws.Cell(r, 3).Value = c.Serial;
            ws.Cell(r, 4).Value = c.Algorithm;
            ws.Cell(r, 5).Value = FormatDate(c.NotBefore);
            ws.Cell(r, 6).Value = FormatDate(c.NotAfter);
            ws.Cell(r, 7).Value = Ui.Cert(c).text;
            ws.Cell(r, 8).Value = c.IsUsable ? "Có" : "Không";

            ApplyDataRowStyle(ws, r, cols.Length, i % 2 == 1);
        }
    }

    private static void BuildSignLogsSheet(XLWorkbook wb, List<SignLog> logs)
    {
        var ws = wb.Worksheets.Add("Nhật ký ký số");
        var cols = new (string Title, double Width)[]
        {
            ("ID", 10),
            ("Tài liệu", 36),
            ("Chủ thể ký", 40),
            ("Serial CTS", 26),
            ("Mã băm SHA-256", 44),
            ("Kích thước (B)", 16),
            ("Chữ ký (Base64)", 42),
            ("Thời điểm ký (UTC)", 20)
        };
        StyleHeaderRow(ws, cols);

        for (var i = 0; i < logs.Count; i++)
        {
            var l = logs[i];
            var r = i + 2;

            ws.Cell(r, 1).Value = l.Id;
            ws.Cell(r, 2).Value = l.DocName;
            ws.Cell(r, 3).Value = l.Certificate?.Subject ?? "—";
            ws.Cell(r, 4).Value = l.Certificate?.Serial ?? "—";
            ws.Cell(r, 5).Value = l.Hash;
            ws.Cell(r, 6).Value = l.ContentLength;
            ws.Cell(r, 7).Value = Shorten(l.Signature, 64);
            ws.Cell(r, 8).Value = FormatDateTime(l.CreatedAt);

            ApplyDataRowStyle(ws, r, cols.Length, i % 2 == 1);
        }
    }

    private static void StyleHeaderRow(IXLWorksheet ws, (string Title, double Width)[] columns)
    {
        ws.SheetView.FreezeRows(1);
        ws.Row(1).Height = 26;

        for (var i = 0; i < columns.Length; i++)
        {
            var colIndex = i + 1;
            ws.Column(colIndex).Width = columns[i].Width;

            var cell = ws.Cell(1, colIndex);
            cell.Value = columns[i].Title;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml(TealHex);
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Font.Bold = true;
            cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;
            cell.Style.Alignment.WrapText = true;
            cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            cell.Style.Border.OutsideBorderColor = XLColor.FromHtml("#0D5E58");
        }
    }

    private static void ApplyDataRowStyle(IXLWorksheet ws, int row, int colCount, bool zebra)
    {
        var range = ws.Range(row, 1, row, colCount);
        if (zebra)
        {
            range.Style.Fill.BackgroundColor = XLColor.FromHtml(ZebraHex);
        }
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        range.Style.Alignment.WrapText = true;
        range.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.InsideBorderColor = XLColor.FromHtml("#E2E8F0");
        range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.OutsideBorderColor = XLColor.FromHtml("#E2E8F0");
    }

    private static void AddKpiBox(RowDescriptor row, string label, string value, string sub)
    {
        row.RelativeItem().Border(1).BorderColor(BorderHex).Background(ZebraHex).Padding(9).Column(col =>
        {
            col.Item().Text(label).FontSize(8).Bold().FontColor(MutedHex);
            col.Item().PaddingTop(2).Text(value).FontSize(16).Bold().FontColor(TealHex);
            col.Item().PaddingTop(2).Text(sub).FontSize(7.5f).FontColor(MutedHex);
        });
    }

    private static void SectionHeading(IContainer container, string title)
    {
        container.BorderBottom(1.5f).BorderColor(TealHex).PaddingBottom(3)
            .Text(title).FontSize(10.5f).Bold().FontColor(TealHex);
    }

    private static void AddTableHeader(TableDescriptor table, string[] headers)
    {
        table.Header(header =>
        {
            foreach (var h in headers)
            {
                header.Cell().Background(TealHex).PaddingVertical(5).PaddingHorizontal(6)
                    .Text(h).FontSize(8).Bold().FontColor("#FFFFFF");
            }
        });
    }

    private static void AddTableRow(TableDescriptor table, string bgHex, string[] cells)
    {
        foreach (var text in cells)
        {
            table.Cell().Background(bgHex).BorderBottom(0.5f).BorderColor(BorderHex)
                .PaddingVertical(4).PaddingHorizontal(6)
                .Text(text).FontSize(7.8f).FontColor(SlateHex);
        }
    }

    private static void AddEmptyRow(TableDescriptor table, int colSpan, string message)
    {
        table.Cell().ColumnSpan((uint)colSpan).Padding(8).AlignCenter()
            .Text(message).FontSize(8.5f).Italic().FontColor(MutedHex);
    }

    private static string FormatDate(DateTime dt) => dt.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
    private static string FormatDateTime(DateTime dt) => dt.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);

    private static string Shorten(string? value, int maxLen)
    {
        if (string.IsNullOrEmpty(value)) return "—";
        return value.Length <= maxLen ? value : value[..maxLen] + "...";
    }

    private static string Truncate(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value)) return "—";
        return value.Length <= maxLen ? value : value[..maxLen] + "\n... (đã rút gọn)";
    }
}
