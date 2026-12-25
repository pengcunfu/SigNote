using SigNote.Core.Documents.Services;
using SigNote.Core.Files.Services;
using SigNote.Core.Search.Services;
using SigNote.Core.Session.Services;
using SigNote.Core.Settings.Services;
using SigNote.Core.Sync.Services;
using SigNote.Core.Terminal.Services;
using SigNote.Core.Workspaces.Services;

namespace SigNote.Core.Services;

/// <summary>进程内服务定位器（与燧岚其它项目相同风格，无 DI 容器）。</summary>
public static class CoreServices
{
    public static WorkspaceService Workspaces { get; private set; } = null!;
    public static DocumentService Documents { get; private set; } = null!;
    public static WorkspaceSearchService Search { get; private set; } = null!;
    public static FileWatcherService Watchers { get; private set; } = null!;
    public static SettingsService Settings { get; private set; } = null!;
    public static SessionStore Session { get; private set; } = null!;
    public static WindowStateStore WindowStates { get; private set; } = null!;
    public static SyncService Sync { get; private set; } = null!;
    public static ClaudeTerminalService Terminal { get; private set; } = null!;

    public static void Initialize()
    {
        AppPaths.EnsureDirectories();
        Workspaces = new WorkspaceService();
        Documents = new DocumentService();
        Search = new WorkspaceSearchService();
        Watchers = new FileWatcherService();
        Settings = new SettingsService();
        Session = new SessionStore();
        WindowStates = new WindowStateStore();
        Sync = new SyncService();
        Terminal = new ClaudeTerminalService();
    }

    public static void Shutdown()
    {
        try { Terminal?.Dispose(); } catch { }
        try { Watchers?.Dispose(); } catch { }
        try { Sync?.Dispose(); } catch { }
    }
}
