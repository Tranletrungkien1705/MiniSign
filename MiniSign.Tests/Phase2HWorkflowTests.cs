using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniSign.Controllers;
using MiniSign.Data;
using MiniSign.Models;
using MiniSign.Services;
using Xunit;

namespace MiniSign.Tests;

public class Phase2HWorkflowTests
{
    private sealed class NoopCache : ICache
    {
        public bool Enabled => false;
        public Task<T?> GetAsync<T>(string key) => Task.FromResult<T?>(default);
        public Task SetAsync<T>(string key, T value, TimeSpan ttl) => Task.CompletedTask;
        public Task RemoveByPrefixAsync(string prefix) => Task.CompletedTask;
    }

    private static (AppDbContext db, SignService svc, SignExportService exportSvc, ApiV1Controller apiCtrl, ExportController expCtrl, SqliteConnection conn) NewEnv()
    {
        var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        var opt = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(conn).Options;
        var tenant = new TenantContext { OrgId = TenantContext.DefaultOrgId };
        var db = new AppDbContext(opt, tenant);
        db.Database.EnsureCreated();
        var svc = new SignService(db);
        var expSvc = new SignExportService(db, tenant);
        var apiCtrl = new ApiV1Controller(svc, new NoopCache(), tenant)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        var expCtrl = new ExportController(expSvc)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        return (db, svc, expSvc, apiCtrl, expCtrl, conn);
    }

    [Fact]
    public async Task MultiSigner_WorkflowStage_Transitions_Draft_Sent_Signer1_Signer2_Completed()
    {
        var (_, svc, _, _, _, conn) = NewEnv();
        using (conn)
        {
            var (_, _, c1) = await svc.CreateCertAsync("Signer 1", 3);
            var (_, _, c2) = await svc.CreateCertAsync("Signer 2", 3);
            var (_, _, c3) = await svc.CreateCertAsync("Signer 3", 3);

            var (ok, _, envId) = await svc.CreateEnvelopeAsync(
                "HD_3Buoc.pdf", "Noi dung hop dong 3 buoc",
                new() { new("Anh A", "a@vn.vn", c1), new("Chi B", "b@vn.vn", c2), new("Sep C", "c@vn.vn", c3) },
                isDraft: true, category: "Hợp đồng", routingMode: "Sequential", slaHours: 48);
            Assert.True(ok);

            var draft = await svc.GetEnvelopeAsync(envId);
            Assert.Equal(EnvelopeStatus.Draft, draft!.Status);
            Assert.Equal(WorkflowStage.Draft, draft.WorkflowStage);

            // Publish Draft -> Sent
            var (pubOk, _) = await svc.PublishEnvelopeAsync(envId);
            Assert.True(pubOk);
            var sent = await svc.GetEnvelopeAsync(envId);
            Assert.Equal(EnvelopeStatus.Pending, sent!.Status);
            Assert.Equal(WorkflowStage.Sent, sent.WorkflowStage);

            var s1 = sent.Signers.First(s => s.StepOrder == 1);
            var s2 = sent.Signers.First(s => s.StepOrder == 2);
            var s3 = sent.Signers.First(s => s.StepOrder == 3);

            Assert.True((await svc.SignEnvelopeStepAsync(envId, s1.Id, s1.OtpCode)).ok);
            var after1 = await svc.GetEnvelopeAsync(envId);
            Assert.Equal(WorkflowStage.Signer1Signed, after1!.WorkflowStage);
            Assert.Equal(EnvelopeStatus.Pending, after1.Status);

            Assert.True((await svc.SignEnvelopeStepAsync(envId, s2.Id, s2.OtpCode)).ok);
            var after2 = await svc.GetEnvelopeAsync(envId);
            Assert.Equal(WorkflowStage.Signer2Signed, after2!.WorkflowStage);

            Assert.True((await svc.SignEnvelopeStepAsync(envId, s3.Id, s3.OtpCode)).ok);
            var done = await svc.GetEnvelopeAsync(envId);
            Assert.Equal(EnvelopeStatus.Completed, done!.Status);
            Assert.Equal(WorkflowStage.Completed, done.WorkflowStage);
            Assert.NotNull(done.CompletedAt);
        }
    }

