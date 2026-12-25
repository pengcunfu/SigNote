using System.Net;
using System.Text;
using System.Text.Json;
using SigNote.Core.Ai.Models;
using SigNote.Core.Ai.Services;

namespace SigNote.Tests;

public class AiTests : IDisposable
{
    private readonly TempWorkspace _ws = new();

    public void Dispose() => _ws.Dispose();

    private AiConfigStore NewConfigStore()
    {
        string file = Path.Combine(_ws.Root, "ai.json");
        var store = new AiConfigStore(file);
        return store;
    }

    // ------------------------------------------------------------------ 配置

    [Fact]
    public void ConfigStore_UpdateNormalizesAndMasksKey()
    {
        string? prevKey = Environment.GetEnvironmentVariable("SIGNOTE_AI_API_KEY");
        Environment.SetEnvironmentVariable("SIGNOTE_AI_API_KEY", null);
        try
        {
            AiConfigStore store = NewConfigStore();
            AiConfigView view = store.Update(new AiConfigPatch
            {
                Provider = " Custom ",
                BaseUrl = "https://example.com/v1/ ",
                Model = " my-model ",
                ApiKey = "sk-1234567890abcdef",
                Temperature = 9,
            });

            Assert.Equal("custom", view.Provider);
            Assert.Equal("https://example.com/v1", view.BaseUrl);
            Assert.Equal("my-model", view.Model);
            Assert.Equal(1.5, view.Temperature);
            Assert.True(view.HasApiKey);
            Assert.Equal("sk-…cdef", view.ApiKeyMasked);
            Assert.DoesNotContain("1234567890", view.ApiKeyMasked);
            Assert.False(view.ApiKeyFromEnv);

            // 未提供 apiKey 时保持原 Key
            AiConfigView kept = store.Update(new AiConfigPatch { Model = "next-model" });
            Assert.True(kept.HasApiKey);
            Assert.Equal("next-model", kept.Model);

            // 清除 Key
            AiConfigView cleared = store.Update(new AiConfigPatch { ClearApiKey = true });
            Assert.False(cleared.HasApiKey);

            // 重新加载仍然保留规范化后的配置
            var reloaded = new AiConfigStore(Path.Combine(_ws.Root, "ai.json"));
            AiConfig config = reloaded.Get();
            Assert.Equal("https://example.com/v1", config.BaseUrl);
            Assert.Equal("next-model", config.Model);
            Assert.Equal("", config.ApiKey);
        }
        finally
        {
            Environment.SetEnvironmentVariable("SIGNOTE_AI_API_KEY", prevKey);
        }
    }

    [Fact]
    public void ConfigStore_EnvOverridesTakePrecedence()
    {
        string? prevKey = Environment.GetEnvironmentVariable("SIGNOTE_AI_API_KEY");
        string? prevBase = Environment.GetEnvironmentVariable("SIGNOTE_AI_BASE_URL");
        string? prevModel = Environment.GetEnvironmentVariable("SIGNOTE_AI_MODEL");
        Environment.SetEnvironmentVariable("SIGNOTE_AI_API_KEY", "sk-from-env-0000");
        Environment.SetEnvironmentVariable("SIGNOTE_AI_BASE_URL", "https://env.example.com/v1");
        Environment.SetEnvironmentVariable("SIGNOTE_AI_MODEL", "env-model");
        try
        {
            AiConfigStore store = NewConfigStore();
            AiConfig resolved = store.Resolve();
            Assert.Equal("sk-from-env-0000", resolved.ApiKey);
            Assert.Equal("https://env.example.com/v1", resolved.BaseUrl);
            Assert.Equal("env-model", resolved.Model);

            AiConfigView view = store.GetView();
            Assert.True(view.HasApiKey);
            Assert.True(view.ApiKeyFromEnv);
            Assert.Equal("https://env.example.com/v1", view.BaseUrl);
        }
        finally
        {
            Environment.SetEnvironmentVariable("SIGNOTE_AI_API_KEY", prevKey);
            Environment.SetEnvironmentVariable("SIGNOTE_AI_BASE_URL", prevBase);
            Environment.SetEnvironmentVariable("SIGNOTE_AI_MODEL", prevModel);
        }
    }

