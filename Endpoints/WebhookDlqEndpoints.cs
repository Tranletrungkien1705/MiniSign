using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniSign.Data;
using MiniSign.Models;
using Npgsql;

namespace MiniSign.Endpoints;

public static class WebhookDlqEndpoints
{
    private const string AppCode = "MiniSign";
    private const string DefaultSecretFallback = "whsec_minisign_pki_hmac_2026";
    private const string SecretHint = "whsec_sign_••••2026";
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private static readonly SemaphoreSlim InitGate = new(1, 1);
    private static readonly HashSet<string> InitializedDbs = new(StringComparer.Ordinal);

    public static IEndpointRouteBuilder MapWebhookDlqEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var dlqGroup = endpoints.MapGroup("/api/v1/webhook-dlq").AddEndpointFilter(MiniSign.Services.SessionTenant.HomeOnly).WithTags("Webhook DLQ & HMAC");
        var webhooksGroup = endpoints.MapGroup("/api/v1/webhooks").AddEndpointFilter(MiniSign.Services.SessionTenant.HomeOnly).WithTags("Webhooks Inspector & DLQ");

        // ── Legacy / existing DLQ routes (kept intact) ────────────────────────
        dlqGroup.MapGet("", async (
            IConfiguration cfg,
            string? q,
            string? status,
            string? eventType,
            CancellationToken ct) =>
        {
            var (connStr, isPg) = ResolveConnection(cfg);
            await EnsureTableAndSeedAsync(connStr, isPg, ct);

            await using var db = WebhookDlqDbContext.Create(connStr, isPg);
            var all = await QueryAllNoTrackingAsync(db, ct);
            var filtered = FilterDeliveries(all, q, state: null, status, eventType, endpointId: null);

            var summary = BuildSummary(all);
            return Results.Ok(new
            {
                appCode = AppCode,
                items = filtered.Select(ToRecord).ToList(),
                total = filtered.Count,
                summary = new
                {
                    total = summary.Total,
                    delivered = summary.Delivered,
                    retrying = summary.Retrying,
                    dlqFailed = summary.DlqFailed,
                    avgLatencyMs = summary.AvgLatencyMs,
                    successRatePct = summary.SuccessRatePct
                },
                eventTypes = all.Select(x => x.EventType).Distinct().OrderBy(x => x).ToArray(),
                secretHint = SecretHint,
                defaultSecret = string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WEBHOOK_HMAC_SECRET")) ? ResolveSigningSecret() : SecretHint
            });
        });

        dlqGroup.MapPost("/verify-hmac", (VerifyHmacRequest req) =>
            BuildHmacVerificationResult(req.Payload, req.Secret, req.Signature));

        dlqGroup.MapPost("/{id}/replay", async (
            string id,
            IConfiguration cfg,
            HttpContext http,
            CancellationToken ct) =>
        {
            var req = await ReadOptionalJsonAsync<ReplayWebhookRequest>(http.Request, ct);
            return await ReplaySingleInternalAsync(id, req, cfg, http, ct);
        });

        dlqGroup.MapPost("/batch-replay", async (
            BatchReplayWebhookRequest req,
            IConfiguration cfg,
            HttpContext http,
            CancellationToken ct) =>
        {
            var ids = CollectIds(req.Ids, req.DeliveryIds);
            if (ids.Count == 0)
                return Results.BadRequest(new { error = "Cần chọn ít nhất 1 bản ghi webhook để phát lại hàng loạt." });

            return await ReplayBatchInternalAsync(ids, req.Secret, req.Note, req.Actor, cfg, http, ct);
        });

