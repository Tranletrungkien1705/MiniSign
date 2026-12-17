using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace VinaCore.Core.Observability;

/// <summary>
/// Canonical fleet cache abstraction matching the VinaCore 40-app <c>ICache</c> contract.
/// Apps using Redis can implement this interface (or delegate URL parsing to <see cref="VinaFleetObs.ParseRedisConnectionString"/>).
/// </summary>
public interface IVinaCache
{
    bool Enabled { get; }
    Task<T?> GetAsync<T>(string key);
    Task SetAsync<T>(string key, T value, TimeSpan ttl);
    Task RemoveAsync(string key);
    Task RemoveByPrefixAsync(string prefix);
}

/// <summary>
/// Thread-safe in-memory fallback implementation of <see cref="IVinaCache"/> for local dev/tests or when Redis is disabled.
/// </summary>
public sealed class VinaMemoryCache : IVinaCache
{
    private readonly ConcurrentDictionary<string, CacheEntry> _entries = new(StringComparer.Ordinal);
    private sealed record CacheEntry(string Json, DateTimeOffset ExpiresAtUtc);

    public bool Enabled => true;

    public Task<T?> GetAsync<T>(string key)
    {
        if (string.IsNullOrEmpty(key) || !_entries.TryGetValue(key, out var entry))
        {
            return Task.FromResult<T?>(default);
        }

        if (entry.ExpiresAtUtc <= DateTimeOffset.UtcNow)
        {
            _entries.TryRemove(key, out _);
            return Task.FromResult<T?>(default);
        }

        try
        {
            return Task.FromResult(JsonSerializer.Deserialize<T>(entry.Json));
        }
        catch (JsonException)
        {
            _entries.TryRemove(key, out _);
            return Task.FromResult<T?>(default);
        }
    }

    public Task SetAsync<T>(string key, T value, TimeSpan ttl)
    {
        if (string.IsNullOrEmpty(key) || ttl <= TimeSpan.Zero)
        {
            return Task.CompletedTask;
        }

        var json = JsonSerializer.Serialize(value);
        _entries[key] = new CacheEntry(json, DateTimeOffset.UtcNow.Add(ttl));
        return Task.CompletedTask;
    }

    public Task RemoveAsync(string key)
    {
        if (!string.IsNullOrEmpty(key))
        {
            _entries.TryRemove(key, out _);
        }
        return Task.CompletedTask;
    }

    public Task RemoveByPrefixAsync(string prefix)
    {
        if (string.IsNullOrEmpty(prefix))
        {
            return Task.CompletedTask;
        }

        foreach (var key in _entries.Keys)
        {
            if (key.StartsWith(prefix, StringComparison.Ordinal))
            {
                _entries.TryRemove(key, out _);
            }
        }
        return Task.CompletedTask;
    }
}

public sealed record VinaRouteMetricSnapshot(
    string RouteKey,
    long RequestCount,
    long ErrorCount,
    double AvgLatencyMs,
    double MaxLatencyMs);

public sealed record VinaFleetObsSnapshot(
    string AppName,
    DateTimeOffset StartedAtUtc,
    double UptimeSeconds,
    long TotalRequests,
    long InFlightRequests,
    long SuccessCount,
    long ClientErrorCount,
    long ServerErrorCount,
    long ExceptionCount,
    double AvgLatencyMs,
    double P50LatencyMs,
    double P95LatencyMs,
    double P99LatencyMs,
    double MaxLatencyMs,
    IReadOnlyList<VinaRouteMetricSnapshot> TopRoutes);

public sealed record VinaLicenseCheckPayload(
    string LicenseKey,
    string AppSlug,
    string InstanceHost);

/// <summary>
/// Thread-safe, bounded-memory request metrics, latency percentile, and error observability tracker.
/// Zero external package dependencies; safe across concurrent ASP.NET Core requests.
/// </summary>
public sealed class VinaFleetObsMetrics
{
    public const int MaxTrackedRoutes = 256;
    private const int LatencyRingCapacity = 1024;
    private const string OverflowRouteKey = "__other__";

