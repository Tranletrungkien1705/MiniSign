using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using VinaCore.Core.Auth;
using VinaCore.Core.Consent;
using VinaCore.Core.Copilot;
using VinaCore.Core.Data;
using VinaCore.Core.Pdf;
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
    public VinaEdgeShieldOptions EdgeShield { get; set; } = new();
    public Func<HttpContext, CopilotActorContext>? ResolveActor { get; set; }
}

public static class VinaCoreServiceExtensions
{
    public static IServiceCollection AddVinaCorePlatform(
        this IServiceCollection services,
        Action<VinaCoreOptions>? configure = null)
    {
        var options = new VinaCoreOptions();
        configure?.Invoke(options);

        VinaUnicodeFontResolver.EnsureRegistered();

        services.AddSingleton(options);
        if (!string.Equals(options.SystemCode, "MiniSSO", StringComparison.OrdinalIgnoreCase))
        {
            services.AddTransient<IStartupFilter, VinaSsoGlobalRevocationStartupFilter>();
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

    public static IEndpointRouteBuilder UseVinaCorePlatform(
        this IEndpointRouteBuilder app,
        string consentPrefix = "/api/v1/consent",
        string copilotPrefix = "/api/v1/copilot")
    {
        var options = app.ServiceProvider.GetService<VinaCoreOptions>();
        app.MapVinaConsentEndpoints(consentPrefix);
        app.MapVinaCopilotEndpoints(copilotPrefix, options?.ResolveActor);
        return app;
    }
}

internal sealed class VinaSsoGlobalRevocationStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.UseVinaSsoSilentRefresh();
        next(app);
    };
}
