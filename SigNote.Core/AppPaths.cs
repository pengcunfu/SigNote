namespace SigNote.Core;

/// <summary>
/// 数据目录约定：用户数据在 文档\FNSoftware\SigNote，缓存/日志在 AppData 子目录。
/// 测试或便携场景可用环境变量 SIGNOTE_DATA_DIR 覆盖。
/// </summary>
public static class AppPaths
{
    public static string UserDataDirectory
    {
        get
        {
            string? custom = Environment.GetEnvironmentVariable("SIGNOTE_DATA_DIR");
            if (!string.IsNullOrWhiteSpace(custom))
                return Path.GetFullPath(custom.Trim());
            string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string current = Path.Combine(documents, "FNSoftware", "SigNote");
            MigrateLegacyDirectory(documents, current);
            return current;
        }
    }

    /// <summary>从旧名 SuiLanNote 升级时，新目录尚不存在则把旧数据目录整体迁移过来。</summary>
    private static void MigrateLegacyDirectory(string documents, string current)
    {
        if (Directory.Exists(current))
            return;
        string legacy = Path.Combine(documents, "FNSoftware", "SuiLanNote");
        if (!Directory.Exists(legacy))
            return;
        try
        {
            Directory.Move(legacy, current);
        }
        catch
        {
            // 旧目录被占用等情况不阻塞启动，下次再试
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
