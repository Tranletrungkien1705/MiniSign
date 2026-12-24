using System.Data;
using System.Data.Common;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace VinaCore.Core.Data;

public sealed record VinaSchemaColumnSpec(
    string ColumnName,
    string ColumnType,
    bool IsNullable = true,
    Type? ClrType = null,
    string? DefaultLiteral = null);

public sealed record VinaSchemaTableSpec(
    string TableName,
    string? Schema,
    IReadOnlyList<VinaSchemaColumnSpec> Columns);

public sealed record VinaSchemaHealReport(
    bool IsPostgreSql,
    int TablesCreated,
    int ColumnsAdded,
    IReadOnlyList<string> ExecutedStatements);

/// <summary>
/// Canonical idempotent PostgreSQL &amp; SQLite schema healer for the VinaCore fleet.
/// - Enforces strict <c>^[A-Za-z0-9_]+$</c> identifier validation and strict column-type allowlisting (zero SQL injection).
/// - Reads existing tables and columns in a single catalog pass (<c>information_schema.columns</c> / <c>sqlite_master</c>).
/// - Executes 0 DDL statements when the schema is already up to date.
/// - Supports both pure ADO.NET specs and thin EF Core <c>VinaEfSchemaHealer</c> delegates without coupling <c>VinaCore.Core</c> to EF Core versions.
/// </summary>
public static partial class VinaCoreSchemaHealer
{
    public const int MaxIdentifierLength = 128;

    public static bool IsSafeIdentifier(string? identifier) =>
        !string.IsNullOrWhiteSpace(identifier)
        && identifier.Length <= MaxIdentifierLength
        && SafeIdentifierRx().IsMatch(identifier);

    public static string ValidateIdentifier(string identifier, string paramName = "identifier")
    {
        if (!IsSafeIdentifier(identifier))
        {
            throw new ArgumentException(
                $"Invalid SQL identifier '{identifier}'. Identifiers must match ^[A-Za-z0-9_]+$ (max {MaxIdentifierLength} chars).",
                paramName);
        }
        return identifier;
    }

    public static string QuoteIdentifier(string identifier, string paramName = "identifier") =>
        $"\"{ValidateIdentifier(identifier, paramName)}\"";

    public static string FormatTableIdentifier(string tableName, string? schema, bool isPostgres)
    {
        var safeTable = QuoteIdentifier(tableName, nameof(tableName));
        if (isPostgres && !string.IsNullOrWhiteSpace(schema))
        {
            var safeSchema = QuoteIdentifier(schema.Trim(), nameof(schema));
            return $"{safeSchema}.{safeTable}";
        }
        return safeTable;
    }

    public static bool IsSafeColumnType(string? columnType)
    {
        if (string.IsNullOrWhiteSpace(columnType)) return false;
        var trimmed = columnType.Trim();
        if (trimmed.Length > 80) return false;
        if (!SafeColumnTypeRx().IsMatch(trimmed)) return false;
        // Reject SQL statement terminators, comments, quotes, or DML keywords inside type strings
        if (ForbiddenSqlKeywordRx().IsMatch(trimmed)) return false;
        return true;
    }

    public static string ValidateColumnType(string columnType, string paramName = "columnType")
    {
        if (!IsSafeColumnType(columnType))
        {
            throw new ArgumentException(
                $"Invalid SQL column type '{columnType}'. Only safe relational type expressions are allowed.",
                paramName);
        }
        return columnType.Trim();
    }

    public static string ValidateDefaultLiteral(string defaultLiteral, string paramName = "defaultLiteral")
    {
        if (string.IsNullOrWhiteSpace(defaultLiteral))
        {
            throw new ArgumentException("Default literal cannot be empty.", paramName);
        }
        var trimmed = defaultLiteral.Trim();
        if (trimmed.Length > 128 || !SafeDefaultLiteralRx().IsMatch(trimmed))
        {
            throw new ArgumentException(
                $"Invalid SQL default literal '{defaultLiteral}'.",
                paramName);
        }
        return trimmed;
    }

