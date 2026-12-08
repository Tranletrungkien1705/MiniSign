using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using MiniSign.Models;

namespace MiniSign.Data;

public static class Seeder
{
    public static readonly Guid SouthOrgId = new("dddddddd-0000-4000-8000-000000000002");

    public static async Task SeedAsync(AppDbContext db)
    {
        await db.Database.EnsureCreatedAsync();
        await MigrateSqliteAutoAsync(db);
        await MigratePostgresAsync(db);

        if (!await db.Orgs.AnyAsync(o => o.Id == TenantContext.DefaultOrgId))
        {
            db.Orgs.Add(new Org
            {
                Id = TenantContext.DefaultOrgId,
                Code = "ORG-DEFAULT",
                Name = "Demo Ký số (Trụ sở chính)",
                ApiKey = TenantContext.DefaultApiKey,
                TaxCode = "0108998877",
                LegalRepresentative = "Lê Quang Minh",
                Address = "Tầng 12, Tòa nhà VinaSign Tower, Cầu Giấy, Hà Nội",
                OtpChannel = "Email",
                IsActive = true
            });
            await db.SaveChangesAsync();
        }

        if (!await db.Orgs.AnyAsync(o => o.Id == SouthOrgId))
        {
            db.Orgs.Add(new Org
            {
                Id = SouthOrgId,
                Code = "ORG-SOUTH",
                Name = "VinaSign Miền Nam (CN TP.HCM)",
                ApiKey = "demo-sign-south",
                TaxCode = "0312889901",
                LegalRepresentative = "Phạm Đức Anh",
                Address = "Khu Công nghệ cao, TP. Thủ Đức, TP. Hồ Chí Minh",
                OtpChannel = "Email",
                IsActive = true
            });
            await db.SaveChangesAsync();
        }

        if (!await db.Certificates.AnyAsync())
        {
            using var rsa = RSA.Create(2048);
            var cert = new Certificate
            {
                Subject = "Công ty CP Ô tô Đông Đô",
                Serial = "54c0ffee1234abcd5678",
                ProviderName = "Internal PKI",
                TaxCode = "0102345678",
                KeySize = 2048,
                ThumbprintSha256 = Sha256Hex("54c0ffee1234abcd5678"),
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
                ProviderName = "Internal PKI",
                TaxCode = "0102345678-001",
                KeySize = 2048,
                ThumbprintSha256 = Sha256Hex("77a1b2c3d4e5f6091122"),
                PublicKeyPem = rsa2.ExportSubjectPublicKeyInfoPem(),
                PrivateKeyPem = rsa2.ExportPkcs8PrivateKeyPem(),
                NotBefore = DateTime.Today.AddMonths(-1),
                NotAfter = DateTime.Today.AddYears(3)
            };
            db.Certificates.AddRange(cert, cert2);
            await db.SaveChangesAsync();

            var content = "Hóa đơn 1C26TAA-00000001 | Tổng: 550,000,000đ";
            var sig = Convert.ToBase64String(rsa.SignData(Encoding.UTF8.GetBytes(content), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            var hash = Sha256Hex(content);
            db.SignLogs.Add(new SignLog
            {
                CertificateId = cert.Id,
                DocName = "HoaDon_1C26TAA_00000001.xml",
                Hash = hash,
                Signature = sig,
                ContentLength = Encoding.UTF8.GetByteCount(content),
                SignerName = cert.Subject,
                ActionType = "Sign",
                AuthMethod = "RSA-2048"
            });

            var envText = "Hợp đồng nguyên tắc cung ứng thiết bị năm 2026 giữa Công ty CP Ô tô Đông Đô và Đối tác Miền Nam. Giá trị: 1.250.000.000đ.";
            var envHash = Sha256Hex(envText);
            var envSig1 = Convert.ToBase64String(rsa.SignData(Encoding.UTF8.GetBytes(envText), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            var env = new SignEnvelope
            {
                Code = "HS-2026-001",
                DocName = "HopDong_NguyenTac_2026.pdf",
                Category = "Hợp đồng nguyên tắc",
                RoutingMode = "Sequential",
                Content = envText,
                ContentHash = envHash,
                Status = EnvelopeStatus.Pending,
                WorkflowStage = WorkflowStage.Signer1Signed,
                SlaHours = 72,
                SentAt = DateTime.UtcNow.AddHours(-4),
                ExpiresAt = DateTime.UtcNow.AddDays(5)
            };
            db.SignEnvelopes.Add(env);
            await db.SaveChangesAsync();

            db.EnvelopeSigners.AddRange(
                new EnvelopeSigner
                {
                    EnvelopeId = env.Id, StepOrder = 1, SignerName = "Nguyễn Minh Hoàng",
                    SignerEmail = "hoang.nm@dongdo.vn", RoleName = "Đại diện Bên A", AuthMethod = "EmailOTP",
                    CertificateId = cert.Id, OtpCode = "482910", Status = SignerStatus.Signed,
                    Signature = envSig1, ActivatedAt = DateTime.UtcNow.AddHours(-4), SignedAt = DateTime.UtcNow.AddHours(-2)
                },
                new EnvelopeSigner
                {
                    EnvelopeId = env.Id, StepOrder = 2, SignerName = "Trần Thị Thu Hà",
                    SignerEmail = "ha.ttt@dongdo.vn", RoleName = "Kế toán trưởng", AuthMethod = "EmailOTP",
                    CertificateId = cert2.Id, OtpCode = "654321", OtpExpiresAt = DateTime.UtcNow.AddMinutes(30),
                    Status = SignerStatus.Pending, ActivatedAt = DateTime.UtcNow.AddHours(-2)
                }
            );
            db.SignLogs.Add(new SignLog
            {
                CertificateId = cert.Id,
                EnvelopeId = env.Id,
                EnvelopeCode = env.Code,
                SignerName = "Nguyễn Minh Hoàng",
                DocName = env.DocName,
                Hash = envHash,
                Signature = envSig1,
                ContentLength = Encoding.UTF8.GetByteCount(envText),
                ActionType = "EnvelopeStep",
                AuthMethod = "EmailOTP"
            });
            await db.SaveChangesAsync();
        }

        await SeedRichEnterpriseDataAsync(db);
    }

    /// <summary>Backfill idempotent 7 chứng thư số doanh nghiệp, 12 hồ sơ trình ký đa bên, danh bạ người ký & dữ liệu chi nhánh.</summary>
    public static async Task SeedRichEnterpriseDataAsync(AppDbContext db)
    {
        var orgId = TenantContext.DefaultOrgId;

        // 1. Backfill 7 chứng thư số (RSA 2048 thực) theo Serial — đủ các rổ hết hạn 7/30/90 ngày & thu hồi
        var certSpecs = new (string Serial, string Subject, string Provider, string TaxCode, CertStatus Status, int MonthsBefore, int? DaysAfter, int YearsAfter, string? RevokeReason, string? RevokeNote)[]
        {
            ("vnptca202601aabbcc01", "VNPT-CA — Công ty CP Thương mại Số Việt Nhật", "VNPT SmartCA", "0108998877", CertStatus.Active, 6, null, 3, null, null),
            ("viettelca202602ddeef2", "Viettel-CA — Công ty Logistics VietLog Chính ngạch", "Viettel-CA", "0312556677", CertStatus.Active, 5, null, 3, null, null),
            ("fptca2026031122334403", "FPT-CA — Đại lý Ô tô Hyundai Giải Phóng", "FPT.CA", "0106677889", CertStatus.Active, 10, 65, 0, null, null),
            ("hsmcloud20260455667704", "HSM Cloud — Phòng Kế toán & Tài chính Tổng hợp", "VinaSign HSM", "0108998877", CertStatus.Active, 3, null, 2, null, null),
            ("vnptca2026058899001105", "VNPT-CA — KOC Media & Booking Studio", "VNPT SmartCA", "0317788990", CertStatus.Active, 11, 21, 0, null, null),
            ("viettelca202606aabbcc06", "Viettel-CA — Xưởng Dịch vụ & Bảo hành Ô tô", "Viettel-CA", "0109988771", CertStatus.Active, 12, 5, 0, null, null),
            ("bkavca2026079988776607", "BKAV-CA — Chi nhánh Kho Thủ Đức (Đã thu hồi)", "BKAV-CA", "0312889901", CertStatus.Revoked, 12, null, 1, "KEY_COMPROMISE", "Thu hồi khóa cũ khi nâng cấp HSM Cloud")
        };

        var certMap = (await db.Certificates.IgnoreQueryFilters().ToListAsync())
            .GroupBy(c => c.Serial, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var certChanged = false;
        foreach (var spec in certSpecs)
        {
            if (!certMap.TryGetValue(spec.Serial, out var existing))
            {
                using var rsa = RSA.Create(2048);
                var notAfter = spec.DaysAfter.HasValue ? DateTime.Today.AddDays(spec.DaysAfter.Value) : DateTime.Today.AddYears(spec.YearsAfter);
                var c = new Certificate
                {
                    OrgId = orgId,
                    Subject = spec.Subject,
                    Serial = spec.Serial,
                    ProviderName = spec.Provider,
                    TaxCode = spec.TaxCode,
                    KeySize = 2048,
                    ThumbprintSha256 = Sha256Hex(spec.Serial),
                    PublicKeyPem = rsa.ExportSubjectPublicKeyInfoPem(),
                    PrivateKeyPem = rsa.ExportPkcs8PrivateKeyPem(),
                    Algorithm = "SHA256withRSA",
                    NotBefore = DateTime.Today.AddMonths(-spec.MonthsBefore),
                    NotAfter = notAfter,
                    Status = spec.Status,
                    RevokedAt = spec.Status == CertStatus.Revoked ? DateTime.UtcNow.AddDays(-10) : null,
                    RevocationReasonCode = spec.RevokeReason,
                    RevocationNote = spec.RevokeNote
                };
                db.Certificates.Add(c);
                certMap[spec.Serial] = c;
                certChanged = true;
            }
            else if (string.IsNullOrWhiteSpace(existing.ThumbprintSha256))
            {
                existing.ProviderName = spec.Provider;
                existing.TaxCode = spec.TaxCode;
                existing.ThumbprintSha256 = Sha256Hex(spec.Serial);
                if (spec.Status == CertStatus.Revoked && !existing.RevokedAt.HasValue)
                {
                    existing.RevokedAt = DateTime.UtcNow.AddDays(-10);
                    existing.RevocationReasonCode = spec.RevokeReason;
                    existing.RevocationNote = spec.RevokeNote;
                }
                certChanged = true;
            }
        }
        if (certChanged) await db.SaveChangesAsync();

        static string SignText(Certificate cert, string text)
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(cert.PrivateKeyPem);
            var sig = rsa.SignData(Encoding.UTF8.GetBytes(text), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            return Convert.ToBase64String(sig);
        }

        // 2. Backfill 12 hồ sơ trình ký đa bước (HS-2026-DS01..12)
        var existingEnvs = (await db.SignEnvelopes.IgnoreQueryFilters().Where(e => e.OrgId == orgId).Select(e => e.Code).ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existingLogs = (await db.SignLogs.IgnoreQueryFilters().Where(l => l.OrgId == orgId)
            .Select(l => new { l.CertificateId, l.DocName, l.Hash }).ToListAsync())
            .Select(l => $"{l.CertificateId}|{l.DocName}|{l.Hash}")
            .ToHashSet();

        var now = DateTime.UtcNow;

        async Task EnsureEnvelopeAsync(
            string code, string docName, string category, string content, EnvelopeStatus status, WorkflowStage stage,
            int daysAgo, DateTime? completedAt, int expiresOffsetDays,
            params (string Name, string Email, string Role, string CertSerial, SignerStatus SStatus, double? SignedHoursAfterCreate, string? RejectReason)[] signers)
        {
            if (existingEnvs.Contains(code)) return;

            var hash = Sha256Hex(content);
            var createdAt = now.AddDays(-daysAgo);
            var env = new SignEnvelope
            {
                OrgId = orgId,
                Code = code,
                DocName = docName,
                Category = category,
                RoutingMode = "Sequential",
                Content = content,
                ContentHash = hash,
                Status = status,
                WorkflowStage = stage,
                SlaHours = 72,
                CreatedAt = createdAt,
                SentAt = createdAt,
                ExpiresAt = createdAt.AddDays(expiresOffsetDays),
                CompletedAt = completedAt,
                DeclinedAt = status == EnvelopeStatus.Rejected ? createdAt.AddHours(10) : null,
                DeclineReason = status == EnvelopeStatus.Rejected ? signers.FirstOrDefault(s => s.SStatus == SignerStatus.Rejected).RejectReason : null
            };
            db.SignEnvelopes.Add(env);
            await db.SaveChangesAsync();

            DateTime? prevSignedAt = createdAt;
            for (int i = 0; i < signers.Length; i++)
            {
                var (name, email, role, serial, sStatus, sHours, rejReason) = signers[i];
                var cert = certMap[serial];
                string? sig = null;
                DateTime? signedAt = sStatus == SignerStatus.Signed && sHours.HasValue ? createdAt.AddHours(sHours.Value) : null;
                DateTime? activatedAt = i == 0 ? createdAt : prevSignedAt;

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
                            EnvelopeId = env.Id,
                            EnvelopeCode = code,
                            SignerName = name,
                            DocName = docName,
                            Hash = hash,
                            Signature = sig,
                            ContentLength = Encoding.UTF8.GetByteCount(content),
                            ActionType = "EnvelopeStep",
                            AuthMethod = "EmailOTP",
                            CreatedAt = signedAt ?? createdAt
                        });
                        existingLogs.Add(logKey);
                    }
                    prevSignedAt = signedAt ?? prevSignedAt;
                }

                db.EnvelopeSigners.Add(new EnvelopeSigner
                {
                    OrgId = orgId,
                    EnvelopeId = env.Id,
                    StepOrder = i + 1,
                    SignerName = name,
                    SignerEmail = email,
                    RoleName = role,
                    AuthMethod = "EmailOTP",
                    CertificateId = cert.Id,
                    OtpCode = sStatus == SignerStatus.Pending ? "739104" : "",
                    OtpExpiresAt = sStatus == SignerStatus.Pending ? now.AddHours(12) : null,
                    Status = sStatus,
                    Signature = sig,
                    ActivatedAt = activatedAt,
                    SignedAt = signedAt,
                    RejectReason = rejReason
                });
            }
            await db.SaveChangesAsync();
            existingEnvs.Add(code);
        }

        await EnsureEnvelopeAsync("HS-2026-DS01", "HopDong_1688_DenManHinh_LOT01.pdf", "Hợp đồng ngoại thương",
            "Sales Contract 1688 #SC-2026-01: 1,200 Đèn treo màn hình LED Asymmetric Pro, điều kiện CIF Cát Lái, kèm C/O Form E. Tổng giá trị: 185,000,000 VND.",
            EnvelopeStatus.Completed, WorkflowStage.Completed, 26, now.AddDays(-26).AddHours(14), 10,
            ("Lê Quang Minh", "minh.lq@vietnhattrade.vn", "Giám đốc", "vnptca202601aabbcc01", SignerStatus.Signed, 4, null),
            ("Trần Bảo Ngọc (KTT)", "ngoc.tb@vietnhattrade.vn", "Kế toán trưởng", "hsmcloud20260455667704", SignerStatus.Signed, 14, null));

        await EnsureEnvelopeAsync("HS-2026-DS02", "HD_UyThacNK_VietLog_2026.pdf", "Hợp đồng Logistics",
            "Hợp đồng Ủy thác Nhập khẩu Chính ngạch số 02/UTNK-2026 giữa Công ty Thương mại Số Việt Nhật và VietLog Chính ngạch (Cửa khẩu Hữu Nghị & Cảng Cát Lái).",
            EnvelopeStatus.Completed, WorkflowStage.Completed, 22, now.AddDays(-22).AddHours(19), 10,
            ("Lê Quang Minh", "minh.lq@vietnhattrade.vn", "Bên ủy thác", "vnptca202601aabbcc01", SignerStatus.Signed, 6, null),
            ("Phạm Đức Anh (VietLog)", "anh.pd@vietlog.vn", "Bên nhận ủy thác", "viettelca202602ddeef2", SignerStatus.Signed, 19, null));

        await EnsureEnvelopeAsync("HS-2026-DS03", "HD_Booking_KOC_MegaLive1212.pdf", "Hợp đồng dịch vụ",
            "Hợp đồng Booking Livestream & Tiếp thị liên kết KOC chiến dịch Mega Live 12/12 TikTok Shop. Thù lao cố định 25,000,000 VND (khấu trừ 10% thuế TNCN).",
            EnvelopeStatus.Pending, WorkflowStage.Signer1Signed, 5, null, 12,
            ("Nguyễn Thảo Vy (Marketing)", "vy.nt@vietnhattrade.vn", "Trưởng phòng MKT", "vnptca202601aabbcc01", SignerStatus.Signed, 3, null),
            ("Hoàng Khánh Linh (KOC Studio)", "linh.hk@kocmedia.vn", "Đối tác KOC", "vnptca2026058899001105", SignerStatus.Pending, null, null));

        await EnsureEnvelopeAsync("HS-2026-DS04", "HD_MuaBanXe_Creta_SR088.pdf", "Hợp đồng mua bán",
            "Hợp đồng Mua bán Xe Ô tô Hyundai Creta 1.5 Đặc biệt số HD-SR-2026-088. Tổng giá trị thanh toán: 715,000,000 VND (đã bao gồm VAT 10%).",
            EnvelopeStatus.Completed, WorkflowStage.Completed, 10, now.AddDays(-10).AddHours(8), 7,
            ("Vũ Tuấn Kiệt (Showroom GP)", "kiet.vt@hyundaigiaiphong.vn", "Đại diện bán hàng", "fptca2026031122334403", SignerStatus.Signed, 2, null),
            ("Trần Bảo Ngọc (KTT)", "ngoc.tb@vietnhattrade.vn", "Kế toán trưởng", "hsmcloud20260455667704", SignerStatus.Signed, 8, null));

        await EnsureEnvelopeAsync("HS-2026-DS05", "HD_DaiLy_HyundaiGiaiPhong_2026.pdf", "Hợp đồng đại lý",
            "Hợp đồng Nguyên tắc Đại lý Phân phối Phụ tùng Chính hãng Hyundai năm 2026 — Hạn mức tín dụng công nợ 500,000,000 VND, kỳ đối soát 30 ngày.",
            EnvelopeStatus.Pending, WorkflowStage.Signer1Signed, 7, null, 14,
            ("Lê Quang Minh", "minh.lq@vietnhattrade.vn", "Giám đốc", "vnptca202601aabbcc01", SignerStatus.Signed, 5, null),
            ("Vũ Tuấn Kiệt (Showroom GP)", "kiet.vt@hyundaigiaiphong.vn", "Đại lý ký nhận", "fptca2026031122334403", SignerStatus.Pending, null, null),
            ("Trần Bảo Ngọc (KTT)", "ngoc.tb@vietnhattrade.vn", "Kiểm soát tài chính", "hsmcloud20260455667704", SignerStatus.Waiting, null, null));

        await EnsureEnvelopeAsync("HS-2026-DS06", "BB_DoiChieuCongNo_TikTokShop_Q4.pdf", "Đối chiếu công nợ",
            "Biên bản Đối chiếu Công nợ Sàn TikTok Shop VN kỳ Q4/2026 (mã DS-2026-TT01). Tổng doanh thu đối soát: 154,000,000 VND, đã giải ngân: 145,000,000 VND.",
            EnvelopeStatus.Completed, WorkflowStage.Completed, 18, now.AddDays(-18).AddHours(11), 7,
            ("Trần Bảo Ngọc (KTT)", "ngoc.tb@vietnhattrade.vn", "Kế toán trưởng", "hsmcloud20260455667704", SignerStatus.Signed, 4, null),
            ("Lê Quang Minh", "minh.lq@vietnhattrade.vn", "Giám đốc duyệt", "vnptca202601aabbcc01", SignerStatus.Signed, 11, null));

        await EnsureEnvelopeAsync("HS-2026-DS07", "BB_DoiChieuCongNo_GiaiPhong_T11.pdf", "Đối chiếu công nợ",
            "Biên bản Đối chiếu Công nợ Đại lý Hyundai Giải Phóng tháng 11/2026 (mã DS-2026-GP01). Dư nợ cuối kỳ xác nhận: 295,000,000 VND.",
            EnvelopeStatus.Pending, WorkflowStage.Sent, 3, null, 10,
            ("Vũ Tuấn Kiệt (Showroom GP)", "kiet.vt@hyundaigiaiphong.vn", "Đại diện đại lý", "fptca2026031122334403", SignerStatus.Pending, null, null),
            ("Trần Bảo Ngọc (KTT)", "ngoc.tb@vietnhattrade.vn", "Kế toán trưởng", "hsmcloud20260455667704", SignerStatus.Waiting, null, null));

        await EnsureEnvelopeAsync("HS-2026-DS08", "HD_QuaTangB2B_TechCorp_500Bo.pdf", "Hợp đồng B2B",
            "Hợp đồng Cung cấp 500 Bộ Quà tặng Doanh nghiệp B2B Tech Kit (Đèn màn hình + Hub USB-C + Bình giữ nhiệt khắc logo). Giá trị: 185,000,000 VND.",
            EnvelopeStatus.Completed, WorkflowStage.Completed, 14, now.AddDays(-14).AddHours(16), 7,
            ("Lê Quang Minh", "minh.lq@vietnhattrade.vn", "Giám đốc", "vnptca202601aabbcc01", SignerStatus.Signed, 5, null),
            ("Trần Bảo Ngọc (KTT)", "ngoc.tb@vietnhattrade.vn", "Kế toán trưởng", "hsmcloud20260455667704", SignerStatus.Signed, 16, null));

        await EnsureEnvelopeAsync("HS-2026-DS09", "PL_GiaSan_TMDT_Q4_2026.pdf", "Phụ lục tài chính",
            "Phụ lục Đề xuất Điều chỉnh Giá Sàn Chiến dịch Flash Sale TikTok & Shopee tháng 12/2026 — giảm sâu dưới giá sàn Floor-Guardrail.",
            EnvelopeStatus.Rejected, WorkflowStage.Declined, 8, null, 7,
            ("Nguyễn Thảo Vy (Marketing)", "vy.nt@vietnhattrade.vn", "Người đề xuất", "vnptca202601aabbcc01", SignerStatus.Signed, 2, null),
            ("Trần Bảo Ngọc (KTT)", "ngoc.tb@vietnhattrade.vn", "Kiểm soát tài chính", "hsmcloud20260455667704", SignerStatus.Rejected, null, "Chưa đạt biên lợi nhuận sàn tối thiểu 18% theo guardrail."));

        await EnsureEnvelopeAsync("HS-2026-DS10", "BB_NghiemThu_BaoHanh_RO2026_0142.pdf", "Biên bản nghiệm thu",
            "Biên bản Nghiệm thu Quyết toán Lệnh Sửa chữa Bảo hành RO-2026-0142 (thay má phanh gốm & công KTV). Tổng chi phí quyết toán: 11,500,000 VND.",
            EnvelopeStatus.Completed, WorkflowStage.Completed, 6, now.AddDays(-6).AddHours(6), 7,
            ("Đặng Quốc Huy (Xưởng DV)", "huy.dq@xuongdichvu.vn", "Quản đốc xưởng", "viettelca202606aabbcc06", SignerStatus.Signed, 2, null),
            ("Trần Bảo Ngọc (KTT)", "ngoc.tb@vietnhattrade.vn", "Kế toán trưởng", "hsmcloud20260455667704", SignerStatus.Signed, 6, null));

        await EnsureEnvelopeAsync("HS-2026-DS11", "HD_VanChuyen_CatLai_LOT02.pdf", "Hợp đồng Logistics",
            "Hợp đồng Vận chuyển Container 20ft Cảng Cát Lái — Kho Thủ Đức & Kho Long Biên cho lô Hub USB-C LOT-CO-2026-02.",
            EnvelopeStatus.Pending, WorkflowStage.Signer1Signed, 4, null, 10,
            ("Phạm Đức Anh (VietLog)", "anh.pd@vietlog.vn", "Nhà vận chuyển", "viettelca202602ddeef2", SignerStatus.Signed, 3, null),
            ("Lê Quang Minh", "minh.lq@vietnhattrade.vn", "Giám đốc duyệt", "vnptca202601aabbcc01", SignerStatus.Pending, null, null));

        await EnsureEnvelopeAsync("HS-2026-DS12", "NDA_NCC_ThamQuyen_2026.pdf", "Thỏa thuận bảo mật",
            "Thỏa thuận Bảo mật Thông số Kỹ thuật & Cam kết Hồ sơ C/O Form E chuẩn GS1 giữa Thương mại Số Việt Nhật và Xưởng Thâm Quyến.",
            EnvelopeStatus.Completed, WorkflowStage.Completed, 28, now.AddDays(-28).AddHours(28), 10,
            ("Lê Quang Minh", "minh.lq@vietnhattrade.vn", "Giám đốc", "vnptca202601aabbcc01", SignerStatus.Signed, 6, null),
            ("Phạm Đức Anh (VietLog)", "anh.pd@vietlog.vn", "Đối tác", "viettelca202602ddeef2", SignerStatus.Signed, 28, null));

        // 3. Seed SignerContacts (Master Data)
        if (!await db.SignerContacts.IgnoreQueryFilters().AnyAsync(c => c.OrgId == orgId))
        {
            var c1Id = certMap.GetValueOrDefault("vnptca202601aabbcc01")?.Id;
            var c2Id = certMap.GetValueOrDefault("hsmcloud20260455667704")?.Id;
            var c3Id = certMap.GetValueOrDefault("viettelca202602ddeef2")?.Id;
            var c4Id = certMap.GetValueOrDefault("fptca2026031122334403")?.Id;
            var c5Id = certMap.GetValueOrDefault("vnptca2026058899001105")?.Id;
            var c6Id = certMap.GetValueOrDefault("viettelca202606aabbcc06")?.Id;

            db.SignerContacts.AddRange(
                new SignerContact { OrgId = orgId, ContactCode = "CT-001", FullName = "Lê Quang Minh", Email = "minh.lq@vietnhattrade.vn", PhoneNumber = "0903221100", CompanyName = "Công ty CP Thương mại Số Việt Nhật", TaxCode = "0108998877", JobTitle = "Giám đốc Điều hành", ContactGroup = "Nội bộ", DefaultAuthMethod = "EmailOTP", DefaultCertificateId = c1Id },
                new SignerContact { OrgId = orgId, ContactCode = "CT-002", FullName = "Trần Bảo Ngọc", Email = "ngoc.tb@vietnhattrade.vn", PhoneNumber = "0912445566", CompanyName = "Công ty CP Thương mại Số Việt Nhật", TaxCode = "0108998877", JobTitle = "Kế toán trưởng", ContactGroup = "Nội bộ", DefaultAuthMethod = "EmailOTP", DefaultCertificateId = c2Id },
                new SignerContact { OrgId = orgId, ContactCode = "CT-003", FullName = "Nguyễn Thảo Vy", Email = "vy.nt@vietnhattrade.vn", PhoneNumber = "0988776655", CompanyName = "Công ty CP Thương mại Số Việt Nhật", TaxCode = "0108998877", JobTitle = "Trưởng phòng Marketing", ContactGroup = "Nội bộ", DefaultAuthMethod = "EmailOTP", DefaultCertificateId = c1Id },
                new SignerContact { OrgId = orgId, ContactCode = "CT-004", FullName = "Phạm Đức Anh", Email = "anh.pd@vietlog.vn", PhoneNumber = "0918334455", CompanyName = "Công ty Logistics VietLog Chính ngạch", TaxCode = "0312556677", JobTitle = "Phó Giám đốc Vận tải", ContactGroup = "Nhà cung cấp", DefaultAuthMethod = "RemoteCA", DefaultCertificateId = c3Id },
                new SignerContact { OrgId = orgId, ContactCode = "CT-005", FullName = "Vũ Tuấn Kiệt", Email = "kiet.vt@hyundaigiaiphong.vn", PhoneNumber = "0904556677", CompanyName = "Đại lý Ô tô Hyundai Giải Phóng", TaxCode = "0106677889", JobTitle = "Giám đốc Kinh doanh", ContactGroup = "Đại lý", DefaultAuthMethod = "UsbToken", DefaultCertificateId = c4Id },
                new SignerContact { OrgId = orgId, ContactCode = "CT-006", FullName = "Hoàng Khánh Linh", Email = "linh.hk@kocmedia.vn", PhoneNumber = "0977112233", CompanyName = "KOC Media & Booking Studio", TaxCode = "0317788990", JobTitle = "Founder / KOL Lead", ContactGroup = "Khách hàng", DefaultAuthMethod = "EmailOTP", DefaultCertificateId = c5Id },
                new SignerContact { OrgId = orgId, ContactCode = "CT-007", FullName = "Đặng Quốc Huy", Email = "huy.dq@xuongdichvu.vn", PhoneNumber = "0919887766", CompanyName = "Xưởng Dịch vụ & Bảo hành Ô tô", TaxCode = "0109988771", JobTitle = "Quản đốc Xưởng", ContactGroup = "Nội bộ", DefaultAuthMethod = "EmailOTP", DefaultCertificateId = c6Id },
                new SignerContact { OrgId = orgId, ContactCode = "CT-008", FullName = "Nguyễn Minh Hoàng", Email = "hoang.nm@dongdo.vn", PhoneNumber = "0902667788", CompanyName = "Công ty CP Ô tô Đông Đô", TaxCode = "0102345678", JobTitle = "Tổng Giám đốc", ContactGroup = "Khách hàng", DefaultAuthMethod = "RemoteCA", DefaultCertificateId = c1Id }
            );
            await db.SaveChangesAsync();
        }

        // 4. Seed VerifyAuditLogs if empty
        if (!await db.VerifyAuditLogs.IgnoreQueryFilters().AnyAsync(v => v.OrgId == orgId))
        {
            db.VerifyAuditLogs.AddRange(
                new VerifyAuditLog { OrgId = orgId, QueryInput = "HS-2026-DS01", Method = "EnvelopeCode", ResultCode = "VALID", CertSerial = "vnptca202601aabbcc01", EnvelopeCode = "HS-2026-DS01", Summary = "Xác thực hợp đồng ngoại thương 1688 hợp lệ", VerifiedAt = now.AddDays(-2) },
                new VerifyAuditLog { OrgId = orgId, QueryInput = "bkavca2026079988776607", Method = "CertSerial", ResultCode = "REVOKED", CertSerial = "bkavca2026079988776607", Summary = "Phát hiện chứng thư đã thu hồi (KEY_COMPROMISE)", VerifiedAt = now.AddDays(-1) },
                new VerifyAuditLog { OrgId = orgId, QueryInput = "HS-2026-DS04", Method = "EnvelopeCode", ResultCode = "VALID", CertSerial = "fptca2026031122334403", EnvelopeCode = "HS-2026-DS04", Summary = "Hợp đồng mua bán xe Creta toàn vẹn SHA-256", VerifiedAt = now.AddHours(-6) }
            );
            await db.SaveChangesAsync();
        }
    }

    private static string Sha256Hex(string text)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text ?? ""))).ToLowerInvariant();

    private static async Task MigrateSqliteAutoAsync(AppDbContext db)
    {
        if (!db.Database.IsSqlite()) return;
        var sql = new[]
        {
            "ALTER TABLE \"Orgs\" ADD COLUMN \"Code\" TEXT NOT NULL DEFAULT 'ORG-DEFAULT'",
            "ALTER TABLE \"Orgs\" ADD COLUMN \"TaxCode\" TEXT NULL",
            "ALTER TABLE \"Orgs\" ADD COLUMN \"LegalRepresentative\" TEXT NULL",
            "ALTER TABLE \"Orgs\" ADD COLUMN \"Address\" TEXT NULL",
            "ALTER TABLE \"Orgs\" ADD COLUMN \"WebhookUrl\" TEXT NULL",
            "ALTER TABLE \"Orgs\" ADD COLUMN \"OtpChannel\" TEXT NOT NULL DEFAULT 'Email'",
            "ALTER TABLE \"Orgs\" ADD COLUMN \"IsActive\" INTEGER NOT NULL DEFAULT 1",

            "ALTER TABLE \"Certificates\" ADD COLUMN \"ProviderName\" TEXT NOT NULL DEFAULT 'Internal PKI'",
            "ALTER TABLE \"Certificates\" ADD COLUMN \"TaxCode\" TEXT NULL",
            "ALTER TABLE \"Certificates\" ADD COLUMN \"KeySize\" INTEGER NOT NULL DEFAULT 2048",
            "ALTER TABLE \"Certificates\" ADD COLUMN \"ThumbprintSha256\" TEXT NULL",
            "ALTER TABLE \"Certificates\" ADD COLUMN \"RevokedAt\" TEXT NULL",
            "ALTER TABLE \"Certificates\" ADD COLUMN \"RevocationReasonCode\" TEXT NULL",
            "ALTER TABLE \"Certificates\" ADD COLUMN \"RevocationNote\" TEXT NULL",

            "ALTER TABLE \"SignLogs\" ADD COLUMN \"EnvelopeId\" INTEGER NULL",
            "ALTER TABLE \"SignLogs\" ADD COLUMN \"EnvelopeCode\" TEXT NULL",
            "ALTER TABLE \"SignLogs\" ADD COLUMN \"SignerName\" TEXT NULL",
            "ALTER TABLE \"SignLogs\" ADD COLUMN \"ActionType\" TEXT NOT NULL DEFAULT 'Sign'",
            "ALTER TABLE \"SignLogs\" ADD COLUMN \"AuthMethod\" TEXT NOT NULL DEFAULT 'RSA-2048'",

            "CREATE TABLE IF NOT EXISTS \"SignEnvelopes\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_SignEnvelopes\" PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"Code\" TEXT NOT NULL, \"DocName\" TEXT NOT NULL, \"Content\" TEXT NOT NULL, \"ContentHash\" TEXT NOT NULL, \"Status\" INTEGER NOT NULL, \"CreatedAt\" TEXT NOT NULL, \"CompletedAt\" TEXT NULL)",
            "ALTER TABLE \"SignEnvelopes\" ADD COLUMN \"Category\" TEXT NOT NULL DEFAULT 'Hợp đồng'",
            "ALTER TABLE \"SignEnvelopes\" ADD COLUMN \"RoutingMode\" TEXT NOT NULL DEFAULT 'Sequential'",
            "ALTER TABLE \"SignEnvelopes\" ADD COLUMN \"WorkflowStage\" INTEGER NOT NULL DEFAULT 1",
            "ALTER TABLE \"SignEnvelopes\" ADD COLUMN \"SlaHours\" INTEGER NOT NULL DEFAULT 72",
            "ALTER TABLE \"SignEnvelopes\" ADD COLUMN \"SentAt\" TEXT NULL",
            "ALTER TABLE \"SignEnvelopes\" ADD COLUMN \"ExpiresAt\" TEXT NULL",
            "ALTER TABLE \"SignEnvelopes\" ADD COLUMN \"DeclinedAt\" TEXT NULL",
            "ALTER TABLE \"SignEnvelopes\" ADD COLUMN \"DeclineReason\" TEXT NULL",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SignEnvelopes_OrgId_Code\" ON \"SignEnvelopes\" (\"OrgId\", \"Code\")",

            "CREATE TABLE IF NOT EXISTS \"EnvelopeSigners\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_EnvelopeSigners\" PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"EnvelopeId\" INTEGER NOT NULL, \"StepOrder\" INTEGER NOT NULL, \"SignerName\" TEXT NOT NULL, \"SignerEmail\" TEXT NOT NULL, \"CertificateId\" INTEGER NOT NULL, \"OtpCode\" TEXT NOT NULL, \"OtpExpiresAt\" TEXT NULL, \"Status\" INTEGER NOT NULL, \"Signature\" TEXT NULL, \"SignedAt\" TEXT NULL, \"RejectReason\" TEXT NULL)",
            "ALTER TABLE \"EnvelopeSigners\" ADD COLUMN \"OtpExpiresAt\" TEXT NULL",
            "ALTER TABLE \"EnvelopeSigners\" ADD COLUMN \"RoleName\" TEXT NOT NULL DEFAULT 'Signer'",
            "ALTER TABLE \"EnvelopeSigners\" ADD COLUMN \"AuthMethod\" TEXT NOT NULL DEFAULT 'EmailOTP'",
            "ALTER TABLE \"EnvelopeSigners\" ADD COLUMN \"ActivatedAt\" TEXT NULL",
            "ALTER TABLE \"EnvelopeSigners\" ADD COLUMN \"LastRemindedAt\" TEXT NULL",
            "ALTER TABLE \"EnvelopeSigners\" ADD COLUMN \"ReminderCount\" INTEGER NOT NULL DEFAULT 0",
            "CREATE INDEX IF NOT EXISTS \"IX_EnvelopeSigners_EnvelopeId_StepOrder\" ON \"EnvelopeSigners\" (\"EnvelopeId\", \"StepOrder\")",

            "CREATE TABLE IF NOT EXISTS \"SignerContacts\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_SignerContacts\" PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"ContactCode\" TEXT NOT NULL, \"FullName\" TEXT NOT NULL, \"Email\" TEXT NOT NULL, \"PhoneNumber\" TEXT NULL, \"CompanyName\" TEXT NULL, \"TaxCode\" TEXT NULL, \"JobTitle\" TEXT NULL, \"ContactGroup\" TEXT NOT NULL DEFAULT 'Nội bộ', \"DefaultAuthMethod\" TEXT NOT NULL DEFAULT 'EmailOTP', \"DefaultCertificateId\" INTEGER NULL, \"IsActive\" INTEGER NOT NULL DEFAULT 1, \"CreatedAt\" TEXT NOT NULL)",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SignerContacts_OrgId_ContactCode\" ON \"SignerContacts\" (\"OrgId\", \"ContactCode\")",

            "CREATE TABLE IF NOT EXISTS \"VerifyAuditLogs\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_VerifyAuditLogs\" PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"QueryInput\" TEXT NOT NULL, \"Method\" TEXT NOT NULL, \"ResultCode\" TEXT NOT NULL, \"CertSerial\" TEXT NULL, \"EnvelopeCode\" TEXT NULL, \"Summary\" TEXT NULL, \"VerifiedAt\" TEXT NOT NULL)",
            "CREATE INDEX IF NOT EXISTS \"IX_VerifyAuditLogs_OrgId_VerifiedAt\" ON \"VerifyAuditLogs\" (\"OrgId\", \"VerifiedAt\")"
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
        var tables = new[] { "Certificates", "SignLogs", "SignEnvelopes", "EnvelopeSigners", "SignerContacts", "VerifyAuditLogs" };
        var sql = new List<string> {
            "CREATE SCHEMA IF NOT EXISTS minisign",
            "CREATE TABLE IF NOT EXISTS minisign.\"Orgs\" (\"Id\" uuid PRIMARY KEY, \"Code\" text NOT NULL DEFAULT 'ORG-DEFAULT', \"Name\" text NOT NULL DEFAULT '', \"ApiKey\" text NOT NULL DEFAULT '', \"TaxCode\" text NULL, \"LegalRepresentative\" text NULL, \"Address\" text NULL, \"WebhookUrl\" text NULL, \"OtpChannel\" text NOT NULL DEFAULT 'Email', \"IsActive\" boolean NOT NULL DEFAULT true, \"CreatedAt\" timestamp NOT NULL DEFAULT now())",
            "ALTER TABLE minisign.\"Orgs\" ADD COLUMN IF NOT EXISTS \"Code\" text NOT NULL DEFAULT 'ORG-DEFAULT'",
            "ALTER TABLE minisign.\"Orgs\" ADD COLUMN IF NOT EXISTS \"TaxCode\" text NULL",
            "ALTER TABLE minisign.\"Orgs\" ADD COLUMN IF NOT EXISTS \"LegalRepresentative\" text NULL",
            "ALTER TABLE minisign.\"Orgs\" ADD COLUMN IF NOT EXISTS \"Address\" text NULL",
            "ALTER TABLE minisign.\"Orgs\" ADD COLUMN IF NOT EXISTS \"WebhookUrl\" text NULL",
            "ALTER TABLE minisign.\"Orgs\" ADD COLUMN IF NOT EXISTS \"OtpChannel\" text NOT NULL DEFAULT 'Email'",
            "ALTER TABLE minisign.\"Orgs\" ADD COLUMN IF NOT EXISTS \"IsActive\" boolean NOT NULL DEFAULT true",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_Orgs_ApiKey\" ON minisign.\"Orgs\" (\"ApiKey\")",

            "ALTER TABLE minisign.\"Certificates\" ADD COLUMN IF NOT EXISTS \"ProviderName\" text NOT NULL DEFAULT 'Internal PKI'",
            "ALTER TABLE minisign.\"Certificates\" ADD COLUMN IF NOT EXISTS \"TaxCode\" text NULL",
            "ALTER TABLE minisign.\"Certificates\" ADD COLUMN IF NOT EXISTS \"KeySize\" integer NOT NULL DEFAULT 2048",
            "ALTER TABLE minisign.\"Certificates\" ADD COLUMN IF NOT EXISTS \"ThumbprintSha256\" text NULL",
            "ALTER TABLE minisign.\"Certificates\" ADD COLUMN IF NOT EXISTS \"RevokedAt\" timestamp NULL",
            "ALTER TABLE minisign.\"Certificates\" ADD COLUMN IF NOT EXISTS \"RevocationReasonCode\" text NULL",
            "ALTER TABLE minisign.\"Certificates\" ADD COLUMN IF NOT EXISTS \"RevocationNote\" text NULL",

            "ALTER TABLE minisign.\"SignLogs\" ADD COLUMN IF NOT EXISTS \"EnvelopeId\" integer NULL",
            "ALTER TABLE minisign.\"SignLogs\" ADD COLUMN IF NOT EXISTS \"EnvelopeCode\" text NULL",
            "ALTER TABLE minisign.\"SignLogs\" ADD COLUMN IF NOT EXISTS \"SignerName\" text NULL",
            "ALTER TABLE minisign.\"SignLogs\" ADD COLUMN IF NOT EXISTS \"ActionType\" text NOT NULL DEFAULT 'Sign'",
            "ALTER TABLE minisign.\"SignLogs\" ADD COLUMN IF NOT EXISTS \"AuthMethod\" text NOT NULL DEFAULT 'RSA-2048'",

            $"CREATE TABLE IF NOT EXISTS minisign.\"SignEnvelopes\" (\"Id\" serial PRIMARY KEY, \"OrgId\" uuid NOT NULL DEFAULT '{def}', \"Code\" text NOT NULL DEFAULT '', \"DocName\" text NOT NULL DEFAULT '', \"Content\" text NOT NULL DEFAULT '', \"ContentHash\" text NOT NULL DEFAULT '', \"Status\" integer NOT NULL DEFAULT 1, \"CreatedAt\" timestamp NOT NULL DEFAULT now(), \"CompletedAt\" timestamp NULL)",
            "ALTER TABLE minisign.\"SignEnvelopes\" ADD COLUMN IF NOT EXISTS \"Category\" text NOT NULL DEFAULT 'Hợp đồng'",
            "ALTER TABLE minisign.\"SignEnvelopes\" ADD COLUMN IF NOT EXISTS \"RoutingMode\" text NOT NULL DEFAULT 'Sequential'",
            "ALTER TABLE minisign.\"SignEnvelopes\" ADD COLUMN IF NOT EXISTS \"WorkflowStage\" integer NOT NULL DEFAULT 1",
            "ALTER TABLE minisign.\"SignEnvelopes\" ADD COLUMN IF NOT EXISTS \"SlaHours\" integer NOT NULL DEFAULT 72",
            "ALTER TABLE minisign.\"SignEnvelopes\" ADD COLUMN IF NOT EXISTS \"SentAt\" timestamp NULL",
            "ALTER TABLE minisign.\"SignEnvelopes\" ADD COLUMN IF NOT EXISTS \"ExpiresAt\" timestamp NULL",
            "ALTER TABLE minisign.\"SignEnvelopes\" ADD COLUMN IF NOT EXISTS \"DeclinedAt\" timestamp NULL",
            "ALTER TABLE minisign.\"SignEnvelopes\" ADD COLUMN IF NOT EXISTS \"DeclineReason\" text NULL",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SignEnvelopes_OrgId_Code\" ON minisign.\"SignEnvelopes\" (\"OrgId\", \"Code\")",

            $"CREATE TABLE IF NOT EXISTS minisign.\"EnvelopeSigners\" (\"Id\" serial PRIMARY KEY, \"OrgId\" uuid NOT NULL DEFAULT '{def}', \"EnvelopeId\" integer NOT NULL, \"StepOrder\" integer NOT NULL, \"SignerName\" text NOT NULL DEFAULT '', \"SignerEmail\" text NOT NULL DEFAULT '', \"CertificateId\" integer NOT NULL, \"OtpCode\" text NOT NULL DEFAULT '', \"OtpExpiresAt\" timestamp NULL, \"Status\" integer NOT NULL DEFAULT 0, \"Signature\" text NULL, \"SignedAt\" timestamp NULL, \"RejectReason\" text NULL)",
            "ALTER TABLE minisign.\"EnvelopeSigners\" ADD COLUMN IF NOT EXISTS \"OtpExpiresAt\" timestamp NULL",
            "ALTER TABLE minisign.\"EnvelopeSigners\" ADD COLUMN IF NOT EXISTS \"RoleName\" text NOT NULL DEFAULT 'Signer'",
            "ALTER TABLE minisign.\"EnvelopeSigners\" ADD COLUMN IF NOT EXISTS \"AuthMethod\" text NOT NULL DEFAULT 'EmailOTP'",
            "ALTER TABLE minisign.\"EnvelopeSigners\" ADD COLUMN IF NOT EXISTS \"ActivatedAt\" timestamp NULL",
            "ALTER TABLE minisign.\"EnvelopeSigners\" ADD COLUMN IF NOT EXISTS \"LastRemindedAt\" timestamp NULL",
            "ALTER TABLE minisign.\"EnvelopeSigners\" ADD COLUMN IF NOT EXISTS \"ReminderCount\" integer NOT NULL DEFAULT 0",
            "CREATE INDEX IF NOT EXISTS \"IX_EnvelopeSigners_EnvelopeId_StepOrder\" ON minisign.\"EnvelopeSigners\" (\"EnvelopeId\", \"StepOrder\")",

            $"CREATE TABLE IF NOT EXISTS minisign.\"SignerContacts\" (\"Id\" serial PRIMARY KEY, \"OrgId\" uuid NOT NULL DEFAULT '{def}', \"ContactCode\" text NOT NULL DEFAULT '', \"FullName\" text NOT NULL DEFAULT '', \"Email\" text NOT NULL DEFAULT '', \"PhoneNumber\" text NULL, \"CompanyName\" text NULL, \"TaxCode\" text NULL, \"JobTitle\" text NULL, \"ContactGroup\" text NOT NULL DEFAULT 'Nội bộ', \"DefaultAuthMethod\" text NOT NULL DEFAULT 'EmailOTP', \"DefaultCertificateId\" integer NULL, \"IsActive\" boolean NOT NULL DEFAULT true, \"CreatedAt\" timestamp NOT NULL DEFAULT now())",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SignerContacts_OrgId_ContactCode\" ON minisign.\"SignerContacts\" (\"OrgId\", \"ContactCode\")",

            $"CREATE TABLE IF NOT EXISTS minisign.\"VerifyAuditLogs\" (\"Id\" serial PRIMARY KEY, \"OrgId\" uuid NOT NULL DEFAULT '{def}', \"QueryInput\" text NOT NULL DEFAULT '', \"Method\" text NOT NULL DEFAULT 'Hash', \"ResultCode\" text NOT NULL DEFAULT 'VALID', \"CertSerial\" text NULL, \"EnvelopeCode\" text NULL, \"Summary\" text NULL, \"VerifiedAt\" timestamp NOT NULL DEFAULT now())",
            "CREATE INDEX IF NOT EXISTS \"IX_VerifyAuditLogs_OrgId_VerifiedAt\" ON minisign.\"VerifyAuditLogs\" (\"OrgId\", \"VerifiedAt\")"
        };
        foreach (var t in tables) sql.Add($"ALTER TABLE minisign.\"{t}\" ADD COLUMN IF NOT EXISTS \"OrgId\" uuid NOT NULL DEFAULT '{def}'");
        foreach (var s in sql)
        {
            try { await db.Database.ExecuteSqlRawAsync(s); }
            catch (Exception ex) { Serilog.Log.Debug("MigratePostgresAsync skipped statement: {Msg}", ex.Message); }
        }
    }
}
