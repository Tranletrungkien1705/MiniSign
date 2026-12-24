using System.Buffers.Binary;
using System.Data.Common;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using VinaCore.Core.Data;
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

/// <summary>Ảnh, video, PDF gắn với một bản ghi nghiệp vụ; mỗi trường là danh sách đường dẫn, mỗi dòng một đường dẫn.</summary>
public sealed record VinaMediaBundle(string? Images, string? Videos, string? Pdfs);

/// <summary>Không có chỗ lưu bền cho tệp này; Message hiện thẳng cho người dùng.</summary>
public sealed class VinaMediaStorageException(string message) : Exception(message);

internal sealed class VinaMediaManifest
{
    public List<VinaMediaItem> Items { get; set; } = [];
}

/// <summary>
/// Kho ảnh, PDF, video dùng chung. Sổ tệp nằm trong cơ sở dữ liệu (bảng VinaCoreMediaItems, SQLite và PostgreSQL);
/// nội dung nằm ở Cloudflare R2, hoặc ngay trong cơ sở dữ liệu khi R2 không dùng được. Ổ đĩa chỉ là bộ đệm:
/// container dựng lại thì tệp tự lấy về từ R2 hoặc cơ sở dữ liệu.
/// </summary>
public sealed class VinaMediaVaultStore : IAsyncDisposable
{
    public const long MaxUploadBytes = 25L * 1024 * 1024; // 25 MB
    public const long MaxDatabaseBytes = 2L * 1024 * 1024; // 2 MB: giới hạn khi phải giữ nội dung trong cơ sở dữ liệu
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private const string MarkerId = "__ready";
    internal const string DefaultOrg = "default"; // app không chia tổ chức
    private const string Columns = "\"Id\", \"Title\", \"FileName\", \"ContentType\", \"MediaType\", \"SizeBytes\", \"UploadedBy\", \"CreatedAtUtc\", \"Source\", \"StorageFileName\", \"RemoteUrl\", \"OrgId\"";

