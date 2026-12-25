using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using SigNote.Core.Ai.Models;

namespace SigNote.Core.Ai.Services;

/// <summary>
/// 自研笔记 Agent：围绕 OpenAI 兼容模型实现「模型回答 → 调用笔记工具 → 回填结果 → 继续回答」循环。
/// 对话按工作区隔离并持久化到 AppData/ai-chats；回复过程通过 TurnEvent 实时推送给界面。
/// </summary>
public sealed class AiAgentService : IDisposable
{
    private const int MaxToolRounds = 10;
    private const int MaxContextMessages = 80;
    private const int MaxDisplayMessages = 60;
    private const int MaxMessageChars = 20000;
    private const int MaxTraceArgumentChars = 2000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly AiConfigStore _configStore;
    private readonly OpenAiCompatibleClient _client;
    private readonly string _chatsDir;
    private readonly Func<string, AiWorkspace?> _resolveWorkspace;
    private readonly object _statesLock = new();
    private readonly Dictionary<string, ConversationState> _states = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <summary>回复过程中的实时事件；订阅方（桥接层）负责切到界面线程。</summary>
    public event Action<AiTurnEvent>? TurnEvent;

    public AiAgentService(
        AiConfigStore? configStore = null,
        OpenAiCompatibleClient? client = null,
        string? chatsDir = null,
        Func<string, AiWorkspace?>? resolveWorkspace = null)
    {
        _configStore = configStore ?? new AiConfigStore();
        _client = client ?? new OpenAiCompatibleClient();
        _chatsDir = chatsDir ?? AppPaths.AiChatsDirectory;
        _resolveWorkspace = resolveWorkspace ?? (_ => null);
    }

    public AiConfigView GetConfig() => _configStore.GetView();

    public AiConfigView UpdateConfig(AiConfigPatch patch) => _configStore.Update(patch);

    public Task<AiTestResult> TestAsync(CancellationToken ct = default) =>
        _client.TestAsync(_configStore.Resolve(), ct);

    public AiHistoryResult GetHistory(string? workspaceId)
    {
        string key = NormalizeKey(workspaceId);
        ConversationState state = GetState(key);
        lock (state)
        {
            return new AiHistoryResult
            {
                WorkspaceId = workspaceId ?? "",
                Messages = state.Display.Select(CloneMessage).ToList(),
                Running = state.RunningTurnId is not null,
                TurnId = state.RunningTurnId,
            };
        }
    }

    /// <summary>开始一轮对话：立即持久化用户消息并返回 turnId，真正的模型调用在后台进行。</summary>
    public AiSendResult Send(string? workspaceId, string message, string? activePath)
    {
        string text = (message ?? "").Trim();
        if (text.Length == 0)
            throw new InvalidOperationException("消息不能为空");
        if (text.Length > MaxMessageChars)
            throw new InvalidOperationException($"消息过长（最多 {MaxMessageChars} 字符）");

        AiConfig config = _configStore.Resolve();
        ValidateConfig(config);

        string key = NormalizeKey(workspaceId);
        AiWorkspace? workspace = string.IsNullOrWhiteSpace(workspaceId) ? null : _resolveWorkspace(workspaceId);
        ConversationState state = GetState(key);

        string turnId = Guid.NewGuid().ToString("N");
        string assistantMessageId = Guid.NewGuid().ToString("N");
        long now = NowMs();
        var userMessage = new AiChatMessage
        {
            Id = Guid.NewGuid().ToString("N"),
            Role = "user",
            Content = text,
            CreatedAt = now,
        };
        var cts = new CancellationTokenSource();

        lock (state)
        {
            if (state.RunningTurnId is not null)
                throw new InvalidOperationException("AI 正在回复中，请先停止当前回复");
            state.RunningTurnId = turnId;
            state.RunningCts = cts;
            state.Display.Add(userMessage);
            state.Context.Add(new AiLlmMessage { Role = "user", Content = text });
            TrimDisplay(state.Display);
            TrimContext(state.Context);
            Save(state);
        }

        Emit(new AiTurnEvent
        {
            WorkspaceId = workspaceId ?? "",
            TurnId = turnId,
            MessageId = assistantMessageId,
            Type = "start",
            UserMessage = CloneMessage(userMessage),
        });

        string? active = string.IsNullOrWhiteSpace(activePath) ? null : activePath.Trim();
        _ = Task.Run(() => RunTurnAsync(state, workspaceId ?? "", workspace, config, turnId, assistantMessageId, active, cts));
        return new AiSendResult { TurnId = turnId };
    }

