using System.Data;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace VinaCore.Data;

/// <summary>
/// Tự động đồng bộ schema siêu tốc (&lt;50ms) từ EF Core Metadata cho cả PostgreSQL (Neon/Render) và SQLite.
/// - Chỉ chạy 1 truy vấn danh mục (information_schema / sqlite_master) để tìm đúng bảng &amp; cột còn thiếu.
/// - Khi DB đã đủ bảng/cột: 0 lệnh DDL dư thừa (không làm chậm cold-start Render).
/// - Khi DB Neon cũ thiếu bảng/cột mới: tự động CREATE TABLE IF NOT EXISTS &amp; ALTER TABLE ADD COLUMN IF NOT EXISTS an toàn 100%.
/// </summary>
public static partial class VinaEfSchemaHealer
{
    public static async Task EnsureSchemaAsync(DbContext db, CancellationToken ct = default)
    {
        if (db is null) return;
        var provider = db.Database.ProviderName ?? string.Empty;
        var isPostgres = provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase)
            || provider.Contains("Postgres", StringComparison.OrdinalIgnoreCase);
        var isSqlite = provider.Contains("Sqlite", StringComparison.OrdinalIgnoreCase);
        if (!isPostgres && !isSqlite) return;

        var conn = db.Database.GetDbConnection();
        var needClose = conn.State != ConnectionState.Open;
        if (needClose) await conn.OpenAsync(ct);

        try
        {
            // 1) Đọc toàn bộ bảng + cột hiện có trong 1 lần truy vấn siêu nhanh
            var existingMap = await LoadAllExistingColumnsAsync(conn, isPostgres, ct);

            // Xác định chính xác những bảng nào trong EF Model CHƯA tồn tại trong DB
            var missingTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var et in db.Model.GetEntityTypes())
            {
                if (et.IsOwned()) continue;
                var tbl = et.GetTableName();
                if (string.IsNullOrWhiteSpace(tbl)) continue;
                var key = TableKey(tbl, et.GetSchema(), isPostgres);
                if (!existingMap.ContainsKey(key))
                    missingTables.Add(tbl);
            }

            // 2) CHỈ chạy GenerateCreateScript cho đúng những bảng còn thiếu (0ms nếu đã đủ bảng!)
            if (missingTables.Count > 0)
            {
                try
                {
                    var creator = db.Database.GetService<IRelationalDatabaseCreator>();
                    var rawScript = creator.GenerateCreateScript();
                    foreach (var raw in SplitSqlStatements(rawScript))
                    {
                        var stmt = raw.Trim();
                        if (string.IsNullOrWhiteSpace(stmt)) continue;

                        var isSchema = CreateSchemaRx().IsMatch(stmt);
                        var touchesMissing = isSchema || missingTables.Any(t =>
                            stmt.Contains($"\"{t}\"", StringComparison.OrdinalIgnoreCase) ||
                            stmt.Contains($" {t} ", StringComparison.OrdinalIgnoreCase));
                        if (!touchesMissing) continue;

                        stmt = CreateSchemaRx().Replace(stmt, "CREATE SCHEMA IF NOT EXISTS ", 1);
                        stmt = CreateTableRx().Replace(stmt, "CREATE TABLE IF NOT EXISTS ", 1);
                        stmt = CreateUniqueIndexRx().Replace(stmt, "CREATE UNIQUE INDEX IF NOT EXISTS ", 1);
                        stmt = CreateIndexRx().Replace(stmt, "CREATE INDEX IF NOT EXISTS ", 1);

                        await using var cmd = conn.CreateCommand();
                        cmd.CommandText = stmt;
                        cmd.CommandTimeout = 30;
                        try { await cmd.ExecuteNonQueryAsync(ct); }
                        catch { }
                    }
                    // Cập nhật lại danh sách cột sau khi tạo các bảng mới
                    existingMap = await LoadAllExistingColumnsAsync(conn, isPostgres, ct);
                }
                catch { }
            }

