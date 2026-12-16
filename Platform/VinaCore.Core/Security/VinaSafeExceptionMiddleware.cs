using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace VinaCore.Core.Security;

/// <summary>
/// Safe global exception guard for <c>/api/*</c> endpoints.
/// Logs full exception diagnostics server-side while returning a sanitized structured JSON payload
/// (<c>{ error, code, traceId }</c>) so raw stack traces, SQL queries, and internal types never leak.
/// </summary>
public sealed class VinaSafeExceptionMiddleware
{
    private const string RanItemKey = "__VinaCore.SafeExceptionMwRan";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly RequestDelegate _next;
    private readonly ILogger<VinaSafeExceptionMiddleware> _logger;

    public VinaSafeExceptionMiddleware(
        RequestDelegate next,
        ILogger<VinaSafeExceptionMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Items.ContainsKey(RanItemKey))
        {
            await _next(context);
            return;
        }

        context.Items[RanItemKey] = true;

        try
        {
            await _next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsApiRequest(context))
        {
            var traceId = Activity.Current?.Id ?? context.TraceIdentifier;

            _logger.LogError(
                ex,
                "Unhandled API exception on {Method} {Path} (TraceId={TraceId})",
                context.Request.Method,
                context.Request.Path.Value,
                traceId);

            if (context.Response.HasStarted)
            {
                throw;
            }

            var (statusCode, code, message) = MapSafeError(ex);

            context.Response.Clear();
            context.Response.StatusCode = statusCode;
            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.Headers["Cache-Control"] = "no-store";

            var payload = new VinaSafeErrorResponse(message, code, traceId);
            await JsonSerializer.SerializeAsync(context.Response.Body, payload, JsonOptions, context.RequestAborted);
        }
    }

    private static bool IsApiRequest(HttpContext context) =>
        context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase);

    private static (int StatusCode, string Code, string Message) MapSafeError(Exception ex)
    {
        if (ex is BadHttpRequestException badReq && badReq.StatusCode is >= 400 and < 500)
        {
            return (badReq.StatusCode, "BAD_REQUEST", "Yêu cầu không hợp lệ.");
        }

        return (
            StatusCodes.Status500InternalServerError,
            "INTERNAL_SERVER_ERROR",
            "Đã xảy ra lỗi hệ thống nội bộ. Vui lòng thử lại sau.");
    }
}

public sealed record VinaSafeErrorResponse(string Error, string Code, string TraceId);

public static class VinaSafeExceptionExtensions
{
    private const string RegisteredPropKey = "__VinaCore.SafeExceptionMiddleware";

    /// <summary>
    /// Idempotently registers <see cref="VinaSafeExceptionMiddleware"/> in the HTTP pipeline.
    /// </summary>
    public static IApplicationBuilder UseVinaSafeExceptionHandler(this IApplicationBuilder app)
    {
        if (app.Properties.TryAdd(RegisteredPropKey, true))
        {
            app.UseMiddleware<VinaSafeExceptionMiddleware>();
        }

        return app;
    }
}
