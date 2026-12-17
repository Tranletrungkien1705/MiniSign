// [Polytail-Compacted] Delegated to VinaCore.Core.Observability.VinaFleetObs
using System.Text.Json;
using Serilog;
using Serilog.Context;
using Serilog.Events;
using Serilog.Sinks.OpenSearch;
using StackExchange.Redis;
using VinaCore.Core.Observability;

namespace MiniSign.Services;

public sealed class CorrelationMiddleware(RequestDelegate next)
{
    public const string Header = VinaFleetObs.CorrelationIdHeader;
    public async Task Invoke(HttpContext ctx)
    {
        var cid = VinaFleetObs.ResolveCorrelationId(ctx);
        ctx.Response.Headers[Header] = cid; ctx.Items[Header] = cid;
        using (LogContext.PushProperty("CorrelationId", cid)) await next(ctx);
    }
}

public interface ICache
{
    bool Enabled { get; }
    Task<T?> GetAsync<T>(string key);
    Task SetAsync<T>(string key, T value, TimeSpan ttl);
    Task RemoveByPrefixAsync(string prefix);
}

public sealed class RedisCache : ICache
{
    private readonly IConnectionMultiplexer? _mux;
    private readonly ILogger<RedisCache> _log;
    public bool Enabled => _mux is { IsConnected: true };
    public RedisCache(IConfiguration cfg, ILogger<RedisCache> log)
    {
        _log = log;
        var url = Environment.GetEnvironmentVariable("REDIS_URL") ?? cfg["REDIS_URL"];
        if (string.IsNullOrWhiteSpace(url)) return;
        try { var o = ConfigurationOptions.Parse(VinaFleetObs.ParseRedisConnectionString(url)); o.AbortOnConnectFail = false; o.ConnectTimeout = 5000; _mux = ConnectionMultiplexer.Connect(o); }
        catch (Exception ex) { log.LogWarning(ex, "Redis connect failed: {Message}", ex.Message); }
    }
    public async Task<T?> GetAsync<T>(string key) { if (!Enabled) return default; try { var v = await _mux!.GetDatabase().StringGetAsync(key); return v.HasValue ? JsonSerializer.Deserialize<T>(v!) : default; } catch (Exception ex) { _log.LogDebug(ex, "Redis GET failed: {Key}", key); return default; } }
    public async Task SetAsync<T>(string key, T value, TimeSpan ttl) { if (!Enabled) return; try { await _mux!.GetDatabase().StringSetAsync(key, JsonSerializer.Serialize(value), ttl); } catch (Exception ex) { _log.LogDebug(ex, "Redis SET failed: {Key}", key); } }
    public async Task RemoveByPrefixAsync(string prefix) { if (!Enabled) return; try { foreach (var ep in _mux!.GetEndPoints()) foreach (var k in _mux.GetServer(ep).Keys(pattern: prefix + "*")) await _mux.GetDatabase().KeyDeleteAsync(k); } catch (Exception ex) { _log.LogDebug(ex, "Redis DEL prefix failed: {Prefix}", prefix); } }
}

public static class FleetObs
{
    public static void ConfigureLogger(string app)
    {
        var url = Environment.GetEnvironmentVariable("ELASTIC_URL");
        var cfg = new LoggerConfiguration().MinimumLevel.Information().MinimumLevel.Override("Microsoft", LogEventLevel.Warning).MinimumLevel.Override("System", LogEventLevel.Warning).Enrich.FromLogContext().Enrich.WithProperty("app", app)
            .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] ({CorrelationId}) {Message:lj}{NewLine}{Exception}");
        if (!string.IsNullOrWhiteSpace(url))
            cfg = cfg.WriteTo.OpenSearch(new OpenSearchSinkOptions(new Uri(url)) { AutoRegisterTemplate = false, IndexFormat = "fleet-events-{0:yyyy.MM.dd}", BatchPostingLimit = 20, Period = TimeSpan.FromSeconds(3), ModifyConnectionSettings = c => string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ELASTIC_USER")) ? c : c.BasicAuthentication(Environment.GetEnvironmentVariable("ELASTIC_USER"), Environment.GetEnvironmentVariable("ELASTIC_PASS")) });
        Log.Logger = cfg.CreateLogger();
    }
    public static void AddFleetObs(this IServiceCollection s) { s.AddVinaFleetObs(); s.AddSingleton<ICache, RedisCache>(); s.AddEndpointsApiExplorer(); s.AddSwaggerGen(); }
    public static void UseFleetObs(this WebApplication app) { app.UseMiddleware<CorrelationMiddleware>(); app.UseSerilogRequestLogging(o => o.GetLevel = (ctx, _, ex) => VinaFleetObs.ClassifyRequestLevel(ctx, ex) switch { LogLevel.Error => LogEventLevel.Error, LogLevel.Trace => LogEventLevel.Verbose, _ => LogEventLevel.Information }); app.UseSwagger(); app.UseSwaggerUI(c => c.RoutePrefix = "swagger"); }
    public static void ReportLicense(string ssoAuthority, string appSlug) => VinaFleetObs.ReportLicense(ssoAuthority, appSlug);
}
