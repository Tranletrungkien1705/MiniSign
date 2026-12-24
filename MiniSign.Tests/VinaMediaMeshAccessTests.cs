using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VinaCore.Core;
using VinaCore.Core.Media;
using VinaCore.Core.Mesh;
using Xunit;

namespace VinaCore.Shared.Tests;

// Đổi biến môi trường của cả tiến trình nên không được chạy cùng lúc với test khác.
[CollectionDefinition("VinaProcessEnvironment", DisableParallelization = true)]
public sealed class VinaProcessEnvironment;

/// <summary>Test dùng chung: chép nguyên tệp sang dự án test của app. Kho tệp không lộ cho khách hay tổ chức khác; sự kiện liên app không mất khi thiếu khóa.</summary>
[Collection("VinaProcessEnvironment")]
public sealed class VinaMediaMeshAccessTests : IDisposable
{
    private const string Media = "/api/v1/vina-media";
    private const string Ann = "sub=u-a;email=a@x.vn;tenant=org1", Ben = "sub=u-b;email=b@x.vn;tenant=org1", Eve = "sub=u-e;email=e@y.vn;tenant=org2",
        Boss = "sub=u-q;email=q@x.vn;tenant=org1;role=Admin";
    private readonly string _root = Directory.CreateTempSubdirectory("vina_shared_").FullName;
    private readonly string? _oldKey = Environment.GetEnvironmentVariable(VinaEventMeshHeaders.SecretEnvVar);
    private readonly string? _oldEnv = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");
    private string Db => $"Data Source={Path.Combine(_root, "app.db")}";