    [Theory]
    [InlineData("https://api.deepseek.com", "https://api.deepseek.com/chat/completions")]
    [InlineData("https://api.deepseek.com/", "https://api.deepseek.com/chat/completions")]
    [InlineData("https://api.openai.com/v1", "https://api.openai.com/v1/chat/completions")]
    [InlineData("https://x.example.com/v1/chat/completions", "https://x.example.com/v1/chat/completions")]
    public void Client_BuildEndpoint(string baseUrl, string expected)
    {
        Assert.Equal(expected, OpenAiCompatibleClient.BuildEndpoint(baseUrl));
    }

    [Fact]
    public void Client_BuildEndpointRejectsInvalidUrl()
    {
        Assert.Throws<AiException>(() => OpenAiCompatibleClient.BuildEndpoint(""));
        Assert.Throws<AiException>(() => OpenAiCompatibleClient.BuildEndpoint("ftp://example.com"));
    }

    // ------------------------------------------------------------------ 工具

    [Fact]
    public void ToolExecutor_WriteReadAppendListSearchRename()
    {
        var executor = new AiToolExecutor(_ws.Root);

        AiToolOutcome written = executor.Execute("write_file",
            """{"path":"笔记/第一课","content":"# 第一课\n\n你好世界"}""");
        Assert.True(written.Ok, written.Content);
        Assert.True(File.Exists(Path.Combine(_ws.Root, "笔记", "第一课.md")));

        AiToolOutcome read = executor.Execute("read_file", """{"path":"笔记/第一课.md"}""");
        Assert.True(read.Ok, read.Content);
        Assert.Contains("你好世界", read.Content);

        AiToolOutcome appended = executor.Execute("write_file",
            """{"path":"笔记/第一课.md","content":"\n\n追加内容","mode":"append"}""");
        Assert.True(appended.Ok, appended.Content);
        string text = File.ReadAllText(Path.Combine(_ws.Root, "笔记", "第一课.md"));
        Assert.Contains("你好世界", text);
        Assert.Contains("追加内容", text);

        AiToolOutcome listed = executor.Execute("list_files", """{"dir":"笔记"}""");
        Assert.True(listed.Ok);
        Assert.Contains("笔记/第一课.md", listed.Content);

        AiToolOutcome searched = executor.Execute("search_files", """{"query":"追加"}""");
        Assert.True(searched.Ok);
        Assert.Contains("笔记/第一课.md", searched.Content);

        AiToolOutcome renamed = executor.Execute("rename_file",
            """{"path":"笔记/第一课.md","newName":"第一课改名"}""");
        Assert.True(renamed.Ok, renamed.Content);
        Assert.True(File.Exists(Path.Combine(_ws.Root, "笔记", "第一课改名.md")));
        Assert.False(File.Exists(Path.Combine(_ws.Root, "笔记", "第一课.md")));
    }

    [Fact]
    public void ToolExecutor_RejectsPathsOutsideWorkspaceAndNonNoteFiles()
    {
        var executor = new AiToolExecutor(_ws.Root);
        string outside = Path.Combine(_ws.Root, "..", "outside-" + Guid.NewGuid().ToString("N") + ".md");

        AiToolOutcome escapeWrite = executor.Execute("write_file",
            JsonSerializer.Serialize(new { path = "../" + Path.GetFileName(outside), content = "bad" }));
        Assert.False(escapeWrite.Ok);
        Assert.False(File.Exists(outside));

        AiToolOutcome escapeRead = executor.Execute("read_file", """{"path":"../outside.md"}""");
        Assert.False(escapeRead.Ok);

        AiToolOutcome absoluteRead = executor.Execute("read_file",
            JsonSerializer.Serialize(new { path = outside }));
        Assert.False(absoluteRead.Ok);

        AiToolOutcome hidden = executor.Execute("write_file",
            """{"path":".secret/a.md","content":"bad"}""");
        Assert.False(hidden.Ok);

        AiToolOutcome binary = executor.Execute("write_file",
            """{"path":"a.exe","content":"bad"}""");
        Assert.False(binary.Ok);

        AiToolOutcome deleteRoot = executor.Execute("delete_file", """{"path":"."}""");
        Assert.False(deleteRoot.Ok);
        Assert.True(Directory.Exists(_ws.Root));
    }

    // ------------------------------------------------------------------ Agent 循环