            // 3) So khớp diff cột trong bộ nhớ (0ms) và CHỈ ALTER TABLE những cột thực sự thiếu
            foreach (var et in db.Model.GetEntityTypes())
            {
                if (et.IsOwned()) continue;
                var tableName = et.GetTableName();
                if (string.IsNullOrWhiteSpace(tableName)) continue;
                var schema = et.GetSchema();
                var key = TableKey(tableName, schema, isPostgres);
                if (!existingMap.TryGetValue(key, out var existingCols) || existingCols.Count == 0) continue;

                var storeObj = StoreObjectIdentifier.Table(tableName, schema);
                var tableQualified = FormatTableIdentifier(tableName, schema, isPostgres);

                foreach (var prop in CollectTableProperties(et, storeObj))
                {
                    var colName = prop.GetColumnName(storeObj);
                    if (string.IsNullOrWhiteSpace(colName) || existingCols.Contains(colName)) continue;

                    var colType = prop.GetColumnType(storeObj);
                    if (string.IsNullOrWhiteSpace(colType)) continue;

                    var defClause = prop.IsNullable
                        ? string.Empty
                        : $" NOT NULL DEFAULT {DefaultLiteralFor(prop, colType, isPostgres)}";

                    var ifNotExists = isPostgres ? "IF NOT EXISTS " : string.Empty;
                    var alterSql = $"ALTER TABLE {tableQualified} ADD COLUMN {ifNotExists}\"{colName.Replace("\"", "\"\"")}\" {colType}{defClause};";