    static VinaMediaMeshAccessTests() => Environment.SetEnvironmentVariable("CLOUDFLARE_R2_DISABLED", "1");

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(VinaEventMeshHeaders.SecretEnvVar, _oldKey);
        Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", _oldEnv);
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    private static async Task<WebApplication> StartAsync(Action<WebApplicationBuilder> services, Action<WebApplication> map)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        services(builder);
        var app = builder.Build();
        app.Use(async (ctx, next) =>
        {
            if (ctx.Request.Headers["X-Test"].ToString() is { Length: > 0 } raw)
                ctx.User = new ClaimsPrincipal(new ClaimsIdentity(raw.Split(';').Select(p => p.Split('=', 2)).Select(p => new Claim(p[0], p[1])), "Test", "name", "role"));
            await next();
        });
        map(app);
        await app.StartAsync();
        return app;
    }

    private static HttpClient As(WebApplication app, string? claims)
    {
        var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        if (claims is not null) client.DefaultRequestHeaders.Add("X-Test", claims);
        return client;
    }

    private Task<WebApplication> MediaAppAsync() => StartAsync(
        b => b.Services.AddSingleton(new VinaCoreOptions { ConnectionString = Db, SystemCode = "Test", MediaStorageDir = Path.Combine(_root, "disk") }),
        a => a.MapVinaMediaVault());

    private static async Task<string> UploadAsync(WebApplication app, string who, string name, byte[] bytes)
    {
        var res = await As(app, who).PostAsync(Media + "/upload", new MultipartFormDataContent { { new ByteArrayContent(bytes), "file", name } });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<VinaMediaItem>())!.Url;
    }

    private static readonly byte[] Png = VinaStarterMediaGenerator.GenerateVinaCoreBrandPng(64, 36);
    private static readonly byte[] Pdf = [.. "%PDF-1.7\n%%EOF"u8];

    [Fact]
    public async Task Media_list_is_closed_to_guests_and_scoped_to_the_viewers_organization()
    {
        await using var app = await MediaAppAsync();
        var url = await UploadAsync(app, Ann, "anh-kho.png", Png);

        Assert.Equal(HttpStatusCode.Unauthorized, (await As(app, null).GetAsync(Media)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await As(app, null).GetAsync(Media + "/?q=anh")).StatusCode);
        Assert.Contains(url, await As(app, Ben).GetStringAsync(Media));
        Assert.DoesNotContain(url, await As(app, Eve).GetStringAsync(Media));

        Assert.DoesNotContain("a@x.vn", await As(app, Ben).GetStringAsync(Media));
        Assert.DoesNotContain(url, await As(app, Ben).GetStringAsync(Media + "?q=a@x.vn"));
        Assert.Contains("a@x.vn", await As(app, Ann).GetStringAsync(Media));
        Assert.Contains("a@x.vn", await As(app, Boss).GetStringAsync(Media));
    }

    [Fact]
    public async Task Images_open_on_public_pages_but_documents_need_a_login_in_the_same_organization()
    {
        await using var app = await MediaAppAsync();
        var image = await UploadAsync(app, Ann, "san-pham.png", Png);
        Assert.Equal(HttpStatusCode.OK, (await As(app, null).GetAsync(image)).StatusCode);
        Assert.Matches("vm-[0-9a-f]{32}", image);
        Assert.Equal(HttpStatusCode.OK, (await As(app, null).GetAsync(Media + "/file/seed-png-brand")).StatusCode);

        foreach (var (name, bytes) in new[] { ("bao-gia.pdf", Pdf), ("CCCD mặt trước.png", Png), ("Hợp đồng trang 1.png", Png) })
        {
            var doc = await UploadAsync(app, Ann, name, bytes);
            Assert.Equal(HttpStatusCode.Unauthorized, (await As(app, null).GetAsync(doc)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await As(app, Eve).GetAsync(doc)).StatusCode);
            var own = await As(app, Ben).GetAsync(doc);
            Assert.Equal(HttpStatusCode.OK, own.StatusCode);
            Assert.True(own.Headers.CacheControl!.Private);
        }
    }

    [Fact]
    public async Task Event_waits_in_the_outbox_without_a_key_and_is_sent_once_the_key_is_set()
    {
        const string key = "khoa-dung-chung-cua-hai-may";
        var received = new ConcurrentBag<string>();
        await using var peer = await StartAsync(_ => { }, a => a.MapPost("/api/v1/mesh/events/receive", async (HttpRequest r) =>
        {
            var body = await new StreamReader(r.Body).ReadToEndAsync();
            var id = r.Headers[VinaEventMeshHeaders.EventId].ToString();
            if (!VinaEventMeshCrypto.VerifySignature(key, long.Parse(r.Headers[VinaEventMeshHeaders.Timestamp]!), id, body, r.Headers[VinaEventMeshHeaders.Signature]))
                return Results.StatusCode(401);
            received.Add(id);
            return Results.Ok(new { ok = true });
        }));
        var logs = new Logs();
        Task<WebApplication> Sender() => StartAsync(b =>
        {
            b.Logging.ClearProviders().AddProvider(logs);
            b.Services.AddSingleton(new VinaEventMeshStore("Test", Db));
        }, a => a.MapVinaEventMesh());
        Task<HttpResponseMessage> Publish(WebApplication app, string id) => As(app, Boss).PostAsJsonAsync("/api/v1/mesh/events/publish",
            new { topic = "dms.order.invoice_requested", eventId = id, targetBaseUrl = peer.Urls.First(), payload = new { orderNo = "DH-1" } });

        Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Staging");
        Environment.SetEnvironmentVariable(VinaEventMeshHeaders.SecretEnvVar, null);
        await using (var app = await Sender())
        {
            var res = await (await Publish(app, "evt-1")).Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(res.GetProperty("ok").GetBoolean());
            Assert.True(res.GetProperty("willRetry").GetBoolean());
            Assert.Contains("evt-1", await As(app, Boss).GetStringAsync("/api/v1/mesh/events/outbox"));
            Assert.Equal(HttpStatusCode.Forbidden, (await As(app, Ann).GetAsync("/api/v1/mesh/events/outbox")).StatusCode);
        }
        Assert.Empty(received);
        Assert.Contains(logs.Lines, l => l.Contains(VinaEventMeshHeaders.SecretEnvVar) && l.Contains("evt-1"));

        Environment.SetEnvironmentVariable(VinaEventMeshHeaders.SecretEnvVar, "khoa-sai-lech");
        await using (var app = await Sender())
        {
            await Publish(app, "evt-2");
            var store = app.Services.GetRequiredService<VinaEventMeshStore>();
            var refused = Assert.Single(await store.GetPendingAsync(), e => e.EventId == "evt-2");
            Assert.Contains("401", refused.LastError);
            Assert.Equal(2, (await store.GetPendingAsync()).Count); // evt-1 còn nguyên sau khi máy chủ dựng lại
        }

        Environment.SetEnvironmentVariable(VinaEventMeshHeaders.SecretEnvVar, key);
        await using (var conn = new SqliteConnection(Db))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE \"VinaCoreMeshOutbox\" SET \"NextAttemptAt\" = 0";
            await cmd.ExecuteNonQueryAsync();
        }
        var fresh = new VinaEventMeshStore("Test", Db);
        Assert.True(fresh.MayHavePending);
        Assert.Equal(2, await fresh.RetryPendingAsync(new HttpClient(), null));
        Assert.Equal(["evt-1", "evt-2"], received.Order());
        Assert.Empty(await fresh.GetPendingAsync());
        Assert.Equal(0, await fresh.RetryPendingAsync(new HttpClient(), null));
        Assert.False(fresh.MayHavePending);

        // Quá hạn thì bỏ, không gửi, không để bảng phình.
        var old = DateTimeOffset.UtcNow - VinaEventMeshStore.MaxAge - TimeSpan.FromHours(1);
        await fresh.EnqueueAsync(new("evt-cu", "t", "Test", peer.Urls.First() + "/api/v1/mesh/events/receive", 3, old, "x", old, "{}"));
        Assert.Equal(0, await fresh.RetryPendingAsync(new HttpClient(), null));
        Assert.Empty(await fresh.GetPendingAsync());
        Assert.DoesNotContain("evt-cu", received);

        // Hai tiến trình cùng thấy một sự kiện: chỉ một bên gửi.
        var twin = new VinaMeshPendingEvent("evt-3", "t", "Test", peer.Urls.First() + "/api/v1/mesh/events/receive", 0, DateTimeOffset.UtcNow, null, DateTimeOffset.UtcNow, "{}");
        await fresh.EnqueueAsync(twin);
        var second = new VinaEventMeshStore("Test", Db);
        await Task.WhenAll(fresh.SendPendingAsync(twin, new HttpClient(), null), second.SendPendingAsync(twin, new HttpClient(), null));
        Assert.Single(received, id => id == "evt-3");
    }

    [Theory]
    [InlineData("Viewer", "POST", "/api/v1/orders", false)]
    [InlineData("Viewer", "PUT", "/api/v1/orders/1", false)]
    [InlineData("Viewer", "DELETE", "/api/v1/orders/1", false)]
    [InlineData("Viewer", "GET", "/api/v1/orders", true)]
    [InlineData("Viewer", "POST", "/api/v1/guest/search", true)]
    [InlineData("Viewer", "POST", "/API/v1/Guest/Search/", true)]
    [InlineData("Viewer", "POST", "/api/v1/inv-temp-print/7/preview", true)]
    [InlineData("Viewer", "PUT", "/api/v1/guest/search", false)]
    [InlineData("Viewer", "POST", "/api/v1/orders/search", false)] // tên giống lệnh tìm nhưng chưa ai xác nhận
    [InlineData("Viewer", "POST", "/api/v1/split-payouts/calculate-and-disburse", false)]
    [InlineData("Viewer", "POST", "/api/v1/x/validate-and-post", false)]
    [InlineData("Viewer", "POST", "/api/v1/inv-out/export-cross", false)]
    [InlineData("Viewer", "POST", "/api/v1/print-temps", false)]
    [InlineData("Viewer", "POST", "/api/v1/simulator/shock", true)] // app khai
    [InlineData("Viewer", "POST", "/api/v1/rules/12/dry-run", true)]
    [InlineData("Viewer", "POST", "/api/v1/rules//dry-run", false)]
    [InlineData("Viewer", "POST", "/api/v1/rules/12/dry-run/apply", false)]
    [InlineData("Viewer", "POST", "/api/v1/rules/12/run", false)]
    [InlineData("Viewer", "POST", "/api/v1/auth/logout", true)]
    [InlineData("Viewer", "POST", "/api/v1/saved-views", true)]
    [InlineData("VaiTroRieng", "POST", "/api/v1/orders", true)]
    public void View_only_role_cannot_write(string role, string method, string path, bool allowed)
    {
        var ctx = new DefaultHttpContext();
        ctx.RequestServices = new ServiceCollection().AddSingleton(new VinaCore.Core.VinaCoreOptions { ReadOnlyPostPaths = ["/api/v1/simulator/shock", "/api/v1/rules/{id}/dry-run"] }).BuildServiceProvider();
        ctx.Request.Method = method;
        ctx.Request.Path = path;
        ctx.User = new ClaimsPrincipal(new ClaimsIdentity([new("email", "v@x.vn"), new("role", role)], "Test", "name", "role"));
        Assert.Equal(allowed, VinaCore.Core.Security.VinaScreenRbacEndpoints.CheckApiRequestAllowed(ctx).Allowed);
    }

    private sealed class Logs : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Lines { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel)) Lines.Enqueue(formatter(state, exception));
        }
    }
}
