using System.IO;

namespace SuiLanNote.Host;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        LaunchArgs.FilePath = args.FirstOrDefault(a => !a.StartsWith('-') && File.Exists(a));
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}

/// <summary>命令行启动参数：双击关联的 .md 文件时记录要打开的文件路径。</summary>
public static class LaunchArgs
{
    public static string? FilePath { get; set; }
}
