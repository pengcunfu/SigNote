using System.Diagnostics;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using SigNote.Core;
using SigNote.Core.Ai.Models;
using SigNote.Core.Documents.Models;
using SigNote.Core.Files.Services;
using SigNote.Core.Services;
using SigNote.Core.Session.Services;
using SigNote.Core.Settings.Services;
using SigNote.Core.Sync.Models;
using SigNote.Core.Workspaces.Models;
using SigNote.Host.Infrastructure;

namespace SigNote.Host.WebShell;

/// <summary>
/// Vue SPA 与宿主之间的进程内 JSON-RPC（WebMessage 传输）。
/// 请求 { id, method, params } → 响应 { id, result } / { id, error }；事件 { event, payload }。
/// 只接受 signote.local（或开发模式 dev server）来源的消息。
/// </summary>
internal sealed class WebShellBridge : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly CoreWebView2 _core;
    private readonly WebShellWindow _window;
    private readonly UpdateManager _updates = new();
    private readonly TaskCompletionSource<bool> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly int _uiThreadId;
    private readonly SynchronizationContext? _uiContext;
    private bool _disposed;
    private bool _folderPickerOpen;
    private bool _filePickerOpen;
    private bool _coverPickerOpen;

    public WebShellBridge(CoreWebView2 core, WebShellWindow window)
    {
        _core = core;
        _window = window;
        _uiThreadId = Environment.CurrentManagedThreadId;
        _uiContext = SynchronizationContext.Current;

        CoreServices.Watchers.Changed += OnFilesChanged;
        CoreServices.Sync.StatusChanged += OnSyncStatusChanged;
        CoreServices.Ai.TurnEvent += OnAiTurnEvent;
        // 多工作区：启动时监听所有已登记且仍存在的文件夹，事件按 workspaceId 路由到界面
        foreach (Workspace workspace in CoreServices.Workspaces.ListRecent())
        {
            if (Directory.Exists(workspace.Path))
                CoreServices.Watchers.Watch(workspace.Id, workspace.Path);
        }
    }

    public Task Ready => _ready.Task;

    public bool IsReady => _ready.Task.IsCompletedSuccessfully;

    public void Attach()
    {
        _core.WebMessageReceived += OnWebMessageReceived;
    }

    public void PostEvent(string name, object? payload)
    {
        if (_disposed)
            return;
        if (Environment.CurrentManagedThreadId == _uiThreadId)
        {
            PostEventCore(name, payload);
        }
        else if (_uiContext is not null)
        {
            _uiContext.Post(_ => PostEventCore(name, payload), null);
        }
        else
        {
            _window.Dispatcher.BeginInvoke(new Action(() => PostEventCore(name, payload)), DispatcherPriority.Normal);
        }
    }

    private void PostEventCore(string name, object? payload)
    {
        if (_disposed)
            return;
        try
        {
            string json = JsonSerializer.Serialize(new { @event = name, payload }, JsonOptions);
            _core.PostWebMessageAsJson(json);
        }
        catch
        {
            // 页面销毁/进程退出时忽略
        }
    }

    private void OnFilesChanged(FileWatcherService.ChangeEvent change)
    {
        PostEvent("files.changed", new
        {
            workspaceId = change.WorkspaceId,
            dirs = change.Dirs,
            paths = change.Paths,
            full = change.Full,
        });
    }

    private void OnSyncStatusChanged(SyncStatus status)
    {
        PostEvent("sync.status", status);
    }

    private void OnAiTurnEvent(AiTurnEvent payload)
    {
        PostEvent("ai.turn", payload);
    }

    private static void ScheduleSync(Workspace workspace)
    {
        if (Directory.Exists(workspace.Path))
            CoreServices.Sync.ScheduleSync(workspace.Id, workspace.Path);
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        long id = 0;
        try
        {
            if (!_window.IsTrustedOrigin(e.Source))
            {
                Log($"拒绝来源不明的 WebMessage：{e.Source}");
                return;
            }

            using JsonDocument document = JsonDocument.Parse(e.WebMessageAsJson);
            JsonElement root = document.RootElement;
            if (root.ValueKind == JsonValueKind.String)
            {
                using JsonDocument inner = JsonDocument.Parse(root.GetString() ?? "{}");
                root = inner.RootElement.Clone();
            }
            if (root.ValueKind != JsonValueKind.Object)
                return;
            if (!root.TryGetProperty("id", out JsonElement idElement) || !idElement.TryGetInt64(out id))
                return;
            if (!root.TryGetProperty("method", out JsonElement methodElement) || methodElement.ValueKind != JsonValueKind.String)
                return;

            string method = methodElement.GetString() ?? "";
            JsonElement? parameters = root.TryGetProperty("params", out JsonElement parametersElement)
                ? parametersElement.Clone()
                : null;

            object? result = await DispatchAsync(method, parameters).ConfigureAwait(true);
            PostResult(id, result);
        }
        catch (Exception ex)
        {
            Log($"RPC 失败: {ex.Message}");
            if (id != 0)
                PostError(id, "E_HOST", ex.Message);
        }
    }

    private void PostResult(long id, object? result)
    {
        if (_disposed)
            return;
        try
        {
            string json = JsonSerializer.Serialize(new { id, result }, JsonOptions);
            _core.PostWebMessageAsJson(json);
        }
        catch
        {
            // ignore
        }
    }

    private void PostError(long id, string code, string message)
    {
        if (_disposed)
            return;
        try
        {
            string json = JsonSerializer.Serialize(new { id, error = new { code, message } }, JsonOptions);
            _core.PostWebMessageAsJson(json);
        }
        catch
        {
            // ignore
        }
    }

    private async Task<object?> DispatchAsync(string method, JsonElement? parameters)
    {
        switch (method)
        {
            case "app.ready":
            case "app.info":
            {
                var info = new
                {
                    name = "SigNote",
                    version = VersionInfo.Version,
                    dataDir = AppPaths.UserDataDirectory,
                    devMode = WebShellWindow.IsDevMode,
                    launchFile = method == "app.ready" ? LaunchArgs.FilePath : null,
                    updatedTo = StartupHooks.UpdatedTo,
                    rolledBackFrom = StartupHooks.RolledBackFrom,
                    rolledBackTo = StartupHooks.RolledBackTo,
                    manualRollback = StartupHooks.ManualRollback,
                };
                if (method == "app.ready")
                    _ready.TrySetResult(true);
                return info;
            }

            case "window.minimize":
                _window.MinimizeWindow();
                return new { ok = true };

            case "window.toggleMaximize":
                return new { maximized = _window.ToggleMaximize() };

            case "window.close":
            {
                bool force = GetBool(parameters, "force");
                _ = _window.Dispatcher.BeginInvoke(new Action(() => _window.CloseWindow(force)));
                return new { ok = true };
            }

            case "window.drag":
                _ = _window.Dispatcher.BeginInvoke(new Action(() => _window.BeginWindowDrag()));
                return new { ok = true };

            case "window.resize":
            {
                string edge = GetString(parameters, "edge") ?? "";
                _ = _window.Dispatcher.BeginInvoke(new Action(() => _window.BeginWindowResize(edge)));
                return new { ok = true };
            }

            case "log.error":
            {
                Log($"webui[{GetString(parameters, "source")}]: {GetString(parameters, "message")}\n{GetString(parameters, "stack")}");
                return new { ok = true };
            }

            case "shell.openExternal":
            {
                string url = GetString(parameters, "url") ?? "";
                OpenExternal(url);
                return new { ok = true };
            }

            case "workspace.open":
            {
                string path = GetString(parameters, "path") ?? "";
                Workspace workspace = CoreServices.Workspaces.Open(path);
                CoreServices.Watchers.Watch(workspace.Id, workspace.Path);
                ScheduleSync(workspace);
                await CoreServices.Sync.EnsureAutoBackupAsync(workspace.Id, workspace.Path, workspace.Name);
                return workspace;
            }

            case "workspace.create":
            {
                string name = GetString(parameters, "name") ?? "";
                Workspace workspace = CoreServices.Workspaces.Create(name);
                CoreServices.Watchers.Watch(workspace.Id, workspace.Path);
                ScheduleSync(workspace);
                await CoreServices.Sync.EnsureAutoBackupAsync(workspace.Id, workspace.Path, workspace.Name);
                return workspace;
            }

            case "workspace.importFolder":
            {
                string path = GetString(parameters, "path") ?? "";
                Workspace workspace = CoreServices.Workspaces.ImportFolder(path);
                CoreServices.Watchers.Watch(workspace.Id, workspace.Path);
                ScheduleSync(workspace);
                await CoreServices.Sync.EnsureAutoBackupAsync(workspace.Id, workspace.Path, workspace.Name);
                return workspace;
            }

            case "workspace.activate":
            {
                string id = GetString(parameters, "id") ?? "";
                Workspace workspace = CoreServices.Workspaces.Activate(id);
                CoreServices.Watchers.Watch(workspace.Id, workspace.Path);
                ScheduleSync(workspace);
                await CoreServices.Sync.EnsureAutoBackupAsync(workspace.Id, workspace.Path, workspace.Name);
                return workspace;
            }

            case "workspace.close":
            {
                Workspace? current = CoreServices.Workspaces.Current;
                if (current is not null)
                    CoreServices.Sync.ClearActiveWorkspace(current.Id);
                CoreServices.Workspaces.Close();
                return new { ok = true };
            }

            case "workspace.recent":
                return new
                {
                    items = CoreServices.Workspaces.ListRecent(),
                    currentId = CoreServices.Workspaces.Current?.Id,
                };

            case "workspace.rename":
            {
                string id = GetString(parameters, "id") ?? "";
                string name = GetString(parameters, "name") ?? "";
                return CoreServices.Workspaces.Rename(id, name);
            }

            case "workspace.setCover":
            {
                string id = GetString(parameters, "id") ?? "";
                string? cover = GetString(parameters, "cover");
                return CoreServices.Workspaces.SetCover(id, cover);
            }

            case "workspace.pickCover":
            {
                string id = GetString(parameters, "id") ?? "";
                Workspace target = CoreServices.Workspaces.Get(id)
                    ?? throw new InvalidOperationException("工作区不存在或已被移除");
                if (_coverPickerOpen)
                    return null;
                _coverPickerOpen = true;
                try
                {
                    var dialog = new Microsoft.Win32.OpenFileDialog
                    {
                        Title = $"为「{target.Name}」选择封面图片",
                        Multiselect = false,
                        Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.webp;*.gif;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.gif;*.bmp|所有文件 (*.*)|*.*",
                    };
                    string? initial = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                    if (!string.IsNullOrEmpty(initial) && Directory.Exists(initial))
                        dialog.InitialDirectory = initial;
                    bool? ok = dialog.ShowDialog(_window);
                    if (ok != true)
                        return null;
                    return CoreServices.Workspaces.PickCover(id, dialog.FileName);
                }
                finally
                {
                    _coverPickerOpen = false;
                }
            }

            case "workspace.removeRecent":
            {
                string id = GetString(parameters, "id") ?? "";
                CoreServices.Watchers.Unwatch(id);
                CoreServices.Sync.ClearActiveWorkspace(id);
                CoreServices.Workspaces.RemoveRecent(id);
                return new { ok = true };
            }

            case "workspace.pickFolder":
            {
                // 模态对话框会泵送消息循环，重复请求不能再叠一个对话框
                if (_folderPickerOpen)
                    return new { path = (string?)null };
                _folderPickerOpen = true;
                try
                {
                    var dialog = new Microsoft.Win32.OpenFolderDialog
                    {
                        Title = GetString(parameters, "title") ?? "选择要导入的文件夹",
                        Multiselect = false,
                    };
                    string? initial = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                    if (!string.IsNullOrEmpty(initial) && Directory.Exists(initial))
                        dialog.InitialDirectory = initial;
                    bool? ok = dialog.ShowDialog(_window);
                    return new { path = ok == true ? dialog.FolderName : null };
                }
                finally
                {
                    _folderPickerOpen = false;
                }
            }

            case "document.pickFiles":
            {
                if (_filePickerOpen)
                    return new { paths = Array.Empty<string>() };
                _filePickerOpen = true;
                try
                {
                    var dialog = new Microsoft.Win32.OpenFileDialog
                    {
                        Title = GetString(parameters, "title") ?? "选择要导入的文件",
                        Multiselect = true,
                        Filter = "Markdown 与文本文件 (*.md;*.markdown;*.txt)|*.md;*.markdown;*.mdown;*.mkd;*.mkdn;*.txt|所有文件 (*.*)|*.*",
                    };
                    string? initial = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                    if (!string.IsNullOrEmpty(initial) && Directory.Exists(initial))
                        dialog.InitialDirectory = initial;
                    bool? ok = dialog.ShowDialog(_window);
                    return new { paths = ok == true ? dialog.FileNames : Array.Empty<string>() };
                }
                finally
                {
                    _filePickerOpen = false;
                }
            }

            case "files.tree":
            {
                Workspace workspace = RequireWorkspace(parameters);
                string dir = GetString(parameters, "dir") ?? "";
                return new { entries = WorkspaceFileService.ListDirectory(workspace.Path, dir) };
            }

            case "files.listAll":
            {
                Workspace workspace = RequireWorkspace(parameters);
                return new { files = WorkspaceFileService.ListAllNotes(workspace.Path) };
            }

            case "files.create":
            {
                Workspace workspace = RequireWorkspace(parameters);
                string parent = GetString(parameters, "parent") ?? "";
                string name = GetString(parameters, "name") ?? "";
                string kind = GetString(parameters, "kind") ?? "file";
                string path = WorkspaceFileService.Create(workspace.Path, parent, name, kind == "dir");
                ScheduleSync(workspace);
                return new { path };
            }

            case "files.import":
            {
                Workspace workspace = RequireWorkspace(parameters);
                string parent = GetString(parameters, "parent") ?? "";
                List<string> sources = GetStringArray(parameters, "paths");
                List<string> imported = WorkspaceFileService.ImportFiles(workspace.Path, parent, sources);
                if (imported.Count > 0)
                    ScheduleSync(workspace);
                return new { paths = imported };
            }

            case "files.rename":
            {
                Workspace workspace = RequireWorkspace(parameters);
                string path = GetString(parameters, "path") ?? "";
                string newName = GetString(parameters, "newName") ?? "";
                string renamed = WorkspaceFileService.Rename(workspace.Path, path, newName);
                ScheduleSync(workspace);
                return new { path = renamed };
            }

            case "files.delete":
            {
                Workspace workspace = RequireWorkspace(parameters);
                string path = GetString(parameters, "path") ?? "";
                WorkspaceFileService.Delete(workspace.Path, path, recycle: true);
                ScheduleSync(workspace);
                return new { ok = true };
            }

            case "files.reveal":
            {
                Workspace workspace = RequireWorkspace(parameters);
                string rel = GetString(parameters, "path") ?? "";
                string full = WorkspaceFileService.ResolvePath(workspace.Path, rel);
                RevealInExplorer(full, isFile: File.Exists(full));
                return new { ok = true };
            }

            case "files.search":
            {
                Workspace workspace = RequireWorkspace(parameters);
                string query = GetString(parameters, "query") ?? "";
                bool caseSensitive = GetBool(parameters, "caseSensitive");
                return CoreServices.Search.Search(workspace.Path, query, caseSensitive);
            }

            case "trash.list":
            {
                Workspace workspace = RequireWorkspace(parameters);
                return new { items = TrashService.List(workspace.Path) };
            }

            case "trash.restore":
            {
                Workspace workspace = RequireWorkspace(parameters);
                string id = GetString(parameters, "id") ?? "";
                string path = TrashService.Restore(workspace.Path, id);
                ScheduleSync(workspace);
                return new { path };
            }

            case "trash.delete":
            {
                Workspace workspace = RequireWorkspace(parameters);
                TrashService.DeletePermanently(workspace.Path, GetString(parameters, "id") ?? "");
                return new { ok = true };
            }

            case "trash.empty":
            {
                Workspace workspace = RequireWorkspace(parameters);
                TrashService.Empty(workspace.Path);
                return new { ok = true };
            }

            case "document.read":
            {
                Workspace workspace = RequireWorkspace(parameters);
                return CoreServices.Documents.Read(workspace.Path, GetString(parameters, "path") ?? "");
            }

            case "document.save":
            {
                Workspace workspace = RequireWorkspace(parameters);
                DocumentSaveResult saved = CoreServices.Documents.Save(
                    workspace.Path,
                    GetString(parameters, "path") ?? "",
                    GetString(parameters, "content") ?? "",
                    GetLong(parameters, "baseMtimeMs"),
                    GetString(parameters, "eol") ?? "lf",
                    GetString(parameters, "encoding") ?? "utf-8",
                    GetBool(parameters, "force"));
                if (saved.Ok)
                    ScheduleSync(workspace);
                return saved;
            }

            case "document.stat":
            {
                Workspace workspace = RequireWorkspace(parameters);
                string rel = GetString(parameters, "path") ?? "";
                string full;
                try
                {
                    full = WorkspaceFileService.ResolvePath(workspace.Path, rel);
                }
                catch
                {
                    return new { exists = false, mtimeMs = 0L };
                }
                return new
                {
                    exists = File.Exists(full),
                    mtimeMs = File.Exists(full) ? WorkspaceFileService.ToMs(File.GetLastWriteTimeUtc(full)) : 0L,
                };
            }

            case "settings.get":
                return CoreServices.Settings.Get();

            case "settings.update":
            {
                AppSettings current = CoreServices.Settings.Get();
                if (parameters is { } p && p.TryGetProperty("patch", out JsonElement patch) && patch.ValueKind == JsonValueKind.Object)
                {
                    if (patch.TryGetProperty("theme", out JsonElement theme) && theme.ValueKind == JsonValueKind.String)
                        current.Theme = theme.GetString() ?? current.Theme;
                    if (patch.TryGetProperty("sidebarVisible", out JsonElement sidebarVisible) && sidebarVisible.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        current.SidebarVisible = sidebarVisible.GetBoolean();
                    if (patch.TryGetProperty("sidebarWidth", out JsonElement sidebarWidth) && sidebarWidth.ValueKind == JsonValueKind.Number)
                        current.SidebarWidth = sidebarWidth.GetDouble();
                    if (patch.TryGetProperty("fontSize", out JsonElement fontSize) && fontSize.ValueKind == JsonValueKind.Number)
                        current.FontSize = fontSize.GetDouble();
                    if (patch.TryGetProperty("lineWidth", out JsonElement lineWidth) && lineWidth.ValueKind == JsonValueKind.Number)
                        current.LineWidth = lineWidth.GetDouble();
                    if (patch.TryGetProperty("autoSave", out JsonElement autoSave) && autoSave.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        current.AutoSave = autoSave.GetBoolean();
                    if (patch.TryGetProperty("defaultMode", out JsonElement defaultMode) && defaultMode.ValueKind == JsonValueKind.String)
                        current.DefaultMode = defaultMode.GetString() ?? current.DefaultMode;
                    if (patch.TryGetProperty("autoCheckUpdates", out JsonElement autoCheckUpdates) && autoCheckUpdates.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        current.AutoCheckUpdates = autoCheckUpdates.GetBoolean();
                }
                return CoreServices.Settings.Update(current);
            }

            case "update.info":
                return new
                {
                    currentVersion = _updates.CurrentVersion,
                    hasBackup = _updates.HasBackup,
                };

            case "update.check":
                return await _updates.CheckAsync().ConfigureAwait(true);

            case "update.install":
            {
                string? expectedVersion = GetString(parameters, "version");
                UpdateInstallResult result = await _updates
                    .InstallAsync(
                        expectedVersion,
                        percent => PostEvent("update.progress", new { percent, stage = "downloading" }))
                    .ConfigureAwait(true);
                // 响应先回给界面，界面保存完文档后会主动关闭窗口；这里留一个兜底关闭。
                _ = CloseAfterDelayAsync(1500);
                return result;
            }

            case "update.rollback":
            {
                if (!_updates.RollbackAndRestart())
                    throw new InvalidOperationException("没有可回滚的上一版本备份");
                _ = CloseAfterDelayAsync(1500);
                return new { ok = true };
            }

            case "session.load":
                return CoreServices.Session.Load();

            case "session.save":
            {
                if (parameters is { } p && p.TryGetProperty("state", out JsonElement stateElement))
                {
                    SessionState? state = stateElement.Deserialize<SessionState>(JsonOptions);
                    if (state is not null)
                        CoreServices.Session.Save(state);
                }
                return new { ok = true };
            }

            case "sync.status":
            {
                Workspace? target = OptionalWorkspace(parameters);
                return CoreServices.Sync.GetStatus(target?.Id);
            }

            case "sync.login":
            case "sync.register":
            {
                string serverUrl = GetString(parameters, "serverUrl") ?? "";
                string username = GetString(parameters, "username") ?? "";
                string password = GetString(parameters, "password") ?? "";
                var result = method == "sync.register"
                    ? await CoreServices.Sync.RegisterAsync(serverUrl, username, password)
                    : await CoreServices.Sync.LoginAsync(serverUrl, username, password);
                Workspace? loginWorkspace = CoreServices.Workspaces.Current;
                if (loginWorkspace is not null)
                    await CoreServices.Sync.EnsureAutoBackupAsync(loginWorkspace.Id, loginWorkspace.Path, loginWorkspace.Name);
                return result;
            }

            case "sync.logout":
                await CoreServices.Sync.LogoutAsync();
                return CoreServices.Sync.GetStatus(CoreServices.Workspaces.Current?.Id);

            case "sync.spaces":
                return new { items = await CoreServices.Sync.ListSpacesAsync() };

            case "sync.createSpace":
                return await CoreServices.Sync.CreateSpaceAsync(GetString(parameters, "name") ?? "");

            case "sync.bind":
            {
                Workspace workspace = RequireWorkspace(parameters);
                var space = new SyncSpaceInfo
                {
                    Id = GetString(parameters, "spaceId") ?? "",
                    Name = GetString(parameters, "spaceName") ?? "",
                };
                CoreServices.Sync.BindSpace(workspace.Id, space);
                return CoreServices.Sync.GetStatus(workspace.Id);
            }

            case "sync.unbind":
            {
                Workspace? target = OptionalWorkspace(parameters);
                if (target is not null)
                    CoreServices.Sync.UnbindSpace(target.Id);
                return CoreServices.Sync.GetStatus(target?.Id);
            }

            case "sync.setAutoSync":
            {
                bool enabled = GetBool(parameters, "enabled");
                CoreServices.Sync.SetAutoSync(enabled);
                Workspace? target = OptionalWorkspace(parameters);
                if (target is not null)
                {
                    if (enabled)
                        await CoreServices.Sync.EnsureAutoBackupAsync(target.Id, target.Path, target.Name);
                    else
                        CoreServices.Sync.ClearActiveWorkspace();
                }
                return CoreServices.Sync.GetStatus(target?.Id);
            }

            case "ai.config.get":
                return CoreServices.Ai.GetConfig();

            case "ai.config.update":
            {
                var patch = new AiConfigPatch();
                if (parameters is { } p && p.TryGetProperty("patch", out JsonElement patchElement) && patchElement.ValueKind == JsonValueKind.Object)
                {
                    if (patchElement.TryGetProperty("provider", out JsonElement provider) && provider.ValueKind == JsonValueKind.String)
                        patch.Provider = provider.GetString();
                    if (patchElement.TryGetProperty("baseUrl", out JsonElement baseUrl) && baseUrl.ValueKind == JsonValueKind.String)
                        patch.BaseUrl = baseUrl.GetString();
                    if (patchElement.TryGetProperty("model", out JsonElement model) && model.ValueKind == JsonValueKind.String)
                        patch.Model = model.GetString();
                    if (patchElement.TryGetProperty("temperature", out JsonElement temperature) && temperature.ValueKind == JsonValueKind.Number)
                        patch.Temperature = temperature.GetDouble();
                    if (patchElement.TryGetProperty("apiKey", out JsonElement apiKey) && apiKey.ValueKind == JsonValueKind.String)
                        patch.ApiKey = apiKey.GetString();
                    if (patchElement.TryGetProperty("clearApiKey", out JsonElement clearApiKey) && clearApiKey.ValueKind == JsonValueKind.True)
                        patch.ClearApiKey = true;
                }
                return CoreServices.Ai.UpdateConfig(patch);
            }

            case "ai.test":
                return await CoreServices.Ai.TestAsync().ConfigureAwait(true);

            case "ai.history":
            {
                Workspace? workspace = OptionalWorkspace(parameters);
                return CoreServices.Ai.GetHistory(workspace?.Id);
            }

            case "ai.send":
            {
                Workspace? workspace = OptionalWorkspace(parameters);
                string message = GetString(parameters, "message") ?? "";
                string? activePath = GetString(parameters, "activePath");
                return CoreServices.Ai.Send(workspace?.Id, message, activePath);
            }

            case "ai.stop":
            {
                Workspace? workspace = OptionalWorkspace(parameters);
                return new { ok = CoreServices.Ai.Stop(workspace?.Id) };
            }

            case "ai.clear":
            {
                Workspace? workspace = OptionalWorkspace(parameters);
                CoreServices.Ai.Clear(workspace?.Id);
                return new { ok = true };
            }

            case "sync.now":
            {
                Workspace workspace = RequireWorkspace(parameters);
                SyncSummary summary = await CoreServices.Sync.SyncNowAsync(workspace.Id, workspace.Path);
                return new { summary, status = CoreServices.Sync.GetStatus(workspace.Id) };
            }

            default:
                throw new InvalidOperationException($"未知方法：{method}");
        }
    }

    private async Task CloseAfterDelayAsync(int delayMs)
    {
        await Task.Delay(delayMs).ConfigureAwait(false);
        if (_disposed)
            return;
        try
        {
            _ = _window.Dispatcher.BeginInvoke(new Action(() => _window.CloseWindow(force: true)));
        }
        catch
        {
            // 窗口已关闭时忽略
        }
    }

    private static Workspace? OptionalWorkspace(JsonElement? parameters)
    {
        string? id = GetString(parameters, "workspaceId");
        if (string.IsNullOrWhiteSpace(id))
            return CoreServices.Workspaces.Current;
        return CoreServices.Workspaces.Get(id);
    }

    private static Workspace RequireWorkspace(JsonElement? parameters) =>
        OptionalWorkspace(parameters) ?? throw new InvalidOperationException("尚未打开工作区");

    private static void RevealInExplorer(string full, bool isFile)
    {
        try
        {
            if (isFile)
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{full}\"") { UseShellExecute = false });
            else if (Directory.Exists(full))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{full}\"") { UseShellExecute = false });
        }
        catch
        {
            // 打开资源管理器失败忽略
        }
    }

    private static void OpenExternal(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed))
            return;
        if (parsed.Scheme is not ("http" or "https" or "mailto"))
            return;
        try
        {
            Process.Start(new ProcessStartInfo(parsed.AbsoluteUri) { UseShellExecute = true });
        }
        catch
        {
            // 打开失败忽略
        }
    }

    private static bool Has(JsonElement? parameters, string name) =>
        parameters is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out _);

    private static string? GetString(JsonElement? parameters, string name)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } p)
            return null;
        if (!p.TryGetProperty(name, out JsonElement value))
            return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => value.ToString(),
        };
    }

    private static List<string> GetStringArray(JsonElement? parameters, string name)
    {
        var result = new List<string>();
        if (parameters is not { ValueKind: JsonValueKind.Object } p)
            return result;
        if (!p.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.Array)
            return result;
        foreach (JsonElement item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                string? text = item.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                    result.Add(text);
            }
        }
        return result;
    }

    private static bool GetBool(JsonElement? parameters, string name)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } p)
            return false;
        if (!p.TryGetProperty(name, out JsonElement value))
            return false;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => bool.TryParse(value.GetString(), out bool parsed) && parsed,
            JsonValueKind.Number => value.TryGetInt64(out long n) && n != 0,
            _ => false,
        };
    }

    private static long GetLong(JsonElement? parameters, string name)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } p)
            return 0;
        if (!p.TryGetProperty(name, out JsonElement value))
            return 0;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long n))
            return n;
        if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), out long parsed))
            return parsed;
        return 0;
    }

    private static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogDirectory);
            File.AppendAllText(
                Path.Combine(AppPaths.LogDirectory, "bridge.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}\n");
        }
        catch
        {
            // 写日志失败忽略
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try { CoreServices.Watchers.Changed -= OnFilesChanged; } catch { }
        try { CoreServices.Sync.StatusChanged -= OnSyncStatusChanged; } catch { }
        try { CoreServices.Ai.TurnEvent -= OnAiTurnEvent; } catch { }
        try { _core.WebMessageReceived -= OnWebMessageReceived; } catch { }
    }
}
