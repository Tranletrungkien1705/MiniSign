using System.Data.Common;
using VinaCore.Core.Data;

namespace VinaCore.Core.Consent;

/// <summary>
/// Self-initializing ADO.NET DbCommand consent ledger complying with ND 13/2023/ND-CP.
/// Works identically against SQLite and PostgreSQL without EF Core dependencies.
/// </summary>
public sealed class VinaConsentStore : IAsyncDisposable
{
    private readonly VinaDbConnectionPool _pool;
    private readonly SemaphoreSlim _schemaGate = new(1, 1);
    private readonly string _defaultSystemCode;
    private bool _schemaReady;

    public VinaConsentStore(string connectionString, string defaultSystemCode = "VinaCore")
    {
        _pool = new VinaDbConnectionPool(connectionString);
        _defaultSystemCode = string.IsNullOrWhiteSpace(defaultSystemCode) ? "VinaCore" : defaultSystemCode;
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
                      CREATE TABLE IF NOT EXISTS "VinaCoreUserConsents" (
                          "Id" VARCHAR(64) PRIMARY KEY,
                          "UserId" VARCHAR(128) NOT NULL,
                          "Email" VARCHAR(256) NOT NULL,
                          "FullName" VARCHAR(256) NOT NULL,
                          "Phone" VARCHAR(64) NULL,
                          "Role" VARCHAR(128) NULL,
                          "SystemCode" VARCHAR(64) NOT NULL,
                          "ConsentProfileAndLogin" BOOLEAN NOT NULL,
                          "ConsentPreferencesAndAiHistory" BOOLEAN NOT NULL,
                          "PolicyVersion" VARCHAR(32) NOT NULL,
                          "AcceptedAtUtc" VARCHAR(64) NOT NULL,
                          "IpAddress" VARCHAR(128) NULL,
                          "UserAgent" VARCHAR(512) NULL,
                          "RevokedAtUtc" VARCHAR(64) NULL
                      );
                      CREATE INDEX IF NOT EXISTS "IX_VinaCoreUserConsents_UserId" ON "VinaCoreUserConsents" ("UserId");
                      CREATE INDEX IF NOT EXISTS "IX_VinaCoreUserConsents_Email" ON "VinaCoreUserConsents" ("Email");
                      """
                    : """
                      CREATE TABLE IF NOT EXISTS "VinaCoreUserConsents" (
                          "Id" TEXT PRIMARY KEY,
                          "UserId" TEXT NOT NULL,
                          "Email" TEXT NOT NULL,
                          "FullName" TEXT NOT NULL,
                          "Phone" TEXT NULL,
                          "Role" TEXT NULL,
                          "SystemCode" TEXT NOT NULL,
                          "ConsentProfileAndLogin" INTEGER NOT NULL,
                          "ConsentPreferencesAndAiHistory" INTEGER NOT NULL,
                          "PolicyVersion" TEXT NOT NULL,
                          "AcceptedAtUtc" TEXT NOT NULL,
                          "IpAddress" TEXT NULL,
                          "UserAgent" TEXT NULL,
                          "RevokedAtUtc" TEXT NULL
                      );
                      CREATE INDEX IF NOT EXISTS "IX_VinaCoreUserConsents_UserId" ON "VinaCoreUserConsents" ("UserId");
                      CREATE INDEX IF NOT EXISTS "IX_VinaCoreUserConsents_Email" ON "VinaCoreUserConsents" ("Email");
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

    public async Task<UserConsentRecord> AcceptAsync(
        AcceptConsentRequest request,
        string? ipAddress = null,
        string? userAgent = null,
        CancellationToken ct = default)
    {
        var check = VinaConsentValidator.ValidateRequest(request);
        if (!check.IsValid)
        {
            throw new VinaConsentRequiredException(check.Message ?? VinaConsentValidator.RequiredErrorMessage);
        }

        await EnsureSchemaAsync(ct);

        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var userId = string.IsNullOrWhiteSpace(request.UserId) ? normalizedEmail : request.UserId.Trim();
        var now = DateTimeOffset.UtcNow;
        var record = new UserConsentRecord(
            Id: Guid.NewGuid().ToString("N"),
            UserId: userId,
            Email: normalizedEmail,
            FullName: request.FullName.Trim(),
            Phone: string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim(),
            Role: string.IsNullOrWhiteSpace(request.Role) ? null : request.Role.Trim(),
            SystemCode: string.IsNullOrWhiteSpace(request.SystemCode) ? _defaultSystemCode : request.SystemCode.Trim(),
            ConsentProfileAndLogin: request.ConsentProfileAndLogin,
            ConsentPreferencesAndAiHistory: request.ConsentPreferencesAndAiHistory,
            PolicyVersion: string.IsNullOrWhiteSpace(request.PolicyVersion)
                ? VinaConsentPolicy.Default.PolicyVersion
                : request.PolicyVersion.Trim(),
            AcceptedAtUtc: now,
            IpAddress: Truncate(ipAddress, 128),
            UserAgent: Truncate(userAgent, 512),
            RevokedAtUtc: null);

        await _pool.ExecuteAsync(async conn =>
        {
            await InsertRecordAsync(conn, record, ct);
        }, ct);

        return record;
    }

    public async Task<UserConsentRecord?> GetLatestAsync(
        string? userId,
        string? email,
        CancellationToken ct = default)
    {
        var history = await GetHistoryAsync(userId, email, ct);
        return history.FirstOrDefault();
    }

    public async Task<IReadOnlyList<UserConsentRecord>> GetHistoryAsync(
        string? userId,
        string? email,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(userId) && string.IsNullOrWhiteSpace(email))
        {
            return Array.Empty<UserConsentRecord>();
        }

        await EnsureSchemaAsync(ct);

        return await _pool.ExecuteAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            var clauses = new List<string>();
            if (!string.IsNullOrWhiteSpace(userId))
            {
                clauses.Add("\"UserId\" = @uid");
                VinaDbUtil.AddParameter(cmd, "@uid", userId.Trim());
            }
            if (!string.IsNullOrWhiteSpace(email))
            {
                clauses.Add("lower(\"Email\") = lower(@email)");
                VinaDbUtil.AddParameter(cmd, "@email", email.Trim());
            }

            cmd.CommandText = $"""
                SELECT "Id", "UserId", "Email", "FullName", "Phone", "Role", "SystemCode",
                       "ConsentProfileAndLogin", "ConsentPreferencesAndAiHistory",
                       "PolicyVersion", "AcceptedAtUtc", "IpAddress", "UserAgent", "RevokedAtUtc"
                FROM "VinaCoreUserConsents"
                WHERE {string.Join(" OR ", clauses)}
                ORDER BY "AcceptedAtUtc" DESC;
                """;

            var list = new List<UserConsentRecord>();
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                list.Add(ReadRecord(reader));
            }
            return (IReadOnlyList<UserConsentRecord>)list;
        }, ct);
    }

    public async Task<UserConsentRecord?> RevokeAsync(
        RevokeConsentRequest request,
        string? ipAddress = null,
        string? userAgent = null,
        CancellationToken ct = default)
    {
        if (request is null || (string.IsNullOrWhiteSpace(request.UserId) && string.IsNullOrWhiteSpace(request.Email)))
        {
            return null;
        }

        await EnsureSchemaAsync(ct);
        var latest = await GetLatestAsync(request.UserId, request.Email, ct);
        if (latest is null) return null;

        // Prevent cross-user splicing if both UserId and Email are passed for different accounts
        if (!string.IsNullOrWhiteSpace(request.UserId) &&
            !latest.UserId.Equals(request.UserId.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        if (!string.IsNullOrWhiteSpace(request.Email) &&
            !latest.Email.Equals(request.Email.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var now = DateTimeOffset.UtcNow;

        return await _pool.ExecuteAsync(async conn =>
        {
            await using (var cmd = conn.CreateCommand())
            {
                var clauses = new List<string>();
                if (!string.IsNullOrWhiteSpace(request.UserId))
                {
                    clauses.Add("\"UserId\" = @uid");
                    VinaDbUtil.AddParameter(cmd, "@uid", request.UserId.Trim());
                }
                if (!string.IsNullOrWhiteSpace(request.Email))
                {
                    clauses.Add("lower(\"Email\") = lower(@email)");
                    VinaDbUtil.AddParameter(cmd, "@email", request.Email.Trim());
                }

                cmd.CommandText = $"""
                    UPDATE "VinaCoreUserConsents"
                    SET "RevokedAtUtc" = @revoked
                    WHERE ({string.Join(" AND ", clauses)})
                      AND "RevokedAtUtc" IS NULL;
                    """;
                VinaDbUtil.AddParameter(cmd, "@revoked", now.ToString("O"));
                await cmd.ExecuteNonQueryAsync(ct);
            }

            if (request.RevokeTier2Only)
            {
                var downgraded = latest with
                {
                    Id = Guid.NewGuid().ToString("N"),
                    ConsentProfileAndLogin = true,
                    ConsentPreferencesAndAiHistory = false,
                    AcceptedAtUtc = now.AddTicks(10),
                    IpAddress = Truncate(ipAddress, 128) ?? latest.IpAddress,
                    UserAgent = Truncate(userAgent, 512) ?? latest.UserAgent,
                    RevokedAtUtc = null
                };
                await InsertRecordAsync(conn, downgraded, ct);
                return downgraded;
            }

            return latest with { RevokedAtUtc = now };
        }, ct);
    }

    public async Task<ConsentStatusResponse> GetStatusAsync(
        string? userId,
        string? email,
        CancellationToken ct = default)
    {
        var latest = await GetLatestAsync(userId, email, ct);
        if (latest is null)
        {
            return new ConsentStatusResponse(false, false, false, VinaConsentPolicy.Default.PolicyVersion, null);
        }

        var isRevoked = latest.RevokedAtUtc.HasValue;
        return new ConsentStatusResponse(
            HasAcceptedTier1: !isRevoked && latest.ConsentProfileAndLogin,
            HasAcceptedTier2: !isRevoked && latest.ConsentProfileAndLogin && latest.ConsentPreferencesAndAiHistory,
            IsRevoked: isRevoked,
            PolicyVersion: latest.PolicyVersion,
            LatestRecord: latest);
    }

    public async Task<ConsentExportPackage> ExportAsync(
        string? userId,
        string? email,
        CancellationToken ct = default)
    {
        var history = await GetHistoryAsync(userId, email, ct);
        var latest = history.FirstOrDefault();
        var isRevoked = latest?.RevokedAtUtc.HasValue == true;
        var status = latest is null
            ? new ConsentStatusResponse(false, false, false, VinaConsentPolicy.Default.PolicyVersion, null)
            : new ConsentStatusResponse(
                !isRevoked && latest.ConsentProfileAndLogin,
                !isRevoked && latest.ConsentProfileAndLogin && latest.ConsentPreferencesAndAiHistory,
                isRevoked,
                latest.PolicyVersion,
                latest);

        return new ConsentExportPackage(
            PolicyVersion: VinaConsentPolicy.Default.PolicyVersion,
            ExportedAtUtc: DateTimeOffset.UtcNow,
            UserId: userId,
            Email: email,
            CurrentStatus: status,
            History: history);
    }

    public async Task<bool> HasAiHistoryConsentAsync(
        string? userId,
        string? email,
        CancellationToken ct = default)
    {
        var status = await GetStatusAsync(userId, email, ct);
        return status.HasAcceptedTier2;
    }

    private async Task InsertRecordAsync(DbConnection conn, UserConsentRecord record, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO "VinaCoreUserConsents" (
                "Id", "UserId", "Email", "FullName", "Phone", "Role", "SystemCode",
                "ConsentProfileAndLogin", "ConsentPreferencesAndAiHistory",
                "PolicyVersion", "AcceptedAtUtc", "IpAddress", "UserAgent", "RevokedAtUtc"
            ) VALUES (
                @id, @uid, @email, @name, @phone, @role, @sys,
                @t1, @t2, @ver, @acc, @ip, @ua, @rev
            );
            """;

        VinaDbUtil.AddParameter(cmd, "@id", record.Id);
        VinaDbUtil.AddParameter(cmd, "@uid", record.UserId);
        VinaDbUtil.AddParameter(cmd, "@email", record.Email);
        VinaDbUtil.AddParameter(cmd, "@name", record.FullName);
        VinaDbUtil.AddParameter(cmd, "@phone", record.Phone);
        VinaDbUtil.AddParameter(cmd, "@role", record.Role);
        VinaDbUtil.AddParameter(cmd, "@sys", record.SystemCode);
        VinaDbUtil.AddParameter(cmd, "@t1", _pool.IsPostgreSql ? record.ConsentProfileAndLogin : (record.ConsentProfileAndLogin ? 1 : 0));
        VinaDbUtil.AddParameter(cmd, "@t2", _pool.IsPostgreSql ? record.ConsentPreferencesAndAiHistory : (record.ConsentPreferencesAndAiHistory ? 1 : 0));
        VinaDbUtil.AddParameter(cmd, "@ver", record.PolicyVersion);
        VinaDbUtil.AddParameter(cmd, "@acc", record.AcceptedAtUtc.ToString("O"));
        VinaDbUtil.AddParameter(cmd, "@ip", record.IpAddress);
        VinaDbUtil.AddParameter(cmd, "@ua", record.UserAgent);
        VinaDbUtil.AddParameter(cmd, "@rev", record.RevokedAtUtc?.ToString("O"));

        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static UserConsentRecord ReadRecord(DbDataReader reader)
    {
        var t1Raw = reader.GetValue(7);
        var t2Raw = reader.GetValue(8);
        var revokedRaw = reader.IsDBNull(13) ? null : reader.GetString(13);

        return new UserConsentRecord(
            Id: reader.GetString(0),
            UserId: reader.GetString(1),
            Email: reader.GetString(2),
            FullName: reader.GetString(3),
            Phone: reader.IsDBNull(4) ? null : reader.GetString(4),
            Role: reader.IsDBNull(5) ? null : reader.GetString(5),
            SystemCode: reader.GetString(6),
            ConsentProfileAndLogin: Convert.ToBoolean(t1Raw),
            ConsentPreferencesAndAiHistory: Convert.ToBoolean(t2Raw),
            PolicyVersion: reader.GetString(9),
            AcceptedAtUtc: DateTimeOffset.Parse(reader.GetString(10)),
            IpAddress: reader.IsDBNull(11) ? null : reader.GetString(11),
            UserAgent: reader.IsDBNull(12) ? null : reader.GetString(12),
            RevokedAtUtc: string.IsNullOrWhiteSpace(revokedRaw) ? null : DateTimeOffset.Parse(revokedRaw));
    }

    private static string? Truncate(string? value, int maxLen) =>
        string.IsNullOrWhiteSpace(value) ? null : (value.Length <= maxLen ? value.Trim() : value.Trim()[..maxLen]);

    public ValueTask DisposeAsync()
    {
        _schemaGate.Dispose();
        return _pool.DisposeAsync();
    }
}
