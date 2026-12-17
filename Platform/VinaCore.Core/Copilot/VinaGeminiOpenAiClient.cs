using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VinaCore.Core.Copilot;

public sealed record LlmDecision(
    string ProviderUsed,
    string? ToolName,
    Dictionary<string, object?> Arguments,
    string? TextReply,
    int PromptTokens = 0,
    int CompletionTokens = 0,
    int TotalTokens = 0,
    string? ModelUsed = null);

public sealed record FreeProviderCatalogEntry(
    string ProviderId,
    string DisplayName,
    string EndpointUrl,
    string DefaultModel,
    string EnvKeyName,
    string FreeQuotaNote,
    string Kind,
    int DefaultPriority);

public sealed class FreeProviderRuntimeEntry
{
    public bool Enabled { get; set; } = true;
    public int Priority { get; set; }
    public string? Model { get; set; }
    public string? ApiKey { get; set; }
    public string? CustomUrl { get; set; }
}

public sealed record FreeProviderTelemetrySnapshot(
    string ProviderId,
    string DisplayName,
    string Kind,
    string EndpointUrl,
    string EnvKeyName,
    string FreeQuotaNote,
    bool Enabled,
    bool Configured,
    bool KeyFromEnv,
    bool KeyFromRuntime,
    string? MaskedKey,
    int Priority,
    string ActiveModel,
    long TotalCalls,
    long SuccessCalls,
    long FailureCalls,
    long TotalPromptTokens,
    long TotalCompletionTokens,
    long TotalTokens,
    DateTimeOffset? CooldownUntilUtc,
    bool IsInCooldown,
    int? LastStatusCode,
    string? LastError,
    DateTimeOffset? LastSuccessUtc,
    long LastLatencyMs);

public sealed record ProviderCascadeSnapshot(
    string Mode,
    string ActiveProvider,
    DateTimeOffset GeneratedAtUtc,
    IReadOnlyList<FreeProviderTelemetrySnapshot> Providers);

public sealed record ProviderPingResult(
    bool Ok,
    string ProviderUsed,
    string? ModelUsed,
    long LatencyMs,
    int PromptTokens,
    int CompletionTokens,
    int TotalTokens,
    string? ReplyPreview,
    string? Error);

/// <summary>
/// Economy-First Free Token Cascade Router + Google Gemini + OpenAI + CodeGPT REST function-calling client
/// controlled by AI_PROVIDER=auto|free-cascade|cloudflare|groq|gemini|openrouter|cerebras|huggingface|openai|codegpt
/// with zero hardcoded API keys in source/git.
/// </summary>
public sealed class VinaGeminiOpenAiClient
{
    public const string DefaultAiGatewayUrl = "https://vinacore-edge-gateway.kientlt59.workers.dev/edge/ai/chat";
    public const string DefaultGeminiModel = "gemini-2.0-flash";
    public const string FallbackGeminiModel = "gemini-1.5-flash";
    public const string DefaultCodeGptApiUrl = "https://api-beta.codegpt.co/api/v1/chat/completions";

    public const string DefaultGroqUrl = "https://api.groq.com/openai/v1/chat/completions";
    public const string DefaultGroqModel = "llama-3.3-70b-versatile";
    public const string DefaultOpenRouterUrl = "https://openrouter.ai/api/v1/chat/completions";
    public const string DefaultOpenRouterModel = "meta-llama/llama-3.3-70b-instruct:free";
    public const string DefaultCerebrasUrl = "https://api.cerebras.ai/v1/chat/completions";
    public const string DefaultCerebrasModel = "llama-3.3-70b";
    public const string DefaultHuggingFaceUrl = "https://router.huggingface.co/v1/chat/completions";
    public const string DefaultHuggingFaceModel = "Qwen/Qwen2.5-72B-Instruct";

    public static readonly IReadOnlyList<FreeProviderCatalogEntry> FreeCascadeCatalog =
    [
        new("cloudflare", "Cloudflare Workers AI / Edge Gateway", DefaultAiGatewayUrl, "gemini-2.0-flash", "AI_GATEWAY_URL", "10.000 free neurons/ngày (không cần BYOK trên Render)", "gateway", 1),
        new("groq", "Groq Free (LPU Ultra-Fast)", DefaultGroqUrl, DefaultGroqModel, "GROQ_API_KEY", "14.400 req/ngày · ~6.000–30.000 TPM miễn phí", "openai-compat", 2),
        new("gemini", "Google Gemini Free Tier", "https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent", DefaultGeminiModel, "GEMINI_API_KEY", "1.500 req/ngày · 15 RPM miễn phí (cascade 2.0-flash → 1.5-flash)", "gemini", 3),
        new("openrouter", "OpenRouter Free Models", DefaultOpenRouterUrl, DefaultOpenRouterModel, "OPENROUTER_API_KEY", "50–1.000 req/ngày với các model hậu tố :free", "openai-compat", 4),
        new("cerebras", "Cerebras Inference Free", DefaultCerebrasUrl, DefaultCerebrasModel, "CEREBRAS_API_KEY", "1M tokens/ngày · ~30 RPM miễn phí tốc độ cao", "openai-compat", 5),
        new("huggingface", "HuggingFace Inference Router Free", DefaultHuggingFaceUrl, DefaultHuggingFaceModel, "HF_TOKEN", "Free monthly inference credits trên router.huggingface.co", "openai-compat", 6)
    ];

    private sealed class ProviderTelemetryState
    {
        public long TotalCalls;
        public long SuccessCalls;
        public long FailureCalls;
        public long TotalPromptTokens;
        public long TotalCompletionTokens;
        public long TotalTokens;
        public long CooldownUntilUnixMs;
        public int? LastStatusCode;
        public string? LastError;
        public long LastSuccessUnixMs;
        public long LastLatencyMs;
    }

    private static readonly ConcurrentDictionary<string, ProviderTelemetryState> _telemetry = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, FreeProviderRuntimeEntry> _runtimeOverrides = new(StringComparer.OrdinalIgnoreCase);
    private static string? _runtimeProviderMode;

    private readonly HttpClient _http;
    private readonly VinaCopilotOptions _options;

    public VinaGeminiOpenAiClient(HttpClient httpClient, VinaCopilotOptions options)
    {
        _http = httpClient;
        _options = options;
    }

