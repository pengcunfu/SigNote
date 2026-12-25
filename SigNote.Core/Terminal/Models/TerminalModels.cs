namespace SigNote.Core.Terminal.Models;

/// <summary>终端输出事件：Data 为 Base64 编码的原始字节，前端解码后直接写入 xterm.js。</summary>
public sealed record TerminalDataEvent(int SessionId, string Data);

/// <summary>终端进程退出事件。</summary>
public sealed record TerminalExitEvent(int SessionId, int ExitCode);

/// <summary>终端启动结果：会话编号、实际工作目录与启动的命令。</summary>
public sealed record TerminalStartResult(int SessionId, string Cwd, string Command);
