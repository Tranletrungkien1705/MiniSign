using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MiniSign.Controllers;
using MiniSign.Data;
using MiniSign.Services;
using VinaCore.Core;
using Xunit;

namespace MiniSign.Tests;

public sealed class CopilotAndConsentTests
{
    private sealed class PlatformTestHost : IAsyncDisposable
    {
        private readonly string _dbPath;
        public WebApplication App { get; }
        public HttpClient Client { get; }

        private PlatformTestHost(string dbPath, WebApplication app, HttpClient client)
        {
            _dbPath = dbPath;
            App = app;
            Client = client;
        }

        public static async Task<PlatformTestHost> CreateAsync()
        {
            var dbPath = Path.Combine(Path.GetTempPath(), $"msign_copilot_{Guid.NewGuid():N}.db");
            var connStr = $"Data Source={dbPath}";

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite(connStr));
            builder.Services.AddScoped<ITenantContext, TenantContext>();
            builder.Services.AddScoped<ISignService, SignService>();
            builder.Services.AddScoped<ISignGateAndUsbTokenService, SignGateAndUsbTokenService>();
            builder.Services.AddScoped<ISignExportService, SignExportService>();
            builder.Services.AddSingleton<ICache, RedisCache>();
            builder.Services.AddMiniSignVinaPlatform(connStr);
            builder.Services.AddControllers().AddApplicationPart(typeof(ApiV1Controller).Assembly);

            var app = builder.Build();
            using (var scope = app.Services.CreateScope())
            {
                await Seeder.SeedAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>());
            }

            app.MapPost("/api/v1/auth/workspace-session", (WorkspaceReq req, HttpContext http, IDataProtectionProvider dp) =>
            {
                var token = SignCopilotPlatformExtensions.ProtectSessionCookie(dp, req.UserId, null, req.UserId, req.Role);
                http.Response.Cookies.Append(SignCopilotPlatformExtensions.SessionCookieName, token, new CookieOptions { Path = "/" });
                return Results.Ok(new { ok = true });
            });
            app.MapControllers();
            app.UseVinaCorePlatform();
            await app.StartAsync();

            var addr = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            var handler = new HttpClientHandler { CookieContainer = new CookieContainer(), UseCookies = true };
            var client = new HttpClient(handler) { BaseAddress = new Uri(addr) };
            return new PlatformTestHost(dbPath, app, client);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.StopAsync();
            await App.DisposeAsync();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(_dbPath)) File.Delete(_dbPath);
        }
    }

    private sealed record WorkspaceReq(string UserId, string Role);

    [Fact]
    public async Task ConsentEndpoints_ReturnPolicy_Enforce400_AndAccept200()
    {
        await using var host = await PlatformTestHost.CreateAsync();

        var policy = await host.Client.GetAsync("/api/v1/consent/policy");
        Assert.Equal(HttpStatusCode.OK, policy.StatusCode);

        var bad = await host.Client.PostAsJsonAsync("/api/v1/consent/accept", new
        {
            userId = "vanthu-1",
            email = "vanthu@vinacore.vn",
            fullName = "Lê Thị Mai",
            consentProfileAndLogin = false
        });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var ok = await host.Client.PostAsJsonAsync("/api/v1/consent/accept", new
        {
            userId = "vanthu-1",
            email = "vanthu@vinacore.vn",
            fullName = "Lê Thị Mai",
            role = "Văn thư",
            consentProfileAndLogin = true,
            consentPreferencesAndAiHistory = true
        });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Contains("MiniSign", await ok.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task SignCopilot_Meta_ReadTools_Rbac_And_UsbTokenConfirm_WorkAgainstRealDb()
    {
        await using var host = await PlatformTestHost.CreateAsync();

        // 1. Unauthenticated Guest -> empty allowedTools & 401 Unauthorized on chat
        var meta = await host.Client.GetFromJsonAsync<JsonElement>("/api/v1/copilot/meta");
        Assert.Equal("SignCopilot", meta.GetProperty("persona").GetProperty("botName").GetString());
        Assert.Equal(0, meta.GetProperty("allowedTools").GetArrayLength());

        var guestVault = await host.Client.PostAsJsonAsync("/api/v1/copilot/chat", new { message = "Kiểm tra kho chứng thư số CKS" });
        Assert.Equal(HttpStatusCode.Unauthorized, guestVault.StatusCode);

        // 2. Authenticated Văn thư can read queue, verify audit & vault, but blocked on USB token session!
        await host.Client.PostAsJsonAsync("/api/v1/auth/workspace-session", new WorkspaceReq("vanthu-01", "Văn thư"));

        var queue = await host.Client.PostAsJsonAsync("/api/v1/copilot/chat", new { message = "Danh sách hồ sơ đang chờ trình ký" });
        Assert.Equal(HttpStatusCode.OK, queue.StatusCode);
        Assert.Equal("list_pending_signatures", (await queue.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("toolExecuted").GetString());

        var verify = await host.Client.PostAsJsonAsync("/api/v1/copilot/chat", new { message = "Kiểm tra nhật ký xác thực chữ ký" });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        Assert.Equal("verify_signature_audit", (await verify.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("toolExecuted").GetString());

        var vtVault = await host.Client.PostAsJsonAsync("/api/v1/copilot/chat", new { message = "Kiểm tra kho chứng thư số CKS" });
        Assert.Equal(HttpStatusCode.OK, vtVault.StatusCode);
        Assert.Equal("check_certificate_vault", (await vtVault.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("toolExecuted").GetString());

        var vtUsbBlocked = await host.Client.PostAsJsonAsync("/api/v1/copilot/chat", new { message = "Chuẩn bị phiên ký USB Token HopDong.xml" });
        Assert.Equal(HttpStatusCode.Forbidden, vtUsbBlocked.StatusCode);

        // 3. Lãnh đạo ký: prepare_usb_token_session stages PendingAction -> Confirm creates UsbTokenSession in DB!
        await host.Client.PostAsJsonAsync("/api/v1/auth/workspace-session", new WorkspaceReq("director-01", "Lãnh đạo ký"));
        int usbBefore;
        using (var s1 = host.App.Services.CreateScope())
        {
            usbBefore = await s1.ServiceProvider.GetRequiredService<AppDbContext>().UsbTokenSessions.CountAsync();
        }

        var draft = await host.Client.PostAsJsonAsync("/api/v1/copilot/chat", new { message = "Chuẩn bị phiên ký USB Token cho tài liệu HopDong_2026.xml" });
        Assert.Equal(HttpStatusCode.OK, draft.StatusCode);
        var actionId = (await draft.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("pendingAction").GetProperty("actionId").GetString()!;

        using (var s2 = host.App.Services.CreateScope())
        {
            Assert.Equal(usbBefore, await s2.ServiceProvider.GetRequiredService<AppDbContext>().UsbTokenSessions.CountAsync());
        }

        var confirm = await host.Client.PostAsync($"/api/v1/copilot/confirm/{actionId}", null);
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        var entityCode = (await confirm.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("entityCode").GetString()!;

        using (var s3 = host.App.Services.CreateScope())
        {
            var db = s3.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(usbBefore + 1, await db.UsbTokenSessions.CountAsync());
            Assert.True(await db.UsbTokenSessions.AnyAsync(u => u.SessionCode == entityCode));
        }
    }
}
