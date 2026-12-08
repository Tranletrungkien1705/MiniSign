using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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

public class SignGateAndUsbTokenTests
{
    private static async Task<(AppDbContext db, SignGateController sgCtrl, UsbTokenController usbCtrl, ExportController expCtrl, SqliteConnection conn)> NewContextAsync()
    {
        var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        var opt = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(conn).Options;
        var tenant = new TenantContext { OrgId = TenantContext.DefaultOrgId };
        var db = new AppDbContext(opt, tenant);
        await Seeder.SeedAsync(db);

        var svc = new SignGateAndUsbTokenService(db);
        var expSvc = new SignExportService(db, tenant);

        var sgCtrl = new SignGateController(svc)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        var usbCtrl = new UsbTokenController(svc)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        var expCtrl = new ExportController(expSvc)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        return (db, sgCtrl, usbCtrl, expCtrl, conn);
    }

    [Fact]
    public async Task SignGate_Vault_Queue_RemoteHashSign_Tsa_CrlOcsp_And_Webhooks_Work()
    {
        var (db, sgCtrl, _, _, conn) = await NewContextAsync();
        using (conn)
        {
            var ov = Assert.IsType<OkObjectResult>(await sgCtrl.Overview(CancellationToken.None));
            var ovJson = JsonSerializer.Serialize(ov.Value);
            Assert.Contains("vaultCount", ovJson);

            var cert = await db.Certificates.FirstAsync(c => c.Serial == "vnptca202601aabbcc01");
            var vaultRes = Assert.IsType<OkObjectResult>(await sgCtrl.UpsertVault(
                new SignGateVaultUpsertDto("SGV-TEST-99", "0109998888", "Test SignGate Corp", cert.Id, cert.Serial, null, "HSM-SLOT-99", "RemoteHSM", null, "ACTIVE", "https://example.local/hook"),
                CancellationToken.None));
            Assert.Contains("SGV-TEST-99", JsonSerializer.Serialize(vaultRes.Value));

            var hashHex = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("<HDon>RemoteHashTest</HDon>"))).ToLowerInvariant();
            var hashSignRes = Assert.IsType<OkObjectResult>(await sgCtrl.RemoteHashSign(
                new SignGateRemoteHashSignDto(hashHex, "HashDoc.xml", "QINVOICE", cert.Id, true, "https://example.local/hook2"),
                CancellationToken.None));
            var hashSignJson = JsonSerializer.Serialize(hashSignRes.Value);
            Assert.Contains("signatureBase64", hashSignJson);
            Assert.Contains("TSA-", hashSignJson);

            var crlGood = Assert.IsType<OkObjectResult>(await sgCtrl.VerifyCrlOcsp(new SignGateCrlOcspRequestDto("vnptca202601aabbcc01", "OCSP"), CancellationToken.None));
            Assert.Contains("GOOD", JsonSerializer.Serialize(crlGood.Value));

            var crlRev = Assert.IsType<OkObjectResult>(await sgCtrl.VerifyCrlOcsp(new SignGateCrlOcspRequestDto("bkavca2026079988776607", "CRL"), CancellationToken.None));
            Assert.Contains("REVOKED", JsonSerializer.Serialize(crlRev.Value));

