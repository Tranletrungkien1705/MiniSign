using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using VinaCore.Core.Pdf;

namespace VinaCore.Core.Media;

public sealed record VinaMediaItem(
    string Id,
    string Title,
    string FileName,
    string ContentType,
    string MediaType,
    long SizeBytes,
    string Url,
    string? ThumbnailUrl,
    string UploadedBy,
    DateTimeOffset CreatedAtUtc,
    string Source,
    string? StorageFileName = null,
    string? RemoteUrl = null);

internal sealed class VinaMediaManifest
{
    public bool Seeded { get; set; }
    public List<VinaMediaItem> Items { get; set; } = [];
}

/// <summary>
/// Thread-safe Universal Media Vault store supporting PNG/JPG/WebP/SVG images, PDF documents, and MP4/WebM videos.
/// Uses CloudflareR2EdgeUploader when explicitly configured, otherwise persists cleanly under App_Data/vina-media/.
/// Automatically seeds 3 real, valid starter media assets (PNG + VinaPdfWriter PDF + playable H.264 MP4) on first list.
/// </summary>
public sealed class VinaMediaVaultStore
{
    public const long MaxUploadBytes = 25L * 1024 * 1024; // 25 MB

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly Dictionary<string, (string ContentType, string MediaType)> AllowedExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [".png"] = ("image/png", "image"),
            [".jpg"] = ("image/jpeg", "image"),
            [".jpeg"] = ("image/jpeg", "image"),
            [".webp"] = ("image/webp", "image"),
            [".svg"] = ("image/svg+xml", "image"),
            [".pdf"] = ("application/pdf", "pdf"),
            [".mp4"] = ("video/mp4", "video"),
            [".webm"] = ("video/webm", "video")
        };

    private static readonly HashSet<string> BlockedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".bat", ".cmd", ".ps1", ".sh", ".html", ".htm", ".xhtml",
        ".js", ".mjs", ".cjs", ".ts", ".php", ".aspx", ".jsp", ".vbs", ".msi", ".scr", ".com"
    };

    private readonly string _rootDir;
    private readonly string _filesDir;
    private readonly string _manifestPath;
    private readonly string _systemCode;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public VinaMediaVaultStore(string? storageDir = null, string? systemCode = null)
    {
        var configured = !string.IsNullOrWhiteSpace(storageDir)
            ? storageDir.Trim()
            : Environment.GetEnvironmentVariable("VINA_MEDIA_STORAGE_DIR");

        _rootDir = !string.IsNullOrWhiteSpace(configured)
            ? configured
            : Path.Combine(AppContext.BaseDirectory, "App_Data", "vina-media");
        _filesDir = Path.Combine(_rootDir, "files");
        _manifestPath = Path.Combine(_rootDir, "manifest.json");
        _systemCode = string.IsNullOrWhiteSpace(systemCode) ? "VinaCore" : systemCode.Trim();
    }

    public string StorageDirectory => _rootDir;

    public static (bool Valid, string? ContentType, string? MediaType, string? Error) ValidateUpload(
        string? fileName,
        string? incomingContentType,
        byte[] bytes)
    {
        if (bytes is null || bytes.Length == 0)
        {
            return (false, null, null, "Tệp tải lên rỗng (0 bytes).");
        }

        if (bytes.LongLength > MaxUploadBytes)
        {
            return (false, null, null, "Kích thước tệp vượt quá giới hạn tối đa 25 MB.");
        }

        var cleanName = Path.GetFileName(fileName?.Trim() ?? string.Empty);
        var ext = Path.GetExtension(cleanName);
        if (string.IsNullOrWhiteSpace(ext) || BlockedExtensions.Contains(ext))
        {
            return (false, null, null, $"Định dạng tệp '{ext}' bị chặn vì lý do bảo mật. Chỉ cho phép PNG, JPG, WEBP, SVG, PDF, MP4, WEBM.");
        }

        if (!AllowedExtensions.TryGetValue(ext, out var spec))
        {
            return (false, null, null, $"Định dạng tệp '{ext}' không được hỗ trợ. Chỉ cho phép: .png, .jpg, .jpeg, .webp, .svg, .pdf, .mp4, .webm.");
        }

        var lowerMime = (incomingContentType ?? string.Empty).Split(';')[0].Trim().ToLowerInvariant();
        if (lowerMime.Contains("html", StringComparison.Ordinal) ||
            lowerMime.Contains("javascript", StringComparison.Ordinal) ||
            lowerMime.Contains("ecmascript", StringComparison.Ordinal) ||
            lowerMime.Contains("x-msdownload", StringComparison.Ordinal) ||
            lowerMime.Contains("x-executable", StringComparison.Ordinal) ||
            lowerMime.Contains("x-dosexec", StringComparison.Ordinal) ||
            lowerMime.Contains("x-sh", StringComparison.Ordinal))
        {
            return (false, null, null, $"Loại MIME '{lowerMime}' không được phép tải lên.");
        }

        // Defense-in-depth payload inspection: reject PE executables or HTML/script payloads disguised with allowed extensions
        if (bytes.Length >= 2 && bytes[0] == (byte)'M' && bytes[1] == (byte)'Z')
        {
            return (false, null, null, "Phát hiện tệp thực thi (MZ/EXE) giả mạo phần mở rộng — từ chối tải lên.");
        }

        var headLen = Math.Min(bytes.Length, 512);
        var headAscii = Encoding.UTF8.GetString(bytes, 0, headLen).TrimStart();
        if (headAscii.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase) ||
            headAscii.StartsWith("<html", StringComparison.OrdinalIgnoreCase) ||
            headAscii.StartsWith("<script", StringComparison.OrdinalIgnoreCase))
        {
            return (false, null, null, "Phát hiện nội dung HTML/Script không hợp lệ — từ chối tải lên.");
        }

        if (ext.Equals(".svg", StringComparison.OrdinalIgnoreCase))
        {
            var svgText = Encoding.UTF8.GetString(bytes);
            if (svgText.Contains("<script", StringComparison.OrdinalIgnoreCase) ||
                svgText.Contains("javascript:", StringComparison.OrdinalIgnoreCase) ||
                svgText.Contains("onload=", StringComparison.OrdinalIgnoreCase) ||
                svgText.Contains("onerror=", StringComparison.OrdinalIgnoreCase))
            {
                return (false, null, null, "Tệp SVG chứa mã kịch bản (<script> / event handler) không an toàn.");
            }
        }

        return (true, spec.ContentType, spec.MediaType, null);
    }

    public async Task<IReadOnlyList<VinaMediaItem>> ListAsync(
        string routePrefix,
        string? typeFilter = null,
        string? query = null,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var manifest = await LoadOrSeedManifestLockedAsync(routePrefix, ct);
            IEnumerable<VinaMediaItem> items = manifest.Items.OrderByDescending(i => i.CreatedAtUtc);

            if (!string.IsNullOrWhiteSpace(typeFilter) &&
                !typeFilter.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                var normType = typeFilter.Trim().ToLowerInvariant();
                items = items.Where(i => i.MediaType.Equals(normType, StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrWhiteSpace(query))
            {
                var q = query.Trim();
                items = items.Where(i =>
                    i.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    i.FileName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    i.MediaType.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    i.UploadedBy.Contains(q, StringComparison.OrdinalIgnoreCase));
            }

            return items.Select(i => NormalizePublicUrls(i, routePrefix)).ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<VinaMediaItem> SaveUploadAsync(
        string routePrefix,
        string fileName,
        string? title,
        string contentType,
        string mediaType,
        byte[] bytes,
        string uploadedBy,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var manifest = await LoadOrSeedManifestLockedAsync(routePrefix, ct);
            Directory.CreateDirectory(_filesDir);

            var id = $"vm-{Guid.NewGuid():N}"[..15];
            var cleanFileName = SanitizeFileName(fileName);
            var ext = Path.GetExtension(cleanFileName).ToLowerInvariant();
            var storageFileName = $"{id}{ext}";
            var localPath = Path.Combine(_filesDir, storageFileName);

            string source = "local";
            string? remoteUrl = null;

            if (IsR2ExplicitlyConfigured())
            {
                var (ok, r2Url, _) = await CloudflareR2EdgeUploader.TryUploadAsync(
                    bytes, cleanFileName, contentType, "vina-media", id, ct);
                if (ok && !string.IsNullOrWhiteSpace(r2Url))
                {
                    source = "r2";
                    remoteUrl = r2Url;
                }
            }

            // Always persist locally as well (or as primary store) so range streaming & instant preview work reliably
            await File.WriteAllBytesAsync(localPath, bytes, ct);

            var fileUrl = $"{routePrefix.TrimEnd('/')}/file/{id}";
            var displayTitle = string.IsNullOrWhiteSpace(title)
                ? Path.GetFileNameWithoutExtension(cleanFileName)
                : title.Trim();

            var item = new VinaMediaItem(
                Id: id,
                Title: displayTitle,
                FileName: cleanFileName,
                ContentType: contentType,
                MediaType: mediaType,
                SizeBytes: bytes.LongLength,
                Url: fileUrl,
                ThumbnailUrl: mediaType == "image" ? fileUrl : null,
                UploadedBy: string.IsNullOrWhiteSpace(uploadedBy) ? "system" : uploadedBy.Trim(),
                CreatedAtUtc: DateTimeOffset.UtcNow,
                Source: source,
                StorageFileName: storageFileName,
                RemoteUrl: remoteUrl);

            manifest.Items.Add(item);
            await SaveManifestLockedAsync(manifest, ct);
            return NormalizePublicUrls(item, routePrefix);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<(VinaMediaItem? Item, string? LocalFilePath)> GetFileForStreamingAsync(
        string routePrefix,
        string id,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var manifest = await LoadOrSeedManifestLockedAsync(routePrefix, ct);
            var item = manifest.Items.FirstOrDefault(i => i.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (item is null) return (null, null);

            var storageName = item.StorageFileName ?? $"{item.Id}{Path.GetExtension(item.FileName)}";
            var fullPath = Path.Combine(_filesDir, Path.GetFileName(storageName));
            if (!File.Exists(fullPath) && !string.IsNullOrWhiteSpace(item.RemoteUrl))
            {
                var remoteBytes = await CloudflareR2EdgeUploader.TryDownloadAsync(item.RemoteUrl, ct);
                if (remoteBytes is { Length: > 0 })
                {
                    Directory.CreateDirectory(_filesDir);
                    await File.WriteAllBytesAsync(fullPath, remoteBytes, ct);
                }
            }

            return File.Exists(fullPath) ? (item, fullPath) : (item, null);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<(bool Found, bool Authorized, string? Error)> DeleteAsync(
        string routePrefix,
        string id,
        string actorIdentity,
        bool isAdmin,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var manifest = await LoadOrSeedManifestLockedAsync(routePrefix, ct);
            var idx = manifest.Items.FindIndex(i => i.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return (false, true, "Không tìm thấy tệp media.");

            var item = manifest.Items[idx];
            var isOwner = !string.IsNullOrWhiteSpace(actorIdentity) &&
                          item.UploadedBy.Equals(actorIdentity.Trim(), StringComparison.OrdinalIgnoreCase);

            if (!isAdmin && !isOwner)
            {
                return (true, false, "Chỉ Quản trị viên (Admin) hoặc người tải tệp lên mới được quyền xóa tệp media này.");
            }

            manifest.Items.RemoveAt(idx);
            await SaveManifestLockedAsync(manifest, ct);

            var storageName = item.StorageFileName ?? $"{item.Id}{Path.GetExtension(item.FileName)}";
            var localPath = Path.Combine(_filesDir, Path.GetFileName(storageName));
            if (File.Exists(localPath))
            {
                try { File.Delete(localPath); } catch { }
            }

            if (!string.IsNullOrWhiteSpace(item.RemoteUrl))
            {
                await CloudflareR2EdgeUploader.TryDeleteAsync(item.RemoteUrl, ct);
            }

            return (true, true, null);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<VinaMediaManifest> LoadOrSeedManifestLockedAsync(string routePrefix, CancellationToken ct)
    {
        Directory.CreateDirectory(_rootDir);
        Directory.CreateDirectory(_filesDir);

        VinaMediaManifest? manifest = null;
        if (File.Exists(_manifestPath))
        {
            try
            {
                var json = await File.ReadAllTextAsync(_manifestPath, ct);
                manifest = JsonSerializer.Deserialize<VinaMediaManifest>(json, JsonOpts);
            }
            catch
            {
                manifest = null;
            }
        }

        manifest ??= new VinaMediaManifest();

        if (!manifest.Seeded && manifest.Items.Count == 0)
        {
            await SeedStarterAssetsLockedAsync(manifest, routePrefix, ct);
            manifest.Seeded = true;
            await SaveManifestLockedAsync(manifest, ct);
        }

        return manifest;
    }

    private async Task SeedStarterAssetsLockedAsync(VinaMediaManifest manifest, string routePrefix, CancellationToken ct)
    {
        var baseUrl = routePrefix.TrimEnd('/');
        var now = DateTimeOffset.UtcNow;

        // 1. Real valid PNG visual brand card
        var pngBytes = VinaStarterMediaGenerator.GenerateVinaCoreBrandPng(320, 180);
        const string pngId = "seed-png-brand";
        const string pngStorage = "seed-png-brand.png";
        await File.WriteAllBytesAsync(Path.Combine(_filesDir, pngStorage), pngBytes, ct);
        manifest.Items.Add(new VinaMediaItem(
            Id: pngId,
            Title: $"Thẻ Nhận diện Hệ thống {_systemCode} (PNG)",
            FileName: "vinacore-brand-card.png",
            ContentType: "image/png",
            MediaType: "image",
            SizeBytes: pngBytes.LongLength,
            Url: $"{baseUrl}/file/{pngId}",
            ThumbnailUrl: $"{baseUrl}/file/{pngId}",
            UploadedBy: "system@vinacore.vn",
            CreatedAtUtc: now.AddMinutes(-3),
            Source: "seed",
            StorageFileName: pngStorage));

        // 2. Real valid Unicode PDF via VinaPdfWriter
        var pdfBytes = VinaPdfWriter.Generate(new VinaPdfDocumentRequest
        {
            Title = "Tài liệu Hướng dẫn & Hồ sơ Hệ thống VinaCore",
            Subtitle = $"Tài liệu kỹ thuật chuẩn hóa cho ứng dụng {_systemCode} · Media Vault & Dynamic RBAC Copilot",
            SystemName = _systemCode,
            DocumentCode = "VC-DOC-2026",
            MetaLines =
            [
                $"Hệ thống: {_systemCode}",
                "Chuẩn xuất bản: VinaCore.Core PDF Unicode",
                "Phạm vi: Phân quyền RBAC & Kho Media đa định dạng"
            ],
            Kpis =
            [
                new VinaPdfKpi("Định dạng Media", "PNG · PDF · MP4"),
                new VinaPdfKpi("Giới hạn Upload", "25 MB / tệp"),
                new VinaPdfKpi("Bảo mật RBAC", "Strict HTTP 403"),
                new VinaPdfKpi("Streaming Video", "HTTP 206 Ranges")
            ],
            Columns =
            [
                new VinaPdfColumn("Hạng mục", 1.2),
                new VinaPdfColumn("Endpoint chuẩn", 1.8),
                new VinaPdfColumn("Mô tả chức năng", 2.4)
            ],
            Rows =
            [
                ["Thư viện Media", "/api/v1/vina-media", "Liệt kê & lọc tài nguyên PNG, JPG, PDF, MP4, WebM"],
                ["Tải lên tệp", "/api/v1/vina-media/upload", "Kiểm duyệt MIME/phần mở rộng, chặn EXE/HTML/JS"],
                ["Phát trực tuyến", "/api/v1/vina-media/file/{id}", "Hỗ trợ Accept-Ranges: bytes & inline preview"],
                ["Trợ lý AI Copilot", "/api/v1/copilot/chat", "Định tuyến ngôn ngữ tự nhiên tiếng Việt có RBAC"]
            ],
            SignOff = new VinaPdfSignOff("Người lập hồ sơ", "VinaCore Platform Bot", "Quản trị hệ thống", "Admin VinaCore")
        });
        const string pdfId = "seed-pdf-guide";
        const string pdfStorage = "seed-pdf-guide.pdf";
        await File.WriteAllBytesAsync(Path.Combine(_filesDir, pdfStorage), pdfBytes, ct);
        manifest.Items.Add(new VinaMediaItem(
            Id: pdfId,
            Title: "Tài liệu Hướng dẫn & Hồ sơ Hệ thống VinaCore (PDF)",
            FileName: "vinacore-huong-dan-he-thong.pdf",
            ContentType: "application/pdf",
            MediaType: "pdf",
            SizeBytes: pdfBytes.LongLength,
            Url: $"{baseUrl}/file/{pdfId}",
            ThumbnailUrl: null,
            UploadedBy: "system@vinacore.vn",
            CreatedAtUtc: now.AddMinutes(-2),
            Source: "seed",
            StorageFileName: pdfStorage));

        // 3. Real valid playable H.264 Baseline MP4 video asset
        var mp4Bytes = VinaStarterMediaGenerator.GeneratePlayableH264Mp4(width: 128, height: 80, frameCount: 4, fps: 2);
        const string mp4Id = "seed-mp4-demo";
        const string mp4Storage = "seed-mp4-demo.mp4";
        await File.WriteAllBytesAsync(Path.Combine(_filesDir, mp4Storage), mp4Bytes, ct);
        manifest.Items.Add(new VinaMediaItem(
            Id: mp4Id,
            Title: $"Video Giới thiệu Nền tảng {_systemCode} (MP4)",
            FileName: "vinacore-platform-demo.mp4",
            ContentType: "video/mp4",
            MediaType: "video",
            SizeBytes: mp4Bytes.LongLength,
            Url: $"{baseUrl}/file/{mp4Id}",
            ThumbnailUrl: null,
            UploadedBy: "system@vinacore.vn",
            CreatedAtUtc: now.AddMinutes(-1),
            Source: "seed",
            StorageFileName: mp4Storage));
    }

    private async Task SaveManifestLockedAsync(VinaMediaManifest manifest, CancellationToken ct)
    {
        var tmp = _manifestPath + ".tmp";
        var json = JsonSerializer.Serialize(manifest, JsonOpts);
        await File.WriteAllTextAsync(tmp, json, ct);
        File.Move(tmp, _manifestPath, overwrite: true);
    }

    private static VinaMediaItem NormalizePublicUrls(VinaMediaItem item, string routePrefix)
    {
        var url = $"{routePrefix.TrimEnd('/')}/file/{item.Id}";
        return item with
        {
            Url = url,
            ThumbnailUrl = item.MediaType.Equals("image", StringComparison.OrdinalIgnoreCase) ? url : null,
            StorageFileName = null,
            RemoteUrl = null
        };
    }

    private static bool IsR2ExplicitlyConfigured()
    {
        if (string.Equals(Environment.GetEnvironmentVariable("CLOUDFLARE_R2_DISABLED"), "1", StringComparison.OrdinalIgnoreCase))
            return false;

        return !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CLOUDFLARE_MEDIA_UPLOAD_KEY")) ||
               !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MEDIA_UPLOAD_KEY")) ||
               !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CLOUDFLARE_MEDIA_EDGE_URL")) ||
               !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("VINACORE_MEDIA_EDGE_URL"));
    }

    private static string SanitizeFileName(string raw)
    {
        var name = Path.GetFileName(raw?.Trim() ?? "media.bin");
        var clean = new string(name.Select(c =>
            char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_').ToArray());
        return string.IsNullOrWhiteSpace(clean) ? "media.bin" : clean;
    }
}

public static class VinaMediaVaultEndpoints
{
    private static readonly ConditionalWeakTable<IEndpointRouteBuilder, object> MappedApps = new();

    public static IEndpointRouteBuilder MapVinaMediaVault(
        this IEndpointRouteBuilder endpoints,
        string prefix = "/api/v1/vina-media")
    {
        if (!MappedApps.TryAdd(endpoints, new object()))
        {
            return endpoints;
        }

        var cleanPrefix = "/" + prefix.Trim().Trim('/');
        var fallbackStore = new Lazy<VinaMediaVaultStore>(() =>
        {
            var opts = endpoints.ServiceProvider.GetService<VinaCoreOptions>();
            return new VinaMediaVaultStore(opts?.MediaStorageDir, opts?.SystemCode);
        });

        VinaMediaVaultStore ResolveStore(HttpContext http) =>
            http.RequestServices.GetService<VinaMediaVaultStore>() ?? fallbackStore.Value;

        var group = endpoints.MapGroup(cleanPrefix).WithTags("VinaCore Media Vault");

        // 1. List stored media (auto-seeds 3 valid starter files PNG/PDF/MP4 on first list if empty)
        group.MapGet("/", async (
            HttpContext http,
            string? type,
            string? q,
            CancellationToken ct) =>
        {
            var store = ResolveStore(http);
            var allItems = await store.ListAsync(cleanPrefix, null, null, ct);
            var filtered = (string.IsNullOrWhiteSpace(type) && string.IsNullOrWhiteSpace(q))
                ? allItems
                : await store.ListAsync(cleanPrefix, type, q, ct);

            return Results.Ok(new
            {
                items = filtered,
                total = filtered.Count,
                counts = new
                {
                    all = allItems.Count,
                    image = allItems.Count(i => i.MediaType == "image"),
                    pdf = allItems.Count(i => i.MediaType == "pdf"),
                    video = allItems.Count(i => i.MediaType == "video")
                }
            });
        }).AllowAnonymous().WithSummary("Thư viện Media (Ảnh PNG/JPG, Tài liệu PDF, Video MP4/WebM)");

        // 2. Upload media file (multipart/form-data; authenticated users only; max 25 MB; strict MIME/ext validation)
        group.MapPost("/upload", async (HttpContext http, CancellationToken ct) =>
        {
            if (http.User?.Identity?.IsAuthenticated != true)
            {
                return Results.Json(new
                {
                    error = "UNAUTHORIZED",
                    message = "Vui lòng đăng nhập tài khoản hợp lệ để tải tệp lên Media Vault."
                }, statusCode: StatusCodes.Status401Unauthorized);
            }

            if (!http.Request.HasFormContentType)
            {
                return Results.BadRequest(new
                {
                    error = "INVALID_CONTENT_TYPE",
                    message = "Yêu cầu phải sử dụng định dạng multipart/form-data với trường 'file'."
                });
            }

            IFormCollection form;
            try
            {
                form = await http.Request.ReadFormAsync(ct);
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = "INVALID_FORM", message = $"Không thể đọc dữ liệu tệp tải lên: {ex.Message}" });
            }

            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
            if (file is null || file.Length <= 0)
            {
                return Results.BadRequest(new { error = "MISSING_FILE", message = "Thiếu tệp tải lên trong trường 'file'." });
            }

            if (file.Length > VinaMediaVaultStore.MaxUploadBytes)
            {
                return Results.BadRequest(new { error = "FILE_TOO_LARGE", message = "Kích thước tệp vượt quá giới hạn tối đa 25 MB." });
            }

            byte[] bytes;
            using (var ms = new MemoryStream((int)Math.Min(file.Length, VinaMediaVaultStore.MaxUploadBytes)))
            {
                await file.CopyToAsync(ms, ct);
                bytes = ms.ToArray();
            }

            var (valid, safeContentType, mediaType, validationError) =
                VinaMediaVaultStore.ValidateUpload(file.FileName, file.ContentType, bytes);
            if (!valid)
            {
                return Results.BadRequest(new { error = "INVALID_MEDIA_FILE", message = validationError });
            }

            var title = form.TryGetValue("title", out var tVal) ? tVal.ToString() : null;
            var uploadedBy = ResolveActorIdentity(http.User);
            var store = ResolveStore(http);

            var saved = await store.SaveUploadAsync(
                cleanPrefix,
                file.FileName,
                title,
                safeContentType!,
                mediaType!,
                bytes,
                uploadedBy,
                ct);

            return Results.Created(saved.Url, saved);
        }).DisableAntiforgery().WithSummary("Tải lên tệp Media (PNG, JPG, WEBP, SVG, PDF, MP4, WEBM)");

        // 3. Stream exact binary bytes with HTTP Range support (Accept-Ranges: bytes) & inline preview
        group.MapGet("/file/{id}", async (HttpContext http, string id, CancellationToken ct) =>
        {
            var store = ResolveStore(http);
            var (item, localPath) = await store.GetFileForStreamingAsync(cleanPrefix, id, ct);
            if (item is null || string.IsNullOrWhiteSpace(localPath) || !File.Exists(localPath))
            {
                return Results.NotFound(new { error = "MEDIA_NOT_FOUND", message = $"Không tìm thấy tệp media '{id}'." });
            }

            var safeFileName = item.FileName.Replace("\"", "").Replace('\r', ' ').Replace('\n', ' ');
            http.Response.Headers.ContentDisposition = $"inline; filename=\"{safeFileName}\"";
            http.Response.Headers["X-Content-Type-Options"] = "nosniff";
            http.Response.Headers.CacheControl = "public, max-age=3600";

            // enableRangeProcessing: true enables Accept-Ranges: bytes & HTTP 206 Partial Content for MP4/WebM seeking
            return Results.File(localPath, contentType: item.ContentType, enableRangeProcessing: true);
        }).AllowAnonymous().WithSummary("Tải / phát trực tuyến tệp Media (hỗ trợ Range & inline preview)");

        // 4. Delete media item (authenticated Admin or original uploader)
        group.MapDelete("/{id}", async (HttpContext http, string id, CancellationToken ct) =>
        {
            if (http.User?.Identity?.IsAuthenticated != true)
            {
                return Results.Json(new
                {
                    error = "UNAUTHORIZED",
                    message = "Vui lòng đăng nhập để xóa tệp media."
                }, statusCode: StatusCodes.Status401Unauthorized);
            }

            var actorId = ResolveActorIdentity(http.User);
            var isAdmin = IsAdminUser(http.User);
            var store = ResolveStore(http);

            var (found, authorized, error) = await store.DeleteAsync(cleanPrefix, id, actorId, isAdmin, ct);
            if (!found)
            {
                return Results.NotFound(new { error = "MEDIA_NOT_FOUND", message = error });
            }
            if (!authorized)
            {
                return Results.Json(new { error = "FORBIDDEN", message = error }, statusCode: StatusCodes.Status403Forbidden);
            }

            return Results.Ok(new { deleted = true, id });
        }).WithSummary("Xóa tệp khỏi Media Vault (Admin hoặc chủ sở hữu)");

        return endpoints;
    }

    private static string ResolveActorIdentity(ClaimsPrincipal user) =>
        user.FindFirstValue("email")
        ?? user.FindFirstValue(ClaimTypes.Email)
        ?? user.FindFirstValue("sub")
        ?? user.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? user.Identity?.Name
        ?? "authenticated-user";

    private static bool IsAdminUser(ClaimsPrincipal user)
    {
        var roles = user.FindAll(ClaimTypes.Role)
            .Concat(user.FindAll("role"))
            .Concat(user.FindAll("roles"))
            .SelectMany(c => c.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

        return roles.Any(r =>
            r.Equals("Admin", StringComparison.OrdinalIgnoreCase) ||
            r.Equals("SuperAdmin", StringComparison.OrdinalIgnoreCase) ||
            r.Equals("GlobalAdmin", StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>
/// Pure managed generators for valid starter PNG images (RFC 2083) and valid playable H.264 Baseline MP4 videos (ISO/IEC 14496-12 + 14496-10).
/// Zero native libraries required.
/// </summary>
public static class VinaStarterMediaGenerator
{
    private static readonly uint[] Crc32Table = BuildCrc32Table();

    /// <summary>
    /// Generates a real, crisp 24-bit RGB PNG visual card with valid PNG signature, IHDR, zlib-compressed IDAT, IEND, and IEEE CRC32.
    /// </summary>
    public static byte[] GenerateVinaCoreBrandPng(int width = 320, int height = 180)
    {
        var raw = new byte[height * (1 + width * 3)];
        var offset = 0;

        for (var y = 0; y < height; y++)
        {
            raw[offset++] = 0; // PNG filter type 0 (None)
            var t = (double)y / Math.Max(1, height - 1);

            for (var x = 0; x < width; x++)
            {
                var u = (double)x / Math.Max(1, width - 1);

                // Base deep navy -> royal blue gradient
                byte r = (byte)(15 + (int)(15 * t + 10 * u));
                byte g = (byte)(23 + (int)(35 * t + 18 * u));
                byte b = (byte)(42 + (int)(96 * t + 45 * u));

                // Top sky-blue accent bar
                if (y < 8)
                {
                    r = 56; g = 189; b = 248;
                }
                // Inner glass card frame
                else if (x >= 20 && x < width - 20 && y >= 24 && y < height - 20)
                {
                    var isBorder = x == 20 || x == width - 21 || y == 24 || y == height - 21;
                    if (isBorder)
                    {
                        r = 96; g = 165; b = 250;
                    }
                    else
                    {
                        r = (byte)Math.Min(255, r + 8);
                        g = (byte)Math.Min(255, g + 12);
                        b = (byte)Math.Min(255, b + 18);
                    }

                    // Geometric "V" VinaCore emblem on left
                    var lx = x - 54;
                    var ly = y - 50;
                    if (ly >= 0 && ly < 76)
                    {
                        var leftArm = Math.Abs(lx - (ly * 0.42)) < 7.5;
                        var rightArm = Math.Abs((64 - lx) - (ly * 0.42)) < 7.5;
                        if (leftArm || rightArm)
                        {
                            r = 56; g = 189; b = 248;
                        }
                    }

                    // Clean KPI bars on right
                    if (x >= 145 && x < 275)
                    {
                        if (y >= 54 && y < 68 && x < 260) { r = 241; g = 245; b = 249; }
                        else if (y >= 82 && y < 94 && x < 238) { r = 56; g = 189; b = 248; }
                        else if (y >= 106 && y < 118 && x < 215) { r = 52; g = 211; b = 153; }
                        else if (y >= 130 && y < 142 && x < 248) { r = 129; g = 140; b = 248; }
                    }
                }

                raw[offset++] = r;
                raw[offset++] = g;
                raw[offset++] = b;
            }
        }

        byte[] compressedIdat;
        using (var idatMs = new MemoryStream())
        {
            using (var zlib = new ZLibStream(idatMs, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(raw, 0, raw.Length);
            }
            compressedIdat = idatMs.ToArray();
        }

        using var png = new MemoryStream();
        // PNG Magic Signature
        png.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

        // IHDR Chunk
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), height);
        ihdr[8] = 8; // Bit depth = 8
        ihdr[9] = 2; // Color type = Truecolor (RGB)
        ihdr[10] = 0; // Compression = deflate
        ihdr[11] = 0; // Filter = adaptive
        ihdr[12] = 0; // Interlace = none
        WritePngChunk(png, "IHDR", ihdr);

        // IDAT Chunk
        WritePngChunk(png, "IDAT", compressedIdat);

        // IEND Chunk
        WritePngChunk(png, "IEND", Array.Empty<byte>());

        return png.ToArray();
    }

    /// <summary>
    /// Generates a real, valid, browser-playable H.264 Constrained Baseline (avc1.42C014) MP4 file
    /// using ITU-T H.264 I_PCM IDR frames with faststart moov-before-mdat layout.
    /// Width and height must be multiples of 16.
    /// </summary>
    public static byte[] GeneratePlayableH264Mp4(int width = 128, int height = 80, int frameCount = 4, int fps = 2)
    {
        if (width % 16 != 0 || height % 16 != 0)
        {
            throw new ArgumentException("H.264 macroblock dimensions must be multiples of 16.");
        }

        var mbW = width / 16;
        var mbH = height / 16;
        var sps = BuildH264Sps(mbW, mbH);
        var pps = BuildH264Pps();

        var avccFrames = new List<byte[]>(frameCount);
        for (var f = 0; f < frameCount; f++)
        {
            var idrNal = BuildH264IdrIpcmFrame(mbW, mbH, f, frameCount);
            var avcc = new byte[4 + idrNal.Length];
            BinaryPrimitives.WriteInt32BigEndian(avcc.AsSpan(0, 4), idrNal.Length);
            Buffer.BlockCopy(idrNal, 0, avcc, 4, idrNal.Length);
            avccFrames.Add(avcc);
        }

        var ftyp = BuildFtypBox();
        var mdatPayloadSize = avccFrames.Sum(x => x.Length);

        // Build moov twice: first with placeholder stco offset=0 to determine exact moov size, then with exact mdat payload offset
        var sampleSizes = avccFrames.Select(x => x.Length).ToArray();
        var moovProbe = BuildMoovBox(width, height, fps, sps, pps, sampleSizes, mdatDataOffset: 0);
        var exactMdatPayloadOffset = ftyp.Length + moovProbe.Length + 8;
        var moov = BuildMoovBox(width, height, fps, sps, pps, sampleSizes, exactMdatPayloadOffset);

        using var mp4 = new MemoryStream(ftyp.Length + moov.Length + 8 + mdatPayloadSize);
        mp4.Write(ftyp);
        mp4.Write(moov);

        Span<byte> mdatHeader = stackalloc byte[8];
        BinaryPrimitives.WriteInt32BigEndian(mdatHeader[..4], 8 + mdatPayloadSize);
        Encoding.ASCII.GetBytes("mdat", mdatHeader[4..8]);
        mp4.Write(mdatHeader);

        foreach (var frame in avccFrames)
        {
            mp4.Write(frame);
        }

        return mp4.ToArray();
    }

    private static byte[] BuildH264Sps(int mbW, int mbH)
    {
        var bw = new H264BitWriter();
        bw.WriteBits(0x42, 8); // profile_idc = 66 (Baseline)
        bw.WriteBits(0xC0, 8); // constraint_set0_flag=1, constraint_set1_flag=1 (Constrained Baseline)
        bw.WriteBits(0x14, 8); // level_idc = 20 (Level 2.0)
        bw.WriteUE(0);         // seq_parameter_set_id = 0
        bw.WriteUE(0);         // log2_max_frame_num_minus4 = 0
        bw.WriteUE(2);         // pic_order_cnt_type = 2 (no POC fields in slice header)
        bw.WriteUE(0);         // max_num_ref_frames = 0
        bw.WriteBit(0);        // gaps_in_frame_num_value_allowed_flag = 0
        bw.WriteUE(mbW - 1);   // pic_width_in_mbs_minus1
        bw.WriteUE(mbH - 1);   // pic_height_in_map_units_minus1
        bw.WriteBit(1);        // frame_mbs_only_flag = 1
        bw.WriteBit(1);        // direct_8x8_inference_flag = 1
        bw.WriteBit(0);        // frame_cropping_flag = 0
        bw.WriteBit(0);        // vui_parameters_present_flag = 0
        bw.WriteRbspTrailingBits();
        return WrapNalUnit(0x67, bw.ToArray());
    }

    private static byte[] BuildH264Pps()
    {
        var bw = new H264BitWriter();
        bw.WriteUE(0);         // pic_parameter_set_id = 0
        bw.WriteUE(0);         // seq_parameter_set_id = 0
        bw.WriteBit(0);        // entropy_coding_mode_flag = 0 (CAVLC)
        bw.WriteBit(0);        // bottom_field_pic_order_in_frame_present_flag = 0
        bw.WriteUE(0);         // num_slice_groups_minus1 = 0
        bw.WriteUE(0);         // num_ref_idx_l0_default_active_minus1 = 0
        bw.WriteUE(0);         // num_ref_idx_l1_default_active_minus1 = 0
        bw.WriteBit(0);        // weighted_pred_flag = 0
        bw.WriteBits(0, 2);    // weighted_bipred_idc = 0
        bw.WriteSE(0);         // pic_init_qp_minus26 = 0
        bw.WriteSE(0);         // pic_init_qs_minus26 = 0
        bw.WriteSE(0);         // chroma_qp_index_offset = 0
        bw.WriteBit(0);        // deblocking_filter_control_present_flag = 0
        bw.WriteBit(0);        // constrained_intra_pred_flag = 0
        bw.WriteBit(0);        // redundant_pic_cnt_present_flag = 0
        bw.WriteRbspTrailingBits();
        return WrapNalUnit(0x68, bw.ToArray());
    }

    private static byte[] BuildH264IdrIpcmFrame(int mbW, int mbH, int frameIndex, int frameCount)
    {
        var bw = new H264BitWriter();
        // Slice Header (IDR I-slice)
        bw.WriteUE(0);                  // first_mb_in_slice = 0
        bw.WriteUE(7);                  // slice_type = 7 (I-slice)
        bw.WriteUE(0);                  // pic_parameter_set_id = 0
        bw.WriteBits(0, 4);             // frame_num = 0 (4 bits because log2_max_frame_num_minus4 = 0)
        bw.WriteUE(frameIndex % 65535); // idr_pic_id
        bw.WriteBit(0);                 // no_output_of_prior_pics_flag = 0
        bw.WriteBit(0);                 // long_term_reference_flag = 0
        bw.WriteSE(0);                  // slice_qp_delta = 0

        // Animated navy-to-sky progress bar across frames in BT.601 YCbCr
        var activeCol = frameIndex % Math.Max(1, mbW);

        for (var my = 0; my < mbH; my++)
        {
            for (var mx = 0; mx < mbW; mx++)
            {
                bw.WriteUE(25);        // mb_type = 25 (I_PCM)
                bw.AlignToByteZero();  // pcm_alignment_zero_bit

                var isBar = my == mbH / 2 && mx <= activeCol + 1;
                var isTopStrip = my == 0;

                byte yVal = isTopStrip ? (byte)165 : (isBar ? (byte)210 : (byte)(36 + my * 14));
                byte cbVal = isTopStrip ? (byte)168 : (isBar ? (byte)176 : (byte)150);
                byte crVal = isTopStrip ? (byte)96 : (isBar ? (byte)88 : (byte)112);

                // 16x16 Luma (256 bytes)
                for (var i = 0; i < 256; i++) bw.WriteRawByte(yVal);
                // 8x8 Cb (64 bytes)
                for (var i = 0; i < 64; i++) bw.WriteRawByte(cbVal);
                // 8x8 Cr (64 bytes)
                for (var i = 0; i < 64; i++) bw.WriteRawByte(crVal);
            }
        }

        bw.WriteRbspTrailingBits();
        return WrapNalUnit(0x65, bw.ToArray());
    }

    private static byte[] WrapNalUnit(byte nalHeader, byte[] rbsp)
    {
        var ebsp = new List<byte>(rbsp.Length + 16) { nalHeader };
        var zeroCount = 0;
        foreach (var b in rbsp)
        {
            if (zeroCount == 2 && b <= 3)
            {
                ebsp.Add(0x03); // Emulation prevention byte
                zeroCount = 0;
            }
            ebsp.Add(b);
            zeroCount = b == 0 ? zeroCount + 1 : 0;
        }
        return ebsp.ToArray();
    }

    private static byte[] BuildFtypBox()
    {
        using var ms = new MemoryStream();
        ms.Write(Encoding.ASCII.GetBytes("isom"));
        WriteUInt32BE(ms, 512);
        ms.Write(Encoding.ASCII.GetBytes("isom"));
        ms.Write(Encoding.ASCII.GetBytes("iso2"));
        ms.Write(Encoding.ASCII.GetBytes("avc1"));
        ms.Write(Encoding.ASCII.GetBytes("mp41"));
        return WrapMp4Box("ftyp", ms.ToArray());
    }

    private static byte[] BuildMoovBox(
        int width,
        int height,
        int fps,
        byte[] sps,
        byte[] pps,
        int[] sampleSizes,
        int mdatDataOffset)
    {
        var sampleCount = sampleSizes.Length;
        const uint mvhdTimescale = 1000;
        var mvhdDuration = (uint)((sampleCount * (long)mvhdTimescale) / Math.Max(1, fps));

        // mvhd
        byte[] mvhd;
        using (var ms = new MemoryStream())
        {
            WriteUInt32BE(ms, 0); // version=0, flags=0
            WriteUInt32BE(ms, 0); // creation_time
            WriteUInt32BE(ms, 0); // modification_time
            WriteUInt32BE(ms, mvhdTimescale);
            WriteUInt32BE(ms, mvhdDuration);
            WriteUInt32BE(ms, 0x00010000); // rate = 1.0
            WriteUInt16BE(ms, 0x0100);     // volume = 1.0
            ms.Write(new byte[10]);        // reserved
            WriteIdentityMatrix(ms);
            ms.Write(new byte[24]);        // pre_defined
            WriteUInt32BE(ms, 2);          // next_track_ID = 2
            mvhd = WrapMp4Box("mvhd", ms.ToArray());
        }

        // tkhd
        byte[] tkhd;
        using (var ms = new MemoryStream())
        {
            WriteUInt32BE(ms, 0x00000003); // version=0, flags=3 (enabled | in_movie)
            WriteUInt32BE(ms, 0);          // creation_time
            WriteUInt32BE(ms, 0);          // modification_time
            WriteUInt32BE(ms, 1);          // track_ID = 1
            WriteUInt32BE(ms, 0);          // reserved
            WriteUInt32BE(ms, mvhdDuration);
            ms.Write(new byte[8]);         // reserved
            WriteUInt16BE(ms, 0);          // layer
            WriteUInt16BE(ms, 0);          // alternate_group
            WriteUInt16BE(ms, 0);          // volume (0 for video)
            WriteUInt16BE(ms, 0);          // reserved
            WriteIdentityMatrix(ms);
            WriteUInt32BE(ms, (uint)(width << 16));
            WriteUInt32BE(ms, (uint)(height << 16));
            tkhd = WrapMp4Box("tkhd", ms.ToArray());
        }

        // mdhd
        byte[] mdhd;
        using (var ms = new MemoryStream())
        {
            WriteUInt32BE(ms, 0);
            WriteUInt32BE(ms, 0);
            WriteUInt32BE(ms, 0);
            WriteUInt32BE(ms, (uint)fps);
            WriteUInt32BE(ms, (uint)sampleCount);
            WriteUInt16BE(ms, 0x55C4); // language = und
            WriteUInt16BE(ms, 0);
            mdhd = WrapMp4Box("mdhd", ms.ToArray());
        }

        // hdlr
        byte[] hdlr;
        using (var ms = new MemoryStream())
        {
            WriteUInt32BE(ms, 0);
            WriteUInt32BE(ms, 0);
            ms.Write(Encoding.ASCII.GetBytes("vide"));
            ms.Write(new byte[12]);
            ms.Write(Encoding.ASCII.GetBytes("VinaCore Video\0"));
            hdlr = WrapMp4Box("hdlr", ms.ToArray());
        }

        // vmhd
        byte[] vmhd;
        using (var ms = new MemoryStream())
        {
            WriteUInt32BE(ms, 0x00000001); // flags=1
            WriteUInt16BE(ms, 0);
            ms.Write(new byte[6]);
            vmhd = WrapMp4Box("vmhd", ms.ToArray());
        }

        // dinf -> dref -> url
        byte[] dinf;
        using (var urlMs = new MemoryStream())
        {
            WriteUInt32BE(urlMs, 0x00000001); // self-contained flag
            var urlBox = WrapMp4Box("url ", urlMs.ToArray());
            using var drefMs = new MemoryStream();
            WriteUInt32BE(drefMs, 0);
            WriteUInt32BE(drefMs, 1);
            drefMs.Write(urlBox);
            dinf = WrapMp4Box("dinf", WrapMp4Box("dref", drefMs.ToArray()));
        }

        // avcC
        byte[] avcC;
        using (var ms = new MemoryStream())
        {
            ms.WriteByte(1);      // configurationVersion
            ms.WriteByte(sps[1]); // AVCProfileIndication
            ms.WriteByte(sps[2]); // profile_compatibility
            ms.WriteByte(sps[3]); // AVCLevelIndication
            ms.WriteByte(0xFF);   // lengthSizeMinusOne = 3 (4-byte NAL length)
            ms.WriteByte(0xE1);   // numOfSequenceParameterSets = 1
            WriteUInt16BE(ms, (ushort)sps.Length);
            ms.Write(sps);
            ms.WriteByte(1);      // numOfPictureParameterSets = 1
            WriteUInt16BE(ms, (ushort)pps.Length);
            ms.Write(pps);
            avcC = WrapMp4Box("avcC", ms.ToArray());
        }

        // avc1 -> stsd
        byte[] stsd;
        using (var avc1Ms = new MemoryStream())
        {
            avc1Ms.Write(new byte[6]);          // reserved
            WriteUInt16BE(avc1Ms, 1);           // data_reference_index
            avc1Ms.Write(new byte[16]);         // pre_defined + reserved
            WriteUInt16BE(avc1Ms, (ushort)width);
            WriteUInt16BE(avc1Ms, (ushort)height);
            WriteUInt32BE(avc1Ms, 0x00480000);  // horizresolution = 72 dpi
            WriteUInt32BE(avc1Ms, 0x00480000);  // vertresolution = 72 dpi
            WriteUInt32BE(avc1Ms, 0);           // reserved
            WriteUInt16BE(avc1Ms, 1);           // frame_count = 1
            avc1Ms.Write(new byte[32]);         // compressorname
            WriteUInt16BE(avc1Ms, 0x0018);      // depth = 24
            WriteUInt16BE(avc1Ms, 0xFFFF);      // pre_defined = -1
            avc1Ms.Write(avcC);
            var avc1 = WrapMp4Box("avc1", avc1Ms.ToArray());

            using var stsdMs = new MemoryStream();
            WriteUInt32BE(stsdMs, 0);
            WriteUInt32BE(stsdMs, 1);
            stsdMs.Write(avc1);
            stsd = WrapMp4Box("stsd", stsdMs.ToArray());
        }

        // stts
        byte[] stts;
        using (var ms = new MemoryStream())
        {
            WriteUInt32BE(ms, 0);
            WriteUInt32BE(ms, 1);
            WriteUInt32BE(ms, (uint)sampleCount);
            WriteUInt32BE(ms, 1); // delta = 1 tick (1/fps sec)
            stts = WrapMp4Box("stts", ms.ToArray());
        }

        // stss (all IDR frames are sync samples)
        byte[] stss;
        using (var ms = new MemoryStream())
        {
            WriteUInt32BE(ms, 0);
            WriteUInt32BE(ms, (uint)sampleCount);
            for (var i = 1; i <= sampleCount; i++) WriteUInt32BE(ms, (uint)i);
            stss = WrapMp4Box("stss", ms.ToArray());
        }

        // stsc
        byte[] stsc;
        using (var ms = new MemoryStream())
        {
            WriteUInt32BE(ms, 0);
            WriteUInt32BE(ms, 1);
            WriteUInt32BE(ms, 1); // first_chunk = 1
            WriteUInt32BE(ms, (uint)sampleCount); // samples_per_chunk
            WriteUInt32BE(ms, 1); // sample_description_index = 1
            stsc = WrapMp4Box("stsc", ms.ToArray());
        }

        // stsz
        byte[] stsz;
        using (var ms = new MemoryStream())
        {
            WriteUInt32BE(ms, 0);
            WriteUInt32BE(ms, 0); // variable sample sizes
            WriteUInt32BE(ms, (uint)sampleCount);
            foreach (var sz in sampleSizes) WriteUInt32BE(ms, (uint)sz);
            stsz = WrapMp4Box("stsz", ms.ToArray());
        }

        // stco
        byte[] stco;
        using (var ms = new MemoryStream())
        {
            WriteUInt32BE(ms, 0);
            WriteUInt32BE(ms, 1);
            WriteUInt32BE(ms, (uint)mdatDataOffset);
            stco = WrapMp4Box("stco", ms.ToArray());
        }

        var stbl = WrapMp4Box("stbl", ConcatBytes(stsd, stts, stss, stsc, stsz, stco));
        var minf = WrapMp4Box("minf", ConcatBytes(vmhd, dinf, stbl));
        var mdia = WrapMp4Box("mdia", ConcatBytes(mdhd, hdlr, minf));
        var trak = WrapMp4Box("trak", ConcatBytes(tkhd, mdia));
        return WrapMp4Box("moov", ConcatBytes(mvhd, trak));
    }

    private static byte[] WrapMp4Box(string type, byte[] payload)
    {
        var box = new byte[8 + payload.Length];
        BinaryPrimitives.WriteInt32BigEndian(box.AsSpan(0, 4), box.Length);
        Encoding.ASCII.GetBytes(type, box.AsSpan(4, 4));
        Buffer.BlockCopy(payload, 0, box, 8, payload.Length);
        return box;
    }

    private static byte[] ConcatBytes(params byte[][] parts)
    {
        var total = parts.Sum(p => p.Length);
        var buf = new byte[total];
        var pos = 0;
        foreach (var p in parts)
        {
            Buffer.BlockCopy(p, 0, buf, pos, p.Length);
            pos += p.Length;
        }
        return buf;
    }

    private static void WriteUInt32BE(Stream s, uint val)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, val);
        s.Write(b);
    }

    private static void WriteUInt16BE(Stream s, ushort val)
    {
        Span<byte> b = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(b, val);
        s.Write(b);
    }

    private static void WriteIdentityMatrix(Stream s)
    {
        WriteUInt32BE(s, 0x00010000); WriteUInt32BE(s, 0); WriteUInt32BE(s, 0);
        WriteUInt32BE(s, 0); WriteUInt32BE(s, 0x00010000); WriteUInt32BE(s, 0);
        WriteUInt32BE(s, 0); WriteUInt32BE(s, 0); WriteUInt32BE(s, 0x40000000);
    }

    private static void WritePngChunk(Stream s, string type, byte[] data)
    {
        Span<byte> lenBuf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lenBuf, data.Length);
        s.Write(lenBuf);

        var typeBytes = Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        if (data.Length > 0) s.Write(data);

        var crc = ComputeCrc32(typeBytes, data);
        Span<byte> crcBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBuf, crc);
        s.Write(crcBuf);
    }

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320U ^ (c >> 1) : (c >> 1);
            table[n] = c;
        }
        return table;
    }

    private static uint ComputeCrc32(byte[] a, byte[] b)
    {
        uint crc = 0xFFFFFFFFU;
        foreach (var x in a) crc = Crc32Table[(crc ^ x) & 0xFF] ^ (crc >> 8);
        foreach (var x in b) crc = Crc32Table[(crc ^ x) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFU;
    }

    private sealed class H264BitWriter
    {
        private readonly List<byte> _bytes = [];
        private int _currentByte;
        private int _bitCount;

        public void WriteBit(int bit)
        {
            _currentByte = (_currentByte << 1) | (bit & 1);
            _bitCount++;
            if (_bitCount == 8)
            {
                _bytes.Add((byte)_currentByte);
                _currentByte = 0;
                _bitCount = 0;
            }
        }

        public void WriteBits(uint value, int count)
        {
            for (var i = count - 1; i >= 0; i--)
                WriteBit((int)((value >> i) & 1));
        }

        public void WriteUE(int value)
        {
            var codeNum = (uint)value + 1;
            var bits = 0;
            for (var t = codeNum; t > 0; t >>= 1) bits++;
            var leadingZeros = bits - 1;
            for (var i = 0; i < leadingZeros; i++) WriteBit(0);
            WriteBits(codeNum, bits);
        }

        public void WriteSE(int value)
        {
            var mapped = value <= 0 ? (-2 * value) : (2 * value - 1);
            WriteUE(mapped);
        }

        public void AlignToByteZero()
        {
            while (_bitCount != 0) WriteBit(0);
        }

        public void WriteRawByte(byte b)
        {
            if (_bitCount == 0)
            {
                _bytes.Add(b);
            }
            else
            {
                WriteBits(b, 8);
            }
        }

        public void WriteRbspTrailingBits()
        {
            WriteBit(1);
            while (_bitCount != 0) WriteBit(0);
        }

        public byte[] ToArray() => _bytes.ToArray();
    }
}
