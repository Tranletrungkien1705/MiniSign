using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using VinaCore.Core.Data;

namespace VinaCore.Core.Mesh;

public static class VinaEventMeshHeaders
{
    public const string Source = "X-Vina-Mesh-Source";
    public const string EventId = "X-Vina-Mesh-EventId";
    public const string Timestamp = "X-Vina-Mesh-Timestamp";
    public const string Signature = "X-Vina-Mesh-Signature";

    public const int DefaultReplayWindowSeconds = 300;
    public const int MaxPayloadBytes = 1024 * 1024; // 1 MB
    public const string HttpClientName = "VinaEventMesh";
    public const string SecretEnvVar = "VINACORE_MESH_SECRET";
    public const string MiniGeoInternalUrlEnvVar = "MINIGEO_INTERNAL_URL";
    public const string AllowedHostsEnvVar = "VINACORE_MESH_ALLOWED_HOSTS";
    public const string DefaultDevSecret = "vinacore-mesh-dev-signing-key-2026";
}

public static class VinaMeshCanonicalTopics
{
    public const string DmsOrderInvoiceRequested = "dms.order.invoice_requested";
    public const string HrPayrollLocked334338 = "hr.payroll.locked_334_338";
    public const string OpsHubLeadConverted = "opshub.lead.converted";
    public const string GeoAddressNormalizeVn2025 = "geo.address.normalize_vn2025";

    public static readonly IReadOnlyList<VinaMeshTopicDescriptor> All =
    [
        new(
            Topic: DmsOrderInvoiceRequested,
            Producer: "MiniDMS",
            Consumers: ["QinvoiceLite"],
            Standard: "NĐ 70/2025 · TT78",
            Description: "Đơn bán xe/phụ tùng đại lý sẵn sàng phát hành hóa đơn điện tử chuẩn NĐ 70/2025."),
        new(
            Topic: HrPayrollLocked334338,
            Producer: "MiniHR",
            Consumers: ["MiniAccounting"],
            Standard: "TT200/TT133 · TK 334/338",
            Description: "Chốt bảng lương 3 bước đẩy chứng từ định khoản Nợ/Có tài khoản 334 & 338."),
        new(
            Topic: OpsHubLeadConverted,
            Producer: "PersonalOpsHub",
            Consumers: ["MiniCSKH", "MiniDMS"],
            Standard: "VinaCore B2B Lead Sync",
            Description: "Đồng bộ cơ hội khách hàng B2B đủ điều kiện từ PersonalOpsHub sang MiniCSKH / MiniDMS."),
        new(
            Topic: GeoAddressNormalizeVn2025,
            Producer: "AllVinaCoreApps",
            Consumers: ["MiniGeo", "VinaCoreMeshCache"],
            Standard: "VN 2025 · 63→34 Tỉnh 2 Cấp",
            Description: "Chuẩn hóa địa chỉ 63 tỉnh (3 cấp) sang 34 tỉnh/TP 2025 (2 cấp, bỏ cấp quận/huyện).")
    ];
}

public sealed record VinaMeshTopicDescriptor(
    string Topic,
    string Producer,
    string[] Consumers,
    string Standard,
    string Description);

public sealed record VinaMeshPublishRequest(
    string Topic,
    JsonElement? Payload = null,
    string? EventId = null,
    string? SourceApp = null,
    string? TargetApp = null,
    string? TargetBaseUrl = null,
    string? CorrelationId = null);

public sealed record VinaMeshEventRecord(
    string EventId,
    string Direction,
    string Topic,
    string SourceApp,
    string TargetApp,
    string? CorrelationId,
    string PayloadHash,
    long TimestampUnixSeconds,
    string Status,
    double LatencyMs,
    DateTimeOffset RecordedAtUtc,
    string? TargetUrl = null,
    int? DeliveryHttpStatus = null,
    string? CanonicalSummary = null,
    string? ErrorMessage = null,
    JsonElement? Payload = null);

public sealed record VinaMeshGeoConvertItemRequest(
    string? OldProvince63 = null,
    string? OldDistrict = null,
    string? OldWard = null,
    string? Street = null,
    string? Province = null,
    string? District = null,
    string? Ward = null,
    string? FullAddress = null);

public sealed record VinaMeshGeoConvertRequest(
    string? OldProvince63 = null,
    string? OldDistrict = null,
    string? OldWard = null,
    string? Street = null,
    string? Province = null,
    string? District = null,
    string? Ward = null,
    string? FullAddress = null,
    List<VinaMeshGeoConvertItemRequest>? Items = null);

public sealed record VinaMeshGeoConvertResult(
    bool Matched,
    string OldProvince63,
    string OldDistrict,
    string OldWard,
    string Street,
    string NewProvince34,
    string NewProvinceCode34,
    string NewWard2Tier,
    string DroppedDistrict,
    bool DistrictDropped,
    string NormalizedAddress2Tier,
    string LogisticsZone,
    string TaxAuthorityCode,
    string Region,
    bool IsMerged,
    string EffectiveDate,
    string MergedNote,
    int ConfidencePct,
    string Source,
    // Bảng kèm sẵn chỉ có cấp tỉnh, nên Matched không có nghĩa phường/xã có thật.
    bool WardVerified = false);

/// <summary>
/// Cryptographic HMAC-SHA256 signing, constant-time verification, replay-window enforcement,
/// and SHA-256 payload hashing for the VinaCore Cross-App Event Mesh.
/// </summary>
/// <summary>Sự kiện đã nhận phát nhưng đích chưa xác nhận; còn trong bảng VinaCoreMeshOutbox cho tới khi gửi được.</summary>
public sealed record VinaMeshPendingEvent(
    string EventId, string Topic, string SourceApp, string TargetUrl, int Attempts, DateTimeOffset NextAttemptAtUtc,
    string? LastError, DateTimeOffset CreatedAtUtc, [property: System.Text.Json.Serialization.JsonIgnore] string Body);

public sealed record VinaMeshDelivery(int? HttpStatus, string? Error, string? ResponseText);

public static class VinaEventMeshCrypto
{
    // Thiếu khóa cấu hình thì ký bằng khóa ngẫu nhiên của tiến trình: tự gọi mình vẫn chạy, không ai ngoài giả được sự kiện.
    private static readonly string ProcessSecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    /// <summary>Máy chủ thật chưa đặt VINACORE_MESH_SECRET: gửi đi chắc chắn bị từ chối.</summary>
    public static bool IsSigningKeyMissing => ResolveSigningSecret() == ProcessSecret;

    public static string ResolveSigningSecret()
    {
        var configured = Environment.GetEnvironmentVariable(VinaEventMeshHeaders.SecretEnvVar);
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured.Trim();
        }
        return string.Equals(Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"), "Development", StringComparison.OrdinalIgnoreCase)
            ? VinaEventMeshHeaders.DefaultDevSecret
            : ProcessSecret;
    }

    public static string BuildSigningInput(long timestampUnixSeconds, string eventId, string rawBody)
        => $"{timestampUnixSeconds}.{eventId}.{rawBody}";

    public static string ComputeSignature(string secret, long timestampUnixSeconds, string eventId, string rawBody)
    {
        var keyBytes = Encoding.UTF8.GetBytes(secret);
        var msgBytes = Encoding.UTF8.GetBytes(BuildSigningInput(timestampUnixSeconds, eventId, rawBody));
        var mac = HMACSHA256.HashData(keyBytes, msgBytes);
        return "sha256=" + Convert.ToHexString(mac).ToLowerInvariant();
    }

