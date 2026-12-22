namespace SigNote.Server;

/// <summary>
/// 读取 .env 配置文件并写入进程环境变量。已存在的环境变量优先级更高，不会被覆盖。
/// 查找顺序：SIGNOTE_SERVER_ENV_FILE 指定的路径 → 当前目录及向上若干级目录的 .env → 程序目录的 .env。
/// </summary>
public static class DotEnv
{
    public const string EnvFileVariable = "SIGNOTE_SERVER_ENV_FILE";
    private const int MaxParentLevels = 4;

    public static string? ResolvePath()
    {
        string? explicitPath = Environment.GetEnvironmentVariable(EnvFileVariable);
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return Path.GetFullPath(explicitPath.Trim());

        string? dir = Directory.GetCurrentDirectory();
        for (int level = 0; level <= MaxParentLevels && !string.IsNullOrEmpty(dir); level++)
        {
            string candidate = Path.Combine(dir, ".env");
            if (File.Exists(candidate))
                return candidate;
            dir = Directory.GetParent(dir)?.FullName;
        }

        string baseCandidate = Path.Combine(AppContext.BaseDirectory, ".env");
        return File.Exists(baseCandidate) ? baseCandidate : null;
    }

    /// <summary>加载自动解析到的 .env 文件，返回实际加载的路径（未找到时返回 null）。</summary>
    public static string? Load() => Load(ResolvePath());

    /// <summary>加载指定 .env 文件，返回完整路径（文件不存在时返回 null）。</summary>
    public static string? Load(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;

        string fullPath = Path.GetFullPath(path);
        foreach (string raw in File.ReadAllLines(fullPath))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            if (line.StartsWith("export ", StringComparison.Ordinal))
                line = line["export ".Length..].TrimStart();

            int eq = line.IndexOf('=');
            if (eq <= 0)
                continue;

            string key = line[..eq].Trim();
            if (key.Length == 0)
                continue;

            string value = line[(eq + 1)..].Trim();
            if (value.Length >= 2 &&
                ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
            {
                value = value[1..^1];
            }

            // 真实环境变量优先于 .env
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)))
                Environment.SetEnvironmentVariable(key, value);
        }
        return fullPath;
    }
}
