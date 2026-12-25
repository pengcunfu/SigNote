using System.Text;
using SigNote.Core.Terminal.Models;
using SigNote.Core.Terminal.Services;

namespace SigNote.Tests;

public class TerminalTests
{
    [Fact]
    public void ConPty_RunsCommandAndStreamsOutput()
    {
        string comspec = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
        using var exitEvent = new ManualResetEventSlim(false);
        using var seen = new ManualResetEventSlim(false);
        using var output = new MemoryStream();
        int exitCode = -1;

        using ConPtySession session = ConPtySession.Start(
            comspec,
            $"\"{comspec}\" /d /c \"echo sig-note-pty-ok\"",
            Path.GetTempPath(),
            80,
            24,
            data =>
            {
                lock (output)
                {
                    output.Write(data);
                    if (Encoding.UTF8.GetString(output.ToArray()).Contains("sig-note-pty-ok"))
                        seen.Set();
                }
            },
            code =>
            {
                exitCode = code;
                exitEvent.Set();
            });

        Assert.True(exitEvent.Wait(TimeSpan.FromSeconds(10)), "终端进程未在预期时间内退出");
        string text;
        lock (output)
            text = Encoding.UTF8.GetString(output.ToArray());
        Assert.True(seen.IsSet, text);
        Assert.Equal(0, exitCode);
    }

    [Fact]
    public void ConPty_InteractiveWriteAndResize()
    {
        string comspec = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
        using var exitEvent = new ManualResetEventSlim(false);
        using var seen = new ManualResetEventSlim(false);
        using var output = new MemoryStream();

        using ConPtySession session = ConPtySession.Start(
            comspec,
            $"\"{comspec}\" /d /k",
            Path.GetTempPath(),
            80,
            24,
            data =>
            {
                lock (output)
                {
                    output.Write(data);
                    if (Encoding.UTF8.GetString(output.ToArray()).Contains("sig-note-interactive"))
                        seen.Set();
                }
            },
            _ => exitEvent.Set());

        session.Resize(120, 40);
        session.Write(Encoding.UTF8.GetBytes("echo sig-note-interactive\r\n"));
        bool got = seen.Wait(TimeSpan.FromSeconds(5));
        string text;
        lock (output)
            text = Encoding.UTF8.GetString(output.ToArray());
        session.Dispose();
        Assert.True(got, text);
        Assert.True(exitEvent.Wait(TimeSpan.FromSeconds(10)), "停止会话后进程未退出");
    }

    [Fact]
    public void ConPty_ReportsNonZeroExitCode()
    {
        string comspec = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
        using var exitEvent = new ManualResetEventSlim(false);
        int exitCode = 0;

        using ConPtySession session = ConPtySession.Start(
            comspec,
            $"\"{comspec}\" /d /c \"exit /b 7\"",
            Path.GetTempPath(),
            80,
            24,
            _ => { },
            code =>
            {
                exitCode = code;
                exitEvent.Set();
            });

        Assert.True(exitEvent.Wait(TimeSpan.FromSeconds(10)), "终端进程未在预期时间内退出");
        Assert.Equal(7, exitCode);
        Assert.True(session.HasExited);
    }

    [Fact]
    public void ClaudeTerminalService_StartsWithOverrideCommand()
    {
        string? previous = Environment.GetEnvironmentVariable("SIGNOTE_CLAUDE_COMMAND");
        Environment.SetEnvironmentVariable("SIGNOTE_CLAUDE_COMMAND", "echo sig-note-service-ok");
        try
        {
            using var service = new ClaudeTerminalService();
            using var seen = new ManualResetEventSlim(false);
            using var exitEvent = new ManualResetEventSlim(false);
            using var output = new MemoryStream();

            service.DataReceived += payload =>
            {
                byte[] bytes = Convert.FromBase64String(payload.Data);
                lock (output)
                {
                    output.Write(bytes);
                    if (Encoding.UTF8.GetString(output.ToArray()).Contains("sig-note-service-ok"))
                        seen.Set();
                }
            };
            service.Exited += _ => exitEvent.Set();

            TerminalStartResult result = service.Start(Path.GetTempPath(), 80, 24);
            Assert.True(Directory.Exists(result.Cwd));
            Assert.False(string.IsNullOrWhiteSpace(result.Command));
            Assert.True(service.IsRunning);

            Assert.True(seen.Wait(TimeSpan.FromSeconds(10)), "服务未转发终端输出");
            Assert.True(exitEvent.Wait(TimeSpan.FromSeconds(10)), "服务未收到退出事件");
            Assert.False(service.IsRunning);
        }
        finally
        {
            Environment.SetEnvironmentVariable("SIGNOTE_CLAUDE_COMMAND", previous);
        }
    }
}
