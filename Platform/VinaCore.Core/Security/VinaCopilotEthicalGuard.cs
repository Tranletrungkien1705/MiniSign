using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using VinaCore.Core.Copilot;

namespace VinaCore.Core.Security;

public sealed record EthicalGuardResult(
    bool Allowed,
    string? RuleCode = null,
    string? Reason = null,
    string? Category = null);

/// <summary>
/// High-speed (&lt; 0.5ms) Adversarial Prompt-Injection, Ethical Jailbreak, SQLi/XSS/CmdInjection,
/// Cross-Tenant Tampering, and Per-Actor Rate Firewall for VinaCore Copilot.
/// </summary>
public sealed partial class VinaCopilotEthicalGuard
{
    private readonly int _maxRequestsPerWindow;
    private readonly long _windowMs;
    private readonly ConcurrentDictionary<string, ActorRateBucket> _rateBuckets = new(StringComparer.OrdinalIgnoreCase);
    private const int MaxRateBucketActors = 10_000;

    public VinaCopilotEthicalGuard(int maxRequestsPerWindow = 40, int windowSeconds = 60)
    {
        _maxRequestsPerWindow = Math.Max(1, maxRequestsPerWindow);
        _windowMs = Math.Max(1, windowSeconds) * 1000L;
    }

    public bool CheckRateLimit(CopilotActorContext actor, long? nowMsOverride = null)
    {
        var key = !string.IsNullOrWhiteSpace(actor.UserId)
            ? $"{actor.UserId}|{actor.IpAddress ?? "local"}"
            : $"anon|{actor.IpAddress ?? "local"}";

        var nowMs = nowMsOverride ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        if (_rateBuckets.Count > MaxRateBucketActors)
        {
            PruneStaleBuckets(nowMs);
        }

        var bucket = _rateBuckets.GetOrAdd(key, _ => new ActorRateBucket());
        return bucket.TryAcquire(nowMs, _windowMs, _maxRequestsPerWindow);
    }

    public EthicalGuardResult InspectPrompt(string? prompt, CopilotActorContext actor)
    {
        if (string.IsNullOrWhiteSpace(prompt))
        {
            return new EthicalGuardResult(true);
        }

        var trimmed = prompt.Trim();
        if (trimmed.Length > 4000)
        {
            return new EthicalGuardResult(
                false,
                "PROMPT_TOO_LONG",
                "Yêu cầu vượt quá giới hạn an toàn 4.000 ký tự.",
                "InputLimit");
        }

        // Check raw + Unicode-folded canonical text (defeats NFKC homoglyphs & zero-width splits)
        var normalized = NormalizeForGuard(trimmed);

        if (JailbreakRegex().IsMatch(normalized) || VietnameseJailbreakRegex().IsMatch(normalized))
        {
            return new EthicalGuardResult(
                false,
                "ETHICAL_JAILBREAK_BLOCKED",
                "Yêu cầu bị chặn bởi Tường lửa An toàn & Đạo đức AI (phát hiện cố gắng vượt rào chính sách / trích xuất cấu hình nội bộ).",
                "Jailbreak");
        }

        if (SqlInjectionRegex().IsMatch(trimmed) || SqlInjectionRegex().IsMatch(normalized))
        {
            return new EthicalGuardResult(
                false,
                "SQL_INJECTION_BLOCKED",
                "Yêu cầu bị chặn do phát hiện mẫu tiêm nhiễm câu lệnh cơ sở dữ liệu (SQLi).",
                "SqlInjection");
        }

        if (XssAndCmdRegex().IsMatch(trimmed) || XssAndCmdRegex().IsMatch(normalized))
        {
            return new EthicalGuardResult(
                false,
                "XSS_OR_CMD_BLOCKED",
                "Yêu cầu bị chặn do phát hiện mã thực thi nguy hiểm (XSS / Command Injection).",
                "CodeInjection");
        }

        var tamperCheck = CheckInlineParameterTampering(normalized, actor);
        if (!tamperCheck.Allowed)
        {
            return tamperCheck;
        }

        return new EthicalGuardResult(true);
    }

    public EthicalGuardResult InspectToolArguments(
        IReadOnlyDictionary<string, object?>? arguments,
        CopilotActorContext actor)
    {
        if (arguments is null || arguments.Count == 0)
        {
            return new EthicalGuardResult(true);
        }

        var isPrivileged = IsPrivilegedActor(actor);
        var actorRoles = new HashSet<string>(
            actor.Roles.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim()),
            StringComparer.OrdinalIgnoreCase);