    public static string DefaultLiteralFor(Type? clrType, string columnType, bool isPostgres)
    {
        var clr = clrType is null ? null : (Nullable.GetUnderlyingType(clrType) ?? clrType);
        var ctLow = (columnType ?? string.Empty).Trim().ToLowerInvariant();

        if (clr == typeof(bool) || ctLow.Contains("bool", StringComparison.Ordinal))
            return isPostgres ? "false" : "0";
        if (clr == typeof(Guid) || ctLow == "uuid")
            return isPostgres
                ? "'00000000-0000-0000-0000-000000000000'::uuid"
                : "'00000000-0000-0000-0000-000000000000'";
        if (clr == typeof(byte[]) || ctLow.Contains("bytea", StringComparison.Ordinal) || ctLow.Contains("blob", StringComparison.Ordinal))
            return isPostgres ? "'\\x'::bytea" : "X''";
        if (clr == typeof(DateTime) || clr == typeof(DateTimeOffset) || ctLow.Contains("timestamp", StringComparison.Ordinal))
            return isPostgres ? "now()" : "''";
        if (clr == typeof(DateOnly) || ctLow == "date")
            return isPostgres ? "CURRENT_DATE" : "'2026-01-01'";
        if ((clr is not null && (clr.IsEnum || clr == typeof(int) || clr == typeof(long) || clr == typeof(short)
                || clr == typeof(byte) || clr == typeof(decimal) || clr == typeof(double) || clr == typeof(float)))
            || ctLow.Contains("int", StringComparison.Ordinal)
            || ctLow.Contains("numeric", StringComparison.Ordinal)
            || ctLow.Contains("decimal", StringComparison.Ordinal)
            || ctLow.Contains("real", StringComparison.Ordinal)
            || ctLow.Contains("double", StringComparison.Ordinal))
            return "0";

        return "''";
    }

    public static string BuildAddColumnSql(
        string tableName,
        string? schema,
        VinaSchemaColumnSpec column,
        bool isPostgres)
    {
        ArgumentNullException.ThrowIfNull(column);
        var tableQualified = FormatTableIdentifier(tableName, schema, isPostgres);
        var safeCol = QuoteIdentifier(column.ColumnName, nameof(column.ColumnName));
        var safeType = ValidateColumnType(column.ColumnType, nameof(column.ColumnType));

        var defClause = string.Empty;
        if (!column.IsNullable)
        {
            var literal = string.IsNullOrWhiteSpace(column.DefaultLiteral)
                ? DefaultLiteralFor(column.ClrType, safeType, isPostgres)
                : ValidateDefaultLiteral(column.DefaultLiteral, nameof(column.DefaultLiteral));
            defClause = $" NOT NULL DEFAULT {literal}";
        }

        var ifNotExists = isPostgres ? "IF NOT EXISTS " : string.Empty;
        return $"ALTER TABLE {tableQualified} ADD COLUMN {ifNotExists}{safeCol} {safeType}{defClause};";
    }

    public static string RewriteIdempotentDdl(string statement)
    {
        if (string.IsNullOrWhiteSpace(statement)) return string.Empty;
        var stmt = statement.Trim();
        stmt = CreateSchemaRx().Replace(stmt, "CREATE SCHEMA IF NOT EXISTS ", 1);
        stmt = CreateTableRx().Replace(stmt, "CREATE TABLE IF NOT EXISTS ", 1);
        stmt = CreateUniqueIndexRx().Replace(stmt, "CREATE UNIQUE INDEX IF NOT EXISTS ", 1);
        stmt = CreateIndexRx().Replace(stmt, "CREATE INDEX IF NOT EXISTS ", 1);
        return stmt;
    }