    [Fact]
    public async Task Agent_SendsToolCallExecutesWriteAndFinishes()
    {
        string? prevKey = Environment.GetEnvironmentVariable("SIGNOTE_AI_API_KEY");
        Environment.SetEnvironmentVariable("SIGNOTE_AI_API_KEY", null);
        try
        {
            AiConfigStore configStore = NewConfigStore();
            configStore.Update(new AiConfigPatch
            {
                BaseUrl = "https://model.example.com/v1",
                ApiKey = "sk-test-123456789",
                Model = "test-model",
            });

            var requests = new List<string>();
            var handler = new ScriptedHandler(async (index, body, ct) =>
            {
                requests.Add(body);
                string sse;
                if (index == 0)
                {
                    sse = string.Join("\n",
                        "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"call_1\",\"type\":\"function\",\"function\":{\"name\":\"write_file\",\"arguments\":\"{\\\"path\\\":\\\"测试.md\\\",\"}}]}}]}",
                        "",
                        "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"arguments\":\"\\\"content\\\":\\\"# 你好\\\\n\\\\n来自 AI\\\"}\"}}]}}]}",
                        "",
                        "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"tool_calls\"}]}",
                        "",
                        "data: [DONE]",
                        "");
                }
                else
                {
                    sse = string.Join("\n",
                        "data: {\"choices\":[{\"delta\":{\"content\":\"已\"}}]}",
                        "",
                        "data: {\"choices\":[{\"delta\":{\"content\":\"创建笔记。\"}}]}",
                        "",
                        "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}",
                        "",
                        "data: [DONE]",
                        "");
                }
                await Task.CompletedTask;
                return SseResponse(sse);
            });

            using var http = new HttpClient(handler);
            using var client = new OpenAiCompatibleClient(http);
            using var service = new AiAgentService(
                configStore,
                client,
                Path.Combine(_ws.Root, "chats"),
                id => id == "ws1" ? new AiWorkspace("ws1", "测试工作区", _ws.Root) : null);

            var events = new List<AiTurnEvent>();
            var done = new TaskCompletionSource<AiTurnEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
            service.TurnEvent += payload =>
            {
                lock (events)
                    events.Add(payload);
                if (payload.Type is "done" or "error" or "cancelled")
                    done.TrySetResult(payload);
            };

            AiSendResult sent = service.Send("ws1", "帮我新建一篇测试笔记", null);
            Assert.False(string.IsNullOrWhiteSpace(sent.TurnId));

            AiTurnEvent final = await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(final.Type == "done", final.Error);

            Assert.True(File.Exists(Path.Combine(_ws.Root, "测试.md")));
            Assert.Contains("来自 AI", File.ReadAllText(Path.Combine(_ws.Root, "测试.md")));

            lock (events)
            {
                Assert.Contains(events, e => e.Type == "start" && e.UserMessage?.Content == "帮我新建一篇测试笔记");
                Assert.Contains(events, e => e.Type == "tool_start" && e.ToolName == "write_file");
                Assert.Contains(events, e => e.Type == "tool_end" && e.Ok == true);
                Assert.Contains(events, e => e.Type == "delta" && e.Content == "已");
                Assert.Equal("已创建笔记。", final.Content);
            }

            Assert.Equal(2, requests.Count);
            using (JsonDocument first = JsonDocument.Parse(requests[0]))
            {
                Assert.Equal("test-model", first.RootElement.GetProperty("model").GetString());
                Assert.True(first.RootElement.GetProperty("stream").GetBoolean());
                Assert.Equal(JsonValueKind.Array, first.RootElement.GetProperty("tools").ValueKind);
                Assert.Equal("system", first.RootElement.GetProperty("messages")[0].GetProperty("role").GetString());
            }
            using (JsonDocument second = JsonDocument.Parse(requests[1]))
            {
                JsonElement messages = second.RootElement.GetProperty("messages");
                JsonElement assistantCall = messages.EnumerateArray()
                    .First(m => m.TryGetProperty("tool_calls", out _));
                Assert.Equal("call_1", assistantCall.GetProperty("tool_calls")[0].GetProperty("id").GetString());
                JsonElement toolMessage = messages.EnumerateArray()
                    .Last(m => m.GetProperty("role").GetString() == "tool");
                Assert.Equal("call_1", toolMessage.GetProperty("tool_call_id").GetString());
                Assert.Contains("测试.md", toolMessage.GetProperty("content").GetString());
            }

            AiHistoryResult history = service.GetHistory("ws1");
            Assert.False(history.Running);
            Assert.Equal(2, history.Messages.Count);
            Assert.Equal("user", history.Messages[0].Role);
            Assert.Equal("assistant", history.Messages[1].Role);
            Assert.Equal("已创建笔记。", history.Messages[1].Content);
            Assert.NotNull(history.Messages[1].Tools);
            Assert.Equal("write_file", history.Messages[1].Tools![0].Name);

            // 历史持久化：新实例读取到同样的对话
            using var reloadedService = new AiAgentService(
                configStore,
                client,
                Path.Combine(_ws.Root, "chats"),
                id => id == "ws1" ? new AiWorkspace("ws1", "测试工作区", _ws.Root) : null);
            AiHistoryResult reloaded = reloadedService.GetHistory("ws1");
            Assert.Equal(2, reloaded.Messages.Count);
            Assert.Equal("已创建笔记。", reloaded.Messages[1].Content);
        }
        finally
        {
            Environment.SetEnvironmentVariable("SIGNOTE_AI_API_KEY", prevKey);
        }
    }