    private readonly object _statsLock = new();
    private readonly double[] _latencyRing = new double[LatencyRingCapacity];
    private int _latencyWriteIdx;
    private int _latencySampleCount;

    private readonly ConcurrentDictionary<string, RouteBucket> _routes = new(StringComparer.Ordinal);

    private long _totalRequests;
    private long _inFlightRequests;
    private long _successCount;
    private long _clientErrorCount;
    private long _serverErrorCount;
    private long _exceptionCount;
    private double _totalLatencyMs;
    private double _maxLatencyMs;

    public string AppName { get; }
    public DateTimeOffset StartedAtUtc { get; private set; } = DateTimeOffset.UtcNow;

    public VinaFleetObsMetrics(string? appName = null)
    {
        AppName = string.IsNullOrWhiteSpace(appName) ? "VinaCore" : appName.Trim();
    }

    public void BeginRequest() => Interlocked.Increment(ref _inFlightRequests);

    public void EndRequest()
    {
        var value = Interlocked.Decrement(ref _inFlightRequests);
        if (value < 0)
        {
            Interlocked.Exchange(ref _inFlightRequests, 0);
        }
    }

    public void RecordRequest(string method, string path, int statusCode, double durationMs, bool hasException = false)
    {
        var safeDuration = double.IsFinite(durationMs) && durationMs >= 0d ? durationMs : 0d;
        var routeKey = NormalizeRouteKey(method, path);

        Interlocked.Increment(ref _totalRequests);
        if (hasException)
        {
            Interlocked.Increment(ref _exceptionCount);
        }

        var isError = hasException || statusCode >= 500;
        if (isError)
        {
            Interlocked.Increment(ref _serverErrorCount);
        }
        else if (statusCode >= 400)
        {
            Interlocked.Increment(ref _clientErrorCount);
        }
        else
        {
            Interlocked.Increment(ref _successCount);
        }

        lock (_statsLock)
        {
            _totalLatencyMs += safeDuration;
            if (safeDuration > _maxLatencyMs)
            {
                _maxLatencyMs = safeDuration;
            }
            _latencyRing[_latencyWriteIdx] = safeDuration;
            _latencyWriteIdx = (_latencyWriteIdx + 1) % LatencyRingCapacity;
            if (_latencySampleCount < LatencyRingCapacity)
            {
                _latencySampleCount++;
            }
        }

        var bucketKey = _routes.ContainsKey(routeKey) || _routes.Count < MaxTrackedRoutes
            ? routeKey
            : OverflowRouteKey;
        var bucket = _routes.GetOrAdd(bucketKey, static k => new RouteBucket(k));
        bucket.Record(safeDuration, isError);
    }

    public VinaFleetObsSnapshot GetSnapshot(int topRouteLimit = 20)
    {
        var total = Interlocked.Read(ref _totalRequests);
        var inFlight = Interlocked.Read(ref _inFlightRequests);
        var success = Interlocked.Read(ref _successCount);
        var clientErr = Interlocked.Read(ref _clientErrorCount);
        var serverErr = Interlocked.Read(ref _serverErrorCount);
        var exceptions = Interlocked.Read(ref _exceptionCount);

        double totalLatency;
        double maxLatency;
        double[] samples;
        lock (_statsLock)
        {
            totalLatency = _totalLatencyMs;
            maxLatency = _maxLatencyMs;
            samples = new double[_latencySampleCount];
            if (_latencySampleCount > 0)
            {
                Array.Copy(_latencyRing, 0, samples, 0, _latencySampleCount);
            }
        }

        Array.Sort(samples);
        var avg = total > 0 ? Math.Round(totalLatency / total, 2) : 0d;
        var p50 = Percentile(samples, 0.50);
        var p95 = Percentile(samples, 0.95);
        var p99 = Percentile(samples, 0.99);

        var limit = Math.Clamp(topRouteLimit, 1, MaxTrackedRoutes);
        var routes = _routes.Values
            .Select(static b => b.ToSnapshot())
            .OrderByDescending(static r => r.RequestCount)
            .ThenByDescending(static r => r.MaxLatencyMs)
            .Take(limit)
            .ToArray();

        var uptime = Math.Max(0d, Math.Round((DateTimeOffset.UtcNow - StartedAtUtc).TotalSeconds, 2));

        return new VinaFleetObsSnapshot(
            AppName: AppName,
            StartedAtUtc: StartedAtUtc,
            UptimeSeconds: uptime,
            TotalRequests: total,
            InFlightRequests: inFlight,
            SuccessCount: success,
            ClientErrorCount: clientErr,
            ServerErrorCount: serverErr,
            ExceptionCount: exceptions,
            AvgLatencyMs: avg,
            P50LatencyMs: p50,
            P95LatencyMs: p95,
            P99LatencyMs: p99,
            MaxLatencyMs: Math.Round(maxLatency, 2),
            TopRoutes: routes);
    }

