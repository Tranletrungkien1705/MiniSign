using System.Net.Http.Headers;
using System.Text.Json;

namespace VinaCore.Core.Media;

/// <summary>
/// Trình đẩy tệp nhị phân trực tiếp lên Cloudflare R2 Free (bucket vinacore-media qua Worker vinacore-edge-gateway).
/// Thiết kế chuẩn multipart (unquoted boundary + quoted field names) tương thích 100% Cloudflare Workers runtime,
/// giữ DB Render/Neon nhẹ 0 KB blob và tự động fallback an toàn nếu môi trường offline/test tắt R2.
/// </summary>
public static class CloudflareR2EdgeUploader
{
    public const string DefaultEdgeBaseUrl = "https://vinacore-edge-gateway.kientlt59.workers.dev";
    public const long MaxBytes = 15 * 1024 * 1024; // 15 MB

    private static readonly HttpClient SharedClient = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    })
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    public static string ResolveEdgeBaseUrl()
    {
        if (string.Equals(Environment.GetEnvironmentVariable("CLOUDFLARE_R2_DISABLED"), "1", StringComparison.OrdinalIgnoreCase))
            return string.Empty;
        var raw = Environment.GetEnvironmentVariable("CLOUDFLARE_MEDIA_EDGE_URL")
            ?? Environment.GetEnvironmentVariable("VINACORE_MEDIA_EDGE_URL")
            ?? DefaultEdgeBaseUrl;
        return raw.Trim().TrimEnd('/');
    }

    private static string? ResolveUploadKey()
    {
        var k = Environment.GetEnvironmentVariable("CLOUDFLARE_MEDIA_UPLOAD_KEY")
            ?? Environment.GetEnvironmentVariable("MEDIA_UPLOAD_KEY");
        return string.IsNullOrWhiteSpace(k) ? null : k.Trim();
    }

    public static bool IsCloudflareR2Url(string? url) =>
        !string.IsNullOrWhiteSpace(url) &&
        url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
        url.Contains("/edge/media/", StringComparison.OrdinalIgnoreCase);

    public static string BuildDownloadUrl(string r2Url, string? fileName = null)
    {
        var sep = r2Url.Contains('?') ? "&" : "?";
        return string.IsNullOrWhiteSpace(fileName)
            ? $"{r2Url}{sep}download=1"
            : $"{r2Url}{sep}download=1&name={Uri.EscapeDataString(fileName)}";
    }

    public static async Task<(bool Ok, string? Url, string? Key)> TryUploadAsync(
        byte[] bytes,
        string fileName,
        string? contentType,
        string ownerType,
        string ownerId,
        CancellationToken ct = default)
    {
        if (bytes == null || bytes.Length == 0 || bytes.LongLength > MaxBytes)
            return (false, null, null);

        var edgeBase = ResolveEdgeBaseUrl();
        if (string.IsNullOrEmpty(edgeBase))
            return (false, null, null);

        try
        {
            var boundary = $"----VinaCoreR2{Guid.NewGuid():N}";
            using var form = new MultipartFormDataContent(boundary);
            form.Headers.ContentType = MediaTypeHeaderValue.Parse($"multipart/form-data; boundary={boundary}");

            var cleanName = Path.GetFileName(string.IsNullOrWhiteSpace(fileName) ? "file.bin" : fileName.Trim());
            var safeAsciiName = new string(cleanName.Select(c => c >= 32 && c <= 126 && c != '"' && c != '\\' ? c : '_').ToArray());
            if (string.IsNullOrWhiteSpace(safeAsciiName)) safeAsciiName = "file.bin";

            var ctClean = string.IsNullOrWhiteSpace(contentType)
                ? "application/octet-stream"
                : contentType.Split(';')[0].Trim();

            var fileContent = new ByteArrayContent(bytes);
            if (MediaTypeHeaderValue.TryParse(ctClean, out var mt))
                fileContent.Headers.ContentType = mt;
            fileContent.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
            {
                Name = "\"file\"",
                FileName = $"\"{safeAsciiName}\""
            };
            form.Add(fileContent);

            void AddField(string name, string val)
            {
                var sc = new StringContent(val ?? string.Empty);
                sc.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = $"\"{name}\"" };
                form.Add(sc);
            }

            AddField("ownerType", string.IsNullOrWhiteSpace(ownerType) ? "files" : ownerType.Trim());
            AddField("ownerId", string.IsNullOrWhiteSpace(ownerId) ? "shared" : ownerId.Trim());
            AddField("fileName", cleanName);

            using var req = new HttpRequestMessage(HttpMethod.Post, $"{edgeBase}/edge/media/upload")
            {
                Content = form
            };
            var uploadKey = ResolveUploadKey();
            if (!string.IsNullOrEmpty(uploadKey))
                req.Headers.TryAddWithoutValidation("X-Vina-Media-Key", uploadKey);

            using var res = await SharedClient.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode)
                return (false, null, null);

            var resText = await res.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(resText);
            var root = doc.RootElement;
            var url = root.TryGetProperty("url", out var uProp) ? uProp.GetString() : null;
            var key = root.TryGetProperty("key", out var kProp) ? kProp.GetString()
                : (root.TryGetProperty("id", out var idProp) ? idProp.GetString() : null);

            return string.IsNullOrWhiteSpace(url) ? (false, null, null) : (true, url, key);
        }
        catch
        {
            return (false, null, null);
        }
    }

    public static async Task<byte[]?> TryDownloadAsync(string? r2Url, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(ResolveEdgeBaseUrl()) || !IsCloudflareR2Url(r2Url)) return null;
        try
        {
            using var res = await SharedClient.GetAsync(r2Url, ct);
            if (!res.IsSuccessStatusCode) return null;
            return await res.Content.ReadAsByteArrayAsync(ct);
        }
        catch
        {
            return null;
        }
    }

    public static async Task TryDeleteAsync(string? r2Url, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(ResolveEdgeBaseUrl()) || !IsCloudflareR2Url(r2Url)) return;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Delete, r2Url);
            var uploadKey = ResolveUploadKey();
            if (!string.IsNullOrEmpty(uploadKey))
                req.Headers.TryAddWithoutValidation("X-Vina-Media-Key", uploadKey);
            await SharedClient.SendAsync(req, ct);
        }
        catch
        {
            // Bỏ qua lỗi mạng khi dọn rác R2
        }
    }
}
