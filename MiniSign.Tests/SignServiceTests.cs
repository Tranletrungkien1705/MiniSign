using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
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
}
