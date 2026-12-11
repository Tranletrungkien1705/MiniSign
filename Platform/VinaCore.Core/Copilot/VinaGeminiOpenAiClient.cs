using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VinaCore.Core.Copilot;

public sealed record LlmDecision(
    string ProviderUsed,
    string? ToolName,
    Dictionary<string, object?> Arguments,
    string? TextReply);

/// <summary>
/// Native Google Gemini + OpenAI + CodeGPT REST function-calling & multi-turn conversational client
/// controlled by AI_PROVIDER=gemini|openai|codegpt|auto, with automatic Cloudflare Central AI Gateway
/// support on Render production containers (zero hardcoded API keys in source/git).
/// </summary>
public sealed class VinaGeminiOpenAiClient
{
    public const string DefaultAiGatewayUrl = "https://vinacore-edge-gateway.kientlt59.workers.dev/edge/ai/chat";
    public const string DefaultGeminiModel = "gemini-3.5-flash";
    public const string DefaultCodeGptApiUrl = "https://api-beta.codegpt.co/api/v1/chat/completions";

    private readonly HttpClient _http;
    private readonly VinaCopilotOptions _options;

    public VinaGeminiOpenAiClient(HttpClient httpClient, VinaCopilotOptions options)
    {
        _http = httpClient;
        _options = options;
    }

    public string ResolveProviderMode()
    {
        var raw = !string.IsNullOrWhiteSpace(_options.AiProvider)
            ? _options.AiProvider
            : Environment.GetEnvironmentVariable("AI_PROVIDER");

        return string.IsNullOrWhiteSpace(raw) ? "auto" : raw.Trim().ToLowerInvariant();
    }

    public string GetActiveProviderLabel()
    {
        var mode = ResolveProviderMode();
        var hasGeminiDirect = !string.IsNullOrWhiteSpace(GetGeminiKey());
        var hasGeminiGateway = !string.IsNullOrWhiteSpace(GetAiGatewayUrl());
        var hasGemini = hasGeminiDirect || hasGeminiGateway;
        var hasOpenAi = !string.IsNullOrWhiteSpace(GetOpenAiKey());
        var hasCodeGpt = !string.IsNullOrWhiteSpace(GetCodeGptKey()) && !string.IsNullOrWhiteSpace(GetCodeGptAgentId());

        return mode switch
        {
            "gemini" => hasGemini ? (hasGeminiDirect ? "gemini" : "gemini-gateway") : "fallback",
            "openai" => hasOpenAi ? "openai" : "fallback",
            "codegpt" => hasCodeGpt ? "codegpt" : "fallback",
            _ => hasGemini
                ? (hasGeminiDirect ? "gemini" : "gemini-gateway")
                : (hasOpenAi ? "openai" : (hasCodeGpt ? "codegpt" : "fallback"))
        };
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

        if (active is "gemini" or "gemini-gateway")
        {
            var gem = await CallGeminiAsync(prompt, sysPrompt, persona.SystemCode, allowedTools, recentHistory, ct);
            if (gem is not null) return gem;

            if (ResolveProviderMode() == "auto")
            {
                if (!string.IsNullOrWhiteSpace(GetOpenAiKey()))
                {
                    var oaiFallback = await CallOpenAiAsync(prompt, sysPrompt, allowedTools, recentHistory, ct);
                    if (oaiFallback is not null) return oaiFallback;
                }
                if (!string.IsNullOrWhiteSpace(GetCodeGptKey()) && !string.IsNullOrWhiteSpace(GetCodeGptAgentId()))
                {
                    return await CallCodeGptAsync(prompt, sysPrompt, recentHistory, ct);
                }
            }
            return null;
        }

        if (active == "openai")
        {
            var oai = await CallOpenAiAsync(prompt, sysPrompt, allowedTools, recentHistory, ct);
            if (oai is not null) return oai;

            if (ResolveProviderMode() == "auto")
            {
                if (!string.IsNullOrWhiteSpace(GetGeminiKey()) || !string.IsNullOrWhiteSpace(GetAiGatewayUrl()))
                {
                    var gemFallback = await CallGeminiAsync(prompt, sysPrompt, persona.SystemCode, allowedTools, recentHistory, ct);
                    if (gemFallback is not null) return gemFallback;
                }
                if (!string.IsNullOrWhiteSpace(GetCodeGptKey()) && !string.IsNullOrWhiteSpace(GetCodeGptAgentId()))
                {
                    return await CallCodeGptAsync(prompt, sysPrompt, recentHistory, ct);
                }
            }
            return null;
        }

        if (active == "codegpt")
        {
            return await CallCodeGptAsync(prompt, sysPrompt, recentHistory, ct);
        }

        return null;
    }