            var reqsRes = Assert.IsType<OkObjectResult>(await sgCtrl.ListRequests(null, null, null, 1, 25, CancellationToken.None));
            Assert.Contains("SG-HASH-", JsonSerializer.Serialize(reqsRes.Value));
        }
    }

    [Fact]
    public async Task UsbTokenBridge_PrepareHash_ClientSign_And_ServerFallback_Work()
    {
        var (db, _, usbCtrl, _, conn) = await NewContextAsync();
        using (conn)
        {
            var appRes = Assert.IsType<OkObjectResult>(await usbCtrl.CheckApp(new UsbBridgeAppDto("DEMO", "1001", "0108998877", "QCONTRACT", null, null), CancellationToken.None));
            Assert.Contains("19898", JsonSerializer.Serialize(appRes.Value));

            var certRes = Assert.IsType<OkObjectResult>(await usbCtrl.ReadCert(new UsbBridgeAppDto("DEMO", "1001", "0108998877", "QCONTRACT", "vnptca202601aabbcc01", null), CancellationToken.None));
            Assert.Contains("vnptca202601aabbcc01", JsonSerializer.Serialize(certRes.Value));

            var content = "<HopDong>Noi dung ky USB Token PKCS11</HopDong>";
            var prepRes = Assert.IsType<OkObjectResult>(await usbCtrl.PrepareHash(
                new UsbPrepareHashDto(null, "vnptca202601aabbcc01", "HD_USB.xml", content, "XML", "WS", null),
                CancellationToken.None));
            using var prepDoc = JsonDocument.Parse(JsonSerializer.Serialize(prepRes.Value));
            var sessionEl = prepDoc.RootElement.GetProperty("session");
            var sessionCode = sessionEl.GetProperty("SessionCode").GetString()!;
            var hashHex = sessionEl.GetProperty("HashHex").GetString()!;
            Assert.Equal(64, hashHex.Length);

            // 1. Invalid client signature -> BadRequest
            var badFin = await usbCtrl.FinalizeSignature(new UsbFinalizeSignatureDto(sessionCode, Convert.ToBase64String(new byte[] { 1, 2, 3 }), false), CancellationToken.None);
            Assert.IsType<BadRequestObjectResult>(badFin);

            // 2. Real client RSA SignHash -> FINALIZED
            var cert = await db.Certificates.FirstAsync(c => c.Serial == "vnptca202601aabbcc01");
            using var rsa = RSA.Create();
            rsa.ImportFromPem(cert.PrivateKeyPem);
            var validClientSig = Convert.ToBase64String(rsa.SignHash(Convert.FromHexString(hashHex), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

            var okFin = Assert.IsType<OkObjectResult>(await usbCtrl.FinalizeSignature(new UsbFinalizeSignatureDto(sessionCode, validClientSig, false), CancellationToken.None));
            var okFinJson = JsonSerializer.Serialize(okFin.Value, new JsonSerializerOptions
            {
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            Assert.Contains("FINALIZED", okFinJson);
            Assert.Contains("<Signature", okFinJson);

            // 3. Server Fallback route (/Signature/SignData legacy)
            var legacyRes = Assert.IsType<OkObjectResult>(await usbCtrl.LegacyBridgeSignData(
                new LegacyESignSignDataDto("0", Convert.ToBase64String(Encoding.UTF8.GetBytes("<HDon>LegacyBridge</HDon>")), "vnptca202601aabbcc01", cert.Id, "legacy.xml", "QCONTRACT", "DEMO"),
                CancellationToken.None));
            Assert.Contains("SERVER_FALLBACK", JsonSerializer.Serialize(legacyRes.Value));
        }
    }

    [Fact]
    public async Task Export_SignGate_And_UsbToken_Excel_And_Pdf_Are_Valid_Binary()
    {
        var (_, _, _, expCtrl, conn) = await NewContextAsync();
        using (conn)
        {
            var sgXlsx = Assert.IsType<FileContentResult>(await expCtrl.ExportSignGateExcel(CancellationToken.None));
            Assert.Equal((byte)'P', sgXlsx.FileContents[0]);
            Assert.Equal((byte)'K', sgXlsx.FileContents[1]);
            using (var ms = new MemoryStream(sgXlsx.FileContents))
            using (var wb = new XLWorkbook(ms))
            {
                Assert.True(wb.Worksheets.Contains("SignGate_Vault"));
                Assert.True(wb.Worksheets.Contains("SignGate_Queue"));
            }

            var sgPdf = Assert.IsType<FileContentResult>(await expCtrl.ExportSignGatePdf(CancellationToken.None));
            Assert.Equal("%PDF-", Encoding.ASCII.GetString(sgPdf.FileContents, 0, 5));

            var usbXlsx = Assert.IsType<FileContentResult>(await expCtrl.ExportUsbTokenExcel(CancellationToken.None));
            Assert.Equal((byte)'P', usbXlsx.FileContents[0]);

            var usbPdf = Assert.IsType<FileContentResult>(await expCtrl.ExportUsbTokenPdf(CancellationToken.None));
            Assert.Equal("%PDF-", Encoding.ASCII.GetString(usbPdf.FileContents, 0, 5));
        }
    }
}
