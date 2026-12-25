using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using SigNote.Core.Ai.Models;

namespace SigNote.Core.Ai.Services;

public sealed class ChatCompletionResult
{
    public string Content { get; set; } = "";
    public List<AiToolCall> ToolCalls { get; set; } = [];
    public string? FinishReason { get; set; }
}

/// <summary>
/// OpenAI 兼容的 Chat Completions 客户端（/chat/completions）。
/// 支持流式 SSE 输出与流式工具调用（tool_calls），也兼容返回普通 JSON 的兼容服务。
/// </summary>
public sealed class OpenAiCompatibleClient : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public OpenAiCompatibleClient(HttpClient? http = null)
    {
        _ownsHttp = http is null;
        _http = http ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>根据 Base URL 推导 chat/completions 地址；已包含完整路径时原样返回。</summary>
    public static string BuildEndpoint(string? baseUrl)
    {
        string trimmed = (baseUrl ?? "").Trim().TrimEnd('/');
        if (trimmed.Length == 0)
            throw new AiException("invalid_config", "尚未配置模型接口地址（Base URL）");
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https"))
            throw new AiException("invalid_config", "模型接口地址必须以 http:// 或 https:// 开头");
        if (trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            return trimmed;
        return trimmed + "/chat/completions";
    }

    public async Task<ChatCompletionResult> StreamChatAsync(
        AiConfig config,
        IReadOnlyList<AiLlmMessage> messages,
        IReadOnlyList<JsonElement>? tools,
        Action<string>? onDelta,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(config.ApiKey))
            throw new AiException("invalid_config", "尚未配置模型 API Key");
        if (string.IsNullOrWhiteSpace(config.Model))
            throw new AiException("invalid_config", "尚未配置模型名称");
        string endpoint = BuildEndpoint(config.BaseUrl);

        var payload = new Dictionary<string, object?>
        {
            ["model"] = config.Model,
            ["messages"] = messages,
            ["stream"] = true,
            ["temperature"] = config.Temperature,
        };
        if (tools is { Count: > 0 })
        {
            payload["tools"] = tools;
            payload["tool_choice"] = "auto";
        }

        using HttpRequestMessage request = CreateRequest(endpoint, config.ApiKey, JsonSerializer.Serialize(payload, JsonOptions));
        HttpResponseMessage response;
        try
        {
            response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            throw new AiException("network", $"无法连接模型服务：{ex.Message}");
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                string body = await ReadBodySafeAsync(response, ct).ConfigureAwait(false);
                throw BuildHttpError(response.StatusCode, body);
            }

            string? mediaType = response.Content.Headers.ContentType?.MediaType;
            bool isEventStream = string.Equals(mediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase);
            if (!isEventStream)
            {
                string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                // 有些兼容服务即使请求 stream=true 也返回完整 JSON 或纯 SSE 文本
                if (text.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    return ParseSseText(text, onDelta);
                return ParseNonStream(text, onDelta);
            }

            return await ReadStreamAsync(response, onDelta, ct).ConfigureAwait(false);
        }
    }

    /// <summary>发送一条最小请求验证配置是否可用，返回中文结果说明。</summary>
    public async Task<AiTestResult> TestAsync(AiConfig config, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(config.ApiKey))
            return new AiTestResult { Ok = false, Message = "尚未配置 API Key" };
        if (string.IsNullOrWhiteSpace(config.Model))
            return new AiTestResult { Ok = false, Message = "尚未配置模型名称" };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        CancellationToken token = timeout.Token;
        try
        {
            string endpoint = BuildEndpoint(config.BaseUrl);
            var payload = new Dictionary<string, object?>
            {
                ["model"] = config.Model,
                ["messages"] = new[] { new { role = "user", content = "请只回复 ok" } },
                ["stream"] = false,
                ["max_tokens"] = 16,
                ["temperature"] = 0,
            };
            using HttpRequestMessage request = CreateRequest(endpoint, config.ApiKey, JsonSerializer.Serialize(payload, JsonOptions));
            using HttpResponseMessage response = await _http.SendAsync(request, token).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                AiException error = BuildHttpError(response.StatusCode, body);
                return new AiTestResult { Ok = false, Message = error.Message };
            }
            using JsonDocument doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out JsonElement errorElement))
            {
                return new AiTestResult { Ok = false, Message = ExtractErrorMessage(errorElement) };
            }
            return new AiTestResult { Ok = true, Message = $"连接成功：{config.Model}" };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new AiTestResult { Ok = false, Message = "连接超时，请检查网络或接口地址" };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (AiException ex)
        {
            return new AiTestResult { Ok = false, Message = ex.Message };
        }
        catch (Exception ex)
        {
            return new AiTestResult { Ok = false, Message = $"连接失败：{ex.Message}" };
        }
    }

    private static HttpRequestMessage CreateRequest(string endpoint, string apiKey, string json)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return request;
    }

    private async Task<ChatCompletionResult> ReadStreamAsync(
        HttpResponseMessage response,
        Action<string>? onDelta,
        CancellationToken ct)
    {
        var state = new StreamAccumulator();
        await using Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (true)
        {
            string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null)
                break;
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith(':'))
                continue;
            if (!trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                continue;
            string data = trimmed[5..].Trim();
            if (data.Length == 0)
                continue;
            if (data == "[DONE]")
                break;
            ProcessSseData(data, state, onDelta);
        }
        return state.Build();
    }

    private static ChatCompletionResult ParseSseText(string text, Action<string>? onDelta)
    {
        var state = new StreamAccumulator();
        foreach (string raw in text.Split('\n'))
        {
            string trimmed = raw.Trim();
            if (!trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                continue;
            string data = trimmed[5..].Trim();
            if (data.Length == 0)
                continue;
            if (data == "[DONE]")
                break;
            ProcessSseData(data, state, onDelta);
        }
        return state.Build();
    }

    private static void ProcessSseData(string data, StreamAccumulator state, Action<string>? onDelta)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(data);
        }
        catch (JsonException)
        {
            // 个别服务会发送注释或心跳，忽略无法解析的片段
            return;
        }
        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return;
            if (root.TryGetProperty("error", out JsonElement errorElement))
                throw new AiException("api_error", ExtractErrorMessage(errorElement));
            if (!root.TryGetProperty("choices", out JsonElement choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                return;
            JsonElement choice = choices[0];
            if (choice.TryGetProperty("finish_reason", out JsonElement finish) && finish.ValueKind == JsonValueKind.String)
                state.FinishReason = finish.GetString();
            if (!choice.TryGetProperty("delta", out JsonElement delta) || delta.ValueKind != JsonValueKind.Object)
                return;
            if (delta.TryGetProperty("content", out JsonElement contentElement))
            {
                string piece = ReadContent(contentElement);
                if (piece.Length > 0)
                {
                    state.Content.Append(piece);
                    onDelta?.Invoke(piece);
                }
            }
            if (delta.TryGetProperty("tool_calls", out JsonElement toolCalls) && toolCalls.ValueKind == JsonValueKind.Array)
                AccumulateToolCalls(toolCalls, state, streamed: true);
        }
    }

    private static ChatCompletionResult ParseNonStream(string text, Action<string>? onDelta)
    {
        using JsonDocument doc = JsonDocument.Parse(text);
        JsonElement root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new AiException("invalid_response", "模型服务返回了无法解析的数据");
        if (root.TryGetProperty("error", out JsonElement errorElement))
            throw new AiException("api_error", ExtractErrorMessage(errorElement));
        if (!root.TryGetProperty("choices", out JsonElement choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
            throw new AiException("invalid_response", "模型服务返回了空响应");

        JsonElement choice = choices[0];
        var result = new ChatCompletionResult();
        if (choice.TryGetProperty("finish_reason", out JsonElement finish) && finish.ValueKind == JsonValueKind.String)
            result.FinishReason = finish.GetString();
        if (!choice.TryGetProperty("message", out JsonElement message) || message.ValueKind != JsonValueKind.Object)
            return result;
        if (message.TryGetProperty("content", out JsonElement contentElement))
        {
            string content = ReadContent(contentElement);
            result.Content = content;
            if (content.Length > 0)
                onDelta?.Invoke(content);
        }
        if (message.TryGetProperty("tool_calls", out JsonElement toolCalls) && toolCalls.ValueKind == JsonValueKind.Array)
        {
            var state = new StreamAccumulator();
            AccumulateToolCalls(toolCalls, state, streamed: false);
            result.ToolCalls = state.Build().ToolCalls;
        }
        return result;
    }

    private static void AccumulateToolCalls(JsonElement toolCalls, StreamAccumulator state, bool streamed)
    {
        foreach (JsonElement item in toolCalls.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;
            int index = 0;
            if (streamed && item.TryGetProperty("index", out JsonElement indexElement) && indexElement.ValueKind == JsonValueKind.Number)
                index = indexElement.TryGetInt32(out int parsed) ? parsed : 0;
            else if (!streamed)
                index = state.ToolCalls.Count;
            if (!state.ToolCalls.TryGetValue(index, out ToolCallBuilder? builder))
            {
                builder = new ToolCallBuilder();
                state.ToolCalls[index] = builder;
            }
            if (item.TryGetProperty("id", out JsonElement idElement) && idElement.ValueKind == JsonValueKind.String)
            {
                string id = idElement.GetString() ?? "";
                if (id.Length > 0)
                    builder.Id = id;
            }
            if (item.TryGetProperty("function", out JsonElement fn) && fn.ValueKind == JsonValueKind.Object)
            {
                if (fn.TryGetProperty("name", out JsonElement nameElement) && nameElement.ValueKind == JsonValueKind.String)
                {
                    string name = nameElement.GetString() ?? "";
                    if (name.Length > 0 && builder.Name.Length == 0)
                        builder.Name = name;
                }
                if (fn.TryGetProperty("arguments", out JsonElement argsElement) && argsElement.ValueKind == JsonValueKind.String)
                    builder.Arguments.Append(argsElement.GetString());
            }
        }
    }

    private static string ReadContent(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String)
            return element.GetString() ?? "";
        if (element.ValueKind != JsonValueKind.Array)
            return "";
        var builder = new StringBuilder();
        foreach (JsonElement part in element.EnumerateArray())
        {
            if (part.ValueKind == JsonValueKind.String)
            {
                builder.Append(part.GetString());
            }
            else if (part.ValueKind == JsonValueKind.Object
                     && part.TryGetProperty("text", out JsonElement text)
                     && text.ValueKind == JsonValueKind.String)
            {
                builder.Append(text.GetString());
            }
        }
        return builder.ToString();
    }

    private static async Task<string> ReadBodySafeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            return "";
        }
    }

    private static AiException BuildHttpError(HttpStatusCode status, string body)
    {
        int code = (int)status;
        string message = code switch
        {
            400 => "模型服务拒绝了请求（参数或模型名称可能有误）",
            401 => "API Key 无效或无权限",
            403 => "没有权限访问该模型",
            404 => "接口地址或模型不存在，请检查 Base URL 与模型名称",
            429 => "请求过于频繁或账户额度不足",
            >= 500 => "模型服务暂时不可用，请稍后重试",
            _ => "模型服务返回错误",
        };
        string detail = TryExtractErrorDetail(body);
        if (detail.Length > 0)
            message += $"：{detail}";
        return new AiException($"http_{code}", message);
    }

    private static string TryExtractErrorDetail(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return "";
        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);
            JsonElement root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out JsonElement errorElement))
                return Truncate(ExtractErrorMessage(errorElement), 300);
        }
        catch (JsonException)
        {
            // 非 JSON 错误体，直接截取原文
        }
        return Truncate(body.Trim(), 300);
    }

    private static string ExtractErrorMessage(JsonElement error)
    {
        if (error.ValueKind == JsonValueKind.String)
            return error.GetString() ?? "";
        if (error.ValueKind == JsonValueKind.Object)
        {
            if (error.TryGetProperty("message", out JsonElement message) && message.ValueKind == JsonValueKind.String)
                return message.GetString() ?? "";
            if (error.TryGetProperty("msg", out JsonElement msg) && msg.ValueKind == JsonValueKind.String)
                return msg.GetString() ?? "";
            if (error.TryGetProperty("error", out JsonElement nested))
                return ExtractErrorMessage(nested);
        }
        return Truncate(error.ToString(), 300);
    }

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..max] + "…";

    private sealed class ToolCallBuilder
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public StringBuilder Arguments { get; } = new();
    }

    private sealed class StreamAccumulator
    {
        public StringBuilder Content { get; } = new();
        public SortedDictionary<int, ToolCallBuilder> ToolCalls { get; } = new();
        public string? FinishReason { get; set; }

        public ChatCompletionResult Build()
        {
            var result = new ChatCompletionResult
            {
                Content = Content.ToString(),
                FinishReason = FinishReason,
            };
            foreach (ToolCallBuilder builder in ToolCalls.Values)
            {
                if (string.IsNullOrWhiteSpace(builder.Name))
                    continue;
                result.ToolCalls.Add(new AiToolCall
                {
                    Id = string.IsNullOrWhiteSpace(builder.Id) ? "call_" + Guid.NewGuid().ToString("N")[..12] : builder.Id,
                    Type = "function",
                    Function = new AiFunctionCall
                    {
                        Name = builder.Name.Trim(),
                        Arguments = builder.Arguments.ToString(),
                    },
                });
            }
            return result;
        }
    }

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }
}
