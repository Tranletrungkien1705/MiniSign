using System.Data;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace VinaCore.Data;

/// <summary>
/// Tự động đồng bộ schema từ EF Core Metadata cho cả PostgreSQL (Neon/Render) và SQLite.
/// Vá triệt để lỗi 42P01 (thiếu bảng) và 42703 (thiếu cột) khi EnsureCreatedAsync() bị bỏ qua trên DB đã tồn tại.
/// Idempotent tuyệt đối: không bao giờ xóa bảng/cột hay mất dữ liệu.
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
            // 1) Tạo schema, bảng và index còn thiếu từ script metadata chính chủ của EF Core
            try
            {
                var creator = db.Database.GetService<IRelationalDatabaseCreator>();
                var rawScript = creator.GenerateCreateScript();
                foreach (var raw in SplitSqlStatements(rawScript))
                {
                    var stmt = raw.Trim();
                    if (string.IsNullOrWhiteSpace(stmt)) continue;

                    stmt = CreateSchemaRx().Replace(stmt, "CREATE SCHEMA IF NOT EXISTS ", 1);
                    stmt = CreateTableRx().Replace(stmt, "CREATE TABLE IF NOT EXISTS ", 1);
                    stmt = CreateUniqueIndexRx().Replace(stmt, "CREATE UNIQUE INDEX IF NOT EXISTS ", 1);
                    stmt = CreateIndexRx().Replace(stmt, "CREATE INDEX IF NOT EXISTS ", 1);

                    await using var cmd = conn.CreateCommand();
                    cmd.CommandText = stmt;
                    cmd.CommandTimeout = 45;
                    try { await cmd.ExecuteNonQueryAsync(ct); }
                    catch
                    {
                        // Bỏ qua lỗi benign khi bảng/index/ràng buộc đã tồn tại trên DB cloud cũ
                    }
                }
            }
            catch
            {
                // Nếu provider không hỗ trợ GenerateCreateScript thì tiếp tục bước bổ sung cột bên dưới
            }

            // 2) Quét từng entity trong EF Core Model và bổ sung mọi cột còn thiếu (ALTER TABLE ADD COLUMN)
            foreach (var et in db.Model.GetEntityTypes())
            {
                if (et.IsOwned()) continue;
                var tableName = et.GetTableName();
                if (string.IsNullOrWhiteSpace(tableName)) continue;
                var schema = et.GetSchema();

                var existingCols = await LoadExistingColumnsAsync(conn, tableName, schema, isPostgres, ct);
                if (existingCols.Count == 0) continue; // Bảng chưa tồn tại hoặc view

                var storeObj = StoreObjectIdentifier.Table(tableName, schema);
                var tableQualified = FormatTableIdentifier(tableName, schema, isPostgres);

                // Quét cả thuộc tính trực tiếp lẫn thuộc tính thuộc Owned Entity map vào cùng bảng
                var allProps = CollectTableProperties(et, storeObj);
                foreach (var prop in allProps)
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
                    alterCmd.CommandTimeout = 30;
                    try
                    {
                        await alterCmd.ExecuteNonQueryAsync(ct);
                        existingCols.Add(colName);
                    }
                    catch
                    {
                        // Bỏ qua nếu cột vừa được tạo song song hoặc không tương thích ràng buộc cũ
                    }
                }
            }
        }
        finally
        {
            if (needClose) await conn.CloseAsync();
        }
    }

    public static void EnsureSchema(DbContext db) => EnsureSchemaAsync(db).GetAwaiter().GetResult();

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

    private static async Task<HashSet<string>> LoadExistingColumnsAsync(
        System.Data.Common.DbConnection conn,
        string tableName,
        string? schema,
        bool isPostgres,
        CancellationToken ct)
    {
        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var cmd = conn.CreateCommand();
        if (isPostgres)
        {
            var targetSchema = string.IsNullOrWhiteSpace(schema) ? "public" : schema;
            cmd.CommandText = """
                SELECT column_name
                FROM information_schema.columns
                WHERE table_schema = @s AND table_name = @t
                """;
            var pS = cmd.CreateParameter(); pS.ParameterName = "@s"; pS.Value = targetSchema; cmd.Parameters.Add(pS);
            var pT = cmd.CreateParameter(); pT.ParameterName = "@t"; pT.Value = tableName; cmd.Parameters.Add(pT);
            await using var rdr = await cmd.ExecuteReaderAsync(ct);
            while (await rdr.ReadAsync(ct))
                if (!rdr.IsDBNull(0)) cols.Add(rdr.GetString(0));
            return cols;
        }

        cmd.CommandText = $"PRAGMA table_info(\"{tableName.Replace("\"", "\"\"")}\");";
        await using var srdr = await cmd.ExecuteReaderAsync(ct);
        while (await srdr.ReadAsync(ct))
            if (!srdr.IsDBNull(1)) cols.Add(srdr.GetString(1));
        return cols;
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
                {
                    sb.Append(script[++i]);
                }
                else
                {
                    inSingle = !inSingle;
                }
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
