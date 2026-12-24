using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MiniSign.Data;
using Xunit;

namespace MiniSign.Tests;

public sealed class MiniSignE2EFactory : WebApplicationFactory<Program>, IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"minisign_e2e_{Guid.NewGuid():N}.db");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:DefaultConnection", $"Data Source={_dbPath}");
        builder.ConfigureTestServices(services =>
        {
            services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = SignTestAuthHandler.SchemeName;
                options.DefaultChallengeScheme = SignTestAuthHandler.SchemeName;
                options.DefaultScheme = SignTestAuthHandler.SchemeName;
            }).AddScheme<AuthenticationSchemeOptions, SignTestAuthHandler>(SignTestAuthHandler.SchemeName, _ => { });
        });
    }

    public HttpClient CreateRoleClient(params string[] roles)
    {
        var client = CreateClient();
        if (roles.Length > 0)
        {
            client.DefaultRequestHeaders.Add(SignTestAuthHandler.HeaderName, string.Join(",", roles));
        }
        return client;
    }

    public new void Dispose()
    {
        base.Dispose();
        SqliteConnection.ClearAllPools();
        if (File.Exists(_dbPath))
        {
            try { File.Delete(_dbPath); } catch { /* best-effort temp cleanup */ }
        }
    }
}

public sealed class SignTestAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "MiniSignRoleTest";
    public const string HeaderName = "X-Test-Roles";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(HeaderName, out var rawRoles) || string.IsNullOrWhiteSpace(rawRoles))
            return Task.FromResult(AuthenticateResult.NoResult());

        var roles = rawRoles.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var claims = new List<Claim>
        {
            new("sub", $"sign-{string.Join("-", roles)}"),
            new("name", "MiniSign E2E Operator"),
            new("email", "operator@minisign.vn")
        };
        foreach (var r in roles) claims.Add(new Claim("role", r));

        var identity = new ClaimsIdentity(claims, SchemeName, "name", "role");
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}

public sealed class DomainWorkflowE2ETests : IClassFixture<MiniSignE2EFactory>
{
    private readonly MiniSignE2EFactory _factory;

    public DomainWorkflowE2ETests(MiniSignE2EFactory factory)
    {
        _factory = factory;
    }

