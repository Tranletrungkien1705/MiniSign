using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace VinaCore.Core.Security;

public sealed class VinaEdgeShieldOptions
{
    public string? MasterKeyK { get; set; }
    public bool RequireEdgeVerified { get; set; }
    public bool RequireEncryptedEnvelope { get; set; }
    public int MaxEpochDriftSeconds { get; set; } = 90;
    public int MaxReplayCacheEntries { get; set; } = 10_000;
}

public sealed record VinaEncryptedEnvelope(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("iv")] string Iv,
    [property: JsonPropertyName("ct")] string Ct);

/// <summary>
/// High-speed (&lt; 1ms) origin-side AEAD AES-256-GCM + HKDF-SHA256 + HMAC-SHA256 verifier
/// compatible with Cloudflare Edge Key-K Gateway. Constant-time comparisons via FixedTimeEquals.
/// </summary>
public sealed class VinaPayloadShield
{
    public const int EpochBucketSeconds = 120;
    private static readonly byte[] HkdfSalt = Encoding.UTF8.GetBytes("vinacore-edge-hkdf-v1");
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly VinaEdgeShieldOptions _options;
    private readonly ConcurrentDictionary<string, long> _replayCache = new(StringComparer.Ordinal);

    public VinaPayloadShield(VinaEdgeShieldOptions? options = null)
    {
        _options = options ?? new VinaEdgeShieldOptions();
    }

    public byte[]? GetMasterKeyBytes()
    {
        var raw = !string.IsNullOrWhiteSpace(_options.MasterKeyK)
            ? _options.MasterKeyK
            : Environment.GetEnvironmentVariable("EDGE_PAYLOAD_KEY_K");
        return string.IsNullOrWhiteSpace(raw) ? null : NormalizeMasterKey(raw);
    }

    public static byte[] NormalizeMasterKey(string rawKey)
    {
        var trimmed = rawKey.Trim();
        if (trimmed.Length is 43 or 44)
        {
            try
            {
                var b64 = Convert.FromBase64String(trimmed);
                if (b64.Length == 32) return b64;
            }
            catch
            {
                // Fall through to hex / SHA-256 normalization
            }
        }

        if (trimmed.Length == 64 && trimmed.All(Uri.IsHexDigit))
        {
            return Convert.FromHexString(trimmed);
        }

        return SHA256.HashData(Encoding.UTF8.GetBytes(trimmed));
    }