    public bool Stop(string? workspaceId)
    {
        ConversationState state = GetState(NormalizeKey(workspaceId));
        CancellationTokenSource? cts;
        lock (state)
            cts = state.RunningCts;
        if (cts is null)
            return false;
        try
        {
            cts.Cancel();
        }
        catch
        {
            // 取消失败忽略
        }
        return true;
    }

    public void Clear(string? workspaceId)
    {
        string key = NormalizeKey(workspaceId);
        ConversationState state = GetState(key);
        CancellationTokenSource? cts;
        lock (state)
        {
            cts = state.RunningCts;
            state.RunningTurnId = null;
            state.RunningCts = null;
            state.Display.Clear();
            state.Context.Clear();
            try
            {
                string file = ChatFilePath(key);
                if (File.Exists(file))
                    File.Delete(file);
            }
            catch
            {
                // 删除历史文件失败忽略
            }
        }
        try
        {
            cts?.Cancel();
        }
        catch
        {
            // 忽略
        }
    }

    private async Task RunTurnAsync(
        ConversationState state,
        string workspaceId,
        AiWorkspace? workspace,
        AiConfig config,
        string turnId,
        string assistantMessageId,
        string? activePath,
        CancellationTokenSource cts)
    {
        CancellationToken ct = cts.Token;
        var content = new StringBuilder();
        var traces = new List<AiToolTrace>();
        AiToolExecutor? executor = workspace is not null && Directory.Exists(workspace.Root)
            ? new AiToolExecutor(workspace.Root)
            : null;

        try
        {
            string systemPrompt = BuildSystemPrompt(workspace, activePath);
            List<AiLlmMessage> history;
            lock (state)
            {
                if (!IsCurrent(state, turnId))
                    return;
                history = state.Context.ToList();
            }
            var messages = new List<AiLlmMessage>(history.Count + 8)
            {
                new() { Role = "system", Content = systemPrompt },
            };
            messages.AddRange(history);
            List<JsonElement> toolSpecs = BuildToolSpecs(executor);

            for (int round = 0; round < MaxToolRounds; round++)
            {
                ct.ThrowIfCancellationRequested();
                ChatCompletionResult result = await _client.StreamChatAsync(
                    config,
                    messages,
                    toolSpecs.Count > 0 ? toolSpecs : null,
                    delta =>
                    {
                        if (string.IsNullOrEmpty(delta))
                            return;
                        content.Append(delta);
                        Emit(new AiTurnEvent
                        {
                            WorkspaceId = workspaceId,
                            TurnId = turnId,
                            MessageId = assistantMessageId,
                            Type = "delta",
                            Content = delta,
                        });
                    },
                    ct).ConfigureAwait(false);

                if (result.ToolCalls.Count == 0)
                {
                    string finalContent = content.ToString();
                    var assistantMessage = new AiChatMessage
                    {
                        Id = assistantMessageId,
                        Role = "assistant",
                        Content = finalContent,
                        Tools = traces.Count > 0 ? traces : null,
                        CreatedAt = NowMs(),
                    };
                    bool emit;
                    lock (state)
                    {
                        emit = IsCurrent(state, turnId);
                        if (emit)
                        {
                            state.Context.Add(new AiLlmMessage
                            {
                                Role = "assistant",
                                Content = string.IsNullOrEmpty(finalContent) ? null : finalContent,
                            });
                            state.Display.Add(assistantMessage);
                            TrimDisplay(state.Display);
                            TrimContext(state.Context);
                            state.RunningTurnId = null;
                            state.RunningCts = null;
                            Save(state);
                        }
                    }
                    if (emit)
                    {
                        Emit(new AiTurnEvent
                        {
                            WorkspaceId = workspaceId,
                            TurnId = turnId,
                            MessageId = assistantMessageId,
                            Type = "done",
                            Content = finalContent,
                        });
                    }
                    return;
                }

                // 执行工具调用：先把本轮所有结果收集完整，再一起写入上下文，避免中途取消留下悬空的 tool_calls
                var roundMessages = new List<AiLlmMessage>
                {
                    new()
                    {
                        Role = "assistant",
                        Content = string.IsNullOrEmpty(result.Content) ? null : result.Content,
                        ToolCalls = result.ToolCalls,
                    },
                };
                foreach (AiToolCall call in result.ToolCalls)
                {
                    ct.ThrowIfCancellationRequested();
                    string toolName = call.Function.Name;
                    string argsJson = call.Function.Arguments;
                    Emit(new AiTurnEvent
                    {
                        WorkspaceId = workspaceId,
                        TurnId = turnId,
                        MessageId = assistantMessageId,
                        Type = "tool_start",
                        ToolName = toolName,
                        Arguments = argsJson,
                    });
                    AiToolOutcome outcome = executor is null
                        ? new AiToolOutcome
                        {
                            Ok = false,
                            Content = "错误：当前没有打开工作区，无法操作笔记文件。",
                            Summary = "未打开工作区",
                        }
                        : executor.Execute(toolName, argsJson);
                    traces.Add(new AiToolTrace
                    {
                        Name = toolName,
                        Arguments = Truncate(argsJson, MaxTraceArgumentChars),
                        Summary = outcome.Summary,
                        Ok = outcome.Ok,
                    });
                    Emit(new AiTurnEvent
                    {
                        WorkspaceId = workspaceId,
                        TurnId = turnId,
                        MessageId = assistantMessageId,
                        Type = "tool_end",
                        ToolName = toolName,
                        Arguments = argsJson,
                        Result = outcome.Summary,
                        Ok = outcome.Ok,
                    });
                    roundMessages.Add(new AiLlmMessage
                    {
                        Role = "tool",
                        ToolCallId = call.Id,
                        Content = outcome.Content,
                    });
                }

                lock (state)
                {
                    if (!IsCurrent(state, turnId))
                        return;
                    state.Context.AddRange(roundMessages);
                    TrimContext(state.Context);
                    Save(state);
                }
                messages.AddRange(roundMessages);
            }
            throw new InvalidOperationException($"工具调用超过 {MaxToolRounds} 轮，已停止本次回复");
        }
        catch (OperationCanceledException)
        {
            string partial = content.ToString();
            var assistantMessage = new AiChatMessage
            {
                Id = assistantMessageId,
                Role = "assistant",
                Content = partial,
                Tools = traces.Count > 0 ? traces : null,
                CreatedAt = NowMs(),
            };
            bool emit = false;
            lock (state)
            {
                if (IsCurrent(state, turnId))
                {
                    emit = true;
                    if (!string.IsNullOrWhiteSpace(partial))
                        state.Context.Add(new AiLlmMessage { Role = "assistant", Content = partial });
                    state.Display.Add(assistantMessage);
                    TrimDisplay(state.Display);
                    TrimContext(state.Context);
                    state.RunningTurnId = null;
                    state.RunningCts = null;
                    Save(state);
                }
            }
            if (emit)
            {
                Emit(new AiTurnEvent
                {
                    WorkspaceId = workspaceId,
                    TurnId = turnId,
                    MessageId = assistantMessageId,
                    Type = "cancelled",
                    Content = partial,
                });
            }
        }
        catch (Exception ex)
        {
            string error = ex is AiException or InvalidOperationException or ArgumentException
                ? ex.Message
                : $"AI 请求失败：{ex.Message}";
            bool emit = false;
            lock (state)
            {
                if (IsCurrent(state, turnId))
                {
                    emit = true;
                    state.Display.Add(new AiChatMessage
                    {
                        Id = assistantMessageId,
                        Role = "assistant",
                        Content = content.ToString(),
                        Tools = traces.Count > 0 ? traces : null,
                        Error = error,
                        CreatedAt = NowMs(),
                    });
                    TrimDisplay(state.Display);
                    state.RunningTurnId = null;
                    state.RunningCts = null;
                    Save(state);
                }
            }
            if (emit)
            {
                Emit(new AiTurnEvent
                {
                    WorkspaceId = workspaceId,
                    TurnId = turnId,
                    MessageId = assistantMessageId,
                    Type = "error",
                    Content = content.ToString(),
                    Error = error,
                });
            }
        }
        finally
        {
            lock (state)
            {
                if (IsCurrent(state, turnId))
                {
                    state.RunningTurnId = null;
                    state.RunningCts = null;
                }
            }
            cts.Dispose();
        }
    }

