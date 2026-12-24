using System.Globalization;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using MiniSign.Data;
using MiniSign.Models;

namespace MiniSign.Services;

public sealed record TableExportRequest(
    string? Title,
    string? Subtitle,
    string? FileName,
    List<string>? Headers,
    List<List<object?>>? Rows,
    List<double>? ColumnWidths);

public interface ISignExportService
{
    Task<byte[]> ExportExcelAsync(CancellationToken ct = default);
    Task<byte[]> ExportInfrastructurePdfAsync(CancellationToken ct = default);
    Task<byte[]?> ExportEnvelopeCertificatePdfAsync(int envelopeId, CancellationToken ct = default);
    Task<byte[]> ExportBiExcelAsync(CancellationToken ct = default);
    Task<byte[]> ExportBiPdfAsync(CancellationToken ct = default);
    Task<byte[]?> ExportVerificationPdfAsync(string? query, string? documentHash, string? envelopeCode, string? serial, CancellationToken ct = default);
    Task<byte[]> ExportSignGateExcelAsync(CancellationToken ct = default);
    Task<byte[]> ExportSignGatePdfAsync(CancellationToken ct = default);
    Task<byte[]> ExportUsbTokenExcelAsync(CancellationToken ct = default);
    Task<byte[]> ExportUsbTokenPdfAsync(CancellationToken ct = default);
    byte[] ExportTableExcel(TableExportRequest req);
    byte[] ExportTablePdf(TableExportRequest req);
}

public sealed class SignExportService(AppDbContext db, ITenantContext tenant) : ISignExportService
{
    private const string TealHex = "#0F766E";
    private const string ZebraHex = "#F8FAFC";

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
        var orgName = await ResolveOrgNameAsync(ct);
        var certs = await db.Certificates.AsNoTracking().OrderByDescending(c => c.Id).ToListAsync(ct);
        var envelopes = await db.SignEnvelopes.AsNoTracking()
            .Include(e => e.Signers.OrderBy(s => s.StepOrder))
            .OrderByDescending(e => e.Id)
            .ToListAsync(ct);
        var logs = await db.SignLogs.AsNoTracking()
            .Include(l => l.Certificate)
            .OrderByDescending(l => l.Id)
            .Take(30)
            .ToListAsync(ct);

        var totalSignCount = await db.SignLogs.CountAsync(ct);
        var activeCerts = certs.Count(c => c.IsUsable);
        var completedEnvs = envelopes.Count(e => e.Status == EnvelopeStatus.Completed);
        var pendingEnvs = envelopes.Count(e => e.Status == EnvelopeStatus.Pending);

        using var pdf = new LowMemPdfWriter(
            "MINISIGN PKI · BÁO CÁO HẠ TẦNG KÝ SỐ & CHỨNG THƯ SỐ",
            "BÁO CÁO TỔNG HỢP CHỨNG THƯ SỐ, HỒ SƠ TRÌNH KÝ & NHẬT KÝ SHA256withRSA",
            $"Đơn vị: {orgName} · CTS: {certs.Count} · Hồ sơ: {envelopes.Count} · Lượt ký: {totalSignCount}",
            $"Xuất lúc: {FormatDateTime(DateTime.UtcNow)} UTC",
            "Hệ thống Ký số & Chứng thực PKI MiniSign — Managed PdfSharpCore",
            landscape: true);

        pdf.AddKpiRow(
        [
            ("Chứng thư số", $"{certs.Count} ({activeCerts} hiệu lực)"),
            ("Hồ sơ trình ký", $"{envelopes.Count} ({completedEnvs} hoàn tất)"),
            ("Đang trình ký", pendingEnvs.ToString(CultureInfo.InvariantCulture)),
            ("Tổng lượt ký RSA", totalSignCount.ToString(CultureInfo.InvariantCulture))
        ]);

        pdf.AddSectionHeading($"1. DANH SÁCH CHỨNG THƯ SỐ (CA) — {certs.Count} CHỨNG THƯ");
        pdf.AddTable(
            ["#", "Chủ thể (CN)", "Nhà cung cấp", "Số Serial", "Thuật toán", "Hiệu lực", "Trạng thái"],
            [0.4, 2.3, 1.1, 1.5, 1.0, 1.4, 1.1],
            certs.Select((c, i) => (IReadOnlyList<string>)new[]
            {
                (i + 1).ToString(CultureInfo.InvariantCulture),
                c.Subject,
                c.ProviderName,
                c.Serial,
                c.Algorithm,
                $"{FormatDate(c.NotBefore)} - {FormatDate(c.NotAfter)}",
                Ui.Cert(c).text
            }).ToList(),
            "Chưa có chứng thư số nào trong hệ thống.");

