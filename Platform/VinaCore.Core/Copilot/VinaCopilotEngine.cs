using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using VinaCore.Core.Consent;
using VinaCore.Core.Data;
using VinaCore.Core.Security;

namespace VinaCore.Core.Copilot;

/// <summary>
/// Deterministic Vietnamese domain-intent and slot parser so 100% of Copilot tools work with 0 API keys.
/// </summary>
public static partial class VinaVietnameseIntentRouter
{
    public static string Normalize(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        var formD = input.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(formD.Length);
        foreach (var ch in formD)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(ch switch
            {
                'đ' => 'd',
                'Đ' => 'd',
                _ => char.ToLowerInvariant(ch)
            });
        }
        return MultiSpaceRegex().Replace(sb.ToString(), " ").Trim();
    }

    public static IVinaCopilotTool? MatchBestTool(string prompt, IReadOnlyList<IVinaCopilotTool> candidates)
    {
        var norm = Normalize(prompt);
        if (string.IsNullOrEmpty(norm) || candidates.Count == 0) return null;

        IVinaCopilotTool? best = null;
        var bestScore = 0;

        foreach (var tool in candidates)
        {
            var score = 0;

            if (norm.Contains(Normalize(tool.Name.Replace('_', ' ')), StringComparison.Ordinal))
            {
                score += 10;
            }

            foreach (var kw in tool.VietnameseKeywords)
            {
                var nkw = Normalize(kw);
                if (string.IsNullOrEmpty(nkw)) continue;
                if (norm.Contains(nkw, StringComparison.Ordinal))
                {
                    score += nkw.Contains(' ') ? 6 : 3;
                }
            }

            if (score > bestScore)
            {
                bestScore = score;
                best = tool;
            }
        }

        return bestScore > 0 ? best : null;
    }

    public static Dictionary<string, object?> ExtractArguments(string prompt, IVinaCopilotTool tool)
    {
        var args = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["query"] = prompt.Trim()
        };

        var phoneMatch = PhoneRegex().Match(prompt);
        var quantityMatch = QuantityRegex().Match(prompt);
        var codeMatch = CodeRegex().Match(prompt);
        var customerMatch = CustomerNameRegex().Match(prompt);

        foreach (var param in tool.Parameters)
        {
            var pName = param.Name.ToLowerInvariant();
            if (pName is "phone" or "sdt" or "mobile" or "customerphone" && phoneMatch.Success)
            {
                args[param.Name] = phoneMatch.Value;
            }
            else if (pName is "quantity" or "qty" or "soluong" or "count" && quantityMatch.Success &&
                     int.TryParse(quantityMatch.Groups[1].Value, out var qty))
            {
                args[param.Name] = qty;
            }
            else if (pName is "code" or "vin" or "sku" or "ordercode" or "doccode" or "model" && codeMatch.Success)
            {
                args[param.Name] = codeMatch.Value;
            }
            else if (pName is "customername" or "customer" or "tenkhach" or "name" && customerMatch.Success)
            {
                args[param.Name] = customerMatch.Groups[1].Value.Trim();
            }
            else if (pName is "query" or "keyword" or "search" or "prompt")
            {
                args[param.Name] = prompt.Trim();
            }
            else if (pName is "date" or "ngay" or "schedule")
            {
                var norm = Normalize(prompt);
                if (norm.Contains("ngay mai") || norm.Contains("sang mai") || norm.Contains("chieu mai"))
                {
                    args[param.Name] = DateTime.UtcNow.AddHours(7).AddDays(1).ToString("yyyy-MM-dd");
                }
                else if (norm.Contains("hom nay"))
                {
                    args[param.Name] = DateTime.UtcNow.AddHours(7).ToString("yyyy-MM-dd");
                }
            }
        }

        return args;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpaceRegex();

    [GeneratedRegex(@"\b0[35789]\d{8}\b")]
    private static partial Regex PhoneRegex();

    [GeneratedRegex(@"\b(\d{1,5})\s*(?:cai|chiec|xe|don|bo|hop|sp|san pham|dong)\b", RegexOptions.IgnoreCase)]
    private static partial Regex QuantityRegex();

    [GeneratedRegex(@"\b[A-Z]{2,5}[-_]?[A-Z0-9]{2,14}\b")]
    private static partial Regex CodeRegex();

    [GeneratedRegex(@"(?:anh|chi|co|chu|khach|kh)\s+([A-Za-zÀ-ỹ\s]{2,30}?)(?=\s+0\d|\s+\d|$|,|\.)", RegexOptions.IgnoreCase)]
    private static partial Regex CustomerNameRegex();
}

/// <summary>
/// Central role-gated Copilot orchestrator with Gemini/OpenAI function calling, deterministic Vietnamese fallback,
/// 2-step Confirm-Before-Write (15-min TTL), immutable audit logging, and Tier-2 consent-gated history.
/// </summary>
public sealed class VinaCopilotEngine : IAsyncDisposable
{
    private readonly VinaDbConnectionPool _pool;
    private readonly IReadOnlyList<IVinaCopilotTool> _tools;
    private readonly VinaCopilotOptions _options;
    private readonly VinaGeminiOpenAiClient _llmClient;
    private readonly VinaConsentStore? _consentStore;
    private readonly VinaCopilotEthicalGuard _ethicalGuard;
    private readonly VinaApiCatalogDiscoveryService? _apiCatalog;
    private readonly VinaDynamicIntentResolver? _intentResolver;
    private readonly IReadOnlyList<IVinaCopilotTool> _universalApiTools;
    private readonly SemaphoreSlim _schemaGate = new(1, 1);
    private readonly ConcurrentDictionary<string, PendingActionSlot> _pendingActions = new(StringComparer.OrdinalIgnoreCase);
    private bool _schemaReady;

    private sealed class PendingActionSlot
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public PendingCopilotAction Action;