    private async Task<LlmDecision?> CallGeminiAsync(
        string prompt,
        string systemInstruction,
        string systemCode,
        IReadOnlyList<IVinaCopilotTool> tools,
        IReadOnlyList<CopilotHistoryMessage>? recentHistory,
        CancellationToken ct)
    {
        var directKey = GetGeminiKey();
        var gatewayUrl = GetAiGatewayUrl();
        if (string.IsNullOrWhiteSpace(directKey) && string.IsNullOrWhiteSpace(gatewayUrl))
        {
            return null;
        }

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

        var model = GetGeminiModel();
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
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(24));

        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                HttpResponseMessage resp;
                string providerLabel;
                if (!string.IsNullOrWhiteSpace(directKey))
                {
                    var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(directKey)}";
                    using var req = new HttpRequestMessage(HttpMethod.Post, url)
                    {
                        Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
                    };
                    resp = await _http.SendAsync(req, timeoutCts.Token);
                    providerLabel = "gemini";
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
                    providerLabel = "gemini-gateway";
                }

                using (resp)
                {
                    var code = (int)resp.StatusCode;
                    if (!resp.IsSuccessStatusCode)
                    {
                        if (attempt == 0 && (code == 429 || code == 503 || code == 504))
                        {
                            await Task.Delay(400, timeoutCts.Token);
                            continue;
                        }
                        return null;
                    }

                    var json = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
                    using var doc = JsonDocument.Parse(json);
                    if (!doc.RootElement.TryGetProperty("candidates", out var cands) || cands.GetArrayLength() == 0)
                    {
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

                            return new LlmDecision(providerLabel, toolName, args, null);
                        }

                        if (part.TryGetProperty("text", out var tEl))
                        {
                            text = tEl.GetString();
                        }
                    }

                    return !string.IsNullOrWhiteSpace(text)
                        ? new LlmDecision(providerLabel, null, new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase), text.Trim())
                        : null;
                }
            }
            catch
            {
                if (attempt == 0 && !timeoutCts.IsCancellationRequested)
                {
                    try { await Task.Delay(400, timeoutCts.Token); continue; } catch { }
                }
                return null;
            }
        }
        return null;
    }

    private async Task<LlmDecision?> CallOpenAiAsync(
        string prompt,
        string systemInstruction,
        IReadOnlyList<IVinaCopilotTool> tools,
        IReadOnlyList<CopilotHistoryMessage>? recentHistory,
        CancellationToken ct)
    {
        var apiKey = GetOpenAiKey();
        if (string.IsNullOrWhiteSpace(apiKey)) return null;

        var model = GetOpenAiModel();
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
            ["messages"] = messages
        };
        if (tools.Count > 0)
        {
            body["tools"] = BuildOpenAiToolsPayload(tools);
            body["tool_choice"] = "auto";
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(18));

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/chat/completions")
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            using var resp = await _http.SendAsync(req, timeoutCts.Token);
            if (!resp.IsSuccessStatusCode) return null;

            var json = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
            {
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
                return new LlmDecision("openai", toolName, args, null);
            }

            var content = msg.TryGetProperty("content", out var contentEl) ? contentEl.GetString() : null;
            return !string.IsNullOrWhiteSpace(content)
                ? new LlmDecision("openai", null, new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase), content.Trim())
                : null;
        }
        catch
        {
            return null;
        }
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

    private string? GetGeminiKey() =>
        !string.IsNullOrWhiteSpace(_options.GeminiApiKey)
            ? _options.GeminiApiKey
            : Environment.GetEnvironmentVariable("GEMINI_API_KEY");

    private string? GetAiGatewayUrl()
    {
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

        return null;
    }

    private string GetGeminiModel() =>
        !string.IsNullOrWhiteSpace(_options.GeminiModel)
            ? _options.GeminiModel
            : (Environment.GetEnvironmentVariable("GEMINI_MODEL") ?? DefaultGeminiModel);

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
