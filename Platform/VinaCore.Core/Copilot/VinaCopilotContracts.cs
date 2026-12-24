using System.Text.Json.Serialization;

namespace VinaCore.Core.Copilot;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CopilotAccessMode
{
    ReadOnly = 0,
    Mutating = 1
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PendingActionStatus
{
    Pending = 0,
    Confirmed = 1,
    Cancelled = 2,
    Expired = 3
}

public sealed record VinaCopilotParameter(
    string Name,
    string Type = "string",
    string Description = "",
    bool Required = false,
    IReadOnlyList<string>? EnumValues = null);

public sealed record VinaCopilotPersona(
    string BotName = "VinaCore Copilot",
    string SystemCode = "VinaCore",
    string RoleTitle = "Trợ lý Nghiệp vụ Đa vai trò",
    string WelcomeMessage = "Xin chào! Tôi có thể tra cứu số liệu hoặc chuẩn bị thao tác nghiệp vụ cho bạn (luôn xác nhận trước khi ghi DB).",
    IReadOnlyList<string>? SuggestedPrompts = null,
    string? SystemInstruction = null);

public sealed record CopilotActorContext(
    string UserId,
    string? Email,
    string? FullName,
    IReadOnlyList<string> Roles,
    string? TenantId = null,
    string? IpAddress = null,
    string? AuthorizationHeader = null,
    string? CookieHeader = null,
    string? OriginBaseUrl = null);

public sealed record CopilotTableData(
    string? Title,
    IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyList<string>> Rows);

public sealed record CopilotExportLink(
    string Label,
    string Format,
    string Url);

public sealed record CopilotToolResult(
    string Summary,
    CopilotTableData? Table = null,
    IReadOnlyList<CopilotExportLink>? ExportLinks = null,
    string? EntityCode = null,
    object? RawData = null,
    bool Failed = false);

public interface IVinaCopilotTool
{
    string Name { get; }
    string DisplayName { get; }
    string Description { get; }
    CopilotAccessMode AccessMode { get; }
    IReadOnlyList<string> AllowedRoles { get; }
    IReadOnlyList<VinaCopilotParameter> Parameters { get; }
    IReadOnlyList<string> VietnameseKeywords { get; }

    Task<CopilotToolResult> ExecuteAsync(
        IReadOnlyDictionary<string, object?> arguments,
        CopilotActorContext actor,
        CancellationToken ct = default);
}

public sealed record VinaCopilotToolDescriptor(
    string Name,
    string DisplayName,
    string Description,
    CopilotAccessMode AccessMode,
    IReadOnlyList<string> AllowedRoles,
    IReadOnlyList<VinaCopilotParameter> Parameters);

public sealed record PendingCopilotAction(
    string ActionId,
    string ToolName,
    string DisplayName,
    string Summary,
    IReadOnlyDictionary<string, object?> Arguments,
    string ActorUserId,
    IReadOnlyList<string> ActorRoles,
    string OriginalPrompt,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    PendingActionStatus Status = PendingActionStatus.Pending,
    string? ActorEmail = null,
    string? ActorTenantId = null);

public sealed record CopilotChatRequest(
    string Message,
    string? Role = null,
    string? ConversationId = null);

public sealed record CopilotChatResponse(
    string ConversationId,
    string BotName,
    string ProviderUsed,
    string Reply,
    CopilotTableData? Table = null,
    PendingCopilotAction? PendingAction = null,
    IReadOnlyList<CopilotExportLink>? ExportLinks = null,
    string? ToolExecuted = null,
    string? EntityCode = null,
    bool BlockedByRbac = false,
    IReadOnlyList<string>? SuggestedPrompts = null,
    int HttpStatusCode = 200,
    object? ActionData = null,
    IReadOnlyList<string>? FollowUpPrompts = null);

public sealed record CopilotAuditEntry(
    string Id,
    string ActorUserId,
    string? ActorEmail,
    string ActorRoles,
    string SystemCode,
    string Prompt,
    string? ToolName,
    string AccessMode,
    string PayloadJson,
    string? ResultEntityCode,
    string Outcome,
    string ProviderUsed,
    DateTimeOffset CreatedAtUtc);

public sealed record CopilotHistoryMessage(
    string Id,
    string ConversationId,
    string ActorUserId,
    string Role,
    string Content,
    string? ToolName,
    DateTimeOffset CreatedAtUtc);

public sealed record CopilotMetaResponse(
    VinaCopilotPersona Persona,
    string ProviderMode,
    string ActiveProvider,
    IReadOnlyList<string> ActorRoles,
    IReadOnlyList<VinaCopilotToolDescriptor> AllowedTools,
    bool HistoryConsentGranted,
    int AuthorizedApiCount = 0,
    bool Authenticated = true,
    IReadOnlyList<string>? SuggestedPrompts = null,
    IReadOnlyList<string>? FollowUpPrompts = null);

public sealed class VinaCopilotOptions
{
    public string SystemCode { get; set; } = "VinaCore";
    public VinaCopilotPersona Persona { get; set; } = new();
    public string? AiProvider { get; set; }
    public string? AiGatewayUrl { get; set; }
    public string? GeminiApiKey { get; set; }
    public string? GeminiModel { get; set; }
    public string? OpenAiApiKey { get; set; }
    public string? OpenAiModel { get; set; }
    public string? CodeGptApiKey { get; set; }
    public string? CodeGptAgentId { get; set; }
    public string? CodeGptApiUrl { get; set; }
    public TimeSpan PendingActionTtl { get; set; } = TimeSpan.FromMinutes(15);
    public bool RequireConsentRecordForHistory { get; set; } = true;
    public bool RequireAuthenticatedUser { get; set; } = true;
    public int RateLimitMaxRequests { get; set; } = 40;
    public int RateLimitWindowSeconds { get; set; } = 60;
}
