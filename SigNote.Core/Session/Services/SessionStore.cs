using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SigNote.Core.Session.Services;

/// <summary>上次退出时某个工作区里打开的标签与激活文件。</summary>
public sealed class WorkspaceSessionState
{
    public string WorkspaceId { get; set; } = "";
    public List<string> OpenFiles { get; set; } = [];
    public string? ActiveFile { get; set; }
    public string? Mode { get; set; }
}

/// <summary>上次退出时的界面会话：工作区、打开的标签与激活文件。</summary>
public sealed class SessionState
{
    /// <summary>当前（激活）工作区 Id，兼容旧字段。</summary>
    public string? WorkspaceId { get; set; }
    public List<string> OpenFiles { get; set; } = [];
    public string? ActiveFile { get; set; }
    /// <summary>files | search | outline</summary>
    public string? SidebarTab { get; set; }
    public string? Mode { get; set; }
    /// <summary>多工作区模式下当前激活的工作区 Id。</summary>
    public string? ActiveWorkspaceId { get; set; }
    /// <summary>各工作区分别保留的打开标签。</summary>
    public List<WorkspaceSessionState> Workspaces { get; set; } = [];
}

public sealed class SessionStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _file;
    private readonly object _gate = new();

    public SessionStore(string? file = null)
    {
        _file = file ?? AppPaths.SessionFile;
    }

    public SessionState Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_file))
                    return new SessionState();
                SessionState? state = JsonSerializer.Deserialize<SessionState>(File.ReadAllText(_file), JsonOptions);
                if (state is null)
                    return new SessionState();
                state.OpenFiles ??= [];
                state.Workspaces ??= [];
                state.Workspaces.RemoveAll(w => string.IsNullOrWhiteSpace(w.WorkspaceId));
                foreach (WorkspaceSessionState workspace in state.Workspaces)
                    workspace.OpenFiles ??= [];
                return state;
            }
            catch
            {
                return new SessionState();
            }
        }
    }

    public void Save(SessionState state)
    {
        lock (_gate)
        {
            try
            {
                AtomicFile.WriteAllText(_file, JsonSerializer.Serialize(state, JsonOptions));
            }
            catch
            {
                // 持久化失败不影响当前会话
            }
        }
    }
}

/// <summary>主窗口位置与尺寸。</summary>
public sealed record WindowPlacement(double Left, double Top, double Width, double Height, bool Maximized);

public sealed class WindowStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _file;

    public WindowStateStore(string? file = null)
    {
        _file = file ?? AppPaths.WindowStateFile;
    }

    public WindowPlacement? Load()
    {
        try
        {
            if (!File.Exists(_file))
                return null;
            return JsonSerializer.Deserialize<WindowPlacement>(File.ReadAllText(_file), JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public void Save(WindowPlacement placement)
    {
        try
        {
            AtomicFile.WriteAllText(_file, JsonSerializer.Serialize(placement, JsonOptions));
        }
        catch
        {
            // 忽略
        }
    }
}