    public static void ConfigureRuntime(string? providerMode, IReadOnlyDictionary<string, FreeProviderRuntimeEntry>? entries)
    {
        _runtimeProviderMode = string.IsNullOrWhiteSpace(providerMode) ? null : providerMode.Trim().ToLowerInvariant();
        if (entries is null) return;

        foreach (var kv in entries)
        {
            if (string.IsNullOrWhiteSpace(kv.Key)) continue;
            var key = NormalizeProviderId(kv.Key);
            var existing = _runtimeOverrides.GetValueOrDefault(key);
            var resolvedKey = string.IsNullOrWhiteSpace(kv.Value.ApiKey) ? existing?.ApiKey : kv.Value.ApiKey.Trim();
            _runtimeOverrides[key] = new FreeProviderRuntimeEntry
            {
                Enabled = kv.Value.Enabled,
                Priority = kv.Value.Priority > 0 ? kv.Value.Priority : (existing?.Priority ?? GetDefaultPriority(key)),
                Model = string.IsNullOrWhiteSpace(kv.Value.Model) ? null : kv.Value.Model.Trim(),
                ApiKey = resolvedKey,
                CustomUrl = string.IsNullOrWhiteSpace(kv.Value.CustomUrl) ? null : kv.Value.CustomUrl.Trim()
            };
        }
    }

    public static void ClearRuntimeProviderKey(string providerId)
    {
        var key = NormalizeProviderId(providerId);
        if (_runtimeOverrides.TryGetValue(key, out var entry))
        {
            entry.ApiKey = null;
        }
    }

    public string ResolveProviderMode()
    {
        if (!string.IsNullOrWhiteSpace(_runtimeProviderMode))
        {
            return _runtimeProviderMode;
        }

        var raw = !string.IsNullOrWhiteSpace(_options.AiProvider)
            ? _options.AiProvider
            : Environment.GetEnvironmentVariable("AI_PROVIDER");

        return string.IsNullOrWhiteSpace(raw) ? "auto" : raw.Trim().ToLowerInvariant();
    }

    public string GetActiveProviderLabel()
    {
        var mode = NormalizeProviderMode(ResolveProviderMode());

        if (mode is "auto" or "free-cascade")
        {
            foreach (var p in GetOrderedCascadeProviders())
            {
                if (IsProviderConfigured(p.ProviderId))
                {
                    return p.ProviderId == "cloudflare" ? "gemini-gateway" : p.ProviderId;
                }
            }
            if (!string.IsNullOrWhiteSpace(GetOpenAiKey())) return "openai";
            if (!string.IsNullOrWhiteSpace(GetCodeGptKey()) && !string.IsNullOrWhiteSpace(GetCodeGptAgentId())) return "codegpt";
            return "fallback";
        }

        return mode switch
        {
            "cloudflare" => IsProviderConfigured("cloudflare") ? "gemini-gateway" : "fallback",
            "groq" => IsProviderConfigured("groq") ? "groq" : "fallback",
            "gemini" => IsProviderConfigured("gemini") ? "gemini" : (IsProviderConfigured("cloudflare") ? "gemini-gateway" : "fallback"),
            "openrouter" => IsProviderConfigured("openrouter") ? "openrouter" : "fallback",
            "cerebras" => IsProviderConfigured("cerebras") ? "cerebras" : "fallback",
            "huggingface" => IsProviderConfigured("huggingface") ? "huggingface" : "fallback",
            "openai" => !string.IsNullOrWhiteSpace(GetOpenAiKey()) ? "openai" : "fallback",
            "codegpt" => !string.IsNullOrWhiteSpace(GetCodeGptKey()) && !string.IsNullOrWhiteSpace(GetCodeGptAgentId()) ? "codegpt" : "fallback",
            _ => "fallback"
        };
    }

    public ProviderCascadeSnapshot GetProviderCascadeSnapshot()
    {
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var list = new List<FreeProviderTelemetrySnapshot>();

        foreach (var entry in GetOrderedCascadeProviders())
        {
            var rt = _runtimeOverrides.GetValueOrDefault(entry.ProviderId);
            var state = _telemetry.GetOrAdd(entry.ProviderId, _ => new ProviderTelemetryState());
            var (rawKey, fromEnv, fromRuntime) = ResolveProviderSecretAndSource(entry.ProviderId);
            var configured = IsProviderConfigured(entry.ProviderId);
            var cooldownMs = Interlocked.Read(ref state.CooldownUntilUnixMs);
            var inCooldown = cooldownMs > nowMs;
            var lastOkMs = Interlocked.Read(ref state.LastSuccessUnixMs);

            list.Add(new FreeProviderTelemetrySnapshot(
                ProviderId: entry.ProviderId,
                DisplayName: entry.DisplayName,
                Kind: entry.Kind,
                EndpointUrl: ResolveProviderEndpoint(entry.ProviderId),
                EnvKeyName: entry.EnvKeyName,
                FreeQuotaNote: entry.FreeQuotaNote,
                Enabled: rt?.Enabled ?? true,
                Configured: configured,
                KeyFromEnv: fromEnv,
                KeyFromRuntime: fromRuntime,
                MaskedKey: MaskSecret(rawKey),
                Priority: rt?.Priority > 0 ? rt.Priority : entry.DefaultPriority,
                ActiveModel: ResolveProviderModel(entry.ProviderId),
                TotalCalls: Interlocked.Read(ref state.TotalCalls),
                SuccessCalls: Interlocked.Read(ref state.SuccessCalls),
                FailureCalls: Interlocked.Read(ref state.FailureCalls),
                TotalPromptTokens: Interlocked.Read(ref state.TotalPromptTokens),
                TotalCompletionTokens: Interlocked.Read(ref state.TotalCompletionTokens),
                TotalTokens: Interlocked.Read(ref state.TotalTokens),
                CooldownUntilUtc: cooldownMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(cooldownMs) : null,
                IsInCooldown: inCooldown,
                LastStatusCode: state.LastStatusCode,
                LastError: state.LastError,
                LastSuccessUtc: lastOkMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(lastOkMs) : null,
                LastLatencyMs: Interlocked.Read(ref state.LastLatencyMs)));
        }

        return new ProviderCascadeSnapshot(
            Mode: ResolveProviderMode(),
            ActiveProvider: GetActiveProviderLabel(),
            GeneratedAtUtc: DateTimeOffset.UtcNow,
            Providers: list);
    }