    public static string ComputePayloadHash(string rawBody)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(rawBody));
        return "sha256:" + Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool IsTimestampWithinReplayWindow(
        long timestampUnixSeconds,
        DateTimeOffset? nowUtc = null,
        int replayWindowSeconds = VinaEventMeshHeaders.DefaultReplayWindowSeconds)
    {
        var now = (nowUtc ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        return Math.Abs(now - timestampUnixSeconds) <= replayWindowSeconds;
    }

    public static bool VerifySignature(
        string secret,
        long timestampUnixSeconds,
        string eventId,
        string rawBody,
        string? providedSignature)
    {
        if (string.IsNullOrWhiteSpace(secret) ||
            string.IsNullOrWhiteSpace(eventId) ||
            string.IsNullOrWhiteSpace(providedSignature))
        {
            return false;
        }

        const string prefix = "sha256=";
        var trimmed = providedSignature.Trim();
        if (!trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var hexPart = trimmed[prefix.Length..];
        if (hexPart.Length != 64 || !IsValidHex(hexPart))
        {
            return false;
        }

        var providedBytes = Convert.FromHexString(hexPart);
        var keyBytes = Encoding.UTF8.GetBytes(secret);
        var msgBytes = Encoding.UTF8.GetBytes(BuildSigningInput(timestampUnixSeconds, eventId, rawBody));
        var expectedBytes = HMACSHA256.HashData(keyBytes, msgBytes);

        return CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }

    private static bool IsValidHex(string value)
    {
        foreach (var ch in value)
        {
            var ok = (ch >= '0' && ch <= '9') ||
                     (ch >= 'a' && ch <= 'f') ||
                     (ch >= 'A' && ch <= 'F');
            if (!ok) return false;
        }
        return true;
    }
}

/// <summary>
/// Thread-safe zero-dependency in-memory ring buffer &amp; idempotent EventId deduplication store
/// for Cross-App Event Mesh inbox and outbox records. Works on every VinaCore app without DbContext.
/// </summary>
public sealed class VinaEventMeshStore
{
    public const int MaxRingSize = 500;
    public const int MaxDedupEntries = 5000;
    /// <summary>Sự kiện không gửi được quá lâu thì bỏ (có ghi log lỗi) để bảng không phình.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    private readonly ConcurrentQueue<VinaMeshEventRecord> _inbox = new();
    private readonly ConcurrentQueue<VinaMeshEventRecord> _outbox = new();
    private readonly ConcurrentDictionary<string, VinaMeshEventRecord> _inboxByEventId = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _dedupEvictionOrder = new();

    private readonly VinaDbConnectionPool _pool;
    private readonly SemaphoreSlim _schemaGate = new(1, 1);
    private bool _schemaReady;

    public VinaEventMeshStore(string? systemCode = null, string? connectionString = null)
    {
        AppName = string.IsNullOrWhiteSpace(systemCode) ? "VinaCore" : systemCode.Trim();
        _pool = new VinaDbConnectionPool(string.IsNullOrWhiteSpace(connectionString) ? "Data Source=:memory:" : connectionString);
    }

    /// <summary>true lúc mới chạy (có thể còn sự kiện từ lần chạy trước) và khi hàng chờ còn sự kiện.</summary>
    public bool MayHavePending { get; private set; } = true;

    public string AppName { get; }
    public int InboxCount => _inbox.Count;
    public int OutboxCount => _outbox.Count;
    public int DedupCacheSize => _inboxByEventId.Count;

    public bool TryRecordInboxIdempotent(VinaMeshEventRecord record, out VinaMeshEventRecord existing)
    {
        if (!_inboxByEventId.TryAdd(record.EventId, record))
        {
            existing = _inboxByEventId.TryGetValue(record.EventId, out var found) ? found : record;
            return false;
        }

        _dedupEvictionOrder.Enqueue(record.EventId);
        while (_dedupEvictionOrder.Count > MaxDedupEntries && _dedupEvictionOrder.TryDequeue(out var oldestKey))
        {
            _inboxByEventId.TryRemove(oldestKey, out _);
        }

        _inbox.Enqueue(record);
        while (_inbox.Count > MaxRingSize)
        {
            _inbox.TryDequeue(out _);
        }

        existing = record;
        return true;
    }

    public void RecordOutbox(VinaMeshEventRecord record)
    {
        _outbox.Enqueue(record);
        while (_outbox.Count > MaxRingSize)
        {
            _outbox.TryDequeue(out _);
        }
    }

    /// <summary>Ghi vào hàng chờ trước khi gửi, để máy chủ tắt giữa chừng vẫn không mất sự kiện.</summary>
    public async Task EnqueueAsync(VinaMeshPendingEvent e, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct);
        await _pool.ExecuteAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO "VinaCoreMeshOutbox" ("AppCode", "EventId", "Topic", "SourceApp", "TargetUrl", "Attempts", "NextAttemptAt", "LastError", "CreatedAt", "Body")
                VALUES (@app, @id, @topic, @source, @url, @attempts, @next, @error, @created, @body)
                ON CONFLICT ("AppCode", "EventId", "TargetUrl") DO NOTHING
                """;
            VinaDbUtil.AddParameter(cmd, "@app", AppName);
            VinaDbUtil.AddParameter(cmd, "@id", e.EventId);
            VinaDbUtil.AddParameter(cmd, "@topic", e.Topic);
            VinaDbUtil.AddParameter(cmd, "@source", e.SourceApp);
            VinaDbUtil.AddParameter(cmd, "@url", e.TargetUrl);
            VinaDbUtil.AddParameter(cmd, "@attempts", e.Attempts);
            VinaDbUtil.AddParameter(cmd, "@next", e.NextAttemptAtUtc.ToUnixTimeSeconds());
            VinaDbUtil.AddParameter(cmd, "@error", e.LastError);
            VinaDbUtil.AddParameter(cmd, "@created", e.CreatedAtUtc.ToUnixTimeSeconds());
            VinaDbUtil.AddParameter(cmd, "@body", e.Body);
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);
        MayHavePending = true;
    }

    public Task<IReadOnlyList<VinaMeshPendingEvent>> GetPendingAsync(int limit = 50, CancellationToken ct = default) =>
        _pool.ExecuteAsync<IReadOnlyList<VinaMeshPendingEvent>>(async conn =>
        {
            // Chỉ hỏi, không tạo bảng: tạo bảng sớm trên cơ sở dữ liệu trống làm EnsureCreated của app bỏ qua các bảng của nó.
            await using (var exists = conn.CreateCommand())
            {
                exists.CommandText = _pool.IsPostgreSql
                    ? """SELECT COUNT(*) WHERE to_regclass('"VinaCoreMeshOutbox"') IS NOT NULL"""
                    : "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'VinaCoreMeshOutbox'";
                if (Convert.ToInt64(await exists.ExecuteScalarAsync(ct)) == 0) return [];
            }

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT "EventId", "Topic", "SourceApp", "TargetUrl", "Attempts", "NextAttemptAt", "LastError", "CreatedAt", "Body"
                FROM "VinaCoreMeshOutbox" WHERE "AppCode" = @app ORDER BY "NextAttemptAt", "CreatedAt" LIMIT {Math.Clamp(limit, 1, 200)}
                """;
            VinaDbUtil.AddParameter(cmd, "@app", AppName);
            var list = new List<VinaMeshPendingEvent>();
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                list.Add(new VinaMeshPendingEvent(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), Convert.ToInt32(r.GetValue(4)),
                    DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(5)), r.IsDBNull(6) ? null : r.GetString(6),
                    DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(7)), r.GetString(8)));
            }
            return list;
        }, ct);

    /// <summary>Gửi một sự kiện trong hàng chờ: thành công thì xóa khỏi hàng, không thì giữ lại, lần sau cách xa dần (tối đa 1 giờ).</summary>
    public async Task<VinaMeshDelivery> SendPendingAsync(VinaMeshPendingEvent e, HttpClient client, ILogger? logger, CancellationToken ct = default)
    {
        if (VinaEventMeshCrypto.IsSigningKeyMissing)
        {
            logger?.LogWarning("Thiếu {Variable}: sự kiện {EventId} ({Topic}) CHƯA gửi tới {Target}, đang nằm trong hàng chờ.",
                VinaEventMeshHeaders.SecretEnvVar, e.EventId, e.Topic, e.TargetUrl);
            return new VinaMeshDelivery(null, $"Máy chủ chưa đặt {VinaEventMeshHeaders.SecretEnvVar}. Sự kiện đã lưu, sẽ gửi khi có khóa.", null);
        }

        // Hai tiến trình cùng chạy: ai tăng được số lần thử thì người đó gửi.
        var next = DateTimeOffset.UtcNow.AddSeconds(Math.Min(3600, 60 * Math.Pow(2, Math.Min(e.Attempts, 6))));
        if (await UpdateAsync("""UPDATE "VinaCoreMeshOutbox" SET "NextAttemptAt" = @next, "Attempts" = "Attempts" + 1""", """ AND "Attempts" = @attempts""",
                e, ("@next", next.ToUnixTimeSeconds()), ("@attempts", e.Attempts)) == 0)
        {
            return new VinaMeshDelivery(null, "Sự kiện này đang được gửi.", null);
        }

        int? status = null;
        string? text = null, error;
        try
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using var req = new HttpRequestMessage(HttpMethod.Post, e.TargetUrl) { Content = new StringContent(e.Body, Encoding.UTF8, "application/json") };
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            req.Headers.TryAddWithoutValidation(VinaEventMeshHeaders.Source, e.SourceApp);
            req.Headers.TryAddWithoutValidation(VinaEventMeshHeaders.EventId, e.EventId);
            req.Headers.TryAddWithoutValidation(VinaEventMeshHeaders.Timestamp, now.ToString(CultureInfo.InvariantCulture));
            req.Headers.TryAddWithoutValidation(VinaEventMeshHeaders.Signature,
                VinaEventMeshCrypto.ComputeSignature(VinaEventMeshCrypto.ResolveSigningSecret(), now, e.EventId, e.Body));

            using var resp = await client.SendAsync(req, ct);
            status = (int)resp.StatusCode;
            text = await resp.Content.ReadAsStringAsync(ct);
            error = resp.IsSuccessStatusCode ? null : $"Peer trả HTTP {status}.";
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException or IOException)
        {
            error = $"Không thể kết nối đích nhận sự kiện: {ex.Message}";
        }

        if (error is null)
        {
            await UpdateAsync("""DELETE FROM "VinaCoreMeshOutbox" """, "", e);
            return new VinaMeshDelivery(status, null, text);
        }

        logger?.LogWarning("Sự kiện {EventId} ({Topic}) chưa gửi được tới {Target}: {Error} Đã giữ trong hàng chờ, gửi lại lúc {Next:O}. {Hint}",
            e.EventId, e.Topic, e.TargetUrl, error, next, status is 401 or 403 ? $"Kiểm {VinaEventMeshHeaders.SecretEnvVar} ở hai máy chủ có giống nhau không." : "");
        await UpdateAsync("""UPDATE "VinaCoreMeshOutbox" SET "LastError" = @error""", "", e, ("@error", error));
        return new VinaMeshDelivery(status, error, text);
    }

    /// <summary>Gửi lại các sự kiện tới hẹn. Trả số sự kiện gửi được.</summary>
    public async Task<int> RetryPendingAsync(HttpClient client, ILogger? logger, CancellationToken ct = default)
    {
        var waiting = await GetPendingAsync(200, ct);
        foreach (var old in waiting.Where(e => e.CreatedAtUtc < DateTimeOffset.UtcNow - MaxAge))
        {
            await UpdateAsync("""DELETE FROM "VinaCoreMeshOutbox" """, "", old);
            logger?.LogError("BỎ sự kiện {EventId} ({Topic}) tới {Target}: {Days} ngày vẫn chưa gửi được, đã thử {Attempts} lần. Lỗi cuối: {Error}",
                old.EventId, old.Topic, old.TargetUrl, MaxAge.TotalDays, old.Attempts, old.LastError ?? $"thiếu {VinaEventMeshHeaders.SecretEnvVar}");
        }
        waiting = waiting.Where(e => e.CreatedAtUtc >= DateTimeOffset.UtcNow - MaxAge).ToList();
        MayHavePending = waiting.Count > 0;
        if (waiting.Count == 0) return 0;
        if (VinaEventMeshCrypto.IsSigningKeyMissing)
        {
            logger?.LogWarning("Thiếu {Variable}: {Count} sự kiện liên ứng dụng đang chờ gửi. Đặt cùng một khóa cho mọi app rồi khởi động lại.",
                VinaEventMeshHeaders.SecretEnvVar, waiting.Count);
            return 0;
        }

        var sent = 0;
        foreach (var e in waiting.Where(e => e.NextAttemptAtUtc <= DateTimeOffset.UtcNow))
        {
            if ((await SendPendingAsync(e, client, logger, ct)).Error is null) sent++;
        }
        if (sent > 0) logger?.LogInformation("Đã gửi lại {Count} sự kiện liên ứng dụng trong hàng chờ.", sent);
        return sent;
    }

    // Không nhận CancellationToken: người gọi bỏ ngang thì hàng chờ vẫn phải đúng.
    private Task<int> UpdateAsync(string sql, string extra, VinaMeshPendingEvent e, params (string Name, object Value)[] values) =>
        _pool.ExecuteAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql + """ WHERE "AppCode" = @app AND "EventId" = @id AND "TargetUrl" = @url""" + extra;
            VinaDbUtil.AddParameter(cmd, "@app", AppName);
            VinaDbUtil.AddParameter(cmd, "@id", e.EventId);
            VinaDbUtil.AddParameter(cmd, "@url", e.TargetUrl);
            foreach (var (name, value) in values) VinaDbUtil.AddParameter(cmd, name, value);
            return await cmd.ExecuteNonQueryAsync();
        });

    private async Task EnsureSchemaAsync(CancellationToken ct)
    {
        if (_schemaReady) return;
        await _schemaGate.WaitAsync(ct);
        try
        {
            if (_schemaReady) return;
            await _pool.ExecuteAsync(async conn =>
            {
                await VinaSafeMigrator.ExecuteDdlAsync(conn, """
                    CREATE TABLE IF NOT EXISTS "VinaCoreMeshOutbox" (
                        "AppCode" TEXT NOT NULL,
                        "EventId" TEXT NOT NULL,
                        "Topic" TEXT NOT NULL,
                        "SourceApp" TEXT NOT NULL,
                        "TargetUrl" TEXT NOT NULL,
                        "Attempts" INTEGER NOT NULL,
                        "NextAttemptAt" BIGINT NOT NULL,
                        "LastError" TEXT NULL,
                        "CreatedAt" BIGINT NOT NULL,
                        "Body" TEXT NOT NULL,
                        PRIMARY KEY ("AppCode", "EventId", "TargetUrl")
                    );
                    """, ct);
            }, ct);
            _schemaReady = true;
        }
        finally
        {
            _schemaGate.Release();
        }
    }

    public IReadOnlyList<VinaMeshEventRecord> GetInbox(string? topic = null, string? sourceApp = null, int limit = 50)
        => QueryRing(_inbox, topic, sourceApp, limit);

    public IReadOnlyList<VinaMeshEventRecord> GetOutbox(string? topic = null, string? sourceApp = null, int limit = 50)
        => QueryRing(_outbox, topic, sourceApp, limit);

    private static IReadOnlyList<VinaMeshEventRecord> QueryRing(
        ConcurrentQueue<VinaMeshEventRecord> queue,
        string? topic,
        string? sourceApp,
        int limit)
    {
        var safeLimit = Math.Clamp(limit, 1, 200);
        IEnumerable<VinaMeshEventRecord> seq = queue.Reverse();

        if (!string.IsNullOrWhiteSpace(topic))
        {
            var t = topic.Trim();
            seq = seq.Where(e => e.Topic.Equals(t, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(sourceApp))
        {
            var s = sourceApp.Trim();
            seq = seq.Where(e => e.SourceApp.Equals(s, StringComparison.OrdinalIgnoreCase));
        }

        return seq.Take(safeLimit).ToList();
    }
}

/// <summary>
/// Built-in 63→34 Vietnam 2025 2-tier province lookup cache with optional live MiniGeo delegation
/// (<c>MINIGEO_INTERNAL_URL</c>) and sub-millisecond offline fallback across all 40 VinaCore apps.
/// </summary>
public static class VinaVn2025GeoLookup
{
    public const string CanonicalEffectiveDate = "2025-07-01";
    public const string SourceMiniGeoLive = "minigeo-live";
    public const string SourceMeshCache = "vinacore-mesh-cache";

    private sealed record Province34Entry(
        string Code34,
        string Name34,
        string Kind,
        string Region,
        string[] MergedFrom63,
        string LogisticsZone,
        string TaxAuthorityCode);

    private sealed record LegacyMapping63Entry(
        string OldCode63,
        string OldName63,
        string OldWardSample,
        string NewCode34,
        string NewName34,
        string NewWard2TierSample,
        string MappingType);

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly Province34Entry[] Provinces34 =
    [
        new("01", "Hà Nội", "Thành phố Trung ương", "Bắc", ["Hà Nội"], "Z1", "CQT-HN-01"),
        new("31", "Hải Phòng", "Thành phố Trung ương", "Bắc", ["Hải Phòng", "Hải Dương"], "Z2", "CQT-HP-31"),
        new("46", "Huế", "Thành phố Trung ương", "Trung", ["Thừa Thiên Huế"], "Z3", "CQT-HUE-46"),
        new("48", "Đà Nẵng", "Thành phố Trung ương", "Trung", ["Đà Nẵng", "Quảng Nam"], "Z3", "CQT-DN-48"),
        new("79", "TP. Hồ Chí Minh", "Thành phố Trung ương", "Nam", ["TP. Hồ Chí Minh", "Bình Dương", "Bà Rịa - Vũng Tàu"], "Z1", "CQT-HCM-79"),
        new("92", "Cần Thơ", "Thành phố Trung ương", "Nam", ["Cần Thơ", "Sóc Trăng", "Hậu Giang"], "Z3", "CQT-CT-92"),
        new("04", "Cao Bằng", "Tỉnh", "Bắc", ["Cao Bằng"], "Z5", "CQT-CB-04"),
        new("08", "Tuyên Quang", "Tỉnh", "Bắc", ["Tuyên Quang", "Hà Giang"], "Z6", "CQT-TQ-08"),
        new("10", "Lào Cai", "Tỉnh", "Bắc", ["Lào Cai", "Yên Bái"], "Z5", "CQT-LC-10"),
        new("11", "Điện Biên", "Tỉnh", "Bắc", ["Điện Biên"], "Z6", "CQT-DB-11"),
        new("12", "Lai Châu", "Tỉnh", "Bắc", ["Lai Châu"], "Z6", "CQT-LCH-12"),
        new("14", "Sơn La", "Tỉnh", "Bắc", ["Sơn La"], "Z6", "CQT-SL-14"),
        new("19", "Thái Nguyên", "Tỉnh", "Bắc", ["Thái Nguyên", "Bắc Kạn"], "Z2", "CQT-TN-19"),
        new("20", "Lạng Sơn", "Tỉnh", "Bắc", ["Lạng Sơn"], "Z5", "CQT-LS-20"),
        new("22", "Quảng Ninh", "Tỉnh", "Bắc", ["Quảng Ninh"], "Z5", "CQT-QN-22"),
        new("25", "Phú Thọ", "Tỉnh", "Bắc", ["Phú Thọ", "Vĩnh Phúc", "Hòa Bình"], "Z2", "CQT-PT-25"),
        new("27", "Bắc Ninh", "Tỉnh", "Bắc", ["Bắc Ninh", "Bắc Giang"], "Z2", "CQT-BN-27"),
        new("33", "Hưng Yên", "Tỉnh", "Bắc", ["Hưng Yên", "Thái Bình"], "Z2", "CQT-HY-33"),
        new("37", "Ninh Bình", "Tỉnh", "Bắc", ["Ninh Bình", "Hà Nam", "Nam Định"], "Z2", "CQT-NB-37"),
        new("38", "Thanh Hóa", "Tỉnh", "Trung", ["Thanh Hóa"], "Z3", "CQT-TH-38"),
        new("40", "Nghệ An", "Tỉnh", "Trung", ["Nghệ An"], "Z3", "CQT-NA-40"),
        new("42", "Hà Tĩnh", "Tỉnh", "Trung", ["Hà Tĩnh"], "Z3", "CQT-HT-42"),
        new("45", "Quảng Trị", "Tỉnh", "Trung", ["Quảng Trị", "Quảng Bình"], "Z5", "CQT-QT-45"),
        new("51", "Quảng Ngãi", "Tỉnh", "Trung", ["Quảng Ngãi", "Kon Tum"], "Z3", "CQT-QNG-51"),
        new("52", "Gia Lai", "Tỉnh", "Trung", ["Gia Lai", "Bình Định"], "Z4", "CQT-GL-52"),
        new("56", "Khánh Hòa", "Tỉnh", "Trung", ["Khánh Hòa", "Ninh Thuận"], "Z3", "CQT-KH-56"),
        new("66", "Đắk Lắk", "Tỉnh", "Trung", ["Đắk Lắk", "Phú Yên"], "Z4", "CQT-DL-66"),
        new("68", "Lâm Đồng", "Tỉnh", "Trung", ["Lâm Đồng", "Đắk Nông", "Bình Thuận"], "Z4", "CQT-LD-68"),
        new("70", "Đồng Nai", "Tỉnh", "Nam", ["Đồng Nai", "Bình Phước"], "Z2", "CQT-DNA-70"),
        new("72", "Tây Ninh", "Tỉnh", "Nam", ["Tây Ninh", "Long An"], "Z5", "CQT-TNI-72"),
        new("82", "Đồng Tháp", "Tỉnh", "Nam", ["Đồng Tháp", "Tiền Giang"], "Z3", "CQT-DT-82"),
        new("86", "Vĩnh Long", "Tỉnh", "Nam", ["Vĩnh Long", "Bến Tre", "Trà Vinh"], "Z3", "CQT-VL-86"),
        new("89", "An Giang", "Tỉnh", "Nam", ["An Giang", "Kiên Giang"], "Z6", "CQT-AG-89"),
        new("96", "Cà Mau", "Tỉnh", "Nam", ["Cà Mau", "Bạc Liêu"], "Z6", "CQT-CM-96")
    ];

    private static readonly LegacyMapping63Entry[] LegacyMappings63 =
    [
        // 29 tỉnh sáp nhập vào tỉnh/TP nhận sáp nhập
        new("30", "Hải Dương", "Phường Trần Hưng Đạo", "31", "Hải Phòng", "Phường Hải Dương", "Merged"),
        new("24", "Bắc Giang", "Phường Hoàng Văn Thụ", "27", "Bắc Ninh", "Phường Bắc Giang", "Merged"),
        new("74", "Bình Dương", "Phường Phú Cường", "79", "TP. Hồ Chí Minh", "Phường Thủ Dầu Một", "Merged"),
        new("77", "Bà Rịa - Vũng Tàu", "Phường Thắng Tam", "79", "TP. Hồ Chí Minh", "Phường Vũng Tàu", "Merged"),
        new("49", "Quảng Nam", "Phường Minh An", "48", "Đà Nẵng", "Phường Hội An", "Merged"),
        new("93", "Hậu Giang", "Phường 1", "92", "Cần Thơ", "Phường Vị Thanh", "Merged"),
        new("94", "Sóc Trăng", "Phường 2", "92", "Cần Thơ", "Phường Sóc Trăng", "Merged"),
        new("34", "Thái Bình", "Phường Lê Hồng Phong", "33", "Hưng Yên", "Phường Thái Bình", "Merged"),
        new("35", "Hà Nam", "Phường Minh Khai", "37", "Ninh Bình", "Phường Phủ Lý", "Merged"),
        new("36", "Nam Định", "Phường Trần Đăng Ninh", "37", "Ninh Bình", "Phường Nam Định", "Merged"),
        new("02", "Hà Giang", "Phường Nguyễn Trãi", "08", "Tuyên Quang", "Phường Hà Giang", "Merged"),
        new("15", "Yên Bái", "Phường Đồng Tâm", "10", "Lào Cai", "Phường Yên Bái", "Merged"),
        new("06", "Bắc Kạn", "Phường Đức Xuân", "19", "Thái Nguyên", "Phường Bắc Kạn", "Merged"),
        new("26", "Vĩnh Phúc", "Phường Liên Bảo", "25", "Phú Thọ", "Phường Vĩnh Yên", "Merged"),
        new("17", "Hòa Bình", "Phường Tân Thịnh", "25", "Phú Thọ", "Phường Hòa Bình", "Merged"),
        new("44", "Quảng Bình", "Phường Hải Thành", "45", "Quảng Trị", "Phường Đồng Hới", "Merged"),
        new("62", "Kon Tum", "Phường Quyết Thắng", "51", "Quảng Ngãi", "Phường Kon Tum", "Merged"),
        new("52", "Bình Định", "Phường Lê Hồng Phong", "52", "Gia Lai", "Phường Quy Nhơn", "Merged"),
        new("58", "Ninh Thuận", "Phường Mỹ Bình", "56", "Khánh Hòa", "Phường Phan Rang", "Merged"),
        new("54", "Phú Yên", "Phường 5", "66", "Đắk Lắk", "Phường Tuy Hòa", "Merged"),
        new("67", "Đắk Nông", "Phường Nghĩa Trung", "68", "Lâm Đồng", "Phường Gia Nghĩa", "Merged"),
        new("60", "Bình Thuận", "Phường Phú Thủy", "68", "Lâm Đồng", "Phường Phan Thiết", "Merged"),
        new("70", "Bình Phước", "Phường Tân Phú", "70", "Đồng Nai", "Phường Đồng Xoài", "Merged"),
        new("80", "Long An", "Phường 2", "72", "Tây Ninh", "Phường Long An", "Merged"),
        new("82", "Tiền Giang", "Phường 1", "82", "Đồng Tháp", "Phường Mỹ Tho", "Merged"),
        new("83", "Bến Tre", "Phường An Hội", "86", "Vĩnh Long", "Phường Bến Tre", "Merged"),
        new("84", "Trà Vinh", "Phường 1", "86", "Vĩnh Long", "Phường Trà Vinh", "Merged"),
        new("91", "Kiên Giang", "Phường Dương Đông", "89", "An Giang", "Đặc khu Phú Quốc", "Merged"),
        new("95", "Bạc Liêu", "Phường 1", "96", "Cà Mau", "Phường Bạc Liêu", "Merged"),
        // 23 tỉnh/TP trung tâm mở rộng địa giới
        new("31", "Hải Phòng", "Phường Hoàng Văn Thụ", "31", "Hải Phòng", "Phường Hồng Bàng", "Merged"),
        new("48", "Đà Nẵng", "Phường Hải Châu 1", "48", "Đà Nẵng", "Phường Hải Châu", "Merged"),
        new("79", "TP. Hồ Chí Minh", "Phường Bến Nghé", "79", "TP. Hồ Chí Minh", "Phường Sài Gòn", "Merged"),
        new("92", "Cần Thơ", "Phường Tân An", "92", "Cần Thơ", "Phường Ninh Kiều", "Merged"),
        new("08", "Tuyên Quang", "Phường Minh Xuân", "08", "Tuyên Quang", "Phường Minh Xuân", "Merged"),
        new("10", "Lào Cai", "Phường Cốc Lếu", "10", "Lào Cai", "Phường Lào Cai", "Merged"),
        new("19", "Thái Nguyên", "Phường Phan Đình Phùng", "19", "Thái Nguyên", "Phường Phan Đình Phùng", "Merged"),
        new("25", "Phú Thọ", "Phường Gia Cẩm", "25", "Phú Thọ", "Phường Việt Trì", "Merged"),
        new("27", "Bắc Ninh", "Phường Suối Hoa", "27", "Bắc Ninh", "Phường Kinh Bắc", "Merged"),
        new("33", "Hưng Yên", "Phường Hiến Nam", "33", "Hưng Yên", "Phường Phố Hiến", "Merged"),
        new("37", "Ninh Bình", "Phường Đông Thành", "37", "Ninh Bình", "Phường Hoa Lư", "Merged"),
        new("45", "Quảng Trị", "Phường 1", "45", "Quảng Trị", "Phường Đông Hà", "Merged"),
        new("51", "Quảng Ngãi", "Phường Nghĩa Lộ", "51", "Quảng Ngãi", "Phường Cẩm Thành", "Merged"),
        new("64", "Gia Lai", "Phường Hoa Lư", "52", "Gia Lai", "Phường Pleiku", "Merged"),
        new("56", "Khánh Hòa", "Phường Lộc Thọ", "56", "Khánh Hòa", "Phường Nha Trang", "Merged"),
        new("66", "Đắk Lắk", "Phường Thắng Lợi", "66", "Đắk Lắk", "Phường Buôn Ma Thuột", "Merged"),
        new("68", "Lâm Đồng", "Phường 1", "68", "Lâm Đồng", "Phường Xuân Hương - Đà Lạt", "Merged"),
        new("75", "Đồng Nai", "Phường Bửu Long", "70", "Đồng Nai", "Phường Trấn Biên", "Merged"),
        new("72", "Tây Ninh", "Phường 1", "72", "Tây Ninh", "Phường Tân Ninh", "Merged"),
        new("87", "Đồng Tháp", "Phường 1", "82", "Đồng Tháp", "Phường Cao Lãnh", "Merged"),
        new("86", "Vĩnh Long", "Phường 1", "86", "Vĩnh Long", "Phường Long Châu", "Merged"),
        new("89", "An Giang", "Phường Mỹ Long", "89", "An Giang", "Phường Long Xuyên", "Merged"),
        new("96", "Cà Mau", "Phường 2", "96", "Cà Mau", "Phường Tân Thành", "Merged"),
        // 11 tỉnh/TP giữ nguyên địa giới cấp tỉnh nhưng bỏ cấp quận/huyện sang mô hình 2 cấp
        new("01", "Hà Nội", "Phường Hàng Bạc", "01", "Hà Nội", "Phường Hoàn Kiếm", "Retained"),
        new("46", "Thừa Thiên Huế", "Phường Phú Hội", "46", "Huế", "Phường Thuận Hóa", "Retained"),
        new("04", "Cao Bằng", "Phường Hợp Giang", "04", "Cao Bằng", "Phường Thục Phán", "Retained"),
        new("11", "Điện Biên", "Phường Mường Thanh", "11", "Điện Biên", "Phường Điện Biên Phủ", "Retained"),
        new("12", "Lai Châu", "Phường Tân Phong", "12", "Lai Châu", "Phường Tân Phong", "Retained"),
        new("14", "Sơn La", "Phường Chiềng Lề", "14", "Sơn La", "Phường Chiềng Cơi", "Retained"),
        new("20", "Lạng Sơn", "Phường Chi Lăng", "20", "Lạng Sơn", "Phường Lương Văn Tri", "Retained"),
        new("22", "Quảng Ninh", "Thị trấn Cái Rồng", "22", "Quảng Ninh", "Đặc khu Vân Đồn", "Retained"),
        new("38", "Thanh Hóa", "Phường Lam Sơn", "38", "Thanh Hóa", "Phường Hạc Thành", "Retained"),
        new("40", "Nghệ An", "Phường Hưng Bình", "40", "Nghệ An", "Phường Thành Vinh", "Retained"),
        new("42", "Hà Tĩnh", "Phường Bắc Hà", "42", "Hà Tĩnh", "Phường Thành Sen", "Retained")
    ];

    private static readonly Dictionary<string, string> WardNormalizationHints = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ben nghe"] = "Phường Sài Gòn",
        ["ben thanh"] = "Phường Sài Gòn",
        ["da kao"] = "Phường Sài Gòn",
        ["phu cuong"] = "Phường Thủ Dầu Một",
        ["hiep thanh"] = "Phường Thủ Dầu Một",
        ["chanh nghia"] = "Phường Thủ Dầu Một",
        ["thang tam"] = "Phường Vũng Tàu",
        ["minh an"] = "Phường Hội An",
        ["cam pho"] = "Phường Hội An",
        ["tran hung dao"] = "Phường Hải Dương",
        ["hang bac"] = "Phường Hoàn Kiếm",
        ["hang dao"] = "Phường Hoàn Kiếm",
        ["dich vong"] = "Phường Cầu Giấy",
        ["hai chau 1"] = "Phường Hải Châu",
        ["hoang van thu"] = "Phường Hồng Bàng",
        ["duong dong"] = "Đặc khu Phú Quốc",
        ["an thoi"] = "Đặc khu Phú Quốc",
        ["cai rong"] = "Đặc khu Vân Đồn",
        ["con dao"] = "Đặc khu Côn Đảo",
        ["phu hoi"] = "Phường Thuận Hóa",
        ["loc tho"] = "Phường Nha Trang",
        ["lam son"] = "Phường Hạc Thành",
        ["hung binh"] = "Phường Thành Vinh",
        ["bac ha"] = "Phường Thành Sen"
    };

    private static readonly Dictionary<string, Province34Entry> ProvinceByCode =
        Provinces34.ToDictionary(p => p.Code34, StringComparer.OrdinalIgnoreCase);

    public static int Province34Count => Provinces34.Length;
    public static int LegacyMapping63Count => LegacyMappings63.Length;

    public static async Task<VinaMeshGeoConvertResult> ConvertAddressAsync(
        VinaMeshGeoConvertItemRequest item,
        IHttpClientFactory? httpFactory,
        ILogger? logger,
        CancellationToken ct = default)
    {
        var normalized = NormalizeRequestItem(item);
        var miniGeoUrl = Environment.GetEnvironmentVariable(VinaEventMeshHeaders.MiniGeoInternalUrlEnvVar);

        if (!string.IsNullOrWhiteSpace(miniGeoUrl) &&
            !string.IsNullOrWhiteSpace(normalized.OldProvince63) &&
            VinaEventMeshEndpoints.TryValidateSafeTargetUrl(miniGeoUrl, out var safeBaseUri, out _))
        {
            try
            {
                var client = httpFactory is not null
                    ? httpFactory.CreateClient(VinaEventMeshHeaders.HttpClientName)
                    : SharedFallbackHttpClient;

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromMilliseconds(2500));

                var targetUri = new Uri(safeBaseUri!, "/api/v1/geo/vn2025/convert-address");
                var bodyJson = JsonSerializer.Serialize(new
                {
                    oldProvince63 = normalized.OldProvince63,
                    oldDistrict = normalized.OldDistrict,
                    oldWard = normalized.OldWard,
                    street = normalized.Street
                }, JsonOpts);

                using var reqMsg = new HttpRequestMessage(HttpMethod.Post, targetUri)
                {
                    Content = new StringContent(bodyJson, Encoding.UTF8, "application/json")
                };
                reqMsg.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

                using var resp = await client.SendAsync(reqMsg, cts.Token);
                if (resp.IsSuccessStatusCode)
                {
                    var respJson = await resp.Content.ReadAsStringAsync(cts.Token);
                    var remote = JsonSerializer.Deserialize<VinaMeshGeoConvertResult>(respJson, JsonOpts);
                    if (remote is not null && !string.IsNullOrWhiteSpace(remote.NewProvince34))
                    {
                        return remote with { Source = SourceMiniGeoLive };
                    }
                }
                else
                {
                    logger?.LogWarning(
                        "MiniGeo live lookup returned HTTP {StatusCode}; falling back to built-in 63->34 mesh cache.",
                        (int)resp.StatusCode);
                }
            }
            catch (Exception ex)
            {
                logger?.LogWarning(
                    ex,
                    "MiniGeo live lookup failed; falling back to built-in 63->34 mesh cache.");
            }
        }

        return ConvertLocal(normalized);
    }

    public static VinaMeshGeoConvertResult ConvertLocal(VinaMeshGeoConvertItemRequest item)
    {
        var req = NormalizeRequestItem(item);
        var oldProvRaw = (req.OldProvince63 ?? string.Empty).Trim();
        var oldDistRaw = (req.OldDistrict ?? string.Empty).Trim();
        var oldWardRaw = (req.OldWard ?? string.Empty).Trim();
        var streetRaw = (req.Street ?? string.Empty).Trim();

        var oldProvNorm = CleanAdminPrefix(FoldVi(oldProvRaw));
        if (oldProvNorm is "tphcm" or "tp hcm" or "hcm" or "sai gon" or "ho chi minh") oldProvNorm = "ho chi minh";
        else if (oldProvNorm is "brvt" or "br vt" or "vung tau" or "ba ria vung tau" or "ba ria - vung tau") oldProvNorm = "ba ria - vung tau";
        else if (oldProvNorm is "hue" or "thua thien hue" or "thua thien - hue") oldProvNorm = "thua thien hue";
        else if (oldProvNorm is "hn" or "ha noi") oldProvNorm = "ha noi";
        else if (oldProvNorm is "hp" or "hai phong") oldProvNorm = "hai phong";
        else if (oldProvNorm is "dn" or "da nang") oldProvNorm = "da nang";
        else if (oldProvNorm is "dac lac" or "dak lak") oldProvNorm = "dak lak";
        else if (oldProvNorm is "dac nong" or "dak nong") oldProvNorm = "dak nong";

        LegacyMapping63Entry? matchedMapping = null;
        if (!string.IsNullOrEmpty(oldProvNorm))
        {
            matchedMapping = LegacyMappings63.FirstOrDefault(m =>
                m.OldCode63.Equals(oldProvRaw, StringComparison.OrdinalIgnoreCase) ||
                CleanAdminPrefix(FoldVi(m.OldName63)) == oldProvNorm);

            matchedMapping ??= LegacyMappings63.FirstOrDefault(m =>
                CleanAdminPrefix(FoldVi(m.OldName63)).Contains(oldProvNorm, StringComparison.Ordinal) ||
                oldProvNorm.Contains(CleanAdminPrefix(FoldVi(m.OldName63)), StringComparison.Ordinal));
        }

        Province34Entry? targetProv = null;
        if (matchedMapping is not null)
        {
            ProvinceByCode.TryGetValue(matchedMapping.NewCode34, out targetProv);
        }
        else if (!string.IsNullOrEmpty(oldProvNorm))
        {
            targetProv = Provinces34.FirstOrDefault(p =>
                p.Code34.Equals(oldProvRaw, StringComparison.OrdinalIgnoreCase) ||
                CleanAdminPrefix(FoldVi(p.Name34)) == oldProvNorm ||
                CleanAdminPrefix(FoldVi(p.Name34)).Contains(oldProvNorm, StringComparison.Ordinal));
        }

        if (targetProv is null)
        {
            return new VinaMeshGeoConvertResult(
                Matched: false,
                OldProvince63: oldProvRaw,
                OldDistrict: oldDistRaw,
                OldWard: oldWardRaw,
                Street: streetRaw,
                NewProvince34: string.Empty,
                NewProvinceCode34: string.Empty,
                NewWard2Tier: oldWardRaw,
                DroppedDistrict: oldDistRaw,
                DistrictDropped: false,
                NormalizedAddress2Tier: JoinParts(streetRaw, oldWardRaw, oldProvRaw),
                LogisticsZone: string.Empty,
                TaxAuthorityCode: string.Empty,
                Region: string.Empty,
                IsMerged: false,
                EffectiveDate: CanonicalEffectiveDate,
                MergedNote: $"Chưa tìm thấy tỉnh/TP cũ '{oldProvRaw}' trong bảng ánh xạ 63 → 34 tỉnh 2025.",
                ConfidencePct: 0,
                Source: SourceMeshCache);
        }

        var districtDropped = !string.IsNullOrWhiteSpace(oldDistRaw);
        var newWard2Tier = ResolveWard2Tier(oldWardRaw, oldDistRaw, matchedMapping);
        var normalized2Tier = JoinParts(streetRaw, newWard2Tier, targetProv.Name34);
        var isTargetMerged = targetProv.MergedFrom63.Length > 1;
        var isMerged = matchedMapping is not null
            ? !CleanAdminPrefix(FoldVi(matchedMapping.OldName63)).Equals(CleanAdminPrefix(FoldVi(targetProv.Name34)), StringComparison.OrdinalIgnoreCase)
              || isTargetMerged
            : isTargetMerged;

        var confidence = 92;
        if (matchedMapping is not null && CleanAdminPrefix(FoldVi(matchedMapping.OldName63)) == oldProvNorm)
            confidence = 96;
        if (!string.IsNullOrWhiteSpace(oldWardRaw))
            confidence += 2;
        if (WardNormalizationHints.ContainsKey(CleanWardPrefix(FoldVi(oldWardRaw))))
            confidence = 99;
        confidence = Math.Clamp(confidence, 80, 99);

        var note = new StringBuilder();
        if (matchedMapping is not null && !matchedMapping.OldName63.Equals(targetProv.Name34, StringComparison.OrdinalIgnoreCase))
        {
            note.Append($"Sáp nhập {matchedMapping.OldName63} ({matchedMapping.OldCode63}) → {targetProv.Name34} ({targetProv.Code34}). ");
        }
        else if (isTargetMerged)
        {
            note.Append($"Giữ tên {targetProv.Name34} ({targetProv.Code34}) sau mở rộng địa giới ({string.Join(" + ", targetProv.MergedFrom63)}). ");
        }
        else
        {
            note.Append($"Giữ nguyên cấp tỉnh {targetProv.Name34} ({targetProv.Code34}). ");
        }

        if (districtDropped)
        {
            note.Append($"Đã loại bỏ cấp Quận/Huyện cũ ({oldDistRaw}) → chuẩn 2 cấp Phường/Xã → Tỉnh/TP.");
        }
        else
        {
            note.Append("Chuẩn hóa địa chỉ 2 cấp Phường/Xã → Tỉnh/TP (hiệu lực 01/07/2025).");
        }

        if (!string.IsNullOrWhiteSpace(oldWardRaw)) note.Append(" Phường/Xã chưa đối chiếu danh mục.");

        return new VinaMeshGeoConvertResult(
            Matched: true,
            OldProvince63: matchedMapping?.OldName63 ?? oldProvRaw,
            OldDistrict: oldDistRaw,
            OldWard: oldWardRaw,
            Street: streetRaw,
            NewProvince34: targetProv.Name34,
            NewProvinceCode34: targetProv.Code34,
            NewWard2Tier: newWard2Tier,
            DroppedDistrict: oldDistRaw,
            DistrictDropped: districtDropped,
            NormalizedAddress2Tier: normalized2Tier,
            LogisticsZone: targetProv.LogisticsZone,
            TaxAuthorityCode: targetProv.TaxAuthorityCode,
            Region: targetProv.Region,
            IsMerged: isMerged,
            EffectiveDate: CanonicalEffectiveDate,
            MergedNote: note.ToString().Trim(),
            ConfidencePct: confidence,
            Source: SourceMeshCache);
    }

    private static VinaMeshGeoConvertItemRequest NormalizeRequestItem(VinaMeshGeoConvertItemRequest item)
    {
        var prov = !string.IsNullOrWhiteSpace(item.OldProvince63) ? item.OldProvince63 : item.Province;
        var dist = !string.IsNullOrWhiteSpace(item.OldDistrict) ? item.OldDistrict : item.District;
        var ward = !string.IsNullOrWhiteSpace(item.OldWard) ? item.OldWard : item.Ward;
        var street = item.Street;

        if (string.IsNullOrWhiteSpace(prov) && !string.IsNullOrWhiteSpace(item.FullAddress))
        {
            var parts = item.FullAddress
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length >= 4)
            {
                prov = parts[^1];
                dist ??= parts[^2];
                ward ??= parts[^3];
                street ??= string.Join(", ", parts[..^3]);
            }
            else if (parts.Length == 3)
            {
                prov = parts[2];
                dist ??= parts[1];
                ward ??= parts[0];
            }
            else if (parts.Length == 2)
            {
                prov = parts[1];
                ward ??= parts[0];
            }
            else if (parts.Length == 1)
            {
                prov = parts[0];
            }
        }

        return new VinaMeshGeoConvertItemRequest(prov, dist, ward, street);
    }

    private static string ResolveWard2Tier(string oldWardRaw, string oldDistRaw, LegacyMapping63Entry? mapping)
    {
        if (!string.IsNullOrWhiteSpace(oldWardRaw))
        {
            var foldedWard = CleanWardPrefix(FoldVi(oldWardRaw));
            if (WardNormalizationHints.TryGetValue(foldedWard, out var canonicalWard))
            {
                return canonicalWard;
            }

            if (mapping is not null && CleanWardPrefix(FoldVi(mapping.OldWardSample)) == foldedWard)
            {
                return mapping.NewWard2TierSample;
            }

            var lower = oldWardRaw.ToLowerInvariant();
            if (lower.StartsWith("phường ", StringComparison.Ordinal) ||
                lower.StartsWith("xã ", StringComparison.Ordinal) ||
                lower.StartsWith("đặc khu ", StringComparison.Ordinal))
            {
                return oldWardRaw;
            }
            if (lower.StartsWith("thị trấn ", StringComparison.Ordinal))
                return "Xã " + oldWardRaw["thị trấn ".Length..].Trim();
            if (lower.StartsWith("p.", StringComparison.Ordinal) || lower.StartsWith("p ", StringComparison.Ordinal))
                return "Phường " + oldWardRaw[2..].Trim();
            if (lower.StartsWith("x.", StringComparison.Ordinal) || lower.StartsWith("x ", StringComparison.Ordinal))
                return "Xã " + oldWardRaw[2..].Trim();

            return "Phường " + oldWardRaw;
        }

        if (!string.IsNullOrWhiteSpace(oldDistRaw))
        {
            var distNorm = FoldVi(oldDistRaw);
            if (distNorm.Contains("phu quoc", StringComparison.Ordinal)) return "Đặc khu Phú Quốc";
            if (distNorm.Contains("van don", StringComparison.Ordinal)) return "Đặc khu Vân Đồn";
            if (distNorm.Contains("con dao", StringComparison.Ordinal)) return "Đặc khu Côn Đảo";
            if (distNorm.Contains("ly son", StringComparison.Ordinal)) return "Đặc khu Lý Sơn";
        }

        return mapping?.NewWard2TierSample ?? "Phường Trung Tâm";
    }

    private static string JoinParts(params string?[] parts)
        => string.Join(", ", parts.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()));

    private static string CleanAdminPrefix(string folded)
    {
        var s = Regex.Replace(folded, @"\s+", " ").Trim();
        foreach (var prefix in new[] { "thanh pho ", "tp. ", "tp.", "tp ", "tinh ", "t. " })
        {
            if (s.StartsWith(prefix, StringComparison.Ordinal))
            {
                s = s[prefix.Length..].Trim();
                break;
            }
        }
        return s;
    }

    private static string CleanWardPrefix(string folded)
    {
        var s = Regex.Replace(folded, @"\s+", " ").Trim();
        foreach (var prefix in new[] { "phuong ", "p. ", "p.", "xa ", "x. ", "x.", "thi tran ", "tt. ", "tt.", "dac khu " })
        {
            if (s.StartsWith(prefix, StringComparison.Ordinal))
            {
                s = s[prefix.Length..].Trim();
                break;
            }
        }
        return s;
    }

    public static string FoldVi(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        var norm = input.Trim().ToLowerInvariant().Replace('đ', 'd').Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(norm.Length);
        foreach (var c in norm)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(c);
            }
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    internal static readonly HttpClient SharedFallbackHttpClient = new(new HttpClientHandler
    {
        UseCookies = false,
        AllowAutoRedirect = false
    })
    {
        Timeout = TimeSpan.FromSeconds(10)
    };
}

