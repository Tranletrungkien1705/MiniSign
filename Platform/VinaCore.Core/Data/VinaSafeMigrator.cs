using System.Data.Common;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace VinaCore.Core.Data;

/// <summary>
/// Pure ADO.NET DbCommand DDL executor immune to string.Format brace issues (e.g. DEFAULT '{}').
/// </summary>
public static class VinaSafeMigrator
{
    private const long DdlLock = 40_2026_01;

    /// <summary>
    /// Giữ khóa khởi tạo của một app tới khi Dispose, để hai tiến trình cùng khởi động không nạp dữ liệu hai lần. SQLite trả null.
    /// Khóa gắn với giao dịch nên chạy được qua pooler của Neon.
    /// </summary>
    public static async Task<IAsyncDisposable?> LockStartupAsync(string connectionString, string appCode, CancellationToken ct = default)
    {
        if (!VinaDbUtil.IsPostgreSql(connectionString)) return null;
        var conn = new NpgsqlConnection(VinaDbUtil.ToNpgsql(connectionString));
        try
        {
            await conn.OpenAsync(ct);
            await conn.BeginTransactionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT pg_advisory_xact_lock(hashtext(@app))";
            cmd.CommandTimeout = 300;
            VinaDbUtil.AddParameter(cmd, "@app", "startup:" + appCode);
            await cmd.ExecuteNonQueryAsync(ct);
            return conn;
        }
        catch
        {
            await conn.DisposeAsync();
            throw;
        }
    }

    public static async Task<int> ExecuteDdlAsync(
        DbConnection connection,
        string ddlSql,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (string.IsNullOrWhiteSpace(ddlSql)) return 0;

        await using var cmd = connection.CreateCommand();
        // CREATE ... IF NOT EXISTS của PostgreSQL vẫn lỗi khi hai tiến trình tạo cùng lúc: xếp hàng bằng khóa, tự nhả khi hết câu lệnh.
        cmd.CommandText = connection is NpgsqlConnection ? $"SELECT pg_advisory_xact_lock({DdlLock}); {ddlSql}" : ddlSql;
        cmd.CommandTimeout = 60;
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    public static async Task<int> ExecuteDdlBatchAsync(
        DbConnection connection,
        IEnumerable<string> statements,
        CancellationToken ct = default)
    {
        var total = 0;
        foreach (var stmt in statements)
        {
            if (string.IsNullOrWhiteSpace(stmt)) continue;
            total += await ExecuteDdlAsync(connection, stmt, ct);
        }
        return total;
    }

    public static async Task<bool> ColumnExistsAsync(
        DbConnection connection,
        string tableName,
        string columnName,
        bool isPostgreSql,
        CancellationToken ct = default)
    {
        await using var cmd = connection.CreateCommand();
        if (isPostgreSql)
        {
            cmd.CommandText = """
                SELECT COUNT(1)
                FROM information_schema.columns
                WHERE lower(table_name) = lower(@t)
                  AND lower(column_name) = lower(@c)
                """;
            VinaDbUtil.AddParameter(cmd, "@t", tableName);
            VinaDbUtil.AddParameter(cmd, "@c", columnName);
            var scalar = await cmd.ExecuteScalarAsync(ct);
            return Convert.ToInt64(scalar) > 0;
        }

        var safeTable = tableName.Replace("\"", "\"\"");
        cmd.CommandText = $"PRAGMA table_info(\"{safeTable}\");";
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var col = reader.GetString(reader.GetOrdinal("name"));
            if (col.Equals(columnName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public static async Task EnsureColumnAsync(
        DbConnection connection,
        string tableName,
        string columnName,
        string columnDefinition,
        bool isPostgreSql,
        CancellationToken ct = default)
    {
        if (await ColumnExistsAsync(connection, tableName, columnName, isPostgreSql, ct))
        {
            return;
        }

        var ifNotExists = isPostgreSql ? "IF NOT EXISTS " : string.Empty;
        var sql = $"ALTER TABLE \"{tableName}\" ADD COLUMN {ifNotExists}\"{columnName}\" {columnDefinition};";
        await ExecuteDdlAsync(connection, sql, ct);
    }
}

public enum VinaSeedState
{
    Idle = 0,
    Running = 1,
    Ready = 2,
    Degraded = 3
}

/// <summary>
/// Non-blocking self-healing background seed coordinator so /healthz returns 200 immediately on Render cold start.
/// </summary>
public sealed class VinaSeedCoordinator
{
    private readonly object _lock = new();
    private Task? _activeTask;

    public VinaSeedState State { get; private set; } = VinaSeedState.Idle;
    public DateTimeOffset? LastSuccessUtc { get; private set; }
    public string? LastError { get; private set; }
    public int Attempts { get; private set; }

    public void StartBackgroundSeed(
        Func<CancellationToken, Task> seedAction,
        ILogger? logger = null,
        int maxRetries = 3,
        CancellationToken appStopping = default)
    {
        lock (_lock)
        {
            if (_activeTask is { IsCompleted: false })
            {
                return;
            }

            State = VinaSeedState.Running;
            _activeTask = Task.Run(async () =>
            {
                for (var attempt = 1; attempt <= maxRetries; attempt++)
                {
                    Attempts++;
                    try
                    {
                        await seedAction(appStopping);
                        State = VinaSeedState.Ready;
                        LastSuccessUtc = DateTimeOffset.UtcNow;
                        LastError = null;
                        return;
                    }
                    catch (Exception ex) when (!appStopping.IsCancellationRequested)
                    {
                        LastError = ex.Message;
                        logger?.LogWarning(ex, "VinaSeedCoordinator attempt {Attempt}/{MaxRetries} failed.", attempt, maxRetries);
                        if (attempt < maxRetries)
                        {
                            await Task.Delay(TimeSpan.FromSeconds(Math.Min(10, attempt * 2)), appStopping);
                        }
                    }
                }
                State = VinaSeedState.Degraded;
            }, appStopping);
        }
    }

    public async Task WaitForCurrentSeedAsync(CancellationToken ct = default)
    {
        var task = _activeTask;
        if (task is not null)
        {
            await task.WaitAsync(ct);
        }
    }
}