    private static void ValidateConfig(AiConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.ApiKey))
            throw new InvalidOperationException("尚未配置大模型 API Key，请到「设置 → AI 助手」填写");
        if (string.IsNullOrWhiteSpace(config.BaseUrl))
            throw new InvalidOperationException("尚未配置模型接口地址，请到「设置 → AI 助手」填写");
        if (!Uri.TryCreate(config.BaseUrl, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https"))
            throw new InvalidOperationException("模型接口地址必须以 http:// 或 https:// 开头");
        if (string.IsNullOrWhiteSpace(config.Model))
            throw new InvalidOperationException("尚未配置模型名称，请到「设置 → AI 助手」填写");
    }

    private static string BuildSystemPrompt(AiWorkspace? workspace, string? activePath)
    {
        var sb = new StringBuilder();
        sb.AppendLine("你是 SigNote（燧岚笔记）内置的 AI 助手「燧岚助手」，擅长阅读、整理和撰写 Markdown 笔记。");
        if (workspace is not null)
        {
            sb.AppendLine($"当前工作区：「{workspace.Name}」，根目录：{workspace.Root}");
            sb.AppendLine("访问工作区文件一律使用相对路径（用正斜杠 / 分隔），不要使用绝对路径。");
            if (!string.IsNullOrWhiteSpace(activePath))
                sb.AppendLine($"用户当前打开的笔记：{activePath}");
        }
        else
        {
            sb.AppendLine("当前没有打开工作区，你无法读写笔记文件；请直接回答用户的问题，并提示用户打开工作区后再让你操作笔记。");
        }
        sb.AppendLine($"今天的日期：{DateTime.Now:yyyy-MM-dd}");
        sb.AppendLine();
        sb.AppendLine("工作规则：");
        sb.AppendLine("1. 默认使用简体中文回答；回答简洁清晰，合理使用 Markdown。");
        sb.AppendLine("2. 读取或修改笔记前先用工具确认内容：读取用 read_file，查找用 search_files，列出文件用 list_files。");
        sb.AppendLine("3. 修改已有笔记时先用 read_file 读取原文，保留原有结构与风格，只改动需要改的部分。");
        sb.AppendLine("4. 新建笔记使用 write_file（mode=overwrite）；在已有笔记末尾追加内容使用 mode=append。");
        sb.AppendLine("5. 除非用户明确要求，不要删除或重命名文件；删除只会移入回收站（可在应用内恢复）。");
        sb.AppendLine("6. 工具返回错误时如实向用户说明，不要编造不存在的文件或内容。");
        sb.AppendLine("7. 不要输出工作区之外的路径，也不要尝试访问工作区之外的文件。");
        return sb.ToString();
    }

    private static List<JsonElement> BuildToolSpecs(AiToolExecutor? executor)
    {
        var specs = new List<JsonElement>();
        if (executor is null)
            return specs;
        foreach (AiToolDefinition definition in executor.Definitions)
        {
            using JsonDocument schema = JsonDocument.Parse(definition.ParametersJson);
            specs.Add(JsonSerializer.SerializeToElement(new
            {
                type = "function",
                function = new
                {
                    name = definition.Name,
                    description = definition.Description,
                    parameters = schema.RootElement.Clone(),
                },
            }));
        }
        return specs;
    }

    private void Emit(AiTurnEvent payload)
    {
        try
        {
            TurnEvent?.Invoke(payload);
        }
        catch
        {
            // 事件回调异常不影响 Agent 运行
        }
    }

    private static bool IsCurrent(ConversationState state, string turnId) =>
        string.Equals(state.RunningTurnId, turnId, StringComparison.Ordinal);

    private static void TrimDisplay(List<AiChatMessage> display)
    {
        if (display.Count > MaxDisplayMessages)
            display.RemoveRange(0, display.Count - MaxDisplayMessages);
    }

    private static void TrimContext(List<AiLlmMessage> context)
    {
        if (context.Count <= MaxContextMessages)
            return;
        int target = context.Count - MaxContextMessages;
        int cut = target;
        while (cut < context.Count && context[cut].Role != "user")
            cut++;
        if (cut >= context.Count)
        {
            cut = context.FindLastIndex(m => m.Role == "user");
            if (cut < 0)
            {
                context.Clear();
                return;
            }
        }
        context.RemoveRange(0, cut);
    }

    private static string NormalizeKey(string? workspaceId) =>
        string.IsNullOrWhiteSpace(workspaceId) ? "__none__" : workspaceId.Trim();

    private ConversationState GetState(string key)
    {
        lock (_statesLock)
        {
            if (_states.TryGetValue(key, out ConversationState? existing))
                return existing;
            var state = new ConversationState { Key = key };
            LoadState(state);
            _states[key] = state;
            return state;
        }
    }

    private string ChatFilePath(string key)
    {
        var sb = new StringBuilder();
        foreach (char ch in key)
        {
            if (char.IsLetterOrDigit(ch) || ch is '-' or '_')
                sb.Append(ch);
            else
                sb.Append('_');
        }
        string name = sb.Length == 0 ? "none" : sb.ToString();
        if (name == "__none__")
            name = "none";
        return Path.Combine(_chatsDir, name + ".json");
    }

    private void LoadState(ConversationState state)
    {
        try
        {
            string file = ChatFilePath(state.Key);
            if (!File.Exists(file))
                return;
            PersistedConversation? saved = JsonSerializer.Deserialize<PersistedConversation>(File.ReadAllText(file), JsonOptions);
            if (saved is null)
                return;
            state.Display = saved.Display ?? [];
            state.Context = saved.Context ?? [];
            if (state.Context.Count == 0 && state.Display.Count > 0)
            {
                foreach (AiChatMessage message in state.Display)
                {
                    if (message.Role is "user" or "assistant" && !string.IsNullOrWhiteSpace(message.Content))
                        state.Context.Add(new AiLlmMessage { Role = message.Role, Content = message.Content });
                }
            }
        }
        catch
        {
            // 历史损坏时按空会话处理
        }
    }

    private void Save(ConversationState state)
    {
        try
        {
            Directory.CreateDirectory(_chatsDir);
            var persisted = new PersistedConversation
            {
                Display = state.Display,
                Context = state.Context,
            };
            AtomicFile.WriteAllText(ChatFilePath(state.Key), JsonSerializer.Serialize(persisted, JsonOptions));
        }
        catch
        {
            // 历史保存失败不影响当前会话
        }
    }

    private static AiChatMessage CloneMessage(AiChatMessage message) => new()
    {
        Id = message.Id,
        Role = message.Role,
        Content = message.Content,
        Tools = message.Tools?.Select(t => new AiToolTrace
        {
            Name = t.Name,
            Arguments = t.Arguments,
            Summary = t.Summary,
            Ok = t.Ok,
        }).ToList(),
        Error = message.Error,
        CreatedAt = message.CreatedAt,
    };

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..max] + "…";

    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        lock (_statesLock)
        {
            foreach (ConversationState state in _states.Values)
            {
                CancellationTokenSource? cts;
                lock (state)
                    cts = state.RunningCts;
                try
                {
                    cts?.Cancel();
                }
                catch
                {
                    // 忽略
                }
            }
        }
    }

    private sealed class ConversationState
    {
        public string Key { get; set; } = "";
        public List<AiChatMessage> Display { get; set; } = [];
        public List<AiLlmMessage> Context { get; set; } = [];
        public string? RunningTurnId { get; set; }
        public CancellationTokenSource? RunningCts { get; set; }
    }

    private sealed class PersistedConversation
    {
        public List<AiChatMessage>? Display { get; set; }
        public List<AiLlmMessage>? Context { get; set; }
    }
}
