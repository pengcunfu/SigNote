using SuiLanNote.Core.Documents.Services;
using SuiLanNote.Core.Files.Services;
using SuiLanNote.Core.Search.Services;
using SuiLanNote.Core.Session.Services;
using SuiLanNote.Core.Settings.Services;
using SuiLanNote.Core.Sync.Services;
using SuiLanNote.Core.Workspaces.Services;

namespace SuiLanNote.Core.Services;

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
    }

    public static void Shutdown()
    {
        try { Watchers?.Dispose(); } catch { }
        try { Sync?.Dispose(); } catch { }
    }
}
