using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MiniSign.Endpoints;
using Xunit;

namespace MiniSign.Tests;

public sealed class VisualLtvSignTests
{
    private static async Task<(WebApplication app, HttpClient client, string dbPath)> StartAsync()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"minisign_vltv_{Guid.NewGuid():N}.db");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Services.AddScoped<MiniSign.Data.ITenantContext, MiniSign.Data.TenantContext>();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = $"Data Source={dbPath}"
        });

        var app = builder.Build();
        app.MapVisualLtvSignEndpoints();
        await app.StartAsync();

        var addr = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return (app, new HttpClient { BaseAddress = new Uri(addr) }, dbPath);
    }

    private static async Task CleanupAsync(WebApplication app, HttpClient client, string dbPath)
    {
        client.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        if (File.Exists(dbPath)) File.Delete(dbPath);
    }

    [Fact]
    public async Task VisualLtv_SeedsEnvelopesAndFields_SavesDraggedCoordsWithAuditDiff_SealsAndBatchVerifiesLtv()
    {
        var (app, client, dbPath) = await StartAsync();
        try
        {
            // 1. List envelopes
            var listResp = await client.GetAsync("/api/v1/visual-ltv/envelopes");
            Assert.Equal(HttpStatusCode.OK, listResp.StatusCode);
            var listJson = await listResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("MiniSign", listJson.GetProperty("appCode").GetString());

            var items = listJson.GetProperty("items").EnumerateArray().ToList();
            Assert.True(items.Count >= 6, $"Expected >= 6 seeded envelopes, got {items.Count}");
            Assert.All(items, it =>
            {
                Assert.True(it.GetProperty("fieldCount").GetInt32() >= 3);
                Assert.Equal(64, it.GetProperty("documentSha256").GetString()!.Length);
                Assert.Contains("23/2025", it.GetProperty("complianceRef").GetString()!);
            });

            // Filter by profile XAdES-T
            var xadesResp = await client.GetAsync("/api/v1/visual-ltv/envelopes?profile=XAdES-T");
            Assert.Equal(HttpStatusCode.OK, xadesResp.StatusCode);
            var xadesItems = (await xadesResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray().ToList();
            Assert.True(xadesItems.Count >= 1);
            Assert.All(xadesItems, x => Assert.Equal("XAdES-T", x.GetProperty("profileStandard").GetString()));

            // 2. Get fields for pending envelope ltv-env-004
            var fieldsResp = await client.GetAsync("/api/v1/visual-ltv/envelopes/ltv-env-004/fields");
            Assert.Equal(HttpStatusCode.OK, fieldsResp.StatusCode);
            var fieldsJson = await fieldsResp.Content.ReadFromJsonAsync<JsonElement>();
            var originalFields = fieldsJson.GetProperty("fields").EnumerateArray().ToList();
            Assert.True(originalFields.Count >= 3);
            var oldSha = fieldsJson.GetProperty("envelope").GetProperty("documentSha256").GetString()!;

            // 3. PUT updated dragged/resized coordinates + verify before/after audit diff
            var putPayload = new
            {
                actor = "Lê Hoàng Nam",
                note = "Kéo ô chữ ký Giám đốc sang tọa độ (82, 590)",
                fields = new object[]
                {
                    new { id = "fld-004-01", page = 1, x = 450.5, y = 740.0, width = 92.0, height = 44.0, signerRole = "PM Dự án", signerName = "Hoàng Văn Dũng", fieldType = "Initial", label = "Nháy trang 1", required = true },
                    new { id = "fld-004-02", page = 3, x = 82.0, y = 590.0, width = 196.0, height = 74.0, signerRole = "Giám đốc CNTT", signerName = "Nguyễn Hải Đăng", fieldType = "Signature", label = "Chữ ký Chủ đầu tư", required = true },
                    new { id = "fld-004-03", page = 3, x = 288.0, y = 584.0, width = 122.0, height = 98.0, signerRole = "Văn thư đóng dấu", signerName = "Cơ khí Hải Phòng", fieldType = "CompanyStamp", label = "Con dấu công ty", required = true },
                    new { id = "fld-004-04", page = 3, x = 420.0, y = 668.0, width = 132.0, height = 38.0, signerRole = "Đối tác Bên B", signerName = "Trịnh Quang Minh", fieldType = "SignDate", label = "Ngày ký nghiệm thu", required = true }
                }
            };

            var putResp = await client.PutAsJsonAsync("/api/v1/visual-ltv/envelopes/ltv-env-004/fields", putPayload);
            Assert.Equal(HttpStatusCode.OK, putResp.StatusCode);
            var putJson = await putResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(putJson.GetProperty("ok").GetBoolean());
            Assert.Equal(4, putJson.GetProperty("fields").GetArrayLength());

            var newSha = putJson.GetProperty("envelope").GetProperty("documentSha256").GetString()!;
            Assert.NotEqual(oldSha, newSha);
            Assert.True(putJson.GetProperty("diff").TryGetProperty("before", out _));
            Assert.True(putJson.GetProperty("diff").TryGetProperty("after", out _));
            Assert.Contains("82", putJson.GetProperty("diff").GetProperty("after").GetProperty("coordinatesSummary").GetString()!);

            // Verify persisted via GET
            var verifyGetResp = await client.GetAsync("/api/v1/visual-ltv/envelopes/ltv-env-004/fields");
            var verifyGetJson = await verifyGetResp.Content.ReadFromJsonAsync<JsonElement>();
            var savedSig = verifyGetJson.GetProperty("fields").EnumerateArray().First(f => f.GetProperty("id").GetString() == "fld-004-02");
            Assert.Equal(82.0, savedSig.GetProperty("x").GetDouble());
            Assert.Equal(590.0, savedSig.GetProperty("y").GetDouble());
            Assert.Equal(196.0, savedSig.GetProperty("width").GetDouble());
            Assert.True(verifyGetJson.GetProperty("auditHistory").GetArrayLength() >= 2);

            // 4. POST seal-ltv -> computes deterministic SHA-256 + RFC 3161 TSA + OCSP Good + CRL -> PAdES-LTV Verified
            var sealResp = await client.PostAsJsonAsync("/api/v1/visual-ltv/envelopes/ltv-env-004/seal-ltv", new
            {
                profileStandard = "PAdES-LTV",
                tsaAuthority = "VNPT-CA TSA (RFC 3161)",
                actor = "Nguyễn Hải Đăng"
            });
            Assert.Equal(HttpStatusCode.OK, sealResp.StatusCode);
            var sealJson = await sealResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("PAdES-LTV Verified", sealJson.GetProperty("verificationLabel").GetString());
            var sealedEnv = sealJson.GetProperty("envelope");
            Assert.Equal("ValidLongTerm", sealedEnv.GetProperty("ltvStatus").GetString());
            Assert.Equal("Good", sealedEnv.GetProperty("ocspStatus").GetString());
            Assert.Equal(newSha, sealedEnv.GetProperty("documentSha256").GetString());
            Assert.Equal(64, sealedEnv.GetProperty("tsaTokenHash").GetString()!.Length);
            Assert.Contains("PAdES-LTV Verified", sealedEnv.GetProperty("complianceRef").GetString()!);

            // 5. POST batch-verify-ltv on NeedsReverify + ValidLongTerm + PendingLtvSeal
            var batchResp = await client.PostAsJsonAsync("/api/v1/visual-ltv/envelopes/batch-verify-ltv", new
            {
                ids = new[] { "ltv-env-006", "ltv-env-008", "ltv-env-005" },
                actor = "Kiểm toán PKI"
            });
            Assert.Equal(HttpStatusCode.OK, batchResp.StatusCode);
            var batchJson = await batchResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(2, batchJson.GetProperty("verifiedCount").GetInt32());
            Assert.Equal(1, batchJson.GetProperty("pendingSealCount").GetInt32());
            var batchResults = batchJson.GetProperty("results").EnumerateArray().ToList();
            Assert.Equal(3, batchResults.Count);
            Assert.Equal("ValidLongTerm", batchResults.First(r => r.GetProperty("id").GetString() == "ltv-env-006").GetProperty("currentStatus").GetString());
            Assert.Equal("ValidLongTerm", batchResults.First(r => r.GetProperty("id").GetString() == "ltv-env-008").GetProperty("currentStatus").GetString());
            Assert.Equal("PendingLtvSeal", batchResults.First(r => r.GetProperty("id").GetString() == "ltv-env-005").GetProperty("currentStatus").GetString());

            // 6. Error handling checks
            var notFound = await client.GetAsync("/api/v1/visual-ltv/envelopes/non-existent/fields");
            Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);

            var badBatch = await client.PostAsJsonAsync("/api/v1/visual-ltv/envelopes/batch-verify-ltv", new { ids = Array.Empty<string>() });
            Assert.Equal(HttpStatusCode.BadRequest, badBatch.StatusCode);

            // 7. Normalized DocumentSignatureField (XRatio/YRatio/WidthRatio/HeightRatio) + sync-fields + apply-signed-fields PDF
            var syncResp = await client.PostAsJsonAsync("/api/v1/envelopes/sync-fields", new
            {
                documentId = "mc-ctr-901",
                envelopeCode = "HDLD-2026-901",
                documentTitle = "Hợp đồng Lao động Đồng bộ MiniContract",
                totalPages = 2,
                actor = "MiniContract Sync",
                fields = new object[]
                {
                    new { id = "dsf-1", recipientId = "PARTY_A", fieldType = "Signature", pageNo = 2, xRatio = 0.12, yRatio = 0.72, widthRatio = 0.30, heightRatio = 0.08, signerRole = "PARTY_A", signerName = "Trịnh Minh Quân", label = "Chữ ký Bên A", required = true },
                    new { id = "dsf-2", recipientId = "PARTY_A", fieldType = "Stamp", pageNo = 2, xRatio = 0.34, yRatio = 0.70, widthRatio = 0.18, heightRatio = 0.11, signerRole = "Văn thư đóng dấu", signerName = "VinaCore JSC", label = "Con dấu", required = true },
                    new { id = "dsf-3", recipientId = "PARTY_B", fieldType = "Date", pageNo = 2, xRatio = 0.60, yRatio = 0.82, widthRatio = 0.22, heightRatio = 0.045, signerRole = "PARTY_B", signerName = "Nguyễn Văn An", label = "Ngày ký", required = true },
                    new { id = "dsf-4", recipientId = "PARTY_B", fieldType = "Text", pageNo = 1, xRatio = 0.10, yRatio = 0.45, widthRatio = 0.35, heightRatio = 0.04, signerRole = "PARTY_B", signerName = "Nguyễn Văn An", label = "Số CCCD", textValue = "001093001122", required = false }
                }
            });
            Assert.Equal(HttpStatusCode.OK, syncResp.StatusCode);
            var syncJson = await syncResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(syncJson.GetProperty("ok").GetBoolean());
            Assert.Equal(4, syncJson.GetProperty("documentSignatureFields").GetArrayLength());

            var getSharedResp = await client.GetAsync("/api/v1/envelopes/mc-ctr-901/fields");
            Assert.Equal(HttpStatusCode.OK, getSharedResp.StatusCode);
            var getSharedJson = await getSharedResp.Content.ReadFromJsonAsync<JsonElement>();
            var firstField = getSharedJson.GetProperty("documentSignatureFields").EnumerateArray().First(x => x.GetProperty("id").GetString() == "dsf-1");
            Assert.Equal("Signature", firstField.GetProperty("fieldType").GetString());
            Assert.Equal(2, firstField.GetProperty("pageNo").GetInt32());
            Assert.True(firstField.GetProperty("xRatio").GetDouble() > 0.1);

            var applyResp = await client.PostAsJsonAsync("/api/v1/envelopes/mc-ctr-901/apply-signed-fields", new
            {
                recipientId = "PARTY_A",
                signerName = "Trịnh Minh Quân",
                certSerial = "54c0ffee1234abcd5678",
                note = "Ghép chữ ký số lên PDF"
            });
            Assert.Equal(HttpStatusCode.OK, applyResp.StatusCode);
            var applyJson = await applyResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(applyJson.GetProperty("ok").GetBoolean());
            Assert.Equal(4, applyJson.GetProperty("appliedFieldCount").GetInt32());
            Assert.True(applyJson.GetProperty("pdfSizeBytes").GetInt32() > 500);
            var pdfBytes = Convert.FromBase64String(applyJson.GetProperty("pdfBase64").GetString()!);
            Assert.Equal("%PDF-", System.Text.Encoding.ASCII.GetString(pdfBytes, 0, 5));

            var pdfStreamResp = await client.GetAsync("/api/v1/envelopes/mc-ctr-901/signed-fields.pdf");
            Assert.Equal(HttpStatusCode.OK, pdfStreamResp.StatusCode);
            Assert.Equal("application/pdf", pdfStreamResp.Content.Headers.ContentType?.MediaType);
            var streamBytes = await pdfStreamResp.Content.ReadAsByteArrayAsync();
            Assert.Equal("%PDF-", System.Text.Encoding.ASCII.GetString(streamBytes, 0, 5));
        }
        finally
        {
            await CleanupAsync(app, client, dbPath);
        }
    }
}