    public async Task<ProviderPingResult> TestProviderAsync(
        string? providerId = null,
        string? testPrompt = null,
        CancellationToken ct = default)
    {
        var prompt = string.IsNullOrWhiteSpace(testPrompt)
            ? "Trả lời ngắn gọn 1 câu tiếng Việt: Xin chào từ hệ thống định tuyến AI miễn phí."
            : testPrompt.Trim();
        const string sys = "Bạn là trợ lý kiểm tra kết nối LLM. Chỉ trả lời ngắn gọn 1 câu.";
        var emptyTools = Array.Empty<IVinaCopilotTool>();
        var sw = Stopwatch.StartNew();

        LlmDecision? decision;
        if (string.IsNullOrWhiteSpace(providerId) || providerId.Equals("auto", StringComparison.OrdinalIgnoreCase) || providerId.Equals("free-cascade", StringComparison.OrdinalIgnoreCase))
        {
            decision = await InvokeCascadeAsync(prompt, sys, "PersonalOpsHub", emptyTools, null, ignoreCooldownIfAllCooling: true, ct);
        }
        else
        {
            var normalized = NormalizeProviderId(providerId);
            decision = await InvokeSingleProviderAsync(normalized, prompt, sys, "PersonalOpsHub", emptyTools, null, ignoreCooldown: true, ct);
        }

        sw.Stop();
        if (decision is null)
        {
            var lastErr = string.IsNullOrWhiteSpace(providerId) || providerId is "auto" or "free-cascade"
                ? "Không có provider nào cấu hình key hoặc tất cả provider đều lỗi/hết hạn mức."
                : (_telemetry.TryGetValue(NormalizeProviderId(providerId), out var st) && !string.IsNullOrWhiteSpace(st.LastError)
                    ? st.LastError
                    : $"Provider '{providerId}' chưa cấu hình key hoặc không phản hồi.");

            return new ProviderPingResult(
                Ok: false,
                ProviderUsed: providerId ?? "auto",
                ModelUsed: null,
                LatencyMs: sw.ElapsedMilliseconds,
                PromptTokens: 0,
                CompletionTokens: 0,
                TotalTokens: 0,
                ReplyPreview: null,
                Error: lastErr);
        }

        return new ProviderPingResult(
            Ok: true,
            ProviderUsed: decision.ProviderUsed,
            ModelUsed: decision.ModelUsed,
            LatencyMs: sw.ElapsedMilliseconds,
            PromptTokens: decision.PromptTokens,
            CompletionTokens: decision.CompletionTokens,
            TotalTokens: decision.TotalTokens,
            ReplyPreview: decision.TextReply is { Length: > 240 } ? decision.TextReply[..240] : decision.TextReply,
            Error: null);
    }

    /// <summary>
    /// Builds Gemini generateContent tools payload ({ functionDeclarations: [...] }).
    /// </summary>
    public static JsonObject BuildGeminiToolsPayload(IEnumerable<IVinaCopilotTool> tools)
    {
        var declarations = new JsonArray();
        foreach (var tool in tools)
        {
            var props = new JsonObject();
            var required = new JsonArray();

            foreach (var p in tool.Parameters)
            {
                var pObj = new JsonObject
                {
                    ["type"] = MapGeminiType(p.Type),
                    ["description"] = p.Description
                };
                if (p.EnumValues is { Count: > 0 })
                {
                    var enums = new JsonArray();
                    foreach (var ev in p.EnumValues) enums.Add(ev);
                    pObj["enum"] = enums;
                }
                props[p.Name] = pObj;
                if (p.Required)
                {
                    required.Add(p.Name);
                }
            }

            var parameters = new JsonObject
            {
                ["type"] = "OBJECT",
                ["properties"] = props
            };
            if (required.Count > 0)
            {
                parameters["required"] = required;
            }

            declarations.Add(new JsonObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["parameters"] = parameters
            });
        }

