using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using MiniSign.Data;
using MiniSign.Models;
using MiniSign.Services;
using Serilog;
using VinaCore.Core;
using VinaCore.Core.Auth;

LowMemPdfWriter.EnsureFontResolver();
JwtSecurityTokenHandler.DefaultMapInboundClaims = false;
AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
FleetObs.ConfigureLogger("minisign");

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog();
builder.WebHost.UseUrls($"http://0.0.0.0:{Environment.GetEnvironmentVariable("PORT") ?? "8080"}");

var conn = Environment.GetEnvironmentVariable("CONNECTION_STRING")
    ?? builder.Configuration.GetConnectionString("DefaultConnection") ?? "Data Source=minisign.db";
var usePostgres = DbUtil.IsPostgres(conn);
builder.Services.AddDbContext<AppDbContext>(o =>
{
    if (usePostgres) o.UseNpgsql(DbUtil.ToNpgsql(conn));
    else o.UseSqlite(conn);
});
builder.Services.AddScoped<ITenantContext, TenantContext>();
builder.Services.AddScoped<ISignService, SignService>();
builder.Services.AddScoped<ISignGateAndUsbTokenService, SignGateAndUsbTokenService>();
builder.Services.AddScoped<ISignExportService, SignExportService>();
builder.Services.AddSingleton<StartupSeedState>();
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    o.KnownNetworks.Clear();
    o.KnownProxies.Clear();
});
builder.Services.AddFleetObs();
builder.Services.AddHttpClient();
var ssoAuthority = Environment.GetEnvironmentVariable("SSO_AUTHORITY") ?? "https://minisso.onrender.com";
var ssoClientSecret = Environment.GetEnvironmentVariable("SSO_CLIENT_SECRET") ?? "service-secret-demo";
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.Authority = ssoAuthority;
    o.RequireHttpsMetadata = ssoAuthority.StartsWith("https");
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidIssuer = ssoAuthority,
        ValidateAudience = false,
        ValidateLifetime = true,
        NameClaimType = "name",
        RoleClaimType = "role"
    };
    o.Events = new JwtBearerEvents
    {
        OnMessageReceived = ctx =>
        {
            if (string.IsNullOrEmpty(ctx.Token) && ctx.Request.Cookies.TryGetValue("vc_access_token", out var cookieToken))
                ctx.Token = cookieToken;
            return Task.CompletedTask;
        }
    };
});
builder.Services.AddAuthorization();
builder.Services.AddMiniSignVinaPlatform(conn);
builder.Services.AddControllers();

var app = builder.Build();
app.UseForwardedHeaders();

var seedState = app.Services.GetRequiredService<StartupSeedState>();
if (usePostgres && !app.Environment.IsEnvironment("Testing"))
{
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        _ = Task.Run(async () =>
        {
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    using var scope = app.Services.CreateScope();
                    await Seeder.SeedAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>());
                    seedState.MarkReady();
                    Log.Information("MiniSign PostgreSQL background seeding completed.");
                    break;
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "MiniSign PostgreSQL seeding attempt {Attempt} failed.", attempt);
                    if (attempt < 3) await Task.Delay(3000);
                    else seedState.MarkFailed(ex);
                }
            }
        });
    });
}
else
{
    using var scope = app.Services.CreateScope();
    await Seeder.SeedAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    seedState.MarkReady();
}

app.UseFleetObs();
FleetObs.ReportLicense(ssoAuthority, "minisign");

app.UseAuthentication();
app.UseAuthorization();

app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/api") && !ctx.Request.Path.StartsWithSegments("/api/auth"))
        await seedState.WaitReadyAsync(ctx.RequestAborted);
    await next();
});

app.MapGet("/api/whoami", (ClaimsPrincipal u) => Results.Ok(new
{
    app = "minisign",
    sub = u.FindFirst("sub")?.Value,
    name = u.Identity?.Name ?? u.FindFirst("name")?.Value,
    email = u.FindFirst("email")?.Value,
    tenant = u.FindFirst("tenant")?.Value,
    roles = u.FindAll("role").Select(c => c.Value)
})).RequireAuthorization();

app.MapVinaSsoAuthEndpoints(o =>
{
    o.Authority = ssoAuthority;
    o.LegacyPasswordClientSecret = ssoClientSecret;
});