    public void Reset()
    {
        Interlocked.Exchange(ref _totalRequests, 0);
        Interlocked.Exchange(ref _inFlightRequests, 0);
        Interlocked.Exchange(ref _successCount, 0);
        Interlocked.Exchange(ref _clientErrorCount, 0);
        Interlocked.Exchange(ref _serverErrorCount, 0);
        Interlocked.Exchange(ref _exceptionCount, 0);
        lock (_statsLock)
        {
            _totalLatencyMs = 0d;
            _maxLatencyMs = 0d;
            _latencyWriteIdx = 0;
            _latencySampleCount = 0;
            Array.Clear(_latencyRing);
        }
        _routes.Clear();
        StartedAtUtc = DateTimeOffset.UtcNow;
    }

    internal static string NormalizeRouteKey(string? method, string? path)
    {
        var m = string.IsNullOrWhiteSpace(method) ? "GET" : method.Trim().ToUpperInvariant();
        var rawPath = string.IsNullOrWhiteSpace(path) ? "/" : path.Trim();
        var qIdx = rawPath.IndexOf('?');
        if (qIdx >= 0)
        {
            rawPath = rawPath[..qIdx];
        }
        if (rawPath.Length > 120)
        {
            rawPath = rawPath[..120];
        }
        return $"{m} {rawPath}";
    }

    private static double Percentile(double[] sortedSamples, double percentile)
    {
        if (sortedSamples.Length == 0) return 0d;
        var idx = (int)Math.Ceiling(percentile * sortedSamples.Length) - 1;
        idx = Math.Clamp(idx, 0, sortedSamples.Length - 1);
        return Math.Round(sortedSamples[idx], 2);
    }

    private sealed class RouteBucket(string routeKey)
    {
        private readonly object _lock = new();
        private long _count;
        private long _errors;
        private double _totalMs;
        private double _maxMs;

        public void Record(double durationMs, bool isError)
        {
            lock (_lock)
            {
                _count++;
                if (isError) _errors++;
                _totalMs += durationMs;
                if (durationMs > _maxMs) _maxMs = durationMs;
            }
        }

        public VinaRouteMetricSnapshot ToSnapshot()
        {
            lock (_lock)
            {
                var avg = _count > 0 ? Math.Round(_totalMs / _count, 2) : 0d;
                return new VinaRouteMetricSnapshot(routeKey, _count, _errors, avg, Math.Round(_maxMs, 2));
            }
        }
    }
}

/// <summary>
/// Canonical Correlation-Id + request latency/error observability middleware.
/// Propagates <c>X-Correlation-Id</c>, opens a standard logging scope with <c>CorrelationId</c>,
/// and records request latency and status codes into <see cref="VinaFleetObsMetrics"/>.
/// </summary>
public sealed class VinaCorrelationMiddleware(RequestDelegate next)
{
    public const string Header = VinaFleetObs.CorrelationIdHeader;

