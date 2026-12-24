using System.Data.Common;
using VinaCore.Core.Data;

namespace VinaCore.Core.Consent;

/// <summary>Người hỏi được thấy những dòng nào.</summary>
public enum ConsentRows
{
    /// <summary>Chỉ dòng gắn với mã tài khoản. Dùng khi chưa biết tài khoản có thật sự sở hữu email hay không.</summary>
    Account,
    /// <summary>Thêm dòng khách tự gửi bằng email này trước khi có tài khoản. Chỉ dùng khi email đã được xác minh.</summary>
    AccountAndGuest,
    /// <summary>Mọi dòng khớp mã hoặc email. Chỉ dùng cho quản trị và việc nội bộ, không trả nội dung cho người dùng.</summary>
    Any
}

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

                // OrgId: để quản trị chỉ xem được người cùng tổ chức. FromGuest: 1 khi khách gửi, 0 khi ghi cho một tài khoản. Dòng cũ để trống.
                if (_pool.IsPostgreSql)
                {
                    await VinaSafeMigrator.ExecuteDdlAsync(conn, """ALTER TABLE "VinaCoreUserConsents" ADD COLUMN IF NOT EXISTS "OrgId" VARCHAR(128) NULL, ADD COLUMN IF NOT EXISTS "FromGuest" INTEGER NULL;""", ct);
                }
                else
                {
                    foreach (var (name, type) in new[] { ("OrgId", "TEXT"), ("FromGuest", "INTEGER") })
                    {
                        await using var find = conn.CreateCommand();
                        find.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('VinaCoreUserConsents') WHERE name = '{name}'";
                        if (Convert.ToInt64(await find.ExecuteScalarAsync(ct)) == 0)
                        {
                            await VinaSafeMigrator.ExecuteDdlAsync(conn, $"""ALTER TABLE "VinaCoreUserConsents" ADD COLUMN "{name}" {type} NULL;""", ct);
                        }
                    }
                }
            }, ct);
            _schemaReady = true;
        }
        finally
        {
            _schemaGate.Release();
        }
    }

    /// <summary>
    /// Ghi đồng thuận của người chưa đăng nhập. Email chưa được xác minh nên chỉ ghi khi email này chưa có dòng nào:
    /// không thay, không kích hoạt lại đồng thuận đã có, và không nhận UserId do người gọi tự khai.
    /// </summary>
    public async Task AcceptGuestAsync(
        AcceptConsentRequest request,
        string? ipAddress = null,
        string? userAgent = null,
        CancellationToken ct = default)
    {
        var email = request.Email.Trim();
        if ((await GetHistoryAsync(email, email, ct)).Count == 0)
        {
            await AcceptCoreAsync(request with { UserId = null }, ipAddress, userAgent, ct, null, fromGuest: true);
        }
    }

    public Task<UserConsentRecord> AcceptAsync(
        AcceptConsentRequest request,
        string? ipAddress = null,
        string? userAgent = null,
        CancellationToken ct = default,
        string? orgId = null) => AcceptCoreAsync(request, ipAddress, userAgent, ct, orgId, fromGuest: false);

    private async Task<UserConsentRecord> AcceptCoreAsync(
        AcceptConsentRequest request, string? ipAddress, string? userAgent, CancellationToken ct, string? orgId, bool fromGuest)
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
            RevokedAtUtc: null,
            OrgId: Truncate(orgId, 128));

        await _pool.ExecuteAsync(async conn =>
        {
            await InsertRecordAsync(conn, record, fromGuest, ct);
        }, ct);

        return record;
    }

    public async Task<UserConsentRecord?> GetLatestAsync(
        string? userId,
        string? email,
        CancellationToken ct = default,
        string? onlyOrgId = null,
        ConsentRows rows = ConsentRows.Any)
    {
        var history = await GetHistoryAsync(userId, email, ct, onlyOrgId, rows);
        return history.FirstOrDefault();
    }

    /// <param name="onlyOrgId">Khác null: chỉ lấy dòng thuộc tổ chức này (quản trị xem người khác).</param>
    public async Task<IReadOnlyList<UserConsentRecord>> GetHistoryAsync(
        string? userId,
        string? email,
        CancellationToken ct = default,
        string? onlyOrgId = null,
        ConsentRows rows = ConsentRows.Any)
    {
        if (string.IsNullOrWhiteSpace(userId) && string.IsNullOrWhiteSpace(email))
        {
            return Array.Empty<UserConsentRecord>();
        }

        await EnsureSchemaAsync(ct);

        return await _pool.ExecuteAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            var where = Match(cmd, userId, email, onlyOrgId, rows);

            cmd.CommandText = $"""
                SELECT "Id", "UserId", "Email", "FullName", "Phone", "Role", "SystemCode",
                       "ConsentProfileAndLogin", "ConsentPreferencesAndAiHistory",
                       "PolicyVersion", "AcceptedAtUtc", "IpAddress", "UserAgent", "RevokedAtUtc", "OrgId"
                FROM "VinaCoreUserConsents"
                WHERE {where}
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

    private static string Match(DbCommand cmd, string? userId, string? email, string? onlyOrgId, ConsentRows rows)
    {
        // Dòng của khách có UserId chính là email. Tài khoản có mã cũng là email thì phải nhờ FromGuest mới phân biệt được.
        const string byEmail = "lower(\"Email\") = lower(@email)", guest = "lower(\"UserId\") = lower(\"Email\")";
        var clauses = new List<string>();
        if (!string.IsNullOrWhiteSpace(userId))
        {
            clauses.Add(rows == ConsentRows.Account ? $"(\"UserId\" = @uid AND (\"FromGuest\" = 0 OR NOT {guest}))" : "\"UserId\" = @uid");
            VinaDbUtil.AddParameter(cmd, "@uid", userId.Trim());
        }
        if (!string.IsNullOrWhiteSpace(email) && rows != ConsentRows.Account)
        {
            clauses.Add(rows == ConsentRows.Any ? byEmail : $"({byEmail} AND {guest})");
            VinaDbUtil.AddParameter(cmd, "@email", email.Trim());
        }
        if (clauses.Count == 0) return "1 = 0";
        if (onlyOrgId is not null) VinaDbUtil.AddParameter(cmd, "@org", onlyOrgId);
        return $"({string.Join(" OR ", clauses)}){(onlyOrgId is null ? "" : " AND \"OrgId\" = @org")}";
    }

    public async Task<UserConsentRecord?> RevokeAsync(
        RevokeConsentRequest request,
        string? ipAddress = null,
        string? userAgent = null,
        CancellationToken ct = default,
        string? onlyOrgId = null,
        ConsentRows rows = ConsentRows.Account)
    {
        if (request is null || (string.IsNullOrWhiteSpace(request.UserId) && string.IsNullOrWhiteSpace(request.Email)))
        {
            return null;
        }

        await EnsureSchemaAsync(ct);
        var latest = await GetLatestAsync(request.UserId, request.Email, ct, onlyOrgId, rows);
        if (latest is null) return null;
        if (request.RevokeTier2Only && latest.RevokedAtUtc.HasValue) return latest; // tắt Mức 2 không được mở lại Mức 1 đã rút

        var now = DateTimeOffset.UtcNow;

        return await _pool.ExecuteAsync(async conn =>
        {
            await using (var cmd = conn.CreateCommand())
            {
                var where = Match(cmd, request.UserId, request.Email, onlyOrgId, rows);
                cmd.CommandText = $"""
                    UPDATE "VinaCoreUserConsents"
                    SET "RevokedAtUtc" = @revoked
                    WHERE {where}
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
                await InsertRecordAsync(conn, downgraded, fromGuest: false, ct);
                return downgraded;
            }

            return latest with { RevokedAtUtc = now };
        }, ct);
    }

    public async Task<ConsentStatusResponse> GetStatusAsync(
        string? userId,
        string? email,
        CancellationToken ct = default,
        string? onlyOrgId = null,
        ConsentRows rows = ConsentRows.Account)
    {
        var latest = await GetLatestAsync(userId, email, ct, onlyOrgId, rows);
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
        CancellationToken ct = default,
        string? onlyOrgId = null,
        ConsentRows rows = ConsentRows.Account)
    {
        var history = await GetHistoryAsync(userId, email, ct, onlyOrgId, rows);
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
        var status = await GetStatusAsync(userId, email, ct, rows: ConsentRows.Any); // chỉ trả có/không, không lộ nội dung dòng
        return status.HasAcceptedTier2;
    }

    private async Task InsertRecordAsync(DbConnection conn, UserConsentRecord record, bool fromGuest, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO "VinaCoreUserConsents" (
                "Id", "UserId", "Email", "FullName", "Phone", "Role", "SystemCode",
                "ConsentProfileAndLogin", "ConsentPreferencesAndAiHistory",
                "PolicyVersion", "AcceptedAtUtc", "IpAddress", "UserAgent", "RevokedAtUtc", "OrgId", "FromGuest"
            ) VALUES (
                @id, @uid, @email, @name, @phone, @role, @sys,
                @t1, @t2, @ver, @acc, @ip, @ua, @rev, @org, @guest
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
        VinaDbUtil.AddParameter(cmd, "@org", record.OrgId);
        VinaDbUtil.AddParameter(cmd, "@guest", fromGuest ? 1 : 0);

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
            RevokedAtUtc: string.IsNullOrWhiteSpace(revokedRaw) ? null : DateTimeOffset.Parse(revokedRaw),
            OrgId: reader.IsDBNull(14) ? null : reader.GetString(14));
    }

    private static string? Truncate(string? value, int maxLen) =>
        string.IsNullOrWhiteSpace(value) ? null : (value.Length <= maxLen ? value.Trim() : value.Trim()[..maxLen]);

    public ValueTask DisposeAsync()
    {
        _schemaGate.Dispose();
        return _pool.DisposeAsync();
    }
}