    [Fact]
    public async Task Agent_ReportsHttpErrorAsErrorEvent()
    {
        string? prevKey = Environment.GetEnvironmentVariable("SIGNOTE_AI_API_KEY");
        Environment.SetEnvironmentVariable("SIGNOTE_AI_API_KEY", null);
        try
        {
            AiConfigStore configStore = NewConfigStore();
            configStore.Update(new AiConfigPatch
            {
                BaseUrl = "https://model.example.com/v1",
                ApiKey = "sk-bad-123456789",
                Model = "test-model",
            });
            var handler = new ScriptedHandler((_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent("{\"error\":{\"message\":\"invalid api key\"}}", Encoding.UTF8, "application/json"),
            }));
            using var http = new HttpClient(handler);
            using var client = new OpenAiCompatibleClient(http);
            using var service = new AiAgentService(
                configStore,
                client,
                Path.Combine(_ws.Root, "chats"),
                id => new AiWorkspace(id, "测试工作区", _ws.Root));

            var done = new TaskCompletionSource<AiTurnEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
            service.TurnEvent += payload =>
            {
                if (payload.Type is "done" or "error" or "cancelled")
                    done.TrySetResult(payload);
            };

            service.Send("ws1", "你好", null);
            AiTurnEvent final = await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal("error", final.Type);
            Assert.Contains("API Key", final.Error);
            AiHistoryResult history = service.GetHistory("ws1");
            Assert.False(history.Running);
            Assert.Contains(history.Messages, m => m.Role == "assistant" && !string.IsNullOrEmpty(m.Error));
        }
        finally
        {
            Environment.SetEnvironmentVariable("SIGNOTE_AI_API_KEY", prevKey);
        }
    }

    [Fact]
    public void Agent_SendWithoutApiKeyThrows()
    {
        string? prevKey = Environment.GetEnvironmentVariable("SIGNOTE_AI_API_KEY");
        Environment.SetEnvironmentVariable("SIGNOTE_AI_API_KEY", null);
        try
        {
            AiConfigStore configStore = NewConfigStore();
            configStore.Update(new AiConfigPatch { ClearApiKey = true });
            using var service = new AiAgentService(
                configStore,
                new OpenAiCompatibleClient(new HttpClient(new ScriptedHandler((_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))))),
                Path.Combine(_ws.Root, "chats"),
                id => new AiWorkspace(id, "测试工作区", _ws.Root));

            InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => service.Send("ws1", "你好", null));
            Assert.Contains("API Key", error.Message);
        }
        finally
        {
            Environment.SetEnvironmentVariable("SIGNOTE_AI_API_KEY", prevKey);
        }
    }

    private static HttpResponseMessage SseResponse(string sse) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(sse, Encoding.UTF8, "text/event-stream"),
    };

    private sealed class ScriptedHandler : HttpMessageHandler
    {
        private readonly Func<int, string, CancellationToken, Task<HttpResponseMessage>> _respond;
        private int _index;

        public ScriptedHandler(Func<int, string, CancellationToken, Task<HttpResponseMessage>> respond)
        {
            _respond = respond;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            int index = Interlocked.Increment(ref _index) - 1;
            return await _respond(index, body, cancellationToken).ConfigureAwait(false);
        }
    }
}