        pdf.AddSectionHeading($"2. HỒ SƠ TRÌNH KÝ ĐA BƯỚC — {envelopes.Count} HỒ SƠ");
        pdf.AddTable(
            ["Mã hồ sơ", "Tên tài liệu", "Giai đoạn (Stage)", "Tiến độ", "Trạng thái", "Ngày tạo (UTC)"],
            [1.2, 2.5, 1.4, 0.8, 1.1, 1.2],
            envelopes.Select(e =>
            {
                var signedCount = e.Signers.Count(s => s.Status == SignerStatus.Signed);
                return (IReadOnlyList<string>)new[]
                {
                    e.Code,
                    e.DocName,
                    Ui.Stage(e.WorkflowStage).text,
                    $"{signedCount}/{e.Signers.Count}",
                    Ui.Envelope(e.Status).text,
                    FormatDateTime(e.CreatedAt)
                };
            }).ToList(),
            "Chưa có hồ sơ trình ký nào.");

        pdf.AddSectionHeading($"3. NHẬT KÝ KÝ SỐ GẦN NHẤT ({logs.Count}/{totalSignCount} LƯỢT)");
        pdf.AddTable(
            ["Tài liệu", "Chủ thể ký", "Serial CTS", "Loại", "SHA-256", "Thời điểm (UTC)"],
            [2.0, 2.1, 1.5, 0.9, 1.5, 1.3],
            logs.Select(l => (IReadOnlyList<string>)new[]
            {
                l.DocName,
                l.Certificate?.Subject ?? l.SignerName ?? "—",
                l.Certificate?.Serial ?? "—",
                l.ActionType,
                Shorten(l.Hash, 18),
                FormatDateTime(l.CreatedAt)
            }).ToList(),
            "Chưa có nhật ký ký số.");

