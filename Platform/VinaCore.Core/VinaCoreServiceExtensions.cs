using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using VinaCore.Core.Consent;
using VinaCore.Core.Copilot;
using VinaCore.Core.Data;
using VinaCore.Core.Pdf;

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
            RequireConsentRecordForHistory = options.RequireConsentRecordForHistory
        });

        services.TryAddSingleton<VinaSeedCoordinator>();
        services.AddSingleton(sp => new VinaConsentStore(options.ConnectionString, options.SystemCode));

        services.AddHttpClient<VinaGeminiOpenAiClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(25);
        });

        services.AddSingleton(sp =>
        {
            var tools = sp.GetServices<IVinaCopilotTool>();
            var copilotOpts = sp.GetRequiredService<VinaCopilotOptions>();
            var llmClient = sp.GetRequiredService<VinaGeminiOpenAiClient>();
            var consentStore = sp.GetService<VinaConsentStore>();
            return new VinaCopilotEngine(options.ConnectionString, tools, copilotOpts, llmClient, consentStore);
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
