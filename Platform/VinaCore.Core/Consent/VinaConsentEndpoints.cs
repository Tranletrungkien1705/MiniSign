using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace VinaCore.Core.Consent;

public static class VinaConsentEndpoints
{
    public static RouteGroupBuilder MapVinaConsentEndpoints(
        this IEndpointRouteBuilder endpoints,
        string prefix = "/api/v1/consent")
    {
        var group = endpoints.MapGroup(prefix).WithTags("VinaCore Consent (ND 13/2023)");

        group.MapGet("/policy", () => Results.Ok(VinaConsentPolicy.Default));

        group.MapGet("/me", async (
            HttpContext http,
            VinaConsentStore store,
            string? userId,
            string? email,
            CancellationToken ct) =>
        {
            if (IsWrongAuthenticatedActor(http, userId, email))
            {
                return Results.Json(
                    new { error = "ACTOR_MISMATCH", message = "Không thể truy cập dữ liệu đồng thuận của tài khoản khác." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var (resolvedUid, resolvedEmail) = ResolveIdentity(http, userId, email);
            var status = await store.GetStatusAsync(resolvedUid, resolvedEmail, ct);
            return Results.Ok(status);
        });

        group.MapPost("/accept", async (
            HttpContext http,
            VinaConsentStore store,
            AcceptConsentRequest request,
            CancellationToken ct) =>
        {
            var check = VinaConsentValidator.ValidateRequest(request);
            if (!check.IsValid)
            {
                return Results.BadRequest(new
                {
                    error = check.ErrorCode,
                    message = check.Message
                });
            }

            if (IsWrongAuthenticatedActor(http, request.UserId, request.Email))
            {
                return Results.Json(
                    new { error = "ACTOR_MISMATCH", message = "Không thể ghi nhận đồng thuận thay cho tài khoản khác." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var (claimUid, claimEmail) = ResolveIdentity(http, request.UserId, request.Email);
            var normalizedReq = request with
            {
                UserId = claimUid ?? request.UserId,
                Email = string.IsNullOrWhiteSpace(request.Email) ? (claimEmail ?? string.Empty) : request.Email
            };

            var ip = ExtractClientIp(http);
            var ua = http.Request.Headers.UserAgent.ToString();
            var saved = await store.AcceptAsync(normalizedReq, ip, ua, ct);
            return Results.Ok(saved);
        });

        group.MapPost("/revoke", async (
            HttpContext http,
            VinaConsentStore store,
            RevokeConsentRequest request,
            CancellationToken ct) =>
        {
            if (IsWrongAuthenticatedActor(http, request.UserId, request.Email))
            {
                return Results.Json(
                    new { error = "ACTOR_MISMATCH", message = "Không được phép thu hồi đồng thuận của người dùng khác." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var (resolvedUid, resolvedEmail) = ResolveIdentity(http, request.UserId, request.Email);
            if (string.IsNullOrWhiteSpace(resolvedUid) && string.IsNullOrWhiteSpace(resolvedEmail))
            {
                return Results.BadRequest(new { error = "IDENTITY_REQUIRED", message = "Cần userId hoặc email để thu hồi đồng thuận." });
            }

            var effectiveReq = request with { UserId = resolvedUid, Email = resolvedEmail };
            var ip = ExtractClientIp(http);
            var ua = http.Request.Headers.UserAgent.ToString();
            var updated = await store.RevokeAsync(effectiveReq, ip, ua, ct);
            if (updated is null)
            {
                return Results.NotFound(new { error = "NOT_FOUND", message = "Không tìm thấy bản ghi đồng thuận để thu hồi." });
            }
            return Results.Ok(updated);
        });

        group.MapGet("/export", async (
            HttpContext http,
            VinaConsentStore store,
            string? userId,
            string? email,
            int? download,
            CancellationToken ct) =>
        {
            if (IsWrongAuthenticatedActor(http, userId, email))
            {
                return Results.Json(
                    new { error = "ACTOR_MISMATCH", message = "Không được phép xuất dữ liệu đồng thuận của người dùng khác." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var (resolvedUid, resolvedEmail) = ResolveIdentity(http, userId, email);
            var package = await store.ExportAsync(resolvedUid, resolvedEmail, ct);
            if (download == 1)
            {
                var json = JsonSerializer.SerializeToUtf8Bytes(package, new JsonSerializerOptions { WriteIndented = true });
                return Results.File(json, "application/json", "vinacore-personal-data-consent.json");
            }
            return Results.Ok(package);
        });

        return group;
    }

    internal static bool IsWrongAuthenticatedActor(
        HttpContext http,
        string? explicitUserId,
        string? explicitEmail)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            return false;
        }

        if (http.User.IsInRole("Admin") || http.User.IsInRole("SuperAdmin"))
        {
            return false;
        }

        var claimUid = http.User.FindFirstValue("sub")
            ?? http.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var claimEmail = http.User.FindFirstValue("email")
            ?? http.User.FindFirstValue(ClaimTypes.Email);

        if (!string.IsNullOrWhiteSpace(explicitUserId) &&
            !string.IsNullOrWhiteSpace(claimUid) &&
            !explicitUserId.Trim().Equals(claimUid.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(explicitEmail) &&
            !string.IsNullOrWhiteSpace(claimEmail) &&
            !explicitEmail.Trim().Equals(claimEmail.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    internal static (string? userId, string? email) ResolveIdentity(
        HttpContext http,
        string? explicitUserId,
        string? explicitEmail)
    {
        var claimUid = http.User.FindFirstValue("sub")
            ?? http.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var claimEmail = http.User.FindFirstValue("email")
            ?? http.User.FindFirstValue(ClaimTypes.Email);

        return (
            string.IsNullOrWhiteSpace(explicitUserId) ? claimUid : explicitUserId.Trim(),
            string.IsNullOrWhiteSpace(explicitEmail) ? claimEmail : explicitEmail.Trim()
        );
    }

    internal static string? ExtractClientIp(HttpContext http)
    {
        var forwarded = http.Request.Headers["X-Forwarded-For"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(forwarded))
        {
            var first = forwarded.Split(',', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
            if (!string.IsNullOrWhiteSpace(first)) return first;
        }
        return http.Connection.RemoteIpAddress?.ToString();
    }
}
