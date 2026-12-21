namespace SuiLanNote.Server.Sync;

/// <summary>同步路径校验：只接受工作区内的相对正斜杠路径，拒绝越界、隐藏名与 Windows 非法名称。</summary>
public static class SyncPath
{
    private static readonly char[] InvalidChars = ['<', '>', ':', '"', '|', '?', '*'];

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>返回 null 表示合法，否则返回错误描述。</summary>
    public static string? Validate(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "路径不能为空";
        if (path.Length > 400)
            return "路径过长";
        if (path.StartsWith('/') || path.EndsWith('/'))
            return "路径格式无效";
        if (path.Contains('\\'))
            return "路径必须使用正斜杠";
        foreach (char c in path)
        {
            if (c < 0x20)
                return "路径包含控制字符";
        }
        foreach (string segment in path.Split('/'))
        {
            if (segment.Length == 0 || segment == "." || segment == "..")
                return "路径包含非法片段";
            if (segment != segment.Trim() || segment.StartsWith('.') || segment.EndsWith('.'))
                return "路径包含隐藏或非法名称";
            if (segment.Length > 120)
                return "路径片段过长";
            if (segment.IndexOfAny(InvalidChars) >= 0)
                return "路径包含非法字符";
            string stem = Path.GetFileNameWithoutExtension(segment);
            if (ReservedNames.Contains(stem))
                return "路径包含系统保留名称";
        }
        return null;
    }
}