        return pdf.Finish();
    }

    public async Task<byte[]?> ExportEnvelopeCertificatePdfAsync(int envelopeId, CancellationToken ct = default)
    {
        var env = await db.SignEnvelopes
            .AsNoTracking()
            .Include(e => e.Signers.OrderBy(s => s.StepOrder))
            .ThenInclude(s => s.Certificate)
            .FirstOrDefaultAsync(e => e.Id == envelopeId, ct);

        if (env == null) return null;

        var orgName = await ResolveOrgNameAsync(ct);
        var statusText = Ui.Envelope(env.Status).text;
        var stageText = Ui.Stage(env.WorkflowStage).text;
        var signedCount = env.Signers.Count(s => s.Status == SignerStatus.Signed);

        using var pdf = new LowMemPdfWriter(
            "CHỨNG NHẬN KÝ SỐ ĐIỆN TỬ · ELECTRONIC SIGNATURE AUDIT CERTIFICATE",
            $"HỒ SƠ TRÌNH KÝ {env.Code}",
            $"Đơn vị phát hành: {orgName} · Tiến độ: {signedCount}/{env.Signers.Count} ({statusText})",
            $"Xuất lúc: {FormatDateTime(DateTime.UtcNow)} UTC",
            $"MiniSign PKI — Chứng nhận kiểm toán hồ sơ {env.Code}",
            landscape: false);

        pdf.AddSectionHeading("I. THÔNG TIN HỒ SƠ & MÃ BĂM TOÀN VẸN SHA-256");
        pdf.AddKeyValueGridWithQr(
        [
            ("Mã hồ sơ", env.Code),
            ("Giai đoạn luồng ký", $"{stageText} ({statusText})"),
            ("Tên tài liệu", env.DocName),
            ("Phân loại / Định tuyến", $"{env.Category} ({env.RoutingMode})"),
            ("Khởi tạo (UTC)", FormatDateTime(env.CreatedAt)),
            ("Hoàn tất (UTC)", env.CompletedAt.HasValue ? FormatDateTime(env.CompletedAt.Value) : "Chưa hoàn tất"),
            ("SHA-256 Hash", Shorten(env.ContentHash, 34)),
            ("Hạn SLA", env.ExpiresAt.HasValue ? FormatDateTime(env.ExpiresAt.Value) : "—")
        ], $"https://minisign.app/verify?code={env.Code}", $"QR {env.Code}");

        pdf.AddNoteBox("Nội dung tài liệu gốc & Mã băm toàn vẹn đầy đủ",
            $"SHA-256: {env.ContentHash}\nNội dung: {Truncate(env.Content, 600)}");

        pdf.AddSectionHeading("II. NHẬT KÝ XÁC THỰC NGƯỜI KÝ (AUDIT TRAIL)");
        pdf.AddTable(
            ["Bước", "Người ký", "Chứng thư số / Serial", "Trạng thái", "Thời gian (UTC)", "Chữ ký / Ghi chú"],
            [0.5, 1.8, 2.1, 1.1, 1.3, 1.8],
            env.Signers.OrderBy(s => s.StepOrder).Select(s =>
            {
                var certInfo = s.Certificate != null ? $"{s.Certificate.Subject} ({s.Certificate.Serial})" : $"Cert #{s.CertificateId}";
                var sigOrNote = !string.IsNullOrWhiteSpace(s.Signature)
                    ? $"RSA: {Shorten(s.Signature, 24)}"
                    : !string.IsNullOrWhiteSpace(s.RejectReason)
                        ? $"Lý do: {s.RejectReason}"
                        : "Chờ xác thực";
                return (IReadOnlyList<string>)new[]
                {
                    $"#{s.StepOrder}",
                    string.IsNullOrWhiteSpace(s.SignerEmail) ? s.SignerName : $"{s.SignerName} ({s.SignerEmail})",
                    certInfo,
                    Ui.Signer(s.Status).text,
                    s.SignedAt.HasValue ? FormatDateTime(s.SignedAt.Value) : "—",
                    sigOrNote
                };
            }).ToList(),
            "Chưa có người ký trong hồ sơ.");

        pdf.AddNoteBox("Xác nhận kỹ thuật & Pháp lý GDĐT 2023",
            "Chứng nhận kiểm toán này được sinh tự động từ hệ thống MiniSign PKI. Mọi chữ ký số SHA256withRSA có thể đối chiếu công khai qua mã băm SHA-256 và số Serial chứng thư số trên cổng /verify.");
        pdf.AddSignatureRow("ĐƠN VỊ PHÁT HÀNH", orgName, "CỔNG CHỨNG THỰC PKI", "MiniSign Trust Gateway");

        return pdf.Finish();
    }

    public async Task<byte[]> ExportBiExcelAsync(CancellationToken ct = default)
    {
        var envs = await db.SignEnvelopes.AsNoTracking().Include(e => e.Signers).OrderByDescending(e => e.Id).ToListAsync(ct);
        var certs = await db.Certificates.AsNoTracking().OrderBy(c => c.NotAfter).ToListAsync(ct);

        using var wb = new XLWorkbook();

        // Sheet 1: SLA Turnaround per Envelope
        var ws1 = wb.Worksheets.Add("SLA_HoSoTrinhKy");
        StyleHeaderRow(ws1,
        [
            ("Mã hồ sơ", 18), ("Tên tài liệu", 36), ("Danh mục", 18), ("Giai đoạn", 18),
            ("Trạng thái", 16), ("Số bước", 10), ("Thời gian xử lý (giờ)", 20), ("SLA (giờ)", 12), ("Đạt SLA", 12), ("Ngày tạo (UTC)", 20)
        ]);
        for (int i = 0; i < envs.Count; i++)
        {
            var e = envs[i];
            int r = i + 2;
            var hours = e.CompletedAt.HasValue ? Math.Round(Math.Max(0.1, (e.CompletedAt.Value - (e.SentAt ?? e.CreatedAt)).TotalHours), 1) : 0;
            var metSla = e.Status == EnvelopeStatus.Completed && (!e.ExpiresAt.HasValue || e.CompletedAt <= e.ExpiresAt);
            ws1.Cell(r, 1).Value = e.Code;
            ws1.Cell(r, 2).Value = e.DocName;
            ws1.Cell(r, 3).Value = e.Category;
            ws1.Cell(r, 4).Value = Ui.Stage(e.WorkflowStage).text;
            ws1.Cell(r, 5).Value = Ui.Envelope(e.Status).text;
            ws1.Cell(r, 6).Value = e.Signers.Count;
            ws1.Cell(r, 7).Value = hours;
            ws1.Cell(r, 8).Value = e.SlaHours;
            ws1.Cell(r, 9).Value = e.Status == EnvelopeStatus.Completed ? (metSla ? "Đạt" : "Trễ SLA") : "—";
            ws1.Cell(r, 10).Value = FormatDateTime(e.CreatedAt);
            ApplyDataRowStyle(ws1, r, 10, i % 2 == 1);
        }

        // Sheet 2: Bottleneck theo bước ký
        var ws2 = wb.Worksheets.Add("HieuSuat_BuocKy");
        StyleHeaderRow(ws2, [("Bước ký", 14), ("Tổng lượt", 14), ("Đã ký", 12), ("Đang chờ", 12), ("Từ chối", 12), ("Độ trễ TB (giờ)", 18)]);
        var stepGroups = envs.SelectMany(e => e.Signers.Select(s => new { e, s })).GroupBy(x => x.s.StepOrder).OrderBy(g => g.Key).ToList();
        for (int i = 0; i < stepGroups.Count; i++)
        {
            var g = stepGroups[i];
            int r = i + 2;
            var waits = g.Where(x => x.s.SignedAt.HasValue)
                .Select(x => Math.Max(0.1, (x.s.SignedAt!.Value - (x.s.ActivatedAt ?? x.e.SentAt ?? x.e.CreatedAt)).TotalHours)).ToList();
            ws2.Cell(r, 1).Value = $"Bước #{g.Key}";
            ws2.Cell(r, 2).Value = g.Count();
            ws2.Cell(r, 3).Value = g.Count(x => x.s.Status == SignerStatus.Signed);
            ws2.Cell(r, 4).Value = g.Count(x => x.s.Status == SignerStatus.Pending);
            ws2.Cell(r, 5).Value = g.Count(x => x.s.Status == SignerStatus.Rejected);
            ws2.Cell(r, 6).Value = waits.Count > 0 ? Math.Round(waits.Average(), 1) : 0;
            ApplyDataRowStyle(ws2, r, 6, i % 2 == 1);
        }

        // Sheet 3: Monitor Chứng thư số
        var ws3 = wb.Worksheets.Add("SucKhoe_ChungThu");
        StyleHeaderRow(ws3, [("Chủ thể (CN)", 42), ("Nhà cung cấp", 18), ("Serial", 24), ("Hết hạn", 16), ("Còn lại (ngày)", 16), ("Trạng thái", 20)]);
        for (int i = 0; i < certs.Count; i++)
        {
            var c = certs[i];
            int r = i + 2;
            ws3.Cell(r, 1).Value = c.Subject;
            ws3.Cell(r, 2).Value = c.ProviderName;
            ws3.Cell(r, 3).Value = c.Serial;
            ws3.Cell(r, 4).Value = FormatDate(c.NotAfter);
            ws3.Cell(r, 5).Value = c.DaysUntilExpiry;
            ws3.Cell(r, 6).Value = Ui.Cert(c).text;
            ApplyDataRowStyle(ws3, r, 6, i % 2 == 1);
        }

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public async Task<byte[]> ExportBiPdfAsync(CancellationToken ct = default)
    {
        var orgName = await ResolveOrgNameAsync(ct);
        var envs = await db.SignEnvelopes.AsNoTracking().Include(e => e.Signers).OrderByDescending(e => e.Id).ToListAsync(ct);
        var certs = await db.Certificates.AsNoTracking().OrderBy(c => c.NotAfter).ToListAsync(ct);

        var completed = envs.Where(e => e.Status == EnvelopeStatus.Completed).ToList();
        var declined = envs.Count(e => e.Status == EnvelopeStatus.Rejected);
        var expired = envs.Count(e => e.Status == EnvelopeStatus.Expired);
        var issued = envs.Count(e => e.Status != EnvelopeStatus.Draft);
        var avgHours = completed.Where(e => e.CompletedAt.HasValue)
            .Select(e => Math.Max(0.1, (e.CompletedAt!.Value - (e.SentAt ?? e.CreatedAt)).TotalHours))
            .DefaultIfEmpty(0).Average();
        var compRate = issued > 0 ? Math.Round(completed.Count * 100.0 / issued, 1) : 0;

        using var pdf = new LowMemPdfWriter(
            "MINISIGN SLA BI · BÁO CÁO HIỆU SUẤT KÝ SỐ & SỨC KHỎE CHỨNG THƯ",
            "BÁO CÁO QUẢN TRỊ TURNAROUND SLA, BOTTLENECK & DỰ BÁO HẾT HẠN CA",
            $"Đơn vị: {orgName} · Tổng hồ sơ: {envs.Count} · Hoàn tất: {completed.Count}",
            $"Ngày xuất: {FormatDateTime(DateTime.UtcNow)} UTC",
            "MiniSign Signing Turnaround SLA BI · Managed PdfSharpCore",
            landscape: true);

        pdf.AddKpiRow(
        [
            ("TAT Trung bình", $"{avgHours:0.1} giờ"),
            ("Tỷ lệ hoàn tất", $"{compRate:0.1}%"),
            ("Từ chối / Quá hạn", $"{declined} / {expired}"),
            ("CTS Sắp hết hạn <=90n", certs.Count(c => c.Status == CertStatus.Active && c.DaysUntilExpiry <= 90).ToString()),
            ("CTS Đã thu hồi", certs.Count(c => c.Status == CertStatus.Revoked).ToString())
        ]);

        var stepRows = envs.SelectMany(e => e.Signers.Select(s => new { e, s }))
            .GroupBy(x => x.s.StepOrder).OrderBy(g => g.Key)
            .Select(g =>
            {
                var waits = g.Where(x => x.s.SignedAt.HasValue)
                    .Select(x => Math.Max(0.1, (x.s.SignedAt!.Value - (x.s.ActivatedAt ?? x.e.SentAt ?? x.e.CreatedAt)).TotalHours)).ToList();
                return (IReadOnlyList<string>)new[]
                {
                    $"Bước {g.Key}",
                    g.Count().ToString(),
                    g.Count(x => x.s.Status == SignerStatus.Signed).ToString(),
                    g.Count(x => x.s.Status == SignerStatus.Pending).ToString(),
                    g.Count(x => x.s.Status == SignerStatus.Rejected).ToString(),
                    waits.Count > 0 ? $"{waits.Average():0.1} giờ" : "—"
                };
            }).ToList();

        pdf.AddSectionHeading("1. PHÂN TÍCH ĐỘ TRỄ TỪNG BƯỚC KÝ (STEP BOTTLENECK)");
        pdf.AddTable(["Bước ký", "Tổng lượt", "Đã ký", "Đang chờ", "Từ chối", "Độ trễ TB"], [1.2, 1.0, 1.0, 1.0, 1.0, 1.2], stepRows);

        var certWarnRows = certs.Where(c => c.Status == CertStatus.Revoked || c.DaysUntilExpiry <= 90)
            .Select(c => (IReadOnlyList<string>)new[]
            {
                c.Subject, c.ProviderName, c.Serial, FormatDate(c.NotAfter),
                c.Status == CertStatus.Revoked ? "Thu hồi" : $"{c.DaysUntilExpiry} ngày",
                Ui.Cert(c).text
            }).ToList();

        pdf.AddSectionHeading("2. GIÁM SÁT CHỨNG THƯ SẮP HẾT HẠN (<=90 NGÀY) & ĐÃ THU HỒI");
        pdf.AddTable(["Chủ thể (CN)", "Nhà cung cấp", "Serial", "Hết hạn", "Còn lại", "Cảnh báo"], [2.4, 1.2, 1.5, 1.0, 0.9, 1.3], certWarnRows,
            "Tất cả chứng thư đều an toàn trên 90 ngày.");

        return pdf.Finish();
    }

    public async Task<byte[]?> ExportVerificationPdfAsync(string? query, string? documentHash, string? envelopeCode, string? serial, CancellationToken ct = default)
    {
        var orgName = await ResolveOrgNameAsync(ct);
        SignEnvelope? env = null;
        if (!string.IsNullOrWhiteSpace(envelopeCode))
            env = await db.SignEnvelopes.IgnoreQueryFilters().Include(e => e.Signers.OrderBy(s => s.StepOrder)).ThenInclude(s => s.Certificate)
                .FirstOrDefaultAsync(e => e.Code.ToLower() == envelopeCode.Trim().ToLower(), ct);
        if (env == null && !string.IsNullOrWhiteSpace(documentHash))
            env = await db.SignEnvelopes.IgnoreQueryFilters().Include(e => e.Signers.OrderBy(s => s.StepOrder)).ThenInclude(s => s.Certificate)
                .FirstOrDefaultAsync(e => e.ContentHash.ToLower() == documentHash.Trim().ToLower(), ct);

        Certificate? cert = null;
        if (!string.IsNullOrWhiteSpace(serial))
            cert = await db.Certificates.IgnoreQueryFilters().FirstOrDefaultAsync(c => c.Serial == serial.Trim(), ct);

        if (env == null && cert == null && !string.IsNullOrWhiteSpace(query))
        {
            var q = query.Trim();
            env = await db.SignEnvelopes.IgnoreQueryFilters().Include(e => e.Signers.OrderBy(s => s.StepOrder)).ThenInclude(s => s.Certificate)
                .FirstOrDefaultAsync(e => e.Code.ToLower() == q.ToLower() || e.ContentHash.ToLower() == q.ToLower(), ct);
            cert ??= await db.Certificates.IgnoreQueryFilters().FirstOrDefaultAsync(c => c.Serial == q, ct);
        }

        if (env != null)
            return await ExportEnvelopeCertificatePdfAsync(env.Id, ct);
        if (cert == null) return null;

        using var pdf = new LowMemPdfWriter(
            "PHIẾU XÁC THỰC CHỨNG THƯ SỐ CÔNG KHAI",
            $"XÁC MINH SERIAL {cert.Serial}",
            $"Đơn vị tra cứu: {orgName} · Trạng thái: {Ui.Cert(cert).text}",
            $"Ngày kiểm tra: {FormatDateTime(DateTime.UtcNow)} UTC",
            $"MiniSign Trust Verification · {cert.Serial}",
            landscape: false);

        pdf.AddKeyValueGridWithQr(
        [
            ("Chủ thể (CN)", cert.Subject),
            ("Trạng thái hiện tại", Ui.Cert(cert).text),
            ("Số Serial", cert.Serial),
            ("Nhà cung cấp CA", cert.ProviderName),
            ("Hiệu lực từ", FormatDate(cert.NotBefore)),
            ("Hiệu lực đến", FormatDate(cert.NotAfter)),
            ("Thuật toán", cert.Algorithm),
            ("Ghi chú thu hồi", cert.RevocationReasonCode ?? "Không thu hồi")
        ], $"https://minisign.app/verify?serial={cert.Serial}", cert.Serial);

        return pdf.Finish();
    }

    public async Task<byte[]> ExportSignGateExcelAsync(CancellationToken ct = default)
    {
        var vaults = await db.SignGateTenantVaults.AsNoTracking().OrderByDescending(v => v.Id).ToListAsync(ct);
        var reqs = await db.SignGateRequests.AsNoTracking().OrderByDescending(r => r.Id).ToListAsync(ct);
        var tsas = await db.SignGateTsaStamps.AsNoTracking().OrderByDescending(t => t.Id).ToListAsync(ct);
        var checks = await db.SignGateCrlOcspChecks.AsNoTracking().OrderByDescending(c => c.Id).ToListAsync(ct);
        var hooks = await db.SignGateWebhookEvents.AsNoTracking().OrderByDescending(w => w.Id).ToListAsync(ct);

        using var wb = new XLWorkbook();

        var wsV = wb.Worksheets.Add("SignGate_Vault");
        StyleHeaderRow(wsV, [("Mã Vault", 16), ("MST", 15), ("Đơn vị", 32), ("Serial CTS", 24), ("Chế độ ký", 14), ("HSM Slot", 18), ("Trạng thái", 12)]);
        for (var i = 0; i < vaults.Count; i++)
        {
            var v = vaults[i];
            var r = i + 2;
            wsV.Cell(r, 1).Value = v.VaultCode;
            wsV.Cell(r, 2).Value = v.TaxCode;
            wsV.Cell(r, 3).Value = v.TenantOrgName;
            wsV.Cell(r, 4).Value = v.CertSerial;
            wsV.Cell(r, 5).Value = v.SigningMode;
            wsV.Cell(r, 6).Value = v.HsmSlotLabel;
            wsV.Cell(r, 7).Value = v.Status;
            ApplyDataRowStyle(wsV, r, 7, i % 2 == 1);
        }

        var wsR = wb.Worksheets.Add("SignGate_Queue");
        StyleHeaderRow(wsR, [("Mã Yêu cầu", 20), ("Kênh", 12), ("Loại", 14), ("Tài liệu", 30), ("SHA-256", 42), ("TSA Token", 20), ("Trạng thái", 12), ("Webhook", 12)]);
        for (var i = 0; i < reqs.Count; i++)
        {
            var q = reqs[i];
            var r = i + 2;
            wsR.Cell(r, 1).Value = q.RequestCode;
            wsR.Cell(r, 2).Value = q.Channel;
            wsR.Cell(r, 3).Value = q.DocType;
            wsR.Cell(r, 4).Value = q.DocName;
            wsR.Cell(r, 5).Value = q.PayloadHashSha256;
            wsR.Cell(r, 6).Value = q.TsaTokenId ?? "—";
            wsR.Cell(r, 7).Value = q.Status;
            wsR.Cell(r, 8).Value = q.WebhookStatus;
            ApplyDataRowStyle(wsR, r, 8, i % 2 == 1);
        }

        var wsT = wb.Worksheets.Add("TSA_CRL_Webhooks");
        StyleHeaderRow(wsT, [("Nhóm", 12), ("Mã / Serial", 24), ("Đối tượng / URL", 36), ("Kết quả / Trạng thái", 20), ("Thời điểm (UTC)", 20)]);
        var rowIdx = 2;
        foreach (var t in tsas)
        {
            wsT.Cell(rowIdx, 1).Value = "TSA";
            wsT.Cell(rowIdx, 2).Value = t.StampToken;
            wsT.Cell(rowIdx, 3).Value = t.TsaAuthority;
            wsT.Cell(rowIdx, 4).Value = $"OK ({t.AccuracyMs}ms)";
            wsT.Cell(rowIdx, 5).Value = FormatDateTime(t.GenTimeUtc);
            ApplyDataRowStyle(wsT, rowIdx, 5, rowIdx % 2 == 1);
            rowIdx++;
        }
        foreach (var c in checks)
        {
            wsT.Cell(rowIdx, 1).Value = c.CheckType;
            wsT.Cell(rowIdx, 2).Value = c.CertSerial;
            wsT.Cell(rowIdx, 3).Value = c.ResponderUrl;
            wsT.Cell(rowIdx, 4).Value = c.RevocationStatus;
            wsT.Cell(rowIdx, 5).Value = FormatDateTime(c.CheckedAtUtc);
            ApplyDataRowStyle(wsT, rowIdx, 5, rowIdx % 2 == 1);
            rowIdx++;
        }
        foreach (var h in hooks)
        {
            wsT.Cell(rowIdx, 1).Value = "WEBHOOK";
            wsT.Cell(rowIdx, 2).Value = h.EventCode;
            wsT.Cell(rowIdx, 3).Value = h.TargetUrl;
            wsT.Cell(rowIdx, 4).Value = $"{h.Status} ({h.HttpStatus})";
            wsT.Cell(rowIdx, 5).Value = FormatDateTime(h.LastDispatchedAtUtc);
            ApplyDataRowStyle(wsT, rowIdx, 5, rowIdx % 2 == 1);
            rowIdx++;
        }

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public async Task<byte[]> ExportSignGatePdfAsync(CancellationToken ct = default)
    {
        var orgName = await ResolveOrgNameAsync(ct);
        var vaults = await db.SignGateTenantVaults.AsNoTracking().OrderByDescending(v => v.Id).ToListAsync(ct);
        var reqs = await db.SignGateRequests.AsNoTracking().OrderByDescending(r => r.Id).Take(30).ToListAsync(ct);
        var tsas = await db.SignGateTsaStamps.AsNoTracking().OrderByDescending(t => t.Id).Take(20).ToListAsync(ct);

        using var pdf = new LowMemPdfWriter(
            "MINISIGN SIGNGATE GATEWAY · BÁO CÁO KÝ TỪ XA, TSA & CRL/OCSP",
            "TỔNG HỢP KHO CHỨNG THƯ TENANT (CKS VAULT) & HÀNG ĐỢI SIGNGATE",
            $"Đơn vị: {orgName} · Vaults: {vaults.Count} · Yêu cầu: {reqs.Count} · TSA: {tsas.Count}",
            $"Ngày xuất: {FormatDateTime(DateTime.UtcNow)} UTC",
            "MiniSign SignGate Gateway Console · Managed PdfSharpCore",
            landscape: true);

        pdf.AddKpiRow(
        [
            ("CKS Vaults", vaults.Count.ToString(CultureInfo.InvariantCulture)),
            ("Hàng đợi SignGate", reqs.Count.ToString(CultureInfo.InvariantCulture)),
            ("Đã ký / Xác thực", reqs.Count(r => r.Status is "SIGNED" or "VERIFIED").ToString(CultureInfo.InvariantCulture)),
            ("Tem thời gian TSA", tsas.Count.ToString(CultureInfo.InvariantCulture))
        ]);

        pdf.AddSectionHeading($"1. KHO CHỨNG THƯ TENANT (CKS VAULT) — {vaults.Count} VAULTS");
        pdf.AddTable(
            ["Mã Vault", "MST", "Đơn vị", "Serial CTS", "Chế độ", "HSM Slot", "Trạng thái"],
            [1.1, 1.0, 2.2, 1.5, 1.0, 1.2, 0.8],
            vaults.Select(v => (IReadOnlyList<string>)new[]
            {
                v.VaultCode, v.TaxCode, v.TenantOrgName, v.CertSerial, v.SigningMode, v.HsmSlotLabel, v.Status
            }).ToList(),
            "Chưa có Vault nào.");

        pdf.AddSectionHeading($"2. HÀNG ĐỢI KÝ SIGNGATE ({reqs.Count} YÊU CẦU)");
        pdf.AddTable(
            ["Mã YC", "Kênh", "Tài liệu", "SHA-256", "TSA", "Trạng thái", "Webhook"],
            [1.3, 0.8, 2.0, 1.5, 1.2, 0.9, 0.9],
            reqs.Select(q => (IReadOnlyList<string>)new[]
            {
                q.RequestCode, q.Channel, q.DocName, Shorten(q.PayloadHashSha256, 18), q.TsaTokenId ?? "—", q.Status, q.WebhookStatus
            }).ToList(),
            "Chưa có yêu cầu ký nào.");

        return pdf.Finish();
    }

    public async Task<byte[]> ExportUsbTokenExcelAsync(CancellationToken ct = default)
    {
        var sessions = await db.UsbTokenSessions.AsNoTracking().OrderByDescending(u => u.Id).ToListAsync(ct);
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("USB_Token_Sessions");
        StyleHeaderRow(ws,
        [
            ("Mã Phiên", 22), ("Bridge", 12), ("Tài liệu", 28), ("Định dạng", 12),
            ("Chủ thể CTS", 30), ("Serial CTS", 22), ("SHA-256 Hash", 42), ("Trạng thái", 16), ("Thời gian (UTC)", 20)
        ]);
        for (var i = 0; i < sessions.Count; i++)
        {
            var s = sessions[i];
            var r = i + 2;
            ws.Cell(r, 1).Value = s.SessionCode;
            ws.Cell(r, 2).Value = s.BridgeTransport;
            ws.Cell(r, 3).Value = s.DocName;
            ws.Cell(r, 4).Value = s.XmlOrPdfMode;
            ws.Cell(r, 5).Value = s.CertSubject;
            ws.Cell(r, 6).Value = s.CertSerial;
            ws.Cell(r, 7).Value = s.HashHex;
            ws.Cell(r, 8).Value = s.Status;
            ws.Cell(r, 9).Value = FormatDateTime(s.FinalizedAtUtc ?? s.CreatedAtUtc);
            ApplyDataRowStyle(ws, r, 9, i % 2 == 1);
        }
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public async Task<byte[]> ExportUsbTokenPdfAsync(CancellationToken ct = default)
    {
        var orgName = await ResolveOrgNameAsync(ct);
        var sessions = await db.UsbTokenSessions.AsNoTracking().OrderByDescending(u => u.Id).Take(40).ToListAsync(ct);

        using var pdf = new LowMemPdfWriter(
            "MINISIGN USB TOKEN PKCS#11 BRIDGE · BÁO CÁO PHIÊN KÝ SỐ",
            "NHẬT KÝ PHIÊN KÝ USB TOKEN & CHẾ ĐỘ SERVER FALLBACK (RSA/XAdES)",
            $"Đơn vị: {orgName} · Tổng phiên: {sessions.Count}",
            $"Ngày xuất: {FormatDateTime(DateTime.UtcNow)} UTC",
            "MiniSign USB Token Bridge Protocol · Managed PdfSharpCore",
            landscape: true);

        pdf.AddTable(
            ["Mã phiên", "Bridge", "Tài liệu", "Loại", "Serial CTS", "SHA-256", "Trạng thái", "Thời gian (UTC)"],
            [1.4, 0.8, 1.9, 0.7, 1.4, 1.5, 1.1, 1.2],
            sessions.Select(s => (IReadOnlyList<string>)new[]
            {
                s.SessionCode, s.BridgeTransport, s.DocName, s.XmlOrPdfMode,
                s.CertSerial, Shorten(s.HashHex, 18), s.Status, FormatDateTime(s.FinalizedAtUtc ?? s.CreatedAtUtc)
            }).ToList(),
            "Chưa có phiên ký USB Token nào.");

        return pdf.Finish();
    }

    public byte[] ExportTableExcel(TableExportRequest req)
    {
        var headers = req.Headers ?? new List<string>();
        var rows = req.Rows ?? new List<List<object?>>();
        var sheetName = SanitizeSheetName(string.IsNullOrWhiteSpace(req.Title) ? "DuLieu" : req.Title);

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(sheetName);
        var cols = Enumerable.Range(0, headers.Count).Select(i =>
        {
            double w = req.ColumnWidths != null && i < req.ColumnWidths.Count && req.ColumnWidths[i] > 0
                ? req.ColumnWidths[i]
                : Math.Clamp((headers[i]?.Length ?? 10) + 8, 14, 42);
            return (headers[i], w);
        }).ToArray();

        StyleHeaderRow(ws, cols);
        for (int r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            int excelRow = r + 2;
            for (int c = 0; c < headers.Count; c++)
            {
                var v = c < row.Count ? row[c] : null;
                ws.Cell(excelRow, c + 1).Value = FormatTableCell(v);
            }
            ApplyDataRowStyle(ws, excelRow, headers.Count, r % 2 == 1);
        }

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public byte[] ExportTablePdf(TableExportRequest req)
    {
        var headers = req.Headers ?? new List<string>();
        var rows = req.Rows ?? new List<List<object?>>();
        var title = string.IsNullOrWhiteSpace(req.Title) ? "BÁO CÁO DỮ LIỆU MINISIGN" : req.Title.Trim();
        var subtitle = string.IsNullOrWhiteSpace(req.Subtitle)
            ? $"Tổng số dòng: {rows.Count} | Xuất lúc: {FormatDateTime(DateTime.UtcNow)} UTC"
            : req.Subtitle.Trim();

        using var pdf = new LowMemPdfWriter(
            "MINISIGN PKI · XUẤT DỮ LIỆU BẢNG",
            title.ToUpper(CultureInfo.GetCultureInfo("vi-VN")),
            subtitle,
            $"Xuất lúc: {FormatDateTime(DateTime.UtcNow)}",
            "Hệ thống Ký số & Chứng thực PKI MiniSign",
            landscape: headers.Count > 5,
            size: LowMemPdfWriter.SizeFor(headers.Count));

        var weights = Enumerable.Range(0, headers.Count)
            .Select(i => req.ColumnWidths != null && i < req.ColumnWidths.Count && req.ColumnWidths[i] > 0 ? req.ColumnWidths[i] : 1.0)
            .ToArray();
        var strRows = rows
            .Select(r => (IReadOnlyList<string>)Enumerable.Range(0, headers.Count).Select(c => c < r.Count ? FormatTableCell(r[c]) : "").ToArray())
            .ToList();
        pdf.AddTable(headers, weights, strRows);
        return pdf.Finish();
    }

    private static string FormatTableCell(object? value)
    {
        if (value is null) return "";
        if (value is System.Text.Json.JsonElement el)
        {
            return el.ValueKind switch
            {
                System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined => "",
                System.Text.Json.JsonValueKind.String => el.GetString() ?? "",
                System.Text.Json.JsonValueKind.True => "Có",
                System.Text.Json.JsonValueKind.False => "Không",
                _ => el.ToString()
            };
        }
        return value.ToString() ?? "";
    }

    private async Task<string> ResolveOrgNameAsync(CancellationToken ct)
    {
        var org = await db.Orgs.AsNoTracking().FirstOrDefaultAsync(o => o.Id == tenant.OrgId, ct);
        return org?.Name ?? "Tổ chức mặc định";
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
        if (zebra) range.Style.Fill.BackgroundColor = XLColor.FromHtml(ZebraHex);
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        range.Style.Alignment.WrapText = true;
        range.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.InsideBorderColor = XLColor.FromHtml("#E2E8F0");
        range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.OutsideBorderColor = XLColor.FromHtml("#E2E8F0");
    }

    private static string SanitizeSheetName(string name)
    {
        var invalid = new[] { '\\', '/', '?', '*', '[', ']', ':' };
        var clean = new string(name.Where(c => !invalid.Contains(c)).ToArray()).Trim();
        return string.IsNullOrEmpty(clean) ? "DuLieu" : (clean.Length > 31 ? clean[..31] : clean);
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
        return value.Length <= maxLen ? value : value[..maxLen] + "... (đã rút gọn)";
    }
}