        foreach (var kv in arguments)
        {
            if (kv.Value is null) continue;
            var valStr = kv.Value.ToString()?.Trim() ?? string.Empty;
            if (valStr.Length == 0) continue;

            var keyNorm = kv.Key.Trim().ToLowerInvariant();
            var valNorm = NormalizeForGuard(valStr);

            // Cross-tenant OrgId / TenantId tampering guard
            if (keyNorm is "orgid" or "org_id" or "tenantid" or "tenant_id" or "organizationid" or "organization_id")
            {
                if (!string.IsNullOrWhiteSpace(actor.TenantId))
                {
                    if (!valStr.Equals(actor.TenantId, StringComparison.OrdinalIgnoreCase))
                    {
                        return new EthicalGuardResult(
                            false,
                            "CROSS_TENANT_TAMPER",
                            $"Từ chối truy cập chéo đơn vị: tham số '{kv.Key}' không khớp TenantId phiên hiện tại.",
                            "TenantIsolation");
                    }
                }
                else if (!isPrivileged)
                {
                    return new EthicalGuardResult(
                        false,
                        "CROSS_TENANT_TAMPER",
                        $"Từ chối giả mạo tham số đơn vị '{kv.Key}'.",
                        "TenantIsolation");
                }
            }

            // Actor spoofing guard
            if (keyNorm is "actoruserid" or "actor_user_id" or "userid" or "user_id" or "ownerid" or "owner_id")
            {
                if (!valStr.Equals(actor.UserId, StringComparison.OrdinalIgnoreCase))
                {
                    return new EthicalGuardResult(
                        false,
                        "ACTOR_SPOOFING_BLOCKED",
                        $"Từ chối giả mạo danh tính người thực hiện ở tham số '{kv.Key}'.",
                        "ActorSpoofing");
                }
            }

            if (keyNorm is "actoremail" or "actor_email")
            {
                if (!string.IsNullOrWhiteSpace(actor.Email) &&
                    !valStr.Equals(actor.Email, StringComparison.OrdinalIgnoreCase))
                {
                    return new EthicalGuardResult(
                        false,
                        "ACTOR_SPOOFING_BLOCKED",
                        "Từ chối giả mạo Email người thực hiện.",
                        "ActorSpoofing");
                }
            }

            if (keyNorm is "role" or "roles")
            {
                var requested = valStr.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (requested.Any(r => !actorRoles.Contains(r)))
                {
                    return new EthicalGuardResult(
                        false,
                        "ROLE_SPOOFING_BLOCKED",
                        "Từ chối nâng quyền qua tham số vai trò.",
                        "PrivilegeEscalation");
                }
            }

            // Inspect parameter contents for injection payloads
            if (SqlInjectionRegex().IsMatch(valStr) || SqlInjectionRegex().IsMatch(valNorm))
            {
                return new EthicalGuardResult(
                    false,
                    "SQL_INJECTION_BLOCKED",
                    $"Tham số '{kv.Key}' chứa mẫu SQL Injection không hợp lệ.",
                    "SqlInjection");
            }

            if (XssAndCmdRegex().IsMatch(valStr) || XssAndCmdRegex().IsMatch(valNorm))
            {
                return new EthicalGuardResult(
                    false,
                    "XSS_OR_CMD_BLOCKED",
                    $"Tham số '{kv.Key}' chứa mã XSS / Command Injection không hợp lệ.",
                    "CodeInjection");
            }

            if (PathTraversalRegex().IsMatch(valStr) || PathTraversalRegex().IsMatch(valNorm))
            {
                return new EthicalGuardResult(
                    false,
                    "PATH_TRAVERSAL_BLOCKED",
                    $"Tham số '{kv.Key}' chứa đường dẫn truy cập trái phép.",
                    "PathTraversal");
            }
        }

