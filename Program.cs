using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using MiniSign.Data;
using MiniSign.Endpoints;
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
builder.Services.AddScoped<ISigningOrderService, SigningOrderService>();
builder.Services.AddScoped<ISignGateAndUsbTokenService, SignGateAndUsbTokenService>();
builder.Services.AddScoped<ISignExportService, SignExportService>();
builder.Services.AddHostedService<SignerReminderWorker>();
builder.Services.AddSingleton<StartupSeedState>();
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    o.KnownNetworks.Clear();
    o.KnownProxies.Clear();
});
builder.Services.AddFleetObs();
builder.Services.AddHttpClient();
var ssoAuthority = Environment.GetEnvironmentVariable("SSO_AUTHORITY") ?? "https://minisso-pw2f.onrender.com";
var ssoClientSecret = Environment.GetEnvironmentVariable("SSO_CLIENT_SECRET") ?? string.Empty;

static bool IsAllowedOrigin(string origin)
{
    if (!Uri.TryCreate(origin, UriKind.Absolute, out var u)) return false;
    var h = u.Host;
    return h == "localhost" || h == "127.0.0.1"
        || h.EndsWith(".onrender.com", StringComparison.OrdinalIgnoreCase);
}
builder.Services.AddCors(c => c.AddDefaultPolicy(p => p
    .SetIsOriginAllowed(IsAllowedOrigin)
    .AllowAnyHeader().AllowAnyMethod().AllowCredentials()));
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
const string ApiKeyItem = "MiniSign.ApiKeyValid";
var gatePolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
    .AddRequirements(new GateRequirement()).Build();
builder.Services.AddAuthorization(o =>
{
    o.FallbackPolicy = gatePolicy;
    o.DefaultPolicy = gatePolicy;
});
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, GateHandler>();
builder.Services.AddMiniSignVinaPlatform(conn);
builder.Services.AddControllers(o =>
{
    o.Filters.Add(new Microsoft.AspNetCore.Mvc.Authorization.AuthorizeFilter(gatePolicy));
});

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

app.UseCors();
app.UseVinaSsoSilentRefresh();
app.UseAuthentication();

// XĂ¡c thá»±c X-Api-Key / cookie tenant TRÆ¯á»C UseAuthorization Ä‘á»ƒ FallbackPolicy nhĂ¬n tháº¥y.
app.Use(async (ctx, next) =>
{
    var key = ctx.Request.Headers["X-Api-Key"].FirstOrDefault();
    if (string.IsNullOrWhiteSpace(key)) ctx.Request.Cookies.TryGetValue(TenantContext.CookieName, out key);
    if (!string.IsNullOrWhiteSpace(key) && (ctx.Request.Path.StartsWithSegments("/api")
        || ctx.Request.Path.StartsWithSegments("/SignGate")
        || ctx.Request.Path.StartsWithSegments("/Signature")))
    {
        await seedState.WaitReadyAsync(ctx.RequestAborted);
        using var lookup = app.Services.CreateScope();
        var ldb = lookup.ServiceProvider.GetRequiredService<AppDbContext>();
        var org = await ldb.Orgs.FirstOrDefaultAsync(o => o.ApiKey == key && o.IsActive);
        if (org != null)
        {
            ctx.RequestServices.GetRequiredService<ITenantContext>().OrgId = org.Id;
            ctx.Items[ApiKeyItem] = true;
        }
    }
    await next();
});
app.UseAuthorization();

