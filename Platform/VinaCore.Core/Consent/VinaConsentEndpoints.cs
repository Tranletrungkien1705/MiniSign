using System.Security.Claims;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace VinaCore.Core.Consent;

public static class VinaConsentEndpoints
{
    public static RouteGroupBuilder MapVinaConsentEndpoints(
        this IEndpointRouteBuilder endpoints,
        string prefix = "/api/v1/consent")
    {
        var options = endpoints.ServiceProvider.GetService<VinaCoreOptions>();
        // Sau proxy, địa chỉ kết nối là của proxy và mọi khách dùng chung, nên một người có thể khóa màn đăng ký của tất cả.
        // CF-Connecting-IP do Cloudflare (đứng trước Render) ghi đè nên khách không giả được: mỗi khách 20 lần/phút.
        // Không có header đó thì không phân biệt được từng khách: ngưỡng chung 300 lần/phút, chỉ để chặn ghi ồ ạt.
        // shortcut: máy chủ mở thẳng ra Internet thì header này giả được để né giới hạn (không khóa được ai khác); khi đó đặt proxy phía trước.
        var guestLimit = PartitionedRateLimiter.Create<HttpContext, string>(http =>
        {
            var perGuest = System.Net.IPAddress.TryParse(http.Request.Headers["CF-Connecting-IP"], out var guest);
            return RateLimitPartition.GetFixedWindowLimiter(
                perGuest ? $"guest:{guest}" : $"shared:{http.Connection.RemoteIpAddress}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = perGuest ? 20 : 300, Window = TimeSpan.FromMinutes(1) });
        });

        var group = endpoints.MapGroup(prefix).WithTags("VinaCore Consent (ND 13/2023)");

        group.MapGet("/policy", () => Results.Ok(VinaConsentPolicy.Default));

        group.MapGet("/me", async (
            HttpContext http,
            VinaConsentStore store,
            string? userId,
            string? email,
            CancellationToken ct) =>
        {
            if (Authorize(http, options, userId, email, out var who) is { } denied) return denied;

            var status = await store.GetStatusAsync(who.UserId, who.Email, ct, who.OnlyOrgId, who.Rows);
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

            var ip = ExtractClientIp(http);
            var ua = http.Request.Headers.UserAgent.ToString();

            // Màn đăng ký gọi khi chưa đăng nhập. Trả lại đúng những gì người gọi vừa gửi, giống nhau dù email đã có hay chưa.
            if (http.User.Identity?.IsAuthenticated != true)
            {
                using var lease = guestLimit.AttemptAcquire(http);
                if (!lease.IsAcquired)
                {
                    return Results.Json(
                        new { error = "TOO_MANY_REQUESTS", message = "Bạn gửi quá nhiều lần. Vui lòng thử lại sau một phút." },
                        statusCode: StatusCodes.Status429TooManyRequests);
                }

                await store.AcceptGuestAsync(request, ip, ua, ct);
                return Results.Ok(new
                {
                    email = request.Email.Trim().ToLowerInvariant(),
                    fullName = request.FullName.Trim(),
                    systemCode = string.IsNullOrWhiteSpace(request.SystemCode) ? options?.SystemCode : request.SystemCode.Trim(),
                    request.ConsentProfileAndLogin,
                    request.ConsentPreferencesAndAiHistory,
                    policyVersion = string.IsNullOrWhiteSpace(request.PolicyVersion) ? VinaConsentPolicy.Default.PolicyVersion : request.PolicyVersion.Trim(),
                    message = "Đã ghi nhận. Nếu email này đã có đồng thuận từ trước, hãy đăng nhập để thay đổi."
                });
            }

            var (uid, claimEmail) = Identity(http);
            // Phiên không có email: chấp nhận email trong form, trừ khi email đó đã thuộc về người khác.
            var ownEmail = claimEmail ?? request.Email.Trim();
            if (Authorize(http, options, request.UserId, claimEmail is null ? null : request.Email, out var actor, allowAdmin: false) is { } denied) return denied;
            if (claimEmail is null && (await store.GetHistoryAsync(null, ownEmail, ct)).Any(r => !r.UserId.Equals(uid, StringComparison.OrdinalIgnoreCase))) return OtherAccount();

            var saved = await store.AcceptAsync(request with { UserId = actor.UserId, Email = ownEmail }, ip, ua, ct, Org(http, options));
            return Results.Ok(saved);
        });

        group.MapPost("/revoke", async (
            HttpContext http,
            VinaConsentStore store,
            RevokeConsentRequest request,
            CancellationToken ct) =>
        {
            if (Authorize(http, options, request.UserId, request.Email, out var who) is { } denied) return denied;

            var effectiveReq = request with { UserId = who.UserId, Email = who.Email };
            var ip = ExtractClientIp(http);
            var ua = http.Request.Headers.UserAgent.ToString();
            var updated = await store.RevokeAsync(effectiveReq, ip, ua, ct, who.OnlyOrgId, who.Rows);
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
            if (Authorize(http, options, userId, email, out var who) is { } denied) return denied;

            var package = await store.ExportAsync(who.UserId, who.Email, ct, who.OnlyOrgId, who.Rows);
            if (download == 1)
            {
                var json = JsonSerializer.SerializeToUtf8Bytes(package, new JsonSerializerOptions { WriteIndented = true });
                return Results.File(json, "application/json", "vinacore-personal-data-consent.json");
            }
            return Results.Ok(package);
        });

        return group;
    }

    /// <summary>Người được phép đọc: OnlyOrgId khác null khi quản trị xem người khác, chỉ thấy dòng thuộc tổ chức mình.</summary>
    private readonly record struct Target(string? UserId, string? Email, string? OnlyOrgId, ConsentRows Rows);

    /// <summary>
    /// null = được phép. Chưa đăng nhập: 401. Hỏi tài khoản khác: 403, trừ quản trị trong phạm vi tổ chức của mình.
    /// Dữ liệu của chính mình luôn tìm theo mã trong phiên. Đăng ký không xác minh email, nên dòng khách gửi bằng email đó
    /// chỉ hiện khi app cho biết email đã được xác minh.
    /// </summary>
    private static IResult? Authorize(
        HttpContext http, VinaCoreOptions? options, string? askedUserId, string? askedEmail, out Target target, bool allowAdmin = true)
    {
        var (uid, email) = Identity(http);
        target = new Target(uid ?? email, email, null, options?.IsEmailVerified?.Invoke(http) == true ? ConsentRows.AccountAndGuest : ConsentRows.Account);
        if (http.User.Identity?.IsAuthenticated != true || (uid is null && email is null))
        {
            return Results.Json(
                new { error = "LOGIN_REQUIRED", message = "Vui lòng đăng nhập để xem hoặc thay đổi đồng thuận của bạn." },
                statusCode: StatusCodes.Status401Unauthorized);
        }

        bool Mine(string? asked) => string.IsNullOrWhiteSpace(asked) ||
            new[] { uid, email, http.User.FindFirstValue(ClaimTypes.NameIdentifier) }.Contains(asked.Trim(), StringComparer.OrdinalIgnoreCase);
        if (Mine(askedUserId) && Mine(askedEmail)) return null;

        var org = Org(http, options);
        if (!allowAdmin || org is null || !(http.User.IsInRole("Admin") || http.User.IsInRole("SuperAdmin"))) return OtherAccount();

        target = new Target(Clean(askedUserId), Clean(askedEmail), org, ConsentRows.Any);
        return null;
    }

    private static IResult OtherAccount() => Results.Json(
        new { error = "ACTOR_MISMATCH", message = "Không thể truy cập dữ liệu đồng thuận của tài khoản khác." },
        statusCode: StatusCodes.Status403Forbidden);

    private static (string? UserId, string? Email) Identity(HttpContext http) => (
        Clean(http.User.FindFirstValue("sub")) ?? Clean(http.User.FindFirstValue(ClaimTypes.NameIdentifier)),
        Clean(http.User.FindFirstValue("email")) ?? Clean(http.User.FindFirstValue(ClaimTypes.Email)));

    private static string? Org(HttpContext http, VinaCoreOptions? options) =>
        Clean(options?.ResolveMediaOrg?.Invoke(http) ?? http.User.FindFirstValue("tenant") ?? http.User.FindFirstValue("tenant_id"));

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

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
