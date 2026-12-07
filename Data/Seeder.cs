using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using MiniSign.Models;
namespace MiniSign.Data;

public static class Seeder
{
    public static async Task SeedAsync(AppDbContext db)
    {
        await db.Database.EnsureCreatedAsync();
        await MigrateSqliteAutoAsync(db);
        await MigratePostgresAsync(db);
        if (!await db.Orgs.AnyAsync(o => o.Id == TenantContext.DefaultOrgId))
        { db.Orgs.Add(new Org { Id = TenantContext.DefaultOrgId, Name = "Demo Ký số", ApiKey = TenantContext.DefaultApiKey }); await db.SaveChangesAsync(); }

        if (!await db.Certificates.AnyAsync())
        {
            using var rsa = RSA.Create(2048);
            var cert = new Certificate
            {
                Subject = "Công ty CP Ô tô Đông Đô",
                Serial = "54c0ffee1234abcd5678",
                PublicKeyPem = rsa.ExportSubjectPublicKeyInfoPem(),
                PrivateKeyPem = rsa.ExportPkcs8PrivateKeyPem(),
                NotBefore = DateTime.Today.AddMonths(-2),
                NotAfter = DateTime.Today.AddYears(3)
            };
            using var rsa2 = RSA.Create(2048);
            var cert2 = new Certificate
            {
                Subject = "Chi nhánh Miền Nam - Đông Đô",
                Serial = "77a1b2c3d4e5f6091122",
                PublicKeyPem = rsa2.ExportSubjectPublicKeyInfoPem(),
                PrivateKeyPem = rsa2.ExportPkcs8PrivateKeyPem(),
                NotBefore = DateTime.Today.AddMonths(-1),
                NotAfter = DateTime.Today.AddYears(3)
            };
            db.Certificates.AddRange(cert, cert2); await db.SaveChangesAsync();

            var content = "Hóa đơn 1C26TAA-00000001 | Tổng: 550,000,000đ";
            var sig = Convert.ToBase64String(rsa.SignData(Encoding.UTF8.GetBytes(content), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();
            db.SignLogs.Add(new SignLog { CertificateId = cert.Id, DocName = "HoaDon_1C26TAA_00000001.xml", Hash = hash, Signature = sig, ContentLength = Encoding.UTF8.GetByteCount(content) });

            var envText = "Hợp đồng nguyên tắc cung ứng thiết bị năm 2026 giữa Công ty CP Ô tô Đông Đô và Đối tác Miền Nam. Giá trị: 1.250.000.000đ.";
            var envHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(envText))).ToLowerInvariant();
            var envSig1 = Convert.ToBase64String(rsa.SignData(Encoding.UTF8.GetBytes(envText), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            var env = new SignEnvelope
            {
                Code = "HS-2026-001",
                DocName = "HopDong_NguyenTac_2026.pdf",
                Content = envText,
                ContentHash = envHash,
                Status = EnvelopeStatus.Pending
            };
            db.SignEnvelopes.Add(env); await db.SaveChangesAsync();

            db.EnvelopeSigners.AddRange(
                new EnvelopeSigner
                {
                    EnvelopeId = env.Id, StepOrder = 1, SignerName = "Nguyễn Minh Hoàng",
                    SignerEmail = "hoang.nm@dongdo.vn", CertificateId = cert.Id,
                    OtpCode = "482910", Status = SignerStatus.Signed,
                    Signature = envSig1, SignedAt = DateTime.UtcNow.AddHours(-2)
                },
                new EnvelopeSigner
                {
                    EnvelopeId = env.Id, StepOrder = 2, SignerName = "Trần Thị Thu Hà",
                    SignerEmail = "ha.ttt@dongdo.vn", CertificateId = cert2.Id,
                    OtpCode = "654321", OtpExpiresAt = DateTime.UtcNow.AddMinutes(30), Status = SignerStatus.Pending
                }
            );
            db.SignLogs.Add(new SignLog { CertificateId = cert.Id, DocName = env.DocName, Hash = envHash, Signature = envSig1, ContentLength = Encoding.UTF8.GetByteCount(envText) });
            await db.SaveChangesAsync();
        }

        await SeedRichEnterpriseDataAsync(db);
    }

    /// <summary>Backfill idempotent 7 chứng thư số doanh nghiệp (VNPT-CA, Viettel-CA, FPT-CA, HSM Cloud, BKAV-CA) và 12 hồ sơ trình ký đa bên.</summary>
    public static async Task SeedRichEnterpriseDataAsync(AppDbContext db)
    {
        var orgId = TenantContext.DefaultOrgId;

        // 1. Backfill 7 chứng thư số (RSA 2048 thực) theo Serial
        var certSpecs = new (string Serial, string Subject, CertStatus Status, int MonthsBefore, int YearsAfter)[]
        {
            ("vnptca202601aabbcc01", "VNPT-CA — Công ty CP Thương mại Số Việt Nhật", CertStatus.Active, 6, 3),
            ("viettelca202602ddeef2", "Viettel-CA — Công ty Logistics VietLog Chính ngạch", CertStatus.Active, 5, 3),
            ("fptca2026031122334403", "FPT-CA — Đại lý Ô tô Hyundai Giải Phóng", CertStatus.Active, 4, 3),
            ("hsmcloud20260455667704", "HSM Cloud — Phòng Kế toán & Tài chính Tổng hợp", CertStatus.Active, 3, 2),
            ("vnptca2026058899001105", "VNPT-CA — KOC Media & Booking Studio", CertStatus.Active, 2, 2),
            ("viettelca202606aabbcc06", "Viettel-CA — Xưởng Dịch vụ & Bảo hành Ô tô", CertStatus.Active, 1, 3),
            ("bkavca2026079988776607", "BKAV-CA — Chi nhánh Kho Thủ Đức (Đã thu hồi)", CertStatus.Revoked, 12, 1)
        };

        var certMap = (await db.Certificates.IgnoreQueryFilters().ToListAsync())
            .GroupBy(c => c.Serial, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var certAdded = false;
        foreach (var (serial, subject, status, mb, ya) in certSpecs)
        {
            if (!certMap.ContainsKey(serial))
            {
                using var rsa = RSA.Create(2048);
                var c = new Certificate
                {
                    OrgId = orgId,
                    Subject = subject,
                    Serial = serial,
                    PublicKeyPem = rsa.ExportSubjectPublicKeyInfoPem(),
                    PrivateKeyPem = rsa.ExportPkcs8PrivateKeyPem(),
                    Algorithm = "SHA256withRSA",
                    NotBefore = DateTime.Today.AddMonths(-mb),
                    NotAfter = DateTime.Today.AddYears(ya),
                    Status = status
                };
                db.Certificates.Add(c);
                certMap[serial] = c;
                certAdded = true;
            }
        }
        if (certAdded) await db.SaveChangesAsync();

        static string SignText(Certificate cert, string text)
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(cert.PrivateKeyPem);
            var sig = rsa.SignData(Encoding.UTF8.GetBytes(text), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            return Convert.ToBase64String(sig);
        }

        static string Sha256Hex(string text)
            => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

        // 2. Backfill 12 hồ sơ trình ký đa bước (HS-2026-DS01..12)
        var existingEnvs = (await db.SignEnvelopes.IgnoreQueryFilters().Where(e => e.OrgId == orgId).Select(e => e.Code).ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existingLogs = (await db.SignLogs.IgnoreQueryFilters().Where(l => l.OrgId == orgId)
            .Select(l => new { l.CertificateId, l.DocName, l.Hash }).ToListAsync())
            .Select(l => $"{l.CertificateId}|{l.DocName}|{l.Hash}")
            .ToHashSet();

        var now = DateTime.UtcNow;

        async Task EnsureEnvelopeAsync(
            string code, string docName, string content, EnvelopeStatus status, int daysAgo, DateTime? completedAt,
            params (string Name, string Email, string CertSerial, SignerStatus SStatus, int? SignedDaysAgo, string? RejectReason)[] signers)
        {
            if (existingEnvs.Contains(code)) return;

            var hash = Sha256Hex(content);
            var env = new SignEnvelope
            {
                OrgId = orgId,
                Code = code,
                DocName = docName,
                Content = content,
                ContentHash = hash,
                Status = status,
                CreatedAt = now.AddDays(-daysAgo),
                CompletedAt = completedAt
            };
            db.SignEnvelopes.Add(env);
            await db.SaveChangesAsync();

            for (int i = 0; i < signers.Length; i++)
            {
                var (name, email, serial, sStatus, sDays, rejReason) = signers[i];
                var cert = certMap[serial];
                string? sig = null;
                if (sStatus == SignerStatus.Signed)
                {
                    sig = SignText(cert, content);
                    var logKey = $"{cert.Id}|{docName}|{hash}";
                    if (!existingLogs.Contains(logKey))
                    {
                        db.SignLogs.Add(new SignLog
                        {
                            OrgId = orgId,
                            CertificateId = cert.Id,
                            DocName = docName,
                            Hash = hash,
                            Signature = sig,
                            ContentLength = Encoding.UTF8.GetByteCount(content),
                            CreatedAt = now.AddDays(-(sDays ?? daysAgo))
                        });
                        existingLogs.Add(logKey);
                    }
                }

                db.EnvelopeSigners.Add(new EnvelopeSigner
                {
                    OrgId = orgId,
                    EnvelopeId = env.Id,
                    StepOrder = i + 1,
                    SignerName = name,
                    SignerEmail = email,
                    CertificateId = cert.Id,
                    OtpCode = sStatus == SignerStatus.Pending ? "739104" : "",
                    OtpExpiresAt = sStatus == SignerStatus.Pending ? now.AddHours(12) : null,
                    Status = sStatus,
                    Signature = sig,
                    SignedAt = sStatus == SignerStatus.Signed ? now.AddDays(-(sDays ?? daysAgo)) : null,
                    RejectReason = rejReason
                });
            }
            await db.SaveChangesAsync();
            existingEnvs.Add(code);
        }

        await EnsureEnvelopeAsync("HS-2026-DS01", "HopDong_1688_DenManHinh_LOT01.pdf",
            "Sales Contract 1688 #SC-2026-01: 1,200 Đèn treo màn hình LED Asymmetric Pro, điều kiện CIF Cát Lái, kèm C/O Form E. Tổng giá trị: 185,000,000 VND.",
            EnvelopeStatus.Completed, 26, now.AddDays(-25),
            ("Lê Quang Minh", "minh.lq@vietnhattrade.vn", "vnptca202601aabbcc01", SignerStatus.Signed, 26, null),
            ("Trần Bảo Ngọc (KTT)", "ngoc.tb@vietnhattrade.vn", "hsmcloud20260455667704", SignerStatus.Signed, 25, null));

        await EnsureEnvelopeAsync("HS-2026-DS02", "HD_UyThacNK_VietLog_2026.pdf",
            "Hợp đồng Ủy thác Nhập khẩu Chính ngạch số 02/UTNK-2026 giữa Công ty Thương mại Số Việt Nhật và VietLog Chính ngạch (Cửa khẩu Hữu Nghị & Cảng Cát Lái).",
            EnvelopeStatus.Completed, 22, now.AddDays(-21),
            ("Lê Quang Minh", "minh.lq@vietnhattrade.vn", "vnptca202601aabbcc01", SignerStatus.Signed, 22, null),
            ("Phạm Đức Anh (VietLog)", "anh.pd@vietlog.vn", "viettelca202602ddeef2", SignerStatus.Signed, 21, null));

        await EnsureEnvelopeAsync("HS-2026-DS03", "HD_Booking_KOC_MegaLive1212.pdf",
            "Hợp đồng Booking Livestream & Tiếp thị liên kết KOC chiến dịch Mega Live 12/12 TikTok Shop. Thù lao cố định 25,000,000 VND (khấu trừ 10% thuế TNCN).",
            EnvelopeStatus.Pending, 5, null,
            ("Nguyễn Thảo Vy (Marketing)", "vy.nt@vietnhattrade.vn", "vnptca202601aabbcc01", SignerStatus.Signed, 5, null),
            ("Hoàng Khánh Linh (KOC Studio)", "linh.hk@kocmedia.vn", "vnptca2026058899001105", SignerStatus.Pending, null, null));

        await EnsureEnvelopeAsync("HS-2026-DS04", "HD_MuaBanXe_Creta_SR088.pdf",
            "Hợp đồng Mua bán Xe Ô tô Hyundai Creta 1.5 Đặc biệt số HD-SR-2026-088. Tổng giá trị thanh toán: 715,000,000 VND (đã bao gồm VAT 10%).",
            EnvelopeStatus.Completed, 10, now.AddDays(-9),
            ("Vũ Tuấn Kiệt (Showroom GP)", "kiet.vt@hyundaigiaiphong.vn", "fptca2026031122334403", SignerStatus.Signed, 10, null),
            ("Trần Bảo Ngọc (KTT)", "ngoc.tb@vietnhattrade.vn", "hsmcloud20260455667704", SignerStatus.Signed, 9, null));

        await EnsureEnvelopeAsync("HS-2026-DS05", "HD_DaiLy_HyundaiGiaiPhong_2026.pdf",
            "Hợp đồng Nguyên tắc Đại lý Phân phối Phụ tùng Chính hãng Hyundai năm 2026 — Hạn mức tín dụng công nợ 500,000,000 VND, kỳ đối soát 30 ngày.",
            EnvelopeStatus.Pending, 7, null,
            ("Lê Quang Minh", "minh.lq@vietnhattrade.vn", "vnptca202601aabbcc01", SignerStatus.Signed, 7, null),
            ("Vũ Tuấn Kiệt (Showroom GP)", "kiet.vt@hyundaigiaiphong.vn", "fptca2026031122334403", SignerStatus.Pending, null, null),
            ("Trần Bảo Ngọc (KTT)", "ngoc.tb@vietnhattrade.vn", "hsmcloud20260455667704", SignerStatus.Waiting, null, null));

        await EnsureEnvelopeAsync("HS-2026-DS06", "BB_DoiChieuCongNo_TikTokShop_Q4.pdf",
            "Biên bản Đối chiếu Công nợ Sàn TikTok Shop VN kỳ Q4/2026 (mã DS-2026-TT01). Tổng doanh thu đối soát: 154,000,000 VND, đã giải ngân: 145,000,000 VND.",
            EnvelopeStatus.Completed, 18, now.AddDays(-17),
            ("Trần Bảo Ngọc (KTT)", "ngoc.tb@vietnhattrade.vn", "hsmcloud20260455667704", SignerStatus.Signed, 18, null),
            ("Lê Quang Minh", "minh.lq@vietnhattrade.vn", "vnptca202601aabbcc01", SignerStatus.Signed, 17, null));

        await EnsureEnvelopeAsync("HS-2026-DS07", "BB_DoiChieuCongNo_GiaiPhong_T11.pdf",
            "Biên bản Đối chiếu Công nợ Đại lý Hyundai Giải Phóng tháng 11/2026 (mã DS-2026-GP01). Dư nợ cuối kỳ xác nhận: 295,000,000 VND.",
            EnvelopeStatus.Pending, 3, null,
            ("Vũ Tuấn Kiệt (Showroom GP)", "kiet.vt@hyundaigiaiphong.vn", "fptca2026031122334403", SignerStatus.Pending, null, null),
            ("Trần Bảo Ngọc (KTT)", "ngoc.tb@vietnhattrade.vn", "hsmcloud20260455667704", SignerStatus.Waiting, null, null));

        await EnsureEnvelopeAsync("HS-2026-DS08", "HD_QuaTangB2B_TechCorp_500Bo.pdf",
            "Hợp đồng Cung cấp 500 Bộ Quà tặng Doanh nghiệp B2B Tech Kit (Đèn màn hình + Hub USB-C + Bình giữ nhiệt khắc logo). Giá trị: 185,000,000 VND.",
            EnvelopeStatus.Completed, 14, now.AddDays(-13),
            ("Lê Quang Minh", "minh.lq@vietnhattrade.vn", "vnptca202601aabbcc01", SignerStatus.Signed, 14, null),
            ("Trần Bảo Ngọc (KTT)", "ngoc.tb@vietnhattrade.vn", "hsmcloud20260455667704", SignerStatus.Signed, 13, null));

        await EnsureEnvelopeAsync("HS-2026-DS09", "PL_GiaSan_TMDT_Q4_2026.pdf",
            "Phụ lục Đề xuất Điều chỉnh Giá Sàn Chiến dịch Flash Sale TikTok & Shopee tháng 12/2026 — giảm sâu dưới giá sàn Floor-Guardrail.",
            EnvelopeStatus.Rejected, 8, null,
            ("Nguyễn Thảo Vy (Marketing)", "vy.nt@vietnhattrade.vn", "vnptca202601aabbcc01", SignerStatus.Signed, 8, null),
            ("Trần Bảo Ngọc (KTT)", "ngoc.tb@vietnhattrade.vn", "hsmcloud20260455667704", SignerStatus.Rejected, null, "Chưa đạt biên lợi nhuận sàn tối thiểu 18% theo guardrail."));

        await EnsureEnvelopeAsync("HS-2026-DS10", "BB_NghiemThu_BaoHanh_RO2026_0142.pdf",
            "Biên bản Nghiệm thu Quyết toán Lệnh Sửa chữa Bảo hành RO-2026-0142 (thay má phanh gốm & công KTV). Tổng chi phí quyết toán: 11,500,000 VND.",
            EnvelopeStatus.Completed, 6, now.AddDays(-6),
            ("Đặng Quốc Huy (Xưởng DV)", "huy.dq@xuongdichvu.vn", "viettelca202606aabbcc06", SignerStatus.Signed, 6, null),
            ("Trần Bảo Ngọc (KTT)", "ngoc.tb@vietnhattrade.vn", "hsmcloud20260455667704", SignerStatus.Signed, 6, null));

        await EnsureEnvelopeAsync("HS-2026-DS11", "HD_VanChuyen_CatLai_LOT02.pdf",
            "Hợp đồng Vận chuyển Container 20ft Cảng Cát Lái — Kho Thủ Đức & Kho Long Biên cho lô Hub USB-C LOT-CO-2026-02.",
            EnvelopeStatus.Pending, 4, null,
            ("Phạm Đức Anh (VietLog)", "anh.pd@vietlog.vn", "viettelca202602ddeef2", SignerStatus.Signed, 4, null),
            ("Lê Quang Minh", "minh.lq@vietnhattrade.vn", "vnptca202601aabbcc01", SignerStatus.Pending, null, null));

        await EnsureEnvelopeAsync("HS-2026-DS12", "NDA_NCC_ThamQuyen_2026.pdf",
            "Thỏa thuận Bảo mật Thông số Kỹ thuật & Cam kết Hồ sơ C/O Form E chuẩn GS1 giữa Thương mại Số Việt Nhật và Xưởng Thâm Quyến.",
            EnvelopeStatus.Completed, 28, now.AddDays(-27),
            ("Lê Quang Minh", "minh.lq@vietnhattrade.vn", "vnptca202601aabbcc01", SignerStatus.Signed, 28, null),
            ("Phạm Đức Anh (VietLog)", "anh.pd@vietlog.vn", "viettelca202602ddeef2", SignerStatus.Signed, 27, null));
    }

    private static async Task MigrateSqliteAutoAsync(AppDbContext db)
    {
        if (!db.Database.IsSqlite()) return;
        var sql = new[]
        {
            "CREATE TABLE IF NOT EXISTS \"SignEnvelopes\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_SignEnvelopes\" PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"Code\" TEXT NOT NULL, \"DocName\" TEXT NOT NULL, \"Content\" TEXT NOT NULL, \"ContentHash\" TEXT NOT NULL, \"Status\" INTEGER NOT NULL, \"CreatedAt\" TEXT NOT NULL, \"CompletedAt\" TEXT NULL)",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SignEnvelopes_OrgId_Code\" ON \"SignEnvelopes\" (\"OrgId\", \"Code\")",
            "CREATE TABLE IF NOT EXISTS \"EnvelopeSigners\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_EnvelopeSigners\" PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"EnvelopeId\" INTEGER NOT NULL, \"StepOrder\" INTEGER NOT NULL, \"SignerName\" TEXT NOT NULL, \"SignerEmail\" TEXT NOT NULL, \"CertificateId\" INTEGER NOT NULL, \"OtpCode\" TEXT NOT NULL, \"OtpExpiresAt\" TEXT NULL, \"Status\" INTEGER NOT NULL, \"Signature\" TEXT NULL, \"SignedAt\" TEXT NULL, \"RejectReason\" TEXT NULL)",
            "ALTER TABLE \"EnvelopeSigners\" ADD COLUMN \"OtpExpiresAt\" TEXT NULL",
            "CREATE INDEX IF NOT EXISTS \"IX_EnvelopeSigners_EnvelopeId_StepOrder\" ON \"EnvelopeSigners\" (\"EnvelopeId\", \"StepOrder\")"
        };
        foreach (var s in sql)
        {
            try { await db.Database.ExecuteSqlRawAsync(s); }
            catch (Exception ex) { Serilog.Log.Debug("MigrateSqliteAutoAsync skipped: {Msg}", ex.Message); }
        }
    }

    private static async Task MigratePostgresAsync(AppDbContext db)
    {
        if (!db.Database.IsNpgsql()) return;
        var def = TenantContext.DefaultOrgId;
        var tables = new[] { "Certificates", "SignLogs", "SignEnvelopes", "EnvelopeSigners" };
        var sql = new List<string> {
            "CREATE TABLE IF NOT EXISTS minisign.\"Orgs\" (\"Id\" uuid PRIMARY KEY, \"Name\" text NOT NULL DEFAULT '', \"ApiKey\" text NOT NULL DEFAULT '', \"CreatedAt\" timestamp NOT NULL DEFAULT now())",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_Orgs_ApiKey\" ON minisign.\"Orgs\" (\"ApiKey\")",
            $"CREATE TABLE IF NOT EXISTS minisign.\"SignEnvelopes\" (\"Id\" serial PRIMARY KEY, \"OrgId\" uuid NOT NULL DEFAULT '{def}', \"Code\" text NOT NULL DEFAULT '', \"DocName\" text NOT NULL DEFAULT '', \"Content\" text NOT NULL DEFAULT '', \"ContentHash\" text NOT NULL DEFAULT '', \"Status\" integer NOT NULL DEFAULT 1, \"CreatedAt\" timestamp NOT NULL DEFAULT now(), \"CompletedAt\" timestamp NULL)",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SignEnvelopes_OrgId_Code\" ON minisign.\"SignEnvelopes\" (\"OrgId\", \"Code\")",
            $"CREATE TABLE IF NOT EXISTS minisign.\"EnvelopeSigners\" (\"Id\" serial PRIMARY KEY, \"OrgId\" uuid NOT NULL DEFAULT '{def}', \"EnvelopeId\" integer NOT NULL, \"StepOrder\" integer NOT NULL, \"SignerName\" text NOT NULL DEFAULT '', \"SignerEmail\" text NOT NULL DEFAULT '', \"CertificateId\" integer NOT NULL, \"OtpCode\" text NOT NULL DEFAULT '', \"OtpExpiresAt\" timestamp NULL, \"Status\" integer NOT NULL DEFAULT 0, \"Signature\" text NULL, \"SignedAt\" timestamp NULL, \"RejectReason\" text NULL)",
            "ALTER TABLE minisign.\"EnvelopeSigners\" ADD COLUMN IF NOT EXISTS \"OtpExpiresAt\" timestamp NULL",
            "CREATE INDEX IF NOT EXISTS \"IX_EnvelopeSigners_EnvelopeId_StepOrder\" ON minisign.\"EnvelopeSigners\" (\"EnvelopeId\", \"StepOrder\")"
        };
        foreach (var t in tables) sql.Add($"ALTER TABLE minisign.\"{t}\" ADD COLUMN IF NOT EXISTS \"OrgId\" uuid NOT NULL DEFAULT '{def}'");
        foreach (var s in sql)
        {
            try { await db.Database.ExecuteSqlRawAsync(s); }
            catch (Exception ex) { Serilog.Log.Debug("MigratePostgresAsync skipped statement: {Msg}", ex.Message); }
        }
    }
}
