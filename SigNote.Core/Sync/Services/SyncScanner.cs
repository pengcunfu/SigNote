using System.Security.Cryptography;
using SigNote.Core.Files.Services;

namespace SigNote.Core.Sync.Services;

public sealed class LocalSyncFile
{
    public string Path { get; init; } = "";
    public string FullPath { get; init; } = "";
    public string Hash { get; init; } = "";
    public long Size { get; init; }
    public long MtimeMs { get; init; }
}

/// <summary>一次扫描的结果：参与同步的文件，以及存在但本次无法扫描的路径 / 目录。</summary>
internal sealed class SyncScanResult
{
    public List<LocalSyncFile> Files { get; } = [];
    /// <summary>磁盘上存在、但本次未纳入同步的相对路径（过大、暂时无法读取、路径不符合服务端规则等）。</summary>
    public HashSet<string> Skipped { get; } = new(StringComparer.Ordinal);
    /// <summary>枚举失败的目录（相对路径，根目录为空串）。</summary>
    public List<string> FailedDirs { get; } = [];

    /// <summary>该路径是否因为扫描失败 / 跳过而无法判断是否存在，不能当作已删除。</summary>
    public bool IsUnavailable(string relativePath)
    {
        if (Skipped.Contains(relativePath))
            return true;
        foreach (string dir in FailedDirs)
        {
            if (dir.Length == 0
                || relativePath == dir
                || relativePath.StartsWith(dir + "/", StringComparison.Ordinal))
                return true;
        }
        return false;
    }
}

/// <summary>扫描工作区里参与同步的文件：跳过隐藏 / 忽略目录、符号链接、临时文件与超过 8 MB 的大文件。</summary>
internal static class SyncScanner
{
    public const long MaxFileSize = 8 * 1024 * 1024;

    private static readonly char[] InvalidPathChars = ['<', '>', ':', '"', '|', '?', '*'];

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static SyncScanResult Scan(string root)
    {
        var result = new SyncScanResult();
        if (!Directory.Exists(root))
            return result;

        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            string dir = pending.Pop();
            string[] subDirs;
            string[] entries;
            try
            {
                subDirs = Directory.GetDirectories(dir);
                entries = Directory.GetFiles(dir);
            }
            catch
            {
                result.FailedDirs.Add(SafeRelative(root, dir));
                continue;
            }

            foreach (string sub in subDirs)
            {
                string name = System.IO.Path.GetFileName(sub);
                if (WorkspaceFileService.IsHiddenName(name))
                    continue;
                try
                {
                    if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0)
                        continue;
                }
                catch
                {
                    // 无法判断是否符号链接时跳过整个目录，但记下来，避免把里面的文件误判为删除
                    result.FailedDirs.Add(SafeRelative(root, sub));
                    continue;
                }
                pending.Push(sub);
            }

            foreach (string file in entries)
            {
                string name = System.IO.Path.GetFileName(file);
                if (WorkspaceFileService.IsHiddenName(name))
                    continue;
                if (name.Contains(".tmp-", StringComparison.Ordinal))
                    continue;
                string rel;
                try
                {
                    rel = WorkspaceFileService.ToRelative(root, file);
                }
                catch
                {
                    continue;
                }
                // 与服务端 SyncPath.Validate 规则一致：不合法路径不参与同步，避免整批上传被拒导致同步卡死
                if (!IsValidSyncPath(rel))
                {
                    result.Skipped.Add(rel);
                    continue;
                }
                FileInfo info;
                try
                {
                    info = new FileInfo(file);
                    if (!info.Exists)
                        continue;
                    if (info.Length > MaxFileSize)
                    {
                        result.Skipped.Add(rel);
                        continue;
                    }
                }
                catch
                {
                    result.Skipped.Add(rel);
                    continue;
                }
                byte[] bytes;
                try
                {
                    bytes = File.ReadAllBytes(file);
                }
                catch
                {
                    // 暂时被占用 / 无法读取：记入跳过，不能当成文件已删除
                    result.Skipped.Add(rel);
                    continue;
                }
                result.Files.Add(new LocalSyncFile
                {
                    Path = rel,
                    FullPath = file,
                    Hash = Sha256Hex(bytes),
                    Size = bytes.Length,
                    MtimeMs = WorkspaceFileService.ToMs(info.LastWriteTimeUtc),
                });
            }
        }

        result.Files.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        return result;
    }

    public static bool IsValidSyncPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        if (path.Length > 400)
            return false;
        if (path.StartsWith('/') || path.EndsWith('/'))
            return false;
        if (path.Contains('\\'))
            return false;
        foreach (char c in path)
        {
            if (c < 0x20)
                return false;
        }
        foreach (string segment in path.Split('/'))
        {
            if (segment.Length == 0 || segment == "." || segment == "..")
                return false;
            if (segment != segment.Trim() || segment.StartsWith('.') || segment.EndsWith('.'))
                return false;
            if (segment.Length > 120)
                return false;
            if (segment.IndexOfAny(InvalidPathChars) >= 0)
                return false;
            string stem = System.IO.Path.GetFileNameWithoutExtension(segment);
            if (ReservedNames.Contains(stem))
                return false;
        }
        return true;
    }

    private static string SafeRelative(string root, string fullPath)
    {
        try
        {
            return WorkspaceFileService.ToRelative(root, fullPath);
        }
        catch
        {
            return "";
        }
    }

    public static string Sha256Hex(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
