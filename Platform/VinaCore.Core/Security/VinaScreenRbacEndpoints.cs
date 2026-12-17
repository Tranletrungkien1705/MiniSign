using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VinaCore.Core.Data;
using VinaCore.Core.Security;

namespace VinaCore.Core.Security;

/// <summary>
/// Hệ thống Phân quyền Nhóm màn hình / Màn hình / Nút thao tác & Chặn 403 dùng chung cho toàn bộ 40 app VinaCore.
/// - Lưu bền vững vào đĩa (App_Data/vina_screen_rbac_policy.json) với khóa luồng an toàn.
/// - Cung cấp bộ mẫu phân quyền doanh nghiệp mặc định (Admin, Manager, Accountant, Sales, Dealer, Viewer, User).
/// - StrictMode=true mặc định: các nhóm/màn hình nhạy cảm (Báo cáo, Tài chính, Hệ thống, Phân quyền, Danh mục, Cấu hình)
///   tự động bị CHẶN (ẩn trên Topbar + chặn 403 màn hình + chặn HTTP 403 tại API) đối với user thường cho tới khi Admin cấp quyền.
/// - Admin / SuperAdmin luôn có toàn quyền và thấy nút "Phân quyền" trên thanh công cụ để cấu hình ma trận theo Vai trò & theo User.
/// </summary>
public static class VinaScreenRbacEndpoints
{
    private static readonly ConditionalWeakTable<IEndpointRouteBuilder, object> MappedApps = new();
    private static readonly object PolicyLock = new();
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private static volatile ScreenRbacPolicy? _cachedPolicy;
    private static DateTimeOffset _cachedAtUtc = DateTimeOffset.MinValue;
    private static string? _cachedFilePath;
    private static string? _postgresConnectionString;
    private static volatile bool _pgTableEnsured;

    // Nhóm từ khóa nhạy cảm bị chặn mặc định theo vai trò khi strictMode = true (trừ khi được cấp tường minh)
    private static readonly string[] ReportKeywords = ["report", "reports", "bao-cao", "baocao", "báo cáo", "bi", "analytics", "thong-ke"];
    private static readonly string[] FinanceKeywords = ["finance", "payment", "payments", "accounting", "reconcile", "tài chính", "thanh toán", "kế toán", "công nợ", "bảo lãnh", "thuế", "vat", "invoice", "hóa đơn"];
    private static readonly string[] AdminSystemKeywords = ["admin", "system", "security", "audit", "rbac", "settings", "config", "license", "hệ thống", "bảo mật", "nhật ký", "phân quyền", "cấu hình", "bản quyền", "quản trị", "users", "người dùng"];
    private static readonly string[] MasterKeywords = ["master", "masters", "catalog", "danh mục", "danh-muc"];

