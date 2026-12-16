using System.Data;
using System.Data.Common;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace VinaCore.Core.Data;

public static class VinaDbUtil
{
    private static int _sqliteInitialized;

    public static bool IsPostgreSql(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return false;
        var s = connectionString.Trim();
        return s.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
            || s.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase)
            || s.Contains("Host=", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsSqliteInMemory(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return false;
        return !IsPostgreSql(connectionString) &&
               (connectionString.Contains(":memory:", StringComparison.OrdinalIgnoreCase)
                || connectionString.Contains("Mode=Memory", StringComparison.OrdinalIgnoreCase));
    }

    private static int ResolveMaxPoolSize()
    {
        var raw = Environment.GetEnvironmentVariable("NPGSQL_MAX_POOL_SIZE");
        return int.TryParse(raw, out var n) && n >= 2 && n <= 50 ? n : 5;
    }

    /// <summary>
    /// Converts Render/Neon postgres:// or postgresql:// URI or key-value strings into a clean Npgsql connection string
    /// with Neon-safe pool limits (default Maximum Pool Size=5, Keepalive=30, ConnectionIdleLifetime=60).
    /// </summary>
    public static string ToNpgsql(string rawConnectionString)
    {
        if (string.IsNullOrWhiteSpace(rawConnectionString))
        {
            throw new ArgumentException("Connection string cannot be empty.", nameof(rawConnectionString));
        }

        var maxPool = ResolveMaxPoolSize();
        var trimmed = rawConnectionString.Trim();
        if (trimmed.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            var uri = new Uri(trimmed);
            var userInfo = uri.UserInfo.Split(':', 2);
            var builder = new NpgsqlConnectionStringBuilder
            {
                Host = uri.Host,
                Port = uri.Port > 0 ? uri.Port : 5432,
                Database = uri.AbsolutePath.Trim('/'),
                Username = Uri.UnescapeDataString(userInfo[0]),
                Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : string.Empty,
                SslMode = SslMode.Require,
                Pooling = true,
                MinPoolSize = 0,
                MaxPoolSize = maxPool,
                ConnectionIdleLifetime = 60,
                KeepAlive = 30,
                Timeout = 15,
                CommandTimeout = 30
            };

            if (!string.IsNullOrWhiteSpace(uri.Query))
            {
                foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    var kv = pair.Split('=', 2);
                    if (kv.Length == 2 && kv[0].Equals("sslmode", StringComparison.OrdinalIgnoreCase))
                    {
                        if (Enum.TryParse<SslMode>(kv[1], true, out var parsed))
                        {
                            builder.SslMode = parsed;
                        }
                    }
                }
            }

            return builder.ConnectionString;
        }

        var kvBuilder = new NpgsqlConnectionStringBuilder(trimmed);
        if (kvBuilder.Timeout <= 0) kvBuilder.Timeout = 15;
        if (kvBuilder.MaxPoolSize <= 0 || kvBuilder.MaxPoolSize > maxPool) kvBuilder.MaxPoolSize = maxPool;
        if (kvBuilder.ConnectionIdleLifetime <= 0) kvBuilder.ConnectionIdleLifetime = 60;
        if (kvBuilder.KeepAlive <= 0) kvBuilder.KeepAlive = 30;
        return kvBuilder.ConnectionString;
    }

    public static async Task<DbConnection> OpenConnectionAsync(string connectionString, CancellationToken ct = default)
    {
        if (IsPostgreSql(connectionString))
        {
            var conn = new NpgsqlConnection(ToNpgsql(connectionString));
            await conn.OpenAsync(ct);
            return conn;
        }

        if (Interlocked.Exchange(ref _sqliteInitialized, 1) == 0)
        {
            SQLitePCL.Batteries_V2.Init();
        }

        var sqlite = new SqliteConnection(connectionString);
        await sqlite.OpenAsync(ct);
        return sqlite;
    }

    public static DbParameter AddParameter(DbCommand cmd, string name, object? value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value ?? DBNull.Value;
        cmd.Parameters.Add(p);
        return p;
    }
}

/// <summary>
/// Safe ADO.NET DbCommand connection lease that keeps SQLite :memory: databases alive across operations.
/// </summary>
public sealed class VinaDbConnectionPool : IAsyncDisposable
{
    private readonly string _connectionString;
    private readonly bool _isInMemory;
    private readonly SemaphoreSlim _memoryGate = new(1, 1);
    private DbConnection? _persistentMemoryConn;

    public VinaDbConnectionPool(string connectionString)
    {
        _connectionString = connectionString;
        _isInMemory = VinaDbUtil.IsSqliteInMemory(connectionString);
        IsPostgreSql = VinaDbUtil.IsPostgreSql(connectionString);
    }

    public bool IsPostgreSql { get; }

    public async Task<T> ExecuteAsync<T>(Func<DbConnection, Task<T>> action, CancellationToken ct = default)
    {
        if (_isInMemory)
        {
            await _memoryGate.WaitAsync(ct);
            try
            {
                _persistentMemoryConn ??= await VinaDbUtil.OpenConnectionAsync(_connectionString, ct);
                if (_persistentMemoryConn.State != ConnectionState.Open)
                {
                    await _persistentMemoryConn.OpenAsync(ct);
                }
                return await action(_persistentMemoryConn);
            }
            finally
            {
                _memoryGate.Release();
            }
        }

        await using var conn = await VinaDbUtil.OpenConnectionAsync(_connectionString, ct);
        return await action(conn);
    }

    public Task ExecuteAsync(Func<DbConnection, Task> action, CancellationToken ct = default) =>
        ExecuteAsync<object?>(async conn =>
        {
            await action(conn);
            return null;
        }, ct);

    public async ValueTask DisposeAsync()
    {
        if (_persistentMemoryConn is not null)
        {
            await _persistentMemoryConn.DisposeAsync();
            _persistentMemoryConn = null;
        }
        _memoryGate.Dispose();
    }
}
