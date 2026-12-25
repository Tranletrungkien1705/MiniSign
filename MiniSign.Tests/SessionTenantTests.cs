using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MiniSign.Data;
using MiniSign.Models;
using Xunit;

namespace MiniSign.Tests;

/// <summary>Phiên MiniSSO của tổ chức nào thì AppDbContext của yêu cầu phải gắn đúng tổ chức đó.</summary>
[Collection("VinaProcessEnvironment")] // khởi động app đọc biến môi trường mà test khác có đổi
public class SessionTenantTests
{
    private const string Read = "/api/v1/certs";
    private const string Write = "/api/v1/certs";
    private static Guid seen;

    private sealed class HeaderAuth(IOptionsMonitor<AuthenticationSchemeOptions> o, ILoggerFactory l, UrlEncoder e) : AuthenticationHandler<AuthenticationSchemeOptions>(o, l, e)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Tenant", out var raw)) return Task.FromResult(AuthenticateResult.NoResult());
            var claims = new List<Claim> { new("sub", "zz"), new("name", "zz"), new("email", "zz@example.invalid"), new("role", "Admin"), new(ClaimTypes.Role, "Admin"), new("tenant", Uri.UnescapeDataString(raw.ToString()[1..])) };
            return Task.FromResult(AuthenticateResult.Success(new(new(new ClaimsIdentity(claims, "Zz", "name", "role")), "Zz")));
        }
    }

    // Nằm ngoài cùng: yêu cầu xong thì xem AppDbContext mà nó vừa dùng gắn tổ chức nào.
    private sealed class Probe : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (ctx, go) =>
            {
                await go();
                var db = ctx.RequestServices.GetRequiredService<AppDbContext>();
                seen = typeof(AppDbContext).GetField("_orgId", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(db) as Guid?
                    ?? ctx.RequestServices.GetRequiredService<ITenantContext>().OrgId;
            });
            next(app);
        };
    }

    [Fact]
    public async Task SignedInAccount_OnlyReachesItsOwnOrg()
    {
        var file = Path.Combine(Path.GetTempPath(), $"zz_tenant_{Guid.NewGuid():N}.db");
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SSO_AUTHORITY"))) Environment.SetEnvironmentVariable("SSO_AUTHORITY", "http://localhost:5099");
        using var root = new WebApplicationFactory<AppDbContext>();
        using var app = root.WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:DefaultConnection", $"Data Source={file}");
            b.ConfigureTestServices(s =>
            {
                s.AddTransient<IStartupFilter, Probe>();
                s.AddAuthentication(o => o.DefaultScheme = o.DefaultAuthenticateScheme = o.DefaultChallengeScheme = "Zz").AddScheme<AuthenticationSchemeOptions, HeaderAuth>("Zz", _ => { });
                // Có chính sách gọi đích danh kiểu Bearer: cho mọi kiểu dùng chung phiên thử.
                s.PostConfigure<AuthenticationOptions>(o => { foreach (var scheme in o.Schemes) scheme.HandlerType = typeof(HeaderAuth); });
            });
        });
        using var http = app.CreateClient(new() { AllowAutoRedirect = false });
        async Task<HttpResponseMessage> Call(string tenant, string path, bool post = false, string? key = null)
        {
            using var req = new HttpRequestMessage(post ? HttpMethod.Post : HttpMethod.Get, path);
            req.Headers.Add("X-Tenant", "=" + Uri.EscapeDataString(tenant));
            if (key is not null) req.Headers.Add("X-Api-Key", key);
            if (post) req.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            seen = Guid.NewGuid();
            return await http.SendAsync(req);
        }

        Guid other;
        string homeKey;
        await Call("VinaCore", Read);
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var org = new Org { Name = "Tổ chức B", ApiKey = "zz_khoa_b" };
            db.Orgs.Add(org);
            await db.SaveChangesAsync();
            other = org.Id;
            homeKey = db.Orgs.Single(o => o.Id == TenantContext.DefaultOrgId).ApiKey ?? "";
        }

        foreach (var (tenant, expected) in new[] { ("VinaCore", TenantContext.DefaultOrgId), ("VINACORE", TenantContext.DefaultOrgId), ("", TenantContext.DefaultOrgId), ("tổ chức b", other), (other.ToString(), other), ("ACME", Guid.Empty) })
        {
            var res = await Call(tenant, Read);
            Assert.True(res.IsSuccessStatusCode, $"{tenant}: {res.StatusCode} {await res.Content.ReadAsStringAsync()}");
            Assert.True(expected == seen, $"{tenant}: {seen}, đúng phải là {expected}");
        }
        // Bảng không có cột tổ chức: tổ chức khác không được đọc.
        foreach (var path in new[] { "/api/v1/visual-ltv/envelopes", "/api/v1/webhook-dlq", "/api/v1/webhooks/deliveries" })
        {
            foreach (var tenant in new[] { "tổ chức b", "ACME" })
                Assert.Equal(HttpStatusCode.Forbidden, (await Call(tenant, path)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await Call("VinaCore", path)).StatusCode);
        }

        if (homeKey != "")
        {
            await Call("ACME", Read, key: homeKey);
            Assert.NotEqual(TenantContext.DefaultOrgId, seen);
        }

        var denied = await Call("ACME", Write, post: true);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Contains("chưa có trong hệ thống này", Regex.Unescape(await denied.Content.ReadAsStringAsync()));
        Assert.DoesNotContain("chưa có trong hệ thống này", Regex.Unescape(await (await Call("VinaCore", Write, post: true)).Content.ReadAsStringAsync()));
    }
}