        public PendingActionSlot(PendingCopilotAction action)
        {
            Action = action;
        }
    }

    public VinaCopilotEngine(
        string connectionString,
        IEnumerable<IVinaCopilotTool> tools,
        VinaCopilotOptions options,
        VinaGeminiOpenAiClient llmClient,
        VinaConsentStore? consentStore = null,
        VinaCopilotEthicalGuard? ethicalGuard = null,
        VinaApiCatalogDiscoveryService? apiCatalog = null,
        IHttpClientFactory? httpFactory = null)
    {
        _pool = new VinaDbConnectionPool(connectionString);
        _tools = tools.ToList();
        _options = options;
        _llmClient = llmClient;
        _consentStore = consentStore;
        _ethicalGuard = ethicalGuard ?? new VinaCopilotEthicalGuard(options.RateLimitMaxRequests, options.RateLimitWindowSeconds);
        _apiCatalog = apiCatalog;
        _intentResolver = apiCatalog is not null ? new VinaDynamicIntentResolver(apiCatalog) : null;
        if (apiCatalog is not null && httpFactory is not null)
        {
            _universalApiTools =
            [
                new VinaListAvailableApisTool(apiCatalog),
                new VinaQueryAppApiTool(apiCatalog, httpFactory),
                new VinaMutateAppApiTool(apiCatalog, httpFactory)
            ];
        }
        else if (apiCatalog is not null)
        {
            _universalApiTools = [new VinaListAvailableApisTool(apiCatalog)];
        }
        else
        {
            _universalApiTools = Array.Empty<IVinaCopilotTool>();
        }
    }

    private IReadOnlyList<IVinaCopilotTool> GetExecutionToolsForActor(CopilotActorContext actor)
    {
        var domainAllowed = GetAllowedTools(actor);
        if (_universalApiTools.Count == 0) return domainAllowed;

        var isGuest = VinaApiCatalogDiscoveryService.IsGuestActor(actor);
        var list = new List<IVinaCopilotTool>(domainAllowed.Count + _universalApiTools.Count);
        list.AddRange(domainAllowed);
        foreach (var ut in _universalApiTools)
        {
            // Guests never receive mutating API tool
            if (isGuest && ut.AccessMode == CopilotAccessMode.Mutating) continue;
            if (!list.Any(t => t.Name.Equals(ut.Name, StringComparison.OrdinalIgnoreCase)))
            {
                list.Add(ut);
            }
        }
        return list;
    }

    public IReadOnlyList<IVinaCopilotTool> GetAllowedTools(CopilotActorContext actor)
    {
        var actorRoles = new HashSet<string>(
            actor.Roles.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim()),
            StringComparer.OrdinalIgnoreCase);

        return _tools.Where(tool =>
        {
            if (tool.AllowedRoles.Count == 0 || tool.AllowedRoles.Contains("*", StringComparer.OrdinalIgnoreCase))
            {
                return true;
            }
            return tool.AllowedRoles.Any(r => actorRoles.Contains(r));
        }).ToList();
    }

    public async Task<CopilotMetaResponse> GetMetaAsync(CopilotActorContext actor, CancellationToken ct = default)
    {
        var allowed = GetAllowedTools(actor);
        var historyConsent = await CanPersistHistoryAsync(actor, ct);
        var dynamicPrompts = BuildContextualFollowUps(string.Empty, null, null, GetExecutionToolsForActor(actor), actor);

        return new CopilotMetaResponse(
            Persona: _options.Persona with { SuggestedPrompts = dynamicPrompts },
            ProviderMode: _llmClient.ResolveProviderMode(),
            ActiveProvider: _llmClient.GetActiveProviderLabel(),
            ActorRoles: actor.Roles,
            AllowedTools: allowed.Select(t => new VinaCopilotToolDescriptor(
                t.Name, t.DisplayName, t.Description, t.AccessMode, t.AllowedRoles, t.Parameters)).ToList(),
            HistoryConsentGranted: historyConsent,
            AuthorizedApiCount: _apiCatalog?.GetAuthorizedApis(actor).Count ?? 0,
            SuggestedPrompts: dynamicPrompts,
            FollowUpPrompts: dynamicPrompts);
    }

    public async Task<CopilotChatResponse> ChatAsync(
        CopilotChatRequest request,
        CopilotActorContext actor,
        CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct);

        var conversationId = string.IsNullOrWhiteSpace(request.ConversationId)
            ? Guid.NewGuid().ToString("N")
            : request.ConversationId.Trim();

        var prompt = request.Message?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(prompt))
        {
            var initialPrompts = BuildContextualFollowUps(string.Empty, null, null, GetExecutionToolsForActor(actor), actor);
            return new CopilotChatResponse(
                ConversationId: conversationId,
                BotName: _options.Persona.BotName,
                ProviderUsed: "fallback",
                Reply: "Vui lòng nhập yêu cầu hoặc chọn nhanh một gợi ý bên dưới.",
                SuggestedPrompts: initialPrompts,
                FollowUpPrompts: initialPrompts);
        }

        // 1. High-speed sliding-window rate guard
        if (!_ethicalGuard.CheckRateLimit(actor))
        {
            const string rateMsg = "Vượt quá giới hạn tần suất gửi yêu cầu Copilot. Vui lòng thử lại sau ít phút.";
            await WriteAuditAsync(
                actor,
                prompt,
                null,
                "RateGuard",
                JsonSerializer.Serialize(new { rule = "RATE_LIMIT_EXCEEDED" }),
                null,
                "BLOCKED_SECURITY_GUARD",
                "security-guard",
                ct);
            return new CopilotChatResponse(
                ConversationId: conversationId,
                BotName: _options.Persona.BotName,
                ProviderUsed: "rate-limit",
                Reply: rateMsg,
                BlockedByRbac: true,
                SuggestedPrompts: _options.Persona.SuggestedPrompts,
                HttpStatusCode: 429);
        }

        // 2. High-speed Ethical / Prompt-Injection / SQLi / XSS / Tenant Firewall BEFORE LLM or Router
        var promptGuard = _ethicalGuard.InspectPrompt(prompt, actor);
        if (!promptGuard.Allowed)
        {
            await WriteAuditAsync(
                actor,
                prompt,
                null,
                "SecurityGuard",
                JsonSerializer.Serialize(new { rule = promptGuard.RuleCode, category = promptGuard.Category }),
                null,
                "BLOCKED_SECURITY_GUARD",
                "security-guard",
                ct);
            return new CopilotChatResponse(
                ConversationId: conversationId,
                BotName: _options.Persona.BotName,
                ProviderUsed: "security-guard",
                Reply: promptGuard.Reason ?? "Yêu cầu bị chặn bởi tường lửa bảo mật Copilot.",
                BlockedByRbac: true,
                SuggestedPrompts: _options.Persona.SuggestedPrompts,
                HttpStatusCode: 403);
        }

        await TrySaveHistoryAsync(conversationId, actor, "user", prompt, null, ct);

        var allowedDomainTools = GetAllowedTools(actor);
        var allowedTools = GetExecutionToolsForActor(actor);
        var restrictedTools = _tools.Except(allowedDomainTools).ToList();

        // Check if prompt explicitly targets a restricted tool for strict RBAC enforcement
        var matchedRestricted = VinaVietnameseIntentRouter.MatchBestTool(prompt, restrictedTools);
        var matchedAllowedFallback = VinaVietnameseIntentRouter.MatchBestTool(prompt, allowedTools);

        if (matchedRestricted is not null && matchedAllowedFallback is null)
        {
            var requiredRoles = string.Join(", ", matchedRestricted.AllowedRoles);
            var deniedReply = $"Từ chối phân quyền (RBAC): Vai trò hiện tại [{string.Join(", ", actor.Roles)}] không được phép dùng lệnh '{matchedRestricted.DisplayName}' (yêu cầu vai trò: {requiredRoles}).";

            await WriteAuditAsync(
                actor,
                prompt,
                matchedRestricted.Name,
                matchedRestricted.AccessMode.ToString(),
                "{}",
                null,
                "BlockedByRbac",
                "rbac",
                ct);

            await TrySaveHistoryAsync(conversationId, actor, "assistant", deniedReply, matchedRestricted.Name, ct);

            return new CopilotChatResponse(
                ConversationId: conversationId,
                BotName: _options.Persona.BotName,
                ProviderUsed: "rbac",
                Reply: deniedReply,
                BlockedByRbac: true,
                SuggestedPrompts: _options.Persona.SuggestedPrompts,
                HttpStatusCode: 403);
        }

        // Try Gemini/OpenAI (or Central Cloudflare AI Gateway on Render) with multi-turn context first; fallback deterministically
        IVinaCopilotTool? selectedTool = null;
        Dictionary<string, object?>? toolArgs = null;
        var providerUsed = "fallback";
        string? llmDirectText = null;

        IReadOnlyList<CopilotHistoryMessage>? recentHistory = null;
        if (_llmClient.GetActiveProviderLabel() != "fallback")
        {
            var hist = await GetHistoryAsync(actor, conversationId, 6, ct);
            if (hist.Count > 1)
            {
                recentHistory = hist.Take(hist.Count - 1).ToList();
            }
        }

        var apiCatalogPrompt = _apiCatalog?.BuildCompactPromptCatalog(actor);
        var llmDecision = await _llmClient.TryInvokeAsync(prompt, _options.Persona, actor, allowedTools, ct, recentHistory, apiCatalogPrompt);
        if (llmDecision is not null)
        {
            providerUsed = llmDecision.ProviderUsed;
            if (!string.IsNullOrWhiteSpace(llmDecision.ToolName))
            {
                selectedTool = allowedTools.FirstOrDefault(t =>
                    t.Name.Equals(llmDecision.ToolName, StringComparison.OrdinalIgnoreCase));

                if (selectedTool is null)
                {
                    // LLM tried to call a tool not in allowedTools -> strict RBAC block
                    var forbidden = _tools.FirstOrDefault(t =>
                        t.Name.Equals(llmDecision.ToolName, StringComparison.OrdinalIgnoreCase));
                    var blockMsg = forbidden is not null
                        ? $"Từ chối phân quyền (RBAC): Không thể thực thi '{forbidden.DisplayName}' với vai trò hiện tại."
                        : "Từ chối thực thi công cụ không hợp lệ theo phân quyền RBAC.";

                    await WriteAuditAsync(actor, prompt, llmDecision.ToolName, "Unknown", "{}", null, "BlockedByRbac", providerUsed, ct);
                    return new CopilotChatResponse(conversationId, _options.Persona.BotName, providerUsed, blockMsg, BlockedByRbac: true, HttpStatusCode: 403);
                }

                toolArgs = llmDecision.Arguments;
            }
            else
            {
                llmDirectText = llmDecision.TextReply;
            }
        }

        static bool IsDeferredApiPromise(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            var norm = VinaVietnameseIntentRouter.Normalize(text);
            return norm.Contains("goi api") || norm.Contains("de toi kiem tra")
                || norm.Contains("bao lai") || norm.Contains("vui long cho")
                || norm.Contains("dang kiem tra") || norm.Contains("dang tra cuu")
                || norm.Contains("se kiem tra") || norm.Contains("kiem tra ngay");
        }

        string? resolvedExecutedRoute = null;

        if (selectedTool is null)
        {
            var explicitApi = TryResolveExplicitApiPathOnly(prompt, allowedTools);
            if (explicitApi is not null)
            {
                selectedTool = explicitApi.Value.Tool;
                toolArgs = explicitApi.Value.Args;
                if (toolArgs.TryGetValue("path", out var epObj)) resolvedExecutedRoute = epObj?.ToString();
            }
            else if (matchedAllowedFallback is not null &&
                (llmDirectText is null || matchedAllowedFallback.AccessMode == CopilotAccessMode.ReadOnly || IsDeferredApiPromise(llmDirectText)))
            {
                selectedTool = matchedAllowedFallback;
                toolArgs = VinaVietnameseIntentRouter.ExtractArguments(prompt, selectedTool);
            }
            else if (_intentResolver is not null)
            {
                var resolution = _intentResolver.Resolve(prompt, actor);
                if (resolution.Kind == VinaIntentResolutionKind.RbacDenied)
                {
                    var denyMsg = resolution.DenialMessage ?? "Tài khoản của bạn chưa được cấp quyền truy cập API/màn hình này (HTTP 403).";
                    var rolePrompts = BuildContextualFollowUps(prompt, null, null, allowedTools, actor);
                    await WriteAuditAsync(
                        actor,
                        prompt,
                        resolution.Endpoint?.Id ?? "dynamic_intent_resolver",
                        resolution.Endpoint?.HttpMethod ?? "GET",
                        JsonSerializer.Serialize(new { route = resolution.ConcretePath, concepts = resolution.MatchedConcepts }),
                        "RBAC_DENIED",
                        "BlockedByRbac",
                        "rbac",
                        ct);
                    await TrySaveHistoryAsync(conversationId, actor, "assistant", denyMsg, "rbac", ct);
                    return new CopilotChatResponse(
                        ConversationId: conversationId,
                        BotName: _options.Persona.BotName,
                        ProviderUsed: "rbac",
                        Reply: denyMsg,
                        EntityCode: "RBAC_DENIED",
                        BlockedByRbac: true,
                        SuggestedPrompts: rolePrompts,
                        HttpStatusCode: 403,
                        FollowUpPrompts: rolePrompts);
                }
                else if (resolution.Kind == VinaIntentResolutionKind.ReadApi && resolution.Endpoint is not null)
                {
                    var queryTool = allowedTools.FirstOrDefault(t => t.Name.Equals("query_app_api", StringComparison.OrdinalIgnoreCase));
                    if (queryTool is not null)
                    {
                        selectedTool = queryTool;
                        resolvedExecutedRoute = resolution.Endpoint.RouteTemplate;
                        toolArgs = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["path"] = resolution.ConcretePath ?? resolution.Endpoint.RouteTemplate,
                            ["reason"] = resolution.Reason ?? resolution.Endpoint.Summary
                        };
                        if (!string.IsNullOrWhiteSpace(resolution.QueryString))
                        {
                            toolArgs["query"] = resolution.QueryString;
                        }
                    }
                }
                else if (resolution.Kind == VinaIntentResolutionKind.MutateApi && resolution.Endpoint is not null)
                {
                    var mutateTool = allowedTools.FirstOrDefault(t => t.Name.Equals("mutate_app_api", StringComparison.OrdinalIgnoreCase));
                    if (mutateTool is not null)
                    {
                        selectedTool = mutateTool;
                        resolvedExecutedRoute = resolution.Endpoint.RouteTemplate;
                        toolArgs = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["method"] = resolution.Endpoint.HttpMethod,
                            ["path"] = resolution.ConcretePath ?? resolution.Endpoint.RouteTemplate,
                            ["body"] = resolution.JsonBody ?? "{}",
                            ["summary"] = resolution.Reason ?? $"Thực thi {resolution.Endpoint.HttpMethod} {resolution.Endpoint.RouteTemplate}"
                        };
                    }
                }
            }
        }

        if (selectedTool is null)
        {
            var reply = llmDirectText ?? BuildFallbackGuidance(allowedTools);
            var nextSuggestions = BuildContextualFollowUps(prompt, null, null, allowedTools, actor);
            await TrySaveHistoryAsync(conversationId, actor, "assistant", reply, null, ct);
            return new CopilotChatResponse(
                ConversationId: conversationId,
                BotName: _options.Persona.BotName,
                ProviderUsed: providerUsed,
                Reply: reply,
                SuggestedPrompts: nextSuggestions,
                FollowUpPrompts: nextSuggestions);
        }

        toolArgs ??= new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

        // 3. Tool parameter firewall (SQLi / XSS / Command Injection / Cross-Tenant OrgId / Actor Spoofing)
        var argGuard = _ethicalGuard.InspectToolArguments(toolArgs, actor);
        if (!argGuard.Allowed)
        {
            await WriteAuditAsync(
                actor,
                prompt,
                selectedTool.Name,
                selectedTool.AccessMode.ToString(),
                JsonSerializer.Serialize(new { rule = argGuard.RuleCode, category = argGuard.Category }),
                null,
                "BLOCKED_SECURITY_GUARD",
                "security-guard",
                ct);
            return new CopilotChatResponse(
                ConversationId: conversationId,
                BotName: _options.Persona.BotName,
                ProviderUsed: "security-guard",
                Reply: argGuard.Reason ?? "Tham số thực thi bị chặn bởi tường lửa bảo mật.",
                BlockedByRbac: true,
                SuggestedPrompts: _options.Persona.SuggestedPrompts,
                HttpStatusCode: 403);
        }

        // Pre-verify RBAC on mutate_app_api BEFORE creating a confirmation card so unauthorized users get 403 immediately
        if (selectedTool.Name.Equals("mutate_app_api", StringComparison.OrdinalIgnoreCase) && _apiCatalog is not null)
        {
            var reqMethod = toolArgs.TryGetValue("method", out var rm) ? rm?.ToString()?.Trim().ToUpperInvariant() ?? "POST" : "POST";
            var reqPath = toolArgs.TryGetValue("path", out var rp) ? rp?.ToString()?.Trim() ?? string.Empty : string.Empty;
            var matchedEp = _apiCatalog.MatchEndpoint(reqMethod, reqPath);
            if (matchedEp is not null && !_apiCatalog.IsActorAuthorizedForEndpoint(actor, matchedEp))
            {
                var reqRoles = matchedEp.AllowedRoles.Count > 0 ? string.Join(", ", matchedEp.AllowedRoles) : "Quyền cao hơn";
                var denyMsg = $"Từ chối phân quyền (RBAC): Tài khoản hiện tại [{string.Join(", ", actor.Roles)}] không được phép thực thi `{reqMethod} {matchedEp.RouteTemplate}` (yêu cầu: {reqRoles}).";
                await WriteAuditAsync(actor, prompt, selectedTool.Name, "Mutating", JsonSerializer.Serialize(toolArgs), "RBAC_DENIED", "BlockedByRbac", providerUsed, ct);
                await TrySaveHistoryAsync(conversationId, actor, "assistant", denyMsg, selectedTool.Name, ct);
                return new CopilotChatResponse(conversationId, _options.Persona.BotName, providerUsed, denyMsg, BlockedByRbac: true, SuggestedPrompts: _options.Persona.SuggestedPrompts, HttpStatusCode: 403);
            }
        }

        // Confirm-Before-Write for any Mutating tool
        if (selectedTool.AccessMode == CopilotAccessMode.Mutating)
        {
            PurgeExpiredPending();
            var now = DateTimeOffset.UtcNow;
            var actionId = Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
            var argSummary = toolArgs.Count == 0
                ? "Không có tham số bổ sung"
                : string.Join(", ", toolArgs.Select(kv => $"{kv.Key}={kv.Value}"));

            var pending = new PendingCopilotAction(
                ActionId: actionId,
                ToolName: selectedTool.Name,
                DisplayName: selectedTool.DisplayName,
                Summary: $"Chuẩn bị thực thi: {selectedTool.DisplayName} ({argSummary})",
                Arguments: toolArgs,
                ActorUserId: actor.UserId,
                ActorRoles: actor.Roles,
                OriginalPrompt: prompt,
                CreatedAtUtc: now,
                ExpiresAtUtc: now.Add(_options.PendingActionTtl),
                Status: PendingActionStatus.Pending,
                ActorEmail: actor.Email?.Trim(),
                ActorTenantId: actor.TenantId?.Trim());

            _pendingActions[actionId] = new PendingActionSlot(pending);

            await WriteAuditAsync(
                actor,
                prompt,
                selectedTool.Name,
                selectedTool.AccessMode.ToString(),
                JsonSerializer.Serialize(toolArgs),
                actionId,
                "PendingConfirmation",
                providerUsed,
                ct);

            var confirmReply = $"Đã chuẩn bị thao tác **{selectedTool.DisplayName}**. Vui lòng kiểm tra thông số trên Thẻ Xác Nhận và bấm **Xác nhận thực thi** (hiệu lực 15 phút).";
            await TrySaveHistoryAsync(conversationId, actor, "assistant", confirmReply, selectedTool.Name, ct);
            var confirmSuggestions = BuildContextualFollowUps(prompt, selectedTool, null, allowedTools, actor, resolvedExecutedRoute);

            return new CopilotChatResponse(
                ConversationId: conversationId,
                BotName: _options.Persona.BotName,
                ProviderUsed: providerUsed,
                Reply: confirmReply,
                PendingAction: pending,
                SuggestedPrompts: confirmSuggestions,
                FollowUpPrompts: confirmSuggestions);
        }

        // ReadOnly tool executes immediately with timeout & exception guard
        CopilotToolResult result;
        try
        {
            using var toolCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            toolCts.CancelAfter(TimeSpan.FromSeconds(55));
            result = await selectedTool.ExecuteAsync(toolArgs, actor, toolCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            result = new CopilotToolResult("Thao tác tra cứu vượt quá thời gian chờ (20 giây). Vui lòng thu hẹp bộ lọc và thử lại.");
        }
        catch (Exception ex)
        {
            result = new CopilotToolResult($"Không thể hoàn tất tra cứu lúc này ({ex.GetType().Name}). Vui lòng thử lại sau giây lát.");
        }
        var isRbacDeniedResult = result.EntityCode is "RBAC_DENIED" or "HTTP_403" or "HTTP_401";
        var resultHttpStatus = result.EntityCode switch
        {
            "HTTP_401" => 401,
            "RBAC_DENIED" or "HTTP_403" => 403,
            _ => 200
        };

        await WriteAuditAsync(
            actor,
            prompt,
            selectedTool.Name,
            selectedTool.AccessMode.ToString(),
            JsonSerializer.Serialize(toolArgs),
            result.EntityCode,
            isRbacDeniedResult ? "BlockedByRbac" : "Executed",
            providerUsed,
            ct);

        await TrySaveHistoryAsync(conversationId, actor, "assistant", result.Summary, selectedTool.Name, ct);
        if (resolvedExecutedRoute is null && toolArgs.TryGetValue("path", out var executedPathObj))
        {
            resolvedExecutedRoute = executedPathObj?.ToString();
        }
        var followUps = BuildContextualFollowUps(prompt, selectedTool, result, allowedTools, actor, resolvedExecutedRoute);

        return new CopilotChatResponse(
            ConversationId: conversationId,
            BotName: _options.Persona.BotName,
            ProviderUsed: providerUsed,
            Reply: result.Summary,
            Table: result.Table,
            ExportLinks: result.ExportLinks,
            ToolExecuted: selectedTool.Name,
            EntityCode: result.EntityCode,
            BlockedByRbac: isRbacDeniedResult,
            SuggestedPrompts: followUps,
            HttpStatusCode: resultHttpStatus,
            ActionData: result.RawData,
            FollowUpPrompts: followUps);
    }

    public async Task<CopilotChatResponse> ConfirmActionAsync(
        string actionId,
        CopilotActorContext actor,
        CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct);
        PurgeExpiredPending();

        if (!_pendingActions.TryGetValue(actionId, out var slot))
        {
            return new CopilotChatResponse(
                ConversationId: actionId,
                BotName: _options.Persona.BotName,
                ProviderUsed: "confirm",
                Reply: $"Không tìm thấy mã xác nhận '{actionId}' hoặc thao tác đã hết hạn.",
                HttpStatusCode: 404);
        }

        await slot.Gate.WaitAsync(ct);
        try
        {
            var pending = slot.Action;

            var userIdMatches = pending.ActorUserId.Equals(actor.UserId, StringComparison.OrdinalIgnoreCase);
            var emailMismatch = (!string.IsNullOrWhiteSpace(pending.ActorEmail) || !string.IsNullOrWhiteSpace(actor.Email)) &&
                                !string.Equals(pending.ActorEmail?.Trim(), actor.Email?.Trim(), StringComparison.OrdinalIgnoreCase);
            var tenantMismatch = (!string.IsNullOrWhiteSpace(pending.ActorTenantId) || !string.IsNullOrWhiteSpace(actor.TenantId)) &&
                                 !string.Equals(pending.ActorTenantId?.Trim(), actor.TenantId?.Trim(), StringComparison.OrdinalIgnoreCase);

            if (!userIdMatches || emailMismatch || tenantMismatch)
            {
                await WriteAuditAsync(
                    actor,
                    pending.OriginalPrompt,
                    pending.ToolName,
                    "Mutating",
                    JsonSerializer.Serialize(new { rule = "CONFIRM_OWNER_MISMATCH", actionId }),
                    actionId,
                    "BLOCKED_SECURITY_GUARD",
                    "security-guard",
                    ct);
                return new CopilotChatResponse(
                    ConversationId: actionId,
                    BotName: _options.Persona.BotName,
                    ProviderUsed: "security-guard",
                    Reply: "Chỉ người khởi tạo thao tác (khớp UserId, Email & TenantId) mới được phép xác nhận thực thi.",
                    BlockedByRbac: true,
                    HttpStatusCode: 403);
            }

            if (pending.Status != PendingActionStatus.Pending)
            {
                await WriteAuditAsync(
                    actor,
                    pending.OriginalPrompt,
                    pending.ToolName,
                    "Mutating",
                    JsonSerializer.Serialize(new { rule = "CONFIRM_REPLAY_BLOCKED", status = pending.Status.ToString(), actionId }),
                    actionId,
                    "BLOCKED_SECURITY_GUARD",
                    "security-guard",
                    ct);
                return new CopilotChatResponse(
                    ConversationId: actionId,
                    BotName: _options.Persona.BotName,
                    ProviderUsed: "confirm",
                    Reply: $"Thao tác '{actionId}' đã ở trạng thái {pending.Status}, không thể thực thi lại.",
                    HttpStatusCode: 409);
            }

            if (DateTimeOffset.UtcNow > pending.ExpiresAtUtc)
            {
                slot.Action = pending with { Status = PendingActionStatus.Expired };
                return new CopilotChatResponse(
                    ConversationId: actionId,
                    BotName: _options.Persona.BotName,
                    ProviderUsed: "confirm",
                    Reply: $"Thao tác '{actionId}' đã quá hạn 15 phút. Vui lòng yêu cầu lại.",
                    HttpStatusCode: 404);
            }

            var allowed = GetExecutionToolsForActor(actor);
            var tool = allowed.FirstOrDefault(t => t.Name.Equals(pending.ToolName, StringComparison.OrdinalIgnoreCase));
            if (tool is null)
            {
                await WriteAuditAsync(actor, pending.OriginalPrompt, pending.ToolName, "Mutating", "{}", actionId, "BlockedByRbac", "confirm", ct);
                return new CopilotChatResponse(
                    ConversationId: actionId,
                    BotName: _options.Persona.BotName,
                    ProviderUsed: "rbac",
                    Reply: "Từ chối phân quyền (RBAC): Vai trò hiện tại không còn quyền thực thi lệnh này.",
                    BlockedByRbac: true,
                    HttpStatusCode: 403);
            }

            // Re-validate arguments against current actor right before execution
            var argCheck = _ethicalGuard.InspectToolArguments(pending.Arguments, actor);
            if (!argCheck.Allowed)
            {
                await WriteAuditAsync(actor, pending.OriginalPrompt, pending.ToolName, "Mutating", "{}", actionId, "BLOCKED_SECURITY_GUARD", "security-guard", ct);
                return new CopilotChatResponse(
                    ConversationId: actionId,
                    BotName: _options.Persona.BotName,
                    ProviderUsed: "security-guard",
                    Reply: argCheck.Reason ?? "Từ chối thực thi do tham số vi phạm tường lửa bảo mật.",
                    BlockedByRbac: true,
                    HttpStatusCode: 403);
            }

            // Mark Confirmed before tool execution so concurrent callers can never double-execute
            slot.Action = pending with { Status = PendingActionStatus.Confirmed };
            var executed = await tool.ExecuteAsync(pending.Arguments, actor, ct);
            var confirmDenied = executed.EntityCode is "RBAC_DENIED" or "HTTP_403" or "HTTP_401";
            var confirmStatus = executed.EntityCode switch
            {
                "HTTP_401" => 401,
                "RBAC_DENIED" or "HTTP_403" => 403,
                _ => 200
            };
            // Bị từ chối (4xx) nghĩa là chưa có gì thay đổi nên cho xác nhận lại; lỗi 5xx có thể đã ghi một phần nên không.
            var confirmRefused = executed.Failed || executed.EntityCode?.StartsWith("HTTP_4", StringComparison.Ordinal) == true;
            var confirmFailed = !confirmDenied && (confirmRefused || executed.EntityCode?.StartsWith("HTTP_5", StringComparison.Ordinal) == true);
            if (confirmFailed)
            {
                if (confirmRefused) slot.Action = pending;
                confirmStatus = 422;
            }

            await WriteAuditAsync(
                actor,
                pending.OriginalPrompt,
                tool.Name,
                tool.AccessMode.ToString(),
                JsonSerializer.Serialize(pending.Arguments),
                executed.EntityCode ?? actionId,
                confirmDenied ? "BlockedByRbac" : confirmFailed ? "ExecutionFailed" : "ConfirmedAndExecuted",
                "confirm",
                ct);

            return new CopilotChatResponse(
                ConversationId: actionId,
                BotName: _options.Persona.BotName,
                ProviderUsed: "confirm",
                Reply: executed.Summary,
                Table: executed.Table,
                ExportLinks: executed.ExportLinks,
                ToolExecuted: tool.Name,
                EntityCode: executed.EntityCode,
                BlockedByRbac: confirmDenied,
                HttpStatusCode: confirmStatus,
                ActionData: executed.RawData);
        }
        finally
        {
            slot.Gate.Release();
        }
    }

    public async Task<CopilotChatResponse> CancelActionAsync(
        string actionId,
        CopilotActorContext actor,
        CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct);

        if (!_pendingActions.TryGetValue(actionId, out var slot))
        {
            return new CopilotChatResponse(actionId, _options.Persona.BotName, "cancel", $"Không tìm thấy thao tác '{actionId}'.", HttpStatusCode: 404);
        }

        await slot.Gate.WaitAsync(ct);
        try
        {
            var pending = slot.Action;
            var emailMismatch = (!string.IsNullOrWhiteSpace(pending.ActorEmail) || !string.IsNullOrWhiteSpace(actor.Email)) &&
                                !string.Equals(pending.ActorEmail?.Trim(), actor.Email?.Trim(), StringComparison.OrdinalIgnoreCase);

            if (!pending.ActorUserId.Equals(actor.UserId, StringComparison.OrdinalIgnoreCase) || emailMismatch)
            {
                return new CopilotChatResponse(actionId, _options.Persona.BotName, "rbac", "Không thể hủy thao tác của người khác.", BlockedByRbac: true, HttpStatusCode: 403);
            }

            if (pending.Status != PendingActionStatus.Pending)
            {
                return new CopilotChatResponse(actionId, _options.Persona.BotName, "cancel", $"Thao tác '{actionId}' đã ở trạng thái {pending.Status}.", HttpStatusCode: 409);
            }

            slot.Action = pending with { Status = PendingActionStatus.Cancelled };
            await WriteAuditAsync(actor, pending.OriginalPrompt, pending.ToolName, "Mutating", "{}", actionId, "CancelledByUser", "cancel", ct);

            return new CopilotChatResponse(
                ConversationId: actionId,
                BotName: _options.Persona.BotName,
                ProviderUsed: "cancel",
                Reply: $"Đã hủy thao tác '{pending.DisplayName}' (Mã {actionId}). Không có dữ liệu nào bị thay đổi.");
        }
        finally
        {
            slot.Gate.Release();
        }
    }

    public async Task<IReadOnlyList<CopilotHistoryMessage>> GetHistoryAsync(
        CopilotActorContext actor,
        string? conversationId = null,
        int limit = 50,
        CancellationToken ct = default)
    {
        if (!await CanPersistHistoryAsync(actor, ct))
        {
            return Array.Empty<CopilotHistoryMessage>();
        }

        await EnsureSchemaAsync(ct);

        return await _pool.ExecuteAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            var sql = """
                SELECT "Id", "ConversationId", "ActorUserId", "Role", "Content", "ToolName", "CreatedAtUtc"
                FROM "VinaCoreCopilotHistory"
                WHERE "ActorUserId" = @uid
                """;
            VinaDbUtil.AddParameter(cmd, "@uid", actor.UserId);

            if (!string.IsNullOrWhiteSpace(conversationId))
            {
                sql += " AND \"ConversationId\" = @cid";
                VinaDbUtil.AddParameter(cmd, "@cid", conversationId.Trim());
            }

            sql += " ORDER BY \"CreatedAtUtc\" DESC LIMIT @lim;";
            VinaDbUtil.AddParameter(cmd, "@lim", Math.Clamp(limit, 1, 200));
            cmd.CommandText = sql;

            var rows = new List<CopilotHistoryMessage>();
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                rows.Add(new CopilotHistoryMessage(
                    Id: reader.GetString(0),
                    ConversationId: reader.GetString(1),
                    ActorUserId: reader.GetString(2),
                    Role: reader.GetString(3),
                    Content: reader.GetString(4),
                    ToolName: reader.IsDBNull(5) ? null : reader.GetString(5),
                    CreatedAtUtc: DateTimeOffset.Parse(reader.GetString(6))));
            }
            rows.Reverse();
            return (IReadOnlyList<CopilotHistoryMessage>)rows;
        }, ct);
    }

    public async Task<IReadOnlyList<CopilotAuditEntry>> GetAuditLogsAsync(
        string? actorUserId = null,
        int limit = 50,
        CancellationToken ct = default,
        string? tenantId = null)
    {
        await EnsureSchemaAsync(ct);

        return await _pool.ExecuteAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            var sql = """
                SELECT "Id", "ActorUserId", "ActorEmail", "ActorRoles", "SystemCode",
                       "Prompt", "ToolName", "AccessMode", "PayloadJson",
                       "ResultEntityCode", "Outcome", "ProviderUsed", "CreatedAtUtc"
                FROM "VinaCoreCopilotAuditLogs"
                WHERE 1 = 1
                """;
            if (tenantId is not null)
            {
                sql += " AND \"ActorTenantId\" = @tenant";
                VinaDbUtil.AddParameter(cmd, "@tenant", tenantId.Trim());
            }
            if (!string.IsNullOrWhiteSpace(actorUserId))
            {
                sql += " AND \"ActorUserId\" = @uid";
                VinaDbUtil.AddParameter(cmd, "@uid", actorUserId.Trim());
            }
            sql += " ORDER BY \"CreatedAtUtc\" DESC LIMIT @lim;";
            VinaDbUtil.AddParameter(cmd, "@lim", Math.Clamp(limit, 1, 200));
            cmd.CommandText = sql;

            var list = new List<CopilotAuditEntry>();
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                list.Add(new CopilotAuditEntry(
                    Id: reader.GetString(0),
                    ActorUserId: reader.GetString(1),
                    ActorEmail: reader.IsDBNull(2) ? null : reader.GetString(2),
                    ActorRoles: reader.GetString(3),
                    SystemCode: reader.GetString(4),
                    Prompt: reader.GetString(5),
                    ToolName: reader.IsDBNull(6) ? null : reader.GetString(6),
                    AccessMode: reader.GetString(7),
                    PayloadJson: reader.GetString(8),
                    ResultEntityCode: reader.IsDBNull(9) ? null : reader.GetString(9),
                    Outcome: reader.GetString(10),
                    ProviderUsed: reader.GetString(11),
                    CreatedAtUtc: DateTimeOffset.Parse(reader.GetString(12))));
            }
            return (IReadOnlyList<CopilotAuditEntry>)list;
        }, ct);
    }

    private async Task<bool> CanPersistHistoryAsync(CopilotActorContext actor, CancellationToken ct)
    {
        var isGuest = string.IsNullOrWhiteSpace(actor.UserId)
            || actor.UserId.Equals("guest", StringComparison.OrdinalIgnoreCase)
            || (actor.Roles.Count > 0 && actor.Roles.All(r => r.Equals("Guest", StringComparison.OrdinalIgnoreCase)));
        if (isGuest) return false;
        if (_consentStore is null) return true;
        var hasConsent = await _consentStore.HasAiHistoryConsentAsync(actor.UserId, actor.Email, ct);
        if (hasConsent) return true;
        // Authenticated SSO users on sub-apps without a local consent row still keep their session history unless explicitly revoked
        return !_options.RequireConsentRecordForHistory;
    }

    private async Task TrySaveHistoryAsync(
        string conversationId,
        CopilotActorContext actor,
        string role,
        string content,
        string? toolName,
        CancellationToken ct)
    {
        if (!await CanPersistHistoryAsync(actor, ct)) return;

        await _pool.ExecuteAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO "VinaCoreCopilotHistory" (
                    "Id", "ConversationId", "ActorUserId", "Role", "Content", "ToolName", "CreatedAtUtc"
                ) VALUES (@id, @cid, @uid, @role, @content, @tool, @ts);
                """;
            VinaDbUtil.AddParameter(cmd, "@id", Guid.NewGuid().ToString("N"));
            VinaDbUtil.AddParameter(cmd, "@cid", conversationId);
            VinaDbUtil.AddParameter(cmd, "@uid", actor.UserId);
            VinaDbUtil.AddParameter(cmd, "@role", role);
            VinaDbUtil.AddParameter(cmd, "@content", content);
            VinaDbUtil.AddParameter(cmd, "@tool", toolName);
            VinaDbUtil.AddParameter(cmd, "@ts", DateTimeOffset.UtcNow.ToString("O"));
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);
    }

    private async Task WriteAuditAsync(
        CopilotActorContext actor,
        string prompt,
        string? toolName,
        string accessMode,
        string payloadJson,
        string? resultEntityCode,
        string outcome,
        string providerUsed,
        CancellationToken ct)
    {
        await _pool.ExecuteAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO "VinaCoreCopilotAuditLogs" (
                    "Id", "ActorUserId", "ActorEmail", "ActorRoles", "SystemCode",
                    "Prompt", "ToolName", "AccessMode", "PayloadJson",
                    "ResultEntityCode", "Outcome", "ProviderUsed", "CreatedAtUtc", "ActorTenantId"
                ) VALUES (
                    @id, @uid, @email, @roles, @sys, @prompt, @tool, @mode, @payload, @code, @outcome, @prov, @ts, @tenant
                );
                """;
            VinaDbUtil.AddParameter(cmd, "@id", Guid.NewGuid().ToString("N"));
            VinaDbUtil.AddParameter(cmd, "@uid", actor.UserId);
            VinaDbUtil.AddParameter(cmd, "@email", actor.Email);
            VinaDbUtil.AddParameter(cmd, "@roles", string.Join(",", actor.Roles));
            VinaDbUtil.AddParameter(cmd, "@sys", _options.SystemCode);
            VinaDbUtil.AddParameter(cmd, "@prompt", prompt);
            VinaDbUtil.AddParameter(cmd, "@tool", toolName);
            VinaDbUtil.AddParameter(cmd, "@mode", accessMode);
            VinaDbUtil.AddParameter(cmd, "@payload", payloadJson);
            VinaDbUtil.AddParameter(cmd, "@code", resultEntityCode);
            VinaDbUtil.AddParameter(cmd, "@outcome", outcome);
            VinaDbUtil.AddParameter(cmd, "@prov", providerUsed);
            VinaDbUtil.AddParameter(cmd, "@tenant", actor.TenantId?.Trim() ?? string.Empty);
            VinaDbUtil.AddParameter(cmd, "@ts", DateTimeOffset.UtcNow.ToString("O"));
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);
    }

    private async Task EnsureSchemaAsync(CancellationToken ct)
    {
        if (_schemaReady) return;
        await _schemaGate.WaitAsync(ct);
        try
        {
            if (_schemaReady) return;
            await _pool.ExecuteAsync(async conn =>
            {
                const string ddl = """
                    CREATE TABLE IF NOT EXISTS "VinaCoreCopilotAuditLogs" (
                        "Id" VARCHAR(64) PRIMARY KEY,
                        "ActorUserId" VARCHAR(128) NOT NULL,
                        "ActorEmail" VARCHAR(256) NULL,
                        "ActorRoles" VARCHAR(256) NOT NULL,
                        "SystemCode" VARCHAR(64) NOT NULL,
                        "Prompt" TEXT NOT NULL,
                        "ToolName" VARCHAR(128) NULL,
                        "AccessMode" VARCHAR(32) NOT NULL,
                        "PayloadJson" TEXT NOT NULL,
                        "ResultEntityCode" VARCHAR(128) NULL,
                        "Outcome" VARCHAR(64) NOT NULL,
                        "ProviderUsed" VARCHAR(32) NOT NULL,
                        "CreatedAtUtc" VARCHAR(64) NOT NULL
                    );
                    CREATE TABLE IF NOT EXISTS "VinaCoreCopilotHistory" (
                        "Id" VARCHAR(64) PRIMARY KEY,
                        "ConversationId" VARCHAR(128) NOT NULL,
                        "ActorUserId" VARCHAR(128) NOT NULL,
                        "Role" VARCHAR(32) NOT NULL,
                        "Content" TEXT NOT NULL,
                        "ToolName" VARCHAR(128) NULL,
                        "CreatedAtUtc" VARCHAR(64) NOT NULL
                    );
                    """;
                await VinaSafeMigrator.ExecuteDdlAsync(conn, ddl, ct);
                await VinaSafeMigrator.EnsureColumnAsync(conn, "VinaCoreCopilotAuditLogs", "ActorTenantId", "VARCHAR(128) NULL", _pool.IsPostgreSql, ct);
            }, ct);
            _schemaReady = true;
        }
        finally
        {
            _schemaGate.Release();
        }
    }

    private void PurgeExpiredPending()
    {
        var cutoff = DateTimeOffset.UtcNow.AddHours(-1);
        foreach (var kv in _pendingActions)
        {
            if (kv.Value.Action.CreatedAtUtc < cutoff)
            {
                _pendingActions.TryRemove(kv.Key, out _);
            }
        }
    }

    private (IVinaCopilotTool Tool, Dictionary<string, object?> Args)? TryResolveExplicitApiPathOnly(
        string prompt,
        IReadOnlyList<IVinaCopilotTool> allowedTools)
    {
        if (_apiCatalog is null) return null;

        // 1. Explicit "/api/..." path mentioned in user message (e.g. "GET /api/v1/users", "gọi /api/v1/orders", "POST /api/v1/orders {...}")
        var apiMatch = Regex.Match(prompt, @"(?:\b(GET|POST|PUT|PATCH|DELETE)\s+)?(/api/[A-Za-z0-9_\-/{}.?=&%]+)", RegexOptions.IgnoreCase);
        if (!apiMatch.Success) return null;

        var method = string.IsNullOrWhiteSpace(apiMatch.Groups[1].Value)
            ? "GET"
            : apiMatch.Groups[1].Value.Trim().ToUpperInvariant();
        var path = apiMatch.Groups[2].Value.Trim().TrimEnd('.', ',', ';', ')', ']', '"', '\'');

        if (method == "GET")
        {
            var queryTool = allowedTools.FirstOrDefault(t => t.Name.Equals("query_app_api", StringComparison.OrdinalIgnoreCase));
            if (queryTool is not null)
            {
                return (queryTool, new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["path"] = path,
                    ["reason"] = "Truy vấn trực tiếp theo yêu cầu người dùng"
                });
            }
        }
        else
        {
            var mutateTool = allowedTools.FirstOrDefault(t => t.Name.Equals("mutate_app_api", StringComparison.OrdinalIgnoreCase));
            if (mutateTool is not null)
            {
                var bodyMatch = Regex.Match(prompt, @"(\{[\s\S]*\})");
                return (mutateTool, new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["method"] = method,
                    ["path"] = path,
                    ["body"] = bodyMatch.Success ? bodyMatch.Groups[1].Value : "{}",
                    ["summary"] = $"Thực thi {method} {path} theo yêu cầu người dùng"
                });
            }
        }
        return null;
    }

    private IReadOnlyList<string> BuildContextualFollowUps(
        string lastPrompt,
        IVinaCopilotTool? executedTool,
        CopilotToolResult? result,
        IReadOnlyList<IVinaCopilotTool> allowedTools,
        CopilotActorContext actor,
        string? executedRoute = null)
    {
        // Prefer 100% dynamic role-scoped prompts from the logged-in actor's actually authorized endpoints
        if (_intentResolver is not null)
        {
            var dynamicChips = _intentResolver.BuildDynamicPrompts(actor, lastPrompt, executedRoute, allowedTools, maxChips: 4);
            if (dynamicChips.Count > 0)
            {
                return dynamicChips;
            }
        }

        // Fallback when no API catalog is attached (e.g. standalone engine unit test with custom tools only)
        var normLast = VinaVietnameseIntentRouter.Normalize(lastPrompt);
        var suggestions = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddIfNew(string? s)
        {
            if (string.IsNullOrWhiteSpace(s) || suggestions.Count >= 4) return;
            var clean = s.Trim();
            if (!string.IsNullOrEmpty(normLast) && VinaVietnameseIntentRouter.Normalize(clean) == normLast) return;
            if (seen.Add(clean)) suggestions.Add(clean);
        }

        foreach (var t in allowedTools.Where(t =>
            t.Name is not ("list_available_apis" or "query_app_api" or "mutate_app_api") &&
            !t.Name.Equals(executedTool?.Name, StringComparison.OrdinalIgnoreCase)))
        {
            AddIfNew($"Tra cứu {t.DisplayName.ToLowerInvariant()}");
        }

        if (_options.Persona.SuggestedPrompts is not null)
        {
            foreach (var p in _options.Persona.SuggestedPrompts)
            {
                AddIfNew(p);
            }
        }

        return suggestions;
    }

    private string BuildFallbackGuidance(IReadOnlyList<IVinaCopilotTool> allowedTools)
    {
        if (allowedTools.Count == 0)
        {
            return "Hiện tại vai trò của bạn chưa được cấp quyền sử dụng công cụ nghiệp vụ nào trên trợ lý này.";
        }
        var names = string.Join(", ", allowedTools.Take(6).Select(t => t.DisplayName));
        return $"Tôi có thể hỗ trợ bạn theo vai trò hiện tại với các nghiệp vụ: {names}. Hãy nhập rõ mã chứng từ, tên khách hoặc yêu cầu cụ thể.";
    }

    public ValueTask DisposeAsync()
    {
        _schemaGate.Dispose();
        return _pool.DisposeAsync();
    }
}
