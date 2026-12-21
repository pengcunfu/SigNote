using System.IO;
using SigNote.Host.Infrastructure;

namespace SigNote.Host;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // 更新 / 回滚助手模式：作为独立进程运行（旧 exe 的第二个实例），
        // 不创建窗口、不加载界面，避免与正在运行的主进程冲突。
        if (args.Length > 0 && string.Equals(args[0], "--updater", StringComparison.OrdinalIgnoreCase))
        {
            Environment.ExitCode = Updater.Run(args.Skip(1).ToArray());
            return;
        }

        StartupHooks.ParseArgs(args);
        LaunchArgs.FilePath = FindLaunchFile(args);

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }

    private static string? FindLaunchFile(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg.StartsWith('-'))
            {
                // 带值的启动参数（--updated-to 等）跳过其值
                if (arg is "--updated-to" or "--rollback-from" or "--rollback-to")
                    i++;
                continue;
            }
            if (File.Exists(arg))
                return arg;
        }
        return null;
    }
}

/// <summary>命令行启动参数：双击关联的 .md 文件时记录要打开的文件路径。</summary>
public static class LaunchArgs
{
    public static string? FilePath { get; set; }
}

/// <summary>解析更新器重启携带的命令行参数，供界面提示「已更新 / 已回滚」。</summary>
public static class StartupHooks
{
    /// <summary>更新成功重启后携带的目标版本（--updated-to）。</summary>
    public static string? UpdatedTo { get; private set; }

    /// <summary>回滚后携带：回滚自哪个失败版本（--rollback-from）。</summary>
    public static string? RolledBackFrom { get; private set; }

    /// <summary>回滚后携带：回滚到了哪个版本（--rollback-to）。</summary>
    public static string? RolledBackTo { get; private set; }

    /// <summary>手动回滚重启后为 true（--manual-rollback）。</summary>
    public static bool ManualRollback { get; private set; }

    public static void ParseArgs(string[] args)
    {
        UpdatedTo = GetArg(args, "--updated-to");
        RolledBackFrom = GetArg(args, "--rollback-from");
        RolledBackTo = GetArg(args, "--rollback-to");
        ManualRollback = args.Contains("--manual-rollback", StringComparer.OrdinalIgnoreCase);
    }

    private static string? GetArg(string[] args, string key)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }
}