app.Use(async (ctx, next) =>
{
    if ((ctx.Request.Path.StartsWithSegments("/api") && !ctx.Request.Path.StartsWithSegments("/api/auth"))
        || ctx.Request.Path.StartsWithSegments("/SignGate")
        || ctx.Request.Path.StartsWithSegments("/Signature"))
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

app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/healthz", () => Results.Ok(new { status = "ok", seeded = seedState.IsReady })).AllowAnonymous();
app.MapGet("/health", () => Results.Ok(new { status = "ok", seeded = seedState.IsReady })).AllowAnonymous();
app.MapGet("/api/summary", async (ISignService svc) =>
{
    var d = await svc.DashboardAsync();
    return Results.Ok(new { certs = d.Certs, active = d.Active, signs = d.Signs });
});

// API kĂ½: cáº§n X-Api-Key (tenant) â€” chá»n chá»©ng thÆ° theo id.
app.MapPost("/api/sign", async (SignDto dto, ISignService svc) =>
{
    var r = await svc.SignAsync(dto.CertId, dto.DocName ?? "document", dto.Content ?? "");
    return r.ok ? Results.Ok(new { hash = r.hash, signature = r.signature, serial = r.serial, algo = r.algo })
                : Results.BadRequest(new { error = r.msg });
});

// API verify: cĂ´ng khai (theo serial, xuyĂªn tenant).
app.MapPost("/api/verify", async (VerifyDto dto, ISignService svc) =>
{
    var r = await svc.VerifyAsync(dto.Serial ?? "", dto.Content ?? "", dto.Signature ?? "");
    return Results.Ok(new { valid = r.valid, msg = r.msg, subject = r.subject, serial = r.serial, signedAt = r.signedAt, verdictCode = r.verdictCode });
});

app.MapPost("/api/orgs/register", async (RegisterOrgDto dto, AppDbContext db) =>
{
    if (string.IsNullOrWhiteSpace(dto.Name)) return Results.BadRequest(new { error = "Cáº§n Name." });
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

// Import chá»©ng thÆ° sá»‘ Ä‘áº¡i diá»‡n cho nhiá»u Ä‘á»‘i tĂ¡c (subject = tĂªn Ä‘áº¡i lĂ½, má»—i cert sinh RSA keypair tháº­t)
app.MapPost("/api/import/certs", async (List<ImportCertDto> rows, ISignService svc, AppDbContext db, ITenantContext tc) =>
{
    if (rows == null || rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dá»¯ liá»‡u." });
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
    // Ngoài Development không cho tự khai vai trò: chỉ trả vai trò thật của phiên SSO.
    if (!app.Environment.IsDevelopment())
    {
        var actor = SignCopilotPlatformExtensions.ResolveActor(http);
        return Results.Ok(new { ok = true, userId = actor.UserId, fullName = actor.FullName, roles = actor.Roles });
    }
    var role = string.IsNullOrWhiteSpace(req.Role) ? "LĂ£nh Ä‘áº¡o kĂ½" : req.Role.Trim();
    var userId = string.IsNullOrWhiteSpace(req.UserId) ? $"sign-{role.ToLowerInvariant().Replace(" ", "-")}" : req.UserId.Trim();
    var fullName = string.IsNullOrWhiteSpace(req.FullName) ? $"CĂ¡n bá»™ {role}" : req.FullName.Trim();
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
app.MapWebhookDlqEndpoints();
app.MapVisualLtvSignEndpoints();
app.UseVinaCorePlatform();
app.MapFallbackToFile("index.html").AllowAnonymous();
app.Run();

sealed class GateRequirement : Microsoft.AspNetCore.Authorization.IAuthorizationRequirement { }

sealed class GateHandler(IHttpContextAccessor accessor)
    : Microsoft.AspNetCore.Authorization.AuthorizationHandler<GateRequirement>
{
    protected override Task HandleRequirementAsync(
        Microsoft.AspNetCore.Authorization.AuthorizationHandlerContext context, GateRequirement requirement)
    {
        var http = accessor.HttpContext;
        if (context.User.Identity?.IsAuthenticated == true) { context.Succeed(requirement); return Task.CompletedTask; }
        if (http != null)
        {
            var p = http.Request.Path;
            var isProtectedNonApi = p.StartsWithSegments("/SignGate") || p.StartsWithSegments("/Signature");
            var anon = p.StartsWithSegments("/health") || p.StartsWithSegments("/healthz")
                || (!p.StartsWithSegments("/api") && !isProtectedNonApi)
                || p.StartsWithSegments("/api/auth") || p.StartsWithSegments("/api/v1/auth")
                || p.StartsWithSegments("/api/v1/consent") || p.StartsWithSegments("/api/v1/copilot")
                || p.StartsWithSegments("/api/verify") || p.StartsWithSegments("/api/v1/public")
                || p.StartsWithSegments("/api/v1/export/verify-report.pdf");
            if (anon || http.Items[ "MiniSign.ApiKeyValid" ] is true) context.Succeed(requirement);
        }
        return Task.CompletedTask;
    }
}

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

public partial class Program { }
