namespace SuiLanNote.Core;

/// <summary>
/// 数据目录约定：用户数据在 文档\FNSoftware\SuiLanNote，缓存/日志在 AppData 子目录。
/// 测试或便携场景可用环境变量 SUILANNOTE_DATA_DIR 覆盖。
/// </summary>
public static class AppPaths
{
    public static string UserDataDirectory
    {
        get
        {
            string? custom = Environment.GetEnvironmentVariable("SUILANNOTE_DATA_DIR");
            if (!string.IsNullOrWhiteSpace(custom))
                return Path.GetFullPath(custom.Trim());
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "FNSoftware",
                "SuiLanNote");
        }
    }

    public static string LocalDataDirectory => Path.Combine(UserDataDirectory, "AppData");

    public static string WorkspacesFile => Path.Combine(UserDataDirectory, "workspaces.json");

    public static string SettingsFile => Path.Combine(UserDataDirectory, "settings.json");

    public static string SessionFile => Path.Combine(UserDataDirectory, "session.json");

    public static string WindowStateFile => Path.Combine(UserDataDirectory, "window.json");

    public static string SyncFile => Path.Combine(UserDataDirectory, "sync.json");

    public static string LogDirectory => Path.Combine(LocalDataDirectory, "logs");

    public static void EnsureDirectories()
    {
        Directory.CreateDirectory(UserDataDirectory);
        Directory.CreateDirectory(LocalDataDirectory);
        Directory.CreateDirectory(LogDirectory);
    }
}
