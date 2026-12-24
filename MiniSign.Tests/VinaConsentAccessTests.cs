using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VinaCore.Core.Consent;
using Xunit;

namespace VinaCore.Shared.Tests;

/// <summary>Test dùng chung: chép nguyên tệp sang dự án test của app. Chạy endpoint đồng thuận thật trên SQLite tạm, phiên đăng nhập giả lập bằng header.</summary>
public class VinaConsentAccessTests
{
    private const string Me = "/api/v1/consent/me", Export = "/api/v1/consent/export", Revoke = "/api/v1/consent/revoke", Accept = "/api/v1/consent/accept";

    private sealed class Host : IAsyncDisposable
    {
        private readonly string _db = Path.Combine(Path.GetTempPath(), $"consent_{Guid.NewGuid():N}.db");
        private WebApplication _app = null!;

        public static async Task<Host> StartAsync(bool oldTable = false)
        {
            var host = new Host();
            if (oldTable) host.Sql("""CREATE TABLE "VinaCoreUserConsents" ("Id" TEXT PRIMARY KEY, "UserId" TEXT NOT NULL, "Email" TEXT NOT NULL, "FullName" TEXT NOT NULL, "Phone" TEXT NULL, "Role" TEXT NULL, "SystemCode" TEXT NOT NULL, "ConsentProfileAndLogin" INTEGER NOT NULL, "ConsentPreferencesAndAiHistory" INTEGER NOT NULL, "PolicyVersion" TEXT NOT NULL, "AcceptedAtUtc" TEXT NOT NULL, "IpAddress" TEXT NULL, "UserAgent" TEXT NULL, "RevokedAtUtc" TEXT NULL); INSERT INTO "VinaCoreUserConsents" VALUES ('1','a@x.vn','a@x.vn','Cũ',NULL,NULL,'T',1,1,'2026.1','2026-01-01T00:00:00.0000000+00:00',NULL,NULL,NULL)""");
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddSingleton(new VinaConsentStore($"Data Source={host._db}", "Test"));
            builder.Services.AddSingleton(new VinaCore.Core.VinaCoreOptions { IsEmailVerified = http => http.User.HasClaim("verified", "1") });
            host._app = builder.Build();
            host._app.Use(async (ctx, next) =>
            {
                if (ctx.Request.Headers["X-Test"].ToString() is { Length: > 0 } raw)
                {
                    ctx.User = new ClaimsPrincipal(new ClaimsIdentity(
                        raw.Split(';').Select(p => p.Split('=', 2)).Select(p => new Claim(p[0], p[1])), "Test", "name", "role"));
                }
                await next();
            });
            host._app.MapVinaConsentEndpoints();
            await host._app.StartAsync();
            return host;
        }

        public HttpClient As(string? claims)
        {
            var client = new HttpClient { BaseAddress = new Uri(_app.Urls.First()) };
            if (claims is not null) client.DefaultRequestHeaders.Add("X-Test", claims);
            return client;
        }

        public void Sql(string sql)
        {
            using var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_db}");
            c.Open(); using var cmd = c.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery();
        }

