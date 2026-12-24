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
        await VinaCore.Data.VinaEfSchemaHealer.EnsureSchemaAsync(db);
        await MigrateSqliteAutoAsync(db);
        await MigratePostgresAsync(db);

        // Khóa mẫu còn sót từ bản cũ: thay bằng khóa ngẫu nhiên để không ai đoán được và nút chuyển tổ chức vẫn chạy.
        var sampleOrgs = (await db.Orgs.ToListAsync()).Where(o => TenantContext.IsSampleKey(o.ApiKey)).ToList();
        foreach (var o in sampleOrgs) o.ApiKey = TenantContext.NewApiKey();
        if (sampleOrgs.Count > 0) await db.SaveChangesAsync();

        if (!await db.Orgs.AnyAsync(o => o.Id == TenantContext.DefaultOrgId))
        {
            db.Orgs.Add(new Org
            {
                Id = TenantContext.DefaultOrgId,
                Code = "ORG-DEFAULT",
                Name = "Demo Ký số (Trụ sở chính)",
                ApiKey = TenantContext.NewApiKey(),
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
                ApiKey = TenantContext.NewApiKey(),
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

        await SeedSignGateAndUsbTokenAsync(db, orgId, certMap);
    }

    private static async Task SeedSignGateAndUsbTokenAsync(
        AppDbContext db,
        Guid orgId,
        Dictionary<string, Certificate> certMap)
    {
        var now = DateTime.UtcNow;
        var c1 = certMap.GetValueOrDefault("vnptca202601aabbcc01") ?? certMap.Values.FirstOrDefault();
        var c2 = certMap.GetValueOrDefault("hsmcloud20260455667704") ?? c1;
        var c3 = certMap.GetValueOrDefault("fptca2026031122334403") ?? c1;
        var c4 = certMap.GetValueOrDefault("viettelca202602ddeef2") ?? c1;
        var cRev = certMap.GetValueOrDefault("bkavca2026079988776607") ?? c1;

        if (!await db.SignGateTenantVaults.IgnoreQueryFilters().AnyAsync(v => v.OrgId == orgId))
        {
            db.SignGateTenantVaults.AddRange(
                new SignGateTenantVault
                {
                    OrgId = orgId, VaultCode = "SGV-TVAN-01", TaxCode = "0108998877",
                    TenantOrgName = "VinaCore TVAN Gateway Hub", CertificateId = c1?.Id,
                    CertSerial = c1?.Serial ?? "vnptca202601aabbcc01", ProviderName = c1?.ProviderName ?? "VNPT SmartCA",
                    HsmSlotLabel = "HSM-TVAN-SLOT01", SigningMode = "RemoteHSM", PinPolicy = "SHA256withRSA · OTP+mTLS",
                    Status = "ACTIVE", WebhookUrl = "https://tvan.vinacore.vn/api/hooks/signgate",
                    CreatedAt = now.AddDays(-20), UpdatedAt = now.AddHours(-2)
                },
                new SignGateTenantVault
                {
                    OrgId = orgId, VaultCode = "SGV-QINV-02", TaxCode = "0102345678",
                    TenantOrgName = "QinvoiceLite TT78 Pos Hub", CertificateId = c2?.Id,
                    CertSerial = c2?.Serial ?? "hsmcloud20260455667704", ProviderName = c2?.ProviderName ?? "VinaSign HSM",
                    HsmSlotLabel = "HSM-TT78-SLOT02", SigningMode = "CloudRSSP", PinPolicy = "XAdES-BES · SHA256",
                    Status = "ACTIVE", WebhookUrl = "https://qinvoice.vinacore.vn/hooks/tt78-signed",
                    CreatedAt = now.AddDays(-14), UpdatedAt = now.AddHours(-4)
                },
                new SignGateTenantVault
                {
                    OrgId = orgId, VaultCode = "SGV-QCON-03", TaxCode = "0106677889",
                    TenantOrgName = "QContract USB Token Client Bridge", CertificateId = c3?.Id,
                    CertSerial = c3?.Serial ?? "fptca2026031122334403", ProviderName = c3?.ProviderName ?? "FPT.CA",
                    HsmSlotLabel = "PKCS11-USB-01", SigningMode = "UsbToken", PinPolicy = "PKCS#11 DigestInfo + PIN",
                    Status = "ACTIVE", WebhookUrl = "https://contract.vinacore.vn/hooks/esign",
                    CreatedAt = now.AddDays(-9), UpdatedAt = now.AddHours(-1)
                },
                new SignGateTenantVault
                {
                    OrgId = orgId, VaultCode = "SGV-WMS-04", TaxCode = "0312556677",
                    TenantOrgName = "VietLog Chính ngạch Customs Signer", CertificateId = c4?.Id,
                    CertSerial = c4?.Serial ?? "viettelca202602ddeef2", ProviderName = c4?.ProviderName ?? "Viettel-CA",
                    HsmSlotLabel = "HSM-CUS-SLOT04", SigningMode = "RemoteHSM", PinPolicy = "SHA256withRSA · Batch",
                    Status = "ACTIVE", WebhookUrl = "https://vietlog.vn/api/callbacks/customs-sign",
                    CreatedAt = now.AddDays(-5), UpdatedAt = now.AddMinutes(-30)
                }
            );
            await db.SaveChangesAsync();
        }

        if (!await db.SignGateTsaStamps.IgnoreQueryFilters().AnyAsync(t => t.OrgId == orgId))
        {
            db.SignGateTsaStamps.AddRange(
                new SignGateTsaStamp
                {
                    OrgId = orgId, StampToken = "TSA-2026-0001", HashHex = Sha256Hex("ToKhai_01GTGT_032026.xml"),
                    SerialHex = "9A8B7C6D5E4F0001", TsaAuthority = "VinaCore TSA Authority (RFC-3161)",
                    RequestCode = "SG-REQ-26001", AccuracyMs = 8, GenTimeUtc = now.AddHours(-12)
                },
                new SignGateTsaStamp
                {
                    OrgId = orgId, StampToken = "TSA-2026-0002", HashHex = Sha256Hex("HD_0000124_C26TVN.xml"),
                    SerialHex = "9A8B7C6D5E4F0002", TsaAuthority = "VNPT TimeStamping Service (TSA)",
                    RequestCode = "SG-REQ-26002", AccuracyMs = 11, GenTimeUtc = now.AddHours(-4)
                }
            );
            await db.SaveChangesAsync();
        }

        if (!await db.SignGateRequests.IgnoreQueryFilters().AnyAsync(r => r.OrgId == orgId))
        {
            var xml1 = "<HDon><DLHDon Id=\" SigningData\"><TTChung><KHMSHDon>1</KHMSHDon><KHHDon>C26TVN</KHHDon><SHDon>0000124</SHDon></TTChung></DLHDon></HDon>";
            var h1 = Sha256Hex(xml1);
            var req2Sig = "";
            if (c2 != null)
            {
                using var rsa = RSA.Create();
                rsa.ImportFromPem(c2.PrivateKeyPem);
                req2Sig = Convert.ToBase64String(rsa.SignData(Encoding.UTF8.GetBytes(xml1), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            }
            var tvanXml = "<HSoThueDTu><TTinChung><MaTKhai>01/GTGT</MaTKhai><MST>0108998877</MST></TTinChung></HSoThueDTu>";
            var h2 = Sha256Hex(tvanXml);
            var req1Sig = "";
            if (c1 != null)
            {
                using var rsa1 = RSA.Create();
                rsa1.ImportFromPem(c1.PrivateKeyPem);
                req1Sig = Convert.ToBase64String(rsa1.SignData(Encoding.UTF8.GetBytes(tvanXml), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            }
            var pendingXml = "<HopDong><SoHD>HD-2026-USB-09</SoHD><BenA>Công ty CP Ô tô Đông Đô</BenA></HopDong>";
            var h3 = Sha256Hex(pendingXml);

            db.SignGateRequests.AddRange(
                new SignGateRequest
                {
                    OrgId = orgId, RequestCode = "SG-REQ-26001", Channel = "TVAN", DocType = "XML_TVAN",
                    DocName = "ToKhai_01GTGT_032026.xml", SourceContent = tvanXml, PayloadHashSha256 = h2,
                    CertificateId = c1?.Id, CertSerial = c1?.Serial ?? "", TsaTokenId = "TSA-2026-0001",
                    SignatureBase64 = req1Sig, Status = "SIGNED",
                    CallbackWebhookUrl = "https://tvan.vinacore.vn/api/hooks/signgate", WebhookStatus = "DELIVERED",
                    RequestedBy = "TVAN Scheduler", CreatedAt = now.AddHours(-12), SignedAt = now.AddHours(-12)
                },
                new SignGateRequest
                {
                    OrgId = orgId, RequestCode = "SG-REQ-26002", Channel = "QINVOICE", DocType = "XML_TT78",
                    DocName = "HD_0000124_C26TVN.xml", SourceContent = xml1, PayloadHashSha256 = h1,
                    CertificateId = c2?.Id, CertSerial = c2?.Serial ?? "", TsaTokenId = "TSA-2026-0002",
                    SignatureBase64 = req2Sig, Status = "VERIFIED",
                    CallbackWebhookUrl = "https://qinvoice.vinacore.vn/hooks/tt78-signed", WebhookStatus = "DELIVERED",
                    RequestedBy = "POS Terminal #02", CreatedAt = now.AddHours(-4), SignedAt = now.AddHours(-4)
                },
                new SignGateRequest
                {
                    OrgId = orgId, RequestCode = "SG-REQ-26003", Channel = "QCONTRACT", DocType = "PDF_PADES",
                    DocName = "HopDong_DaiLy_Hyundai3S_2026.pdf", SourceContent = pendingXml, PayloadHashSha256 = h3,
                    CertificateId = c3?.Id, CertSerial = c3?.Serial ?? "", Status = "QUEUED",
                    CallbackWebhookUrl = "https://contract.vinacore.vn/hooks/esign", WebhookStatus = "PENDING",
                    RequestedBy = "Legal Reviewer", CreatedAt = now.AddMinutes(-25)
                }
            );
            await db.SaveChangesAsync();
        }

        if (!await db.SignGateCrlOcspChecks.IgnoreQueryFilters().AnyAsync(x => x.OrgId == orgId))
        {
            db.SignGateCrlOcspChecks.AddRange(
                new SignGateCrlOcspCheck
                {
                    OrgId = orgId, CertSerial = c1?.Serial ?? "vnptca202601aabbcc01", CheckType = "OCSP",
                    RevocationStatus = "GOOD", ResponderUrl = "http://ocsp.vnpt-ca.vn/status",
                    Summary = "OCSP Live Response: GOOD (NextUpdate +24h)", CheckedAtUtc = now.AddHours(-3)
                },
                new SignGateCrlOcspCheck
                {
                    OrgId = orgId, CertSerial = cRev?.Serial ?? "bkavca2026079988776607", CheckType = "CRL",
                    RevocationStatus = "REVOKED", ResponderUrl = "http://crl.bkavca.vn/ca2026.crl",
                    ReasonCode = "KEY_COMPROMISE", Summary = "CRL Entry Detected: Thu hồi khóa cũ khi nâng cấp HSM",
                    CheckedAtUtc = now.AddHours(-1)
                }
            );
            await db.SaveChangesAsync();
        }

        if (!await db.SignGateWebhookEvents.IgnoreQueryFilters().AnyAsync(x => x.OrgId == orgId))
        {
            db.SignGateWebhookEvents.AddRange(
                new SignGateWebhookEvent
                {
                    OrgId = orgId, EventCode = "WH-2026-0001", RequestCode = "SG-REQ-26001",
                    TargetUrl = "https://tvan.vinacore.vn/api/hooks/signgate", EventType = "signgate.tvan.signed",
                    PayloadJson = "{\"requestCode\":\"SG-REQ-26001\",\"status\":\"SIGNED\",\"tsaToken\":\"TSA-2026-0001\"}",
                    HttpStatus = 200, AttemptCount = 1, Status = "DELIVERED", LastDispatchedAtUtc = now.AddHours(-12)
                },
                new SignGateWebhookEvent
                {
                    OrgId = orgId, EventCode = "WH-2026-0002", RequestCode = "SG-REQ-26002",
                    TargetUrl = "https://qinvoice.vinacore.vn/hooks/tt78-signed", EventType = "signgate.invoice.verified",
                    PayloadJson = "{\"requestCode\":\"SG-REQ-26002\",\"status\":\"VERIFIED\",\"tsaToken\":\"TSA-2026-0002\"}",
                    HttpStatus = 200, AttemptCount = 1, Status = "DELIVERED", LastDispatchedAtUtc = now.AddHours(-4)
                }
            );
            await db.SaveChangesAsync();
        }

        if (!await db.UsbTokenSessions.IgnoreQueryFilters().AnyAsync(u => u.OrgId == orgId) && c1 != null)
        {
            var sampleXml = "<HDon><DLHDon><TTChung><KHMSHDon>1</KHMSHDon><KHHDon>C26TAA</KHHDon><SHDon>0000881</SHDon></TTChung></DLHDon></HDon>";
            var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(sampleXml));
            var hashHex = Convert.ToHexString(hashBytes).ToLowerInvariant();
            var digestPrefix = Convert.FromHexString("3031300d060960864801650304020105000420");
            var digestInfo = digestPrefix.Concat(hashBytes).ToArray();
            using var rsa = RSA.Create();
            rsa.ImportFromPem(c1.PrivateKeyPem);
            var sigB64 = Convert.ToBase64String(rsa.SignHash(hashBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

            db.UsbTokenSessions.Add(new UsbTokenSession
            {
                OrgId = orgId, SessionCode = "USB-2026-0001", BridgeTransport = "HTTP",
                BridgeEndpoint = "http://localhost:19898/api/Signature",
                CertificateId = c1.Id, CertSerial = c1.Serial, CertSubject = c1.Subject,
                DocName = "HoaDon_C26TAA_0000881.xml", XmlOrPdfMode = "XML", Algorithm = "SHA256withRSA",
                SourceContent = sampleXml, HashHex = hashHex, DigestInfoBase64 = Convert.ToBase64String(digestInfo),
                ClientSignedHashBase64 = sigB64, UseServerFallback = true,
                SignedEnvelopeOutput = $"<Signature xmlns=\"http://www.w3.org/2000/09/xmldsig#\"><SignatureValue>{sigB64}</SignatureValue></Signature>",
                Status = "SERVER_FALLBACK", CreatedAtUtc = now.AddHours(-5), FinalizedAtUtc = now.AddHours(-5)
            });
            await db.SaveChangesAsync();
        }

        // Backfill RoutingOrder / LastRemindedAtUtc on existing EnvelopeSigners
        var unalignedSigners = await db.EnvelopeSigners.IgnoreQueryFilters()
            .Where(s => s.RoutingOrder <= 0 || (s.LastRemindedAt != null && s.LastRemindedAtUtc == null))
            .ToListAsync();
        if (unalignedSigners.Count > 0)
        {
            foreach (var s in unalignedSigners)
            {
                if (s.RoutingOrder <= 0) s.RoutingOrder = Math.Max(1, s.StepOrder);
                if (s.LastRemindedAt != null && s.LastRemindedAtUtc == null) s.LastRemindedAtUtc = s.LastRemindedAt;
                if (string.IsNullOrWhiteSpace(s.Role)) s.Role = "Signer";
            }
            await db.SaveChangesAsync();
        }

        // 7. Seed 3 SigningTemplates cho quy trình ký theo thứ tự & gửi hàng loạt CSV
        var existingTplCodes = (await db.SigningTemplates.IgnoreQueryFilters().Where(t => t.OrgId == orgId).Select(t => t.Code).ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var defaultCertId = c1?.Id ?? 1;
        var secondCertId = c2?.Id ?? defaultCertId;
        var thirdCertId = c3?.Id ?? secondCertId;

        var tplList = new[]
        {
            new SigningTemplate
            {
                OrgId = orgId,
                Code = "TPL-HDLD-2026",
                Name = "Hợp đồng Lao động Điện tử (HR Bulk CSV)",
                Category = "Hợp đồng lao động",
                DocNamePattern = "HDLD_{{HoTen}}_{{MaNV}}.pdf",
                ContentTemplate = "HỢP ĐỒNG LAO ĐỘNG ĐIỆN TỬ\nNhân sự: {{HoTen}} (Email: {{Email}}) · Mã NV: {{MaNV}} · Chức danh: {{ChucDanh}} · Bộ phận: {{PhongBan}}.\nMức lương thỏa thuận: {{MucLuong}} VNĐ/tháng. Áp dụng ký số theo Luật GDĐT 20/2023/QH15.",
                DefaultRoutingMode = "Sequential",
                SlaHours = 72,
                RolesJson = System.Text.Json.JsonSerializer.Serialize(new object[]
                {
                    new { routingOrder = 1, role = "Approver", roleName = "Người duyệt HR", defaultSignerName = "Phạm Thu Hương", defaultSignerEmail = "hr.lead@minisign.vn", certificateId = defaultCertId },
                    new { routingOrder = 2, role = "Approver", roleName = "Pháp chế rà soát", defaultSignerName = "Cao Thanh Tùng", defaultSignerEmail = "legal@minisign.vn", certificateId = secondCertId },
                    new { routingOrder = 3, role = "Signer", roleName = "Người lao động", defaultSignerName = "{{HoTen}}", defaultSignerEmail = "{{Email}}", certificateId = thirdCertId },
                    new { routingOrder = 4, role = "CC", roleName = "Lưu trữ C&B (CC)", defaultSignerName = "Văn thư Nhân sự", defaultSignerEmail = "archive.hr@minisign.vn", certificateId = defaultCertId }
                }),
                FieldsJson = System.Text.Json.JsonSerializer.Serialize(new object[]
                {
                    new { pageNumber = 1, x = 58.0, y = 600.0, width = 176.0, height = 68.0, fieldType = "Signature", recipientId = "1", label = "Chữ ký Người duyệt HR", required = true },
                    new { pageNumber = 1, x = 350.0, y = 600.0, width = 176.0, height = 68.0, fieldType = "Signature", recipientId = "3", label = "Chữ ký Người lao động", required = true },
                    new { pageNumber = 1, x = 350.0, y = 682.0, width = 130.0, height = 36.0, fieldType = "Date", recipientId = "3", label = "Ngày ký nhận việc", required = true },
                    new { pageNumber = 1, x = 224.0, y = 590.0, width = 114.0, height = 90.0, fieldType = "TaxStamp", recipientId = "1", label = "Con dấu Pháp nhân", required = true }
                })
            },
            new SigningTemplate
            {
                OrgId = orgId,
                Code = "TPL-DAILY-2026",
                Name = "Hợp đồng Đại lý Phân phối 3S & Bảo lãnh",
                Category = "Hợp đồng đại lý",
                DocNamePattern = "HD_DaiLy_{{TenDaiLy}}_{{MaSoThue}}.pdf",
                ContentTemplate = "HỢP ĐỒNG ĐẠI LÝ PHÂN PHỐI CHÍNH THỨC\nĐại lý: {{TenDaiLy}} · MST: {{MaSoThue}} · Đại diện: {{HoTen}} ({{Email}}).\nHạn mức tín dụng: {{HanMuc}} VNĐ · Khu vực: {{KhuVuc}}.",
                DefaultRoutingMode = "Sequential",
                SlaHours = 96,
                RolesJson = System.Text.Json.JsonSerializer.Serialize(new object[]
                {
                    new { routingOrder = 1, role = "Approver", roleName = "Giám đốc Kinh doanh Vùng", defaultSignerName = "Nguyễn Minh Hoàng", defaultSignerEmail = "sales.dir@minisign.vn", certificateId = defaultCertId },
                    new { routingOrder = 2, role = "Approver", roleName = "Pháp chế Doanh nghiệp", defaultSignerName = "Đỗ Quỳnh Trang", defaultSignerEmail = "legal@minisign.vn", certificateId = secondCertId },
                    new { routingOrder = 3, role = "Signer", roleName = "Đại diện Đại lý", defaultSignerName = "{{HoTen}}", defaultSignerEmail = "{{Email}}", certificateId = thirdCertId },
                    new { routingOrder = 4, role = "Signer", roleName = "Văn thư đóng dấu Thuế", defaultSignerName = "Văn thư Tổng hợp", defaultSignerEmail = "vanthu@minisign.vn", certificateId = defaultCertId }
                }),
                FieldsJson = System.Text.Json.JsonSerializer.Serialize(new object[]
                {
                    new { pageNumber = 1, x = 468.0, y = 740.0, width = 88.0, height = 42.0, fieldType = "Initial", recipientId = "2", label = "Nháy Pháp chế", required = true },
                    new { pageNumber = 1, x = 60.0, y = 608.0, width = 176.0, height = 68.0, fieldType = "Signature", recipientId = "1", label = "Đại diện Hãng", required = true },
                    new { pageNumber = 1, x = 352.0, y = 608.0, width = 176.0, height = 68.0, fieldType = "Signature", recipientId = "3", label = "Đại diện Đại lý", required = true },
                    new { pageNumber = 1, x = 220.0, y = 592.0, width = 118.0, height = 94.0, fieldType = "TaxStamp", recipientId = "4", label = "Con dấu Thuế & Pháp nhân", required = true }
                })
            },
            new SigningTemplate
            {
                OrgId = orgId,
                Code = "TPL-NDA-2026",
                Name = "Thỏa thuận Bảo mật NDA Song song (Parallel)",
                Category = "Thỏa thuận bảo mật",
                DocNamePattern = "NDA_{{HoTen}}_{{CongTy}}.pdf",
                ContentTemplate = "THỎA THUẬN BẢO MẬT THÔNG TIN (NDA)\nBên tiếp nhận: {{HoTen}} · Tổ chức: {{CongTy}} ({{Email}}).\nHiệu lực cam kết bảo mật dữ liệu theo NĐ 13/2023/NĐ-CP: 36 tháng kể từ ngày ký.",
                DefaultRoutingMode = "Parallel",
                SlaHours = 48,
                RolesJson = System.Text.Json.JsonSerializer.Serialize(new object[]
                {
                    new { routingOrder = 1, role = "Signer", roleName = "Đại diện Bên tiết lộ", defaultSignerName = "Lê Quang Minh", defaultSignerEmail = "minh.lq@minisign.vn", certificateId = defaultCertId },
                    new { routingOrder = 1, role = "Signer", roleName = "Đối tác tiếp nhận", defaultSignerName = "{{HoTen}}", defaultSignerEmail = "{{Email}}", certificateId = secondCertId },
                    new { routingOrder = 2, role = "CC", roleName = "Kiểm toán nội bộ (CC)", defaultSignerName = "Ban Kiểm soát", defaultSignerEmail = "audit@minisign.vn", certificateId = defaultCertId }
                }),
                FieldsJson = System.Text.Json.JsonSerializer.Serialize(new object[]
                {
                    new { pageNumber = 1, x = 64.0, y = 610.0, width = 176.0, height = 68.0, fieldType = "Signature", recipientId = "1", label = "Bên A ký song song", required = true },
                    new { pageNumber = 1, x = 352.0, y = 610.0, width = 176.0, height = 68.0, fieldType = "Signature", recipientId = "2", label = "Đối tác ký song song", required = true },
                    new { pageNumber = 1, x = 352.0, y = 690.0, width = 140.0, height = 34.0, fieldType = "Date", recipientId = "2", label = "Ngày xác nhận NDA", required = true }
                })
            }
        };

        var addedTpl = false;
        foreach (var tpl in tplList)
        {
            if (!existingTplCodes.Contains(tpl.Code))
            {
                db.SigningTemplates.Add(tpl);
                addedTpl = true;
            }
        }
        if (addedTpl) await db.SaveChangesAsync();

        // 8. Seed EnvelopeFields for first envelope if empty
        var firstEnv = await db.SignEnvelopes.IgnoreQueryFilters()
            .Include(e => e.Signers)
            .Where(e => e.OrgId == orgId)
            .OrderBy(e => e.Id)
            .FirstOrDefaultAsync();
        if (firstEnv != null && !await db.EnvelopeFields.IgnoreQueryFilters().AnyAsync(f => f.EnvelopeId == firstEnv.Id))
        {
            var sList = firstEnv.Signers.OrderBy(s => s.StepOrder).ToList();
            var r1 = sList.ElementAtOrDefault(0);
            var r2 = sList.ElementAtOrDefault(1) ?? r1;
            if (r1 != null)
            {
                db.EnvelopeFields.AddRange(
                    new EnvelopeField
                    {
                        OrgId = orgId, EnvelopeId = firstEnv.Id, PageNumber = 1,
                        X = 56, Y = 590, Width = 180, Height = 70, FieldType = "Signature",
                        RecipientId = r1.Id.ToString(), SignerName = r1.SignerName, SignerRole = r1.RoleName,
                        Label = "Chữ ký Bên A", Required = true
                    },
                    new EnvelopeField
                    {
                        OrgId = orgId, EnvelopeId = firstEnv.Id, PageNumber = 1,
                        X = 246, Y = 582, Width = 110, Height = 88, FieldType = "TaxStamp",
                        RecipientId = r1.Id.ToString(), SignerName = r1.SignerName, SignerRole = "Đóng dấu",
                        Label = "Con dấu Thuế / Pháp nhân", Required = true
                    },
                    new EnvelopeField
                    {
                        OrgId = orgId, EnvelopeId = firstEnv.Id, PageNumber = 1,
                        X = 368, Y = 590, Width = 180, Height = 70, FieldType = "Signature",
                        RecipientId = r2!.Id.ToString(), SignerName = r2.SignerName, SignerRole = r2.RoleName,
                        Label = "Chữ ký Bên B", Required = true
                    },
                    new EnvelopeField
                    {
                        OrgId = orgId, EnvelopeId = firstEnv.Id, PageNumber = 1,
                        X = 368, Y = 672, Width = 140, Height = 36, FieldType = "Date",
                        RecipientId = r2.Id.ToString(), SignerName = r2.SignerName, SignerRole = r2.RoleName,
                        Label = "Ngày ký xác nhận", Required = true
                    }
                );
                await db.SaveChangesAsync();
            }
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
            "ALTER TABLE \"Certificates\" ADD COLUMN \"SealImageUrl\" TEXT NULL",

            "ALTER TABLE \"SignLogs\" ADD COLUMN \"EnvelopeId\" INTEGER NULL",
            "ALTER TABLE \"SignLogs\" ADD COLUMN \"EnvelopeCode\" TEXT NULL",
            "ALTER TABLE \"SignLogs\" ADD COLUMN \"SignerName\" TEXT NULL",
            "ALTER TABLE \"SignLogs\" ADD COLUMN \"ActionType\" TEXT NOT NULL DEFAULT 'Sign'",
            "ALTER TABLE \"SignLogs\" ADD COLUMN \"AuthMethod\" TEXT NOT NULL DEFAULT 'RSA-2048'",

            "CREATE TABLE IF NOT EXISTS \"SignMediaBundles\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"Scope\" TEXT NOT NULL, \"Images\" TEXT NOT NULL DEFAULT '', \"Videos\" TEXT NOT NULL DEFAULT '', \"Pdfs\" TEXT NOT NULL DEFAULT '')",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SignMediaBundles_OrgId_Scope\" ON \"SignMediaBundles\" (\"OrgId\", \"Scope\")",
            "CREATE TABLE IF NOT EXISTS \"SignEnvelopes\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_SignEnvelopes\" PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"Code\" TEXT NOT NULL, \"DocName\" TEXT NOT NULL, \"Content\" TEXT NOT NULL, \"ContentHash\" TEXT NOT NULL, \"Status\" INTEGER NOT NULL, \"CreatedAt\" TEXT NOT NULL, \"CompletedAt\" TEXT NULL)",
            "ALTER TABLE \"SignEnvelopes\" ADD COLUMN \"Category\" TEXT NOT NULL DEFAULT 'Hợp đồng'",
            "ALTER TABLE \"SignEnvelopes\" ADD COLUMN \"RoutingMode\" TEXT NOT NULL DEFAULT 'Sequential'",
            "ALTER TABLE \"SignEnvelopes\" ADD COLUMN \"WorkflowStage\" INTEGER NOT NULL DEFAULT 1",
            "ALTER TABLE \"SignEnvelopes\" ADD COLUMN \"SlaHours\" INTEGER NOT NULL DEFAULT 72",
            "ALTER TABLE \"SignEnvelopes\" ADD COLUMN \"SentAt\" TEXT NULL",
            "ALTER TABLE \"SignEnvelopes\" ADD COLUMN \"ExpiresAt\" TEXT NULL",
            "ALTER TABLE \"SignEnvelopes\" ADD COLUMN \"DeclinedAt\" TEXT NULL",
            "ALTER TABLE \"SignEnvelopes\" ADD COLUMN \"DeclineReason\" TEXT NULL",
            "ALTER TABLE \"SignEnvelopes\" ADD COLUMN \"AutoRemindHours\" INTEGER NOT NULL DEFAULT 24",
            "ALTER TABLE \"SignEnvelopes\" ADD COLUMN \"TemplateId\" INTEGER NULL",
            "ALTER TABLE \"SignEnvelopes\" ADD COLUMN \"BulkSendBatchId\" INTEGER NULL",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SignEnvelopes_OrgId_Code\" ON \"SignEnvelopes\" (\"OrgId\", \"Code\")",

            "CREATE TABLE IF NOT EXISTS \"EnvelopeSigners\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_EnvelopeSigners\" PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"EnvelopeId\" INTEGER NOT NULL, \"StepOrder\" INTEGER NOT NULL, \"SignerName\" TEXT NOT NULL, \"SignerEmail\" TEXT NOT NULL, \"CertificateId\" INTEGER NOT NULL, \"OtpCode\" TEXT NOT NULL, \"OtpExpiresAt\" TEXT NULL, \"Status\" INTEGER NOT NULL, \"Signature\" TEXT NULL, \"SignedAt\" TEXT NULL, \"RejectReason\" TEXT NULL)",
            "ALTER TABLE \"EnvelopeSigners\" ADD COLUMN \"OtpExpiresAt\" TEXT NULL",
            "ALTER TABLE \"EnvelopeSigners\" ADD COLUMN \"RoleName\" TEXT NOT NULL DEFAULT 'Signer'",
            "ALTER TABLE \"EnvelopeSigners\" ADD COLUMN \"Role\" TEXT NOT NULL DEFAULT 'Signer'",
            "ALTER TABLE \"EnvelopeSigners\" ADD COLUMN \"RoutingOrder\" INTEGER NOT NULL DEFAULT 1",
            "ALTER TABLE \"EnvelopeSigners\" ADD COLUMN \"AuthMethod\" TEXT NOT NULL DEFAULT 'EmailOTP'",
            "ALTER TABLE \"EnvelopeSigners\" ADD COLUMN \"ActivatedAt\" TEXT NULL",
            "ALTER TABLE \"EnvelopeSigners\" ADD COLUMN \"LastRemindedAt\" TEXT NULL",
            "ALTER TABLE \"EnvelopeSigners\" ADD COLUMN \"LastRemindedAtUtc\" TEXT NULL",
            "ALTER TABLE \"EnvelopeSigners\" ADD COLUMN \"ReminderCount\" INTEGER NOT NULL DEFAULT 0",
            "CREATE INDEX IF NOT EXISTS \"IX_EnvelopeSigners_EnvelopeId_StepOrder\" ON \"EnvelopeSigners\" (\"EnvelopeId\", \"StepOrder\")",

            "CREATE TABLE IF NOT EXISTS \"EnvelopeFields\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_EnvelopeFields\" PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"EnvelopeId\" INTEGER NOT NULL, \"PageNumber\" INTEGER NOT NULL DEFAULT 1, \"X\" REAL NOT NULL DEFAULT 0, \"Y\" REAL NOT NULL DEFAULT 0, \"Width\" REAL NOT NULL DEFAULT 176, \"Height\" REAL NOT NULL DEFAULT 68, \"FieldType\" TEXT NOT NULL DEFAULT 'Signature', \"RecipientId\" TEXT NULL, \"SignerName\" TEXT NULL, \"SignerRole\" TEXT NULL, \"Label\" TEXT NOT NULL DEFAULT 'Chữ ký số', \"Required\" INTEGER NOT NULL DEFAULT 1, \"TextValue\" TEXT NULL, \"UpdatedAtUtc\" TEXT NOT NULL)",
            "CREATE INDEX IF NOT EXISTS \"IX_EnvelopeFields_EnvelopeId_PageNumber\" ON \"EnvelopeFields\" (\"EnvelopeId\", \"PageNumber\")",

            "CREATE TABLE IF NOT EXISTS \"SigningTemplates\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_SigningTemplates\" PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"Code\" TEXT NOT NULL, \"Name\" TEXT NOT NULL, \"Category\" TEXT NOT NULL DEFAULT 'Hợp đồng', \"DocNamePattern\" TEXT NOT NULL DEFAULT 'HopDong_{{HoTen}}.pdf', \"ContentTemplate\" TEXT NOT NULL DEFAULT '', \"DefaultRoutingMode\" TEXT NOT NULL DEFAULT 'Sequential', \"SlaHours\" INTEGER NOT NULL DEFAULT 72, \"RolesJson\" TEXT NOT NULL DEFAULT '[]', \"FieldsJson\" TEXT NOT NULL DEFAULT '[]', \"IsActive\" INTEGER NOT NULL DEFAULT 1, \"CreatedAtUtc\" TEXT NOT NULL)",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SigningTemplates_OrgId_Code\" ON \"SigningTemplates\" (\"OrgId\", \"Code\")",

            "CREATE TABLE IF NOT EXISTS \"BulkSendBatches\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_BulkSendBatches\" PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"BatchCode\" TEXT NOT NULL, \"TemplateId\" INTEGER NOT NULL, \"TemplateName\" TEXT NOT NULL DEFAULT '', \"RoutingMode\" TEXT NOT NULL DEFAULT 'Sequential', \"TotalCount\" INTEGER NOT NULL DEFAULT 0, \"SuccessCount\" INTEGER NOT NULL DEFAULT 0, \"FailedCount\" INTEGER NOT NULL DEFAULT 0, \"CreatedBy\" TEXT NOT NULL DEFAULT 'Operator', \"CreatedAtUtc\" TEXT NOT NULL)",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_BulkSendBatches_OrgId_BatchCode\" ON \"BulkSendBatches\" (\"OrgId\", \"BatchCode\")",

            "CREATE TABLE IF NOT EXISTS \"BulkSendEnvelopes\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_BulkSendEnvelopes\" PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"BatchId\" INTEGER NOT NULL, \"TemplateId\" INTEGER NOT NULL, \"EnvelopeId\" INTEGER NULL, \"EnvelopeCode\" TEXT NOT NULL DEFAULT '', \"DocName\" TEXT NOT NULL DEFAULT '', \"RecipientName\" TEXT NOT NULL DEFAULT '', \"RecipientEmail\" TEXT NOT NULL DEFAULT '', \"RowIndex\" INTEGER NOT NULL DEFAULT 0, \"Status\" TEXT NOT NULL DEFAULT 'Sent', \"ErrorMessage\" TEXT NULL, \"DispatchedAtUtc\" TEXT NOT NULL)",
            "CREATE INDEX IF NOT EXISTS \"IX_BulkSendEnvelopes_BatchId_RowIndex\" ON \"BulkSendEnvelopes\" (\"BatchId\", \"RowIndex\")",

            "CREATE TABLE IF NOT EXISTS \"SignerReminderLogs\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_SignerReminderLogs\" PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"EnvelopeId\" INTEGER NOT NULL, \"EnvelopeCode\" TEXT NOT NULL DEFAULT '', \"SignerId\" INTEGER NOT NULL, \"SignerName\" TEXT NOT NULL DEFAULT '', \"SignerEmail\" TEXT NOT NULL DEFAULT '', \"RoutingOrder\" INTEGER NOT NULL DEFAULT 1, \"Channel\" TEXT NOT NULL DEFAULT 'Email', \"Message\" TEXT NOT NULL DEFAULT '', \"SentAtUtc\" TEXT NOT NULL)",
            "CREATE INDEX IF NOT EXISTS \"IX_SignerReminderLogs_OrgId_EnvelopeId_SentAtUtc\" ON \"SignerReminderLogs\" (\"OrgId\", \"EnvelopeId\", \"SentAtUtc\")",

            "CREATE TABLE IF NOT EXISTS \"SignerContacts\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_SignerContacts\" PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"ContactCode\" TEXT NOT NULL, \"FullName\" TEXT NOT NULL, \"Email\" TEXT NOT NULL, \"PhoneNumber\" TEXT NULL, \"CompanyName\" TEXT NULL, \"TaxCode\" TEXT NULL, \"JobTitle\" TEXT NULL, \"ContactGroup\" TEXT NOT NULL DEFAULT 'Nội bộ', \"DefaultAuthMethod\" TEXT NOT NULL DEFAULT 'EmailOTP', \"DefaultCertificateId\" INTEGER NULL, \"IsActive\" INTEGER NOT NULL DEFAULT 1, \"CreatedAt\" TEXT NOT NULL)",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SignerContacts_OrgId_ContactCode\" ON \"SignerContacts\" (\"OrgId\", \"ContactCode\")",

            "CREATE TABLE IF NOT EXISTS \"VerifyAuditLogs\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_VerifyAuditLogs\" PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"QueryInput\" TEXT NOT NULL, \"Method\" TEXT NOT NULL, \"ResultCode\" TEXT NOT NULL, \"CertSerial\" TEXT NULL, \"EnvelopeCode\" TEXT NULL, \"Summary\" TEXT NULL, \"VerifiedAt\" TEXT NOT NULL)",
            "CREATE INDEX IF NOT EXISTS \"IX_VerifyAuditLogs_OrgId_VerifiedAt\" ON \"VerifyAuditLogs\" (\"OrgId\", \"VerifiedAt\")",

            "CREATE TABLE IF NOT EXISTS \"SignGateTenantVaults\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_SignGateTenantVaults\" PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"VaultCode\" TEXT NOT NULL, \"TaxCode\" TEXT NOT NULL, \"TenantOrgName\" TEXT NOT NULL, \"CertificateId\" INTEGER NULL, \"CertSerial\" TEXT NOT NULL, \"ProviderName\" TEXT NOT NULL, \"HsmSlotLabel\" TEXT NOT NULL, \"SigningMode\" TEXT NOT NULL, \"PinPolicy\" TEXT NOT NULL, \"Status\" TEXT NOT NULL, \"WebhookUrl\" TEXT NULL, \"CreatedAt\" TEXT NOT NULL, \"UpdatedAt\" TEXT NOT NULL)",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SignGateTenantVaults_OrgId_VaultCode\" ON \"SignGateTenantVaults\" (\"OrgId\", \"VaultCode\")",

            "CREATE TABLE IF NOT EXISTS \"SignGateRequests\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_SignGateRequests\" PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"RequestCode\" TEXT NOT NULL, \"Channel\" TEXT NOT NULL, \"DocType\" TEXT NOT NULL, \"DocName\" TEXT NOT NULL, \"SourceContent\" TEXT NOT NULL, \"PayloadHashSha256\" TEXT NOT NULL, \"CertificateId\" INTEGER NULL, \"CertSerial\" TEXT NOT NULL, \"TsaTokenId\" TEXT NULL, \"SignatureBase64\" TEXT NULL, \"Status\" TEXT NOT NULL, \"CallbackWebhookUrl\" TEXT NULL, \"WebhookStatus\" TEXT NOT NULL, \"RequestedBy\" TEXT NOT NULL, \"CreatedAt\" TEXT NOT NULL, \"SignedAt\" TEXT NULL)",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SignGateRequests_OrgId_RequestCode\" ON \"SignGateRequests\" (\"OrgId\", \"RequestCode\")",

            "CREATE TABLE IF NOT EXISTS \"SignGateTsaStamps\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_SignGateTsaStamps\" PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"StampToken\" TEXT NOT NULL, \"PolicyOid\" TEXT NOT NULL, \"DigestAlgorithm\" TEXT NOT NULL, \"HashHex\" TEXT NOT NULL, \"SerialHex\" TEXT NOT NULL, \"TsaAuthority\" TEXT NOT NULL, \"RequestCode\" TEXT NULL, \"AccuracyMs\" INTEGER NOT NULL, \"GenTimeUtc\" TEXT NOT NULL)",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SignGateTsaStamps_OrgId_StampToken\" ON \"SignGateTsaStamps\" (\"OrgId\", \"StampToken\")",

            "CREATE TABLE IF NOT EXISTS \"SignGateCrlOcspChecks\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_SignGateCrlOcspChecks\" PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"CertSerial\" TEXT NOT NULL, \"CheckType\" TEXT NOT NULL, \"RevocationStatus\" TEXT NOT NULL, \"ResponderUrl\" TEXT NOT NULL, \"ReasonCode\" TEXT NULL, \"Summary\" TEXT NULL, \"CheckedAtUtc\" TEXT NOT NULL)",
            "CREATE INDEX IF NOT EXISTS \"IX_SignGateCrlOcspChecks_OrgId_CheckedAtUtc\" ON \"SignGateCrlOcspChecks\" (\"OrgId\", \"CheckedAtUtc\")",

            "CREATE TABLE IF NOT EXISTS \"SignGateWebhookEvents\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_SignGateWebhookEvents\" PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"EventCode\" TEXT NOT NULL, \"RequestCode\" TEXT NULL, \"TargetUrl\" TEXT NOT NULL, \"EventType\" TEXT NOT NULL, \"PayloadJson\" TEXT NOT NULL, \"HttpStatus\" INTEGER NOT NULL, \"AttemptCount\" INTEGER NOT NULL, \"Status\" TEXT NOT NULL, \"LastError\" TEXT NULL, \"LastDispatchedAtUtc\" TEXT NOT NULL)",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SignGateWebhookEvents_OrgId_EventCode\" ON \"SignGateWebhookEvents\" (\"OrgId\", \"EventCode\")",

            "CREATE TABLE IF NOT EXISTS \"UsbTokenSessions\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_UsbTokenSessions\" PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"SessionCode\" TEXT NOT NULL, \"BridgeTransport\" TEXT NOT NULL, \"BridgeEndpoint\" TEXT NOT NULL, \"CertificateId\" INTEGER NOT NULL, \"CertSerial\" TEXT NOT NULL, \"CertSubject\" TEXT NOT NULL, \"DocName\" TEXT NOT NULL, \"XmlOrPdfMode\" TEXT NOT NULL, \"Algorithm\" TEXT NOT NULL, \"SourceContent\" TEXT NOT NULL, \"HashHex\" TEXT NOT NULL, \"DigestInfoBase64\" TEXT NOT NULL, \"ClientSignedHashBase64\" TEXT NULL, \"SignedEnvelopeOutput\" TEXT NULL, \"UseServerFallback\" INTEGER NOT NULL, \"Status\" TEXT NOT NULL, \"CreatedAtUtc\" TEXT NOT NULL, \"FinalizedAtUtc\" TEXT NULL)",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_UsbTokenSessions_OrgId_SessionCode\" ON \"UsbTokenSessions\" (\"OrgId\", \"SessionCode\")"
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
        var tables = new[]
        {
            "Certificates", "SignLogs", "SignEnvelopes", "EnvelopeSigners", "EnvelopeFields", "SigningTemplates", "BulkSendBatches", "BulkSendEnvelopes", "SignerReminderLogs", "SignerContacts", "VerifyAuditLogs",
            "SignGateTenantVaults", "SignGateRequests", "SignGateTsaStamps", "SignGateCrlOcspChecks", "SignGateWebhookEvents", "UsbTokenSessions"
        };
        var sql = new List<string> {
            "CREATE SCHEMA IF NOT EXISTS minisign",
            "CREATE TABLE IF NOT EXISTS minisign.\"SignMediaBundles\" (\"Id\" serial PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"Scope\" text NOT NULL, \"Images\" text NOT NULL DEFAULT '', \"Videos\" text NOT NULL DEFAULT '', \"Pdfs\" text NOT NULL DEFAULT '')",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SignMediaBundles_OrgId_Scope\" ON minisign.\"SignMediaBundles\" (\"OrgId\", \"Scope\")",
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
            "ALTER TABLE minisign.\"Certificates\" ADD COLUMN IF NOT EXISTS \"SealImageUrl\" text NULL",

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
            "ALTER TABLE minisign.\"SignEnvelopes\" ADD COLUMN IF NOT EXISTS \"AutoRemindHours\" integer NOT NULL DEFAULT 24",
            "ALTER TABLE minisign.\"SignEnvelopes\" ADD COLUMN IF NOT EXISTS \"TemplateId\" integer NULL",
            "ALTER TABLE minisign.\"SignEnvelopes\" ADD COLUMN IF NOT EXISTS \"BulkSendBatchId\" integer NULL",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SignEnvelopes_OrgId_Code\" ON minisign.\"SignEnvelopes\" (\"OrgId\", \"Code\")",

            $"CREATE TABLE IF NOT EXISTS minisign.\"EnvelopeSigners\" (\"Id\" serial PRIMARY KEY, \"OrgId\" uuid NOT NULL DEFAULT '{def}', \"EnvelopeId\" integer NOT NULL, \"StepOrder\" integer NOT NULL, \"SignerName\" text NOT NULL DEFAULT '', \"SignerEmail\" text NOT NULL DEFAULT '', \"CertificateId\" integer NOT NULL, \"OtpCode\" text NOT NULL DEFAULT '', \"OtpExpiresAt\" timestamp NULL, \"Status\" integer NOT NULL DEFAULT 0, \"Signature\" text NULL, \"SignedAt\" timestamp NULL, \"RejectReason\" text NULL)",
            "ALTER TABLE minisign.\"EnvelopeSigners\" ADD COLUMN IF NOT EXISTS \"OtpExpiresAt\" timestamp NULL",
            "ALTER TABLE minisign.\"EnvelopeSigners\" ADD COLUMN IF NOT EXISTS \"RoleName\" text NOT NULL DEFAULT 'Signer'",
            "ALTER TABLE minisign.\"EnvelopeSigners\" ADD COLUMN IF NOT EXISTS \"Role\" text NOT NULL DEFAULT 'Signer'",
            "ALTER TABLE minisign.\"EnvelopeSigners\" ADD COLUMN IF NOT EXISTS \"RoutingOrder\" integer NOT NULL DEFAULT 1",
            "ALTER TABLE minisign.\"EnvelopeSigners\" ADD COLUMN IF NOT EXISTS \"AuthMethod\" text NOT NULL DEFAULT 'EmailOTP'",
            "ALTER TABLE minisign.\"EnvelopeSigners\" ADD COLUMN IF NOT EXISTS \"ActivatedAt\" timestamp NULL",
            "ALTER TABLE minisign.\"EnvelopeSigners\" ADD COLUMN IF NOT EXISTS \"LastRemindedAt\" timestamp NULL",
            "ALTER TABLE minisign.\"EnvelopeSigners\" ADD COLUMN IF NOT EXISTS \"LastRemindedAtUtc\" timestamp NULL",
            "ALTER TABLE minisign.\"EnvelopeSigners\" ADD COLUMN IF NOT EXISTS \"ReminderCount\" integer NOT NULL DEFAULT 0",
            "CREATE INDEX IF NOT EXISTS \"IX_EnvelopeSigners_EnvelopeId_StepOrder\" ON minisign.\"EnvelopeSigners\" (\"EnvelopeId\", \"StepOrder\")",

            $"CREATE TABLE IF NOT EXISTS minisign.\"EnvelopeFields\" (\"Id\" serial PRIMARY KEY, \"OrgId\" uuid NOT NULL DEFAULT '{def}', \"EnvelopeId\" integer NOT NULL, \"PageNumber\" integer NOT NULL DEFAULT 1, \"X\" double precision NOT NULL DEFAULT 0, \"Y\" double precision NOT NULL DEFAULT 0, \"Width\" double precision NOT NULL DEFAULT 176, \"Height\" double precision NOT NULL DEFAULT 68, \"FieldType\" text NOT NULL DEFAULT 'Signature', \"RecipientId\" text NULL, \"SignerName\" text NULL, \"SignerRole\" text NULL, \"Label\" text NOT NULL DEFAULT 'Chữ ký số', \"Required\" boolean NOT NULL DEFAULT true, \"TextValue\" text NULL, \"UpdatedAtUtc\" timestamp NOT NULL DEFAULT now())",
            "CREATE INDEX IF NOT EXISTS \"IX_EnvelopeFields_EnvelopeId_PageNumber\" ON minisign.\"EnvelopeFields\" (\"EnvelopeId\", \"PageNumber\")",

            $"CREATE TABLE IF NOT EXISTS minisign.\"SigningTemplates\" (\"Id\" serial PRIMARY KEY, \"OrgId\" uuid NOT NULL DEFAULT '{def}', \"Code\" text NOT NULL DEFAULT '', \"Name\" text NOT NULL DEFAULT '', \"Category\" text NOT NULL DEFAULT 'Hợp đồng', \"DocNamePattern\" text NOT NULL DEFAULT 'HopDong_{{HoTen}}.pdf', \"ContentTemplate\" text NOT NULL DEFAULT '', \"DefaultRoutingMode\" text NOT NULL DEFAULT 'Sequential', \"SlaHours\" integer NOT NULL DEFAULT 72, \"RolesJson\" text NOT NULL DEFAULT '[]', \"FieldsJson\" text NOT NULL DEFAULT '[]', \"IsActive\" boolean NOT NULL DEFAULT true, \"CreatedAtUtc\" timestamp NOT NULL DEFAULT now())",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SigningTemplates_OrgId_Code\" ON minisign.\"SigningTemplates\" (\"OrgId\", \"Code\")",

            $"CREATE TABLE IF NOT EXISTS minisign.\"BulkSendBatches\" (\"Id\" serial PRIMARY KEY, \"OrgId\" uuid NOT NULL DEFAULT '{def}', \"BatchCode\" text NOT NULL DEFAULT '', \"TemplateId\" integer NOT NULL DEFAULT 0, \"TemplateName\" text NOT NULL DEFAULT '', \"RoutingMode\" text NOT NULL DEFAULT 'Sequential', \"TotalCount\" integer NOT NULL DEFAULT 0, \"SuccessCount\" integer NOT NULL DEFAULT 0, \"FailedCount\" integer NOT NULL DEFAULT 0, \"CreatedBy\" text NOT NULL DEFAULT 'Operator', \"CreatedAtUtc\" timestamp NOT NULL DEFAULT now())",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_BulkSendBatches_OrgId_BatchCode\" ON minisign.\"BulkSendBatches\" (\"OrgId\", \"BatchCode\")",

            $"CREATE TABLE IF NOT EXISTS minisign.\"BulkSendEnvelopes\" (\"Id\" serial PRIMARY KEY, \"OrgId\" uuid NOT NULL DEFAULT '{def}', \"BatchId\" integer NOT NULL DEFAULT 0, \"TemplateId\" integer NOT NULL DEFAULT 0, \"EnvelopeId\" integer NULL, \"EnvelopeCode\" text NOT NULL DEFAULT '', \"DocName\" text NOT NULL DEFAULT '', \"RecipientName\" text NOT NULL DEFAULT '', \"RecipientEmail\" text NOT NULL DEFAULT '', \"RowIndex\" integer NOT NULL DEFAULT 0, \"Status\" text NOT NULL DEFAULT 'Sent', \"ErrorMessage\" text NULL, \"DispatchedAtUtc\" timestamp NOT NULL DEFAULT now())",
            "CREATE INDEX IF NOT EXISTS \"IX_BulkSendEnvelopes_BatchId_RowIndex\" ON minisign.\"BulkSendEnvelopes\" (\"BatchId\", \"RowIndex\")",

            $"CREATE TABLE IF NOT EXISTS minisign.\"SignerReminderLogs\" (\"Id\" serial PRIMARY KEY, \"OrgId\" uuid NOT NULL DEFAULT '{def}', \"EnvelopeId\" integer NOT NULL DEFAULT 0, \"EnvelopeCode\" text NOT NULL DEFAULT '', \"SignerId\" integer NOT NULL DEFAULT 0, \"SignerName\" text NOT NULL DEFAULT '', \"SignerEmail\" text NOT NULL DEFAULT '', \"RoutingOrder\" integer NOT NULL DEFAULT 1, \"Channel\" text NOT NULL DEFAULT 'Email', \"Message\" text NOT NULL DEFAULT '', \"SentAtUtc\" timestamp NOT NULL DEFAULT now())",
            "CREATE INDEX IF NOT EXISTS \"IX_SignerReminderLogs_OrgId_EnvelopeId_SentAtUtc\" ON minisign.\"SignerReminderLogs\" (\"OrgId\", \"EnvelopeId\", \"SentAtUtc\")",

            $"CREATE TABLE IF NOT EXISTS minisign.\"SignerContacts\" (\"Id\" serial PRIMARY KEY, \"OrgId\" uuid NOT NULL DEFAULT '{def}', \"ContactCode\" text NOT NULL DEFAULT '', \"FullName\" text NOT NULL DEFAULT '', \"Email\" text NOT NULL DEFAULT '', \"PhoneNumber\" text NULL, \"CompanyName\" text NULL, \"TaxCode\" text NULL, \"JobTitle\" text NULL, \"ContactGroup\" text NOT NULL DEFAULT 'Nội bộ', \"DefaultAuthMethod\" text NOT NULL DEFAULT 'EmailOTP', \"DefaultCertificateId\" integer NULL, \"IsActive\" boolean NOT NULL DEFAULT true, \"CreatedAt\" timestamp NOT NULL DEFAULT now())",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SignerContacts_OrgId_ContactCode\" ON minisign.\"SignerContacts\" (\"OrgId\", \"ContactCode\")",

            $"CREATE TABLE IF NOT EXISTS minisign.\"VerifyAuditLogs\" (\"Id\" serial PRIMARY KEY, \"OrgId\" uuid NOT NULL DEFAULT '{def}', \"QueryInput\" text NOT NULL DEFAULT '', \"Method\" text NOT NULL DEFAULT 'Hash', \"ResultCode\" text NOT NULL DEFAULT 'VALID', \"CertSerial\" text NULL, \"EnvelopeCode\" text NULL, \"Summary\" text NULL, \"VerifiedAt\" timestamp NOT NULL DEFAULT now())",
            "CREATE INDEX IF NOT EXISTS \"IX_VerifyAuditLogs_OrgId_VerifiedAt\" ON minisign.\"VerifyAuditLogs\" (\"OrgId\", \"VerifiedAt\")",

            $"CREATE TABLE IF NOT EXISTS minisign.\"SignGateTenantVaults\" (\"Id\" serial PRIMARY KEY, \"OrgId\" uuid NOT NULL DEFAULT '{def}', \"VaultCode\" text NOT NULL DEFAULT '', \"TaxCode\" text NOT NULL DEFAULT '', \"TenantOrgName\" text NOT NULL DEFAULT '', \"CertificateId\" integer NULL, \"CertSerial\" text NOT NULL DEFAULT '', \"ProviderName\" text NOT NULL DEFAULT 'VinaCA HSM', \"HsmSlotLabel\" text NOT NULL DEFAULT 'SLOT-01', \"SigningMode\" text NOT NULL DEFAULT 'RemoteHSM', \"PinPolicy\" text NOT NULL DEFAULT 'SHA256withRSA', \"Status\" text NOT NULL DEFAULT 'ACTIVE', \"WebhookUrl\" text NULL, \"CreatedAt\" timestamp NOT NULL DEFAULT now(), \"UpdatedAt\" timestamp NOT NULL DEFAULT now())",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SignGateTenantVaults_OrgId_VaultCode\" ON minisign.\"SignGateTenantVaults\" (\"OrgId\", \"VaultCode\")",

            $"CREATE TABLE IF NOT EXISTS minisign.\"SignGateRequests\" (\"Id\" serial PRIMARY KEY, \"OrgId\" uuid NOT NULL DEFAULT '{def}', \"RequestCode\" text NOT NULL DEFAULT '', \"Channel\" text NOT NULL DEFAULT 'TVAN', \"DocType\" text NOT NULL DEFAULT 'XML_TT78', \"DocName\" text NOT NULL DEFAULT '', \"SourceContent\" text NOT NULL DEFAULT '', \"PayloadHashSha256\" text NOT NULL DEFAULT '', \"CertificateId\" integer NULL, \"CertSerial\" text NOT NULL DEFAULT '', \"TsaTokenId\" text NULL, \"SignatureBase64\" text NULL, \"Status\" text NOT NULL DEFAULT 'QUEUED', \"CallbackWebhookUrl\" text NULL, \"WebhookStatus\" text NOT NULL DEFAULT 'NONE', \"RequestedBy\" text NOT NULL DEFAULT 'SignGate API', \"CreatedAt\" timestamp NOT NULL DEFAULT now(), \"SignedAt\" timestamp NULL)",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SignGateRequests_OrgId_RequestCode\" ON minisign.\"SignGateRequests\" (\"OrgId\", \"RequestCode\")",

            $"CREATE TABLE IF NOT EXISTS minisign.\"SignGateTsaStamps\" (\"Id\" serial PRIMARY KEY, \"OrgId\" uuid NOT NULL DEFAULT '{def}', \"StampToken\" text NOT NULL DEFAULT '', \"PolicyOid\" text NOT NULL DEFAULT '1.2.840.113549.1.9.16.2.14', \"DigestAlgorithm\" text NOT NULL DEFAULT 'SHA-256', \"HashHex\" text NOT NULL DEFAULT '', \"SerialHex\" text NOT NULL DEFAULT '', \"TsaAuthority\" text NOT NULL DEFAULT '', \"RequestCode\" text NULL, \"AccuracyMs\" integer NOT NULL DEFAULT 12, \"GenTimeUtc\" timestamp NOT NULL DEFAULT now())",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SignGateTsaStamps_OrgId_StampToken\" ON minisign.\"SignGateTsaStamps\" (\"OrgId\", \"StampToken\")",

            $"CREATE TABLE IF NOT EXISTS minisign.\"SignGateCrlOcspChecks\" (\"Id\" serial PRIMARY KEY, \"OrgId\" uuid NOT NULL DEFAULT '{def}', \"CertSerial\" text NOT NULL DEFAULT '', \"CheckType\" text NOT NULL DEFAULT 'OCSP', \"RevocationStatus\" text NOT NULL DEFAULT 'GOOD', \"ResponderUrl\" text NOT NULL DEFAULT '', \"ReasonCode\" text NULL, \"Summary\" text NULL, \"CheckedAtUtc\" timestamp NOT NULL DEFAULT now())",
            "CREATE INDEX IF NOT EXISTS \"IX_SignGateCrlOcspChecks_OrgId_CheckedAtUtc\" ON minisign.\"SignGateCrlOcspChecks\" (\"OrgId\", \"CheckedAtUtc\")",

            $"CREATE TABLE IF NOT EXISTS minisign.\"SignGateWebhookEvents\" (\"Id\" serial PRIMARY KEY, \"OrgId\" uuid NOT NULL DEFAULT '{def}', \"EventCode\" text NOT NULL DEFAULT '', \"RequestCode\" text NULL, \"TargetUrl\" text NOT NULL DEFAULT '', \"EventType\" text NOT NULL DEFAULT 'signgate.signed', \"PayloadJson\" text NOT NULL DEFAULT '{{}}', \"HttpStatus\" integer NOT NULL DEFAULT 200, \"AttemptCount\" integer NOT NULL DEFAULT 1, \"Status\" text NOT NULL DEFAULT 'DELIVERED', \"LastError\" text NULL, \"LastDispatchedAtUtc\" timestamp NOT NULL DEFAULT now())",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SignGateWebhookEvents_OrgId_EventCode\" ON minisign.\"SignGateWebhookEvents\" (\"OrgId\", \"EventCode\")",

            $"CREATE TABLE IF NOT EXISTS minisign.\"UsbTokenSessions\" (\"Id\" serial PRIMARY KEY, \"OrgId\" uuid NOT NULL DEFAULT '{def}', \"SessionCode\" text NOT NULL DEFAULT '', \"BridgeTransport\" text NOT NULL DEFAULT 'HTTP', \"BridgeEndpoint\" text NOT NULL DEFAULT '', \"CertificateId\" integer NOT NULL DEFAULT 0, \"CertSerial\" text NOT NULL DEFAULT '', \"CertSubject\" text NOT NULL DEFAULT '', \"DocName\" text NOT NULL DEFAULT '', \"XmlOrPdfMode\" text NOT NULL DEFAULT 'XML', \"Algorithm\" text NOT NULL DEFAULT 'SHA256withRSA', \"SourceContent\" text NOT NULL DEFAULT '', \"HashHex\" text NOT NULL DEFAULT '', \"DigestInfoBase64\" text NOT NULL DEFAULT '', \"ClientSignedHashBase64\" text NULL, \"SignedEnvelopeOutput\" text NULL, \"UseServerFallback\" boolean NOT NULL DEFAULT false, \"Status\" text NOT NULL DEFAULT 'HASH_PREPARED', \"CreatedAtUtc\" timestamp NOT NULL DEFAULT now(), \"FinalizedAtUtc\" timestamp NULL)",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_UsbTokenSessions_OrgId_SessionCode\" ON minisign.\"UsbTokenSessions\" (\"OrgId\", \"SessionCode\")"
        };
        foreach (var t in tables) sql.Add($"ALTER TABLE minisign.\"{t}\" ADD COLUMN IF NOT EXISTS \"OrgId\" uuid NOT NULL DEFAULT '{def}'");

        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
        foreach (var s in sql)
        {
            try
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = s;
                await cmd.ExecuteNonQueryAsync();
            }
            catch (Exception ex) { Serilog.Log.Debug("MigratePostgresAsync skipped statement: {Msg}", ex.Message); }
        }
    }
}