    private static readonly Dictionary<string, (string ContentType, string MediaType)> AllowedExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [".png"] = ("image/png", "image"),
            [".jpg"] = ("image/jpeg", "image"),
            [".jpeg"] = ("image/jpeg", "image"),
            [".jfif"] = ("image/jpeg", "image"),
            [".webp"] = ("image/webp", "image"),
            [".gif"] = ("image/gif", "image"),
            [".bmp"] = ("image/bmp", "image"),
            [".avif"] = ("image/avif", "image"),
            [".svg"] = ("image/svg+xml", "image"),
            [".pdf"] = ("application/pdf", "pdf"),
            [".mp4"] = ("video/mp4", "video"),
            [".webm"] = ("video/webm", "video")
        };

    private const string AllowedLabel = "PNG, JPG, WEBP, GIF, BMP, AVIF, SVG, PDF, MP4, WEBM";

    private static readonly Regex UnsafeSvg = new(
        @"<\s*(script|foreignObject|iframe|embed|object|handler)\b|[\s/""']on[a-z]+\s*=|javascript\s*:|<!ENTITY|data:text/html",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly string _rootDir;
    private readonly string _systemCode;
    private readonly VinaDbConnectionPool _pool;
    private readonly SemaphoreSlim _readyGate = new(1, 1);
    private bool _ready;

    public VinaMediaVaultStore(string? storageDir = null, string? systemCode = null, string? connectionString = null)
    {
        var configured = !string.IsNullOrWhiteSpace(storageDir)
            ? storageDir.Trim()
            : Environment.GetEnvironmentVariable("VINA_MEDIA_STORAGE_DIR");

        _systemCode = string.IsNullOrWhiteSpace(systemCode) ? "VinaCore" : systemCode.Trim();
        _rootDir = FirstWritableDir(
            string.IsNullOrWhiteSpace(configured) ? Path.Combine(AppContext.BaseDirectory, "App_Data", "vina-media") : configured,
            Path.Combine(Path.GetTempPath(), "vina-media", _systemCode));
        _pool = new VinaDbConnectionPool(string.IsNullOrWhiteSpace(connectionString)
            ? $"Data Source={Path.Combine(_rootDir, "vina-media.db")}"
            : connectionString);
    }

    public string StorageDirectory => _rootDir;

    /// <summary>App_Data không ghi được (ổ chỉ đọc, chạy bằng user thường) thì dùng thư mục tạm.</summary>
    private static string FirstWritableDir(string preferred, string fallback)
    {
        try
        {
            Directory.CreateDirectory(preferred);
            var probe = Path.Combine(preferred, $".probe-{Guid.NewGuid():N}");
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return preferred;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            Directory.CreateDirectory(fallback);
            return fallback;
        }
    }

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

        var ext = Path.GetExtension(Path.GetFileName(fileName?.Trim() ?? string.Empty));
        var actual = DetectContent(bytes);
        if (actual == "heic" || ext.Equals(".heic", StringComparison.OrdinalIgnoreCase) || ext.Equals(".heif", StringComparison.OrdinalIgnoreCase))
        {
            return (false, null, null, "Ảnh HEIC của iPhone không xem được trên trình duyệt. Hãy đổi sang JPG rồi tải lại.");
        }

        if (!AllowedExtensions.TryGetValue(ext, out var spec))
        {
            return (false, null, null, $"Định dạng tệp '{ext}' không được hỗ trợ. Chỉ cho phép: {AllowedLabel}.");
        }

        var mime = (incomingContentType ?? string.Empty).Split(';')[0].Trim().ToLowerInvariant();
        if (mime.Contains("html", StringComparison.Ordinal) || mime.Contains("script", StringComparison.Ordinal) ||
            mime.Contains("x-ms", StringComparison.Ordinal) || mime.Contains("x-executable", StringComparison.Ordinal) ||
            mime.Contains("x-dosexec", StringComparison.Ordinal) || mime.Contains("x-sh", StringComparison.Ordinal))
        {
            return (false, null, null, $"Loại MIME '{mime}' không được phép tải lên.");
        }

        // Nội dung quyết định loại tệp, không tin phần mở rộng: chữ đổi đuôi .png bị chặn, ảnh JPG đặt tên .png vẫn nhận đúng loại.
        var found = AllowedExtensions.Values.FirstOrDefault(v => v.ContentType == actual);
        if (found.MediaType is null || found.MediaType != spec.MediaType)
        {
            return (false, null, null, $"Nội dung tệp không phải {ext.TrimStart('.').ToUpperInvariant()} hợp lệ.");
        }

        if (actual == "image/svg+xml" && UnsafeSvg.IsMatch(System.Net.WebUtility.HtmlDecode(Encoding.UTF8.GetString(bytes))))
        {
            return (false, null, null, "Tệp SVG chứa mã chạy được nên không nhận.");
        }

        return (true, found.ContentType, found.MediaType, null);
    }

    private static readonly Regex PersonalPaper = new(
        @"cccd|cmnd|căn[\s_-]*cước|can[\s_-]*cuoc|chứng[\s_-]*minh[\s_-]*(nhân|thư)|hộ[\s_-]*chiếu|ho[\s_-]*chieu|passport|hợp[\s_-]*đồng|hop[\s_-]*dong",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>PDF, hợp đồng, giấy tờ tùy thân: phải đăng nhập mới mở được. Tệp mẫu của hệ thống thì không.</summary>
    // shortcut: ảnh giấy tờ chỉ nhận ra qua tên tệp hoặc tiêu đề; cần chắc chắn thì app bật RequireLoginForMediaFiles.
    internal static bool IsPrivateDocument(VinaMediaItem i) =>
        i.Source != "seed" && (i.MediaType == "pdf" || PersonalPaper.IsMatch($"{i.Title} {i.FileName}".Normalize(NormalizationForm.FormC)));

    private static string? DetectContent(byte[] b)
    {
        bool At(int offset, ReadOnlySpan<byte> magic) => b.Length >= offset + magic.Length && b.AsSpan(offset, magic.Length).SequenceEqual(magic);

        if (At(0, [0x89, 0x50, 0x4E, 0x47])) return "image/png";
        if (At(0, [0xFF, 0xD8, 0xFF])) return "image/jpeg";
        if (At(0, "GIF8"u8)) return "image/gif";
        if (At(0, "RIFF"u8) && At(8, "WEBP"u8)) return "image/webp";
        if (At(0, [0x1A, 0x45, 0xDF, 0xA3])) return "video/webm";
        if (At(4, "ftyp"u8))
        {
            var brand = Encoding.ASCII.GetString(b, 8, Math.Min(4, b.Length - 8));
            return brand switch
            {
                "avif" or "avis" => "image/avif",
                "heic" or "heix" or "hevc" or "heim" or "heis" or "mif1" or "msf1" => "heic",
                _ => "video/mp4"
            };
        }
        if (b.AsSpan(0, Math.Min(b.Length, 1024)).IndexOf("%PDF-"u8) >= 0) return "application/pdf";
        if (At(0, "BM"u8) && b.Length > 26) return "image/bmp";
        var head = Encoding.UTF8.GetString(b, 0, Math.Min(b.Length, 4096)).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return head.StartsWith('<') && head.Contains("<svg", StringComparison.OrdinalIgnoreCase) && !head.StartsWith("<html", StringComparison.OrdinalIgnoreCase) && !head.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase)
            ? "image/svg+xml"
            : null;
    }

    /// <param name="orgId">Tổ chức của người xem; tệp của tổ chức khác bị ẩn. null = chưa đăng nhập, chỉ thấy tệp mẫu.</param>
    /// <param name="viewer">Người xem. Có giá trị thì tệp cũ chưa ghi tổ chức chỉ hiện với người tải lên (hoặc app không chia tổ chức).</param>
    /// <param name="seeUploaders">false: bỏ email người tải của người khác, và không tìm theo email đó được.</param>
    public async Task<IReadOnlyList<VinaMediaItem>> ListAsync(
        string routePrefix,
        string? typeFilter = null,
        string? query = null,
        string? orgId = null,
        CancellationToken ct = default,
        string? viewer = null,
        bool seeUploaders = true)
    {
        await EnsureReadyAsync(ct);
        var rows = await _pool.ExecuteAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT {Columns} FROM "VinaCoreMediaItems"
                WHERE "AppCode" = @app AND "Id" <> '{MarkerId}' AND ("Source" = 'seed' OR (@org <> '' AND ("OrgId" = @org OR "OrgId" = '')))
                ORDER BY "CreatedAtUtc" DESC
                """;
            VinaDbUtil.AddParameter(cmd, "@app", _systemCode);
            VinaDbUtil.AddParameter(cmd, "@org", orgId ?? string.Empty);
            var list = new List<VinaMediaItem>();
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var (item, org) = Read(r);
                var mine = item.UploadedBy.Equals(viewer, StringComparison.OrdinalIgnoreCase);
                if (viewer is not null && org.Length == 0 && item.Source != "seed" && !mine && orgId != DefaultOrg) continue;
                list.Add(seeUploaders || mine ? item : item with { UploadedBy = string.Empty });
            }
            return list;
        }, ct);

        IEnumerable<VinaMediaItem> items = rows;
        if (!string.IsNullOrWhiteSpace(typeFilter) && !typeFilter.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            items = items.Where(i => i.MediaType.Equals(typeFilter.Trim(), StringComparison.OrdinalIgnoreCase));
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

    public async Task<VinaMediaItem> SaveUploadAsync(
        string routePrefix,
        string fileName,
        string? title,
        string contentType,
        string mediaType,
        byte[] bytes,
        string uploadedBy,
        string? orgId = null,
        CancellationToken ct = default)
    {
        await EnsureReadyAsync(ct);

        // Đủ 128 bit ngẫu nhiên để không đoán được đường dẫn tệp.
        var id = $"vm-{Guid.NewGuid():N}";
        var cleanFileName = SanitizeFileName(fileName);

        string? remoteUrl = null;
        var r2 = IsR2ExplicitlyConfigured();
        if (r2)
        {
            var (ok, r2Url, _) = await CloudflareR2EdgeUploader.TryUploadAsync(bytes, cleanFileName, contentType, "vina-media", id, ct);
            if (ok && !string.IsNullOrWhiteSpace(r2Url)) remoteUrl = r2Url;
        }

        if (remoteUrl is null && bytes.LongLength > MaxDatabaseBytes)
        {
            var size = (bytes.LongLength / 1024d / 1024d).ToString("0.0", System.Globalization.CultureInfo.GetCultureInfo("vi-VN"));
            throw new VinaMediaStorageException(r2
                ? $"Kho tệp lớn đang không phản hồi nên chỉ lưu được tệp tới 2 MB, tệp này {size} MB. Thử lại sau hoặc giảm dung lượng tệp."
                : $"Máy chủ chưa bật kho tệp lớn nên chỉ lưu được tệp tới 2 MB, tệp này {size} MB. Hãy giảm dung lượng tệp.");
        }

        var item = new VinaMediaItem(
            Id: id,
            Title: string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(cleanFileName) : title.Trim(),
            FileName: cleanFileName,
            ContentType: contentType,
            MediaType: mediaType,
            SizeBytes: bytes.LongLength,
            Url: string.Empty,
            ThumbnailUrl: null,
            UploadedBy: string.IsNullOrWhiteSpace(uploadedBy) ? "system" : uploadedBy.Trim(),
            CreatedAtUtc: DateTimeOffset.UtcNow,
            Source: remoteUrl is null ? "db" : "r2",
            StorageFileName: $"{id}{Path.GetExtension(cleanFileName).ToLowerInvariant()}",
            RemoteUrl: remoteUrl);

        await _pool.ExecuteAsync(conn => InsertAsync(conn, item, orgId ?? string.Empty, remoteUrl is null ? bytes : null, ct), ct);
        await TryCacheAsync(item, bytes, ct);
        return NormalizePublicUrls(item, routePrefix);
    }

    /// <summary>Trả tệp trên đĩa đệm, hoặc nội dung nếu không ghi được đệm. Cả hai null: tệp có trong sổ nhưng chưa lấy được nội dung.</summary>
    public async Task<(VinaMediaItem? Item, string OrgId, string? LocalFilePath, byte[]? Bytes)> GetFileForStreamingAsync(
        string id,
        CancellationToken ct = default)
    {
        await EnsureReadyAsync(ct);
        var (item, org) = await FindAsync(id, ct);
        if (item is null) return (null, string.Empty, null, null);

        var path = CachePath(item);
        if (File.Exists(path)) return (item, org, path, null);

        var bytes = await _pool.ExecuteAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """SELECT "Content" FROM "VinaCoreMediaItems" WHERE "AppCode" = @app AND "Id" = @id""";
            VinaDbUtil.AddParameter(cmd, "@app", _systemCode);
            VinaDbUtil.AddParameter(cmd, "@id", item.Id);
            return await cmd.ExecuteScalarAsync(ct) as byte[];
        }, ct);
        if (bytes is not { Length: > 0 }) bytes = await CloudflareR2EdgeUploader.TryDownloadAsync(item.RemoteUrl, ct);
        if (bytes is not { Length: > 0 }) return (item, org, null, null);
        return (item, org, await TryCacheAsync(item, bytes, ct), bytes);
    }

    public async Task<(bool Found, bool Authorized, string? Error)> DeleteAsync(
        string id,
        string actorIdentity,
        bool isAdmin,
        string? orgId = null,
        CancellationToken ct = default)
    {
        await EnsureReadyAsync(ct);
        var (item, org) = await FindAsync(id, ct);
        if (item is null || (org.Length > 0 && !org.Equals(orgId, StringComparison.OrdinalIgnoreCase)))
        {
            return (false, true, "Không tìm thấy tệp media.");
        }

        if (!isAdmin && !item.UploadedBy.Equals(actorIdentity?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return (true, false, "Chỉ Quản trị viên (Admin) hoặc người tải tệp lên mới được quyền xóa tệp media này.");
        }

        await _pool.ExecuteAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """DELETE FROM "VinaCoreMediaItems" WHERE "AppCode" = @app AND "Id" = @id""";
            VinaDbUtil.AddParameter(cmd, "@app", _systemCode);
            VinaDbUtil.AddParameter(cmd, "@id", item.Id);
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);

        try { File.Delete(CachePath(item)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        await CloudflareR2EdgeUploader.TryDeleteAsync(item.RemoteUrl, ct);
        return (true, true, null);
    }

    /// <summary>Ảnh, video, PDF đã gắn cho các bản ghi có khóa bắt đầu bằng <paramref name="prefix"/>.</summary>
    public async Task<IReadOnlyDictionary<string, VinaMediaBundle>> ListBundlesAsync(string orgId, string prefix, CancellationToken ct = default)
    {
        await EnsureReadyAsync(ct);
        return await _pool.ExecuteAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT "RecordKey", "BundleJson" FROM "VinaCoreMediaBundles"
                WHERE "AppCode" = @app AND "OrgId" = @org AND substr("RecordKey", 1, @len) = @prefix
                """;
            VinaDbUtil.AddParameter(cmd, "@app", _systemCode);
            VinaDbUtil.AddParameter(cmd, "@org", orgId);
            VinaDbUtil.AddParameter(cmd, "@len", prefix.Length);
            VinaDbUtil.AddParameter(cmd, "@prefix", prefix);
            var map = new Dictionary<string, VinaMediaBundle>(StringComparer.Ordinal);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                map[r.GetString(0)] = JsonSerializer.Deserialize<VinaMediaBundle>(r.GetString(1), JsonOpts)!;
            }
            return map;
        }, ct);
    }

    public async Task SaveBundleAsync(string orgId, string key, VinaMediaBundle bundle, string actor, CancellationToken ct = default)
    {
        await EnsureReadyAsync(ct);
        await _pool.ExecuteAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO "VinaCoreMediaBundles" ("AppCode", "OrgId", "RecordKey", "BundleJson", "UpdatedBy", "UpdatedAtUtc")
                VALUES (@app, @org, @key, @json, @by, @at)
                ON CONFLICT ("AppCode", "OrgId", "RecordKey") DO UPDATE
                SET "BundleJson" = excluded."BundleJson", "UpdatedBy" = excluded."UpdatedBy", "UpdatedAtUtc" = excluded."UpdatedAtUtc"
                """;
            VinaDbUtil.AddParameter(cmd, "@app", _systemCode);
            VinaDbUtil.AddParameter(cmd, "@org", orgId);
            VinaDbUtil.AddParameter(cmd, "@key", key);
            VinaDbUtil.AddParameter(cmd, "@json", JsonSerializer.Serialize(bundle, JsonOpts));
            VinaDbUtil.AddParameter(cmd, "@by", actor);
            VinaDbUtil.AddParameter(cmd, "@at", DateTimeOffset.UtcNow.ToString("O"));
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);
    }

    private async Task EnsureReadyAsync(CancellationToken ct)
    {
        if (_ready) return;
        await _readyGate.WaitAsync(ct);
        try
        {
            if (_ready) return;
            await _pool.ExecuteAsync(async conn =>
            {
                var blob = _pool.IsPostgreSql ? "BYTEA" : "BLOB";
                await VinaSafeMigrator.ExecuteDdlAsync(conn, $"""
                    CREATE TABLE IF NOT EXISTS "VinaCoreMediaItems" (
                        "AppCode" VARCHAR(64) NOT NULL,
                        "Id" VARCHAR(64) NOT NULL,
                        "OrgId" VARCHAR(128) NOT NULL DEFAULT '',
                        "Title" TEXT NOT NULL,
                        "FileName" TEXT NOT NULL,
                        "ContentType" VARCHAR(128) NOT NULL,
                        "MediaType" VARCHAR(16) NOT NULL,
                        "SizeBytes" BIGINT NOT NULL,
                        "UploadedBy" TEXT NOT NULL,
                        "CreatedAtUtc" VARCHAR(64) NOT NULL,
                        "Source" VARCHAR(16) NOT NULL,
                        "StorageFileName" TEXT NULL,
                        "RemoteUrl" TEXT NULL,
                        "Content" {blob} NULL,
                        PRIMARY KEY ("AppCode", "Id")
                    );
                    CREATE TABLE IF NOT EXISTS "VinaCoreMediaBundles" (
                        "AppCode" VARCHAR(64) NOT NULL,
                        "OrgId" VARCHAR(128) NOT NULL,
                        "RecordKey" VARCHAR(200) NOT NULL,
                        "BundleJson" TEXT NOT NULL,
                        "UpdatedBy" TEXT NOT NULL,
                        "UpdatedAtUtc" VARCHAR(64) NOT NULL,
                        PRIMARY KEY ("AppCode", "OrgId", "RecordKey")
                    );
                    """, ct);

                if (await ExistsAsync(conn, MarkerId, ct)) return;
                var old = await ReadLegacyFilesAsync(ct);
                foreach (var (item, bytes) in old) await InsertAsync(conn, item, string.Empty, bytes, ct);
                if (old.Count == 0)
                {
                    foreach (var (item, bytes) in StarterAssets()) await InsertAsync(conn, item, string.Empty, bytes, ct);
                }
                // Đánh dấu sau cùng: lần sau không nạp lại tệp người dùng đã xóa.
                await InsertAsync(conn, new VinaMediaItem(MarkerId, "", "", "", "marker", 0, "", null, "system", DateTimeOffset.UtcNow, "marker"), string.Empty, null, ct);
            }, ct);
            _ready = true;
        }
        finally
        {
            _readyGate.Release();
        }
    }

    /// <summary>Chuyển sổ manifest.json của bản cũ vào cơ sở dữ liệu. Sổ hỏng thì dựng lại từ các tệp còn trong thư mục.</summary>
    private async Task<List<(VinaMediaItem Item, byte[]? Bytes)>> ReadLegacyFilesAsync(CancellationToken ct)
    {
        var result = new List<(VinaMediaItem, byte[]?)>();
        var manifestPath = Path.Combine(_rootDir, "manifest.json");
        var dir = Path.Combine(_rootDir, "files");
        if (!File.Exists(manifestPath)) return result;

        List<VinaMediaItem> items;
        try
        {
            items = JsonSerializer.Deserialize<VinaMediaManifest>(await File.ReadAllTextAsync(manifestPath, ct), JsonOpts)?.Items ?? [];
        }
        catch (JsonException)
        {
            items = [];
            foreach (var f in Directory.Exists(dir) ? new DirectoryInfo(dir).GetFiles() : [])
            {
                if (!AllowedExtensions.TryGetValue(f.Extension, out var spec)) continue;
                var id = Path.GetFileNameWithoutExtension(f.Name);
                items.Add(new VinaMediaItem(id, id, f.Name, spec.ContentType, spec.MediaType, f.Length, "", null, "system",
                    f.CreationTimeUtc, id.StartsWith("seed-", StringComparison.Ordinal) ? "seed" : "db", f.Name));
            }
        }

        foreach (var item in items)
        {
            var path = Path.Combine(dir, Path.GetFileName(item.StorageFileName ?? $"{item.Id}{Path.GetExtension(item.FileName)}"));
            var info = new FileInfo(path);
            // Tệp cũ lớn hơn 2 MB mà không có bản R2 vẫn đọc được từ thư mục, chỉ không có bản trong cơ sở dữ liệu.
            var bytes = item.RemoteUrl is null && info.Exists && info.Length <= MaxDatabaseBytes ? await File.ReadAllBytesAsync(path, ct) : null;
            result.Add((item, bytes));
        }
        return result;
    }

    private async Task<bool> ExistsAsync(DbConnection conn, string id, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """SELECT COUNT(1) FROM "VinaCoreMediaItems" WHERE "AppCode" = @app AND "Id" = @id""";
        VinaDbUtil.AddParameter(cmd, "@app", _systemCode);
        VinaDbUtil.AddParameter(cmd, "@id", id);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)) > 0;
    }

    private async Task InsertAsync(DbConnection conn, VinaMediaItem i, string orgId, byte[]? content, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            INSERT INTO "VinaCoreMediaItems" ({Columns}, "AppCode", "Content")
            VALUES (@id, @title, @file, @ctype, @mtype, @size, @by, @at, @source, @storage, @remote, @org, @app, @content)
            ON CONFLICT ("AppCode", "Id") DO NOTHING
            """;
        VinaDbUtil.AddParameter(cmd, "@id", i.Id);
        VinaDbUtil.AddParameter(cmd, "@title", i.Title);
        VinaDbUtil.AddParameter(cmd, "@file", i.FileName);
        VinaDbUtil.AddParameter(cmd, "@ctype", i.ContentType);
        VinaDbUtil.AddParameter(cmd, "@mtype", i.MediaType);
        VinaDbUtil.AddParameter(cmd, "@size", i.SizeBytes);
        VinaDbUtil.AddParameter(cmd, "@by", i.UploadedBy);
        VinaDbUtil.AddParameter(cmd, "@at", i.CreatedAtUtc.ToString("O"));
        VinaDbUtil.AddParameter(cmd, "@source", i.Source);
        VinaDbUtil.AddParameter(cmd, "@storage", i.StorageFileName);
        VinaDbUtil.AddParameter(cmd, "@remote", i.RemoteUrl);
        VinaDbUtil.AddParameter(cmd, "@org", orgId);
        VinaDbUtil.AddParameter(cmd, "@app", _systemCode);
        VinaDbUtil.AddParameter(cmd, "@content", content).DbType = System.Data.DbType.Binary;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private Task<(VinaMediaItem? Item, string OrgId)> FindAsync(string id, CancellationToken ct) =>
        _pool.ExecuteAsync<(VinaMediaItem?, string)>(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""SELECT {Columns} FROM "VinaCoreMediaItems" WHERE "AppCode" = @app AND "Id" = @id AND "Source" <> 'marker'""";
            VinaDbUtil.AddParameter(cmd, "@app", _systemCode);
            VinaDbUtil.AddParameter(cmd, "@id", id.Trim());
            await using var r = await cmd.ExecuteReaderAsync(ct);
            return await r.ReadAsync(ct) ? Read(r) : (null, string.Empty);
        }, ct);

    private static (VinaMediaItem Item, string OrgId) Read(DbDataReader r) => (new VinaMediaItem(
        Id: r.GetString(0),
        Title: r.GetString(1),
        FileName: r.GetString(2),
        ContentType: r.GetString(3),
        MediaType: r.GetString(4),
        SizeBytes: r.GetInt64(5),
        Url: string.Empty,
        ThumbnailUrl: null,
        UploadedBy: r.GetString(6),
        CreatedAtUtc: DateTimeOffset.Parse(r.GetString(7), System.Globalization.CultureInfo.InvariantCulture),
        Source: r.GetString(8),
        StorageFileName: r.IsDBNull(9) ? null : r.GetString(9),
        RemoteUrl: r.IsDBNull(10) ? null : r.GetString(10)), r.GetString(11));

    private string CachePath(VinaMediaItem item) =>
        Path.Combine(_rootDir, "files", Path.GetFileName(item.StorageFileName ?? $"{item.Id}{Path.GetExtension(item.FileName)}"));

    /// <summary>Ổ đĩa chỉ là bộ đệm nên ghi lỗi không làm hỏng thao tác; trả null để đọc thẳng nội dung.</summary>
    private async Task<string?> TryCacheAsync(VinaMediaItem item, byte[] bytes, CancellationToken ct)
    {
        try
        {
            var path = CachePath(item);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
            await File.WriteAllBytesAsync(tmp, bytes, ct);
            File.Move(tmp, path, overwrite: true);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private IEnumerable<(VinaMediaItem Item, byte[] Bytes)> StarterAssets()
    {
        var now = DateTimeOffset.UtcNow;
        VinaMediaItem Seed(string id, string title, string fileName, string contentType, string mediaType, byte[] bytes, int minutes) =>
            new(id, title, fileName, contentType, mediaType, bytes.LongLength, "", null, "system@vinacore.vn", now.AddMinutes(minutes), "seed", $"{id}{Path.GetExtension(fileName)}");

        var png = VinaStarterMediaGenerator.GenerateVinaCoreBrandPng(320, 180);
        yield return (Seed("seed-png-brand", $"Thẻ Nhận diện Hệ thống {_systemCode} (PNG)", "vinacore-brand-card.png", "image/png", "image", png, -3), png);

        var pdf = VinaPdfWriter.Generate(new VinaPdfDocumentRequest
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
        yield return (Seed("seed-pdf-guide", "Tài liệu Hướng dẫn & Hồ sơ Hệ thống VinaCore (PDF)", "vinacore-huong-dan-he-thong.pdf", "application/pdf", "pdf", pdf, -2), pdf);

        var mp4 = VinaStarterMediaGenerator.GeneratePlayableH264Mp4(width: 128, height: 80, frameCount: 4, fps: 2);
        yield return (Seed("seed-mp4-demo", $"Video Giới thiệu Nền tảng {_systemCode} (MP4)", "vinacore-platform-demo.mp4", "video/mp4", "video", mp4, -1), mp4);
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

    private static bool IsR2ExplicitlyConfigured() =>
        !string.IsNullOrEmpty(CloudflareR2EdgeUploader.ResolveEdgeBaseUrl()) &&
        new[] { "CLOUDFLARE_MEDIA_UPLOAD_KEY", "MEDIA_UPLOAD_KEY", "CLOUDFLARE_MEDIA_EDGE_URL", "VINACORE_MEDIA_EDGE_URL" }
            .Any(k => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(k)));

    private static string SanitizeFileName(string raw)
    {
        var name = Path.GetFileName(raw?.Trim() ?? "media.bin").Normalize(NormalizationForm.FormC);
        var clean = new string(name.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or ' ' ? c : '_').ToArray());
        if (string.IsNullOrWhiteSpace(clean)) return "media.bin";
        var ext = Path.GetExtension(clean);
        return clean.Length <= 120 ? clean : clean[..(120 - ext.Length)] + ext;
    }

    public ValueTask DisposeAsync()
    {
        _readyGate.Dispose();
        return _pool.DisposeAsync();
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
        var options = endpoints.ServiceProvider.GetService<VinaCoreOptions>();
        var fallbackStore = new Lazy<VinaMediaVaultStore>(() =>
            new VinaMediaVaultStore(options?.MediaStorageDir, options?.SystemCode, options?.ConnectionString));

        VinaMediaVaultStore ResolveStore(HttpContext http) =>
            http.RequestServices.GetService<VinaMediaVaultStore>() ?? fallbackStore.Value;

        // null = chưa đăng nhập.
        string? ResolveOrg(HttpContext http) =>
            http.User?.Identity?.IsAuthenticated != true
                ? null
                : (options?.ResolveMediaOrg?.Invoke(http)
                    ?? http.User.FindFirstValue("tenant")
                    ?? http.User.FindFirstValue("tenant_id")
                    ?? VinaMediaVaultStore.DefaultOrg).Trim();

        var group = endpoints.MapGroup(cleanPrefix).WithTags("VinaCore Media Vault");

        group.MapGet("/", async (HttpContext http, string? type, string? q, CancellationToken ct) =>
        {
            if (ResolveOrg(http) is not { } org)
            {
                return Error(StatusCodes.Status401Unauthorized, "UNAUTHORIZED", "Vui lòng đăng nhập để xem kho tệp.");
            }

            var store = ResolveStore(http);
            var viewer = ResolveActorIdentity(http.User);
            var isAdmin = IsAdminUser(http.User);
            var allItems = await store.ListAsync(cleanPrefix, null, null, org, ct, viewer, isAdmin);
            var filtered = (string.IsNullOrWhiteSpace(type) && string.IsNullOrWhiteSpace(q))
                ? allItems
                : await store.ListAsync(cleanPrefix, type, q, org, ct, viewer, isAdmin);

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

        group.MapPost("/upload", async (HttpContext http, CancellationToken ct) =>
        {
            if (ResolveOrg(http) is not { } org)
            {
                return Error(StatusCodes.Status401Unauthorized, "UNAUTHORIZED", "Vui lòng đăng nhập tài khoản hợp lệ để tải tệp lên Media Vault.");
            }

            if (!http.Request.HasFormContentType)
            {
                return Error(StatusCodes.Status400BadRequest, "INVALID_CONTENT_TYPE", "Yêu cầu phải sử dụng định dạng multipart/form-data với trường 'file'.");
            }

            IFormCollection form;
            try
            {
                form = await http.Request.ReadFormAsync(ct);
            }
            catch (Exception ex) when (ex is InvalidDataException or BadHttpRequestException)
            {
                return ex is BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge }
                    ? Error(StatusCodes.Status400BadRequest, "FILE_TOO_LARGE", "Kích thước tệp vượt quá giới hạn tối đa 25 MB.")
                    : Error(StatusCodes.Status400BadRequest, "INVALID_FORM", "Không đọc được tệp tải lên. Hãy thử lại.");
            }

            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
            if (file is null || file.Length <= 0)
            {
                return Error(StatusCodes.Status400BadRequest, "MISSING_FILE", "Thiếu tệp tải lên trong trường 'file'.");
            }

            if (file.Length > VinaMediaVaultStore.MaxUploadBytes)
            {
                return Error(StatusCodes.Status400BadRequest, "FILE_TOO_LARGE", "Kích thước tệp vượt quá giới hạn tối đa 25 MB.");
            }

            byte[] bytes;
            using (var ms = new MemoryStream((int)file.Length))
            {
                await file.CopyToAsync(ms, ct);
                bytes = ms.ToArray();
            }

            var (valid, safeContentType, mediaType, validationError) =
                VinaMediaVaultStore.ValidateUpload(file.FileName, file.ContentType, bytes);
            if (!valid)
            {
                return Error(StatusCodes.Status400BadRequest, "INVALID_MEDIA_FILE", validationError!);
            }

            var title = form.TryGetValue("title", out var tVal) ? tVal.ToString() : null;
            try
            {
                var saved = await ResolveStore(http).SaveUploadAsync(
                    cleanPrefix, file.FileName, title, safeContentType!, mediaType!, bytes, ResolveActorIdentity(http.User), org, ct);
                return Results.Created(saved.Url, saved);
            }
            catch (VinaMediaStorageException ex)
            {
                return Error(StatusCodes.Status413PayloadTooLarge, "MEDIA_STORAGE_LIMIT", ex.Message);
            }
        }).DisableAntiforgery().WithSummary("Tải lên tệp Media (PNG, JPG, WEBP, GIF, SVG, PDF, MP4, WEBM)");

        // Range cho phép tua video; tên tệp tiếng Việt đi theo filename* (RFC 6266).
        group.MapGet("/file/{id}", async (HttpContext http, string id, CancellationToken ct) =>
        {
            var viewer = ResolveOrg(http);
            var (item, org, path, bytes) = await ResolveStore(http).GetFileForStreamingAsync(id, ct);
            // Ảnh vẫn mở được không cần đăng nhập vì trang công khai (tra cứu tem, gian hàng) dùng; mã tệp ngẫu nhiên nên không dò được.
            var needLogin = item is not null && item.Source != "seed" &&
                (options?.RequireLoginForMediaFiles == true || VinaMediaVaultStore.IsPrivateDocument(item));
            if (item is not null && needLogin)
            {
                if (viewer is null) return Error(StatusCodes.Status401Unauthorized, "UNAUTHORIZED", "Vui lòng đăng nhập để xem tệp.");
                if (org.Length > 0 && !org.Equals(viewer, StringComparison.OrdinalIgnoreCase)) item = null;
            }
            if (item is null)
            {
                return Error(StatusCodes.Status404NotFound, "MEDIA_NOT_FOUND", "Không tìm thấy tệp.");
            }
            if (path is null && bytes is null)
            {
                return item.RemoteUrl is null
                    ? Error(StatusCodes.Status410Gone, "MEDIA_LOST", "Tệp này đã mất nội dung. Hãy tải lại tệp.")
                    : Error(StatusCodes.Status503ServiceUnavailable, "MEDIA_STORAGE_DOWN", "Kho tệp đang không phản hồi. Hãy thử lại sau.");
            }

            var disposition = new ContentDispositionHeaderValue("inline");
            disposition.SetHttpFileName(item.FileName);
            http.Response.Headers.ContentDisposition = disposition.ToString();
            http.Response.Headers["X-Content-Type-Options"] = "nosniff";
            http.Response.Headers.CacheControl = needLogin ? "private, max-age=3600" : "public, max-age=3600";
            if (item.MediaType == "image")
            {
                // SVG mở thẳng trên tên miền của app không chạy được mã, kể cả tệp tải lên trước khi có bộ lọc.
                http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; img-src data:; style-src 'unsafe-inline'; sandbox";
            }

            return path is not null
                ? Results.File(path, item.ContentType, enableRangeProcessing: true)
                : Results.File(bytes!, item.ContentType, enableRangeProcessing: true);
        }).AllowAnonymous().WithSummary("Tải / phát trực tuyến tệp Media (hỗ trợ Range & inline preview)");

        group.MapDelete("/{id}", async (HttpContext http, string id, CancellationToken ct) =>
        {
            if (ResolveOrg(http) is not { } org)
            {
                return Error(StatusCodes.Status401Unauthorized, "UNAUTHORIZED", "Vui lòng đăng nhập để xóa tệp media.");
            }

            var (found, authorized, error) = await ResolveStore(http).DeleteAsync(id, ResolveActorIdentity(http.User), IsAdminUser(http.User), org, ct);
            if (!found) return Error(StatusCodes.Status404NotFound, "MEDIA_NOT_FOUND", error!);
            if (!authorized) return Error(StatusCodes.Status403Forbidden, "FORBIDDEN", error!);
            return Results.Ok(new { deleted = true, id });
        }).WithSummary("Xóa tệp khỏi Media Vault (Admin hoặc chủ sở hữu)");

        // Ảnh gắn với bản ghi: khóa dạng "loại:mã", ví dụ "ser-mst-part:PT-001".
        group.MapGet("/bundles", async (HttpContext http, string? prefix, CancellationToken ct) =>
            ResolveOrg(http) is { } org
                ? Results.Ok(new { items = (await ResolveStore(http).ListBundlesAsync(org, prefix ?? string.Empty, ct))
                    .Where(x => options?.CanAccessMediaBundle?.Invoke(http, x.Key, false) != false).ToDictionary(x => x.Key, x => x.Value) })
                : Error(StatusCodes.Status401Unauthorized, "UNAUTHORIZED", "Vui lòng đăng nhập để xem tệp đính kèm."))
            .WithSummary("Ảnh, video, PDF gắn với bản ghi");

        group.MapPut("/bundles", async (HttpContext http, string? key, VinaMediaBundle bundle, CancellationToken ct) =>
        {
            if (ResolveOrg(http) is not { } org)
            {
                return Error(StatusCodes.Status401Unauthorized, "UNAUTHORIZED", "Vui lòng đăng nhập để gắn tệp.");
            }
            if (string.IsNullOrWhiteSpace(key) || key.Length > 200)
            {
                return Error(StatusCodes.Status400BadRequest, "INVALID_KEY", "Thiếu mã bản ghi để gắn tệp.");
            }
            if (options?.CanAccessMediaBundle?.Invoke(http, key.Trim(), true) == false)
            {
                return Error(StatusCodes.Status403Forbidden, "FORBIDDEN", "Bạn không có quyền đổi ảnh của bản ghi này.");
            }
            foreach (var raw in new[] { bundle.Images, bundle.Videos, bundle.Pdfs })
            {
                if (raw is { Length: > 16_384 } || (raw ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Any(u => !u.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !(u.StartsWith('/') && !u.StartsWith("//", StringComparison.Ordinal))))
                {
                    return Error(StatusCodes.Status400BadRequest, "INVALID_URL", "Mỗi dòng phải là một đường dẫn https:// hoặc tệp đã tải lên kho.");
                }
            }
            await ResolveStore(http).SaveBundleAsync(org, key.Trim(), bundle, ResolveActorIdentity(http.User), ct);
            return Results.Ok(new { key = key.Trim(), bundle });
        }).WithSummary("Gắn ảnh, video, PDF vào bản ghi");

        return endpoints;
    }

    private static IResult Error(int status, string code, string message) =>
        Results.Json(new { error = code, message }, statusCode: status);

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
