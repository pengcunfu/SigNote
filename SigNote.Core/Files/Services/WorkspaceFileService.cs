using SigNote.Core.Files.Models;
using Microsoft.VisualBasic.FileIO;

namespace SigNote.Core.Files.Services;

/// <summary>
/// 工作区文件操作：路径越界校验、目录列举、新建 / 重命名 / 删除（进系统回收站）。
/// 所有对外路径都是相对工作区根目录的正斜杠路径。
/// </summary>
public static class WorkspaceFileService
{
    /// <summary>文件树与搜索跳过的目录名（隐藏噪音目录）。</summary>
    public static readonly HashSet<string> IgnoredNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".git", ".svn", ".hg", ".obsidian", ".idea", ".vs", ".vscode",
        ".trash", "$RECYCLE.BIN", "System Volume Information", "__pycache__", ".DS_Store",
    };

    private static readonly char[] InvalidNameChars = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>把相对路径解析成工作区内的绝对路径；越界或非法时抛 ArgumentException。</summary>
    public static string ResolvePath(string root, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(root))
            throw new ArgumentException("工作区根目录为空");
        string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string rel = (relativePath ?? "").Replace('/', Path.DirectorySeparatorChar).Trim();
        if (rel.Length == 0)
            return rootFull;
        if (Path.IsPathRooted(rel))
            throw new ArgumentException("不允许绝对路径");
        string combined = Path.GetFullPath(Path.Combine(rootFull, rel));
        string prefix = rootFull + Path.DirectorySeparatorChar;
        if (!combined.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(combined, rootFull, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("路径超出工作区范围");
        return combined;
    }

    /// <summary>绝对路径 → 相对工作区根目录的正斜杠路径；不在工作区内时抛异常。</summary>
    public static string ToRelative(string root, string fullPath)
    {
        string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string full = Path.GetFullPath(fullPath);
        if (string.Equals(full, rootFull, StringComparison.OrdinalIgnoreCase))
            return "";
        string prefix = rootFull + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("路径超出工作区范围");
        return full[prefix.Length..].Replace('\\', '/');
    }

    /// <summary>列出目录下的子文件夹与笔记文件（文件夹在前，按名称排序）。</summary>
    public static List<FileEntry> ListDirectory(string root, string relativeDir = "")
    {
        string dir = ResolvePath(root, relativeDir);
        if (!Directory.Exists(dir))
            throw new DirectoryNotFoundException($"文件夹不存在：{relativeDir}");

        var result = new List<FileEntry>();
        foreach (string sub in Directory.EnumerateDirectories(dir))
        {
            string name = Path.GetFileName(sub);
            if (IsHiddenName(name))
                continue;
            var info = new DirectoryInfo(sub);
            result.Add(new FileEntry
            {
                Name = name,
                Path = Combine(relativeDir, name),
                IsDir = true,
                MtimeMs = ToMs(info.LastWriteTimeUtc),
            });
        }
        foreach (string file in Directory.EnumerateFiles(dir))
        {
            string name = Path.GetFileName(file);
            if (IsHiddenName(name) || !FileKinds.IsNoteFile(name))
                continue;
            var info = new FileInfo(file);
            result.Add(new FileEntry
            {
                Name = name,
                Path = Combine(relativeDir, name),
                IsDir = false,
                Size = info.Length,
                MtimeMs = ToMs(info.LastWriteTimeUtc),
            });
        }

        return result
            .OrderByDescending(e => e.IsDir)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>递归列出工作区内所有笔记文件（跳过忽略目录与符号链接环）。</summary>
    public static List<string> ListAllNotes(string root, int max = 5000)
    {
        var files = new List<string>();
        if (!Directory.Exists(root))
            return files;
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0 && files.Count < max)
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
                string name = Path.GetFileName(sub);
                if (IsHiddenName(name))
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
                string name = Path.GetFileName(file);
                if (IsHiddenName(name) || !FileKinds.IsNoteFile(name))
                    continue;
                files.Add(ToRelative(root, file));
                if (files.Count >= max)
                    break;
            }
        }
        files.Sort(StringComparer.OrdinalIgnoreCase);
        return files;
    }

    /// <summary>新建笔记文件或文件夹，返回相对路径。笔记名缺省扩展名时自动补 .md。</summary>
    public static string Create(string root, string parentRel, string name, bool isDir)
    {
        ValidateName(name);
        string parentFull = ResolvePath(root, parentRel);
        if (!Directory.Exists(parentFull))
            throw new DirectoryNotFoundException("目标文件夹不存在");
        string finalName = isDir || Path.HasExtension(name) ? name : name + ".md";
        string full = Path.Combine(parentFull, finalName);
        EnsureInside(root, full);
        if (File.Exists(full) || Directory.Exists(full))
            throw new IOException($"已存在同名文件或文件夹：{finalName}");
        if (isDir)
            Directory.CreateDirectory(full);
        else
            File.WriteAllText(full, "");
        return ToRelative(root, full);
    }

    /// <summary>
    /// 把外部文件导入（复制）到工作区指定目录，返回导入后的相对路径。
    /// 同名文件自动加序号；来源已经在当前工作区内时直接返回原相对路径，不重复复制。
    /// </summary>
    public static List<string> ImportFiles(string root, string parentRel, IEnumerable<string> sourcePaths)
    {
        string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string parentFull = ResolvePath(root, parentRel);
        if (!Directory.Exists(parentFull))
            throw new DirectoryNotFoundException("目标文件夹不存在");

        var imported = new List<string>();
        foreach (string raw in sourcePaths ?? [])
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            string source = Path.GetFullPath(raw.Trim());
            if (!File.Exists(source))
                throw new FileNotFoundException($"要导入的文件不存在：{raw}", raw);

            if (source.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                imported.Add(ToRelative(root, source));
                continue;
            }

            string name = Path.GetFileName(source);
            ValidateName(name);
            string target = Path.Combine(parentFull, name);
            if (File.Exists(target) || Directory.Exists(target))
                target = UniqueImportPath(parentFull, name);
            EnsureInside(root, target);
            File.Copy(source, target, overwrite: false);
            imported.Add(ToRelative(root, target));
        }
        return imported;
    }

    private static string UniqueImportPath(string dir, string name)
    {
        string stem = Path.GetFileNameWithoutExtension(name);
        string ext = Path.GetExtension(name);
        for (int i = 2; i < 10000; i++)
        {
            string candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
                return candidate;
        }
        return Path.Combine(dir, $"{stem} ({DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}){ext}");
    }

    /// <summary>重命名文件或文件夹；文件新名称缺省扩展名时保留原扩展名。</summary>
    public static string Rename(string root, string relPath, string newName)
    {
        if (string.IsNullOrWhiteSpace(relPath))
            throw new ArgumentException("不能重命名工作区根目录");
        ValidateName(newName);
        string full = ResolvePath(root, relPath);
        if (!File.Exists(full) && !Directory.Exists(full))
            throw new FileNotFoundException("要重命名的文件不存在", relPath);

        bool isDir = Directory.Exists(full);
        string finalName = isDir || Path.HasExtension(newName) ? newName : newName + Path.GetExtension(full);
        string parent = Path.GetDirectoryName(full)!;
        string target = Path.Combine(parent, finalName);
        EnsureInside(root, target);
        if (string.Equals(full, target, StringComparison.Ordinal))
            return ToRelative(root, full);
        if (File.Exists(target) || Directory.Exists(target))
            throw new IOException($"已存在同名文件或文件夹：{finalName}");
        if (isDir)
            Directory.Move(full, target);
        else
            File.Move(full, target);
        return ToRelative(root, target);
    }

    /// <summary>删除文件或文件夹；recycle=true 时进系统回收站。</summary>
    public static void Delete(string root, string relPath, bool recycle = true)
    {
        if (string.IsNullOrWhiteSpace(relPath))
            throw new ArgumentException("不能删除工作区根目录");
        string full = ResolvePath(root, relPath);
        bool isDir = Directory.Exists(full);
        if (!isDir && !File.Exists(full))
            throw new FileNotFoundException("要删除的文件不存在", relPath);
        if (recycle)
        {
            if (isDir)
                FileSystem.DeleteDirectory(full, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            else
                FileSystem.DeleteFile(full, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        }
        else if (isDir)
        {
            Directory.Delete(full, recursive: true);
        }
        else
        {
            File.Delete(full);
        }
    }

    /// <summary>文件名合法性校验：非法字符、首尾空白 / 点号、Windows 保留设备名。</summary>
    public static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("名称不能为空");
        if (name != name.Trim())
            throw new ArgumentException("名称首尾不能有空格");
        if (name.Length > 120)
            throw new ArgumentException("名称过长");
        if (name.IndexOfAny(InvalidNameChars) >= 0)
            throw new ArgumentException("名称不能包含 \\ / : * ? \" < > | 等字符");
        if (name.Any(char.IsControl))
            throw new ArgumentException("名称不能包含控制字符");
        if (name.EndsWith('.') || name.EndsWith(' '))
            throw new ArgumentException("名称不能以点号或空格结尾");
        if (name.StartsWith('.'))
            throw new ArgumentException("名称不能以点号开头");
        string stem = Path.GetFileNameWithoutExtension(name);
        if (ReservedNames.Contains(stem))
            throw new ArgumentException($"「{name}」是系统保留名称");
    }

    /// <summary>文件名是否应被文件树隐藏（忽略目录、点号开头、Office 临时文件）。</summary>
    public static bool IsHiddenName(string name)
    {
        if (string.IsNullOrEmpty(name))
            return true;
        if (name.StartsWith('.'))
            return true;
        if (name.StartsWith("~$", StringComparison.Ordinal))
            return true;
        return IgnoredNames.Contains(name);
    }

    public static string Combine(string parentRel, string name) =>
        string.IsNullOrEmpty(parentRel) ? name : parentRel.TrimEnd('/') + "/" + name;

    public static long ToMs(DateTime utc) =>
        new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();

    private static void EnsureInside(string root, string full)
    {
        string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string candidate = Path.GetFullPath(full);
        string prefix = rootFull + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("路径超出工作区范围");
    }
}
