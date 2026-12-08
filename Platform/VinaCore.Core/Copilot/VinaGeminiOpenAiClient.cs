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
/// Native Google Gemini + OpenAI REST function-calling client controlled by AI_PROVIDER=gemini|openai|auto.
/// </summary>
public sealed class VinaGeminiOpenAiClient
{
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
        var geminiKey = GetGeminiKey();
        var openAiKey = GetOpenAiKey();

        return mode switch
        {
            "gemini" => !string.IsNullOrWhiteSpace(geminiKey) ? "gemini" : "fallback",
            "openai" => !string.IsNullOrWhiteSpace(openAiKey) ? "openai" : "fallback",
            _ => !string.IsNullOrWhiteSpace(geminiKey)
                ? "gemini"
                : (!string.IsNullOrWhiteSpace(openAiKey) ? "openai" : "fallback")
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
        CancellationToken ct = default)
    {
        var active = GetActiveProviderLabel();
        if (active == "fallback" || allowedTools.Count == 0)
        {
            return null;
        }

        var sysPrompt = BuildSystemInstruction(persona, actor);

        if (active == "gemini")
        {
            var gem = await CallGeminiAsync(prompt, sysPrompt, allowedTools, ct);
            if (gem is not null) return gem;

            // If auto mode and Gemini failed, try OpenAI if available
            if (ResolveProviderMode() == "auto" && !string.IsNullOrWhiteSpace(GetOpenAiKey()))
            {
                return await CallOpenAiAsync(prompt, sysPrompt, allowedTools, ct);
            }
            return null;
        }

        if (active == "openai")
        {
            var oai = await CallOpenAiAsync(prompt, sysPrompt, allowedTools, ct);
            if (oai is not null) return oai;

            if (ResolveProviderMode() == "auto" && !string.IsNullOrWhiteSpace(GetGeminiKey()))
            {
                return await CallGeminiAsync(prompt, sysPrompt, allowedTools, ct);
            }
        }

        return null;
    }

    private async Task<LlmDecision?> CallGeminiAsync(
        string prompt,
        string systemInstruction,
        IReadOnlyList<IVinaCopilotTool> tools,
        CancellationToken ct)
    {
        var apiKey = GetGeminiKey();
        if (string.IsNullOrWhiteSpace(apiKey)) return null;

        var model = GetGeminiModel();
        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(apiKey)}";

        var body = new JsonObject
        {
            ["systemInstruction"] = new JsonObject
            {
                ["parts"] = new JsonArray { new JsonObject { ["text"] = systemInstruction } }
            },
            ["contents"] = new JsonArray
            {
                new JsonObject
                {
                    ["role"] = "user",
                    ["parts"] = new JsonArray { new JsonObject { ["text"] = prompt } }
                }
            },
            ["tools"] = new JsonArray { BuildGeminiToolsPayload(tools) },
            ["generationConfig"] = new JsonObject { ["temperature"] = 0.1 }
        };

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
            };
            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;

            var json = await resp.Content.ReadAsStringAsync(ct);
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

                    return new LlmDecision("gemini", toolName, args, null);
                }

                if (part.TryGetProperty("text", out var tEl))
                {
                    text = tEl.GetString();
                }
            }

            return text is not null
                ? new LlmDecision("gemini", null, new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase), text)
                : null;
        }
        catch
        {
            return null;
        }
    }

    private async Task<LlmDecision?> CallOpenAiAsync(
        string prompt,
        string systemInstruction,
        IReadOnlyList<IVinaCopilotTool> tools,
        CancellationToken ct)
    {
        var apiKey = GetOpenAiKey();
        if (string.IsNullOrWhiteSpace(apiKey)) return null;

        var model = GetOpenAiModel();
        var body = new JsonObject
        {
            ["model"] = model,
            ["temperature"] = 0.1,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = systemInstruction },
                new JsonObject { ["role"] = "user", ["content"] = prompt }
            },
            ["tools"] = BuildOpenAiToolsPayload(tools),
            ["tool_choice"] = "auto"
        };

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/chat/completions")
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;

            var json = await resp.Content.ReadAsStringAsync(ct);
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
            return content is not null
                ? new LlmDecision("openai", null, new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase), content)
                : null;
        }
        catch
        {
            return null;
        }
    }

    private string? GetGeminiKey() =>
        !string.IsNullOrWhiteSpace(_options.GeminiApiKey)
            ? _options.GeminiApiKey
            : Environment.GetEnvironmentVariable("GEMINI_API_KEY");

    private string GetGeminiModel() =>
        !string.IsNullOrWhiteSpace(_options.GeminiModel)
            ? _options.GeminiModel
            : (Environment.GetEnvironmentVariable("GEMINI_MODEL") ?? "gemini-2.5-flash");

    private string? GetOpenAiKey() =>
        !string.IsNullOrWhiteSpace(_options.OpenAiApiKey)
            ? _options.OpenAiApiKey
            : Environment.GetEnvironmentVariable("OPENAI_API_KEY");

    private string GetOpenAiModel() =>
        !string.IsNullOrWhiteSpace(_options.OpenAiModel)
            ? _options.OpenAiModel
            : (Environment.GetEnvironmentVariable("OPENAI_MODEL") ?? "gpt-4o-mini");

    private static string BuildSystemInstruction(VinaCopilotPersona persona, CopilotActorContext actor)
    {
        var roles = actor.Roles.Count == 0 ? "User" : string.Join(", ", actor.Roles);
        var custom = string.IsNullOrWhiteSpace(persona.SystemInstruction) ? string.Empty : $" {persona.SystemInstruction}";
        return $"Bạn là {persona.BotName} của hệ thống {persona.SystemCode} ({persona.RoleTitle}). " +
               $"Người dùng hiện tại có vai trò [{roles}]. Luôn trả lời tiếng Việt ngắn gọn, chính xác. " +
               $"Ưu tiên gọi function tool phù hợp khi người dùng yêu cầu tra cứu hoặc thực thi nghiệp vụ.{custom}";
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
