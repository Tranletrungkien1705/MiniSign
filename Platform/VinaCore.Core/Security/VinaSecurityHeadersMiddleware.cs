using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace VinaCore.Core.Security;

/// <summary>
/// OWASP baseline security headers middleware automatically attached by VinaCore.Core.
/// Preserves any header explicitly set by an application or endpoint, and keeps
/// camera/microphone/geolocation allowed for same-origin WebRTC CSKH and QR workflows.
/// </summary>
public sealed class VinaSecurityHeadersMiddleware
{
    public const string ContentTypeOptionsHeader = "X-Content-Type-Options";
    public const string FrameOptionsHeader = "X-Frame-Options";
    public const string ReferrerPolicyHeader = "Referrer-Policy";
    public const string PermissionsPolicyHeader = "Permissions-Policy";

    public const string DefaultContentTypeOptions = "nosniff";
    public const string DefaultFrameOptions = "SAMEORIGIN";
    public const string DefaultReferrerPolicy = "strict-origin-when-cross-origin";
    public const string DefaultPermissionsPolicy = "camera=(self), microphone=(self), geolocation=(self)";

    private const string AppliedItemKey = "__VinaCore.SecurityHeadersRegistered";

    private readonly RequestDelegate _next;

    public VinaSecurityHeadersMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public Task InvokeAsync(HttpContext context)
    {
        if (!context.Items.ContainsKey(AppliedItemKey))
        {
            context.Items[AppliedItemKey] = true;
            context.Response.OnStarting(static state =>
            {
                ApplyMissingHeaders((HttpContext)state);
                return Task.CompletedTask;
            }, context);
        }

        return _next(context);
    }

    public static void ApplyMissingHeaders(HttpContext context)
    {
        var headers = context.Response.Headers;

        if (!headers.ContainsKey(ContentTypeOptionsHeader))
        {
            headers[ContentTypeOptionsHeader] = DefaultContentTypeOptions;
        }

        if (!headers.ContainsKey(FrameOptionsHeader))
        {
            headers[FrameOptionsHeader] = DefaultFrameOptions;
        }

        if (!headers.ContainsKey(ReferrerPolicyHeader))
        {
            headers[ReferrerPolicyHeader] = DefaultReferrerPolicy;
        }

        if (!headers.ContainsKey(PermissionsPolicyHeader))
        {
            headers[PermissionsPolicyHeader] = DefaultPermissionsPolicy;
        }
    }
}

public static class VinaSecurityHeadersExtensions
{
    private const string RegisteredPropKey = "__VinaCore.SecurityHeadersMiddleware";

    /// <summary>
    /// Idempotently registers <see cref="VinaSecurityHeadersMiddleware"/> in the HTTP pipeline.
    /// </summary>
    public static IApplicationBuilder UseVinaSecurityHeaders(this IApplicationBuilder app)
    {
        if (app.Properties.TryAdd(RegisteredPropKey, true))
        {
            app.UseMiddleware<VinaSecurityHeadersMiddleware>();
        }

        return app;
    }
}
