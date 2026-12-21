using System.Security.Cryptography;
using SuiLanNote.Core.Files.Services;

namespace SuiLanNote.Core.Sync.Services;

public sealed class LocalSyncFile
{
    public string Path { get; init; } = "";
    public string FullPath { get; init; } = "";
    public string Hash { get; init; } = "";
    public long Size { get; init; }
    public long MtimeMs { get; init; }
}

/// <summary>扫描工作区里参与同步的文件：跳过隐藏 / 忽略目录、符号链接、临时文件与超过 8 MB 的大文件。</summary>
internal static class SyncScanner
{
    public const long MaxFileSize = 8 * 1024 * 1024;

    public static List<LocalSyncFile> Scan(string root)
    {
        var files = new List<LocalSyncFile>();
        if (!Directory.Exists(root))
            return files;

        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            string dir = pending.Pop();
            IEnumerable<string> subDirs;
            IEnumerable<string> entries;
            try
            {
                subDirs = Directory.EnumerateDirectories(dir);
                entries = Directory.EnumerateFiles(dir);
            }
            catch
            {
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
                FileInfo info;
                try
                {
                    info = new FileInfo(file);
                    if (!info.Exists || info.Length > MaxFileSize)
                        continue;
                }
                catch
                {
                    continue;
                }
                byte[] bytes;
                try
                {
                    bytes = File.ReadAllBytes(file);
                }
                catch
                {
                    continue;
                }
                files.Add(new LocalSyncFile
                {
                    Path = WorkspaceFileService.ToRelative(root, file),
                    FullPath = file,
                    Hash = Sha256Hex(bytes),
                    Size = bytes.Length,
                    MtimeMs = WorkspaceFileService.ToMs(info.LastWriteTimeUtc),
                });
            }
        }

        files.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        return files;
    }

    public static string Sha256Hex(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