        public async ValueTask DisposeAsync()
        {
            await _app.DisposeAsync();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(_db);
        }
    }

    private const string A = "sub=u-a;email=a@x.vn;tenant=org1", B = "sub=u-b;email=b@x.vn;tenant=org1";
    private const string VerifiedA = A + ";verified=1";
    private static object Form(string email, string name = "Tên", string? userId = null, bool ai = true) =>
        new { userId, email, fullName = name, phone = "0900000000", consentProfileAndLogin = true, consentPreferencesAndAiHistory = ai };

    [Fact]
    public async Task Guest_CannotReadExportOrRevoke_AnyAccount()
    {
        await using var host = await Host.StartAsync();
        Assert.Equal(HttpStatusCode.OK, (await host.As(B).PostAsJsonAsync(Accept, Form("b@x.vn"))).StatusCode);
        var guest = host.As(null);
        foreach (var url in new[] { Me, $"{Me}?email=b@x.vn", $"{Me}?userId=u-b", $"{Export}?email=b@x.vn", $"{Export}?userId=u-b&download=1" })
        {
            var r = await guest.GetAsync(url);
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
            Assert.DoesNotContain("0900000000", await r.Content.ReadAsStringAsync());
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.PostAsJsonAsync(Revoke, new { email = "b@x.vn" })).StatusCode);
        Assert.True((await host.As(B).GetFromJsonAsync<JsonElement>(Me)).GetProperty("hasAcceptedTier1").GetBoolean());
    }

    [Fact]
    public async Task User_SeesOnlyOwnData_AndCanExportAndRevokeIt()
    {
        await using var host = await Host.StartAsync();
        await host.As(B).PostAsJsonAsync(Accept, Form("b@x.vn"));
        var a = host.As(A);
        foreach (var url in new[] { $"{Me}?email=b@x.vn", $"{Me}?userId=u-b", $"{Me}?userId=u-a&email=b@x.vn", $"{Export}?email=b@x.vn" })
            Assert.Equal(HttpStatusCode.Forbidden, (await a.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await a.PostAsJsonAsync(Revoke, new { userId = "u-b" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await a.PostAsJsonAsync(Accept, Form("b@x.vn"))).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await a.PostAsJsonAsync(Accept, Form("a@x.vn", userId: "u-a"))).StatusCode);
        // Giao diện cũ gửi email vào cả hai tham số.
        Assert.True((await a.GetFromJsonAsync<JsonElement>($"{Me}?userId=a@x.vn&email=A@x.vn")).GetProperty("hasAcceptedTier2").GetBoolean());
        Assert.Contains("0900000000", await a.GetStringAsync($"{Export}?download=1"));
        Assert.Equal(HttpStatusCode.OK, (await a.PostAsJsonAsync(Revoke, new { })).StatusCode);
        Assert.True((await a.GetFromJsonAsync<JsonElement>(Me)).GetProperty("isRevoked").GetBoolean());
        // Tắt Mức 2 sau khi đã rút hết không được mở lại Mức 1.
        await a.PostAsJsonAsync(Revoke, new { revokeTier2Only = true });
        Assert.True((await a.GetFromJsonAsync<JsonElement>(Me)).GetProperty("isRevoked").GetBoolean());
    }

    [Fact]
    public async Task Signup_WorksForGuest_ThenBelongsToVerifiedOwnerOfThatEmail_ButNeverTouchesExistingConsent()
    {
        await using var host = await Host.StartAsync();
        var guest = host.As(null);
        // Đăng ký, có gửi kèm userId của người khác: không được gắn vào người đó.
        Assert.Equal(HttpStatusCode.OK, (await guest.PostAsJsonAsync(Accept, Form("a@x.vn", "An", "u-b"))).StatusCode);
        Assert.False((await host.As(B).GetFromJsonAsync<JsonElement>(Me)).GetProperty("hasAcceptedTier1").GetBoolean());
        var a = host.As(VerifiedA);
        Assert.True((await a.GetFromJsonAsync<JsonElement>(Me)).GetProperty("hasAcceptedTier1").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await a.PostAsJsonAsync(Revoke, new { userId = "u-a", email = "a@x.vn" })).StatusCode);

        var again = await guest.PostAsJsonAsync(Accept, Form("A@x.vn", "Kẻ lạ"));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var text = await again.Content.ReadAsStringAsync();
        Assert.DoesNotContain("0900000000", text); Assert.DoesNotContain("ipAddress", text); Assert.DoesNotContain("revokedAtUtc", text);
        var me = await a.GetFromJsonAsync<JsonElement>(Me);
        Assert.True(me.GetProperty("isRevoked").GetBoolean());
        Assert.Equal("An", me.GetProperty("latestRecord").GetProperty("fullName").GetString());

        HttpStatusCode last = default;
        using var flooder = host.As(null); flooder.DefaultRequestHeaders.Add("CF-Connecting-IP", "203.0.113.7");
        for (var i = 0; i < 25; i++) last = (await flooder.PostAsJsonAsync(Accept, Form($"n{i}@x.vn"))).StatusCode;
        Assert.Equal(HttpStatusCode.TooManyRequests, last);

        // Người khác sau cùng proxy vẫn đăng ký được.
        using var other = host.As(null); other.DefaultRequestHeaders.Add("CF-Connecting-IP", "203.0.113.8");
        Assert.Equal(HttpStatusCode.OK, (await other.PostAsJsonAsync(Accept, Form("khac@x.vn"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await guest.PostAsJsonAsync(Accept, Form("khac2@x.vn"))).StatusCode);
    }

    [Theory]
    [InlineData("sub=u-a;email=a@x.vn;tenant=org1")]
    [InlineData("sub=u-a;email=a@x.vn;tenant=org1;email_verified=true")] // MiniSSO luôn ghi true, không phải bằng chứng
    [InlineData("sub=a@x.vn;email=a@x.vn")]                               // mã tài khoản cũng là email
    [InlineData("email=a@x.vn")]
    public async Task UnverifiedAccount_CannotSeeOrRevoke_WhatAGuestSentWithThatEmail(string session)
    {
        await using var host = await Host.StartAsync();
        await host.As(null).PostAsJsonAsync(Accept, Form("a@x.vn", "Chủ thật"));
        var thief = host.As(session);
        foreach (var url in new[] { Me, $"{Me}?email=a@x.vn", Export, $"{Export}?download=1" })
        {
            var text = await thief.GetStringAsync(url);
            Assert.DoesNotContain("0900000000", text); Assert.DoesNotContain("ipAddress", text);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await thief.PostAsJsonAsync(Revoke, new { email = "a@x.vn" })).StatusCode);

        // Tự đồng ý thì thấy và rút được dòng của mình; chủ email thật không bị ảnh hưởng.
        Assert.Equal(HttpStatusCode.OK, (await thief.PostAsJsonAsync(Accept, Form("a@x.vn", "Tự khai"))).StatusCode);
        var export = await thief.GetFromJsonAsync<JsonElement>(Export);
        Assert.Equal("Tự khai", Assert.Single(export.GetProperty("history").EnumerateArray()).GetProperty("fullName").GetString());
        Assert.Equal(HttpStatusCode.OK, (await thief.PostAsJsonAsync(Revoke, new { })).StatusCode);
        Assert.True((await thief.GetFromJsonAsync<JsonElement>(Me)).GetProperty("isRevoked").GetBoolean());
        if (session.Contains("sub=u-a"))
        {
            var owner = (await host.As("sub=u-that;email=a@x.vn;verified=1").GetFromJsonAsync<JsonElement>(Me));
            Assert.False(owner.GetProperty("isRevoked").GetBoolean());
            Assert.Equal("Chủ thật", owner.GetProperty("latestRecord").GetProperty("fullName").GetString());
        }
    }

    [Fact]
    public async Task Admin_SeesOnlyPeopleOfOwnOrganisation()
    {
        await using var host = await Host.StartAsync();
        await host.As(B).PostAsJsonAsync(Accept, Form("b@x.vn"));
        var url = $"{Me}?email=b@x.vn";
        Assert.True((await host.As("sub=ad1;tenant=org1;role=Admin").GetFromJsonAsync<JsonElement>(url)).GetProperty("hasAcceptedTier1").GetBoolean());
        var other = host.As("sub=ad2;tenant=org2;role=Admin");
        Assert.DoesNotContain("0900000000", await other.GetStringAsync(url));
        Assert.DoesNotContain("0900000000", await other.GetStringAsync($"{Export}?userId=u-b"));
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync(Revoke, new { email = "b@x.vn" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.As("sub=ad3;role=Admin").GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task SessionWithoutEmail_CannotWriteUnderSomeoneElsesEmail()
    {
        await using var host = await Host.StartAsync();
        await host.As(B).PostAsJsonAsync(Accept, Form("b@x.vn"));
        var c = host.As("sub=u-c;tenant=org1");
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync(Accept, Form("b@x.vn"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync(Accept, Form("u-c@app.local"))).StatusCode);
        Assert.True((await c.GetFromJsonAsync<JsonElement>(Me)).GetProperty("hasAcceptedTier1").GetBoolean());
    }

    [Fact]
    public async Task TableFromOlderVersion_KeepsItsRows()
    {
        await using var host = await Host.StartAsync(oldTable: true);
        Assert.Null((await host.As(A).GetFromJsonAsync<JsonElement>(Me)).GetProperty("latestRecord").GetString());
        Assert.Equal("Cũ", (await host.As(VerifiedA).GetFromJsonAsync<JsonElement>(Me)).GetProperty("latestRecord").GetProperty("fullName").GetString());
        Assert.Equal(HttpStatusCode.OK, (await host.As(A).PostAsJsonAsync(Accept, Form("a@x.vn"))).StatusCode);
    }
}