    public static long GetEpochBucket(DateTimeOffset? now = null)
    {
        var nowSec = (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        return nowSec / EpochBucketSeconds;
    }

    public static bool ValidateEpochDrift(long epoch, int maxDriftSeconds = 90, DateTimeOffset? now = null)
    {
        if (epoch < 0) return false;
        var nowSec = (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        var bucketStart = checked(epoch * EpochBucketSeconds);
        var bucketEnd = checked(bucketStart + EpochBucketSeconds);

        long drift = 0;
        if (nowSec < bucketStart) drift = bucketStart - nowSec;
        else if (nowSec >= bucketEnd) drift = nowSec - bucketEnd;

        return drift <= maxDriftSeconds;
    }

    public static byte[] DeriveEphemeralKey(ReadOnlySpan<byte> masterKey, string sid, long epoch, string origin)
    {
        var info = Encoding.UTF8.GetBytes($"{sid}|{epoch}|{origin}");
        var derived = new byte[32];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, masterKey, derived, HkdfSalt, info);
        return derived;
    }

    public static string ComputeHandshakeSig(ReadOnlySpan<byte> masterKey, string sid, long epoch, string origin)
    {
        var data = Encoding.UTF8.GetBytes($"{sid}|{epoch}|{origin}");
        var mac = HMACSHA256.HashData(masterKey, data);
        return ToBase64Url(mac);
    }

    public static bool VerifyHandshakeSig(ReadOnlySpan<byte> masterKey, string sid, long epoch, string origin, string? sig)
    {
        if (string.IsNullOrWhiteSpace(sig)) return false;
        if (!TryFromBase64Any(sig, out var actual) || actual.Length != 32) return false;

        var data = Encoding.UTF8.GetBytes($"{sid}|{epoch}|{origin}");
        Span<byte> expected = stackalloc byte[32];
        HMACSHA256.HashData(masterKey, data, expected);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    public static string ComputeEdgeVerifiedHeader(
        ReadOnlySpan<byte> masterKey,
        string method,
        string upstreamPath,
        long epoch,
        string sid)
    {
        var payload = Encoding.UTF8.GetBytes($"edge-verified|{method.ToUpperInvariant()}|{upstreamPath}|{epoch}|{sid}");
        var mac = HMACSHA256.HashData(masterKey, payload);
        return $"v1.{ToBase64Url(mac)}";
    }

    public static bool VerifyEdgeVerifiedHeader(
        ReadOnlySpan<byte> masterKey,
        string? headerValue,
        string method,
        string upstreamPath,
        long epoch,
        string sid,
        int maxDriftSeconds = 90,
        DateTimeOffset? now = null)
    {
        if (string.IsNullOrWhiteSpace(headerValue) || !headerValue.StartsWith("v1.", StringComparison.Ordinal))
        {
            return false;
        }
        if (!ValidateEpochDrift(epoch, maxDriftSeconds, now))
        {
            return false;
        }
        var macPart = headerValue.AsSpan(3).ToString();
        if (!TryFromBase64Any(macPart, out var actual) || actual.Length != 32)
        {
            return false;
        }

        var payload = Encoding.UTF8.GetBytes($"edge-verified|{method.ToUpperInvariant()}|{upstreamPath}|{epoch}|{sid}");
        Span<byte> expected = stackalloc byte[32];
        HMACSHA256.HashData(masterKey, payload, expected);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    public static byte[] BuildAad(string method, string upstreamPath, long epoch, string sid) =>
        Encoding.UTF8.GetBytes($"{method.ToUpperInvariant()}|{upstreamPath}|{epoch}|{sid}");

    public static VinaEncryptedEnvelope EncryptEnvelope(
        ReadOnlySpan<byte> ephemeralKey,
        ReadOnlySpan<byte> plaintext,
        string method,
        string upstreamPath,
        long epoch,
        string sid)
    {
        Span<byte> iv = stackalloc byte[12];
        RandomNumberGenerator.Fill(iv);

        var aad = BuildAad(method, upstreamPath, epoch, sid);
        var combined = new byte[plaintext.Length + 16];
        var cipherSpan = combined.AsSpan(0, plaintext.Length);
        var tagSpan = combined.AsSpan(plaintext.Length, 16);

        using var aes = new AesGcm(ephemeralKey, 16);
        aes.Encrypt(iv, plaintext, cipherSpan, tagSpan, aad);

        return new VinaEncryptedEnvelope(1, Convert.ToBase64String(iv), Convert.ToBase64String(combined));
    }

    public static byte[] DecryptEnvelope(
        ReadOnlySpan<byte> ephemeralKey,
        VinaEncryptedEnvelope envelope,
        string method,
        string upstreamPath,
        long epoch,
        string sid)
    {
        if (envelope.V != 1)
        {
            throw new CryptographicException("Unsupported envelope version.");
        }

        if (!TryFromBase64Any(envelope.Iv, out var iv) || iv.Length != 12)
        {
            throw new CryptographicException("Invalid AES-GCM IV.");
        }

        if (!TryFromBase64Any(envelope.Ct, out var combined) || combined.Length < 16)
        {
            throw new CryptographicException("Invalid AES-GCM ciphertext.");
        }

        var cipherLen = combined.Length - 16;
        var plaintext = new byte[cipherLen];
        var aad = BuildAad(method, upstreamPath, epoch, sid);

        using var aes = new AesGcm(ephemeralKey, 16);
        aes.Decrypt(iv, combined.AsSpan(0, cipherLen), combined.AsSpan(cipherLen, 16), plaintext, aad);
        return plaintext;
    }

    public bool TryRecordNonce(string sid, string nonce, DateTimeOffset? now = null)
    {
        if (string.IsNullOrWhiteSpace(sid) || string.IsNullOrWhiteSpace(nonce)) return false;

        var nowMs = (now ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds();
        var ttlMs = (EpochBucketSeconds + _options.MaxEpochDriftSeconds) * 1000L;
        var key = $"{sid}:{nonce}";

        while (true)
        {
            if (_replayCache.TryGetValue(key, out var existingExp))
            {
                if (existingExp > nowMs) return false;
                if (_replayCache.TryUpdate(key, nowMs + ttlMs, existingExp)) return true;
                continue;
            }

            if (_replayCache.Count >= _options.MaxReplayCacheEntries)
            {
                PruneReplayCache(nowMs);
            }

            if (_replayCache.TryAdd(key, nowMs + ttlMs)) return true;
        }
    }

    private void PruneReplayCache(long nowMs)
    {
        foreach (var kv in _replayCache)
        {
            if (kv.Value <= nowMs)
            {
                _replayCache.TryRemove(kv.Key, out _);
            }
        }

        if (_replayCache.Count >= _options.MaxReplayCacheEntries)
        {
            var dropCount = Math.Max(1, _options.MaxReplayCacheEntries / 10);
            foreach (var key in _replayCache.Keys)
            {
                _replayCache.TryRemove(key, out _);
                if (--dropCount <= 0) break;
            }
        }
    }

    internal async Task InvokeMiddlewareAsync(HttpContext context, RequestDelegate next)
    {
        var path = context.Request.Path.Value ?? "/";
        var masterKey = GetMasterKeyBytes();

        // Zero-overhead passthrough when unconfigured and non-strict
        if (masterKey is null && !_options.RequireEdgeVerified && !_options.RequireEncryptedEnvelope)
        {
            await next(context);
            return;
        }

        if (path.Equals("/healthz", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/edge/", StringComparison.OrdinalIgnoreCase))
        {
            await next(context);
            return;
        }

        var hasEdgeVerified = context.Request.Headers.TryGetValue("X-Vina-Edge-Verified", out var verifiedVals);
        var hasEncPayload = context.Request.Headers.TryGetValue("X-Vina-Payload-Enc", out var encVals);

        if (hasEdgeVerified)
        {
            if (masterKey is null)
            {
                await WriteErrorAsync(context, StatusCodes.Status503ServiceUnavailable, "EDGE_KEY_NOT_CONFIGURED");
                return;
            }

            var sid = context.Request.Headers["X-Vina-Sid"].FirstOrDefault() ?? string.Empty;
            var epochStr = context.Request.Headers["X-Vina-Epoch"].FirstOrDefault() ?? string.Empty;
            if (!long.TryParse(epochStr, out var epoch) ||
                !VerifyEdgeVerifiedHeader(masterKey, verifiedVals.FirstOrDefault(), context.Request.Method, path, epoch, sid, _options.MaxEpochDriftSeconds))
            {
                await WriteErrorAsync(context, StatusCodes.Status401Unauthorized, "INVALID_EDGE_VERIFIED_SIGNATURE");
                return;
            }
        }

        if (hasEncPayload)
        {
            if (masterKey is null)
            {
                await WriteErrorAsync(context, StatusCodes.Status503ServiceUnavailable, "EDGE_KEY_NOT_CONFIGURED");
                return;
            }

            if (!string.Equals(encVals.FirstOrDefault(), "v1", StringComparison.Ordinal))
            {
                await WriteErrorAsync(context, StatusCodes.Status400BadRequest, "UNSUPPORTED_ENVELOPE_VERSION");
                return;
            }

            var sid = context.Request.Headers["X-Vina-Sid"].FirstOrDefault()?.Trim() ?? string.Empty;
            var epochStr = context.Request.Headers["X-Vina-Epoch"].FirstOrDefault()?.Trim() ?? string.Empty;
            var sig = context.Request.Headers["X-Vina-Sig"].FirstOrDefault()?.Trim() ?? string.Empty;
            var nonce = context.Request.Headers["X-Vina-Nonce"].FirstOrDefault()?.Trim() ?? string.Empty;
            var origin = context.Request.Headers.Origin.FirstOrDefault()?.Trim()
                ?? $"{context.Request.Scheme}://{context.Request.Host}";

            if (string.IsNullOrEmpty(sid) ||
                !long.TryParse(epochStr, out var epoch) ||
                !ValidateEpochDrift(epoch, _options.MaxEpochDriftSeconds))
            {
                await WriteErrorAsync(context, StatusCodes.Status401Unauthorized, "EPOCH_EXPIRED");
                return;
            }

            if (!VerifyHandshakeSig(masterKey, sid, epoch, origin, sig))
            {
                await WriteErrorAsync(context, StatusCodes.Status401Unauthorized, "INVALID_SIGNATURE");
                return;
            }

            if (!TryFromBase64Any(nonce, out var nonceBytes) || nonceBytes.Length < 12)
            {
                await WriteErrorAsync(context, StatusCodes.Status401Unauthorized, "INVALID_NONCE");
                return;
            }

            if (!TryRecordNonce(sid, nonce))
            {
                await WriteErrorAsync(context, StatusCodes.Status401Unauthorized, "REPLAY_DETECTED");
                return;
            }

            var ephemeralKey = DeriveEphemeralKey(masterKey, sid, epoch, origin);

            // Decrypt JSON body when present
            if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
            {
                using var reader = new StreamReader(context.Request.Body, Encoding.UTF8, leaveOpen: true);
                var rawBody = await reader.ReadToEndAsync(context.RequestAborted);
                if (!string.IsNullOrWhiteSpace(rawBody))
                {
                    VinaEncryptedEnvelope? envObj;
                    try
                    {
                        envObj = JsonSerializer.Deserialize<VinaEncryptedEnvelope>(rawBody, JsonOptions);
                    }
                    catch
                    {
                        await WriteErrorAsync(context, StatusCodes.Status400BadRequest, "INVALID_ENVELOPE_JSON");
                        return;
                    }

                    if (envObj is null ||
                        !TryFromBase64Any(envObj.Iv, out var ivBytes) ||
                        !CryptographicOperations.FixedTimeEquals(nonceBytes, ivBytes))
                    {
                        await WriteErrorAsync(context, StatusCodes.Status401Unauthorized, "NONCE_IV_MISMATCH");
                        return;
                    }

                    try
                    {
                        var plainBytes = DecryptEnvelope(ephemeralKey, envObj, context.Request.Method, path, epoch, sid);
                        context.Request.Body = new MemoryStream(plainBytes);
                        context.Request.ContentLength = plainBytes.Length;
                        context.Request.ContentType = "application/json; charset=utf-8";
                    }
                    catch (CryptographicException)
                    {
                        await WriteErrorAsync(context, StatusCodes.Status401Unauthorized, "DECRYPTION_FAILED");
                        return;
                    }
                }
            }

            // Capture and encrypt JSON response back to caller
            var originalRespBody = context.Response.Body;
            await using var captureStream = new MemoryStream();
            context.Response.Body = captureStream;

            await next(context);

            captureStream.Position = 0;
            var respBytes = captureStream.ToArray();
            var ct = context.Response.ContentType ?? string.Empty;
            var isJson = ct.Contains("application/json", StringComparison.OrdinalIgnoreCase) ||
                         ct.Contains("+json", StringComparison.OrdinalIgnoreCase);

            context.Response.Body = originalRespBody;
            if (isJson && respBytes.Length > 0)
            {
                var encResp = EncryptEnvelope(ephemeralKey, respBytes, context.Request.Method, path, epoch, sid);
                var encBytes = JsonSerializer.SerializeToUtf8Bytes(encResp, JsonOptions);
                context.Response.Headers["X-Vina-Payload-Enc"] = "v1";
                context.Response.Headers.CacheControl = "no-store";
                context.Response.ContentType = "application/json; charset=utf-8";
                context.Response.ContentLength = encBytes.Length;
                await originalRespBody.WriteAsync(encBytes, context.RequestAborted);
            }
            else if (respBytes.Length > 0)
            {
                await originalRespBody.WriteAsync(respBytes, context.RequestAborted);
            }
            return;
        }

        if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
        {
            if (_options.RequireEncryptedEnvelope)
            {
                await WriteErrorAsync(context, StatusCodes.Status403Forbidden, "EDGE_PAYLOAD_REQUIRED");
                return;
            }
            if (_options.RequireEdgeVerified && !hasEdgeVerified)
            {
                await WriteErrorAsync(context, StatusCodes.Status403Forbidden, "EDGE_VERIFICATION_REQUIRED");
                return;
            }
        }

        await next(context);
    }

    private static Task WriteErrorAsync(HttpContext ctx, int statusCode, string errorCode)
    {
        ctx.Response.StatusCode = statusCode;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-store";
        return ctx.Response.WriteAsync(JsonSerializer.Serialize(new { error = errorCode }, JsonOptions));
    }

    public static string ToBase64Url(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    public static bool TryFromBase64Any(string? input, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(input)) return false;

        var clean = input.Trim().Replace('-', '+').Replace('_', '/');
        var mod = clean.Length % 4;
        if (mod == 1) return false;
        if (mod > 0) clean = clean.PadRight(clean.Length + (4 - mod), '=');

        try
        {
            bytes = Convert.FromBase64String(clean);
            return true;
        }
        catch
        {
            return false;
        }
    }
}

public static class VinaPayloadShieldExtensions
{
    public static IApplicationBuilder UseVinaEdgePayloadShield(
        this IApplicationBuilder app,
        Action<VinaEdgeShieldOptions>? configure = null)
    {
        VinaPayloadShield shield;
        if (configure is null)
        {
            shield = app.ApplicationServices.GetService<VinaPayloadShield>() ?? new VinaPayloadShield();
        }
        else
        {
            var opts = new VinaEdgeShieldOptions();
            configure(opts);
            shield = new VinaPayloadShield(opts);
        }
        return app.Use((ctx, next) => shield.InvokeMiddlewareAsync(ctx, _ => next()));
    }
}
