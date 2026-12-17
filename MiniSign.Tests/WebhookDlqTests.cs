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
}