    [Theory]
    [InlineData("https://minisign.onrender.com", true)]
    [InlineData("https://trang-la.onrender.com", false)]
    public async Task Cors_with_cookie_accepts_only_the_app_itself(string origin, bool ok)
    {
        using var factory = new MiniSignE2EFactory();
        using var http = factory.CreateClient();
        using var req = new HttpRequestMessage(HttpMethod.Get, "/healthz");
        req.Headers.Add("Origin", origin);
        using var res = await http.SendAsync(req);
        Assert.Equal(ok, res.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task EnvelopePrepare_SequentialSigningOrder_OtpSignAndVerify_AuditCertPdf_And_Guest401()
    {
        // 1. Guest (unauthenticated, no API key) receives 401 on protected endpoints, 200 on health/public verify
        using var guest = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync("/api/v1/envelopes")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.PostAsJsonAsync("/api/v1/envelopes", new { docName = "Unauth.pdf", content = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync("/api/v1/export/sign.pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.PostAsJsonAsync("/api/v1/signgate/verify-batch", new { serials = Array.Empty<string>() })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.PostAsJsonAsync("/api/v1/usb-token/check-app", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync("/healthz")).StatusCode);

        // Khách không tự khai được vai trò: không có cookie phiên, vai trò vẫn là Guest
        var selfRole = await guest.PostAsJsonAsync("/api/v1/auth/workspace-session", new { role = "Admin" });
        Assert.False(selfRole.Headers.Contains("Set-Cookie"));
        Assert.DoesNotContain("Admin", await selfRole.Content.ReadAsStringAsync());

        // 2. Authenticated operator prepares multi-signer Draft envelope -> Publish -> Sequential Signing Order
        using var client = _factory.CreateRoleClient("Admin", "Lãnh đạo ký");

        var certs = await client.GetFromJsonAsync<List<JsonElement>>("/api/v1/certs");
        Assert.NotNull(certs);
        var usableCerts = certs.Where(c => c.GetProperty("usable").GetBoolean()).ToList();
        Assert.True(usableCerts.Count >= 2, "Expected at least 2 usable seeded certificates.");
        var cert1Id = usableCerts[0].GetProperty("id").GetInt32();
        var cert2Id = usableCerts[1].GetProperty("id").GetInt32();

        var createEnvResp = await client.PostAsJsonAsync("/api/v1/envelopes", new
        {
            docName = "HD_E2E_HopDongDichVu_2026.pdf",
            content = "Nội dung hợp đồng dịch vụ ký số E2E tuần tự 2 bước với OTP.",
            isDraft = true,
            category = "Hợp đồng",
            routingMode = "Sequential",
            slaHours = 48,
            signers = new[]
            {
                new { signerName = "Nguyễn Văn Một", signerEmail = "mot@minisign.vn", certificateId = cert1Id, roleName = "Trưởng phòng", authMethod = "EmailOTP" },
                new { signerName = "Trần Thị Hai", signerEmail = "hai@minisign.vn", certificateId = cert2Id, roleName = "Giám đốc", authMethod = "EmailOTP" }
            }
        });
        Assert.Equal(HttpStatusCode.OK, createEnvResp.StatusCode);
        var envId = (await createEnvResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        Assert.True(envId > 0);

        var draftEnv = await client.GetFromJsonAsync<JsonElement>($"/api/v1/envelopes/{envId}");
        Assert.Equal(0, draftEnv.GetProperty("status").GetInt32()); // Draft
        Assert.Equal(0, draftEnv.GetProperty("workflowStage").GetInt32()); // Draft

        // Publish Draft -> Pending / Sent
        var publishResp = await client.PostAsync($"/api/v1/envelopes/{envId}/publish", null);
        Assert.Equal(HttpStatusCode.OK, publishResp.StatusCode);

        var sentEnv = await client.GetFromJsonAsync<JsonElement>($"/api/v1/envelopes/{envId}");
        var envCode = sentEnv.GetProperty("code").GetString()!;
        var contentHash = sentEnv.GetProperty("contentHash").GetString()!;
        Assert.Equal(1, sentEnv.GetProperty("status").GetInt32()); // Pending
        Assert.Equal(1, sentEnv.GetProperty("workflowStage").GetInt32()); // Sent

        var signers = sentEnv.GetProperty("signers").EnumerateArray().ToList();
        Assert.Equal(2, signers.Count);
        var signer1Id = signers[0].GetProperty("id").GetInt32();
        var signer2Id = signers[1].GetProperty("id").GetInt32();
        Assert.Equal(1, signers[0].GetProperty("status").GetInt32()); // Pending
        Assert.Equal(0, signers[1].GetProperty("status").GetInt32()); // Waiting

        // 3. Sequential Signing Order guard: Signer 2 cannot sign while still Waiting
        var outOfOrderResp = await client.PostAsJsonAsync($"/api/v1/envelopes/{envId}/signers/{signer2Id}/sign", new
        {
            otp = "000000",
            authMode = "otp"
        });
        Assert.Equal(HttpStatusCode.BadRequest, outOfOrderResp.StatusCode);

        // 4. Step 1 OTP issue (no OTP leak in HTTP JSON) -> sign -> advances to Step 2
        var sendOtp1Resp = await client.PostAsync($"/api/v1/envelopes/{envId}/signers/{signer1Id}/send-otp", null);
        Assert.Equal(HttpStatusCode.OK, sendOtp1Resp.StatusCode);
        var sendOtp1Json = await sendOtp1Resp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(sendOtp1Json.TryGetProperty("otp", out _), "OTP must not be leaked in HTTP response.");

        string otp1;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            otp1 = (await db.EnvelopeSigners.AsNoTracking().FirstAsync(s => s.Id == signer1Id)).OtpCode;
        }

        var sign1Resp = await client.PostAsJsonAsync($"/api/v1/envelopes/{envId}/signers/{signer1Id}/sign", new
        {
            otp = otp1,
            authMode = "otp"
        });
        Assert.Equal(HttpStatusCode.OK, sign1Resp.StatusCode);

        var afterStep1 = await client.GetFromJsonAsync<JsonElement>($"/api/v1/envelopes/{envId}");
        Assert.Equal(2, afterStep1.GetProperty("workflowStage").GetInt32()); // Signer1Signed

        // 5. Step 2 OTP issue -> sign -> Envelope Completed
        var sendOtp2Resp = await client.PostAsync($"/api/v1/envelopes/{envId}/signers/{signer2Id}/send-otp", null);
        Assert.Equal(HttpStatusCode.OK, sendOtp2Resp.StatusCode);

        string otp2;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            otp2 = (await db.EnvelopeSigners.AsNoTracking().FirstAsync(s => s.Id == signer2Id)).OtpCode;
        }

        var sign2Resp = await client.PostAsJsonAsync($"/api/v1/envelopes/{envId}/signers/{signer2Id}/sign", new
        {
            otp = otp2,
            authMode = "otp"
        });
        Assert.Equal(HttpStatusCode.OK, sign2Resp.StatusCode);

        var completedEnv = await client.GetFromJsonAsync<JsonElement>($"/api/v1/envelopes/{envId}");
        Assert.Equal(2, completedEnv.GetProperty("status").GetInt32()); // Completed
        Assert.Equal(4, completedEnv.GetProperty("workflowStage").GetInt32()); // Completed

        // 6. Public Verify endpoint works anonymously and confirms valid completed envelope
        var publicVerifyResp = await guest.PostAsJsonAsync("/api/v1/public/verify", new
        {
            envelopeCode = envCode,
            documentHash = contentHash
        });
        Assert.Equal(HttpStatusCode.OK, publicVerifyResp.StatusCode);
        var verifyJson = await publicVerifyResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(verifyJson.GetProperty("valid").GetBoolean());

        // 7. Audit Certificate PDF & Sign Excel Export
        var certPdfResp = await client.GetAsync($"/api/v1/export/envelopes/{envId}/certificate.pdf");
        Assert.Equal(HttpStatusCode.OK, certPdfResp.StatusCode);
        Assert.Equal("application/pdf", certPdfResp.Content.Headers.ContentType?.MediaType);
        var pdfBytes = await certPdfResp.Content.ReadAsByteArrayAsync();
        Assert.True(pdfBytes.Length > 1000);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdfBytes, 0, 5));

        var xlsxResp = await client.GetAsync("/api/v1/export/sign.xlsx");
        Assert.Equal(HttpStatusCode.OK, xlsxResp.StatusCode);
        var xlsxBytes = await xlsxResp.Content.ReadAsByteArrayAsync();
        Assert.Equal((byte)'P', xlsxBytes[0]);
        Assert.Equal((byte)'K', xlsxBytes[1]);
        using var ms = new MemoryStream(xlsxBytes);
        using var wb = new XLWorkbook(ms);
        Assert.True(wb.Worksheets.Contains("Hồ sơ trình ký"));
    }
}