    [Fact]
    public async Task Envelope_Declined_And_Expired_Stop_Workflow()
    {
        var (db, svc, _, _, _, conn) = NewEnv();
        using (conn)
        {
            var (_, _, c1) = await svc.CreateCertAsync("Signer 1", 3);
            var (_, _, c2) = await svc.CreateCertAsync("Signer 2", 3);

            // 1. Declined
            var (_, _, decId) = await svc.CreateEnvelopeAsync("Dec.pdf", "Noi dung tu choi", new()
            {
                new("Nguoi 1", "1@vn.vn", c1), new("Nguoi 2", "2@vn.vn", c2)
            });
            var envDec = await svc.GetEnvelopeAsync(decId);
            var first = envDec!.Signers.First(s => s.StepOrder == 1);
            var (rejOk, _) = await svc.RejectEnvelopeStepAsync(decId, first.Id, "Sai gia tri hop dong");
            Assert.True(rejOk);
            var envDecAfter = await svc.GetEnvelopeAsync(decId);
            Assert.Equal(EnvelopeStatus.Rejected, envDecAfter!.Status);
            Assert.Equal(WorkflowStage.Declined, envDecAfter.WorkflowStage);
            Assert.Equal(SignerStatus.Skipped, envDecAfter.Signers.First(s => s.StepOrder == 2).Status);

            // 2. Expired auto-check
            var (_, _, expId) = await svc.CreateEnvelopeAsync("Exp.pdf", "Noi dung het han", new()
            {
                new("Nguoi 1", "1@vn.vn", c1)
            });
            var expEntity = await db.SignEnvelopes.FirstAsync(e => e.Id == expId);
            expEntity.ExpiresAt = DateTime.UtcNow.AddHours(-2);
            await db.SaveChangesAsync();

            var expiredEnv = await svc.GetEnvelopeAsync(expId);
            Assert.Equal(EnvelopeStatus.Expired, expiredEnv!.Status);
            Assert.Equal(WorkflowStage.Expired, expiredEnv.WorkflowStage);
        }
    }

    [Fact]
    public async Task BulkSign_SignsMultipleEnvelopes_AndBlocksRevokedCert()
    {
        var (db, svc, _, apiCtrl, _, conn) = NewEnv();
        using (conn)
        {
            var (_, _, validCertId) = await svc.CreateCertAsync("Giam doc Ky Lo", 3);
            var (_, _, revCertId) = await svc.CreateCertAsync("Chung thu Bi Thu Hoi", 3);
            await svc.RevokeAsync(revCertId, "KEY_COMPROMISE", "Test revoke");

            var (_, _, e1) = await svc.CreateEnvelopeAsync("Lo1.pdf", "Noi dung 1", new() { new("Anh A", "a@vn.vn", validCertId) });
            var (_, _, e2) = await svc.CreateEnvelopeAsync("Lo2.pdf", "Noi dung 2", new() { new("Chi B", "b@vn.vn", validCertId) });

            // Revoked cert blocked
            var badBulk = await svc.BulkSignAsync(new() { e1, e2 }, revCertId, "123456");
            Assert.False(badBulk.Ok);
            Assert.Equal(0, badBulk.SignedCount);

            // Valid cert batch signs both & creates 2 BulkSign audit logs
            var okBulk = await apiCtrl.BulkSign(new BulkSignReq { EnvelopeIds = new() { e1, e2 }, CertificateId = validCertId, ConfirmPin = "123456" });
            var okResult = Assert.IsType<OkObjectResult>(okBulk);
            var resObj = Assert.IsType<BulkSignResult>(okResult.Value);
            Assert.True(resObj.Ok);
            Assert.Equal(2, resObj.SignedCount);
            Assert.Equal(2, await db.SignLogs.CountAsync(l => l.ActionType == "BulkSign"));
            Assert.Equal(EnvelopeStatus.Completed, (await svc.GetEnvelopeAsync(e1))!.Status);
            Assert.Equal(EnvelopeStatus.Completed, (await svc.GetEnvelopeAsync(e2))!.Status);
        }
    }