    private static string ResolvePolicyFilePath()
    {
        if (!string.IsNullOrWhiteSpace(_cachedFilePath)) return _cachedFilePath!;
        var explicitPath = Environment.GetEnvironmentVariable("VINA_RBAC_POLICY_PATH");
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            _cachedFilePath = explicitPath.Trim();
            return _cachedFilePath;
        }
        var dataDir = Path.Combine(AppContext.BaseDirectory, "App_Data");
        Directory.CreateDirectory(dataDir);
        _cachedFilePath = Path.Combine(dataDir, "vina_screen_rbac_policy.json");
        return _cachedFilePath;
    }

    public static void ResetPolicyCacheForTests(string? customPath = null)
    {
        lock (PolicyLock)
        {
            _cachedPolicy = null;
            _cachedAtUtc = DateTimeOffset.MinValue;
            _cachedFilePath = customPath;
            _postgresConnectionString = null;
            _pgTableEnsured = false;
        }
    }

    private static string? ResolvePostgresConnectionString()
    {
        if (!string.IsNullOrWhiteSpace(_postgresConnectionString)) return _postgresConnectionString;
        var env = Environment.GetEnvironmentVariable("CONNECTION_STRING") ?? Environment.GetEnvironmentVariable("DATABASE_URL");
        return VinaDbUtil.IsPostgreSql(env) ? env : null;
    }

    private static string ResolveAppKeyForDb()
    {
        var code = ResolveAppCode();
        return string.IsNullOrWhiteSpace(code) ? "VINACORE" : code;
    }

    private static ScreenRbacPolicy? TryLoadPolicyFromPostgres(string connStr, string appCode)
    {
        try
        {
            using var conn = VinaDbUtil.OpenConnectionAsync(connStr).GetAwaiter().GetResult();
            if (!_pgTableEnsured)
            {
                using var ddl = conn.CreateCommand();
                ddl.CommandText = """
                    CREATE TABLE IF NOT EXISTS public.vina_screen_rbac_policies (
                        app_code text PRIMARY KEY,
                        policy_json text NOT NULL,
                        policy_version integer NOT NULL DEFAULT 1,
                        updated_by text NOT NULL DEFAULT '',
                        updated_at_utc timestamptz NOT NULL DEFAULT now()
                    )
                    """;
                ddl.ExecuteNonQuery();
                _pgTableEnsured = true;
            }
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT policy_json FROM public.vina_screen_rbac_policies WHERE app_code = @app LIMIT 1";
            VinaDbUtil.AddParameter(cmd, "@app", appCode);
            var raw = cmd.ExecuteScalar() as string;
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var loaded = JsonSerializer.Deserialize<ScreenRbacPolicy>(raw, JsonOpts);
            if (loaded is not null) EnsureDefaultPresets(loaded);
            return loaded;
        }
        catch
        {
            return null;
        }
    }

    private static void TrySavePolicyToPostgres(string connStr, string appCode, ScreenRbacPolicy policy)
    {
        try
        {
            using var conn = VinaDbUtil.OpenConnectionAsync(connStr).GetAwaiter().GetResult();
            if (!_pgTableEnsured)
            {
                using var ddl = conn.CreateCommand();
                ddl.CommandText = """
                    CREATE TABLE IF NOT EXISTS public.vina_screen_rbac_policies (
                        app_code text PRIMARY KEY,
                        policy_json text NOT NULL,
                        policy_version integer NOT NULL DEFAULT 1,
                        updated_by text NOT NULL DEFAULT '',
                        updated_at_utc timestamptz NOT NULL DEFAULT now()
                    )
                    """;
                ddl.ExecuteNonQuery();
                _pgTableEnsured = true;
            }
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO public.vina_screen_rbac_policies (app_code, policy_json, policy_version, updated_by, updated_at_utc)
                VALUES (@app, @json, @ver, @by, @at)
                ON CONFLICT (app_code) DO UPDATE
                SET policy_json = EXCLUDED.policy_json,
                    policy_version = EXCLUDED.policy_version,
                    updated_by = EXCLUDED.updated_by,
                    updated_at_utc = EXCLUDED.updated_at_utc
                """;
            VinaDbUtil.AddParameter(cmd, "@app", appCode);
            VinaDbUtil.AddParameter(cmd, "@json", JsonSerializer.Serialize(policy, JsonOpts));
            VinaDbUtil.AddParameter(cmd, "@ver", policy.Version);
            VinaDbUtil.AddParameter(cmd, "@by", policy.UpdatedBy ?? "");
            VinaDbUtil.AddParameter(cmd, "@at", policy.UpdatedAtUtc.UtcDateTime);
            cmd.ExecuteNonQuery();
        }
        catch { }
    }

    public static ScreenRbacPolicy GetPolicy()
    {
        var pgConn = ResolvePostgresConnectionString();
        var cacheTtlOk = _cachedPolicy is not null && (pgConn is null || (DateTimeOffset.UtcNow - _cachedAtUtc).TotalSeconds < 15);
        if (cacheTtlOk) return _cachedPolicy!;

        lock (PolicyLock)
        {
            cacheTtlOk = _cachedPolicy is not null && (pgConn is null || (DateTimeOffset.UtcNow - _cachedAtUtc).TotalSeconds < 15);
            if (cacheTtlOk) return _cachedPolicy!;

            if (!string.IsNullOrWhiteSpace(pgConn))
            {
                var fromPg = TryLoadPolicyFromPostgres(pgConn, ResolveAppKeyForDb());
                if (fromPg is not null)
                {
                    _cachedPolicy = fromPg;
                    _cachedAtUtc = DateTimeOffset.UtcNow;
                    return fromPg;
                }
            }

            var file = ResolvePolicyFilePath();
            if (File.Exists(file))
            {
                try
                {
                    var json = File.ReadAllText(file);
                    var loaded = JsonSerializer.Deserialize<ScreenRbacPolicy>(json, JsonOpts);
                    if (loaded is not null)
                    {
                        EnsureDefaultPresets(loaded);
                        _cachedPolicy = loaded;
                        _cachedAtUtc = DateTimeOffset.UtcNow;
                        if (!string.IsNullOrWhiteSpace(pgConn))
                            TrySavePolicyToPostgres(pgConn, ResolveAppKeyForDb(), loaded);
                        return loaded;
                    }
                }
                catch { }
            }

            var created = CreateDefaultPolicy();
            _cachedPolicy = created;
            _cachedAtUtc = DateTimeOffset.UtcNow;
            if (!string.IsNullOrWhiteSpace(pgConn))
                TrySavePolicyToPostgres(pgConn, ResolveAppKeyForDb(), created);
            return created;
        }
    }

    public static ScreenRbacPolicy SavePolicy(ScreenRbacPolicy incoming, string updatedBy)
    {
        lock (PolicyLock)
        {
            EnsureDefaultPresets(incoming);
            incoming.Version = Math.Max(1, (_cachedPolicy?.Version ?? 0) + 1);
            incoming.UpdatedBy = updatedBy;
            incoming.UpdatedAtUtc = DateTimeOffset.UtcNow;

            var pgConn = ResolvePostgresConnectionString();
            if (!string.IsNullOrWhiteSpace(pgConn))
                TrySavePolicyToPostgres(pgConn, ResolveAppKeyForDb(), incoming);

            var file = ResolvePolicyFilePath();
            var dir = Path.GetDirectoryName(file);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(file, JsonSerializer.Serialize(incoming, JsonOpts));
            _cachedPolicy = incoming;
            _cachedAtUtc = DateTimeOffset.UtcNow;
            return incoming;
        }
    }

    private static ScreenRbacPolicy CreateDefaultPolicy()
    {
        var p = new ScreenRbacPolicy
        {
            Version = 1,
            StrictMode = true,
            UpdatedBy = "system-default",
            UpdatedAtUtc = DateTimeOffset.UtcNow,
            RoleGrants = new Dictionary<string, RoleScreenGrant>(StringComparer.OrdinalIgnoreCase),
            UserOverrides = new Dictionary<string, RoleScreenGrant>(StringComparer.OrdinalIgnoreCase),
            RegisteredGroups = []
        };
        EnsureDefaultPresets(p);
        return p;
    }

    private static void EnsureDefaultPresets(ScreenRbacPolicy p)
    {
        p.RoleGrants ??= new Dictionary<string, RoleScreenGrant>(StringComparer.OrdinalIgnoreCase);
        p.UserOverrides ??= new Dictionary<string, RoleScreenGrant>(StringComparer.OrdinalIgnoreCase);
        p.RegisteredGroups ??= [];

        void AddIfMissing(string role, RoleScreenGrant grant)
        {
            if (!p.RoleGrants.ContainsKey(role))
                p.RoleGrants[role] = grant;
        }

        AddIfMissing("Admin", new RoleScreenGrant
        {
            DisplayName = "Quản trị hệ thống (Toàn quyền)",
            AllowAll = true,
            Actions = ["view", "create", "edit", "delete", "approve", "export", "manage_rbac"],
            DeniedCategories = []
        });
        AddIfMissing("SuperAdmin", new RoleScreenGrant
        {
            DisplayName = "Quản trị cấp cao (Toàn quyền)",
            AllowAll = true,
            Actions = ["view", "create", "edit", "delete", "approve", "export", "manage_rbac"],
            DeniedCategories = []
        });
        AddIfMissing("Manager", new RoleScreenGrant
        {
            DisplayName = "Trưởng phòng / Quản lý vận hành",
            AllowAll = false,
            Actions = ["view", "create", "edit", "approve", "export"],
            DeniedCategories = ["admin_system"]
        });
        AddIfMissing("Accountant", new RoleScreenGrant
        {
            DisplayName = "Kế toán / Tài chính & Thuế",
            AllowAll = false,
            Actions = ["view", "create", "edit", "export"],
            DeniedCategories = ["admin_system"]
        });
        AddIfMissing("Sales", new RoleScreenGrant
        {
            DisplayName = "Nhân viên Kinh doanh / Bán hàng",
            AllowAll = false,
            Actions = ["view", "create", "edit"],
            DeniedCategories = ["reports", "finance", "admin_system", "masters"]
        });
        AddIfMissing("Dealer", new RoleScreenGrant
        {
            DisplayName = "Tài khoản Đại lý",
            AllowAll = false,
            Actions = ["view", "create"],
            DeniedCategories = ["reports", "finance", "admin_system", "masters"]
        });
        AddIfMissing("Viewer", new RoleScreenGrant
        {
            DisplayName = "Chỉ xem (Read-only)",
            AllowAll = false,
            Actions = ["view"],
            DeniedCategories = ["reports", "finance", "admin_system", "masters"]
        });
        AddIfMissing("User", new RoleScreenGrant
        {
            DisplayName = "Người dùng chuẩn",
            AllowAll = false,
            Actions = ["view", "create"],
            DeniedCategories = ["reports", "finance", "admin_system", "masters"]
        });
    }

    private static readonly HashSet<string> BuiltInGlobalAdminEmails = new(StringComparer.OrdinalIgnoreCase)
    {
        "kientlt59@gmail.com",
        "admin@minisso.dev",
        "admin@vinacore.vn",
        "admin@vinacore.local"
    };

    private static bool IsGlobalAdminEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return false;
        var norm = email.Trim().ToLowerInvariant();
        if (BuiltInGlobalAdminEmails.Contains(norm)) return true;
        var extra = Environment.GetEnvironmentVariable("VINA_GLOBAL_ADMIN_EMAILS");
        if (!string.IsNullOrWhiteSpace(extra))
        {
            foreach (var item in extra.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (item.Equals(norm, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        return false;
    }

    public const string AppAccessClaim = "app_access";

    /// <summary>AppCode mặc định của ứng dụng (gán từ VinaCoreOptions.SystemCode khi map endpoint). Env VINACORE_APPCODE ghi đè.</summary>
    public static string? DefaultAppCode { get; set; }

    public static string NormalizeAppCode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var sb = new System.Text.StringBuilder();
        foreach (var ch in raw.Trim())
            if (char.IsLetterOrDigit(ch)) sb.Append(char.ToUpperInvariant(ch));
        return sb.ToString();
    }

    public static string ResolveAppCode()
    {
        var env = Environment.GetEnvironmentVariable("VINACORE_APPCODE");
        return NormalizeAppCode(string.IsNullOrWhiteSpace(env) ? DefaultAppCode : env);
    }

    public static (bool Allowed, string? Reason) CheckAppAccess(ClaimsPrincipal? principal, string? appCodeOverride = null)
    {
        if (principal?.Identity?.IsAuthenticated != true) return (true, null);
        var appCode = string.IsNullOrWhiteSpace(appCodeOverride) ? ResolveAppCode() : NormalizeAppCode(appCodeOverride);
        if (appCode.Length == 0) return (true, null);
        if (IsAdminPrincipal(principal)) return (true, null);

        var granted = principal.FindAll(AppAccessClaim)
            .Select(c => NormalizeAppCode(c.Value))
            .Where(v => v.Length > 0)
            .ToList();

        if (granted.Count == 0)
        {
            var strict = string.Equals(Environment.GetEnvironmentVariable("VINACORE_APPCODE_STRICT"), "true", StringComparison.OrdinalIgnoreCase);
            return strict
                ? (false, "Tài khoản chưa được cấp quyền truy cập bất kỳ ứng dụng nào (thiếu app_access).")
                : (true, null);
        }

        return granted.Contains(appCode) || granted.Contains("ALL")
            ? (true, null)
            : (false, $"Tài khoản không có quyền truy cập ứng dụng {appCode}.");
    }

    public static bool IsAdminPrincipal(ClaimsPrincipal? user)
    {
        if (user?.Identity?.IsAuthenticated != true) return false;
        var email = user.FindFirstValue(ClaimTypes.Email)
                    ?? user.FindFirstValue("email")
                    ?? user.Identity?.Name;
        if (IsGlobalAdminEmail(email)) return true;

        var roles = ExtractRoles(user);
        return roles.Any(r =>
            r.Equals("Admin", StringComparison.OrdinalIgnoreCase) ||
            r.Equals("SuperAdmin", StringComparison.OrdinalIgnoreCase) ||
            r.Equals("SystemAdmin", StringComparison.OrdinalIgnoreCase));
    }

    public static List<string> ExtractRoles(ClaimsPrincipal? user)
    {
        if (user is null) return [];
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in user.Claims)
        {
            if (c.Type == ClaimTypes.Role || c.Type.Equals("role", StringComparison.OrdinalIgnoreCase) || c.Type.Equals("roles", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var part in (c.Value ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    set.Add(part);
            }
        }
        if (set.Count == 0 && user.Identity?.IsAuthenticated == true)
            set.Add("User");
        return [.. set];
    }

    public static string ExtractEmail(ClaimsPrincipal? user) =>
        (user?.FindFirstValue(ClaimTypes.Email)
         ?? user?.FindFirstValue("email")
         ?? user?.Identity?.Name
         ?? "").Trim().ToLowerInvariant();

    public static EffectiveScreenPermissions EvaluateEffectivePermissions(ClaimsPrincipal? user, ScreenRbacPolicy? policy = null)
    {
        policy ??= GetPolicy();
        var authenticated = user?.Identity?.IsAuthenticated == true;
        var email = ExtractEmail(user);
        var roles = ExtractRoles(user);
        var isAdmin = IsAdminPrincipal(user);

        if (!authenticated)
        {
            return new EffectiveScreenPermissions
            {
                Authenticated = false,
                IsAdmin = false,
                CanManageRbac = false,
                StrictMode = policy.StrictMode,
                PolicyVersion = policy.Version
            };
        }

        if (isAdmin)
        {
            return new EffectiveScreenPermissions
            {
                Authenticated = true,
                IsAdmin = true,
                CanManageRbac = true,
                AllowAll = true,
                Email = email,
                Roles = roles,
                StrictMode = policy.StrictMode,
                PolicyVersion = policy.Version,
                Actions = ["view", "create", "edit", "delete", "approve", "export", "manage_rbac"],
                AllowedGroups = ["*"],
                AllowedPaths = ["*"]
            };
        }

        var matchedGrants = new List<RoleScreenGrant>();
        foreach (var role in roles)
        {
            if (policy.RoleGrants.TryGetValue(role, out var g))
                matchedGrants.Add(g);
        }
        if (matchedGrants.Count == 0 && policy.RoleGrants.TryGetValue("User", out var fallbackGrant))
            matchedGrants.Add(fallbackGrant);

        var allowAll = matchedGrants.Any(g => g.AllowAll);
        var allowedGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var deniedGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allowedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var deniedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var actions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Union of granted permissions across roles; category is denied only if ALL matched roles deny it
        HashSet<string>? deniedCategories = null;
        foreach (var g in matchedGrants)
        {
            foreach (var x in g.AllowedGroups ?? []) allowedGroups.Add(x);
            foreach (var x in g.DeniedGroups ?? []) deniedGroups.Add(x);
            foreach (var x in g.AllowedPaths ?? []) allowedPaths.Add(NormalizePath(x));
            foreach (var x in g.DeniedPaths ?? []) deniedPaths.Add(NormalizePath(x));
            foreach (var x in g.Actions ?? []) actions.Add(x);

            var cats = new HashSet<string>(g.DeniedCategories ?? [], StringComparer.OrdinalIgnoreCase);
            if (deniedCategories is null) deniedCategories = cats;
            else deniedCategories.IntersectWith(cats);
        }
        deniedCategories ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (actions.Count == 0) actions.Add("view");

        // Apply per-user override (highest precedence)
        if (!string.IsNullOrWhiteSpace(email) && policy.UserOverrides.TryGetValue(email, out var uo))
        {
            if (uo.AllowAll) allowAll = true;
            foreach (var x in uo.AllowedGroups ?? []) { allowedGroups.Add(x); deniedGroups.Remove(x); }
            foreach (var x in uo.DeniedGroups ?? []) { deniedGroups.Add(x); allowedGroups.Remove(x); }
            foreach (var x in uo.AllowedPaths ?? []) { var np = NormalizePath(x); allowedPaths.Add(np); deniedPaths.Remove(np); }
            foreach (var x in uo.DeniedPaths ?? []) { var np = NormalizePath(x); deniedPaths.Add(np); allowedPaths.Remove(np); }
            foreach (var x in uo.Actions ?? []) actions.Add(x);
            foreach (var c in uo.DeniedCategories ?? []) deniedCategories.Add(c);
        }

        // Explicit group/path allow removes conflicting category denial for that group/path
        return new EffectiveScreenPermissions
        {
            Authenticated = true,
            IsAdmin = false,
            CanManageRbac = false,
            AllowAll = allowAll,
            Email = email,
            Roles = roles,
            StrictMode = policy.StrictMode,
            PolicyVersion = policy.Version,
            Actions = [.. actions],
            AllowedGroups = [.. allowedGroups],
            DeniedGroups = [.. deniedGroups],
            AllowedPaths = [.. allowedPaths],
            DeniedPaths = [.. deniedPaths],
            DeniedCategories = [.. deniedCategories]
        };
    }

    public static ClaimsPrincipal? TryBuildPrincipalFromJwt(string? jwt)
    {
        if (string.IsNullOrWhiteSpace(jwt)) return null;
        try
        {
            var parts = jwt.Split('.');
            if (parts.Length < 2) return null;
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            switch (payload.Length % 4)
            {
                case 2: payload += "=="; break;
                case 3: payload += "="; break;
            }
            var bytes = Convert.FromBase64String(payload);
            using var doc = JsonDocument.Parse(bytes);
            var root = doc.RootElement;
            var claims = new List<Claim>();

            void AddStr(string prop, string claimType)
            {
                if (root.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString()))
                    claims.Add(new Claim(claimType, el.GetString()!));
            }
            AddStr("sub", ClaimTypes.NameIdentifier);
            AddStr("email", ClaimTypes.Email);
            AddStr("email", "email");
            AddStr("name", ClaimTypes.Name);

            if (root.TryGetProperty("app_access", out var aaEl))
            {
                if (aaEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(aaEl.GetString()))
                {
                    foreach (var part in aaEl.GetString()!.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        claims.Add(new Claim(AppAccessClaim, part));
                }
                else if (aaEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in aaEl.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                            claims.Add(new Claim(AppAccessClaim, item.GetString()!));
                    }
                }
            }

            foreach (var roleProp in new[] { "role", "roles", ClaimTypes.Role })
            {
                if (!root.TryGetProperty(roleProp, out var rEl)) continue;
                if (rEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(rEl.GetString()))
                    claims.Add(new Claim(ClaimTypes.Role, rEl.GetString()!));
                else if (rEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in rEl.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                            claims.Add(new Claim(ClaimTypes.Role, item.GetString()!));
                    }
                }
            }

            if (claims.Count == 0) return null;
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "JwtPreCheck"));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Kiểm tra nhanh ở tầng API Middleware (hard 403): chặn user thường gọi thẳng API thuộc nhóm báo cáo/quản trị khi bị cấm.
    /// Lưu ý: nếu token giả mạo khai báo Admin thì vẫn đi qua JwtBearer và bị từ chối 401 (defense-in-depth).
    /// </summary>
    public static (bool Allowed, string? Reason) CheckApiRequestAllowed(HttpContext ctx, string? rawJwt = null)
    {
        var principal = ctx.User?.Identity?.IsAuthenticated == true
            ? ctx.User
            : TryBuildPrincipalFromJwt(rawJwt);
        if (principal?.Identity?.IsAuthenticated != true)
            return (true, null); // Để [Authorize] / auth pipeline xử lý 401

        var path = (ctx.Request.Path.Value ?? "").ToLowerInvariant();
        if (!path.StartsWith("/api/")) return (true, null);

        // Luôn miễn trừ các endpoint hạ tầng dùng chung (auth, rbac/my-permissions, copilot, i18n, health, notifications, integrations)
        if (path.StartsWith("/api/auth/") ||
            path.StartsWith("/api/v1/rbac/my-permissions") ||
            path.StartsWith("/api/v1/rbac/check") ||
            path.StartsWith("/api/v1/i18n") ||
            path.StartsWith("/api/v1/system/config") ||
            path.StartsWith("/api/v1/system/notifications") ||
            path.StartsWith("/api/v1/health") ||
            path.StartsWith("/api/v1/consent") ||
            path.StartsWith("/api/whoami") ||
            path.StartsWith("/api/info"))
        {
            return (true, null);
        }

        // AppCode isolation: token phải chứa quyền của đúng ứng dụng này (Admin luôn được qua).
        var (appOk, appReason) = CheckAppAccess(principal);
        if (!appOk) return (false, appReason);

        var policy = GetPolicy();
        if (!policy.StrictMode) return (true, null);

        var eff = EvaluateEffectivePermissions(principal, policy);
        if (eff.IsAdmin || eff.AllowAll) return (true, null);

        // 1. Kiểm tra danh sách đường dẫn bị chặn tường minh
        foreach (var dp in eff.DeniedPaths)
        {
            if (dp.Length > 1 && path.StartsWith(dp, StringComparison.OrdinalIgnoreCase))
                return (false, $"Đường dẫn {dp} đã bị thu hồi quyền truy cập cho vai trò của bạn.");
        }

        // 2. Nếu là nhóm API Báo cáo (/api/reports, /api/v1/reports, /api/eqr/reports, /api/bi, fraud-bi)
        var isReportApi = path.StartsWith("/api/reports") ||
                          path.StartsWith("/api/v1/reports") ||
                          path.StartsWith("/api/eqr/reports") ||
                          path.StartsWith("/api/v1/bi") ||
                          path.StartsWith("/api/bi/") ||
                          path.StartsWith("/api/v1/stamp-pro/bi") ||
                          path.StartsWith("/api/v1/stamp-pro/fraud-alerts");
        if (isReportApi)
        {
            var explicitlyGranted = eff.AllowedGroups.Any(g => MatchesAny(g, ReportKeywords)) ||
                                    eff.AllowedPaths.Any(p => MatchesAny(p, ReportKeywords));
            if (!explicitlyGranted && eff.DeniedCategories.Contains("reports", StringComparer.OrdinalIgnoreCase))
                return (false, "Vai trò hiện tại không có quyền truy cập nhóm Báo cáo quản trị.");
        }

        // 3. Nếu là nhóm API Quản trị hệ thống / Nhật ký kiểm toán
        var isAdminApi = path.StartsWith("/api/v1/audit") ||
                         path.StartsWith("/api/audit") ||
                         path.StartsWith("/api/v1/security") ||
                         path.StartsWith("/api/v1/admin");
        if (isAdminApi)
        {
            var explicitlyGranted = eff.AllowedGroups.Any(g => MatchesAny(g, AdminSystemKeywords)) ||
                                    eff.AllowedPaths.Any(p => MatchesAny(p, AdminSystemKeywords));
            if (!explicitlyGranted && eff.DeniedCategories.Contains("admin_system", StringComparer.OrdinalIgnoreCase))
                return (false, "Vai trò hiện tại không có quyền truy cập nhóm Quản trị & An ninh hệ thống.");
        }

        // 4. Nếu là nhóm API Tài chính, Công nợ, Hóa đơn
        var isFinanceApi = path.StartsWith("/api/v1/finance") ||
                             path.StartsWith("/api/finance") ||
                             path.StartsWith("/api/v1/payment") ||
                             path.StartsWith("/api/payment") ||
                             path.StartsWith("/api/v1/invoice") ||
                             path.StartsWith("/api/invoices") ||
                             path.StartsWith("/api/v1/accounting");
        if (isFinanceApi)
        {
            var explicitlyGranted = eff.AllowedGroups.Any(g => MatchesAny(g, FinanceKeywords)) ||
                                    eff.AllowedPaths.Any(p => MatchesAny(p, FinanceKeywords));
            if (!explicitlyGranted && eff.DeniedCategories.Contains("finance", StringComparer.OrdinalIgnoreCase))
                return (false, "Vai trò hiện tại không có quyền truy cập nhóm Tài chính / Hóa đơn.");
        }

        // 5. Nếu là nhóm API Danh mục Master
        var isMasterApi = path.StartsWith("/api/v1/catalog/mst_") ||
                            path.StartsWith("/api/v1/masters") ||
                            path.StartsWith("/api/masters");
        if (isMasterApi)
        {
            var explicitlyGranted = eff.AllowedGroups.Any(g => MatchesAny(g, MasterKeywords)) ||
                                    eff.AllowedPaths.Any(p => MatchesAny(p, MasterKeywords));
            if (!explicitlyGranted && eff.DeniedCategories.Contains("masters", StringComparer.OrdinalIgnoreCase))
                return (false, "Vai trò hiện tại không có quyền truy cập nhóm Danh mục dùng chung.");
        }

        // 6. Chặn hành động ghi/xóa nếu vai trò là chỉ xem (Viewer không có create/edit/delete)
        var method = ctx.Request.Method;
        if (HttpMethods.IsDelete(method) && !eff.Actions.Contains("delete", StringComparer.OrdinalIgnoreCase) && !eff.Actions.Contains("edit", StringComparer.OrdinalIgnoreCase))
        {
            // Chỉ chặn DELETE khi vai trò rõ ràng là Read-Only (chỉ có "view")
            if (eff.Actions.Count == 1 && eff.Actions[0].Equals("view", StringComparison.OrdinalIgnoreCase))
                return (false, "Tài khoản ở chế độ Chỉ xem (Read-only), không được phép xóa dữ liệu.");
        }

        return (true, null);
    }

    public static bool IsScreenAllowed(EffectiveScreenPermissions eff, string? groupId, string? groupLabel, string? path, string? screenLabel)
    {
        if (!eff.Authenticated) return false;
        if (eff.IsAdmin || eff.AllowAll) return true;

        var normPath = NormalizePath(path ?? "");
        var gId = (groupId ?? "").Trim();
        var gLabel = (groupLabel ?? "").Trim();
        var sLabel = (screenLabel ?? "").Trim();

        // Explicit denials win first
        if (!string.IsNullOrEmpty(normPath) && eff.DeniedPaths.Any(dp => PathMatches(normPath, dp)))
            return false;
        if (!string.IsNullOrEmpty(gId) && eff.DeniedGroups.Contains(gId, StringComparer.OrdinalIgnoreCase))
            return false;

        // Explicit grants override default category restrictions
        if (!string.IsNullOrEmpty(normPath) && eff.AllowedPaths.Any(ap => PathMatches(normPath, ap)))
            return true;
        if (!string.IsNullOrEmpty(gId) && eff.AllowedGroups.Contains(gId, StringComparer.OrdinalIgnoreCase))
            return true;

        // Overview / Home route is always allowed for authenticated users
        if (normPath == "/" || normPath == "" || normPath == "/dashboard")
            return true;

        if (!eff.StrictMode) return true;

        // Default category checks when strictMode = true
        var combined = $"{gId} {gLabel} {normPath} {sLabel}".ToLowerInvariant();
        if (eff.DeniedCategories.Contains("reports", StringComparer.OrdinalIgnoreCase) && MatchesAny(combined, ReportKeywords))
            return false;
        if (eff.DeniedCategories.Contains("admin_system", StringComparer.OrdinalIgnoreCase) && MatchesAny(combined, AdminSystemKeywords))
            return false;
        if (eff.DeniedCategories.Contains("finance", StringComparer.OrdinalIgnoreCase) && MatchesAny(combined, FinanceKeywords))
            return false;
        if (eff.DeniedCategories.Contains("masters", StringComparer.OrdinalIgnoreCase) && MatchesAny(combined, MasterKeywords))
            return false;

        return true;
    }

    private static bool MatchesAny(string text, string[] keywords)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var lower = text.ToLowerInvariant();
        foreach (var k in keywords)
        {
            if (lower.Contains(k, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static string NormalizePath(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "/";
        var clean = raw.Trim();
        var qIdx = clean.IndexOf('?');
        if (qIdx >= 0) clean = clean[..qIdx];
        clean = clean.TrimEnd('/');
        return string.IsNullOrEmpty(clean) ? "/" : clean.ToLowerInvariant();
    }

    private static bool PathMatches(string actual, string rule)
    {
        var r = NormalizePath(rule);
        if (r == "*") return true;
        if (r == "/") return actual == "/";
        return actual.Equals(r, StringComparison.OrdinalIgnoreCase) ||
               actual.StartsWith(r + "/", StringComparison.OrdinalIgnoreCase);
    }

    public static IEndpointRouteBuilder MapVinaScreenRbacEndpoints(this IEndpointRouteBuilder app)
    {
        if (!MappedApps.TryAdd(app, new object()))
            return app;

        if (string.IsNullOrWhiteSpace(DefaultAppCode))
            DefaultAppCode = app.ServiceProvider.GetService<VinaCoreOptions>()?.SystemCode;
        var optConn = app.ServiceProvider.GetService<VinaCoreOptions>()?.ConnectionString;
        if (string.IsNullOrWhiteSpace(_postgresConnectionString) && VinaDbUtil.IsPostgreSql(optConn))
            _postgresConnectionString = optConn;

        var g = app.MapGroup("/api/v1/rbac");

        // 1. Lấy tập quyền hiệu lực của user hiện tại (dùng cho VinaSkyTopbar lọc menu & chặn 403 URL)
        g.MapGet("/my-permissions", (HttpContext ctx) =>
        {
            var policy = GetPolicy();
            var eff = EvaluateEffectivePermissions(ctx.User, policy);
            eff.AppCode = ResolveAppCode();
            eff.AppAllowed = CheckAppAccess(ctx.User).Allowed;
            eff.AppAccess = ctx.User?.FindAll(AppAccessClaim)
                .Select(c => NormalizeAppCode(c.Value))
                .Where(v => v.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList() ?? [];
            return Results.Ok(eff);
        }).AllowAnonymous();

        // 2. Kiểm tra quyền 1 màn hình cụ thể (trả 200 nếu được phép, 403 nếu bị chặn)
        g.MapPost("/check", (HttpContext ctx, ScreenCheckReq? req) =>
        {
            if (ctx.User?.Identity?.IsAuthenticated != true)
                return Results.Unauthorized();
            var eff = EvaluateEffectivePermissions(ctx.User);
            var ok = IsScreenAllowed(eff, req?.GroupId, req?.GroupLabel, req?.Path, req?.ScreenLabel);
            if (!ok)
            {
                return Results.Json(new
                {
                    allowed = false,
                    error = "FORBIDDEN_SCREEN",
                    message = "Bạn không có quyền truy cập màn hình này. Vui lòng liên hệ Quản trị viên để được cấp quyền trong Ma trận Phân quyền.",
                    roles = eff.Roles
                }, statusCode: StatusCodes.Status403Forbidden);
            }
            return Results.Ok(new { allowed = true, roles = eff.Roles, actions = eff.Actions });
        });

        // 3. Admin xem toàn bộ Ma trận Phân quyền Nhóm màn hình & Màn hình của app
        g.MapGet("/screen-matrix", (HttpContext ctx) =>
        {
            if (ctx.User?.Identity?.IsAuthenticated != true)
                return Results.Unauthorized();
            if (!IsAdminPrincipal(ctx.User))
                return Results.Json(new { error = "FORBIDDEN", message = "Chỉ Quản trị viên (Admin / SuperAdmin) mới được cấu hình Ma trận Phân quyền màn hình." }, statusCode: StatusCodes.Status403Forbidden);

            var policy = GetPolicy();
            return Results.Ok(new
            {
                ok = true,
                policy,
                miniRbacUrl = (Environment.GetEnvironmentVariable("MINIRBAC_ORIGIN") ?? "https://minirbac-0tip.onrender.com").TrimEnd('/'),
                categories = new object[]
                {
                    new { id = "reports", label = "Báo cáo & Thống kê (BI / Rpt)" },
                    new { id = "finance", label = "Tài chính, Kế toán, Công nợ & Hóa đơn" },
                    new { id = "masters", label = "Danh mục dùng chung (Master Data)" },
                    new { id = "admin_system", label = "Quản trị hệ thống, An ninh & Nhật ký" }
                }
            });
        });

        // 4. Admin lưu Ma trận Phân quyền Nhóm màn hình & Màn hình (hiệu lực ngay lập tức)
        g.MapPut("/screen-matrix", (HttpContext ctx, ScreenRbacPolicy? dto) =>
        {
            if (ctx.User?.Identity?.IsAuthenticated != true)
                return Results.Unauthorized();
            if (!IsAdminPrincipal(ctx.User))
                return Results.Json(new { error = "FORBIDDEN", message = "Chỉ Quản trị viên (Admin / SuperAdmin) mới được lưu phân quyền." }, statusCode: StatusCodes.Status403Forbidden);
            if (dto is null)
                return Results.BadRequest(new { error = "Dữ liệu phân quyền không hợp lệ." });

            var saved = SavePolicy(dto, ExtractEmail(ctx.User));
            return Results.Ok(new { ok = true, policy = saved });
        });

        // 5. Tự động đăng ký danh sách Nhóm màn hình & Màn hình thực tế từ VinaSkyTopbar (chỉ Admin)
        g.MapPost("/register-screens", (HttpContext ctx, RegisterScreensReq? req) =>
        {
            if (ctx.User?.Identity?.IsAuthenticated != true)
                return Results.Unauthorized();
            if (!IsAdminPrincipal(ctx.User))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (req?.Groups is null || req.Groups.Count == 0)
                return Results.Ok(new { ok = true, count = 0 });

            var cur = GetPolicy();
            cur.RegisteredGroups = req.Groups;
            var saved = SavePolicy(cur, ExtractEmail(ctx.User));
            return Results.Ok(new { ok = true, count = saved.RegisteredGroups.Count });
        });

        return app;
    }
}

public sealed class ScreenRbacPolicy
{
    public int Version { get; set; } = 1;
    public bool StrictMode { get; set; } = true;
    public string UpdatedBy { get; set; } = "";
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public Dictionary<string, RoleScreenGrant> RoleGrants { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, RoleScreenGrant> UserOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<RegisteredScreenGroup> RegisteredGroups { get; set; } = [];
}

public sealed class RoleScreenGrant
{
    public string DisplayName { get; set; } = "";
    public bool AllowAll { get; set; }
    public List<string> AllowedGroups { get; set; } = [];
    public List<string> DeniedGroups { get; set; } = [];
    public List<string> AllowedPaths { get; set; } = [];
    public List<string> DeniedPaths { get; set; } = [];
    public List<string> DeniedCategories { get; set; } = [];
    public List<string> Actions { get; set; } = ["view"];
}

public sealed class RegisteredScreenGroup
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public List<RegisteredScreenItem> Items { get; set; } = [];
}

public sealed class RegisteredScreenItem
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string Path { get; set; } = "";
}

public sealed class RegisterScreensReq
{
    public List<RegisteredScreenGroup> Groups { get; set; } = [];
}

public sealed class ScreenCheckReq
{
    public string? GroupId { get; set; }
    public string? GroupLabel { get; set; }
    public string? Path { get; set; }
    public string? ScreenLabel { get; set; }
}

public sealed class EffectiveScreenPermissions
{
    public bool Authenticated { get; set; }
    public bool IsAdmin { get; set; }
    public bool CanManageRbac { get; set; }
    public bool AllowAll { get; set; }
    public bool StrictMode { get; set; } = true;
    public int PolicyVersion { get; set; } = 1;
    public string AppCode { get; set; } = "";
    public bool AppAllowed { get; set; } = true;
    public List<string> AppAccess { get; set; } = [];
    public string Email { get; set; } = "";
    public List<string> Roles { get; set; } = [];
    public List<string> Actions { get; set; } = [];
    public List<string> AllowedGroups { get; set; } = [];
    public List<string> DeniedGroups { get; set; } = [];
    public List<string> AllowedPaths { get; set; } = [];
    public List<string> DeniedPaths { get; set; } = [];
    public List<string> DeniedCategories { get; set; } = [];
}
