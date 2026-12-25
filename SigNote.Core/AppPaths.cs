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

    /// <summary>工作区根目录：所有笔记工作区都创建在这里，避免用户误删或移动本地文件夹。</summary>
    public static string WorkspacesDirectory => Path.Combine(UserDataDirectory, "Workspaces");

    public static string WorkspacesFile => Path.Combine(UserDataDirectory, "workspaces.json");

    /// <summary>工作区自定义封面图片目录。</summary>
    public static string WorkspaceCoversDirectory => Path.Combine(UserDataDirectory, "workspace-covers");

    public static string SettingsFile => Path.Combine(UserDataDirectory, "settings.json");

    public static string SessionFile => Path.Combine(UserDataDirectory, "session.json");

    public static string WindowStateFile => Path.Combine(UserDataDirectory, "window.json");

    public static string SyncFile => Path.Combine(UserDataDirectory, "sync.json");

    /// <summary>AI 助手配置（服务商、接口地址、API Key、模型），仅保存在本地。</summary>
    public static string AiConfigFile => Path.Combine(UserDataDirectory, "ai.json");

    /// <summary>AI 助手按工作区保存的对话历史。</summary>
    public static string AiChatsDirectory => Path.Combine(LocalDataDirectory, "ai-chats");

    public static string LogDirectory => Path.Combine(LocalDataDirectory, "logs");

    public static void EnsureDirectories()
    {
        Directory.CreateDirectory(UserDataDirectory);
        Directory.CreateDirectory(LocalDataDirectory);
        Directory.CreateDirectory(WorkspacesDirectory);
        Directory.CreateDirectory(WorkspaceCoversDirectory);
        Directory.CreateDirectory(AiChatsDirectory);
        Directory.CreateDirectory(LogDirectory);
    }
}
