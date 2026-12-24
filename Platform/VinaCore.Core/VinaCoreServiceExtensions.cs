using System.IO.Compression;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using VinaCore.Core.Auth;
using VinaCore.Core.Consent;
using VinaCore.Core.Copilot;
using VinaCore.Core.Data;
using VinaCore.Core.Media;
using VinaCore.Core.Mesh;
using VinaCore.Core.Pdf;
using VinaCore.Core.SavedViews;
using VinaCore.Core.Security;

namespace VinaCore.Core;

public sealed class VinaCoreOptions
{
    public string ConnectionString { get; set; } = "Data Source=vinacore_platform.db";
    public string SystemCode { get; set; } = "VinaCore";
    public VinaCopilotPersona Persona { get; set; } = new();
    public string? AiProvider { get; set; }
    public string? GeminiApiKey { get; set; }
    public string? GeminiModel { get; set; }
    public string? OpenAiApiKey { get; set; }
    public string? OpenAiModel { get; set; }
    public TimeSpan PendingActionTtl { get; set; } = TimeSpan.FromMinutes(15);
    public bool RequireConsentRecordForHistory { get; set; } = true;
    public bool RequireAuthenticatedUserForCopilot { get; set; } = true;
    public int CopilotRateLimitMaxRequests { get; set; } = 40;
    public int CopilotRateLimitWindowSeconds { get; set; } = 60;
    public bool EnableResponseCompression { get; set; } = true;
    public bool EnableSecurityHeaders { get; set; } = true;
    public bool EnableSafeExceptionHandler { get; set; } = true;
    public VinaEdgeShieldOptions EdgeShield { get; set; } = new();
    public Func<HttpContext, CopilotActorContext>? ResolveActor { get; set; }
    public string? MediaStorageDir { get; set; }
    /// <summary>Tệp trong kho chỉ mở được khi đã đăng nhập đúng tổ chức. Tắt cho web công khai cần hiện ảnh cho khách.</summary>
    public bool RequireLoginForMediaFiles { get; set; }
    /// <summary>Tổ chức sở hữu tệp tải lên; mặc định là claim tenant của phiên.</summary>
    public Func<HttpContext, string?>? ResolveMediaOrg { get; set; }
    /// <summary>Ai được đổi ảnh gắn với bản ghi có khóa cho trước; mặc định mọi người đã đăng nhập.</summary>
    public Func<HttpContext, string, bool, bool>? CanAccessMediaBundle { get; set; }
    /// <summary>
    /// Lệnh POST chỉ tính toán, không ghi dữ liệu, mà vai chỉ xem được gọi. Khai nguyên đường dẫn, {id} thay cho một đoạn bất kỳ:
    /// "/api/v1/automation-rules/{id}/dry-run". Phải đọc thân hàm trước khi khai.
    /// </summary>
    public IReadOnlyCollection<string> ReadOnlyPostPaths { get; set; } = [];
    /// <summary>
    /// Phiên này đã chứng minh sở hữu email chưa (mã gửi qua email, đăng nhập Google). Mặc định là chưa.
    /// Không đọc claim email_verified: MiniSSO luôn ghi "true" dù chưa hề xác minh.
    /// </summary>
    public Func<HttpContext, bool>? IsEmailVerified { get; set; }
}

public static class VinaCoreServiceExtensions
{
    private const string ResponseCompressionRegisteredPropKey = "__VinaCore.ResponseCompressionMiddleware";
    private const string FaviconMiddlewareRegisteredPropKey = "__VinaCore.FaviconMiddleware";
    private const string DefaultFaviconSvg =
        "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 32 32\">" +
        "<rect width=\"32\" height=\"32\" rx=\"8\" fill=\"#00703c\"/>" +
        "<text x=\"16\" y=\"21\" text-anchor=\"middle\" font-size=\"17\" font-weight=\"700\" fill=\"#ffffff\" font-family=\"system-ui,sans-serif\">V</text>" +
        "</svg>";

    private static readonly string[] ExtraCompressedMimeTypes =
    [
        "application/json",
        "application/xml",
        "text/xml",
        "image/svg+xml",
        "application/javascript",
        "text/plain"
    ];