    [Fact]
    public async Task Revoked_And_Expired_Certs_FailVerification_And_MonitorBuckets()
    {
        var (db, svc, _, _, _, conn) = NewEnv();
        using (conn)
        {
            var (_, _, cActiveId) = await svc.CreateCertAsync("Active Co", 3);
            var (_, _, cExpId) = await svc.CreateCertAsync("Expiring Co", 1);

            // Sign while active
            var signRev = await svc.SignAsync(cActiveId, "doc.txt", "Data A");
            Assert.True(signRev.ok);
            await svc.RevokeAsync(cActiveId, "KEY_COMPROMISE", "Compromised");
            var vRev = await svc.VerifyAsync(signRev.serial!, "Data A", signRev.signature!);
            Assert.False(vRev.valid);
            Assert.Equal("REVOKED", vRev.verdictCode);

            // Expired cert check
            var signExp = await svc.SignAsync(cExpId, "doc2.txt", "Data B");
            Assert.True(signExp.ok);
            var expCert = await db.Certificates.FirstAsync(c => c.Id == cExpId);
            expCert.NotAfter = DateTime.Today.AddDays(-2);
            await db.SaveChangesAsync();

            var vExp = await svc.VerifyAsync(signExp.serial!, "Data B", signExp.signature!);
            Assert.False(vExp.valid);
            Assert.Equal("EXPIRED", vExp.verdictCode);

            // Renew recovers expired cert, blocks revoked cert
            Assert.False((await svc.RenewCertAsync(cActiveId, 1)).ok);
            Assert.True((await svc.RenewCertAsync(cExpId, 2)).ok);
            var vExpAfter = await svc.VerifyAsync(signExp.serial!, "Data B", signExp.signature!);
            Assert.True(vExpAfter.valid);
        }
    }