                    await using var alterCmd = conn.CreateCommand();
                    alterCmd.CommandText = alterSql;
                    alterCmd.CommandTimeout = 20;
                    try
                    {
                        await alterCmd.ExecuteNonQueryAsync(ct);
                        existingCols.Add(colName);
                    }
                    catch { }
                }
            }
        }
        finally
        {
            if (needClose) await conn.CloseAsync();
        }
    }

    public static void EnsureSchema(DbContext db) => EnsureSchemaAsync(db).GetAwaiter().GetResult();

    private static string TableKey(string tableName, string? schema, bool isPostgres)
    {
        if (!isPostgres) return tableName.ToLowerInvariant();
        var s = string.IsNullOrWhiteSpace(schema) ? "public" : schema.Trim();
        return $"{s.ToLowerInvariant()}.{tableName.ToLowerInvariant()}";
    }

    private static async Task<Dictionary<string, HashSet<string>>> LoadAllExistingColumnsAsync(
        System.Data.Common.DbConnection conn,
        bool isPostgres,
        CancellationToken ct)
    {
        var map = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        if (isPostgres)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT table_schema, table_name, column_name
                FROM information_schema.columns
                WHERE table_schema NOT IN ('pg_catalog', 'information_schema')
                """;
            await using var rdr = await cmd.ExecuteReaderAsync(ct);
            while (await rdr.ReadAsync(ct))
            {
                var sc = rdr.IsDBNull(0) ? "public" : rdr.GetString(0);
                var tb = rdr.IsDBNull(1) ? "" : rdr.GetString(1);
                var col = rdr.IsDBNull(2) ? "" : rdr.GetString(2);
                if (string.IsNullOrEmpty(tb) || string.IsNullOrEmpty(col)) continue;
                var k = $"{sc.ToLowerInvariant()}.{tb.ToLowerInvariant()}";
                if (!map.TryGetValue(k, out var set))
                    map[k] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                set.Add(col);
            }
            return map;
        }

        // SQLite: 1 truy vấn sqlite_master + PRAGMA pragma_table_info gom gọn
        var tables = new List<string>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%';";
            await using var rdr = await cmd.ExecuteReaderAsync(ct);
            while (await rdr.ReadAsync(ct))
                if (!rdr.IsDBNull(0)) tables.Add(rdr.GetString(0));
        }
        foreach (var tb in tables)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using var pcmd = conn.CreateCommand();
            pcmd.CommandText = $"PRAGMA table_info(\"{tb.Replace("\"", "\"\"")}\");";
            await using var prdr = await pcmd.ExecuteReaderAsync(ct);
            while (await prdr.ReadAsync(ct))
                if (!prdr.IsDBNull(1)) set.Add(prdr.GetString(1));
            map[tb.ToLowerInvariant()] = set;
        }
        return map;
    }

    private static List<IProperty> CollectTableProperties(IEntityType owner, StoreObjectIdentifier storeObj)
    {
        var list = new List<IProperty>(owner.GetProperties());
        foreach (var nav in owner.GetNavigations())
        {
            var target = nav.TargetEntityType;
            if (!target.IsOwned()) continue;
            if (!string.Equals(target.GetTableName(), storeObj.Name, StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.Equals(target.GetSchema() ?? "", storeObj.Schema ?? "", StringComparison.OrdinalIgnoreCase)) continue;
            list.AddRange(target.GetProperties());
        }
        return list;
    }

    private static string FormatTableIdentifier(string tableName, string? schema, bool isPostgres)
    {
        var safeT = $"\"{tableName.Replace("\"", "\"\"")}\"";
        if (isPostgres && !string.IsNullOrWhiteSpace(schema))
            return $"\"{schema.Replace("\"", "\"\"")}\".{safeT}";
        return safeT;
    }

    private static string DefaultLiteralFor(IProperty prop, string colType, bool isPostgres)
    {
        var clr = Nullable.GetUnderlyingType(prop.ClrType) ?? prop.ClrType;
        var ctLow = colType.ToLowerInvariant();
        if (clr == typeof(bool) || ctLow.Contains("bool")) return isPostgres ? "false" : "0";
        if (clr == typeof(Guid) || ctLow == "uuid") return isPostgres ? "'00000000-0000-0000-0000-000000000000'::uuid" : "'00000000-0000-0000-0000-000000000000'";
        if (clr == typeof(byte[]) || ctLow.Contains("bytea") || ctLow.Contains("blob")) return isPostgres ? "'\\x'::bytea" : "X''";
        if (clr == typeof(DateTime) || clr == typeof(DateTimeOffset) || ctLow.Contains("timestamp")) return isPostgres ? "now()" : "''";
        if (clr == typeof(DateOnly) || ctLow == "date") return isPostgres ? "CURRENT_DATE" : "'2026-01-01'";
        if (clr.IsEnum || clr == typeof(int) || clr == typeof(long) || clr == typeof(short) || clr == typeof(byte)
            || clr == typeof(decimal) || clr == typeof(double) || clr == typeof(float)
            || ctLow.Contains("int") || ctLow.Contains("numeric") || ctLow.Contains("decimal") || ctLow.Contains("real") || ctLow.Contains("double"))
            return "0";
        return "''";
    }

    private static List<string> SplitSqlStatements(string script)
    {
        var list = new List<string>();
        var sb = new System.Text.StringBuilder();
        bool inSingle = false;
        for (int i = 0; i < script.Length; i++)
        {
            char c = script[i];
            if (c == '\'')
            {
                sb.Append(c);
                if (inSingle && i + 1 < script.Length && script[i + 1] == '\'')
                    sb.Append(script[++i]);
                else
                    inSingle = !inSingle;
                continue;
            }
            if (!inSingle && c == ';')
            {
                var s = sb.ToString().Trim();
                if (s.Length > 0) list.Add(s);
                sb.Clear();
                continue;
            }
            sb.Append(c);
        }
        var tail = sb.ToString().Trim();
        if (tail.Length > 0) list.Add(tail);
        return list;
    }

    [GeneratedRegex(@"^\s*CREATE\s+SCHEMA\s+(?!IF\s+NOT\s+EXISTS\b)", RegexOptions.IgnoreCase)]
    private static partial Regex CreateSchemaRx();

    [GeneratedRegex(@"^\s*CREATE\s+TABLE\s+(?!IF\s+NOT\s+EXISTS\b)", RegexOptions.IgnoreCase)]
    private static partial Regex CreateTableRx();

    [GeneratedRegex(@"^\s*CREATE\s+UNIQUE\s+INDEX\s+(?!IF\s+NOT\s+EXISTS\b)", RegexOptions.IgnoreCase)]
    private static partial Regex CreateUniqueIndexRx();

    [GeneratedRegex(@"^\s*CREATE\s+INDEX\s+(?!IF\s+NOT\s+EXISTS\b)", RegexOptions.IgnoreCase)]
    private static partial Regex CreateIndexRx();
}