    public async Task Invoke(HttpContext ctx)
    {
        var cid = VinaFleetObs.ResolveCorrelationId(ctx);
        ctx.Response.Headers[Header] = cid;
        ctx.Items[Header] = cid;

        var metrics = ctx.RequestServices.GetService<VinaFleetObsMetrics>();
        var logger = ctx.RequestServices.GetService<ILogger<VinaCorrelationMiddleware>>();

        metrics?.BeginRequest();
        var startTimestamp = Stopwatch.GetTimestamp();
        var hasException = false;

        using var scope = logger?.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = cid });
        try
        {
            await next(ctx);
        }
        catch
        {
            hasException = true;
            throw;
        }
        finally
        {
            var elapsedMs = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
            metrics?.EndRequest();
            var statusCode = hasException && ctx.Response.StatusCode < 400
                ? StatusCodes.Status500InternalServerError
                : ctx.Response.StatusCode;
            metrics?.RecordRequest(ctx.Request.Method, ctx.Request.Path.Value ?? "/", statusCode, elapsedMs, hasException);
        }
    }
}

/// <summary>
/// Canonical fleet observability helper matching the 40-app <c>FleetObs</c> contract:
/// Correlation-Id sanitization, Redis URI normalization, Swagger gating, request log-level classification,
/// non-blocking MiniSSO license reporting, and DI/middleware registration for <see cref="VinaFleetObsMetrics"/>.
/// </summary>
public static partial class VinaFleetObs
{
    public const string CorrelationIdHeader = "X-Correlation-Id";
    private const string MetricsMiddlewareRegisteredKey = "__VinaCore.VinaFleetObsMiddleware";

    /// <summary>
    /// Reads an incoming <c>X-Correlation-Id</c> header if valid (1..64 safe ASCII chars),
    /// otherwise generates a fresh 16-char hex ID. Prevents CRLF/header-injection and log forging.
    /// </summary>
    public static string ResolveCorrelationId(HttpContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var incoming = ctx.Request.Headers[CorrelationIdHeader].FirstOrDefault();
        return SanitizeCorrelationId(incoming);
    }

    public static string SanitizeCorrelationId(string? raw)
    {
        if (!string.IsNullOrWhiteSpace(raw))
        {
            var trimmed = raw.Trim();
            if (trimmed.Length <= 64 && SafeCorrelationIdRx().IsMatch(trimmed))
            {
                return trimmed;
            }
        }
        return Guid.NewGuid().ToString("N")[..16];
    }

    /// <summary>
    /// Converts <c>redis://</c> or <c>rediss://</c> URI strings into StackExchange.Redis key-value syntax,
    /// passing non-URI configuration strings through untouched.
    /// </summary>
    public static string ParseRedisConnectionString(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new ArgumentException("Redis connection URL cannot be empty.", nameof(url));
        }

        var trimmed = url.Trim();
        if (!trimmed.Contains("://", StringComparison.Ordinal))
        {
            return trimmed;
        }

        var uri = new Uri(trimmed);
        var pass = uri.UserInfo.Contains(':', StringComparison.Ordinal)
            ? uri.UserInfo.Split(':', 2)[1]
            : uri.UserInfo;
        var port = uri.Port > 0 ? uri.Port : 6379;
        var ssl = trimmed.StartsWith("rediss://", StringComparison.OrdinalIgnoreCase) ? "true" : "false";
        var decodedPass = Uri.UnescapeDataString(pass);

