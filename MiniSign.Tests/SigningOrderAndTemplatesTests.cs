using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using MiniSign.Data;
using MiniSign.Models;
using MiniSign.Services;
using Xunit;

namespace MiniSign.Tests;

public sealed class SigningOrderAndTemplatesTests : IClassFixture<MiniSignE2EFactory>
{
    private readonly MiniSignE2EFactory _factory;

    public SigningOrderAndTemplatesTests(MiniSignE2EFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SequentialTurnGate_BlocksOrder2UntilOrder1Signs_And_CcDoesNotBlockCompletion()
    {
        using var client = _factory.CreateRoleClient("Admin", "Lãnh đạo ký");

        var certs = await client.GetFromJsonAsync<List<JsonElement>>("/api/v1/certs");
        var usable = certs!.Where(c => c.GetProperty("usable").GetBoolean()).ToList();
        Assert.True(usable.Count >= 2);
        var c1 = usable[0].GetProperty("id").GetInt32();
        var c2 = usable[1].GetProperty("id").GetInt32();

        // Create Sequential envelope with Approver (order 1), Signer (order 2), CC (order 3)
        var createResp = await client.PostAsJsonAsync("/api/v1/envelopes", new
        {
            docName = "HD_TuanTu_3VaiTro.pdf",
            content = "Hợp đồng kiểm tra thứ tự ký tuần tự + CC.",
            isDraft = false,
            routingMode = "Sequential",
            slaHours = 48,
            signers = new[]
            {
                new { signerName = "Người duyệt 1", signerEmail = "duyet1@cty.vn", certificateId = c1, roleName = "Người duyệt", role = "Approver", routingOrder = 1 },
                new { signerName = "Người ký 2", signerEmail = "ky2@cty.vn", certificateId = c2, roleName = "Khách hàng", role = "Signer", routingOrder = 2 },
                new { signerName = "Pháp chế CC", signerEmail = "cc@cty.vn", certificateId = c1, roleName = "Lưu trữ", role = "CC", routingOrder = 3 }
            }
        });
        Assert.Equal(HttpStatusCode.OK, createResp.StatusCode);
        var envId = (await createResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        var routingGet = await client.GetFromJsonAsync<JsonElement>($"/api/v1/envelopes/{envId}/routing-order");
        Assert.Equal("Sequential", routingGet.GetProperty("routingMode").GetString());
        var recips = routingGet.GetProperty("recipients").EnumerateArray().ToList();
        Assert.Equal(3, recips.Count);

        var r1Id = recips[0].GetProperty("recipientId").GetInt32();
        var r2Id = recips[1].GetProperty("recipientId").GetInt32();
        var r3CcId = recips[2].GetProperty("recipientId").GetInt32();

        // Order 2 blocked before Order 1 signs (even with Cert/PIN)
        var earlyCertSign = await client.PostAsJsonAsync($"/api/v1/envelopes/{envId}/signers/{r2Id}/sign", new
        {
            authMode = "cert",
            certificateId = c2,
            confirmPin = "123456"
        });
        Assert.Equal(HttpStatusCode.BadRequest, earlyCertSign.StatusCode);
        var earlyErr = (await earlyCertSign.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()!;
        Assert.Contains("Chưa đến lượt", earlyErr);

        // CC recipient cannot sign
        var ccSign = await client.PostAsJsonAsync($"/api/v1/envelopes/{envId}/signers/{r3CcId}/sign", new
        {
            authMode = "cert",
            certificateId = c1,
            confirmPin = "123456"
        });
        Assert.Equal(HttpStatusCode.BadRequest, ccSign.StatusCode);

        // Order 1 signs -> unlocks Order 2
        var sign1 = await client.PostAsJsonAsync($"/api/v1/envelopes/{envId}/signers/{r1Id}/sign", new
        {
            authMode = "cert",
            certificateId = c1,
            confirmPin = "123456"
        });
        Assert.Equal(HttpStatusCode.OK, sign1.StatusCode);

        // Order 2 signs -> completes envelope immediately (CC doesn't block completion)
        var sign2 = await client.PostAsJsonAsync($"/api/v1/envelopes/{envId}/signers/{r2Id}/sign", new
        {
            authMode = "cert",
            certificateId = c2,
            confirmPin = "123456"
        });
        Assert.Equal(HttpStatusCode.OK, sign2.StatusCode);

        var envAfter = await client.GetFromJsonAsync<JsonElement>($"/api/v1/envelopes/{envId}");
        Assert.Equal(2, envAfter.GetProperty("status").GetInt32()); // Completed
    }

    [Fact]
    public async Task ParallelMode_AllowsOutOfOrderSigning_AfterRoutingOrderUpdate()
    {
        using var client = _factory.CreateRoleClient("Admin", "Lãnh đạo ký");

        var certs = await client.GetFromJsonAsync<List<JsonElement>>("/api/v1/certs");
        var usable = certs!.Where(c => c.GetProperty("usable").GetBoolean()).ToList();
        var c1 = usable[0].GetProperty("id").GetInt32();
        var c2 = usable[1].GetProperty("id").GetInt32();

        var createResp = await client.PostAsJsonAsync("/api/v1/envelopes", new
        {
            docName = "HD_ChuyenSongSong.pdf",
            content = "Chuyển từ Sequential sang Parallel và cho phép ký bất kỳ thứ tự.",
            isDraft = false,
            routingMode = "Sequential",
            signers = new[]
            {
                new { signerName = "Bên A", signerEmail = "a@cty.vn", certificateId = c1, role = "Signer", routingOrder = 1 },
                new { signerName = "Bên B", signerEmail = "b@cty.vn", certificateId = c2, role = "Signer", routingOrder = 2 }
            }
        });
        var envId = (await createResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        var envBefore = await client.GetFromJsonAsync<JsonElement>($"/api/v1/envelopes/{envId}");
        var signersBefore = envBefore.GetProperty("signers").EnumerateArray().ToList();
        var s1Id = signersBefore[0].GetProperty("id").GetInt32();
        var s2Id = signersBefore[1].GetProperty("id").GetInt32();

        // Update routing-order to Parallel
        var putRouting = await client.PutAsJsonAsync($"/api/v1/envelopes/{envId}/routing-order", new
        {
            routingMode = "Parallel",
            autoRemindHours = 12,
            recipients = new[]
            {
                new { recipientId = s1Id, role = "Approver", routingOrder = 1 },
                new { recipientId = s2Id, role = "Signer", routingOrder = 2 }
            }
        });
        Assert.Equal(HttpStatusCode.OK, putRouting.StatusCode);
        var routingRes = await putRouting.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Parallel", routingRes.GetProperty("routingMode").GetString());
        Assert.Equal(12, routingRes.GetProperty("autoRemindHours").GetInt32());

        // Signer 2 can now sign BEFORE Signer 1
        var sign2First = await client.PostAsJsonAsync($"/api/v1/envelopes/{envId}/signers/{s2Id}/sign", new
        {
            authMode = "cert",
            certificateId = c2,
            confirmPin = "123456"
        });
        Assert.Equal(HttpStatusCode.OK, sign2First.StatusCode);

        var midEnv = await client.GetFromJsonAsync<JsonElement>($"/api/v1/envelopes/{envId}");
        Assert.Equal(1, midEnv.GetProperty("status").GetInt32()); // Still Pending waiting for Signer 1

        // Signer 1 signs -> Completed
        var sign1Second = await client.PostAsJsonAsync($"/api/v1/envelopes/{envId}/signers/{s1Id}/sign", new
        {
            authMode = "cert",
            certificateId = c1,
            confirmPin = "123456"
        });
        Assert.Equal(HttpStatusCode.OK, sign1Second.StatusCode);

        var doneEnv = await client.GetFromJsonAsync<JsonElement>($"/api/v1/envelopes/{envId}");
        Assert.Equal(2, doneEnv.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task EnvelopeFields_PersistsAllFieldTypesAndCoordinates_ForIntegerEnvelopeId()
    {
        using var client = _factory.CreateRoleClient("Admin", "Lãnh đạo ký");

        var certs = await client.GetFromJsonAsync<List<JsonElement>>("/api/v1/certs");
        var c1 = certs!.First(c => c.GetProperty("usable").GetBoolean()).GetProperty("id").GetInt32();

        var createResp = await client.PostAsJsonAsync("/api/v1/envelopes", new
        {
            docName = "HD_ToaDoPdf.pdf",
            content = "Kiểm tra lưu tọa độ ô ký trên PDF.",
            isDraft = true,
            signers = new[] { new { signerName = "Giám đốc", signerEmail = "gd@cty.vn", certificateId = c1 } }
        });
        var envId = (await createResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var env = await client.GetFromJsonAsync<JsonElement>($"/api/v1/envelopes/{envId}");
        var recId = env.GetProperty("signers")[0].GetProperty("id").GetInt32().ToString();

        var putFieldsResp = await client.PutAsJsonAsync($"/api/v1/envelopes/{envId}/fields", new
        {
            fields = new object[]
            {
                new { pageNumber = 1, x = 64.5, y = 580.0, width = 180.0, height = 70.0, fieldType = "Signature", recipientId = recId, label = "Chữ ký Giám đốc", required = true },
                new { pageNumber = 1, x = 460.0, y = 760.0, width = 88.0, height = 44.0, fieldType = "Initial", recipientId = recId, label = "Ký nháy", required = true },
                new { pageNumber = 2, x = 120.0, y = 640.0, width = 132.0, height = 36.0, fieldType = "Date", recipientId = recId, label = "Ngày ký", required = true },
                new { pageNumber = 2, x = 280.0, y = 600.0, width = 114.0, height = 90.0, fieldType = "TaxStamp", recipientId = recId, label = "Con dấu Thuế", required = true },
                new { pageNumber = 2, x = 64.0, y = 420.0, width = 168.0, height = 34.0, fieldType = "Text", recipientId = recId, label = "Ghi chú", required = false, textValue = "Đã đối chiếu" }
            }
        });
        Assert.Equal(HttpStatusCode.OK, putFieldsResp.StatusCode);
        var putJson = await putFieldsResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(putJson.GetProperty("ok").GetBoolean());
        Assert.Equal(5, putJson.GetProperty("count").GetInt32());

        var getFieldsResp = await client.GetFromJsonAsync<JsonElement>($"/api/v1/envelopes/{envId}/fields");
        var saved = getFieldsResp.GetProperty("fields").EnumerateArray().ToList();
        Assert.Equal(5, saved.Count);
        Assert.Contains(saved, f => f.GetProperty("fieldType").GetString() == "TaxStamp" && f.GetProperty("pageNumber").GetInt32() == 2 && Math.Abs(f.GetProperty("x").GetDouble() - 280.0) < 0.1);
        Assert.Contains(saved, f => f.GetProperty("fieldType").GetString() == "Signature" && Math.Abs(f.GetProperty("x").GetDouble() - 64.5) < 0.1 && f.GetProperty("recipientId").GetString() == recId);
    }

    [Fact]
    public async Task TemplateBulkSend_CsvCreatesTrackedEnvelopesInTransaction()
    {
        using var client = _factory.CreateRoleClient("Admin", "Lãnh đạo ký");

        var templates = await client.GetFromJsonAsync<List<JsonElement>>("/api/v1/templates");
        Assert.NotNull(templates);
        Assert.True(templates.Count >= 3);
        var tplId = templates[0].GetProperty("id").GetInt32();

        var csv = """
            HoTen,Email,MaNV,ChucDanh,PhongBan,MucLuong,Role
            Phạm Hoàng Nam,nam.ph@cty.vn,NV-901,Trưởng phòng,Kinh doanh,45000000,Signer
            Đặng Thu Trang,trang.dt@cty.vn,NV-902,Kế toán viên,Tài chính,22000000,Signer
            Ngô Gia Huy,huy.ng@cty.vn,NV-903,Kỹ sư Hệ thống,IT,35000000,Signer
            """;

        var bulkResp = await client.PostAsJsonAsync($"/api/v1/templates/{tplId}/bulk-send", new
        {
            csvText = csv,
            routingMode = "Sequential",
            publishImmediately = true
        });
        Assert.Equal(HttpStatusCode.OK, bulkResp.StatusCode);
        var bulkJson = await bulkResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(bulkJson.GetProperty("ok").GetBoolean());
        Assert.Equal(3, bulkJson.GetProperty("totalCount").GetInt32());
        Assert.Equal(3, bulkJson.GetProperty("successCount").GetInt32());
        Assert.Equal(0, bulkJson.GetProperty("failedCount").GetInt32());

        var createdEnvs = bulkJson.GetProperty("envelopes").EnumerateArray().ToList();
        Assert.Equal(3, createdEnvs.Count);
        Assert.Contains(createdEnvs, e => e.GetProperty("docName").GetString()!.Contains("NV-901"));

        // Verify tracked batch & copied fields on created envelope
        var firstEnvId = createdEnvs[0].GetProperty("envelopeId").GetInt32();
        var fieldsOnBulkEnv = await client.GetFromJsonAsync<JsonElement>($"/api/v1/envelopes/{firstEnvId}/fields");
        Assert.True(fieldsOnBulkEnv.GetProperty("fields").GetArrayLength() >= 2);

        var batches = await client.GetFromJsonAsync<List<JsonElement>>("/api/v1/templates/bulk-batches");
        Assert.NotNull(batches);
        Assert.Contains(batches, b => b.GetProperty("batchCode").GetString() == bulkJson.GetProperty("batchCode").GetString());
    }

    [Fact]
    public async Task RemindPending_UpdatesLastRemindedAtUtcAndReminderCount_And_WorkerSweepsOverdue()
    {
        using var client = _factory.CreateRoleClient("Admin", "Lãnh đạo ký");

        var certs = await client.GetFromJsonAsync<List<JsonElement>>("/api/v1/certs");
        var usable = certs!.Where(c => c.GetProperty("usable").GetBoolean()).ToList();
        var c1 = usable[0].GetProperty("id").GetInt32();
        var c2 = usable[1].GetProperty("id").GetInt32();

        var createResp = await client.PostAsJsonAsync("/api/v1/envelopes", new
        {
            docName = "HD_NhacKy.pdf",
            content = "Hồ sơ kiểm tra nhắc người ký chưa hoàn tất.",
            isDraft = false,
            routingMode = "Sequential",
            signers = new[]
            {
                new { signerName = "Lượt 1 Chờ Ký", signerEmail = "luot1@cty.vn", certificateId = c1, role = "Approver", routingOrder = 1 },
                new { signerName = "Lượt 2 Chưa Tới Lượt", signerEmail = "luot2@cty.vn", certificateId = c2, role = "Signer", routingOrder = 2 }
            }
        });
        var envId = (await createResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        var remindResp = await client.PostAsJsonAsync($"/api/v1/envelopes/{envId}/remind-pending", new
        {
            channel = "Email",
            note = "Nhắc ký khẩn trong ngày"
        });
        Assert.Equal(HttpStatusCode.OK, remindResp.StatusCode);
        var remindJson = await remindResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, remindJson.GetProperty("remindedCount").GetInt32());

        var routingAfter = await client.GetFromJsonAsync<JsonElement>($"/api/v1/envelopes/{envId}/routing-order");
        var recips = routingAfter.GetProperty("recipients").EnumerateArray().ToList();
        Assert.Equal(1, recips[0].GetProperty("reminderCount").GetInt32());
        Assert.True(recips[0].GetProperty("lastRemindedAtUtc").ValueKind != JsonValueKind.Null);
        Assert.Equal(0, recips[1].GetProperty("reminderCount").GetInt32()); // Waiting signer was not reminded

        var reminderLogs = await client.GetFromJsonAsync<List<JsonElement>>($"/api/v1/envelopes/{envId}/reminders");
        Assert.NotNull(reminderLogs);
        Assert.Single(reminderLogs);

        // Simulate overdue AutoRemindHours so SignerReminderWorker picks it up
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var s1 = await db.EnvelopeSigners.IgnoreQueryFilters().FirstAsync(s => s.EnvelopeId == envId && s.RoutingOrder == 1);
            s1.LastRemindedAtUtc = DateTime.UtcNow.AddHours(-30);
            s1.LastRemindedAt = s1.LastRemindedAtUtc;
            await db.SaveChangesAsync();
        }

        var worker = new SignerReminderWorker(
            _factory.Services.GetRequiredService<IServiceScopeFactory>(),
            _factory.Services.GetRequiredService<IHostEnvironment>(),
            NullLogger<SignerReminderWorker>.Instance);
        var swept = await worker.RunSweepOnceAsync();
        Assert.True(swept >= 1);

        var routingAfterWorker = await client.GetFromJsonAsync<JsonElement>($"/api/v1/envelopes/{envId}/routing-order");
        Assert.Equal(2, routingAfterWorker.GetProperty("recipients")[0].GetProperty("reminderCount").GetInt32());
    }
}
