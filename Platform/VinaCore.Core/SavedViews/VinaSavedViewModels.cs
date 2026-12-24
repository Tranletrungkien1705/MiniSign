using System.Data.Common;
using System.Text.Json;
using VinaCore.Core.Data;

namespace VinaCore.Core.SavedViews;

public sealed record VinaSavedViewRecord(
    string Id,
    string OwnerKey,
    string AppCode,
    string ScreenKey,
    string Name,
    string FiltersJson,
    bool IsPinned,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

public sealed record CreateSavedViewRequest(
    string? AppCode,
    string? ScreenKey,
    string? Name,
    string? FiltersJson,
    bool IsPinned = false);

public sealed record TogglePinSavedViewRequest(bool IsPinned);

/// <summary>
/// Self-initializing ADO.NET store for User-Saved Views &amp; Filter Presets across all 40 VinaCore apps.
/// Works identically against SQLite and PostgreSQL without EF Core dependencies.
/// </summary>
public sealed class VinaSavedViewStore : IAsyncDisposable
{
    public const int MaxFiltersJsonLength = 16_384;
    public const int MaxNameLength = 80;

    private readonly VinaDbConnectionPool _pool;
    private readonly SemaphoreSlim _schemaGate = new(1, 1);
    private readonly string _defaultAppCode;
    private bool _schemaReady;

    public VinaSavedViewStore(string connectionString, string defaultAppCode = "VinaCore")
    {
        _pool = new VinaDbConnectionPool(connectionString);
        _defaultAppCode = string.IsNullOrWhiteSpace(defaultAppCode) ? "VinaCore" : defaultAppCode.Trim();
    }

    public async Task EnsureSchemaAsync(CancellationToken ct = default)
    {
        if (_schemaReady) return;
        await _schemaGate.WaitAsync(ct);
        try
        {
            if (_schemaReady) return;
            await _pool.ExecuteAsync(async conn =>
            {
                var ddl = _pool.IsPostgreSql
                    ? """
                      CREATE TABLE IF NOT EXISTS "VinaCoreSavedViews" (
                          "Id" VARCHAR(64) PRIMARY KEY,
                          "OwnerKey" VARCHAR(128) NOT NULL,
                          "AppCode" VARCHAR(64) NOT NULL,
                          "ScreenKey" VARCHAR(128) NOT NULL,
                          "Name" VARCHAR(128) NOT NULL,
                          "FiltersJson" TEXT NOT NULL,
                          "IsPinned" BOOLEAN NOT NULL DEFAULT FALSE,
                          "CreatedAtUtc" VARCHAR(64) NOT NULL,
                          "UpdatedAtUtc" VARCHAR(64) NOT NULL
                      );
                      CREATE INDEX IF NOT EXISTS "IX_VinaCoreSavedViews_Lookup"
                          ON "VinaCoreSavedViews" ("OwnerKey", "AppCode", "ScreenKey");
                      """
                    : """
                      CREATE TABLE IF NOT EXISTS "VinaCoreSavedViews" (
                          "Id" TEXT PRIMARY KEY,
                          "OwnerKey" TEXT NOT NULL,
                          "AppCode" TEXT NOT NULL,
                          "ScreenKey" TEXT NOT NULL,
                          "Name" TEXT NOT NULL,
                          "FiltersJson" TEXT NOT NULL,
                          "IsPinned" INTEGER NOT NULL DEFAULT 0,
                          "CreatedAtUtc" TEXT NOT NULL,
                          "UpdatedAtUtc" TEXT NOT NULL
                      );
                      CREATE INDEX IF NOT EXISTS "IX_VinaCoreSavedViews_Lookup"
                          ON "VinaCoreSavedViews" ("OwnerKey", "AppCode", "ScreenKey");
                      """;
                await VinaSafeMigrator.ExecuteDdlAsync(conn, ddl, ct);
            }, ct);
            _schemaReady = true;
        }
        finally
        {
            _schemaGate.Release();
        }
    }

    public async Task<IReadOnlyList<VinaSavedViewRecord>> ListAsync(
        string ownerKey,
        string? appCode,
        string? screenKey,
        CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct);
        var normOwner = NormalizeKey(ownerKey, "anonymous");
        var normApp = NormalizeKey(appCode, _defaultAppCode);
        var normScreen = NormalizeKey(screenKey, "default");

        return await _pool.ExecuteAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT "Id", "OwnerKey", "AppCode", "ScreenKey", "Name", "FiltersJson", "IsPinned", "CreatedAtUtc", "UpdatedAtUtc"
                FROM "VinaCoreSavedViews"
                WHERE "OwnerKey" = @owner AND "AppCode" = @app AND "ScreenKey" = @screen
                ORDER BY "IsPinned" DESC, "UpdatedAtUtc" DESC
                """;
            AddParam(cmd, "@owner", normOwner);
            AddParam(cmd, "@app", normApp);
            AddParam(cmd, "@screen", normScreen);

            var list = new List<VinaSavedViewRecord>();
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                list.Add(ReadRecord(reader));
            }
            return (IReadOnlyList<VinaSavedViewRecord>)list;
        }, ct);
    }

    public async Task<VinaSavedViewRecord> SaveAsync(
        string ownerKey,
        CreateSavedViewRequest request,
        CancellationToken ct = default)
    {
        var cleanName = (request.Name ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanName))
        {
            throw new ArgumentException("Tên bộ lọc không được để trống.", nameof(request));
        }
        if (cleanName.Length > MaxNameLength)
        {
            cleanName = cleanName[..MaxNameLength];
        }

        var filtersJson = string.IsNullOrWhiteSpace(request.FiltersJson) ? "{}" : request.FiltersJson.Trim();
        if (filtersJson.Length > MaxFiltersJsonLength)
        {
            throw new ArgumentException("Dữ liệu bộ lọc vượt quá giới hạn 16KB.", nameof(request));
        }
        ValidateJson(filtersJson);

        await EnsureSchemaAsync(ct);

        var normOwner = NormalizeKey(ownerKey, "anonymous");
        var normApp = NormalizeKey(request.AppCode, _defaultAppCode);
        var normScreen = NormalizeKey(request.ScreenKey, "default");
        var now = DateTimeOffset.UtcNow;
        var record = new VinaSavedViewRecord(
            Id: Guid.NewGuid().ToString("N"),
            OwnerKey: normOwner,
            AppCode: normApp,
            ScreenKey: normScreen,
            Name: cleanName,
            FiltersJson: filtersJson,
            IsPinned: request.IsPinned,
            CreatedAtUtc: now,
            UpdatedAtUtc: now);

        return await _pool.ExecuteAsync(async conn =>
        {
            // Lưu trùng tên trên cùng màn là cập nhật bộ lọc cũ, không tạo bản thứ hai.
            await using (var update = conn.CreateCommand())
            {
                update.CommandText = """
                    UPDATE "VinaCoreSavedViews" SET "FiltersJson" = @filters, "UpdatedAtUtc" = @updated
                    WHERE "OwnerKey" = @owner AND "AppCode" = @app AND "ScreenKey" = @screen AND "Name" = @name
                    """;
                AddParam(update, "@filters", record.FiltersJson);
                AddParam(update, "@updated", record.UpdatedAtUtc.ToString("O"));
                AddParam(update, "@owner", record.OwnerKey);
                AddParam(update, "@app", record.AppCode);
                AddParam(update, "@screen", record.ScreenKey);
                AddParam(update, "@name", record.Name);
                if (await update.ExecuteNonQueryAsync(ct) > 0)
                {
                    await using var read = conn.CreateCommand();
                    read.CommandText = """
                        SELECT "Id", "OwnerKey", "AppCode", "ScreenKey", "Name", "FiltersJson", "IsPinned", "CreatedAtUtc", "UpdatedAtUtc"
                        FROM "VinaCoreSavedViews"
                        WHERE "OwnerKey" = @owner AND "AppCode" = @app AND "ScreenKey" = @screen AND "Name" = @name
                        """;
                    AddParam(read, "@owner", record.OwnerKey);
                    AddParam(read, "@app", record.AppCode);
                    AddParam(read, "@screen", record.ScreenKey);
                    AddParam(read, "@name", record.Name);
                    await using var reader = await read.ExecuteReaderAsync(ct);
                    if (await reader.ReadAsync(ct)) return ReadRecord(reader);
                }
            }

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO "VinaCoreSavedViews"
                    ("Id", "OwnerKey", "AppCode", "ScreenKey", "Name", "FiltersJson", "IsPinned", "CreatedAtUtc", "UpdatedAtUtc")
                VALUES
                    (@id, @owner, @app, @screen, @name, @filters, @pinned, @created, @updated)
                """;
            AddParam(cmd, "@id", record.Id);
            AddParam(cmd, "@owner", record.OwnerKey);
            AddParam(cmd, "@app", record.AppCode);
            AddParam(cmd, "@screen", record.ScreenKey);
            AddParam(cmd, "@name", record.Name);
            AddParam(cmd, "@filters", record.FiltersJson);
            AddParam(cmd, "@pinned", _pool.IsPostgreSql ? record.IsPinned : (record.IsPinned ? 1 : 0));
            AddParam(cmd, "@created", record.CreatedAtUtc.ToString("O"));
            AddParam(cmd, "@updated", record.UpdatedAtUtc.ToString("O"));
            await cmd.ExecuteNonQueryAsync(ct);
            return record;
        }, ct);
    }

    public async Task<bool> SetPinnedAsync(
        string ownerKey,
        string id,
        bool isPinned,
        bool isAdmin = false,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        await EnsureSchemaAsync(ct);

        var normOwner = NormalizeKey(ownerKey, "anonymous");
        var nowIso = DateTimeOffset.UtcNow.ToString("O");

        return await _pool.ExecuteAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = isAdmin
                ? """
                  UPDATE "VinaCoreSavedViews"
                  SET "IsPinned" = @pinned, "UpdatedAtUtc" = @updated
                  WHERE "Id" = @id
                  """
                : """
                  UPDATE "VinaCoreSavedViews"
                  SET "IsPinned" = @pinned, "UpdatedAtUtc" = @updated
                  WHERE "Id" = @id AND "OwnerKey" = @owner
                  """;
            AddParam(cmd, "@pinned", _pool.IsPostgreSql ? isPinned : (isPinned ? 1 : 0));
            AddParam(cmd, "@updated", nowIso);
            AddParam(cmd, "@id", id.Trim());
            if (!isAdmin) AddParam(cmd, "@owner", normOwner);
            var affected = await cmd.ExecuteNonQueryAsync(ct);
            return affected > 0;
        }, ct);
    }

    public async Task<bool> DeleteAsync(
        string ownerKey,
        string id,
        bool isAdmin = false,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        await EnsureSchemaAsync(ct);

        var normOwner = NormalizeKey(ownerKey, "anonymous");
        return await _pool.ExecuteAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = isAdmin
                ? """DELETE FROM "VinaCoreSavedViews" WHERE "Id" = @id"""
                : """DELETE FROM "VinaCoreSavedViews" WHERE "Id" = @id AND "OwnerKey" = @owner""";
            AddParam(cmd, "@id", id.Trim());
            if (!isAdmin) AddParam(cmd, "@owner", normOwner);
            var affected = await cmd.ExecuteNonQueryAsync(ct);
            return affected > 0;
        }, ct);
    }

    private static VinaSavedViewRecord ReadRecord(DbDataReader r)
    {
        var pinnedRaw = r.GetValue(6);
        var isPinned = pinnedRaw switch
        {
            bool b => b,
            int i => i != 0,
            long l => l != 0,
            _ => Convert.ToInt32(pinnedRaw) != 0
        };
        return new VinaSavedViewRecord(
            Id: r.GetString(0),
            OwnerKey: r.GetString(1),
            AppCode: r.GetString(2),
            ScreenKey: r.GetString(3),
            Name: r.GetString(4),
            FiltersJson: r.GetString(5),
            IsPinned: isPinned,
            CreatedAtUtc: DateTimeOffset.TryParse(r.GetString(7), out var c) ? c : DateTimeOffset.UtcNow,
            UpdatedAtUtc: DateTimeOffset.TryParse(r.GetString(8), out var u) ? u : DateTimeOffset.UtcNow);
    }

    private static void ValidateJson(string json)
    {
        try
        {
            using var _ = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new ArgumentException("FiltersJson không phải chuỗi JSON hợp lệ.", nameof(json), ex);
        }
    }

    private static string NormalizeKey(string? value, string fallback)
    {
        var raw = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        return raw.Length > 120 ? raw[..120] : raw;
    }

    private static void AddParam(DbCommand cmd, string name, object value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        cmd.Parameters.Add(p);
    }

    public ValueTask DisposeAsync()
    {
        _schemaGate.Dispose();
        return _pool.DisposeAsync();
    }
}
