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

public sealed class WebhookDlqTests
{
    private static async Task<(WebApplication app, HttpClient client, string dbPath)> StartAsync()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"minisign_wh_{Guid.NewGuid():N}.db");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Services.AddScoped<MiniSign.Data.ITenantContext, MiniSign.Data.TenantContext>();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = $"Data Source={dbPath}"
        });

        var app = builder.Build();
        app.MapWebhookDlqEndpoints();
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
    public async Task WebhookDlq_SeedsDomainEvents_VerifiesHmac_AndReplaysSingleAndBatch()
    {
        var (app, client, dbPath) = await StartAsync();
        try
        {
            var listResp = await client.GetAsync("/api/v1/webhook-dlq");
            Assert.Equal(HttpStatusCode.OK, listResp.StatusCode);
            var listJson = await listResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(listJson.GetProperty("items").GetArrayLength() >= 10);
            Assert.Equal("MiniSign", listJson.GetProperty("appCode").GetString());

            var eventTypes = listJson.GetProperty("eventTypes").EnumerateArray().Select(x => x.GetString()).ToHashSet();
            Assert.Contains("envelope.signed", eventTypes);
            Assert.Contains("envelope.completed", eventTypes);
            Assert.Contains("signer.otp.verified", eventTypes);
            Assert.Contains("cert.expiring_30d", eventTypes);
            Assert.Contains("timestamp.tsa.anchored", eventTypes);

            var secret = listJson.GetProperty("defaultSecret").GetString()!;

            var dlqResp = await client.GetAsync("/api/v1/webhook-dlq?status=DLQ_Failed");
            Assert.Equal(HttpStatusCode.OK, dlqResp.StatusCode);
            var dlqItems = (await dlqResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray().ToList();
            Assert.True(dlqItems.Count >= 3);

            var first = dlqItems[0];
            var firstId = first.GetProperty("id").GetString()!;
            var payload = first.GetProperty("requestPayloadJson").GetString()!;
            var sig = first.GetProperty("signatureHeader").GetString()!;

            var okVerify = await client.PostAsJsonAsync("/api/v1/webhook-dlq/verify-hmac", new { payload, secret, signature = sig });
            Assert.True((await okVerify.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("valid").GetBoolean());

            var badVerify = await client.PostAsJsonAsync("/api/v1/webhook-dlq/verify-hmac", new { payload = payload + "x", secret, signature = sig });
            Assert.False((await badVerify.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("valid").GetBoolean());

            var oldRetry = first.GetProperty("retryCount").GetInt32();
            var replayResp = await client.PostAsJsonAsync($"/api/v1/webhook-dlq/{firstId}/replay", new { note = "Replay MiniSign DLQ" });
            Assert.Equal(HttpStatusCode.OK, replayResp.StatusCode);
            var replayBody = await replayResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Delivered", replayBody.GetProperty("item").GetProperty("status").GetString());
            Assert.Equal(200, replayBody.GetProperty("item").GetProperty("httpStatusCode").GetInt32());
            Assert.Equal(oldRetry + 1, replayBody.GetProperty("item").GetProperty("retryCount").GetInt32());

            var batchIds = dlqItems.Skip(1).Take(2).Select(x => x.GetProperty("id").GetString()!).ToList();
            var batchResp = await client.PostAsJsonAsync("/api/v1/webhook-dlq/batch-replay", new { ids = batchIds });
            Assert.Equal(HttpStatusCode.OK, batchResp.StatusCode);
            var batchBody = await batchResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(batchIds.Count, batchBody.GetProperty("replayedCount").GetInt32());
        }
        finally
        {
            await CleanupAsync(app, client, dbPath);
        }
    }

    [Fact]
    public async Task WebhooksInspector_DeliveriesPagingAndFilters_Detail_Replay_BatchReplay_EndpointsAndTestPing()
    {
        var (app, client, dbPath) = await StartAsync();
        try
        {
            // 1. Paged & filtered deliveries: state=dlq
            var dlqPagedResp = await client.GetAsync("/api/v1/webhooks/deliveries?state=dlq&page=1&pageSize=2");
            Assert.Equal(HttpStatusCode.OK, dlqPagedResp.StatusCode);
            var dlqPaged = await dlqPagedResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(1, dlqPaged.GetProperty("page").GetInt32());
            Assert.Equal(2, dlqPaged.GetProperty("pageSize").GetInt32());
            Assert.True(dlqPaged.GetProperty("totalCount").GetInt32() >= 4);
            Assert.Equal(2, dlqPaged.GetProperty("items").GetArrayLength());
            foreach (var item in dlqPaged.GetProperty("items").EnumerateArray())
            {
                Assert.Equal("DLQ_Failed", item.GetProperty("status").GetString());
                Assert.Equal("dlq", item.GetProperty("state").GetString());
            }

            // 2. Filter by state=pending + eventType
            var pendingResp = await client.GetAsync("/api/v1/webhooks/deliveries?state=pending&eventType=cert.expiring_30d&page=1&pageSize=10");
            Assert.Equal(HttpStatusCode.OK, pendingResp.StatusCode);
            var pendingJson = await pendingResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(pendingJson.GetProperty("items").GetArrayLength() >= 1);
            foreach (var item in pendingJson.GetProperty("items").EnumerateArray())
            {
                Assert.Equal("Retrying", item.GetProperty("status").GetString());
                Assert.Equal("cert.expiring_30d", item.GetProperty("eventType").GetString());
            }

            // 3. Filter by state=delivered
            var deliveredResp = await client.GetAsync("/api/v1/webhooks/deliveries?state=delivered&page=1&pageSize=10");
            Assert.Equal(HttpStatusCode.OK, deliveredResp.StatusCode);
            var deliveredJson = await deliveredResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(deliveredJson.GetProperty("items").GetArrayLength() >= 4);

            // 4. GET /api/v1/webhooks/deliveries/{id}
            var dlqAllResp = await client.GetAsync("/api/v1/webhooks/deliveries?state=dlq&page=1&pageSize=50");
            var dlqAllItems = (await dlqAllResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray().ToList();
            Assert.True(dlqAllItems.Count >= 4);

            var targetId = dlqAllItems[0].GetProperty("id").GetString()!;
            var oldRetry = dlqAllItems[0].GetProperty("retryCount").GetInt32();

            var detailResp = await client.GetAsync($"/api/v1/webhooks/deliveries/{targetId}");
            Assert.Equal(HttpStatusCode.OK, detailResp.StatusCode);
            var detail = await detailResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(targetId, detail.GetProperty("id").GetString());
            Assert.True(detail.GetProperty("hmacValid").GetBoolean());
            Assert.True(detail.GetProperty("attempts").GetArrayLength() >= 1);
            Assert.NotEqual(JsonValueKind.Null, detail.GetProperty("endpoint").ValueKind);

            var notFoundDetail = await client.GetAsync("/api/v1/webhooks/deliveries/non-existent-id");
            Assert.Equal(HttpStatusCode.NotFound, notFoundDetail.StatusCode);

            // 5. POST /api/v1/webhooks/deliveries/{id}/replay (empty body allowed)
            var replayResp = await client.PostAsync($"/api/v1/webhooks/deliveries/{targetId}/replay", null);
            Assert.Equal(HttpStatusCode.OK, replayResp.StatusCode);
            var replayBody = await replayResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(replayBody.GetProperty("ok").GetBoolean());
            Assert.Equal("Delivered", replayBody.GetProperty("item").GetProperty("status").GetString());
            Assert.Equal("delivered", replayBody.GetProperty("item").GetProperty("state").GetString());
            Assert.Equal(200, replayBody.GetProperty("item").GetProperty("httpStatusCode").GetInt32());
            Assert.Equal(oldRetry + 1, replayBody.GetProperty("item").GetProperty("retryCount").GetInt32());

            // 6. POST /api/v1/webhooks/dlq/replay-batch
            var emptyBatchResp = await client.PostAsJsonAsync("/api/v1/webhooks/dlq/replay-batch", new { ids = Array.Empty<string>() });
            Assert.Equal(HttpStatusCode.BadRequest, emptyBatchResp.StatusCode);

            var batchIds = dlqAllItems.Skip(1).Take(2).Select(x => x.GetProperty("id").GetString()!).ToList();
            var batchResp = await client.PostAsJsonAsync("/api/v1/webhooks/dlq/replay-batch", new { ids = batchIds, note = "Batch inspector test" });
            Assert.Equal(HttpStatusCode.OK, batchResp.StatusCode);
            var batchBody = await batchResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(batchBody.GetProperty("ok").GetBoolean());
            Assert.Equal(batchIds.Count, batchBody.GetProperty("replayedCount").GetInt32());

            // 7. GET /api/v1/webhooks/endpoints
            var endpointsResp = await client.GetAsync("/api/v1/webhooks/endpoints");
            Assert.Equal(HttpStatusCode.OK, endpointsResp.StatusCode);
            var endpointsJson = await endpointsResp.Content.ReadFromJsonAsync<JsonElement>();
            var endpointsList = endpointsJson.GetProperty("items").EnumerateArray().ToList();
            Assert.True(endpointsList.Count >= 4);

            var epId = endpointsList[0].GetProperty("id").GetString()!;

            // 8. POST /api/v1/webhooks/endpoints/{id}/test-ping
            var pingResp = await client.PostAsync($"/api/v1/webhooks/endpoints/{epId}/test-ping", null);
            Assert.Equal(HttpStatusCode.OK, pingResp.StatusCode);
            var pingJson = await pingResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(pingJson.GetProperty("ok").GetBoolean());
            Assert.Equal(200, pingJson.GetProperty("httpStatusCode").GetInt32());
            Assert.True(pingJson.GetProperty("hmacVerified").GetBoolean());
            Assert.StartsWith("sha256=", pingJson.GetProperty("signatureHeader").GetString());

            var missingPing = await client.PostAsync("/api/v1/webhooks/endpoints/ep-unknown/test-ping", null);
            Assert.Equal(HttpStatusCode.NotFound, missingPing.StatusCode);
        }
        finally
        {
            await CleanupAsync(app, client, dbPath);
        }
    }
}