/// <summary>
/// Universal, zero-config Cross-App Live HMAC-SHA256 Event Mesh &amp; Shared 34-Province Lookup Bus.
/// Idempotently auto-wired on all 40 VinaCore apps via <see cref="VinaCoreServiceExtensions.UseVinaCorePlatform"/>
/// and <see cref="Copilot.VinaCopilotEndpoints.MapVinaCopilotEndpoints"/>.
/// </summary>
public static class VinaEventMeshEndpoints
{
    private static readonly ConditionalWeakTable<IEndpointRouteBuilder, object> MappedApps = new();

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly HashSet<string> BlockedMetadataHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "metadata.google.internal",
        "metadata.goog",
        "metadata",
        "169.254.169.254",
        "169.254.170.2",
        "fd00:ec2::254",
        "0.0.0.0",
        "::"
    };

    public static IEndpointRouteBuilder MapVinaEventMeshEndpoints(
        this IEndpointRouteBuilder endpoints,
        string prefix = "/api/v1/mesh")
        => MapVinaEventMesh(endpoints, prefix);

    public static IEndpointRouteBuilder MapVinaEventMesh(
        this IEndpointRouteBuilder endpoints,
        string prefix = "/api/v1/mesh")
    {
        if (!MappedApps.TryAdd(endpoints, new object()))
        {
            return endpoints;
        }

        var cleanPrefix = "/" + prefix.Trim().Trim('/');
        var fallbackStore = new Lazy<VinaEventMeshStore>(() =>
        {
            var opts = endpoints.ServiceProvider.GetService<VinaCoreOptions>();
            return new VinaEventMeshStore(opts?.SystemCode, opts?.ConnectionString);
        });

        VinaEventMeshStore ResolveStore(HttpContext http) =>
            http.RequestServices.GetService<VinaEventMeshStore>() ?? fallbackStore.Value;

        ILogger? ResolveLogger(HttpContext http) =>
            http.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("VinaCore.Core.Mesh");

        var group = endpoints.MapGroup(cleanPrefix).WithTags("VinaCore Cross-App Event Mesh");

        // 1. Topology & Health Discovery (Anonymous, never exposes secret)
        group.MapGet("/topology", (HttpContext http) =>
        {
            var store = ResolveStore(http);
            var miniGeoUrl = Environment.GetEnvironmentVariable(VinaEventMeshHeaders.MiniGeoInternalUrlEnvVar);
            var hasMiniGeoLive = !string.IsNullOrWhiteSpace(miniGeoUrl) &&
                                 TryValidateSafeTargetUrl(miniGeoUrl, out _, out _);

            return Results.Ok(new
            {
                ok = true,
                appName = store.AppName,
                protocol = "HMAC-SHA256",
                signatureHeader = VinaEventMeshHeaders.Signature,
                timestampHeader = VinaEventMeshHeaders.Timestamp,
                eventIdHeader = VinaEventMeshHeaders.EventId,
                sourceHeader = VinaEventMeshHeaders.Source,
                replayWindowSeconds = VinaEventMeshHeaders.DefaultReplayWindowSeconds,
                secretConfigured = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(VinaEventMeshHeaders.SecretEnvVar)),
                supportedTopics = VinaMeshCanonicalTopics.All,
                peerRoutes = ResolvePeerRoutes(),
                inboxCount = store.InboxCount,
                outboxCount = store.OutboxCount,
                dedupCacheSize = store.DedupCacheSize,
                geoLookup = new
                {
                    mode = hasMiniGeoLive ? "minigeo-live+cache" : VinaVn2025GeoLookup.SourceMeshCache,
                    provinces34Count = VinaVn2025GeoLookup.Province34Count,
                    legacyMappings63Count = VinaVn2025GeoLookup.LegacyMapping63Count,
                    effectiveDate = VinaVn2025GeoLookup.CanonicalEffectiveDate
                },
                endpoints = new
                {
                    topology = $"{cleanPrefix}/topology",
                    receive = $"{cleanPrefix}/events/receive",
                    publish = $"{cleanPrefix}/events/publish",
                    inbox = $"{cleanPrefix}/events/inbox",
                    outbox = $"{cleanPrefix}/events/outbox",
                    geoConvertAddress = $"{cleanPrefix}/geo/convert-address"
                }
            });
        }).AllowAnonymous().WithSummary("Khám phá cấu trúc VinaCore Event Mesh & luồng liên ứng dụng");

        // 2. Receive Signed Cross-App Event (Anonymous — authenticated strictly via HMAC-SHA256 + Replay Window + Idempotency)
        group.MapPost("/events/receive", async (HttpContext http, CancellationToken ct) =>
        {
            var sw = Stopwatch.StartNew();
            var logger = ResolveLogger(http);
            var store = ResolveStore(http);

            var (rawOk, rawBody, readError) = await ReadRawBodyAsync(http.Request, logger, ct);
            if (!rawOk)
            {
                return Results.BadRequest(new { error = "INVALID_BODY", message = readError });
            }

            var eventId = http.Request.Headers[VinaEventMeshHeaders.EventId].FirstOrDefault()?.Trim();
            var tsHeader = http.Request.Headers[VinaEventMeshHeaders.Timestamp].FirstOrDefault()?.Trim();
            var sigHeader = http.Request.Headers[VinaEventMeshHeaders.Signature].FirstOrDefault()?.Trim();
            var sourceHeader = http.Request.Headers[VinaEventMeshHeaders.Source].FirstOrDefault()?.Trim();

            if (string.IsNullOrWhiteSpace(tsHeader) || !long.TryParse(tsHeader, NumberStyles.Integer, CultureInfo.InvariantCulture, out var timestampUnix))
            {
                return Results.Json(new
                {
                    error = "EXPIRED_MESH_TIMESTAMP",
                    message = "Thiếu hoặc sai định dạng header X-Vina-Mesh-Timestamp (Unix seconds)."
                }, statusCode: StatusCodes.Status401Unauthorized);
            }

            if (!VinaEventMeshCrypto.IsTimestampWithinReplayWindow(timestampUnix))
            {
                return Results.Json(new
                {
                    error = "EXPIRED_MESH_TIMESTAMP",
                    message = $"Timestamp sự kiện vượt quá cửa sổ chống phát lại +/-{VinaEventMeshHeaders.DefaultReplayWindowSeconds} giây."
                }, statusCode: StatusCodes.Status401Unauthorized);
            }

            if (string.IsNullOrWhiteSpace(eventId))
            {
                return Results.Json(new
                {
                    error = "INVALID_MESH_SIGNATURE",
                    message = "Thiếu header X-Vina-Mesh-EventId bắt buộc để xác thực chữ ký HMAC."
                }, statusCode: StatusCodes.Status401Unauthorized);
            }

            var secret = VinaEventMeshCrypto.ResolveSigningSecret();
            if (!VinaEventMeshCrypto.VerifySignature(secret, timestampUnix, eventId, rawBody, sigHeader))
            {
                logger?.LogWarning(
                    "Rejected incoming Event Mesh request with invalid HMAC signature (eventId={EventId}, source={Source}).",
                    eventId,
                    sourceHeader ?? "unknown");
                return Results.Json(new
                {
                    error = "INVALID_MESH_SIGNATURE",
                    message = "Chữ ký HMAC-SHA256 (X-Vina-Mesh-Signature) không hợp lệ hoặc nội dung đã bị thay đổi."
                }, statusCode: StatusCodes.Status401Unauthorized);
            }

            var parsed = ParseIncomingEnvelope(rawBody, sourceHeader, store.AppName, logger);
            if (!parsed.Valid)
            {
                return Results.BadRequest(new { error = "INVALID_EVENT_JSON", message = parsed.Error });
            }

            var payloadHash = VinaEventMeshCrypto.ComputePayloadHash(rawBody);
            var (canonicalResult, canonicalSummary) = ProcessCanonicalFlow(parsed.Topic, parsed.Payload, logger);

            sw.Stop();
            var candidate = new VinaMeshEventRecord(
                EventId: eventId,
                Direction: "Inbox",
                Topic: parsed.Topic,
                SourceApp: parsed.SourceApp,
                TargetApp: parsed.TargetApp,
                CorrelationId: parsed.CorrelationId,
                PayloadHash: payloadHash,
                TimestampUnixSeconds: timestampUnix,
                Status: "Accepted",
                LatencyMs: Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                RecordedAtUtc: DateTimeOffset.UtcNow,
                CanonicalSummary: canonicalSummary,
                Payload: parsed.Payload);

            if (!store.TryRecordInboxIdempotent(candidate, out var existing))
            {
                return Results.Ok(new
                {
                    ok = true,
                    duplicate = true,
                    processed = false,
                    eventId = existing.EventId,
                    topic = existing.Topic,
                    sourceApp = existing.SourceApp,
                    targetApp = existing.TargetApp,
                    payloadHash = existing.PayloadHash,
                    status = "DuplicateIgnored",
                    receivedAtUtc = existing.RecordedAtUtc
                });
            }

            return Results.Ok(new
            {
                ok = true,
                duplicate = false,
                processed = true,
                eventId = candidate.EventId,
                topic = candidate.Topic,
                sourceApp = candidate.SourceApp,
                targetApp = candidate.TargetApp,
                correlationId = candidate.CorrelationId,
                payloadHash = candidate.PayloadHash,
                status = candidate.Status,
                canonicalSummary = candidate.CanonicalSummary,
                canonicalResult,
                latencyMs = candidate.LatencyMs,
                receivedAtUtc = candidate.RecordedAtUtc
            });
        }).AllowAnonymous().WithSummary("Tiếp nhận sự kiện liên ứng dụng có xác thực HMAC-SHA256");

        // 3. Publish Signed Cross-App Event (Authenticated User OR Valid HMAC-SHA256 Mesh Caller)
        group.MapPost("/events/publish", async (HttpContext http, CancellationToken ct) =>
        {
            var sw = Stopwatch.StartNew();
            var logger = ResolveLogger(http);
            var store = ResolveStore(http);

            var (rawOk, rawRequestBody, readError) = await ReadRawBodyAsync(http.Request, logger, ct);
            if (!rawOk)
            {
                return Results.BadRequest(new { error = "INVALID_BODY", message = readError });
            }

            var isUserAuthenticated = http.User?.Identity?.IsAuthenticated == true;
            var isHmacAuthenticated = !isUserAuthenticated && VerifyRequestHmacHeaders(http.Request, rawRequestBody);
            if (!isUserAuthenticated && !isHmacAuthenticated)
            {
                return Results.Json(new
                {
                    error = "UNAUTHORIZED",
                    message = "Yêu cầu đăng nhập tài khoản hợp lệ hoặc cung cấp chữ ký HMAC-SHA256 để phát sự kiện Mesh."
                }, statusCode: StatusCodes.Status401Unauthorized);
            }

            // Máy chủ ký thay người gửi, nên chỉ quản trị mới được phát sự kiện thủ công.
            if (isUserAuthenticated && !IsMeshAdmin(http.User!)) return MeshForbidden();

            VinaMeshPublishRequest? req;
            try
            {
                req = JsonSerializer.Deserialize<VinaMeshPublishRequest>(rawRequestBody, JsonOpts);
            }
            catch (JsonException ex)
            {
                logger?.LogWarning(ex, "Invalid JSON payload received on Event Mesh publish endpoint.");
                return Results.BadRequest(new
                {
                    error = "INVALID_EVENT_JSON",
                    message = "Nội dung yêu cầu phát sự kiện không phải JSON hợp lệ."
                });
            }

            if (req is null || string.IsNullOrWhiteSpace(req.Topic))
            {
                return Results.BadRequest(new
                {
                    error = "MISSING_TOPIC",
                    message = "Vui lòng cung cấp chủ đề sự kiện (topic)."
                });
            }

            var topic = req.Topic.Trim();
            var eventId = string.IsNullOrWhiteSpace(req.EventId)
                ? $"evt_{Guid.NewGuid():N}"
                : req.EventId.Trim();
            var sourceApp = string.IsNullOrWhiteSpace(req.SourceApp) ? store.AppName : req.SourceApp.Trim();
            var targetApp = string.IsNullOrWhiteSpace(req.TargetApp) ? InferDefaultTargetApp(topic) : req.TargetApp.Trim();
            var correlationId = string.IsNullOrWhiteSpace(req.CorrelationId)
                ? $"cor_{Guid.NewGuid():N}"[..16]
                : req.CorrelationId.Trim();
            var timestampUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            var envelopeObj = new
            {
                eventId,
                topic,
                sourceApp,
                targetApp,
                correlationId,
                publishedBy = isUserAuthenticated ? ResolveActorLabel(http.User!) : $"mesh:{sourceApp}",
                timestamp = timestampUnix,
                payload = req.Payload
            };
            var envelopeRawBody = JsonSerializer.Serialize(envelopeObj, JsonOpts);
            var payloadHash = VinaEventMeshCrypto.ComputePayloadHash(envelopeRawBody);

            var status = "QueuedLocal";
            int? deliveryHttpStatus = null;
            string? deliveryError = null;
            JsonElement? deliveryResponse = null;
            string? resolvedTargetEndpoint = null;

            if (!string.IsNullOrWhiteSpace(req.TargetBaseUrl))
            {
                if (!TryValidateSafeTargetUrl(req.TargetBaseUrl, out var safeUri, out var ssrfError))
                {
                    return Results.BadRequest(new
                    {
                        error = "INVALID_TARGET_URL",
                        message = ssrfError
                    });
                }

                var receiveUri = new Uri(safeUri!, $"{cleanPrefix}/events/receive");
                resolvedTargetEndpoint = receiveUri.ToString();

                var httpFactory = http.RequestServices.GetService<IHttpClientFactory>();
                var client = httpFactory is not null
                    ? httpFactory.CreateClient(VinaEventMeshHeaders.HttpClientName)
                    : VinaVn2025GeoLookup.SharedFallbackHttpClient;

                var pending = new VinaMeshPendingEvent(eventId, topic, sourceApp, resolvedTargetEndpoint, 0,
                    DateTimeOffset.UtcNow.AddMinutes(1), null, DateTimeOffset.UtcNow, envelopeRawBody);
                await store.EnqueueAsync(pending, ct);
                var delivery = await store.SendPendingAsync(pending, client, logger, ct);
                deliveryHttpStatus = delivery.HttpStatus;
                deliveryError = delivery.Error;
                status = delivery.Error is null ? "Delivered" : "DeliveryFailed";

                if (!string.IsNullOrWhiteSpace(delivery.ResponseText))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(delivery.ResponseText);
                        deliveryResponse = doc.RootElement.Clone();
                    }
                    catch (JsonException ex)
                    {
                        logger?.LogWarning(ex, "Peer Event Mesh returned non-JSON response body (status={StatusCode}).", deliveryHttpStatus);
                    }
                }
            }

            sw.Stop();
            var latencyMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2);
            var (_, canonicalSummary) = ProcessCanonicalFlow(topic, req.Payload, logger);

            var outboxRecord = new VinaMeshEventRecord(
                EventId: eventId,
                Direction: "Outbox",
                Topic: topic,
                SourceApp: sourceApp,
                TargetApp: targetApp,
                CorrelationId: correlationId,
                PayloadHash: payloadHash,
                TimestampUnixSeconds: timestampUnix,
                Status: status,
                LatencyMs: latencyMs,
                RecordedAtUtc: DateTimeOffset.UtcNow,
                TargetUrl: resolvedTargetEndpoint,
                DeliveryHttpStatus: deliveryHttpStatus,
                CanonicalSummary: canonicalSummary,
                ErrorMessage: deliveryError,
                Payload: req.Payload);

            store.RecordOutbox(outboxRecord);

            return Results.Ok(new
            {
                ok = status != "DeliveryFailed",
                eventId,
                topic,
                sourceApp,
                targetApp,
                correlationId,
                timestamp = timestampUnix,
                payloadHash,
                status,
                willRetry = status == "DeliveryFailed",
                deliveryHttpStatus,
                deliveryError,
                deliveryLatencyMs = latencyMs,
                canonicalSummary,
                headers = new Dictionary<string, string>
                {
                    [VinaEventMeshHeaders.Source] = sourceApp,
                    [VinaEventMeshHeaders.EventId] = eventId,
                    [VinaEventMeshHeaders.Timestamp] = timestampUnix.ToString(CultureInfo.InvariantCulture)
                },
                rawBody = envelopeRawBody,
                deliveryResponse
            });
        }).AllowAnonymous().WithSummary("Ký HMAC-SHA256 và phát sự kiện liên ứng dụng (Outbox)");

        // 4. Inbox Listing (Authenticated only)
        group.MapGet("/events/inbox", (HttpContext http, string? topic, string? sourceApp, int? limit) =>
        {
            if (http.User?.Identity?.IsAuthenticated != true)
            {
                return Results.Json(new
                {
                    error = "UNAUTHORIZED",
                    message = "Vui lòng đăng nhập để xem hộp thư đến VinaCore Event Mesh."
                }, statusCode: StatusCodes.Status401Unauthorized);
            }

            if (!IsMeshAdmin(http.User)) return MeshForbidden();

            var store = ResolveStore(http);
            var items = store.GetInbox(topic, sourceApp, limit ?? 50);
            return Results.Ok(new
            {
                ok = true,
                appName = store.AppName,
                total = items.Count,
                items
            });
        }).WithSummary("Danh sách sự kiện liên ứng dụng đã nhận (Inbox)");

        // 5. Outbox Listing (Authenticated only)
        group.MapGet("/events/outbox", async (HttpContext http, string? topic, string? sourceApp, int? limit, CancellationToken ct) =>
        {
            if (http.User?.Identity?.IsAuthenticated != true)
            {
                return Results.Json(new
                {
                    error = "UNAUTHORIZED",
                    message = "Vui lòng đăng nhập để xem nhật ký phát sự kiện VinaCore Event Mesh."
                }, statusCode: StatusCodes.Status401Unauthorized);
            }

            if (!IsMeshAdmin(http.User)) return MeshForbidden();

            var store = ResolveStore(http);
            var items = store.GetOutbox(topic, sourceApp, limit ?? 50);
            return Results.Ok(new
            {
                ok = true,
                appName = store.AppName,
                pending = await store.GetPendingAsync(limit ?? 50, ct),
                total = items.Count,
                items
            });
        }).WithSummary("Danh sách sự kiện liên ứng dụng đã phát (Outbox)");

        // 6. Shared 63->34 Vietnam 2025 2-Tier Address Normalizer (MiniGeo Live + Built-in Mesh Cache)
        group.MapPost("/geo/convert-address", async (
            HttpContext http,
            VinaMeshGeoConvertRequest? req,
            CancellationToken ct) =>
        {
            // Mỗi lần gọi có thể kéo theo một lần gọi MiniGeo, nên không mở cho người lạ.
            if (http.User?.Identity?.IsAuthenticated != true)
            {
                return Results.Json(new { error = "UNAUTHORIZED", message = "Vui lòng đăng nhập để chuẩn hóa địa chỉ." },
                    statusCode: StatusCodes.Status401Unauthorized);
            }

            if (req is null)
            {
                return Results.BadRequest(new
                {
                    error = "INVALID_GEO_REQUEST",
                    message = "Thiếu dữ liệu địa chỉ cần chuẩn hóa 63 → 34 tỉnh 2025."
                });
            }

            var httpFactory = http.RequestServices.GetService<IHttpClientFactory>();
            var logger = ResolveLogger(http);

            if (req.Items is { Count: > 0 })
            {
                if (req.Items.Count > 500)
                {
                    return Results.BadRequest(new
                    {
                        error = "BATCH_LIMIT_EXCEEDED",
                        message = "Tối đa 500 địa chỉ mỗi lần chuẩn hóa hàng loạt."
                    });
                }

                var results = new List<VinaMeshGeoConvertResult>(req.Items.Count);
                foreach (var it in req.Items)
                {
                    results.Add(await VinaVn2025GeoLookup.ConvertAddressAsync(it, httpFactory, logger, ct));
                }

                return Results.Ok(new
                {
                    mode = "batch",
                    total = results.Count,
                    convertedCount = results.Count(r => r.Matched),
                    districtDroppedCount = results.Count(r => r.DistrictDropped),
                    source = results.Any(r => r.Source == VinaVn2025GeoLookup.SourceMiniGeoLive)
                        ? VinaVn2025GeoLookup.SourceMiniGeoLive
                        : VinaVn2025GeoLookup.SourceMeshCache,
                    results
                });
            }

            var item = new VinaMeshGeoConvertItemRequest(
                OldProvince63: req.OldProvince63,
                OldDistrict: req.OldDistrict,
                OldWard: req.OldWard,
                Street: req.Street,
                Province: req.Province,
                District: req.District,
                Ward: req.Ward,
                FullAddress: req.FullAddress);

            if (string.IsNullOrWhiteSpace(item.OldProvince63) &&
                string.IsNullOrWhiteSpace(item.Province) &&
                string.IsNullOrWhiteSpace(item.FullAddress))
            {
                return Results.BadRequest(new
                {
                    error = "MISSING_PROVINCE",
                    message = "Vui lòng cung cấp tỉnh/thành phố cũ (oldProvince63) hoặc địa chỉ đầy đủ (fullAddress)."
                });
            }

            var single = await VinaVn2025GeoLookup.ConvertAddressAsync(item, httpFactory, logger, ct);
            return Results.Ok(single);
        }).AllowAnonymous().WithSummary("Chuẩn hóa địa chỉ 63 tỉnh (3 cấp) → 34 tỉnh/TP VN 2025 (2 cấp)");

        return endpoints;
    }

    internal static bool TryValidateSafeTargetUrl(string rawUrl, out Uri? safeUri, out string? error)
    {
        safeUri = null;
        error = null;

        if (string.IsNullOrWhiteSpace(rawUrl) || !Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri))
        {
            error = "TargetBaseUrl không phải URL tuyệt đối hợp lệ.";
            return false;
        }

        if (!uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            error = "Chỉ cho phép giao thức http:// hoặc https:// cho TargetBaseUrl.";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            error = "TargetBaseUrl không được chứa thông tin xác thực userinfo trong URL.";
            return false;
        }

        var host = uri.DnsSafeHost.Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(host) || BlockedMetadataHosts.Contains(host))
        {
            error = "TargetBaseUrl bị chặn bởi chính sách chống SSRF (cloud metadata / unspecified host).";
            return false;
        }

        var isProduction = string.Equals(
            Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"),
            "Production",
            StringComparison.OrdinalIgnoreCase);

        var allowlistedHosts = ParseAllowlistedHosts();
        var isExplicitlyAllowlisted = allowlistedHosts.Contains(host);

        if (IPAddress.TryParse(host, out var ip))
        {
            if (IsAlwaysBlockedIp(ip))
            {
                error = "TargetBaseUrl bị chặn bởi chính sách chống SSRF (link-local / metadata / multicast IP).";
                return false;
            }

            if (isProduction && !isExplicitlyAllowlisted && (IPAddress.IsLoopback(ip) || IsPrivateRfc1918OrUla(ip)))
            {
                error = "TargetBaseUrl nội bộ/loopback bị chặn trên môi trường Production khi chưa nằm trong VINACORE_MESH_ALLOWED_HOSTS.";
                return false;
            }
        }
        else if (isProduction && !isExplicitlyAllowlisted &&
                 (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                  host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
                  host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)))
        {
            error = "TargetBaseUrl nội bộ bị chặn trên môi trường Production khi chưa nằm trong VINACORE_MESH_ALLOWED_HOSTS.";
            return false;
        }

        safeUri = new UriBuilder(uri.Scheme, uri.Host, uri.IsDefaultPort ? -1 : uri.Port).Uri;
        return true;
    }

    private static HashSet<string> ParseAllowlistedHosts()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var env = Environment.GetEnvironmentVariable(VinaEventMeshHeaders.AllowedHostsEnvVar);
        if (!string.IsNullOrWhiteSpace(env))
        {
            foreach (var token in env.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                set.Add(token);
            }
        }
        return set;
    }

    private static bool IsAlwaysBlockedIp(IPAddress ip)
    {
        if (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.Broadcast))
            return true;

        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = ip.GetAddressBytes();
            // 0.0.0.0/8, 169.254.0.0/16 (link-local / cloud metadata), 224.0.0.0/4 (multicast)
            if (bytes[0] == 0) return true;
            if (bytes[0] == 169 && bytes[1] == 254) return true;
            if (bytes[0] >= 224) return true;
            return false;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6Multicast || ip.IsIPv6SiteLocal) return true;
            var str = ip.ToString();
            if (str.Equals("fd00:ec2::254", StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }

    private static bool IsPrivateRfc1918OrUla(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            if (b[0] == 10) return true;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
            if (b[0] == 192 && b[1] == 168) return true;
            if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return true; // CGNAT
            return false;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = ip.GetAddressBytes();
            return (b[0] & 0xFE) == 0xFC; // fc00::/7 Unique Local Address
        }

        return false;
    }

    private static bool VerifyRequestHmacHeaders(HttpRequest request, string rawBody)
    {
        var eventId = request.Headers[VinaEventMeshHeaders.EventId].FirstOrDefault()?.Trim();
        var tsHeader = request.Headers[VinaEventMeshHeaders.Timestamp].FirstOrDefault()?.Trim();
        var sigHeader = request.Headers[VinaEventMeshHeaders.Signature].FirstOrDefault()?.Trim();

        if (string.IsNullOrWhiteSpace(eventId) ||
            string.IsNullOrWhiteSpace(tsHeader) ||
            string.IsNullOrWhiteSpace(sigHeader) ||
            !long.TryParse(tsHeader, NumberStyles.Integer, CultureInfo.InvariantCulture, out var timestampUnix))
        {
            return false;
        }

        if (!VinaEventMeshCrypto.IsTimestampWithinReplayWindow(timestampUnix))
        {
            return false;
        }

        var secret = VinaEventMeshCrypto.ResolveSigningSecret();
        return VinaEventMeshCrypto.VerifySignature(secret, timestampUnix, eventId, rawBody, sigHeader);
    }

    private static async Task<(bool Ok, string RawBody, string? Error)> ReadRawBodyAsync(
        HttpRequest request,
        ILogger? logger,
        CancellationToken ct)
    {
        if (request.ContentLength.HasValue && request.ContentLength.Value > VinaEventMeshHeaders.MaxPayloadBytes)
        {
            return (false, string.Empty, $"Kích thước sự kiện vượt giới hạn tối đa {VinaEventMeshHeaders.MaxPayloadBytes / 1024} KB.");
        }

        try
        {
            using var ms = new MemoryStream();
            var buffer = new byte[8192];
            long totalRead = 0;
            int read;
            while ((read = await request.Body.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
            {
                totalRead += read;
                if (totalRead > VinaEventMeshHeaders.MaxPayloadBytes)
                {
                    return (false, string.Empty, $"Kích thước sự kiện vượt giới hạn tối đa {VinaEventMeshHeaders.MaxPayloadBytes / 1024} KB.");
                }
                ms.Write(buffer, 0, read);
            }
            return (true, Encoding.UTF8.GetString(ms.ToArray()), null);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Failed to read raw HTTP body on Event Mesh endpoint.");
            return (false, string.Empty, "Không thể đọc nội dung yêu cầu sự kiện.");
        }
    }

    private static (bool Valid, string Topic, string SourceApp, string TargetApp, string? CorrelationId, JsonElement? Payload, string? Error)
        ParseIncomingEnvelope(string rawBody, string? sourceHeader, string defaultTargetApp, ILogger? logger)
    {
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            return (false, string.Empty, string.Empty, string.Empty, null, null, "Nội dung sự kiện rỗng.");
        }

        try
        {
            using var doc = JsonDocument.Parse(rawBody);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (false, string.Empty, string.Empty, string.Empty, null, null, "Nội dung sự kiện phải là JSON object.");
            }

            var topic = TryGetStringProp(root, "topic") ?? "mesh.generic";
            var sourceApp = !string.IsNullOrWhiteSpace(sourceHeader)
                ? sourceHeader
                : (TryGetStringProp(root, "sourceApp") ?? "unknown");
            var targetApp = TryGetStringProp(root, "targetApp") ?? defaultTargetApp;
            var correlationId = TryGetStringProp(root, "correlationId");
            JsonElement? payload = root.TryGetProperty("payload", out var payloadEl)
                ? payloadEl.Clone()
                : root.Clone();

            return (true, topic, sourceApp, targetApp, correlationId, payload, null);
        }
        catch (JsonException ex)
        {
            logger?.LogWarning(ex, "Received malformed JSON body on Event Mesh receive endpoint.");
            return (false, string.Empty, string.Empty, string.Empty, null, null, "Nội dung sự kiện không phải JSON hợp lệ.");
        }
    }

    private static (object Result, string Summary) ProcessCanonicalFlow(string topic, JsonElement? payload, ILogger? logger)
    {
        if (topic.Equals(VinaMeshCanonicalTopics.DmsOrderInvoiceRequested, StringComparison.OrdinalIgnoreCase))
        {
            var orderCode = TryGetStringProp(payload, "orderCode") ?? TryGetStringProp(payload, "orderNo") ?? "DMS-ORD";
            var buyerName = TryGetStringProp(payload, "buyerName") ?? TryGetStringProp(payload, "customerName") ?? "Khách hàng đại lý";
            var buyerTaxCode = TryGetStringProp(payload, "buyerTaxCode") ?? TryGetStringProp(payload, "taxCode") ?? string.Empty;
            var totalAmount = TryGetDecimalProp(payload, "totalAmount") ?? TryGetDecimalProp(payload, "grandTotal") ?? 0m;
            var lineCount = TryGetArrayLength(payload, "lines");

            var summary = $"MiniDMS→QinvoiceLite · Đơn {orderCode} · {buyerName} · {totalAmount:N0} VND ({lineCount} dòng)";
            return (new
            {
                flow = VinaMeshCanonicalTopics.DmsOrderInvoiceRequested,
                standard = "ND70/2025-TT78",
                readyForEInvoice = true,
                orderCode,
                buyerName,
                buyerTaxCode,
                totalAmount,
                lineCount
            }, summary);
        }

        if (topic.Equals(VinaMeshCanonicalTopics.HrPayrollLocked334338, StringComparison.OrdinalIgnoreCase))
        {
            var period = TryGetStringProp(payload, "period") ?? TryGetStringProp(payload, "payrollPeriod") ?? DateTime.UtcNow.ToString("yyyy-MM");
            var employeeCount = TryGetIntProp(payload, "employeeCount") ?? 0;
            var account334 = TryGetDecimalProp(payload, "account334Amount") ?? TryGetDecimalProp(payload, "netPayrollTotal") ?? 0m;
            var account338 = TryGetDecimalProp(payload, "account338Amount") ?? TryGetDecimalProp(payload, "insuranceUnionTotal") ?? 0m;

            var summary = $"MiniHR→MiniAccounting · Kỳ {period} · {employeeCount} NV · TK334={account334:N0} · TK338={account338:N0}";
            return (new
            {
                flow = VinaMeshCanonicalTopics.HrPayrollLocked334338,
                standard = "TT200/TT133-334-338",
                readyForJournalPost = true,
                period,
                employeeCount,
                account334Amount = account334,
                account338Amount = account338
            }, summary);
        }

        if (topic.Equals(VinaMeshCanonicalTopics.OpsHubLeadConverted, StringComparison.OrdinalIgnoreCase))
        {
            var leadCode = TryGetStringProp(payload, "leadCode") ?? TryGetStringProp(payload, "leadId") ?? "LEAD";
            var companyName = TryGetStringProp(payload, "companyName") ?? TryGetStringProp(payload, "accountName") ?? "Khách hàng B2B";
            var contactEmail = TryGetStringProp(payload, "contactEmail") ?? string.Empty;
            var estimatedValue = TryGetDecimalProp(payload, "estimatedValue") ?? 0m;
            var targetCrm = TryGetStringProp(payload, "targetApp") ?? "MiniCSKH";

            var summary = $"PersonalOpsHub→{targetCrm} · Lead {leadCode} · {companyName} · {estimatedValue:N0} VND";
            return (new
            {
                flow = VinaMeshCanonicalTopics.OpsHubLeadConverted,
                standard = "VinaCore-B2B-Lead-Sync",
                readyForCrmIntake = true,
                leadCode,
                companyName,
                contactEmail,
                estimatedValue,
                targetCrm
            }, summary);
        }

        if (topic.Equals(VinaMeshCanonicalTopics.GeoAddressNormalizeVn2025, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var geoItem = new VinaMeshGeoConvertItemRequest(
                    OldProvince63: TryGetStringProp(payload, "oldProvince63") ?? TryGetStringProp(payload, "province"),
                    OldDistrict: TryGetStringProp(payload, "oldDistrict") ?? TryGetStringProp(payload, "district"),
                    OldWard: TryGetStringProp(payload, "oldWard") ?? TryGetStringProp(payload, "ward"),
                    Street: TryGetStringProp(payload, "street"),
                    FullAddress: TryGetStringProp(payload, "fullAddress"));

                var normalized = VinaVn2025GeoLookup.ConvertLocal(geoItem);
                var summary = $"VN2025 Geo · {normalized.OldProvince63} → {normalized.NewProvince34} ({normalized.NewProvinceCode34})";
                return (normalized, summary);
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Failed to normalize address inside geo.address.normalize_vn2025 event.");
                return (new { flow = topic, accepted = true, error = "Address normalization failed." }, $"VN2025 Geo · {topic}");
            }
        }

        return (new { flow = topic, accepted = true, mode = "generic-event" }, $"Event · {topic}");
    }

    private static string InferDefaultTargetApp(string topic) => topic.ToLowerInvariant() switch
    {
        VinaMeshCanonicalTopics.DmsOrderInvoiceRequested => "QinvoiceLite",
        VinaMeshCanonicalTopics.HrPayrollLocked334338 => "MiniAccounting",
        VinaMeshCanonicalTopics.OpsHubLeadConverted => "MiniCSKH",
        VinaMeshCanonicalTopics.GeoAddressNormalizeVn2025 => "MiniGeo",
        _ => "VinaCorePeer"
    };

    private static Dictionary<string, string> ResolvePeerRoutes()
    {
        static string Pick(string envName, string fallback)
        {
            var val = Environment.GetEnvironmentVariable(envName);
            return string.IsNullOrWhiteSpace(val) ? fallback : val.Trim().TrimEnd('/');
        }

        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["MiniDMS"] = Pick("MINIDMS_INTERNAL_URL", "https://minidms-v2.onrender.com"),
            ["QinvoiceLite"] = Pick("QINVOICE_ORIGIN", "https://qinvoicelite.onrender.com"),
            ["MiniHR"] = Pick("MINIHR_INTERNAL_URL", "https://minihr-yukw.onrender.com"),
            ["MiniAccounting"] = Pick("MINIACCOUNTING_INTERNAL_URL", "https://miniaccounting-ezw7.onrender.com"),
            ["PersonalOpsHub"] = Pick("OPSHUB_INTERNAL_URL", "https://personalopshub.onrender.com"),
            ["MiniCSKH"] = Pick("MINICSKH_INTERNAL_URL", "https://minicskh-2afa.onrender.com"),
            ["MiniGeo"] = Pick(VinaEventMeshHeaders.MiniGeoInternalUrlEnvVar, "https://minigeo.onrender.com")
        };
    }

    private static bool IsMeshAdmin(ClaimsPrincipal user) =>
        user.Claims.Where(c => c.Type is ClaimTypes.Role or "role" or "roles")
            .SelectMany(c => c.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Any(r => r.Equals("Admin", StringComparison.OrdinalIgnoreCase) || r.Equals("SuperAdmin", StringComparison.OrdinalIgnoreCase));

    private static IResult MeshForbidden() => Results.Json(
        new { error = "FORBIDDEN", message = "Chỉ quản trị viên được xem và phát sự kiện liên ứng dụng." },
        statusCode: StatusCodes.Status403Forbidden);

    private static string ResolveActorLabel(ClaimsPrincipal user) =>
        user.FindFirstValue("email")
        ?? user.FindFirstValue(ClaimTypes.Email)
        ?? user.FindFirstValue("sub")
        ?? user.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? user.Identity?.Name
        ?? "authenticated-user";

    private static string? TryGetStringProp(JsonElement? element, string name)
    {
        if (element is null || element.Value.ValueKind != JsonValueKind.Object) return null;
        foreach (var prop in element.Value.EnumerateObject())
        {
            if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return prop.Value.ValueKind == JsonValueKind.String
                    ? prop.Value.GetString()
                    : (prop.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : prop.Value.ToString());
            }
        }
        return null;
    }

    private static decimal? TryGetDecimalProp(JsonElement? element, string name)
    {
        if (element is null || element.Value.ValueKind != JsonValueKind.Object) return null;
        foreach (var prop in element.Value.EnumerateObject())
        {
            if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetDecimal(out var dec))
                    return dec;
                if (prop.Value.ValueKind == JsonValueKind.String &&
                    decimal.TryParse(prop.Value.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed))
                    return parsed;
            }
        }
        return null;
    }

    private static int? TryGetIntProp(JsonElement? element, string name)
    {
        if (element is null || element.Value.ValueKind != JsonValueKind.Object) return null;
        foreach (var prop in element.Value.EnumerateObject())
        {
            if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt32(out var iv))
                    return iv;
                if (prop.Value.ValueKind == JsonValueKind.String &&
                    int.TryParse(prop.Value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                    return parsed;
            }
        }
        return null;
    }

    private static int TryGetArrayLength(JsonElement? element, string name)
    {
        if (element is null || element.Value.ValueKind != JsonValueKind.Object) return 0;
        foreach (var prop in element.Value.EnumerateObject())
        {
            if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.Array)
            {
                return prop.Value.GetArrayLength();
            }
        }
        return 0;
    }
}