    public static IServiceCollection AddVinaCorePlatform(
        this IServiceCollection services,
        Action<VinaCoreOptions>? configure = null)
    {
        var options = new VinaCoreOptions();
        configure?.Invoke(options);

        VinaUnicodeFontResolver.EnsureRegistered();

        services.AddSingleton(options);

        // Universal Brotli + Gzip response compression (idempotent: skip if app already registered its own)
        if (options.EnableResponseCompression &&
            !services.Any(d => d.ServiceType == typeof(IResponseCompressionProvider)))
        {
            services.AddResponseCompression(rc =>
            {
                rc.EnableForHttps = true;
                rc.Providers.Add<BrotliCompressionProvider>();
                rc.Providers.Add<GzipCompressionProvider>();
                rc.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(ExtraCompressedMimeTypes);
            });
            services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
            services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
        }

        // Universal early pipeline: OWASP Security Headers + Safe /api/* Exception Guard + Response Compression
        services.TryAddEnumerable(ServiceDescriptor.Transient<IStartupFilter, VinaCorePlatformPipelineStartupFilter>());

        if (!string.Equals(options.SystemCode, "MiniSSO", StringComparison.OrdinalIgnoreCase))
        {
            services.TryAddEnumerable(ServiceDescriptor.Transient<IStartupFilter, VinaSsoGlobalRevocationStartupFilter>());
        }
        services.AddSingleton(options.EdgeShield);
        services.AddSingleton(sp => new VinaPayloadShield(options.EdgeShield));
        services.AddSingleton(new VinaCopilotEthicalGuard(options.CopilotRateLimitMaxRequests, options.CopilotRateLimitWindowSeconds));
        services.AddSingleton(new VinaCopilotOptions
        {
            SystemCode = options.SystemCode,
            Persona = options.Persona with { SystemCode = options.SystemCode },
            AiProvider = options.AiProvider,
            GeminiApiKey = options.GeminiApiKey,
            GeminiModel = options.GeminiModel,
            OpenAiApiKey = options.OpenAiApiKey,
            OpenAiModel = options.OpenAiModel,
            PendingActionTtl = options.PendingActionTtl,
            RequireConsentRecordForHistory = options.RequireConsentRecordForHistory,
            RequireAuthenticatedUser = options.RequireAuthenticatedUserForCopilot,
            RateLimitMaxRequests = options.CopilotRateLimitMaxRequests,
            RateLimitWindowSeconds = options.CopilotRateLimitWindowSeconds
        });

        services.TryAddSingleton<VinaSeedCoordinator>();
        services.AddSingleton(sp => new VinaConsentStore(options.ConnectionString, options.SystemCode));
        services.AddSingleton(sp => new VinaSavedViewStore(options.ConnectionString, options.SystemCode));
        services.TryAddSingleton(_ => new VinaMediaVaultStore(options.MediaStorageDir, options.SystemCode, options.ConnectionString));
        services.TryAddSingleton(_ => new VinaEventMeshStore(options.SystemCode, options.ConnectionString));
        services.AddHostedService<VinaMeshRetryService>();

        // Cookieless, redirect-disabled HttpClient for Cross-App Live HMAC Event Mesh & MiniGeo lookup
        services.AddHttpClient(VinaEventMeshHeaders.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(10);
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false
        });

