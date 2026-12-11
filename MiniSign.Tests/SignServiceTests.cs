using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniSign.Controllers;
using MiniSign.Data;
using MiniSign.Models;
using MiniSign.Services;
using Xunit;

namespace MiniSign.Tests;

/// <summary>Test ký số RSA: cấp chứng thư, ký→verify hợp lệ, sửa nội dung→verify fail, thu hồi chặn ký.</summary>
public class SignServiceTests
{
    private static (AppDbContext db, ISignService svc, SqliteConnection conn) NewSvc()
    {
        var conn = new SqliteConnection("DataSource=:memory:"); conn.Open();
        var opt = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(conn).Options;
        var db = new AppDbContext(opt, new TenantContext { OrgId = TenantContext.DefaultOrgId });
        db.Database.EnsureCreated();
        return (db, new SignService(db), conn);
    }

    [Fact]
    public async Task CreateCert_GeneratesSerial()
    {
        var (db, svc, conn) = NewSvc(); using (conn)
        {
            var (ok, _, id) = await svc.CreateCertAsync("Cty ABC", 3);
            Assert.True(ok);
            var c = await svc.GetCertAsync(id);
            Assert.False(string.IsNullOrEmpty(c!.Serial));
            Assert.Contains("ABC", c.Subject);
        }
    }

    [Fact]
    public async Task Sign_ThenVerify_Valid()
    {
        var (db, svc, conn) = NewSvc(); using (conn)
        {
            var (_, _, id) = await svc.CreateCertAsync("Cty ABC", 3);
            var c = await svc.GetCertAsync(id);
            var sign = await svc.SignAsync(id, "doc.txt", "Nội dung hợp đồng ABC");
            Assert.True(sign.ok);
            var v = await svc.VerifyAsync(c!.Serial, "Nội dung hợp đồng ABC", sign.signature!);
            Assert.True(v.valid);
        }
    }

    [Fact]
    public async Task Verify_TamperedContent_Invalid()
    {
        var (db, svc, conn) = NewSvc(); using (conn)
        {
            var (_, _, id) = await svc.CreateCertAsync("Cty ABC", 3);
            var c = await svc.GetCertAsync(id);
            var sign = await svc.SignAsync(id, "doc.txt", "Nội dung gốc");
            var v = await svc.VerifyAsync(c!.Serial, "Nội dung ĐÃ SỬA", sign.signature!);
            Assert.False(v.valid);   // nội dung khác → chữ ký không khớp
        }
    }

    [Fact]
    public async Task Revoke_BlocksSigning()
    {
        var (db, svc, conn) = NewSvc(); using (conn)
        {
            var (_, _, id) = await svc.CreateCertAsync("Cty ABC", 3);
            await svc.RevokeAsync(id);
            var sign = await svc.SignAsync(id, "doc.txt", "abc");
            Assert.False(sign.ok);   // chứng thư thu hồi không ký được
        }
    }

    [Fact]
    public async Task Verify_UnknownSerial_Invalid()
    {
        var (db, svc, conn) = NewSvc(); using (conn)
        {
            var v = await svc.VerifyAsync("KHONGCO", "abc", "xxx");
            Assert.False(v.valid);
        }
    }

    [Fact]
    public async Task Sign_LogsRecorded()
    {
        var (db, svc, conn) = NewSvc(); using (conn)
        {
            var (_, _, id) = await svc.CreateCertAsync("Cty ABC", 3);
            await svc.SignAsync(id, "doc.txt", "abc");
            var logs = await svc.SignLogsAsync(id);
            Assert.Single(logs);
        }
    }

    [Fact]
    public async Task Envelope_MultiSignerRouting_And_OtpEnforcement()
    {
        var (db, svc, conn) = NewSvc(); using (conn)
        {
            var (_, _, c1) = await svc.CreateCertAsync("Giám đốc A", 3);
            var (_, _, c2) = await svc.CreateCertAsync("Kế toán B", 3);
            var (ok, _, envId) = await svc.CreateEnvelopeAsync("HopDong.pdf", "Điều khoản hợp đồng", new()
            {
                new("Ông A", "a@cty.vn", c1),
                new("Bà B", "b@cty.vn", c2)
            });
            Assert.True(ok);
            var env = await svc.GetEnvelopeAsync(envId);
            var s1 = env!.Signers.First(s => s.StepOrder == 1);
            var s2 = env.Signers.First(s => s.StepOrder == 2);

            // Bước 2 chưa đến lượt -> bị chặn
            var (earlyOk, _) = await svc.SignEnvelopeStepAsync(envId, s2.Id, s2.OtpCode);
            Assert.False(earlyOk);

            // Sai OTP -> bị chặn
            var (badOtp, _) = await svc.SignEnvelopeStepAsync(envId, s1.Id, "000000");
            Assert.False(badOtp);

            // Bước 1 ký đúng OTP -> chuyển sang bước 2
            var (step1Ok, _) = await svc.SignEnvelopeStepAsync(envId, s1.Id, s1.OtpCode);
            Assert.True(step1Ok);

            // Bước 2 ký đúng OTP -> hoàn tất hồ sơ
            var (step2Ok, _) = await svc.SignEnvelopeStepAsync(envId, s2.Id, s2.OtpCode);
            Assert.True(step2Ok);

            var done = await svc.GetEnvelopeAsync(envId);
            Assert.Equal(EnvelopeStatus.Completed, done!.Status);
            Assert.NotNull(done.CompletedAt);
        }
    }

    private sealed class NoopCache : ICache
    {
        public bool Enabled => false;
        public Task<T?> GetAsync<T>(string key) => Task.FromResult<T?>(default);
        public Task SetAsync<T>(string key, T value, TimeSpan ttl) => Task.CompletedTask;
        public Task RemoveByPrefixAsync(string prefix) => Task.CompletedTask;
    }

