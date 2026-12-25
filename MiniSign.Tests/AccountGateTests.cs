using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using MiniSign.Services;
using Xunit;

namespace MiniSign.Tests;

/// <summary>Tài khoản chưa gán tổ chức, vai máy, vai lạ bị chặn; vai đang dùng, khóa API và trang công khai giữ nguyên.</summary>
public class AccountGateTests
{
    private static readonly SymmetricSecurityKey Key = new(Encoding.UTF8.GetBytes(Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N")));
    private static readonly string[] Reads = ["/api/v1/dashboard", "/api/v1/certs"];
    private static readonly string[] Public = ["/healthz", "/", "/api/v1/vina-media", "/api/v1/public/qr.svg?text=a"];

    // "vai|tổ chức"; nhiều vai cách nhau bằng dấu phẩy, giống token MiniSSO phát ra.
    private static string Token(string who)
    {
        var part = who.Split('|');
        var claims = new Dictionary<string, object> { ["sub"] = "gate", ["name"] = "gate", ["email"] = "gate@example.invalid" };
        if (part[0] != "") claims["role"] = part[0].Split(',');
        if (part[1] != "") claims["tenant"] = part[1];
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Claims = claims,
            Expires = DateTime.UtcNow.AddMinutes(10),
            SigningCredentials = new(Key, SecurityAlgorithms.HmacSha256)
        });
    }

    [Fact]
    public async Task OnlyKnownRolesWithAnOrg_ReachInternalApi_AndPublicPagesStayOpen()
    {
        // Trang thử mang đúng địa chỉ MiniSSO nên lớp kiểm phiên trung tâm không gọi ra ngoài.
        var sso = Environment.GetEnvironmentVariable("SSO_AUTHORITY");
        if (string.IsNullOrEmpty(sso)) Environment.SetEnvironmentVariable("SSO_AUTHORITY", sso = "http://localhost:5099");
        var db = Path.Combine(Path.GetTempPath(), $"minisign_gate_{Guid.NewGuid():N}.db");
        using var app = new WebApplicationFactory<MiniSign.Data.AppDbContext>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:DefaultConnection", $"Data Source={db}");
            b.ConfigureTestServices(s => s.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o =>
            {
                o.ConfigurationManager = null;
                o.Configuration = new OpenIdConnectConfiguration();
                o.TokenValidationParameters = new() { ValidateIssuer = false, ValidateAudience = false, IssuerSigningKey = Key, NameClaimType = "name", RoleClaimType = "role" };
            }));
        });
        using var http = app.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri(sso) });
        async Task<(HttpStatusCode Code, string Text)> Call(string? who, string path)
        {
            var post = path.StartsWith("POST ");
            using var req = new HttpRequestMessage(post ? HttpMethod.Post : HttpMethod.Get, post ? path[5..] : path);
            if (who is not null) req.Headers.Authorization = new("Bearer", Token(who));
            if (post) req.Content = JsonContent.Create(new { });
            var res = await http.SendAsync(req);
            return (res.StatusCode, await res.Content.ReadAsStringAsync());
        }

        var asset = "/assets/" + Path.GetFileName(Directory.GetFiles(Path.Combine(app.Services.GetRequiredService<IWebHostEnvironment>().WebRootPath, "assets"), "*.js")[0]);
        Assert.Equal(HttpStatusCode.OK, (await Call(null, asset)).Code);
        foreach (var path in Reads) Assert.Equal(HttpStatusCode.Unauthorized, (await Call(null, path)).Code);
        foreach (var who in new[] { "User|CHUA-GAN", "Admin|chua-gan", "service|", "VaiLa|ACME", "|ACME" })
        {
            foreach (var path in Reads)
            {
                var (code, text) = await Call(who, path);
                Assert.True(code == HttpStatusCode.Forbidden, $"{who} {path}: {code}");
                Assert.Equal(AccountGate.Message, JsonDocument.Parse(text).RootElement.GetProperty("error").GetString());
            }
            // Trang công khai trả đúng như khách: không thấy vai hay tổ chức trong phiên bị khóa.
            foreach (var path in Public.Append(asset)) Assert.Equal(await Call(null, path), await Call(who, path));
            Assert.Equal(HttpStatusCode.Forbidden, (await Call(who, "POST /api/v1/copilot/chat")).Code);
        }
        Assert.Equal(HttpStatusCode.OK, (await Call("User|CHUA-GAN", "/api/auth/session")).Code);
        Assert.Equal(HttpStatusCode.OK, (await Call("User|CHUA-GAN", "POST /api/auth/logout")).Code);
        foreach (var who in new[] { "User|VinaCore", "Sales|VinaCore", "Dealer|VinaCore", "User|", "Sales,VaiLa|", "Quản lý|", "Văn thư|" })
            foreach (var path in Reads)
            {
                var (code, text) = await Call(who, path);
                Assert.True(path.StartsWith("POST ") ? code is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) : code == HttpStatusCode.OK, $"{who} {path}: {code} {text}");
            }
        const string key = "khoa-thu-gate";
        using (var scope = app.Services.CreateScope())
        {
            var data = scope.ServiceProvider.GetRequiredService<MiniSign.Data.AppDbContext>();
            data.Add(new MiniSign.Models.Org { Name = "Khóa thử", ApiKey = key });
            await data.SaveChangesAsync();
        }
        // Khóa API không phải tài khoản người dùng nên đi qua như cũ.
        using (var req = new HttpRequestMessage(HttpMethod.Get, Reads[^1].Replace("POST ", "")))
        {
            if (Reads[^1].StartsWith("POST ")) { req.Method = HttpMethod.Post; req.Content = JsonContent.Create(new { }); }
            req.Headers.Add("X-Api-Key", key);
            var res = await http.SendAsync(req);
            Assert.True(res.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden), $"khóa API: {res.StatusCode}");
        }
    }

    [Fact]
    public void Guest_IsNotTheGatesBusiness() => Assert.False(AccountGate.IsBlocked(new ClaimsPrincipal(new ClaimsIdentity())));
}
