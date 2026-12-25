using SigNote.Core.Terminal.Models;

namespace SigNote.Core.Terminal.Services;

/// <summary>
/// 管理单个 Claude Code 终端会话：定位 claude 命令、确定工作目录，
/// 把 ConPTY 输出 / 退出事件转发给宿主界面桥接层。
/// </summary>
public sealed class ClaudeTerminalService : IDisposable
{
    private readonly object _gate = new();
    private ConPtySession? _session;
    private int _currentId;
    private int _nextId;
    private bool _disposed;

    public event Action<TerminalDataEvent>? DataReceived;

    public event Action<TerminalExitEvent>? Exited;

    public bool IsRunning
    {
        get
        {
            lock (_gate)
                return _session is not null;
        }
    }

    /// <summary>在指定目录启动 Claude Code；cwd 为空或不存在时回退到用户主目录。</summary>
    public TerminalStartResult Start(string? cwd, int cols, int rows)
    {
        (string executable, string commandLine, string display) = ClaudeCommand.Resolve();
        string workingDirectory = ResolveWorkingDirectory(cwd);

        // 同一时间只保留一个会话：换工作区重启前先结束旧进程
        Stop();

        int sessionId = Interlocked.Increment(ref _nextId);
        int width = Math.Clamp(cols, 20, 400);
        int height = Math.Clamp(rows, 5, 200);

        ConPtySession session = ConPtySession.Start(
            executable,
            commandLine,
            workingDirectory,
            width,
            height,
            data => DataReceived?.Invoke(new TerminalDataEvent(sessionId, Convert.ToBase64String(data))),
            exitCode =>
            {
                lock (_gate)
                {
                    if (_currentId == sessionId)
                        _session = null;
                }
                Exited?.Invoke(new TerminalExitEvent(sessionId, exitCode));
            });

        lock (_gate)
        {
            if (_disposed)
            {
                session.Dispose();
                throw new ObjectDisposedException(nameof(ClaudeTerminalService));
            }
            _currentId = sessionId;
            _session = session.HasExited ? null : session;
        }

        return new TerminalStartResult(sessionId, workingDirectory, display);
    }

    public bool Write(int sessionId, byte[] data)
    {
        ConPtySession? session;
        lock (_gate)
        {
            session = _session;
            if (session is null || _currentId != sessionId)
                return false;
        }
        session.Write(data);
        return true;
    }

    public bool Resize(int sessionId, int cols, int rows)
    {
        ConPtySession? session;
        lock (_gate)
        {
            session = _session;
            if (session is null || _currentId != sessionId)
                return false;
        }
        session.Resize(Math.Clamp(cols, 20, 400), Math.Clamp(rows, 5, 200));
        return true;
    }

    /// <summary>结束会话；传入 sessionId 时仅当它仍是当前会话才结束。</summary>
    public void Stop(int? sessionId = null)
    {
        ConPtySession? session;
        lock (_gate)
        {
            if (sessionId is int id && id != 0 && _currentId != id)
                return;
            session = _session;
            _session = null;
        }
        session?.Dispose();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
        }
        Stop();
    }

    internal static string ResolveWorkingDirectory(string? cwd)
    {
        if (!string.IsNullOrWhiteSpace(cwd) && Directory.Exists(cwd))
            return Path.GetFullPath(cwd);
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile) && Directory.Exists(profile))
            return profile;
        return Path.GetTempPath();
    }
}

/// <summary>定位 claude 命令：优先 PATH 中的 claude.exe，其次 npm / 原生安装目录的包装脚本。</summary>
internal static class ClaudeCommand
{
    public static (string Executable, string CommandLine, string Display) Resolve()
    {
        string? overrideCommand = Environment.GetEnvironmentVariable("SIGNOTE_CLAUDE_COMMAND")?.Trim();
        if (!string.IsNullOrEmpty(overrideCommand))
        {
            string comspec = ComSpec();
            return (comspec, $"\"{comspec}\" /d /s /c \"{overrideCommand}\"", overrideCommand);
        }

        string? claude = FindClaude();
        if (claude is null)
            throw new InvalidOperationException("未找到 Claude Code（claude 命令）。请先安装 Claude Code，并确认 claude 已加入系统 PATH。");

        if (claude.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return (claude, $"\"{claude}\"", claude);

        // .cmd / .bat 包装脚本必须经由 cmd.exe 启动
        string cmd = ComSpec();
        return (cmd, $"\"{cmd}\" /d /s /c \"\"{claude}\"\"", claude);
    }

    internal static string? FindClaude()
    {
        string[] names = ["claude.exe", "claude.cmd", "claude.bat"];
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(path))
        {
            foreach (string raw in path.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string dir = raw.Trim('"');
                if (dir.Length == 0)
                    continue;
                foreach (string name in names)
                {
                    try
                    {
                        string candidate = Path.Combine(dir, name);
                        if (File.Exists(candidate))
                            return candidate;
                    }
                    catch
                    {
                        // PATH 中的非法路径忽略
                    }
                }
            }
        }

        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string[] fallbacks =
        [
            Path.Combine(appData, "npm", "claude.cmd"),
            Path.Combine(profile, ".local", "bin", "claude.exe"),
            Path.Combine(profile, ".local", "bin", "claude.cmd"),
        ];
        foreach (string candidate in fallbacks)
        {
            if (!string.IsNullOrEmpty(candidate) && File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    private static string ComSpec()
    {
        string? value = Environment.GetEnvironmentVariable("ComSpec");
        return !string.IsNullOrWhiteSpace(value) && File.Exists(value) ? value : "cmd.exe";
    }
}