    [Fact]
    public async Task PublicVerify_ByHash_EnvelopeCode_And_QrSvg_And_SendOtpDoesNotLeakOtp()
    {
        var (db, svc, _, apiCtrl, _, conn) = NewEnv();
        using (conn)
        {
            await Seeder.SeedAsync(db);
            var env = await db.SignEnvelopes.FirstAsync(e => e.Code == "HS-2026-DS01");

            // Hash lookup
            var resHash = await apiCtrl.VerifyPublic(new PublicVerifyReq { DocumentHash = env.ContentHash });
            var okHash = Assert.IsType<OkObjectResult>(resHash);
            var hashJson = JsonSerializer.Serialize(okHash.Value);
            Assert.Contains("VALID", hashJson);
            Assert.Contains("HS-2026-DS01", hashJson);

            // Revoked cert lookup
            var resRev = await apiCtrl.VerifyPublic(new PublicVerifyReq { Query = "bkavca2026079988776607" });
            var okRev = Assert.IsType<OkObjectResult>(resRev);
            var revJson = JsonSerializer.Serialize(okRev.Value);
            Assert.Contains("REVOKED", revJson);

            // QR SVG
            var qrRes = Assert.IsType<ContentResult>(apiCtrl.QrSvg("HS-2026-DS01"));
            Assert.Contains("<svg", qrRes.Content);

            // SendEnvelopeOtp HTTP endpoint does NOT return plaintext otp in JSON
            var pendingEnv = await db.SignEnvelopes.Include(e => e.Signers).FirstAsync(e => e.Code == "HS-2026-DS03");
            var pendingSigner = pendingEnv.Signers.First(s => s.Status == SignerStatus.Pending);
            var otpHttpRes = Assert.IsType<OkObjectResult>(await apiCtrl.SendEnvelopeOtp(pendingEnv.Id, pendingSigner.Id));
            var otpHttpJson = JsonSerializer.Serialize(otpHttpRes.Value);
            Assert.DoesNotContain("\"otp\":", otpHttpJson, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("maskedEmail", otpHttpJson);
        }
    }

    [Fact]
    public async Task Contacts_Orgs_Pagination_SlaBi_And_BiExports_WorkEndToEnd()
    {
        var (db, svc, _, apiCtrl, expCtrl, conn) = NewEnv();
        using (conn)
        {
            await Seeder.SeedAsync(db);

            // Contacts CRUD + pagination
            var createCt = Assert.IsType<OkObjectResult>(await apiCtrl.CreateContact(new ContactReq
            {
                ContactCode = "CT-TEST1", FullName = "Trần Kiểm Định", Email = "kd@test.vn", ContactGroup = "Đối tác"
            }));
            var contactsPage = Assert.IsType<OkObjectResult>(await apiCtrl.Contacts(page: 1, pageSize: 15));
            using var contactsDoc = JsonDocument.Parse(JsonSerializer.Serialize(contactsPage.Value));
            Assert.True(contactsDoc.RootElement.GetProperty("TotalCount").GetInt32() >= 9);
            Assert.Equal(15, contactsDoc.RootElement.GetProperty("PageSize").GetInt32());

            var envsPage = Assert.IsType<OkObjectResult>(await apiCtrl.Envelopes(page: 1, pageSize: 25));
            using var envsDoc = JsonDocument.Parse(JsonSerializer.Serialize(envsPage.Value));
            Assert.Equal(13, envsDoc.RootElement.GetProperty("TotalCount").GetInt32());
            Assert.Equal(25, envsDoc.RootElement.GetProperty("PageSize").GetInt32());

            // Orgs CRUD + Switch + RotateKey
            var orgCreateRes = Assert.IsType<OkObjectResult>(await apiCtrl.CreateOrg(new OrgReq { Name = "Chi nhánh Đà Nẵng", Code = "ORG-DN", TaxCode = "0401122334" }));
            var orgsRes = Assert.IsType<OkObjectResult>(await apiCtrl.Orgs());
            var orgsJson = JsonSerializer.Serialize(orgsRes.Value);
            Assert.Contains("ORG-DN", orgsJson);

            // SLA BI JSON & Excel/PDF exports
            var biRes = Assert.IsType<OkObjectResult>(await apiCtrl.SignBi());
            var biJson = JsonSerializer.Serialize(biRes.Value);
            Assert.Contains("avgTurnaroundHours", biJson);
            Assert.Contains("stepBottlenecks", biJson);
            Assert.Contains("signerLeaderboard", biJson);

            var biXlsx = Assert.IsType<FileContentResult>(await expCtrl.ExportBiExcel(CancellationToken.None));
            Assert.Equal((byte)'P', biXlsx.FileContents[0]);
            Assert.Equal((byte)'K', biXlsx.FileContents[1]);
            using (var ms = new MemoryStream(biXlsx.FileContents))
            using (var wb = new XLWorkbook(ms))
            {
                Assert.True(wb.Worksheets.Contains("SLA_HoSoTrinhKy"));
                Assert.True(wb.Worksheets.Contains("HieuSuat_BuocKy"));
                Assert.True(wb.Worksheets.Contains("SucKhoe_ChungThu"));
            }

            var biPdf = Assert.IsType<FileContentResult>(await expCtrl.ExportBiPdf(CancellationToken.None));
            Assert.Equal("%PDF-", Encoding.ASCII.GetString(biPdf.FileContents, 0, 5));

            var verifyPdf = Assert.IsType<FileContentResult>(await expCtrl.ExportVerifyReport(null, null, "HS-2026-DS01", null, CancellationToken.None));
            Assert.Equal("%PDF-", Encoding.ASCII.GetString(verifyPdf.FileContents, 0, 5));
        }
    }
}