    public static List<string> SplitSqlStatements(string script)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(script)) return list;

        var sb = new StringBuilder();
        var inSingle = false;
        for (var i = 0; i < script.Length; i++)
        {
            var c = script[i];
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

    public static string TableKey(string tableName, string? schema, bool isPostgres)
    {
        var safeTable = ValidateIdentifier(tableName, nameof(tableName));
        if (!isPostgres) return safeTable.ToLowerInvariant();
        var s = string.IsNullOrWhiteSpace(schema) ? "public" : ValidateIdentifier(schema.Trim(), nameof(schema));
        return $"{s.ToLowerInvariant()}.{safeTable.ToLowerInvariant()}";
    }

    public static async Task<Dictionary<string, HashSet<string>>> LoadAllExistingColumnsAsync(
        DbConnection conn,
        bool isPostgres,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(conn);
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
                var tb = rdr.IsDBNull(1) ? string.Empty : rdr.GetString(1);
                var col = rdr.IsDBNull(2) ? string.Empty : rdr.GetString(2);
                if (string.IsNullOrEmpty(tb) || string.IsNullOrEmpty(col)) continue;
                var k = $"{sc.ToLowerInvariant()}.{tb.ToLowerInvariant()}";
                if (!map.TryGetValue(k, out var set))
                {
                    map[k] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                }
                set.Add(col);
            }
            return map;
        }

        // SQLite: 1 catalog query + validated PRAGMA table_info per table
        var tables = new List<string>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%';";
            await using var rdr = await cmd.ExecuteReaderAsync(ct);
            while (await rdr.ReadAsync(ct))
            {
                if (!rdr.IsDBNull(0))
                {
                    var name = rdr.GetString(0);
                    if (IsSafeIdentifier(name))
                    {
                        tables.Add(name);
                    }
                }
            }
        }

        foreach (var tb in tables)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using var pcmd = conn.CreateCommand();
            pcmd.CommandText = $"PRAGMA table_info({QuoteIdentifier(tb)});";
            await using var prdr = await pcmd.ExecuteReaderAsync(ct);
            while (await prdr.ReadAsync(ct))
            {
                if (!prdr.IsDBNull(1))
                {
                    set.Add(prdr.GetString(1));
                }
            }
            map[tb.ToLowerInvariant()] = set;
        }

        return map;
    }

    /// <summary>
    /// Idempotently creates missing tables (using <paramref name="createScriptFactory"/> only if tables are missing)
    /// and adds missing columns to existing tables with full SQL-identifier and column-type validation.
    /// </summary>
    public static async Task<VinaSchemaHealReport> EnsureSchemaAsync(
        DbConnection conn,
        bool isPostgres,
        IReadOnlyList<VinaSchemaTableSpec> tables,
        Func<string>? createScriptFactory = null,
        ILogger? logger = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentNullException.ThrowIfNull(tables);

        // Pre-validate every identifier and column type before touching the DB (fail-fast against SQLi)
        foreach (var t in tables)
        {
            ValidateIdentifier(t.TableName, nameof(t.TableName));
            if (!string.IsNullOrWhiteSpace(t.Schema))
            {
                ValidateIdentifier(t.Schema.Trim(), nameof(t.Schema));
            }
            foreach (var col in t.Columns)
            {
                ValidateIdentifier(col.ColumnName, nameof(col.ColumnName));
                ValidateColumnType(col.ColumnType, nameof(col.ColumnType));
                if (!col.IsNullable && !string.IsNullOrWhiteSpace(col.DefaultLiteral))
                {
                    ValidateDefaultLiteral(col.DefaultLiteral, nameof(col.DefaultLiteral));
                }
            }
        }

        var executed = new List<string>();
        var tablesCreated = 0;
        var columnsAdded = 0;

        var needClose = conn.State != ConnectionState.Open;
        if (needClose) await conn.OpenAsync(ct);

        try
        {
            var existingMap = await LoadAllExistingColumnsAsync(conn, isPostgres, ct);

            var missingTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in tables)
            {
                var key = TableKey(t.TableName, t.Schema, isPostgres);
                if (!existingMap.ContainsKey(key))
                {
                    missingTables.Add(t.TableName);
                }
            }

            if (missingTables.Count > 0 && createScriptFactory is not null)
            {
                // EF tạo schema trong khối DO $EF$...$EF$, bộ tách câu lệnh bên dưới không giữ được khối đó.
                if (isPostgres)
                {
                    foreach (var schema in tables.Select(t => t.Schema?.Trim()).Where(s => !string.IsNullOrEmpty(s)).Distinct())
                    {
                        await VinaSafeMigrator.ExecuteDdlAsync(conn, $"CREATE SCHEMA IF NOT EXISTS {QuoteIdentifier(schema!)}", ct);
                    }
                }

                var rawScript = createScriptFactory();
                foreach (var raw in SplitSqlStatements(rawScript))
                {
                    var stmt = raw.Trim();
                    if (string.IsNullOrWhiteSpace(stmt)) continue;

                    var isSchema = CreateSchemaRx().IsMatch(stmt);
                    var touchesMissing = isSchema || missingTables.Any(t =>
                        stmt.Contains($"\"{t}\"", StringComparison.OrdinalIgnoreCase)
                        || stmt.Contains($" {t} ", StringComparison.OrdinalIgnoreCase)
                        || stmt.Contains($" {t}(", StringComparison.OrdinalIgnoreCase));
                    if (!touchesMissing) continue;

                    var idempotentStmt = RewriteIdempotentDdl(stmt);
                    await using var cmd = conn.CreateCommand();
                    cmd.CommandText = idempotentStmt;
                    cmd.CommandTimeout = 30;
                    try
                    {
                        await cmd.ExecuteNonQueryAsync(ct);
                        executed.Add(idempotentStmt);
                        if (CreateTableAnyRx().IsMatch(idempotentStmt))
                        {
                            tablesCreated++;
                        }
                    }
                    catch (DbException ex)
                    {
                        logger?.LogWarning(ex, "VinaCoreSchemaHealer CREATE statement skipped: {Message}", ex.Message);
                    }
                }

                existingMap = await LoadAllExistingColumnsAsync(conn, isPostgres, ct);
            }

            foreach (var t in tables)
            {
                var key = TableKey(t.TableName, t.Schema, isPostgres);
                if (!existingMap.TryGetValue(key, out var existingCols) || existingCols.Count == 0)
                {
                    continue;
                }

                foreach (var col in t.Columns)
                {
                    if (existingCols.Contains(col.ColumnName)) continue;

                    var alterSql = BuildAddColumnSql(t.TableName, t.Schema, col, isPostgres);
                    await using var alterCmd = conn.CreateCommand();
                    alterCmd.CommandText = alterSql;
                    alterCmd.CommandTimeout = 20;
                    try
                    {
                        await alterCmd.ExecuteNonQueryAsync(ct);
                        existingCols.Add(col.ColumnName);
                        executed.Add(alterSql);
                        columnsAdded++;
                    }
                    catch (DbException ex)
                    {
                        logger?.LogWarning(
                            ex,
                            "VinaCoreSchemaHealer ALTER TABLE failed for {Table}.{Column}: {Message}",
                            t.TableName,
                            col.ColumnName,
                            ex.Message);
                    }
                }
            }
        }
        finally
        {
            if (needClose) await conn.CloseAsync();
        }

        return new VinaSchemaHealReport(isPostgres, tablesCreated, columnsAdded, executed);
    }

    public static async Task<bool> EnsureColumnAsync(
        DbConnection conn,
        bool isPostgres,
        string tableName,
        VinaSchemaColumnSpec column,
        string? schema = null,
        ILogger? logger = null,
        CancellationToken ct = default)
    {
        var report = await EnsureSchemaAsync(
            conn,
            isPostgres,
            [new VinaSchemaTableSpec(tableName, schema, [column])],
            createScriptFactory: null,
            logger: logger,
            ct: ct);
        return report.ColumnsAdded > 0;
    }

    [GeneratedRegex("^[A-Za-z0-9_]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeIdentifierRx();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_ ]*(\([0-9]+(\s*,\s*[0-9]+)?\))?(\[\])?$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeColumnTypeRx();

    [GeneratedRegex(@"\b(drop|delete|insert|update|alter|create|exec|execute|union|select|truncate|grant|revoke)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ForbiddenSqlKeywordRx();

    [GeneratedRegex(@"^(true|false|now\(\)|CURRENT_DATE|CURRENT_TIMESTAMP|X''|'\\x'::bytea|-?[0-9]+(\.[0-9]+)?|'[A-Za-z0-9_ .:@/+-]*'(::[a-z_]+)?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SafeDefaultLiteralRx();

    [GeneratedRegex(@"^\s*CREATE\s+SCHEMA\s+(?!IF\s+NOT\s+EXISTS\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CreateSchemaRx();

    [GeneratedRegex(@"^\s*CREATE\s+TABLE\s+(?!IF\s+NOT\s+EXISTS\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CreateTableRx();

    [GeneratedRegex(@"^\s*CREATE\s+TABLE\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CreateTableAnyRx();

    [GeneratedRegex(@"^\s*CREATE\s+UNIQUE\s+INDEX\s+(?!IF\s+NOT\s+EXISTS\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CreateUniqueIndexRx();

    [GeneratedRegex(@"^\s*CREATE\s+INDEX\s+(?!IF\s+NOT\s+EXISTS\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CreateIndexRx();
}