    [Fact]
    public async Task ApiV1_GetEnvelopes_DoesNotExposePlaintextOtpCode()
    {
        var (_, svc, conn) = NewSvc();
        using (conn)
        {
            var (_, _, c1) = await svc.CreateCertAsync("Giám đốc A", 3);
            var (_, _, c2) = await svc.CreateCertAsync("Kế toán B", 3);
            var (ok, _, envId) = await svc.CreateEnvelopeAsync("HopDong_BaoMat.pdf", "Nội dung cần ký", new()
            {
                new("Ông A", "a@cty.vn", c1),
                new("Bà B", "b@cty.vn", c2)
            });
            Assert.True(ok);

            var env = await svc.GetEnvelopeAsync(envId);
            var s1 = env!.Signers.First(s => s.StepOrder == 1);
            var s2 = env.Signers.First(s => s.StepOrder == 2);
            var otp1 = s1.OtpCode;
            var otp2 = s2.OtpCode;
            Assert.False(string.IsNullOrEmpty(otp1));

            var ctrl = new ApiV1Controller(svc, new NoopCache(), new TenantContext { OrgId = TenantContext.DefaultOrgId });

            var listRes = Assert.IsType<OkObjectResult>(await ctrl.Envelopes());
            var listJson = JsonSerializer.Serialize(listRes.Value);
            Assert.DoesNotContain("otpCode", listJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(otp1, listJson, StringComparison.Ordinal);
            Assert.DoesNotContain(otp2, listJson, StringComparison.Ordinal);
            Assert.Contains("hasActiveOtp", listJson, StringComparison.Ordinal);
            Assert.Contains("otpExpiresAt", listJson, StringComparison.Ordinal);

            var detailRes = Assert.IsType<OkObjectResult>(await ctrl.Envelope(envId));
            var detailJson = JsonSerializer.Serialize(detailRes.Value);
            Assert.DoesNotContain("otpCode", detailJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(otp1, detailJson, StringComparison.Ordinal);
            Assert.DoesNotContain(otp2, detailJson, StringComparison.Ordinal);
            Assert.Contains("hasActiveOtp", detailJson, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task SendSignerOtp_RotatesOtp_And_InvalidatesPreviousOtp()
    {
        var (_, svc, conn) = NewSvc();
        using (conn)
        {
            var (_, _, c1) = await svc.CreateCertAsync("Giám đốc A", 3);
            var (_, _, envId) = await svc.CreateEnvelopeAsync("Doc.pdf", "Content", new() { new("Ông A", "a@cty.vn", c1) });
            var env = await svc.GetEnvelopeAsync(envId);
            var s1 = env!.Signers.First();
            var oldOtp = s1.OtpCode;

            var (ok, _, newOtp, expiresAt, masked) = await svc.SendSignerOtpAsync(envId, s1.Id);
            Assert.True(ok);
            Assert.False(string.IsNullOrEmpty(newOtp));
            Assert.NotNull(expiresAt);
            Assert.Equal("a***@cty.vn", masked);

            if (oldOtp != newOtp)
            {
                var (oldFail, _) = await svc.SignEnvelopeStepAsync(envId, s1.Id, oldOtp);
                Assert.False(oldFail);
            }

            var (newOk, _) = await svc.SignEnvelopeStepAsync(envId, s1.Id, newOtp!);
            Assert.True(newOk);
        }
    }

    [Fact]
    public async Task Seeder_IsIdempotent_AndSeedsEnterpriseCertsAndEnvelopes()
    {
        var (db, svc, conn) = NewSvc(); using (conn)
        {
            await Seeder.SeedAsync(db);
            await Seeder.SeedAsync(db); // idempotent check
            Assert.Equal(9, await db.Certificates.CountAsync());
            Assert.Equal(13, await db.SignEnvelopes.CountAsync());
            Assert.True(await db.SignLogs.CountAsync() >= 18);

            var env = await db.SignEnvelopes.Include(e => e.Signers).ThenInclude(s => s.Certificate)
                .FirstAsync(e => e.Code == "HS-2026-DS01");
            var s1 = env.Signers.First(s => s.StepOrder == 1);
            var verify = await svc.VerifyAsync(s1.Certificate!.Serial, env.Content, s1.Signature!);
            Assert.True(verify.valid);
        }
    }

    [Fact]
    public async Task CertSealSvg_And_CustomSealImageUrl_WorkEndToEnd()
    {
        var (db, svc, conn) = NewSvc(); using (conn)
        {
            await Seeder.SeedAsync(db);
            var hsm = await db.Certificates.FirstAsync(c => c.Serial == "hsmcloud20260455667704");
            var ctrl = new ApiV1Controller(svc, new NoopCache(), new TenantContext { OrgId = TenantContext.DefaultOrgId })
            {
                ControllerContext = new ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext() }
            };

            var svgRes = Assert.IsType<ContentResult>(await ctrl.CertSealSvg(hsm.Id));
            Assert.Equal("image/svg+xml; charset=utf-8", svgRes.ContentType);
            Assert.Contains("hsmcloud20260455667704", svgRes.Content);
            Assert.Contains("HSM Cloud", svgRes.Content);

            var dataUrl = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";
            var (ok, _) = await svc.UpdateCertAsync(hsm.Id, hsm.Subject, hsm.ProviderName, hsm.TaxCode, null, dataUrl, updateSealImage: true);
            Assert.True(ok);
            var updated = await svc.GetCertAsync(hsm.Id);
            Assert.Equal(dataUrl, updated!.SealImageUrl);
        }
    }
}