app.Use(async (ctx, next) =>
{
    var key = ctx.Request.Headers["X-Api-Key"].FirstOrDefault();
    if (string.IsNullOrWhiteSpace(key)) ctx.Request.Cookies.TryGetValue(TenantContext.CookieName, out key);
    if (!string.IsNullOrWhiteSpace(key))
    {
        using var lookup = app.Services.CreateScope();
        var ldb = lookup.ServiceProvider.GetRequiredService<AppDbContext>();
        var org = await ldb.Orgs.FirstOrDefaultAsync(o => o.ApiKey == key && o.IsActive);
        if (org != null) ctx.RequestServices.GetRequiredService<ITenantContext>().OrgId = org.Id;
    }
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/healthz", () => Results.Ok(new { status = "ok", seeded = seedState.IsReady }));
app.MapGet("/api/summary", async (ISignService svc) =>
{
    var d = await svc.DashboardAsync();
    return Results.Ok(new { certs = d.Certs, active = d.Active, signs = d.Signs });
});

// API ký: cần X-Api-Key (tenant) — chọn chứng thư theo id.
app.MapPost("/api/sign", async (SignDto dto, ISignService svc) =>
{
    var r = await svc.SignAsync(dto.CertId, dto.DocName ?? "document", dto.Content ?? "");
    return r.ok ? Results.Ok(new { hash = r.hash, signature = r.signature, serial = r.serial, algo = r.algo })
                : Results.BadRequest(new { error = r.msg });
});

// API verify: công khai (theo serial, xuyên tenant).
app.MapPost("/api/verify", async (VerifyDto dto, ISignService svc) =>
{
    var r = await svc.VerifyAsync(dto.Serial ?? "", dto.Content ?? "", dto.Signature ?? "");
    return Results.Ok(new { valid = r.valid, msg = r.msg, subject = r.subject, serial = r.serial, signedAt = r.signedAt, verdictCode = r.verdictCode });
});

app.MapPost("/api/orgs/register", async (RegisterOrgDto dto, AppDbContext db) =>
{
    if (string.IsNullOrWhiteSpace(dto.Name)) return Results.BadRequest(new { error = "Cần Name." });
    var org = new Org
    {
        Code = "ORG-" + Guid.NewGuid().ToString("N")[..4].ToUpperInvariant(),
        Name = dto.Name.Trim(),
        ApiKey = "sign_" + Guid.NewGuid().ToString("N")
    };
    db.Orgs.Add(org);
    await db.SaveChangesAsync();
    return Results.Ok(new { orgId = org.Id, apiKey = org.ApiKey });
});

// Import chứng thư số đại diện cho nhiều đối tác (subject = tên đại lý, mỗi cert sinh RSA keypair thật)
app.MapPost("/api/import/certs", async (List<ImportCertDto> rows, ISignService svc, AppDbContext db, ITenantContext tc) =>
{
    if (rows == null || rows.Count == 0) return Results.BadRequest(new { error = "Không có dữ liệu." });
    int added = 0, skipped = 0;
    var orgId = tc.OrgId;
    var existSubjects = db.Certificates.Where(c => c.OrgId == orgId).Select(c => c.Subject).ToHashSet();
    foreach (var row in rows)
    {
        if (string.IsNullOrWhiteSpace(row.Subject)) { skipped++; continue; }
        var subj = row.Subject.Trim();
        if (existSubjects.Contains(subj)) { skipped++; continue; }
        var (ok, _, _) = await svc.CreateCertAsync(subj, row.Years > 0 ? row.Years : 3);
        if (ok) { existSubjects.Add(subj); added++; } else skipped++;
    }
    return Results.Ok(new { added, skipped, total = added + skipped });
});

app.MapPost("/api/v1/auth/workspace-session", (
    SignWorkspaceReq req,
    HttpContext http,
    IDataProtectionProvider dp) =>
{
    var role = string.IsNullOrWhiteSpace(req.Role) ? "Lãnh đạo ký" : req.Role.Trim();
    var userId = string.IsNullOrWhiteSpace(req.UserId) ? $"sign-{role.ToLowerInvariant().Replace(" ", "-")}" : req.UserId.Trim();
    var fullName = string.IsNullOrWhiteSpace(req.FullName) ? $"Cán bộ {role}" : req.FullName.Trim();
    var token = SignCopilotPlatformExtensions.ProtectSessionCookie(dp, userId, req.Email, fullName, role);
    http.Response.Cookies.Append(SignCopilotPlatformExtensions.SessionCookieName, token, new CookieOptions
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Secure = http.Request.IsHttps,
        Path = "/",
        Expires = DateTimeOffset.UtcNow.AddHours(12)
    });
    return Results.Ok(new { ok = true, userId, fullName, role, roles = SignCopilotPlatformExtensions.MapRole(role) });
});

app.MapControllers();
app.UseVinaCorePlatform();
app.MapFallbackToFile("index.html");
app.Run();

record SignDto(int CertId, string? DocName, string? Content);
record VerifyDto(string? Serial, string? Content, string? Signature);
record RegisterOrgDto(string Name);
record ImportCertDto(string? Subject, int Years);
record SignWorkspaceReq(string? UserId, string? Email, string? FullName, string? Role);

sealed class StartupSeedState
{
    private readonly TaskCompletionSource _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool IsReady { get; private set; }
    public void MarkReady() { IsReady = true; _tcs.TrySetResult(); }
    public void MarkFailed(Exception ex) { _tcs.TrySetException(ex); }
    public async Task WaitReadyAsync(CancellationToken ct)
    {
        if (IsReady) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        await _tcs.Task.WaitAsync(cts.Token);
    }
}