        return new JsonObject
        {
            ["functionDeclarations"] = declarations
        };
    }

    /// <summary>
    /// Builds OpenAI /v1/chat/completions tools payload ([{ type: "function", function: ... }]).
    /// </summary>
    public static JsonArray BuildOpenAiToolsPayload(IEnumerable<IVinaCopilotTool> tools)
    {
        var arr = new JsonArray();
        foreach (var tool in tools)
        {
            var props = new JsonObject();
            var required = new JsonArray();

            foreach (var p in tool.Parameters)
            {
                var pObj = new JsonObject
                {
                    ["type"] = MapOpenAiType(p.Type),
                    ["description"] = p.Description
                };
                if (p.EnumValues is { Count: > 0 })
                {
                    var enums = new JsonArray();
                    foreach (var ev in p.EnumValues) enums.Add(ev);
                    pObj["enum"] = enums;
                }
                props[p.Name] = pObj;
                if (p.Required)
                {
                    required.Add(p.Name);
                }
            }

            var parameters = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = props
            };
            if (required.Count > 0)
            {
                parameters["required"] = required;
            }

            arr.Add(new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["parameters"] = parameters
                }
            });
        }
        return arr;
    }

    public async Task<LlmDecision?> TryInvokeAsync(
        string prompt,
        VinaCopilotPersona persona,
        CopilotActorContext actor,
        IReadOnlyList<IVinaCopilotTool> allowedTools,
        CancellationToken ct = default,
        IReadOnlyList<CopilotHistoryMessage>? recentHistory = null,
        string? apiCatalogPrompt = null)
    {
        var active = GetActiveProviderLabel();
        if (active == "fallback")
        {
            return null;
        }

        var sysPrompt = BuildSystemInstruction(persona, actor, allowedTools, apiCatalogPrompt);
        var mode = NormalizeProviderMode(ResolveProviderMode());

        if (mode is "auto" or "free-cascade")
        {
            var cascadeRes = await InvokeCascadeAsync(prompt, sysPrompt, persona.SystemCode, allowedTools, recentHistory, ignoreCooldownIfAllCooling: false, ct);
            if (cascadeRes is not null) return cascadeRes;

            if (!string.IsNullOrWhiteSpace(GetOpenAiKey()))
            {
                var oaiFallback = await CallOpenAiCompatibleAsync(
                    "openai",
                    "https://api.openai.com/v1/chat/completions",
                    GetOpenAiKey()!,
                    GetOpenAiModel(),
                    prompt,
                    sysPrompt,
                    allowedTools,
                    recentHistory,
                    ct);
                if (oaiFallback is not null) return oaiFallback;
            }

            if (!string.IsNullOrWhiteSpace(GetCodeGptKey()) && !string.IsNullOrWhiteSpace(GetCodeGptAgentId()))
            {
                return await CallCodeGptAsync(prompt, sysPrompt, recentHistory, ct);
            }
            return null;
        }

        if (mode == "openai")
        {
            var oaiKey = GetOpenAiKey();
            if (string.IsNullOrWhiteSpace(oaiKey)) return null;
            return await CallOpenAiCompatibleAsync(
                "openai",
                "https://api.openai.com/v1/chat/completions",
                oaiKey,
                GetOpenAiModel(),
                prompt,
                sysPrompt,
                allowedTools,
                recentHistory,
                ct);
        }

        if (mode == "codegpt")
        {
            return await CallCodeGptAsync(prompt, sysPrompt, recentHistory, ct);
        }

        // Single explicit free provider (cloudflare, groq, gemini, openrouter, cerebras, huggingface)
        var singleRes = await InvokeSingleProviderAsync(mode, prompt, sysPrompt, persona.SystemCode, allowedTools, recentHistory, ignoreCooldown: false, ct);
        if (singleRes is not null) return singleRes;

        // Preserve legacy compatibility when mode == "gemini" and direct key missing/fails but gateway exists
        if (mode == "gemini" && IsProviderConfigured("cloudflare"))
        {
            return await InvokeSingleProviderAsync("cloudflare", prompt, sysPrompt, persona.SystemCode, allowedTools, recentHistory, ignoreCooldown: false, ct);
        }

        return null;
    }

    private async Task<LlmDecision?> InvokeCascadeAsync(
        string prompt,
        string systemInstruction,
        string systemCode,
        IReadOnlyList<IVinaCopilotTool> tools,
        IReadOnlyList<CopilotHistoryMessage>? recentHistory,
        bool ignoreCooldownIfAllCooling,
        CancellationToken ct)
    {
        var ordered = GetOrderedCascadeProviders();
        var eligible = ordered.Where(p => IsProviderConfigured(p.ProviderId)).ToList();
        if (eligible.Count == 0) return null;

        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var anyNonCooling = eligible.Any(p => !IsInCooldown(p.ProviderId, nowMs));

        foreach (var provider in eligible)
        {
            if (ct.IsCancellationRequested) break;
            if (anyNonCooling && IsInCooldown(provider.ProviderId, nowMs)) continue;
            if (!anyNonCooling && !ignoreCooldownIfAllCooling) continue;

            var res = await InvokeSingleProviderAsync(provider.ProviderId, prompt, systemInstruction, systemCode, tools, recentHistory, ignoreCooldown: true, ct);
            if (res is not null) return res;
        }

        return null;
    }

    private async Task<LlmDecision?> InvokeSingleProviderAsync(
        string providerId,
        string prompt,
        string systemInstruction,
        string systemCode,
        IReadOnlyList<IVinaCopilotTool> tools,
        IReadOnlyList<CopilotHistoryMessage>? recentHistory,
        bool ignoreCooldown,
        CancellationToken ct)
    {
        var id = NormalizeProviderId(providerId);
        if (!IsProviderConfigured(id)) return null;

        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (!ignoreCooldown && IsInCooldown(id, nowMs)) return null;

        return id switch
        {
            "cloudflare" => await CallGeminiGatewayAsync(prompt, systemInstruction, systemCode, tools, recentHistory, ct),
            "gemini" => await CallGeminiDirectCascadeAsync(prompt, systemInstruction, tools, recentHistory, ct),
            "groq" => await CallOpenAiCompatByCatalogAsync("groq", prompt, systemInstruction, tools, recentHistory, ct),
            "openrouter" => await CallOpenAiCompatByCatalogAsync("openrouter", prompt, systemInstruction, tools, recentHistory, ct, new Dictionary<string, string>
            {
                ["HTTP-Referer"] = "https://vinacore-personalopshub.vercel.app",
                ["X-Title"] = "VinaCore PersonalOpsHub"
            }),
            "cerebras" => await CallOpenAiCompatByCatalogAsync("cerebras", prompt, systemInstruction, tools, recentHistory, ct),
            "huggingface" => await CallOpenAiCompatByCatalogAsync("huggingface", prompt, systemInstruction, tools, recentHistory, ct),
            _ => null
        };
    }

    private Task<LlmDecision?> CallOpenAiCompatByCatalogAsync(
        string providerId,
        string prompt,
        string systemInstruction,
        IReadOnlyList<IVinaCopilotTool> tools,
        IReadOnlyList<CopilotHistoryMessage>? recentHistory,
        CancellationToken ct,
        Dictionary<string, string>? extraHeaders = null)
    {
        var (key, _, _) = ResolveProviderSecretAndSource(providerId);
        if (string.IsNullOrWhiteSpace(key)) return Task.FromResult<LlmDecision?>(null);

        var endpoint = ResolveProviderEndpoint(providerId);
        var model = ResolveProviderModel(providerId);
        return CallOpenAiCompatibleAsync(providerId, endpoint, key, model, prompt, systemInstruction, tools, recentHistory, ct, extraHeaders);
    }

    private async Task<LlmDecision?> CallGeminiDirectCascadeAsync(
        string prompt,
        string systemInstruction,
        IReadOnlyList<IVinaCopilotTool> tools,
        IReadOnlyList<CopilotHistoryMessage>? recentHistory,
        CancellationToken ct)
    {
        var directKey = GetGeminiKey();
        if (string.IsNullOrWhiteSpace(directKey)) return null;

        var preferredModel = ResolveProviderModel("gemini");
        var models = new List<string>();
        if (!string.IsNullOrWhiteSpace(preferredModel)) models.Add(preferredModel);
        if (!models.Contains(DefaultGeminiModel, StringComparer.OrdinalIgnoreCase)) models.Add(DefaultGeminiModel);
        if (!models.Contains(FallbackGeminiModel, StringComparer.OrdinalIgnoreCase)) models.Add(FallbackGeminiModel);

        foreach (var model in models)
        {
            if (ct.IsCancellationRequested) break;
            var res = await CallGeminiEndpointAsync("gemini", "gemini", directKey, null, model, prompt, systemInstruction, "VinaCore", tools, recentHistory, ct);
            if (res is not null) return res;
        }
        return null;
    }

    private async Task<LlmDecision?> CallGeminiGatewayAsync(
        string prompt,
        string systemInstruction,
        string systemCode,
        IReadOnlyList<IVinaCopilotTool> tools,
        IReadOnlyList<CopilotHistoryMessage>? recentHistory,
        CancellationToken ct)
    {
        var gatewayUrl = GetAiGatewayUrl();
        if (string.IsNullOrWhiteSpace(gatewayUrl)) return null;
        var model = ResolveProviderModel("cloudflare");
        return await CallGeminiEndpointAsync("cloudflare", "gemini-gateway", null, gatewayUrl, model, prompt, systemInstruction, systemCode, tools, recentHistory, ct);
    }

    private async Task<LlmDecision?> CallGeminiEndpointAsync(
        string telemetryId,
        string providerLabel,
        string? directKey,
        string? gatewayUrl,
        string model,
        string prompt,
        string systemInstruction,
        string systemCode,
        IReadOnlyList<IVinaCopilotTool> tools,
        IReadOnlyList<CopilotHistoryMessage>? recentHistory,
        CancellationToken ct)
    {
        var contents = new JsonArray();
        if (recentHistory is { Count: > 0 })
        {
            foreach (var h in recentHistory.TakeLast(6))
            {
                if (string.IsNullOrWhiteSpace(h.Content)) continue;
                var role = h.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase) ? "model" : "user";
                contents.Add(new JsonObject
                {
                    ["role"] = role,
                    ["parts"] = new JsonArray { new JsonObject { ["text"] = h.Content.Length > 800 ? h.Content[..800] : h.Content } }
                });
            }
        }

        contents.Add(new JsonObject
        {
            ["role"] = "user",
            ["parts"] = new JsonArray { new JsonObject { ["text"] = prompt } }
        });

        var body = new JsonObject
        {
            ["systemInstruction"] = new JsonObject
            {
                ["parts"] = new JsonArray { new JsonObject { ["text"] = systemInstruction } }
            },
            ["contents"] = contents,
            ["generationConfig"] = new JsonObject
            {
                ["temperature"] = 0.35,
                ["maxOutputTokens"] = 1024
            }
        };

        if (tools.Count > 0)
        {
            body["tools"] = new JsonArray { BuildGeminiToolsPayload(tools) };
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(22));

        var sw = Stopwatch.StartNew();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                HttpResponseMessage resp;
                if (!string.IsNullOrWhiteSpace(directKey))
                {
                    var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(directKey)}";
                    using var req = new HttpRequestMessage(HttpMethod.Post, url)
                    {
                        Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
                    };
                    resp = await _http.SendAsync(req, timeoutCts.Token);
                }
                else
                {
                    body["model"] = model;
                    using var req = new HttpRequestMessage(HttpMethod.Post, gatewayUrl!)
                    {
                        Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
                    };
                    req.Headers.TryAddWithoutValidation("X-Vina-System", string.IsNullOrWhiteSpace(systemCode) ? "MiniSSO" : systemCode);
                    resp = await _http.SendAsync(req, timeoutCts.Token);
                }

                using (resp)
                {
                    var code = (int)resp.StatusCode;
                    if (!resp.IsSuccessStatusCode)
                    {
                        if (attempt == 0 && (code == 503 || code == 504))
                        {
                            await Task.Delay(350, timeoutCts.Token);
                            continue;
                        }
                        RecordFailure(telemetryId, code, $"HTTP {code}", sw.ElapsedMilliseconds);
                        return null;
                    }

                    var json = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
                    using var doc = JsonDocument.Parse(json);

                    var (pt, ctTokens, tt) = ExtractGeminiUsage(doc.RootElement);
                    if (!doc.RootElement.TryGetProperty("candidates", out var cands) || cands.GetArrayLength() == 0)
                    {
                        RecordFailure(telemetryId, code, "Phản hồi Gemini không có candidates", sw.ElapsedMilliseconds);
                        return null;
                    }

                    var parts = cands[0].GetProperty("content").GetProperty("parts");
                    string? text = null;
                    foreach (var part in parts.EnumerateArray())
                    {
                        if (part.TryGetProperty("functionCall", out var fnCall))
                        {
                            var toolName = fnCall.GetProperty("name").GetString();
                            var args = fnCall.TryGetProperty("args", out var argsEl)
                                ? ParseJsonObjectArgs(argsEl)
                                : new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

                            RecordSuccess(telemetryId, code, pt, ctTokens, tt, sw.ElapsedMilliseconds);
                            return new LlmDecision(providerLabel, toolName, args, null, pt, ctTokens, tt, model);
                        }

                        if (part.TryGetProperty("text", out var tEl))
                        {
                            text = tEl.GetString();
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        RecordSuccess(telemetryId, code, pt, ctTokens, tt, sw.ElapsedMilliseconds);
                        return new LlmDecision(providerLabel, null, new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase), text.Trim(), pt, ctTokens, tt, model);
                    }

                    RecordFailure(telemetryId, code, "Phản hồi rỗng", sw.ElapsedMilliseconds);
                    return null;
                }
            }
            catch (Exception ex)
            {
                if (attempt == 0 && !timeoutCts.IsCancellationRequested)
                {
                    try { await Task.Delay(350, timeoutCts.Token); continue; } catch { }
                }
                RecordFailure(telemetryId, 0, ex.Message, sw.ElapsedMilliseconds);
                return null;
            }
        }
        return null;
    }

    /// <summary>
    /// Shared parameterized OpenAI-compatible REST caller for Groq, OpenRouter, Cerebras, HuggingFace Router, and OpenAI.
    /// Handles 429/402/5xx failover + cooldowns + token usage telemetry cleanly without code duplication.
    /// </summary>
    private async Task<LlmDecision?> CallOpenAiCompatibleAsync(
        string providerId,
        string endpointUrl,
        string apiKey,
        string model,
        string prompt,
        string systemInstruction,
        IReadOnlyList<IVinaCopilotTool> tools,
        IReadOnlyList<CopilotHistoryMessage>? recentHistory,
        CancellationToken ct,
        Dictionary<string, string>? extraHeaders = null)
    {
        var messages = new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = systemInstruction }
        };

        if (recentHistory is { Count: > 0 })
        {
            foreach (var h in recentHistory.TakeLast(6))
            {
                if (string.IsNullOrWhiteSpace(h.Content)) continue;
                var role = h.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase) ? "assistant" : "user";
                messages.Add(new JsonObject { ["role"] = role, ["content"] = h.Content });
            }
        }
        messages.Add(new JsonObject { ["role"] = "user", ["content"] = prompt });

        var body = new JsonObject
        {
            ["model"] = model,
            ["temperature"] = 0.35,
            ["max_tokens"] = 1024,
            ["messages"] = messages
        };
        if (tools.Count > 0)
        {
            body["tools"] = BuildOpenAiToolsPayload(tools);
            body["tool_choice"] = "auto";
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(18));

        var sw = Stopwatch.StartNew();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, endpointUrl)
                {
                    Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                if (extraHeaders is not null)
                {
                    foreach (var kv in extraHeaders)
                    {
                        req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
                    }
                }

                using var resp = await _http.SendAsync(req, timeoutCts.Token);
                var code = (int)resp.StatusCode;
                if (!resp.IsSuccessStatusCode)
                {
                    // Immediately failover on rate-limit / quota / billing codes (429/402); brief retry once on 503/504
                    if (attempt == 0 && (code == 503 || code == 504))
                    {
                        await Task.Delay(350, timeoutCts.Token);
                        continue;
                    }
                    var errBody = string.Empty;
                    try
                    {
                        errBody = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
                    }
                    catch { }
                    var brief = string.IsNullOrWhiteSpace(errBody)
                        ? $"HTTP {code}"
                        : $"HTTP {code}: {(errBody.Length > 140 ? errBody[..140] : errBody)}";
                    RecordFailure(providerId, code, brief, sw.ElapsedMilliseconds);
                    return null;
                }

                var json = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
                using var doc = JsonDocument.Parse(json);
                var (pt, ctTokens, tt) = ExtractOpenAiUsage(doc.RootElement);

                if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
                {
                    RecordFailure(providerId, code, "Phản hồi không có choices", sw.ElapsedMilliseconds);
                    return null;
                }

                var msg = choices[0].GetProperty("message");
                if (msg.TryGetProperty("tool_calls", out var toolCalls) && toolCalls.GetArrayLength() > 0)
                {
                    var firstFn = toolCalls[0].GetProperty("function");
                    var toolName = firstFn.GetProperty("name").GetString();
                    var rawArgs = firstFn.TryGetProperty("arguments", out var argStrEl)
                        ? argStrEl.GetString()
                        : "{}";

                    var args = ParseJsonStringArgs(rawArgs);
                    RecordSuccess(providerId, code, pt, ctTokens, tt, sw.ElapsedMilliseconds);
                    return new LlmDecision(providerId, toolName, args, null, pt, ctTokens, tt, model);
                }

                var content = msg.TryGetProperty("content", out var contentEl) ? contentEl.GetString() : null;
                if (!string.IsNullOrWhiteSpace(content))
                {
                    RecordSuccess(providerId, code, pt, ctTokens, tt, sw.ElapsedMilliseconds);
                    return new LlmDecision(providerId, null, new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase), content.Trim(), pt, ctTokens, tt, model);
                }

                RecordFailure(providerId, code, "Nội dung phản hồi rỗng", sw.ElapsedMilliseconds);
                return null;
            }
            catch (Exception ex)
            {
                if (attempt == 0 && !timeoutCts.IsCancellationRequested)
                {
                    try { await Task.Delay(350, timeoutCts.Token); continue; } catch { }
                }
                RecordFailure(providerId, 0, ex.Message, sw.ElapsedMilliseconds);
                return null;
            }
        }

        return null;
    }

    private async Task<LlmDecision?> CallCodeGptAsync(
        string prompt,
        string systemInstruction,
        IReadOnlyList<CopilotHistoryMessage>? recentHistory,
        CancellationToken ct)
    {
        var apiKey = GetCodeGptKey();
        var agentId = GetCodeGptAgentId();
        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(agentId)) return null;

        var messages = new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = systemInstruction }
        };

        if (recentHistory is { Count: > 0 })
        {
            foreach (var h in recentHistory.TakeLast(6))
            {
                if (string.IsNullOrWhiteSpace(h.Content)) continue;
                var role = h.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase) ? "assistant" : "user";
                messages.Add(new JsonObject { ["role"] = role, ["content"] = h.Content.Length > 800 ? h.Content[..800] : h.Content });
            }
        }
        messages.Add(new JsonObject { ["role"] = "user", ["content"] = prompt });

        var body = new JsonObject
        {
            ["agentId"] = agentId.Trim(),
            ["stream"] = false,
            ["format"] = "json",
            ["messages"] = messages
        };

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, GetCodeGptApiUrl())
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var resp = await _http.SendAsync(req, timeoutCts.Token);
            if (!resp.IsSuccessStatusCode) return null;

            var json = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
            {
                return null;
            }

            var msg = choices[0].GetProperty("message");
            var content = msg.TryGetProperty("content", out var contentEl) ? contentEl.GetString() : null;
            return !string.IsNullOrWhiteSpace(content)
                ? new LlmDecision("codegpt", null, new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase), content.Trim())
                : null;
        }
        catch
        {
            return null;
        }
    }

    private IReadOnlyList<FreeProviderCatalogEntry> GetOrderedCascadeProviders()
    {
        return FreeCascadeCatalog
            .OrderBy(p => _runtimeOverrides.TryGetValue(p.ProviderId, out var rt) && rt.Priority > 0 ? rt.Priority : p.DefaultPriority)
            .ThenBy(p => p.DefaultPriority)
            .ToList();
    }

    private bool IsProviderConfigured(string providerId)
    {
        var id = NormalizeProviderId(providerId);
        if (_runtimeOverrides.TryGetValue(id, out var rt) && !rt.Enabled)
        {
            return false;
        }

        if (id == "cloudflare")
        {
            return !string.IsNullOrWhiteSpace(GetAiGatewayUrl());
        }

        var (key, _, _) = ResolveProviderSecretAndSource(id);
        return !string.IsNullOrWhiteSpace(key);
    }

    private (string? Secret, bool FromEnv, bool FromRuntime) ResolveProviderSecretAndSource(string providerId)
    {
        var id = NormalizeProviderId(providerId);
        if (_runtimeOverrides.TryGetValue(id, out var rt) && !string.IsNullOrWhiteSpace(rt.ApiKey))
        {
            return (rt.ApiKey.Trim(), false, true);
        }

        string? envVal = id switch
        {
            "cloudflare" => GetAiGatewayUrl(),
            "groq" => Environment.GetEnvironmentVariable("GROQ_API_KEY"),
            "gemini" => !string.IsNullOrWhiteSpace(_options.GeminiApiKey) ? _options.GeminiApiKey : Environment.GetEnvironmentVariable("GEMINI_API_KEY"),
            "openrouter" => Environment.GetEnvironmentVariable("OPENROUTER_API_KEY"),
            "cerebras" => Environment.GetEnvironmentVariable("CEREBRAS_API_KEY"),
            "huggingface" => Environment.GetEnvironmentVariable("HF_TOKEN") ?? Environment.GetEnvironmentVariable("HUGGINGFACE_API_KEY"),
            "openai" => GetOpenAiKey(),
            _ => null
        };

        if (!string.IsNullOrWhiteSpace(envVal))
        {
            return (envVal.Trim(), true, false);
        }
        return (null, false, false);
    }

    private string ResolveProviderModel(string providerId)
    {
        var id = NormalizeProviderId(providerId);
        if (_runtimeOverrides.TryGetValue(id, out var rt) && !string.IsNullOrWhiteSpace(rt.Model))
        {
            return rt.Model.Trim();
        }

        return id switch
        {
            "cloudflare" => Environment.GetEnvironmentVariable("AI_GATEWAY_MODEL") ?? DefaultGeminiModel,
            "groq" => Environment.GetEnvironmentVariable("GROQ_MODEL") ?? DefaultGroqModel,
            "gemini" => !string.IsNullOrWhiteSpace(_options.GeminiModel)
                ? _options.GeminiModel
                : (Environment.GetEnvironmentVariable("GEMINI_MODEL") ?? DefaultGeminiModel),
            "openrouter" => Environment.GetEnvironmentVariable("OPENROUTER_MODEL") ?? DefaultOpenRouterModel,
            "cerebras" => Environment.GetEnvironmentVariable("CEREBRAS_MODEL") ?? DefaultCerebrasModel,
            "huggingface" => Environment.GetEnvironmentVariable("HF_MODEL") ?? DefaultHuggingFaceModel,
            _ => DefaultGeminiModel
        };
    }

    private string ResolveProviderEndpoint(string providerId)
    {
        var id = NormalizeProviderId(providerId);
        if (_runtimeOverrides.TryGetValue(id, out var rt) && !string.IsNullOrWhiteSpace(rt.CustomUrl))
        {
            return rt.CustomUrl.Trim();
        }

        if (id == "cloudflare")
        {
            return GetAiGatewayUrl() ?? DefaultAiGatewayUrl;
        }

        return FreeCascadeCatalog.FirstOrDefault(x => x.ProviderId == id)?.EndpointUrl ?? string.Empty;
    }

    private static bool IsInCooldown(string providerId, long nowMs)
    {
        return _telemetry.TryGetValue(providerId, out var st) && Interlocked.Read(ref st.CooldownUntilUnixMs) > nowMs;
    }

    private static void RecordSuccess(string providerId, int statusCode, int promptTokens, int completionTokens, int totalTokens, long latencyMs)
    {
        var st = _telemetry.GetOrAdd(providerId, _ => new ProviderTelemetryState());
        Interlocked.Increment(ref st.TotalCalls);
        Interlocked.Increment(ref st.SuccessCalls);
        Interlocked.Add(ref st.TotalPromptTokens, promptTokens);
        Interlocked.Add(ref st.TotalCompletionTokens, completionTokens);
        Interlocked.Add(ref st.TotalTokens, totalTokens > 0 ? totalTokens : (promptTokens + completionTokens));
        Interlocked.Exchange(ref st.CooldownUntilUnixMs, 0);
        Interlocked.Exchange(ref st.LastSuccessUnixMs, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        Interlocked.Exchange(ref st.LastLatencyMs, latencyMs);
        st.LastStatusCode = statusCode;
        st.LastError = null;
    }

    private static void RecordFailure(string providerId, int statusCode, string error, long latencyMs)
    {
        var st = _telemetry.GetOrAdd(providerId, _ => new ProviderTelemetryState());
        Interlocked.Increment(ref st.TotalCalls);
        Interlocked.Increment(ref st.FailureCalls);
        Interlocked.Exchange(ref st.LastLatencyMs, latencyMs);
        st.LastStatusCode = statusCode;
        st.LastError = error.Length > 200 ? error[..200] : error;

        if (statusCode is 429 or 402 or >= 500)
        {
            var cooldownSec = statusCode == 402 ? 300 : (statusCode == 429 ? 60 : 30);
            var until = DateTimeOffset.UtcNow.AddSeconds(cooldownSec).ToUnixTimeMilliseconds();
            Interlocked.Exchange(ref st.CooldownUntilUnixMs, until);
        }
    }

    private static (int PromptTokens, int CompletionTokens, int TotalTokens) ExtractOpenAiUsage(JsonElement root)
    {
        if (!root.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
        {
            return (0, 0, 0);
        }
        var pt = usage.TryGetProperty("prompt_tokens", out var pEl) && pEl.TryGetInt32(out var pv) ? pv : 0;
        var ct = usage.TryGetProperty("completion_tokens", out var cEl) && cEl.TryGetInt32(out var cv) ? cv : 0;
        var tt = usage.TryGetProperty("total_tokens", out var tEl) && tEl.TryGetInt32(out var tv) ? tv : (pt + ct);
        return (pt, ct, tt);
    }

    private static (int PromptTokens, int CompletionTokens, int TotalTokens) ExtractGeminiUsage(JsonElement root)
    {
        if (!root.TryGetProperty("usageMetadata", out var usage) || usage.ValueKind != JsonValueKind.Object)
        {
            return (0, 0, 0);
        }
        var pt = usage.TryGetProperty("promptTokenCount", out var pEl) && pEl.TryGetInt32(out var pv) ? pv : 0;
        var ct = usage.TryGetProperty("candidatesTokenCount", out var cEl) && cEl.TryGetInt32(out var cv) ? cv : 0;
        var tt = usage.TryGetProperty("totalTokenCount", out var tEl) && tEl.TryGetInt32(out var tv) ? tv : (pt + ct);
        return (pt, ct, tt);
    }

    private static string? MaskSecret(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var t = raw.Trim();
        if (t.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return t;
        if (t.Length <= 8) return "****";
        return $"{t[..4]}...{t[^4..]}";
    }

    private static string NormalizeProviderId(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "gemini-gateway" or "gateway" or "cf" or "cloudflare" => "cloudflare",
        "hf" or "huggingface" => "huggingface",
        "or" or "openrouter" => "openrouter",
        var s => s
    };

    private static string NormalizeProviderMode(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "" or "auto" or "free-cascade" or "cascade" => "auto",
        "gemini-gateway" or "gateway" or "cf" or "cloudflare" => "cloudflare",
        "hf" or "huggingface" => "huggingface",
        var s => s
    };

    private static int GetDefaultPriority(string providerId) =>
        FreeCascadeCatalog.FirstOrDefault(x => x.ProviderId == providerId)?.DefaultPriority ?? 99;

    private string? GetCodeGptKey() =>
        !string.IsNullOrWhiteSpace(_options.CodeGptApiKey)
            ? _options.CodeGptApiKey
            : Environment.GetEnvironmentVariable("CODEGPT_API_KEY");

    private string? GetCodeGptAgentId() =>
        !string.IsNullOrWhiteSpace(_options.CodeGptAgentId)
            ? _options.CodeGptAgentId
            : Environment.GetEnvironmentVariable("CODEGPT_AGENT_ID");

    private string GetCodeGptApiUrl() =>
        !string.IsNullOrWhiteSpace(_options.CodeGptApiUrl)
            ? _options.CodeGptApiUrl.Trim()
            : (Environment.GetEnvironmentVariable("CODEGPT_API_URL")?.Trim() is { Length: > 0 } envUrl
                ? envUrl
                : DefaultCodeGptApiUrl);

    private string? GetGeminiKey()
    {
        if (_runtimeOverrides.TryGetValue("gemini", out var rt) && !string.IsNullOrWhiteSpace(rt.ApiKey))
        {
            return rt.ApiKey.Trim();
        }
        return !string.IsNullOrWhiteSpace(_options.GeminiApiKey)
            ? _options.GeminiApiKey
            : Environment.GetEnvironmentVariable("GEMINI_API_KEY");
    }

    private string? GetAiGatewayUrl()
    {
        if (_runtimeOverrides.TryGetValue("cloudflare", out var rt))
        {
            if (!rt.Enabled) return null;
            if (!string.IsNullOrWhiteSpace(rt.CustomUrl)) return rt.CustomUrl.Trim();
            if (!string.IsNullOrWhiteSpace(rt.ApiKey) && rt.ApiKey.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                return rt.ApiKey.Trim();
            }
        }

        var configured = !string.IsNullOrWhiteSpace(_options.AiGatewayUrl)
            ? _options.AiGatewayUrl
            : Environment.GetEnvironmentVariable("AI_GATEWAY_URL");

        if (!string.IsNullOrWhiteSpace(configured))
        {
            var trimmed = configured.Trim();
            if (trimmed.Equals("off", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("none", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("false", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            return trimmed;
        }

        // Automatically use Cloudflare Central AI Gateway on Render cloud containers (zero manual env edits across 39 services)
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("RENDER")) ||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("RENDER_SERVICE_NAME")))
        {
            return DefaultAiGatewayUrl;
        }

        // Also allow explicit runtime activation from PersonalOpsHub Free Token Router UI
        if (rt is { Enabled: true } && _runtimeOverrides.ContainsKey("cloudflare"))
        {
            return DefaultAiGatewayUrl;
        }

        return null;
    }

    private string? GetOpenAiKey() =>
        !string.IsNullOrWhiteSpace(_options.OpenAiApiKey)
            ? _options.OpenAiApiKey
            : Environment.GetEnvironmentVariable("OPENAI_API_KEY");

    private string GetOpenAiModel() =>
        !string.IsNullOrWhiteSpace(_options.OpenAiModel)
            ? _options.OpenAiModel
            : (Environment.GetEnvironmentVariable("OPENAI_MODEL") ?? "gpt-4o-mini");

    private static string BuildSystemInstruction(
        VinaCopilotPersona persona,
        CopilotActorContext actor,
        IReadOnlyList<IVinaCopilotTool> allowedTools,
        string? apiCatalogPrompt = null)
    {
        var roles = actor.Roles.Count == 0 ? "User" : string.Join(", ", actor.Roles);
        var custom = string.IsNullOrWhiteSpace(persona.SystemInstruction) ? string.Empty : $" {persona.SystemInstruction}";
        var toolSummary = allowedTools.Count > 0
            ? $" Các công cụ nghiệp vụ có sẵn: {string.Join(", ", allowedTools.Select(t => $"{t.Name} ({t.DisplayName})"))}."
            : string.Empty;
        var apiSection = string.IsNullOrWhiteSpace(apiCatalogPrompt)
            ? string.Empty
            : $"\n\n{apiCatalogPrompt}\nNguyên tắc gọi API: Luôn hiểu rõ chức năng & tham số của API trước khi gọi. " +
              $"Ưu tiên công cụ nghiệp vụ chuyên biệt nếu khớp; với mọi dữ liệu hoặc thao tác khác trong hệ thống, hãy gọi `query_app_api` (cho GET) hoặc `mutate_app_api` (cho POST/PUT/PATCH/DELETE) theo đúng route trong danh mục trên — hệ thống sẽ tự gắn token phiên đăng nhập của tài khoản hiện tại và áp dụng phân quyền RBAC. " +
              $"Nếu cần tìm route chính xác theo từ khóa, gọi `list_available_apis`. TUYỆT ĐỐI không bịa số liệu hoặc hứa 'để tôi kiểm tra sau' mà hãy gọi tool ngay.";

        return $"Bạn là {persona.BotName} — trợ lý AI nghiệp vụ thông minh của hệ thống {persona.SystemCode} ({persona.RoleTitle}) thuộc hệ sinh thái VinaCore. " +
               $"Người dùng hiện tại có vai trò [{roles}]. Luôn trả lời bằng tiếng Việt tự nhiên, sắc bén, rõ từng bước hành động và không trả lời rập khuôn. " +
               $"Khi người dùng yêu cầu tra cứu số liệu thực tế hoặc tạo/duyệt chứng từ trong DB, hãy gọi function tool tương ứng. " +
               $"Khi người dùng hỏi câu hỏi tự do về quy trình, giải thích nghiệp vụ, so sánh phương án hoặc hướng dẫn thao tác, hãy tư vấn trực tiếp sâu sắc dựa trên ngữ cảnh hệ thống.{toolSummary}{custom}{apiSection}";
    }

    private static string MapGeminiType(string type) => type.ToLowerInvariant() switch
    {
        "integer" or "int" => "INTEGER",
        "number" or "decimal" or "double" => "NUMBER",
        "boolean" or "bool" => "BOOLEAN",
        _ => "STRING"
    };

    private static string MapOpenAiType(string type) => type.ToLowerInvariant() switch
    {
        "integer" or "int" => "integer",
        "number" or "decimal" or "double" => "number",
        "boolean" or "bool" => "boolean",
        _ => "string"
    };

    private static Dictionary<string, object?> ParseJsonStringArgs(string? rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        }
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            return ParseJsonObjectArgs(doc.RootElement);
        }
        catch
        {
            return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static Dictionary<string, object?> ParseJsonObjectArgs(JsonElement obj)
    {
        var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (obj.ValueKind != JsonValueKind.Object) return dict;

        foreach (var prop in obj.EnumerateObject())
        {
            dict[prop.Name] = prop.Value.ValueKind switch
            {
                JsonValueKind.String => prop.Value.GetString(),
                JsonValueKind.Number => prop.Value.TryGetInt64(out var l) ? l : prop.Value.GetDouble(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                _ => prop.Value.GetRawText()
            };
        }
        return dict;
    }
}