        services.AddHttpClient<VinaGeminiOpenAiClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(25);
        });

        // Stateless cookieless HttpClient for server-to-server MiniSSO calls (never share minisso.sid cookies across different users!)
        services.AddHttpClient("VinaSsoAuth", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false
        });

        // Token-bound loopback HTTP client for Universal All-API Copilot (no auto-redirect, raw Cookie/Auth header forwarding)
        services.AddHttpClient(VinaDynamicApiExecutor.LoopbackClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false
        });

        services.TryAddSingleton<VinaApiCatalogDiscoveryService>();

        services.AddSingleton(sp =>
        {
            var tools = sp.GetServices<IVinaCopilotTool>();
            var copilotOpts = sp.GetRequiredService<VinaCopilotOptions>();
            var llmClient = sp.GetRequiredService<VinaGeminiOpenAiClient>();
            var consentStore = sp.GetService<VinaConsentStore>();
            var guard = sp.GetRequiredService<VinaCopilotEthicalGuard>();
            var apiCatalog = sp.GetService<VinaApiCatalogDiscoveryService>();
            var httpFactory = sp.GetService<IHttpClientFactory>();
            return new VinaCopilotEngine(options.ConnectionString, tools, copilotOpts, llmClient, consentStore, guard, apiCatalog, httpFactory);
        });

        return services;
    }

    public static IApplicationBuilder UseVinaResponseCompression(this IApplicationBuilder app)
    {
        if (app.ApplicationServices.GetService<IResponseCompressionProvider>() is not null &&
            app.Properties.TryAdd(ResponseCompressionRegisteredPropKey, true))
        {
            app.UseResponseCompression();
        }

        return app;
    }

    internal static void ApplyPlatformMiddleware(IApplicationBuilder app, VinaCoreOptions? options)
    {
        if (app.Properties.TryAdd(FaviconMiddlewareRegisteredPropKey, true))
        {
            app.Use(async (ctx, next) =>
            {
                if (ctx.Request.Path.Equals("/favicon.ico", StringComparison.OrdinalIgnoreCase) &&
                    (HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method)))
                {
                    var env = ctx.RequestServices.GetService<IWebHostEnvironment>();
                    var webRoot = env?.WebRootPath ?? Path.Combine(AppContext.BaseDirectory, "wwwroot");
                    var icoPath = Path.Combine(webRoot, "favicon.ico");
                    if (!File.Exists(icoPath))
                    {
                        ctx.Response.StatusCode = StatusCodes.Status200OK;
                        ctx.Response.ContentType = "image/svg+xml";
                        ctx.Response.Headers.CacheControl = "public, max-age=86400";
                        if (HttpMethods.IsGet(ctx.Request.Method))
                        {
                            await ctx.Response.WriteAsync(DefaultFaviconSvg);
                        }
                        return;
                    }
                }
                await next();
            });
        }

        if (options?.EnableSecurityHeaders ?? true)
        {
            app.UseVinaSecurityHeaders();
        }

        if (options?.EnableSafeExceptionHandler ?? true)
        {
            app.UseVinaSafeExceptionHandler();
        }

        if (options?.EnableResponseCompression ?? true)
        {
            app.UseVinaResponseCompression();
        }
    }

    public static IEndpointRouteBuilder UseVinaCorePlatform(
        this IEndpointRouteBuilder app,
        string consentPrefix = "/api/v1/consent",
        string copilotPrefix = "/api/v1/copilot",
        string savedViewsPrefix = "/api/v1/saved-views",
        string mediaPrefix = "/api/v1/vina-media",
        string meshPrefix = "/api/v1/mesh")
    {
        var options = app.ServiceProvider.GetService<VinaCoreOptions>();
        if (app is IApplicationBuilder appBuilder)
        {
            ApplyPlatformMiddleware(appBuilder, options);
        }

        app.MapVinaConsentEndpoints(consentPrefix);
        app.MapVinaEventMesh(meshPrefix);
        app.MapVinaCopilotEndpoints(copilotPrefix, options?.ResolveActor);
        app.MapVinaSavedViews(savedViewsPrefix);
        app.MapVinaMediaVault(mediaPrefix);
        if (options?.SystemCode is not ("MiniSSO" or "MiniCopilotHub" or "MiniNotify" or "MiniCSKH"))
        {
            app.MapGet("/api/v1/notifications/feed", () => Results.Ok(new
            {
                items = Array.Empty<object>(),
                unreadCount = 0,
                available = false, // app chưa có nguồn thông báo: giao diện ẩn chuông
                source = options?.SystemCode ?? "app"
            })).AllowAnonymous();
        }
        return app;
    }
}

internal sealed class VinaCorePlatformPipelineStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        var options = app.ApplicationServices.GetService<VinaCoreOptions>();
        VinaCoreServiceExtensions.ApplyPlatformMiddleware(app, options);
        next(app);
    };
}

internal sealed class VinaSsoGlobalRevocationStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.UseVinaSsoSilentRefresh();
        next(app);
    };
}