        return string.IsNullOrEmpty(decodedPass)
            ? $"{uri.Host}:{port},ssl={ssl},abortConnect=false"
            : $"{uri.Host}:{port},password={decodedPass},ssl={ssl},abortConnect=false";
    }

    /// <summary>
    /// Canonical Swagger gate: enabled when <c>ENABLE_SWAGGER=true</c> or <c>ASPNETCORE_ENVIRONMENT=Development</c>.
    /// </summary>
    public static bool IsSwaggerEnabled(string? enableSwaggerEnv = null, string? aspNetEnv = null)
    {
        var flag = enableSwaggerEnv ?? Environment.GetEnvironmentVariable("ENABLE_SWAGGER");
        var env = aspNetEnv ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");
        return string.Equals(flag, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(env, "Development", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Classifies HTTP request severity matching fleet Serilog rules:
    /// <see cref="LogLevel.Error"/> for exceptions or 5xx, <see cref="LogLevel.Trace"/> for <c>/healthz</c>,
    /// and <see cref="LogLevel.Information"/> otherwise.
    /// </summary>
    public static LogLevel ClassifyRequestLevel(HttpContext ctx, Exception? exception = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (exception is not null || ctx.Response.StatusCode >= 500)
        {
            return LogLevel.Error;
        }
        if (ctx.Request.Path.StartsWithSegments("/healthz", StringComparison.OrdinalIgnoreCase))
        {
            return LogLevel.Trace;
        }
        return LogLevel.Information;
    }

    public static VinaLicenseCheckPayload BuildLicensePayload(
        string appSlug,
        string? licenseKey = null,
        string? instanceHost = null)
    {
        if (string.IsNullOrWhiteSpace(appSlug))
        {
            throw new ArgumentException("App slug cannot be empty.", nameof(appSlug));
        }

        var key = !string.IsNullOrWhiteSpace(licenseKey)
            ? licenseKey.Trim()
            : Environment.GetEnvironmentVariable("LICENSE_KEY") ?? "FLEET-DEFAULT-2026";
        var host = !string.IsNullOrWhiteSpace(instanceHost)
            ? instanceHost.Trim()
            : Environment.GetEnvironmentVariable("RENDER_EXTERNAL_HOSTNAME") ?? Environment.MachineName;

        return new VinaLicenseCheckPayload(key, appSlug.Trim(), host);
    }

    /// <summary>
    /// Posts startup license telemetry to MiniSSO with a bounded timeout; never throws on network error.
    /// Returns <c>true</c> if MiniSSO responded with 2xx.
    /// </summary>
    public static async Task<bool> ReportLicenseAsync(
        string ssoAuthority,
        string appSlug,
        HttpClient? httpClient = null,
        ILogger? logger = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ssoAuthority) || string.IsNullOrWhiteSpace(appSlug))
        {
            return false;
        }

        var normalizedBase = ssoAuthority.Trim().TrimEnd('/');
        if (!Uri.TryCreate($"{normalizedBase}/api/v1/license/check", UriKind.Absolute, out var endpointUri)
            || (endpointUri.Scheme != Uri.UriSchemeHttp && endpointUri.Scheme != Uri.UriSchemeHttps))
        {
            logger?.LogWarning("License check skipped for {App}: invalid SSO authority URI.", appSlug);
            return false;
        }

        var ownsClient = httpClient is null;
        var client = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        try
        {
            var payload = BuildLicensePayload(appSlug);
            var json = JsonSerializer.Serialize(new
            {
                licenseKey = payload.LicenseKey,
                appSlug = payload.AppSlug,
                instanceHost = payload.InstanceHost
            });
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var resp = await client.PostAsync(endpointUri, content, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            logger?.LogInformation("License check {App} ({StatusCode}): {Body}", payload.AppSlug, (int)resp.StatusCode, body);
            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger?.LogWarning("License check {App} failed (non-blocking): {Message}", appSlug, ex.Message);
            return false;
        }
        finally
        {
            if (ownsClient)
            {
                client.Dispose();
            }
        }
    }

    /// <summary>
    /// Fire-and-forget startup license check matching the fleet <c>FleetObs.ReportLicense</c> contract.
    /// </summary>
    public static void ReportLicense(string ssoAuthority, string appSlug, ILogger? logger = null)
    {
        _ = Task.Run(() => ReportLicenseAsync(ssoAuthority, appSlug, httpClient: null, logger: logger));
    }

    public static IServiceCollection AddVinaFleetObs(this IServiceCollection services, string? appName = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(_ => new VinaFleetObsMetrics(appName));
        services.TryAddSingleton<IVinaCache, VinaMemoryCache>();
        return services;
    }

    public static IApplicationBuilder UseVinaFleetObs(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (app.Properties.TryAdd(MetricsMiddlewareRegisteredKey, true))
        {
            app.UseMiddleware<VinaCorrelationMiddleware>();
        }
        return app;
    }

    public static IEndpointRouteBuilder MapVinaFleetObsMetrics(
        this IEndpointRouteBuilder app,
        string pattern = "/api/v1/obs/metrics")
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapGet(pattern, (VinaFleetObsMetrics metrics) => Results.Ok(metrics.GetSnapshot()));
        return app;
    }

    [GeneratedRegex("^[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeCorrelationIdRx();
}
