using System.Text.Json.Serialization;

namespace SigNote.Core.Ai.Models;

public static class AiDefaults
{
    public const string Provider = "deepseek";
    public const string BaseUrl = "https://api.deepseek.com";
    public const string Model = "deepseek-chat";
    public const double Temperature = 0.3;
}

/// <summary>AI 助手配置（ai.json）。API Key 只保存在本地用户数据目录。</summary>
public sealed class AiConfig
{
    public string Provider { get; set; } = AiDefaults.Provider;
    public string BaseUrl { get; set; } = AiDefaults.BaseUrl;
    public string ApiKey { get; set; } = "";
    public string Model { get; set; } = AiDefaults.Model;
    public double Temperature { get; set; } = AiDefaults.Temperature;
}

/// <summary>返回给界面的配置视图：不回传明文 API Key，只给掩码与是否已配置。</summary>
public sealed class AiConfigView
{
    public string Provider { get; set; } = AiDefaults.Provider;
    public string BaseUrl { get; set; } = AiDefaults.BaseUrl;
    public string Model { get; set; } = AiDefaults.Model;
    public double Temperature { get; set; } = AiDefaults.Temperature;
    public bool HasApiKey { get; set; }
    public string ApiKeyMasked { get; set; } = "";
    public bool ApiKeyFromEnv { get; set; }
}

/// <summary>更新配置的补丁：未提供的字段保持不变。</summary>
public sealed class AiConfigPatch
{
    public string? Provider { get; set; }
    public string? BaseUrl { get; set; }
    public string? Model { get; set; }
    public double? Temperature { get; set; }
    public string? ApiKey { get; set; }
    public bool? ClearApiKey { get; set; }
}

public sealed class AiToolTrace
{
    public string Name { get; set; } = "";
    public string Arguments { get; set; } = "";
    public string Summary { get; set; } = "";
    public bool Ok { get; set; } = true;
}

/// <summary>会话中展示给用户的消息（用户 / 助手）。</summary>
public sealed class AiChatMessage
{
    public string Id { get; set; } = "";
    /// <summary>user | assistant</summary>
    public string Role { get; set; } = "assistant";
    public string Content { get; set; } = "";
    public List<AiToolTrace>? Tools { get; set; }
    public string? Error { get; set; }
    public long CreatedAt { get; set; }
}

public sealed class AiHistoryResult
{
    public string WorkspaceId { get; set; } = "";
    public List<AiChatMessage> Messages { get; set; } = [];
    public bool Running { get; set; }
    public string? TurnId { get; set; }
}

public sealed class AiSendResult
{
    public string TurnId { get; set; } = "";
}

public sealed class AiTestResult
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
}

/// <summary>AI 回复过程中的实时事件（桥接层以 ai.turn 推送到界面）。</summary>
public sealed class AiTurnEvent
{
    public string WorkspaceId { get; set; } = "";
    public string TurnId { get; set; } = "";
    public string MessageId { get; set; } = "";
    /// <summary>start | delta | tool_start | tool_end | done | error | cancelled</summary>
    public string Type { get; set; } = "";
    public AiChatMessage? UserMessage { get; set; }
    public string? Content { get; set; }
    public string? ToolName { get; set; }
    public string? Arguments { get; set; }
    public string? Result { get; set; }
    public bool? Ok { get; set; }
    public string? Error { get; set; }
}

/// <summary>OpenAI 兼容协议的消息体；字段名严格使用 snake_case。</summary>
public sealed class AiLlmMessage
{
    [JsonPropertyName("role")]
    public string Role { get; set; } = "user";

    [JsonPropertyName("content")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Content { get; set; }

    [JsonPropertyName("tool_calls")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<AiToolCall>? ToolCalls { get; set; }

    [JsonPropertyName("tool_call_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ToolCallId { get; set; }
}

public sealed class AiToolCall
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("type")]
    public string Type { get; set; } = "function";

    [JsonPropertyName("function")]
    public AiFunctionCall Function { get; set; } = new();
}

public sealed class AiFunctionCall
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("arguments")]
    public string Arguments { get; set; } = "";
}

/// <summary>工作区上下文：Agent 操作笔记时使用的根目录信息。</summary>
public sealed record AiWorkspace(string Id, string Name, string Root);

/// <summary>AI 服务的可预期错误（配置错误、网络错误、模型返回错误等）。</summary>
public sealed class AiException : Exception
{
    public string Code { get; }

    public AiException(string code, string message, Exception? inner = null) : base(message, inner)
    {
        Code = code;
    }
}