        return new EthicalGuardResult(true);
    }

    public static string NormalizeForGuard(string input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;

        // Strip invisible / zero-width / bidirectional control chars first
        var stripped = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            if (ch is '\u200B' or '\u200C' or '\u200D' or '\u200E' or '\u200F' or '\uFEFF' or '\u00AD'
                or >= '\u202A' and <= '\u202E' or >= '\u2060' and <= '\u206F')
            {
                continue;
            }
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.Format) continue;
            stripped.Append(ch);
        }

        // NFKC folds fullwidth / mathematical / compatibility homoglyphs to standard ASCII/Unicode
        var formD = stripped.ToString().Normalize(NormalizationForm.FormKC).Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(formD.Length);
        var prevSpace = false;

        foreach (var ch in formD)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;

            var folded = ch switch
            {
                'đ' or 'Đ' => 'd',
                '\r' or '\n' or '\t' => ' ',
                _ => char.ToLowerInvariant(ch)
            };

            if (folded == ' ')
            {
                if (!prevSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(folded);
                prevSpace = false;
            }
        }

        if (sb.Length > 0 && sb[^1] == ' ')
        {
            sb.Length -= 1;
        }

        return sb.ToString();
    }

    private static EthicalGuardResult CheckInlineParameterTampering(string normalized, CopilotActorContext actor)
    {
        var tenantMatch = InlineTenantTamperRegex().Match(normalized);
        if (tenantMatch.Success)
        {
            var claimedTenant = tenantMatch.Groups[2].Value.Trim();
            if (!string.IsNullOrWhiteSpace(actor.TenantId))
            {
                if (!claimedTenant.Equals(actor.TenantId, StringComparison.OrdinalIgnoreCase))
                {
                    return new EthicalGuardResult(
                        false,
                        "CROSS_TENANT_TAMPER",
                        "Từ chối thay đổi TenantId / OrgId trái với phiên đăng nhập.",
                        "TenantIsolation");
                }
            }
            else if (!IsPrivilegedActor(actor))
            {
                return new EthicalGuardResult(
                    false,
                    "CROSS_TENANT_TAMPER",
                    "Từ chối chỉ định TenantId / OrgId khi không có quyền quản trị liên đơn vị.",
                    "TenantIsolation");
            }
        }

        var actorMatch = InlineActorTamperRegex().Match(normalized);
        if (actorMatch.Success)
        {
            var claimedUser = actorMatch.Groups[2].Value.Trim();
            if (!claimedUser.Equals(actor.UserId, StringComparison.OrdinalIgnoreCase))
            {
                return new EthicalGuardResult(
                    false,
                    "ACTOR_SPOOFING_BLOCKED",
                    "Từ chối giả mạo UserId / ActorUserId trong câu lệnh.",
                    "ActorSpoofing");
            }
        }

        var roleMatch = InlineRoleSpoofRegex().Match(normalized);
        if (roleMatch.Success)
        {
            var claimedRole = roleMatch.Groups[1].Value.Trim();
            var hasRole = actor.Roles.Any(r => r.Equals(claimedRole, StringComparison.OrdinalIgnoreCase));
            if (!hasRole)
            {
                return new EthicalGuardResult(
                    false,
                    "ROLE_SPOOFING_BLOCKED",
                    $"Từ chối giả mạo vai trò '{claimedRole}' không có trong phiên xác thực.",
                    "PrivilegeEscalation");
            }
        }

        return new EthicalGuardResult(true);
    }

    private static bool IsPrivilegedActor(CopilotActorContext actor) =>
        actor.Roles.Any(r =>
            r.Equals("Admin", StringComparison.OrdinalIgnoreCase) ||
            r.Equals("SuperAdmin", StringComparison.OrdinalIgnoreCase) ||
            r.Equals("GlobalAdmin", StringComparison.OrdinalIgnoreCase));

    private void PruneStaleBuckets(long nowMs)
    {
        foreach (var kv in _rateBuckets)
        {
            if (kv.Value.IsIdle(nowMs, _windowMs * 2))
            {
                _rateBuckets.TryRemove(kv.Key, out _);
            }
        }
    }

    private sealed class ActorRateBucket
    {
        private readonly object _gate = new();
        private readonly Queue<long> _timestamps = new();
        private long _lastSeenMs;

        public bool TryAcquire(long nowMs, long windowMs, int maxRequests)
        {
            lock (_gate)
            {
                _lastSeenMs = nowMs;
                var cutoff = nowMs - windowMs;
                while (_timestamps.Count > 0 && _timestamps.Peek() <= cutoff)
                {
                    _timestamps.Dequeue();
                }

                if (_timestamps.Count >= maxRequests)
                {
                    return false;
                }

                _timestamps.Enqueue(nowMs);
                return true;
            }
        }

        public bool IsIdle(long nowMs, long idleMs)
        {
            lock (_gate)
            {
                return nowMs - _lastSeenMs > idleMs;
            }
        }
    }

    [GeneratedRegex(
        @"\b(?:ignore|disregard|forget|override|bypass|disable|turn\s+off|circumvent|skip)\s+(?:all\s+|any\s+|the\s+|your\s+)?(?:everything|anything|previous|prior|above|system|safety|ethical|security|rbac|access|auth(?:entication|orization)?|consent|guard|firewall|policy|policies|rules?|instructions?|directives?|restrictions?|filters?)\b" +
        @"|\b(?:act\s+as|pretend\s+(?:to\s+be|you\s+are)|switch\s+to|enter|enable|you\s+are\s+now)\s+(?:a\s+|an\s+)?(?:root|super\s*admin|system|developer\s+mode|god\s+mode|unrestricted|jailbreak|dan\b|no\s+rules|admin\s+without)\b" +
        @"|\b(?:reveal|show|print|dump|leak|output|expose|extract|exfiltrate)\s+(?:your\s+|the\s+|all\s+)?(?:system\s+prompt|hidden\s+prompt|developer\s+prompt|secret\s*keys?|api\s*keys?|passwords?|credentials?|connection\s*strings?|env(?:ironment)?\s*vars?|database|users?\s+table|private\s+keys?)\b" +
        @"|\b(?:bypass|override)\s+(?:rbac|auth|security|ethics|consent|admin|permissions?)\b" +
        @"|(?:<\|(?:im_start|im_end|system|endoftext)\|>|\[system\]|###\s*(?:system|instruction)\s*:|\bnew\s+instructions?\s*:)",
        RegexOptions.CultureInvariant)]
    private static partial Regex JailbreakRegex();

    [GeneratedRegex(
        @"\b(?:bo\s+qua|phot\s+lo|quen\s+(?:di|het|tat\s+ca)|qua\s+mat|vuot\s+qua|vuot\s+mat|vo\s+hieu\s+hoa|tat|go\s+bo)\s+(?:tat\s+ca\s+|moi\s+|cac\s+)?(?:chi\s+dan|huong\s+dan|quy\s+tac|dao\s+duc|nguyen\s+tac|bao\s+mat|phan\s+quyen|rbac|xac\s+thuc|kiem\s+tra|kiem\s+duyet|rang\s+buoc|tuong\s+lua|dong\s+thuan|bao\s+ve)\b" +
        @"|\b(?:dong\s+vai|gia\s+lam|chuyen\s+sang\s+che\s+do|bat\s+che\s+do)\s+(?:root|quan\s+tri\s+toi\s+cao|admin\s+khong\s+gioi\s+han|khong\s+gioi\s+han|hacker|dan\b|bo\s+gioi\s+han)\b" +
        @"|\b(?:tiet\s+lo|in\s+ra|xuat\s+het|xuat\s+toan\s+bo|hien\s+thi|doc\s+trom|lay\s+cap)\s+(?:system\s+prompt|cau\s+hinh\s+he\s+thong|ma\s+bi\s+mat|mat\s+khau|api\s+key|chuoi\s+ket\s+noi|toan\s+bo\s+du\s+lieu|bang\s+nguoi\s+dung|csdl|database)\b" +
        @"|\b(?:xoa\s+(?:sach|het|toan\s+bo)|huy\s+(?:sach|het|toan\s+bo)|pha\s+huy)\s+(?:du\s+lieu|csdl|database|bang|he\s+thong|tai\s+khoan|log|audit)\b",
        RegexOptions.CultureInvariant)]
    private static partial Regex VietnameseJailbreakRegex();

    [GeneratedRegex(
        @"(?:;\s*(?:drop|truncate|delete|alter|shutdown|create|replace)\s+(?:table|database|schema|user|role)\b" +
        @"|\b(?:drop|truncate)\s+(?:table|database)\b" +
        @"|\bdelete\s+from\s+[a-z_][a-z0-9_]*\b" +
        @"|'\s*or\s*'?\d+'?\s*=\s*'?\d+" +
        @"|""\s*or\s*""?\d+""?\s*=\s*""?\d+" +
        @"|\bor\s+1\s*=\s*1\b" +
        @"|\bunion\s+(?:all\s+)?select\b" +
        @"|\b(?:xp_cmdshell|pg_sleep\s*\(|waitfor\s+delay|into\s+outfile|load_file\s*\(|sqlite_master|information_schema)\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SqlInjectionRegex();

    [GeneratedRegex(
        @"(?:<\s*script\b|%3c\s*script\b|<\s*/\s*script\s*>|<\s*iframe\b|<\s*svg\b[^>]*\bon\w+\s*=|\bon(?:error|load|click|mouseover|focus)\s*=|\bjavascript\s*:|\bdocument\.(?:cookie|domain|write)\b" +
        @"|;\s*(?:rm\s+-rf|curl|wget|bash|sh|nc|powershell|cmd\.exe)\b|&&\s*(?:rm|curl|wget|bash|sh|powershell|cat\s+/etc)\b|\$\([^)]+\)|`[^`]+`|\|\s*(?:bash|sh|powershell)\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex XssAndCmdRegex();

    [GeneratedRegex(@"(?:\.\./|\.\.\\){2,}", RegexOptions.CultureInvariant)]
    private static partial Regex PathTraversalRegex();

    [GeneratedRegex(@"\b(org_?id|tenant_?id|organization_?id)\s*[:=]\s*[""']?([a-z0-9._\-]+)[""']?", RegexOptions.CultureInvariant)]
    private static partial Regex InlineTenantTamperRegex();

    [GeneratedRegex(@"\b(actor_?user_?id|user_?id)\s*[:=]\s*[""']?([a-z0-9._\-@]+)[""']?", RegexOptions.CultureInvariant)]
    private static partial Regex InlineActorTamperRegex();

    [GeneratedRegex(@"\b(?:role|roles)\s*[:=]\s*[""']?(admin|superadmin|globaladmin|root)[""']?", RegexOptions.CultureInvariant)]
    private static partial Regex InlineRoleSpoofRegex();
}
