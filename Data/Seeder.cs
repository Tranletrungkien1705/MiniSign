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