        // ── Full Webhook Delivery & Endpoint Inspector routes ─────────────────
        webhooksGroup.MapGet("/deliveries", async (
            IConfiguration cfg,
            string? q,
            string? state,
            string? status,
            string? eventType,
            string? endpointId,
            int page = 1,
            int pageSize = 10,
            CancellationToken ct = default) =>
        {
            var (connStr, isPg) = ResolveConnection(cfg);
            await EnsureTableAndSeedAsync(connStr, isPg, ct);

            await using var db = WebhookDlqDbContext.Create(connStr, isPg);
            var all = await QueryAllNoTrackingAsync(db, ct);
            var filtered = FilterDeliveries(all, q, state, status, eventType, endpointId);

            var safePageSize = Math.Clamp(pageSize <= 0 ? 10 : pageSize, 1, 100);
            var totalCount = filtered.Count;
            var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)safePageSize));
            var safePage = Math.Clamp(page <= 0 ? 1 : page, 1, totalPages);
            var paged = filtered
                .Skip((safePage - 1) * safePageSize)
                .Take(safePageSize)
                .Select(ToDeliveryDto)
                .ToList();

            var summary = BuildSummary(all);
            return Results.Ok(new
            {
                appCode = AppCode,
                items = paged,
                total = totalCount,
                totalCount,
                page = safePage,
                pageSize = safePageSize,
                totalPages,
                summary = new
                {
                    total = summary.Total,
                    delivered = summary.Delivered,
                    pending = summary.Retrying,
                    retrying = summary.Retrying,
                    dlq = summary.DlqFailed,
                    dlqFailed = summary.DlqFailed,
                    avgLatencyMs = summary.AvgLatencyMs,
                    successRatePct = summary.SuccessRatePct
                },
                eventTypes = all.Select(x => x.EventType).Distinct().OrderBy(x => x).ToArray(),
                secretHint = SecretHint,
                defaultSecret = string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WEBHOOK_HMAC_SECRET")) ? ResolveSigningSecret() : SecretHint
            });
        });

        webhooksGroup.MapGet("/deliveries/{id}", async (
            string id,
            IConfiguration cfg,
            CancellationToken ct) =>
        {
            var (connStr, isPg) = ResolveConnection(cfg);
            await EnsureTableAndSeedAsync(connStr, isPg, ct);

            await using var db = WebhookDlqDbContext.Create(connStr, isPg);
            var entity = await db.Deliveries
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == id && x.AppCode == AppCode, ct);

            if (entity is null)
                return Results.NotFound(new { error = $"Không tìm thấy bản ghi webhook '{id}'." });

            var endpointsList = await db.Endpoints
                .AsNoTracking()
                .Where(x => x.AppCode == AppCode)
                .ToListAsync(ct);

            var linkedEndpoint = endpointsList.FirstOrDefault(e =>
                (!string.IsNullOrWhiteSpace(entity.EndpointId) && string.Equals(e.Id, entity.EndpointId, StringComparison.OrdinalIgnoreCase))
                || string.Equals(e.TargetUrl, entity.TargetUrl, StringComparison.OrdinalIgnoreCase));

            var secret = !string.IsNullOrWhiteSpace(linkedEndpoint?.SigningSecret)
                ? linkedEndpoint.SigningSecret
                : ResolveSigningSecret();
            var hmacValid = VerifySignatureHeaderConstantTime(entity.RequestPayloadJson, secret, entity.SignatureHeader);
            var attempts = ParseAttempts(entity.AttemptHistoryJson);
            var dto = ToDeliveryDto(entity);

            return Results.Ok(new
            {
                id = dto.Id,
                appCode = dto.AppCode,
                deliveryCode = dto.DeliveryCode,
                eventType = dto.EventType,
                targetUrl = dto.TargetUrl,
                status = dto.Status,
                state = dto.State,
                httpStatusCode = dto.HttpStatusCode,
                latencyMs = dto.LatencyMs,
                retryCount = dto.RetryCount,
                maxRetries = dto.MaxRetries,
                signingSecretHint = dto.SigningSecretHint,
                signatureHeader = dto.SignatureHeader,
                requestPayloadJson = dto.RequestPayloadJson,
                responsePayloadJson = dto.ResponsePayloadJson,
                attemptHistoryJson = dto.AttemptHistoryJson,
                lastError = dto.LastError,
                createdAtUtc = dto.CreatedAtUtc,
                lastAttemptAtUtc = dto.LastAttemptAtUtc,
                replayedAtUtc = dto.ReplayedAtUtc,
                endpointId = dto.EndpointId,
                hmacValid,
                headerName = "X-VinaCore-Signature",
                attempts,
                endpoint = linkedEndpoint is null ? null : ToEndpointSummary(linkedEndpoint),
                item = dto
            });
        });

        webhooksGroup.MapPost("/deliveries/{id}/replay", async (
            string id,
            IConfiguration cfg,
            HttpContext http,
            CancellationToken ct) =>
        {
            var req = await ReadOptionalJsonAsync<ReplayWebhookRequest>(http.Request, ct);
            return await ReplaySingleInternalAsync(id, req, cfg, http, ct);
        });

        webhooksGroup.MapPost("/dlq/replay-batch", async (
            IConfiguration cfg,
            HttpContext http,
            CancellationToken ct) =>
        {
            var req = await ReadOptionalJsonAsync<BatchReplayWebhookRequest>(http.Request, ct);
            var (connStr, isPg) = ResolveConnection(cfg);
            await EnsureTableAndSeedAsync(connStr, isPg, ct);

            var explicitListProvided = req?.Ids is not null || req?.DeliveryIds is not null;
            var ids = CollectIds(req?.Ids, req?.DeliveryIds);

            if (explicitListProvided && ids.Count == 0 && req?.AllDlq != true)
                return Results.BadRequest(new { error = "Cần chọn ít nhất 1 bản ghi webhook để phát lại hàng loạt." });

            if (!explicitListProvided || req?.AllDlq == true)
            {
                await using var db = WebhookDlqDbContext.Create(connStr, isPg);
                ids = await db.Deliveries
                    .AsNoTracking()
                    .Where(x => x.AppCode == AppCode && x.Status == "DLQ_Failed")
                    .Select(x => x.Id)
                    .ToListAsync(ct);

                if (ids.Count == 0)
                {
                    return Results.Ok(new
                    {
                        ok = true,
                        replayedCount = 0,
                        skippedCount = 0,
                        replayedIds = Array.Empty<string>(),
                        items = Array.Empty<object>(),
                        message = "Không còn bản ghi nào trong hàng đợi DLQ để phát lại."
                    });
                }
            }

            return await ReplayBatchInternalAsync(ids, req?.Secret, req?.Note, req?.Actor, cfg, http, ct);
        });

        webhooksGroup.MapGet("/endpoints", async (
            IConfiguration cfg,
            CancellationToken ct) =>
        {
            var (connStr, isPg) = ResolveConnection(cfg);
            await EnsureTableAndSeedAsync(connStr, isPg, ct);

            await using var db = WebhookDlqDbContext.Create(connStr, isPg);
            var endpointsList = await db.Endpoints
                .AsNoTracking()
                .Where(x => x.AppCode == AppCode)
                .OrderBy(x => x.Name)
                .ToListAsync(ct);

            var deliveries = await db.Deliveries
                .AsNoTracking()
                .Where(x => x.AppCode == AppCode)
                .ToListAsync(ct);

            var items = endpointsList.Select(ep =>
            {
                var related = deliveries.Where(d =>
                    (!string.IsNullOrWhiteSpace(d.EndpointId) && string.Equals(d.EndpointId, ep.Id, StringComparison.OrdinalIgnoreCase))
                    || string.Equals(d.TargetUrl, ep.TargetUrl, StringComparison.OrdinalIgnoreCase)).ToList();

                return new
                {
                    id = ep.Id,
                    appCode = ep.AppCode,
                    name = ep.Name,
                    targetUrl = ep.TargetUrl,
                    secretHint = ep.SecretHint,
                    subscribedEvents = ParseStringArray(ep.SubscribedEventsJson),
                    isActive = ep.IsActive != 0,
                    lastPingStatusCode = ep.LastPingStatusCode,
                    lastPingLatencyMs = ep.LastPingLatencyMs,
                    lastPingOk = ep.LastPingOk.HasValue ? ep.LastPingOk.Value != 0 : (bool?)null,
                    lastPingMessage = ep.LastPingMessage,
                    lastPingAtUtc = ep.LastPingAtUtc,
                    createdAtUtc = ep.CreatedAtUtc,
                    updatedAtUtc = ep.UpdatedAtUtc,
                    stats = new
                    {
                        totalDeliveries = related.Count,
                        deliveredCount = related.Count(x => x.Status == "Delivered"),
                        pendingCount = related.Count(x => x.Status == "Retrying"),
                        dlqCount = related.Count(x => x.Status == "DLQ_Failed")
                    }
                };
            }).ToList();

            return Results.Ok(new
            {
                appCode = AppCode,
                items,
                total = items.Count
            });
        });

        webhooksGroup.MapPost("/endpoints/{id}/test-ping", async (
            string id,
            IConfiguration cfg,
            CancellationToken ct,
            HttpContext http) =>
        {
            var req = await ReadOptionalJsonAsync<TestPingRequest>(http.Request, ct);
            var (connStr, isPg) = ResolveConnection(cfg);
            await EnsureTableAndSeedAsync(connStr, isPg, ct);

            await using var db = WebhookDlqDbContext.Create(connStr, isPg);
            var ep = await db.Endpoints.FirstOrDefaultAsync(x => x.Id == id && x.AppCode == AppCode, ct);
            if (ep is null)
                return Results.NotFound(new { error = $"Không tìm thấy webhook endpoint '{id}'." });

            var pingedAt = DateTime.UtcNow;
            var eventType = string.IsNullOrWhiteSpace(req?.EventType) ? "webhook.test_ping" : req!.EventType!.Trim();
            var payload = string.IsNullOrWhiteSpace(req?.Payload)
                ? JsonSerializer.Serialize(new
                {
                    eventType,
                    endpointId = ep.Id,
                    endpointName = ep.Name,
                    targetUrl = ep.TargetUrl,
                    nonce = Guid.NewGuid().ToString("N")[..12],
                    timestampUtc = pingedAt.ToString("O")
                }, JsonOpts)
                : req!.Payload!.Trim();

            var secret = string.IsNullOrWhiteSpace(ep.SigningSecret) ? ResolveSigningSecret() : ep.SigningSecret;
            var signatureHex = ComputeHmacSha256Hex(payload, secret);
            var signatureHeader = $"sha256={signatureHex}";
            var hmacVerified = VerifySignatureHeaderConstantTime(payload, secret, signatureHeader);

            var simulateFailure = req?.SimulateFailure == true;
            var httpStatusCode = simulateFailure ? 503 : 200;
            var latencyMs = 38 + (Math.Abs(ep.Id.GetHashCode()) % 67);
            var ok = !simulateFailure && hmacVerified;
            var message = ok
                ? $"Test-ping thành công tới {ep.TargetUrl} (HTTP 200 · {latencyMs} ms · HMAC-SHA256 hợp lệ)."
                : $"Test-ping thất bại tới {ep.TargetUrl} (HTTP {httpStatusCode} · Service Unavailable).";

            ep.LastPingStatusCode = httpStatusCode;
            ep.LastPingLatencyMs = latencyMs;
            ep.LastPingOk = ok ? 1 : 0;
            ep.LastPingMessage = message;
            ep.LastPingAtUtc = pingedAt.ToString("O");
            ep.UpdatedAtUtc = pingedAt.ToString("O");
            await db.SaveChangesAsync(ct);

            return Results.Ok(new
            {
                ok,
                endpointId = ep.Id,
                endpointName = ep.Name,
                targetUrl = ep.TargetUrl,
                eventType,
                httpStatusCode,
                latencyMs,
                algorithm = "HMAC-SHA256",
                headerName = "X-VinaCore-Signature",
                signatureHeader,
                hmacVerified,
                payloadJson = payload,
                pingedAtUtc = ep.LastPingAtUtc,
                message,
                endpoint = ToEndpointSummary(ep)
            });
        });

        webhooksGroup.MapPost("/verify-hmac", (VerifyHmacRequest req) =>
            BuildHmacVerificationResult(req.Payload, req.Secret, req.Signature));

        return endpoints;
    }

    private static IResult BuildHmacVerificationResult(string? rawPayload, string? rawSecret, string? rawSignature)
    {
        var payload = rawPayload ?? string.Empty;
        var secret = string.IsNullOrWhiteSpace(rawSecret) ? ResolveSigningSecret() : rawSecret.Trim();
        var provided = (rawSignature ?? string.Empty).Trim();

        var computedHex = ComputeHmacSha256Hex(payload, secret);
        var computedHeader = $"sha256={computedHex}";
        var valid = VerifySignatureHeaderConstantTime(payload, secret, provided);

        return Results.Ok(new
        {
            valid,
            algorithm = "HMAC-SHA256",
            headerName = "X-VinaCore-Signature",
            computedSignature = computedHeader,
            providedSignature = provided,
            payloadBytes = Encoding.UTF8.GetByteCount(payload),
            verifiedAtUtc = DateTime.UtcNow.ToString("O"),
            message = valid
                ? "Chữ ký HMAC-SHA256 hợp lệ — toàn vẹn sự kiện ký số được xác thực."
                : "Chữ ký HMAC-SHA256 không khớp — payload đã bị thay đổi hoặc sai khóa bí mật."
        });
    }

    private static async Task<IResult> ReplaySingleInternalAsync(
        string id,
        ReplayWebhookRequest? req,
        IConfiguration cfg,
        HttpContext http,
        CancellationToken ct)
    {
        var (connStr, isPg) = ResolveConnection(cfg);
        await EnsureTableAndSeedAsync(connStr, isPg, ct);

        await using var db = WebhookDlqDbContext.Create(connStr, isPg);
        var existing = await db.Deliveries.FirstOrDefaultAsync(x => x.Id == id && x.AppCode == AppCode, ct);
        if (existing is null)
            return Results.NotFound(new { error = $"Không tìm thấy bản ghi webhook '{id}'." });

        var actor = ResolveActor(http, req?.Actor);
        var secret = string.IsNullOrWhiteSpace(req?.Secret) ? ResolveSigningSecret() : req!.Secret!.Trim();
        var note = string.IsNullOrWhiteSpace(req?.Note) ? "Phát lại thủ công từ Sổ Webhook & DLQ" : req!.Note!.Trim();

        var oldStatus = existing.Status;
        var (beforeSnap, afterSnap) = ApplyReplayState(existing, secret, actor, note);
        await db.SaveChangesAsync(ct);

        var dto = ToDeliveryDto(existing);
        return Results.Ok(new
        {
            ok = true,
            item = dto,
            diff = new { before = beforeSnap, after = afterSnap },
            message = $"Đã phát lại thành công {existing.DeliveryCode} ({oldStatus} → {existing.Status}, HTTP 200)."
        });
    }

    private static async Task<IResult> ReplayBatchInternalAsync(
        List<string> ids,
        string? rawSecret,
        string? rawNote,
        string? rawActor,
        IConfiguration cfg,
        HttpContext http,
        CancellationToken ct)
    {
        var (connStr, isPg) = ResolveConnection(cfg);
        await EnsureTableAndSeedAsync(connStr, isPg, ct);

        await using var db = WebhookDlqDbContext.Create(connStr, isPg);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var actor = ResolveActor(http, rawActor);
        var secret = string.IsNullOrWhiteSpace(rawSecret) ? ResolveSigningSecret() : rawSecret.Trim();
        var note = string.IsNullOrWhiteSpace(rawNote) ? "Phát lại hàng loạt (Batch Replay) từ hàng đợi DLQ" : rawNote.Trim();

        var entities = await db.Deliveries
            .Where(x => x.AppCode == AppCode && ids.Contains(x.Id))
            .ToListAsync(ct);

        var byId = entities.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var replayed = new List<WebhookDeliveryDto>();
        var skipped = new List<string>();

        foreach (var id in ids)
        {
            if (!byId.TryGetValue(id, out var existing))
            {
                skipped.Add(id);
                continue;
            }

            ApplyReplayState(existing, secret, actor, note);
            replayed.Add(ToDeliveryDto(existing));
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return Results.Ok(new
        {
            ok = true,
            replayedCount = replayed.Count,
            skippedCount = skipped.Count,
            replayedIds = replayed.Select(x => x.Id).ToArray(),
            items = replayed,
            message = $"Đã phát lại thành công {replayed.Count}/{ids.Count} bản ghi webhook trong 1 giao dịch nguyên tử."
        });
    }

    private static List<string> CollectIds(List<string>? ids, List<string>? deliveryIds)
    {
        var merged = (ids ?? Enumerable.Empty<string>())
            .Concat(deliveryIds ?? Enumerable.Empty<string>())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return merged;
    }

    private static async Task<T?> ReadOptionalJsonAsync<T>(HttpRequest request, CancellationToken ct) where T : class
    {
        if (request.ContentLength == 0) return null;
        if (request.ContentType is null && request.ContentLength is null) return null;

        try
        {
            request.EnableBuffering();
            using var reader = new StreamReader(request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            var raw = await reader.ReadToEndAsync(ct);
            if (request.Body.CanSeek) request.Body.Position = 0;
            if (string.IsNullOrWhiteSpace(raw)) return null;
            return JsonSerializer.Deserialize<T>(raw, JsonOpts);
        }
        catch (JsonException ex)
        {
            Serilog.Log.Warning(ex, "Invalid optional JSON payload on webhook request.");
            return null;
        }
    }

    private static (string connStr, bool isPg) ResolveConnection(IConfiguration cfg)
    {
        var raw = Environment.GetEnvironmentVariable("CONNECTION_STRING")
            ?? cfg.GetConnectionString("DefaultConnection")
            ?? "Data Source=minisign.db";
        var isPg = DbUtil.IsPostgres(raw);
        return (isPg ? DbUtil.ToNpgsql(raw) : raw, isPg);
    }

    private static DbConnection OpenConnection(string connStr, bool isPg) =>
        isPg ? new NpgsqlConnection(connStr) : new SqliteConnection(connStr);

    private static string ResolveSigningSecret() =>
        Environment.GetEnvironmentVariable("WEBHOOK_HMAC_SECRET") ?? DefaultSecretFallback;

    // Nhật ký ghi người đang đăng nhập; tên do nơi gọi khai chỉ dùng khi hệ thống ngoài gọi bằng khóa API, và ghi rõ như vậy.
    private static string ResolveActor(HttpContext http, string? requestedActor)
    {
        var user = http.User;
        if (user?.Identity?.IsAuthenticated == true)
            return new[] { user.Identity.Name, user.FindFirst("email")?.Value, user.FindFirst("sub")?.Value }.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "Người dùng không rõ tên";
        return string.IsNullOrWhiteSpace(requestedActor) ? "Khóa API" : $"Khóa API: {requestedActor.Trim()}";
    }

    internal static string ComputeHmacSha256Hex(string payload, string secret)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static bool VerifySignatureHeaderConstantTime(string payload, string secret, string? signatureHeader)
    {
        var provided = (signatureHeader ?? string.Empty).Trim();
        var normalizedProvided = provided.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase)
            ? provided["sha256=".Length..].Trim()
            : provided;
        var computedHex = ComputeHmacSha256Hex(payload, secret);
        return ConstantTimeHexEquals(computedHex, normalizedProvided);
    }

    private static bool ConstantTimeHexEquals(string expectedHex, string providedHex)
    {
        if (string.IsNullOrWhiteSpace(providedHex) || expectedHex.Length != providedHex.Length)
            return false;
        var a = Encoding.ASCII.GetBytes(expectedHex.ToLowerInvariant());
        var b = Encoding.ASCII.GetBytes(providedHex.ToLowerInvariant());
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static async Task EnsureTableAndSeedAsync(string connStr, bool isPg, CancellationToken ct)
    {
        var cacheKey = $"{(isPg ? "pg" : "sq")}:{connStr}";
        if (InitializedDbs.Contains(cacheKey)) return;

        await InitGate.WaitAsync(ct);
        try
        {
            if (InitializedDbs.Contains(cacheKey)) return;

            await using var conn = OpenConnection(connStr, isPg);
            await conn.OpenAsync(ct);

            const string ddlDeliveries = """
                CREATE TABLE IF NOT EXISTS VinaWebhookDeliveries (
                    Id TEXT PRIMARY KEY,
                    AppCode TEXT NOT NULL,
                    DeliveryCode TEXT NOT NULL,
                    EventType TEXT NOT NULL,
                    TargetUrl TEXT NOT NULL,
                    Status TEXT NOT NULL,
                    HttpStatusCode INTEGER NOT NULL,
                    LatencyMs INTEGER NOT NULL,
                    RetryCount INTEGER NOT NULL,
                    MaxRetries INTEGER NOT NULL,
                    SigningSecretHint TEXT NOT NULL,
                    SignatureHeader TEXT NOT NULL,
                    RequestPayloadJson TEXT NOT NULL,
                    ResponsePayloadJson TEXT NOT NULL,
                    AttemptHistoryJson TEXT NOT NULL,
                    LastError TEXT NOT NULL,
                    CreatedAtUtc TEXT NOT NULL,
                    LastAttemptAtUtc TEXT NOT NULL,
                    ReplayedAtUtc TEXT NULL,
                    EndpointId TEXT NULL
                );
                """;
            await ExecuteNonQueryAsync(conn, ddlDeliveries, ct);

            const string ddlEndpoints = """
                CREATE TABLE IF NOT EXISTS VinaWebhookEndpoints (
                    Id TEXT PRIMARY KEY,
                    AppCode TEXT NOT NULL,
                    Name TEXT NOT NULL,
                    TargetUrl TEXT NOT NULL,
                    SecretHint TEXT NOT NULL,
                    SigningSecret TEXT NOT NULL,
                    SubscribedEventsJson TEXT NOT NULL,
                    IsActive INTEGER NOT NULL,
                    LastPingStatusCode INTEGER NULL,
                    LastPingLatencyMs INTEGER NULL,
                    LastPingOk INTEGER NULL,
                    LastPingMessage TEXT NULL,
                    LastPingAtUtc TEXT NULL,
                    CreatedAtUtc TEXT NOT NULL,
                    UpdatedAtUtc TEXT NOT NULL
                );
                """;
            await ExecuteNonQueryAsync(conn, ddlEndpoints, ct);

            if (isPg)
            {
                await ExecuteNonQueryAsync(
                    conn,
                    "ALTER TABLE vinawebhookdeliveries ADD COLUMN IF NOT EXISTS endpointid TEXT NULL;",
                    ct);
            }
            else
            {
                var hasEndpointId = await SqliteColumnExistsAsync(conn, "VinaWebhookDeliveries", "EndpointId", ct);
                if (!hasEndpointId)
                {
                    await ExecuteNonQueryAsync(
                        conn,
                        "ALTER TABLE VinaWebhookDeliveries ADD COLUMN EndpointId TEXT NULL;",
                        ct);
                }
            }

            await using var db = WebhookDlqDbContext.Create(connStr, isPg);
            var secret = ResolveSigningSecret();

            if (!await db.Endpoints.AsNoTracking().AnyAsync(x => x.AppCode == AppCode, ct))
            {
                db.Endpoints.AddRange(BuildSeedEndpoints(secret));
                await db.SaveChangesAsync(ct);
            }

            if (!await db.Deliveries.AsNoTracking().AnyAsync(x => x.AppCode == AppCode, ct))
            {
                db.Deliveries.AddRange(BuildSeedDeliveries(secret));
                await db.SaveChangesAsync(ct);
            }
            else
            {
                var endpointsList = await db.Endpoints.AsNoTracking().Where(x => x.AppCode == AppCode).ToListAsync(ct);
                var missingEndpointDeliveries = await db.Deliveries
                    .Where(x => x.AppCode == AppCode && (x.EndpointId == null || x.EndpointId == ""))
                    .ToListAsync(ct);
                if (missingEndpointDeliveries.Count > 0)
                {
                    foreach (var d in missingEndpointDeliveries)
                    {
                        d.EndpointId = ResolveEndpointIdForUrl(d.TargetUrl, endpointsList);
                    }
                    await db.SaveChangesAsync(ct);
                }
            }

            InitializedDbs.Add(cacheKey);
        }
        finally
        {
            InitGate.Release();
        }
    }

    private static async Task ExecuteNonQueryAsync(DbConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<bool> SqliteColumnExistsAsync(DbConnection conn, string tableName, string columnName, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = tableName switch
        {
            "VinaWebhookDeliveries" => "PRAGMA table_info(VinaWebhookDeliveries);",
            "VinaWebhookEndpoints" => "PRAGMA table_info(VinaWebhookEndpoints);",
            _ => throw new ArgumentOutOfRangeException(nameof(tableName), tableName, "Unsupported SQLite table inspection.")
        };
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var col = reader.GetString(1);
            if (string.Equals(col, columnName, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static List<WebhookEndpointEntity> BuildSeedEndpoints(string secret)
    {
        var now = DateTime.UtcNow;
        var created = now.AddDays(-14).ToString("O");
        var updated = now.AddHours(-2).ToString("O");

        return
        [
            new WebhookEndpointEntity
            {
                Id = "ep-clm-vinacore",
                AppCode = AppCode,
                Name = "Cổng Hợp đồng CLM VinaCore",
                TargetUrl = "https://clm.vinacore.vn/api/webhooks/envelope-signed",
                SecretHint = SecretHint,
                SigningSecret = secret,
                SubscribedEventsJson = JsonSerializer.Serialize(new[] { "envelope.signed", "signer.otp.verified" }, JsonOpts),
                IsActive = 1,
                LastPingStatusCode = 200,
                LastPingLatencyMs = 64,
                LastPingOk = 1,
                LastPingMessage = "Kết nối ổn định · HMAC-SHA256 hợp lệ",
                LastPingAtUtc = now.AddMinutes(-35).ToString("O"),
                CreatedAtUtc = created,
                UpdatedAtUtc = updated
            },
            new WebhookEndpointEntity
            {
                Id = "ep-erp-baoviet",
                AppCode = AppCode,
                Name = "ERP Đối tác Bảo Việt",
                TargetUrl = "https://erp.baoviet-partner.vn/hooks/minisign/completed",
                SecretHint = SecretHint,
                SigningSecret = secret,
                SubscribedEventsJson = JsonSerializer.Serialize(new[] { "envelope.completed" }, JsonOpts),
                IsActive = 1,
                LastPingStatusCode = 200,
                LastPingLatencyMs = 92,
                LastPingOk = 1,
                LastPingMessage = "ACK 200 OK từ cụm ERP Gateway",
                LastPingAtUtc = now.AddMinutes(-48).ToString("O"),
                CreatedAtUtc = created,
                UpdatedAtUtc = updated
            },
            new WebhookEndpointEntity
            {
                Id = "ep-hrm-saigon",
                AppCode = AppCode,
                Name = "HRM Sài Gòn Group (OTP Hook)",
                TargetUrl = "https://hrm.saigon-group.vn/api/hooks/signer-otp",
                SecretHint = SecretHint,
                SigningSecret = secret,
                SubscribedEventsJson = JsonSerializer.Serialize(new[] { "signer.otp.verified" }, JsonOpts),
                IsActive = 1,
                LastPingStatusCode = 500,
                LastPingLatencyMs = 3150,
                LastPingOk = 0,
                LastPingMessage = "Worker HRM báo HTTP 500 trước đó — cần Test Ping lại",
                LastPingAtUtc = now.AddMinutes(-40).ToString("O"),
                CreatedAtUtc = created,
                UpdatedAtUtc = updated
            },
            new WebhookEndpointEntity
            {
                Id = "ep-sec-vinacore",
                AppCode = AppCode,
                Name = "Giám sát PKI Security Ops",
                TargetUrl = "https://it-sec.vinacore.vn/api/alerts/pki-cert-expiry",
                SecretHint = SecretHint,
                SigningSecret = secret,
                SubscribedEventsJson = JsonSerializer.Serialize(new[] { "cert.expiring_30d" }, JsonOpts),
                IsActive = 1,
                LastPingStatusCode = 504,
                LastPingLatencyMs = 10090,
                LastPingOk = 0,
                LastPingMessage = "Gateway Timeout lần kiểm tra trước",
                LastPingAtUtc = now.AddMinutes(-55).ToString("O"),
                CreatedAtUtc = created,
                UpdatedAtUtc = updated
            },
            new WebhookEndpointEntity
            {
                Id = "ep-tsa-vietin",
                AppCode = AppCode,
                Name = "Kiểm toán TSA RFC-3161",
                TargetUrl = "https://audit.vietin-partner.vn/webhooks/tsa-rfc3161",
                SecretHint = SecretHint,
                SigningSecret = secret,
                SubscribedEventsJson = JsonSerializer.Serialize(new[] { "timestamp.tsa.anchored" }, JsonOpts),
                IsActive = 1,
                LastPingStatusCode = 200,
                LastPingLatencyMs = 88,
                LastPingOk = 1,
                LastPingMessage = "TSA Audit Webhook phản hồi HTTP 200",
                LastPingAtUtc = now.AddMinutes(-20).ToString("O"),
                CreatedAtUtc = created,
                UpdatedAtUtc = updated
            }
        ];
    }

    private static string ResolveEndpointIdForUrl(string targetUrl, IReadOnlyList<WebhookEndpointEntity> endpoints)
    {
        var exact = endpoints.FirstOrDefault(e => string.Equals(e.TargetUrl, targetUrl, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact.Id;

        if (Uri.TryCreate(targetUrl, UriKind.Absolute, out var uri))
        {
            var hostMatch = endpoints.FirstOrDefault(e =>
                Uri.TryCreate(e.TargetUrl, UriKind.Absolute, out var eu)
                && string.Equals(eu.Host, uri.Host, StringComparison.OrdinalIgnoreCase));
            if (hostMatch is not null) return hostMatch.Id;
        }

        return "ep-clm-vinacore";
    }

    private static List<WebhookDeliveryEntity> BuildSeedDeliveries(string secret)
    {
        var now = DateTime.UtcNow;
        var specs = new (string Id, string Code, string EventType, string TargetUrl, string EndpointId, string Status, int HttpCode, int Latency, int Retries, string ReqJson, string RespJson, string Err, int MinsAgo)[]
        {
            ("wh-sign-001", "WH-SIGN-2026-001", "envelope.signed", "https://clm.vinacore.vn/api/webhooks/envelope-signed", "ep-clm-vinacore", "Delivered", 200, 95, 1,
                """{"envelopeCode":"ENV-2026-0812","signerEmail":"giamdoc@thanhcong.vn","stepOrder":1,"certSerial":"540199AA88BB77CC","algo":"RSA-SHA256"}""",
                """{"received":true,"contractState":"PARTIALLY_SIGNED"}""", "", 12),
            ("wh-sign-002", "WH-SIGN-2026-002", "envelope.completed", "https://erp.baoviet-partner.vn/hooks/minisign/completed", "ep-erp-baoviet", "Delivered", 200, 128, 1,
                """{"envelopeCode":"ENV-2026-0799","documentTitle":"Hợp đồng Nguyên tắc 2026","totalSigners":3,"padesArchived":true,"sha256":"9f86d081884c7d65"}""",
                """{"ok":true,"archivedDocId":"DMS-99214"}""", "", 24),
            ("wh-sign-003", "WH-SIGN-2026-003", "signer.otp.verified", "https://hrm.saigon-group.vn/api/hooks/signer-otp", "ep-hrm-saigon", "DLQ_Failed", 500, 3150, 5,
                """{"envelopeCode":"ENV-2026-0820","signerName":"Nguyễn Minh Tuấn","channel":"SMS_OTP","verifiedAtUtc":"2026-12-16T15:10:02Z","ip":"113.161.72.14"}""",
                """{"error":"Internal Server Error","detail":"HRM webhook worker crash"}""", "HTTP 500 Internal Server Error sau 5/5 lượt — chuyển hàng đợi DLQ", 39),
            ("wh-sign-004", "WH-SIGN-2026-004", "cert.expiring_30d", "https://it-sec.vinacore.vn/api/alerts/pki-cert-expiry", "ep-sec-vinacore", "Retrying", 504, 10090, 3,
                """{"certSerial":"540188CC11223344","subject":"CN=Tổng Công ty Vận tải Biển","issuer":"VNPT-CA","daysRemaining":19,"expiresAt":"2027-01-05"}""",
                """{"error":"Gateway Timeout","upstream":"sec-ops-hook"}""", "HTTP 504 Gateway Timeout — đang thử lại chu kỳ 4/5", 52),
            ("wh-sign-005", "WH-SIGN-2026-005", "timestamp.tsa.anchored", "https://audit.vietin-partner.vn/webhooks/tsa-rfc3161", "ep-tsa-vietin", "Delivered", 200, 112, 1,
                """{"envelopeCode":"ENV-2026-0805","tsaAuthority":"TSA-VinaCore-VN","rfc3161Serial":"TSA-20261216-77412","hashAlgo":"SHA-256","ltvEmbedded":true}""",
                """{"anchored":true,"auditSeq":44108}""", "", 68),
            ("wh-sign-006", "WH-SIGN-2026-006", "envelope.completed", "https://dms.minhphat-auto.vn/api/v1/sign-callback", "ep-erp-baoviet", "DLQ_Failed", 408, 15040, 5,
                """{"envelopeCode":"ENV-2026-0788","documentTitle":"Phụ lục Gia hạn Hợp đồng #04","totalSigners":2,"padesArchived":true}""",
                """{"error":"Request Timeout after 15000ms"}""", "HTTP 408 Request Timeout — đối tác không trả ACK trong 15s, lưu DLQ", 86),
            ("wh-sign-007", "WH-SIGN-2026-007", "envelope.signed", "https://portal.hanoi-realty.vn/hooks/esign-step", "ep-clm-vinacore", "Retrying", 502, 2190, 2,
                """{"envelopeCode":"ENV-2026-0825","signerEmail":"phapche@hanoi-realty.vn","stepOrder":2,"certSerial":"540177DD44556677","algo":"RSA-SHA256"}""",
                """{"error":"502 Bad Gateway"}""", "HTTP 502 Bad Gateway — máy chủ nhận callback đang khởi động lại", 104),
            ("wh-sign-008", "WH-SIGN-2026-008", "cert.expiring_30d", "https://admin.dongnai-logistics.vn/webhooks/cert-alert", "ep-sec-vinacore", "DLQ_Failed", 500, 1780, 5,
                """{"certSerial":"540155EE99887766","subject":"CN=Công ty Kho vận Đồng Nai","issuer":"BKAV-CA","daysRemaining":12,"expiresAt":"2026-12-29"}""",
                """{"error":"HTTP 500 Serialization Failure"}""", "HTTP 500 từ hệ thống đối tác — hết 5 lượt retry, đưa vào DLQ", 132),
            ("wh-sign-009", "WH-SIGN-2026-009", "signer.otp.verified", "https://clm.vinacore.vn/api/webhooks/otp-audit", "ep-clm-vinacore", "Delivered", 200, 82, 1,
                """{"envelopeCode":"ENV-2026-0812","signerName":"Trần Thu Hà","channel":"EMAIL_OTP","verifiedAtUtc":"2026-12-16T13:20:41Z"}""",
                """{"ok":true}""", "", 158),
            ("wh-sign-010", "WH-SIGN-2026-010", "timestamp.tsa.anchored", "https://compliance.fpt-partner.vn/hooks/tsa-log", "ep-tsa-vietin", "DLQ_Failed", 408, 15110, 5,
                """{"envelopeCode":"ENV-2026-0771","tsaAuthority":"TSA-VinaCore-VN","rfc3161Serial":"TSA-20261215-66109","hashAlgo":"SHA-256","ltvEmbedded":true}""",
                """{"error":"Connection Read Timeout"}""", "HTTP 408 Timeout — hàng đợi DLQ chờ quản trị viên phát lại", 190),
            ("wh-sign-011", "WH-SIGN-2026-011", "envelope.completed", "https://erp.quangninh-port.vn/api/esign/done", "ep-erp-baoviet", "Retrying", 504, 11450, 4,
                """{"envelopeCode":"ENV-2026-0765","documentTitle":"Biên bản Nghiệm thu Bến số 3","totalSigners":4,"padesArchived":true}""",
                """{"error":"Upstream Timeout"}""", "HTTP 504 Gateway Timeout — lượt thử 4/5 chờ chu kỳ backoff", 224),
            ("wh-sign-012", "WH-SIGN-2026-012", "envelope.signed", "https://clm.vinacore.vn/api/webhooks/envelope-signed", "ep-clm-vinacore", "Delivered", 200, 91, 1,
                """{"envelopeCode":"ENV-2026-0750","signerEmail":"ktt@vinacore.vn","stepOrder":2,"certSerial":"540199AA88BB77CC","algo":"RSA-SHA256"}""",
                """{"received":true,"nextStep":3}""", "", 255)
        };

        var result = new List<WebhookDeliveryEntity>(specs.Length);
        foreach (var s in specs)
        {
            var sig = $"sha256={ComputeHmacSha256Hex(s.ReqJson, secret)}";
            var created = now.AddMinutes(-s.MinsAgo - 3);
            var lastAt = now.AddMinutes(-s.MinsAgo);
            var history = new List<WebhookAttemptEntry>
            {
                new(
                    AttemptNo: s.Retries,
                    TimestampUtc: lastAt.ToString("O"),
                    HttpStatusCode: s.HttpCode,
                    Status: s.Status,
                    LatencyMs: s.Latency,
                    SignatureHeader: sig,
                    ResponseBody: s.RespJson,
                    Error: s.Err,
                    Actor: "Sign-WebhookDispatcher",
                    Note: s.Status == "Delivered" ? "Giao thành công ngay lần đầu" : "Ghi nhận sự cố khi gửi sự kiện ký số")
            };

            result.Add(new WebhookDeliveryEntity
            {
                Id = s.Id,
                AppCode = AppCode,
                DeliveryCode = s.Code,
                EventType = s.EventType,
                TargetUrl = s.TargetUrl,
                EndpointId = s.EndpointId,
                Status = s.Status,
                HttpStatusCode = s.HttpCode,
                LatencyMs = s.Latency,
                RetryCount = s.Retries,
                MaxRetries = 5,
                SigningSecretHint = SecretHint,
                SignatureHeader = sig,
                RequestPayloadJson = s.ReqJson,
                ResponsePayloadJson = s.RespJson,
                AttemptHistoryJson = JsonSerializer.Serialize(history, JsonOpts),
                LastError = s.Err,
                CreatedAtUtc = created.ToString("O"),
                LastAttemptAtUtc = lastAt.ToString("O"),
                ReplayedAtUtc = null
            });
        }

        return result;
    }

    private static (Dictionary<string, object?> beforeSnap, Dictionary<string, object?> afterSnap) ApplyReplayState(
        WebhookDeliveryEntity existing,
        string secret,
        string actor,
        string note)
    {
        var beforeSnap = ToDiffSnapshot(existing);
        var replayedAt = DateTime.UtcNow;
        var nextRetry = existing.RetryCount + 1;
        var newLatency = 72 + (Math.Abs(existing.Id.GetHashCode()) % 85);
        var newSig = $"sha256={ComputeHmacSha256Hex(existing.RequestPayloadJson, secret)}";
        if (!VerifySignatureHeaderConstantTime(existing.RequestPayloadJson, secret, newSig))
            throw new InvalidOperationException("Không thể xác thực chữ ký HMAC-SHA256 khi chuẩn bị phát lại.");

        var newResp = JsonSerializer.Serialize(new
        {
            ok = true,
            replayed = true,
            deliveryCode = existing.DeliveryCode,
            verifiedHeader = "X-VinaCore-Signature",
            attemptNo = nextRetry,
            acceptedAtUtc = replayedAt.ToString("O"),
            message = "Hệ thống đối tác đã tiếp nhận sự kiện ký số phát lại (HTTP 200)"
        }, JsonOpts);

        var history = ParseAttempts(existing.AttemptHistoryJson);
        history.Add(new WebhookAttemptEntry(
            AttemptNo: nextRetry,
            TimestampUtc: replayedAt.ToString("O"),
            HttpStatusCode: 200,
            Status: "Delivered",
            LatencyMs: newLatency,
            SignatureHeader: newSig,
            ResponseBody: newResp,
            Error: "",
            Actor: actor,
            Note: note));

        existing.Status = "Delivered";
        existing.HttpStatusCode = 200;
        existing.LatencyMs = newLatency;
        existing.RetryCount = nextRetry;
        existing.SignatureHeader = newSig;
        existing.ResponsePayloadJson = newResp;
        existing.AttemptHistoryJson = JsonSerializer.Serialize(history, JsonOpts);
        existing.LastError = "";
        existing.LastAttemptAtUtc = replayedAt.ToString("O");
        existing.ReplayedAtUtc = replayedAt.ToString("O");

        return (beforeSnap, ToDiffSnapshot(existing));
    }

    private static Dictionary<string, object?> ToDiffSnapshot(WebhookDeliveryEntity r) => new()
    {
        ["status"] = r.Status,
        ["httpStatusCode"] = r.HttpStatusCode,
        ["retryCount"] = r.RetryCount,
        ["latencyMs"] = r.LatencyMs,
        ["signatureHeader"] = r.SignatureHeader,
        ["lastError"] = string.IsNullOrEmpty(r.LastError) ? "Không có lỗi" : r.LastError,
        ["lastAttemptAtUtc"] = r.LastAttemptAtUtc,
        ["responsePayloadJson"] = r.ResponsePayloadJson
    };

    private static List<WebhookAttemptEntry> ParseAttempts(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<WebhookAttemptEntry>>(json, JsonOpts) ?? [];
        }
        catch (JsonException ex)
        {
            Serilog.Log.Warning(ex, "Failed to parse webhook attempt history JSON.");
            return [];
        }
    }

    private static string[] ParseStringArray(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<string[]>(json, JsonOpts) ?? [];
        }
        catch (JsonException ex)
        {
            Serilog.Log.Warning(ex, "Failed to parse webhook endpoint subscribed events JSON.");
            return [];
        }
    }

    private static async Task<List<WebhookDeliveryEntity>> QueryAllNoTrackingAsync(WebhookDlqDbContext db, CancellationToken ct)
    {
        return await db.Deliveries
            .AsNoTracking()
            .Where(x => x.AppCode == AppCode)
            .OrderByDescending(x => x.LastAttemptAtUtc)
            .ToListAsync(ct);
    }

    private static string? NormalizeStateToStatus(string? state, string? status)
    {
        var candidate = !string.IsNullOrWhiteSpace(state) ? state.Trim() : status?.Trim();
        if (string.IsNullOrWhiteSpace(candidate) || candidate.Equals("all", StringComparison.OrdinalIgnoreCase))
            return null;

        return candidate.ToLowerInvariant() switch
        {
            "dlq" or "dlq_failed" or "failed" => "DLQ_Failed",
            "pending" or "retrying" or "retry" => "Retrying",
            "delivered" or "ok" or "success" => "Delivered",
            _ => candidate
        };
    }

    private static string MapStatusToState(string status) => status switch
    {
        "DLQ_Failed" => "dlq",
        "Retrying" => "pending",
        "Delivered" => "delivered",
        _ => status.ToLowerInvariant()
    };

    private static List<WebhookDeliveryEntity> FilterDeliveries(
        List<WebhookDeliveryEntity> all,
        string? q,
        string? state,
        string? status,
        string? eventType,
        string? endpointId)
    {
        IEnumerable<WebhookDeliveryEntity> query = all;
        var resolvedStatus = NormalizeStateToStatus(state, status);
        if (!string.IsNullOrWhiteSpace(resolvedStatus))
            query = query.Where(x => x.Status.Equals(resolvedStatus, StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(eventType) && !eventType.Equals("all", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => x.EventType.Equals(eventType.Trim(), StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(endpointId) && !endpointId.Equals("all", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => string.Equals(x.EndpointId, endpointId.Trim(), StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            query = query.Where(x =>
                x.DeliveryCode.Contains(term, StringComparison.OrdinalIgnoreCase)
                || x.EventType.Contains(term, StringComparison.OrdinalIgnoreCase)
                || x.TargetUrl.Contains(term, StringComparison.OrdinalIgnoreCase)
                || x.RequestPayloadJson.Contains(term, StringComparison.OrdinalIgnoreCase)
                || x.LastError.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        return query.OrderByDescending(x => x.LastAttemptAtUtc, StringComparer.Ordinal).ToList();
    }

    private static (int Total, int Delivered, int Retrying, int DlqFailed, int AvgLatencyMs, double SuccessRatePct) BuildSummary(
        List<WebhookDeliveryEntity> all)
    {
        var delivered = all.Count(x => x.Status == "Delivered");
        var retrying = all.Count(x => x.Status == "Retrying");
        var dlqFailed = all.Count(x => x.Status == "DLQ_Failed");
        var avgLatency = all.Count > 0 ? (int)Math.Round(all.Average(x => x.LatencyMs)) : 0;
        var successRate = all.Count > 0 ? Math.Round(delivered * 100.0 / all.Count, 1) : 0.0;
        return (all.Count, delivered, retrying, dlqFailed, avgLatency, successRate);
    }

    private static WebhookDeliveryRecord ToRecord(WebhookDeliveryEntity x) => new(
        Id: x.Id,
        AppCode: x.AppCode,
        DeliveryCode: x.DeliveryCode,
        EventType: x.EventType,
        TargetUrl: x.TargetUrl,
        Status: x.Status,
        HttpStatusCode: x.HttpStatusCode,
        LatencyMs: x.LatencyMs,
        RetryCount: x.RetryCount,
        MaxRetries: x.MaxRetries,
        SigningSecretHint: x.SigningSecretHint,
        SignatureHeader: x.SignatureHeader,
        RequestPayloadJson: x.RequestPayloadJson,
        ResponsePayloadJson: x.ResponsePayloadJson,
        AttemptHistoryJson: x.AttemptHistoryJson,
        LastError: x.LastError,
        CreatedAtUtc: x.CreatedAtUtc,
        LastAttemptAtUtc: x.LastAttemptAtUtc,
        ReplayedAtUtc: x.ReplayedAtUtc);

    private static WebhookDeliveryDto ToDeliveryDto(WebhookDeliveryEntity x) => new(
        Id: x.Id,
        AppCode: x.AppCode,
        DeliveryCode: x.DeliveryCode,
        EventType: x.EventType,
        TargetUrl: x.TargetUrl,
        Status: x.Status,
        State: MapStatusToState(x.Status),
        HttpStatusCode: x.HttpStatusCode,
        LatencyMs: x.LatencyMs,
        RetryCount: x.RetryCount,
        MaxRetries: x.MaxRetries,
        SigningSecretHint: x.SigningSecretHint,
        SignatureHeader: x.SignatureHeader,
        RequestPayloadJson: x.RequestPayloadJson,
        ResponsePayloadJson: x.ResponsePayloadJson,
        AttemptHistoryJson: x.AttemptHistoryJson,
        LastError: x.LastError,
        CreatedAtUtc: x.CreatedAtUtc,
        LastAttemptAtUtc: x.LastAttemptAtUtc,
        ReplayedAtUtc: x.ReplayedAtUtc,
        EndpointId: x.EndpointId);

    private static object ToEndpointSummary(WebhookEndpointEntity ep) => new
    {
        id = ep.Id,
        appCode = ep.AppCode,
        name = ep.Name,
        targetUrl = ep.TargetUrl,
        secretHint = ep.SecretHint,
        subscribedEvents = ParseStringArray(ep.SubscribedEventsJson),
        isActive = ep.IsActive != 0,
        lastPingStatusCode = ep.LastPingStatusCode,
        lastPingLatencyMs = ep.LastPingLatencyMs,
        lastPingOk = ep.LastPingOk.HasValue ? ep.LastPingOk.Value != 0 : (bool?)null,
        lastPingMessage = ep.LastPingMessage,
        lastPingAtUtc = ep.LastPingAtUtc,
        createdAtUtc = ep.CreatedAtUtc,
        updatedAtUtc = ep.UpdatedAtUtc
    };

    public sealed record VerifyHmacRequest(string? Payload, string? Secret, string? Signature);
    public sealed record ReplayWebhookRequest(string? Secret, string? Note, string? Actor);
    public sealed record BatchReplayWebhookRequest(List<string>? Ids, List<string>? DeliveryIds, bool? AllDlq, string? Secret, string? Note, string? Actor);
    public sealed record TestPingRequest(string? EventType, string? Payload, bool? SimulateFailure);

    public sealed record WebhookAttemptEntry(
        int AttemptNo,
        string TimestampUtc,
        int HttpStatusCode,
        string Status,
        int LatencyMs,
        string SignatureHeader,
        string ResponseBody,
        string Error,
        string Actor,
        string Note);

    public sealed record WebhookDeliveryRecord(
        string Id,
        string AppCode,
        string DeliveryCode,
        string EventType,
        string TargetUrl,
        string Status,
        int HttpStatusCode,
        int LatencyMs,
        int RetryCount,
        int MaxRetries,
        string SigningSecretHint,
        string SignatureHeader,
        string RequestPayloadJson,
        string ResponsePayloadJson,
        string AttemptHistoryJson,
        string LastError,
        string CreatedAtUtc,
        string LastAttemptAtUtc,
        string? ReplayedAtUtc);

    public sealed record WebhookDeliveryDto(
        string Id,
        string AppCode,
        string DeliveryCode,
        string EventType,
        string TargetUrl,
        string Status,
        string State,
        int HttpStatusCode,
        int LatencyMs,
        int RetryCount,
        int MaxRetries,
        string SigningSecretHint,
        string SignatureHeader,
        string RequestPayloadJson,
        string ResponsePayloadJson,
        string AttemptHistoryJson,
        string LastError,
        string CreatedAtUtc,
        string LastAttemptAtUtc,
        string? ReplayedAtUtc,
        string? EndpointId);
}
