using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using SigNote.Core.Files.Models;

namespace SigNote.Core.Files.Services;

/// <summary>
/// 工作区内置回收站：删除的笔记 / 文件夹移动到工作区根目录的 .trash 文件夹，
/// 元数据保存在 .trash/index.json。.trash 属于隐藏目录，不参与文件树、搜索、同步与 AI 工具。
/// </summary>
public static class TrashService
{
    public const string TrashDirectoryName = ".trash";
    private const string ItemsDirectoryName = "items";
    private const string IndexFileName = "index.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly object Gate = new();

    /// <summary>工作区回收站根目录。</summary>
    public static string TrashRoot(string root)
    {
        string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return Path.Combine(rootFull, TrashDirectoryName);
    }

    /// <summary>把工作区内的文件或文件夹移入回收站。</summary>
    public static TrashEntry MoveToTrash(string root, string relPath)
    {
        if (string.IsNullOrWhiteSpace(relPath))
            throw new ArgumentException("不能删除工作区根目录");
        string full = WorkspaceFileService.ResolvePath(root, relPath);
        string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (string.Equals(full, rootFull, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("不能删除工作区根目录");
        if (IsInsideTrash(root, full))
            throw new InvalidOperationException("不能删除回收站中的内容");
        bool isDir = Directory.Exists(full);
        if (!isDir && !File.Exists(full))
            throw new FileNotFoundException("要删除的文件不存在", relPath);

        string name = Path.GetFileName(full);
        string originalPath = WorkspaceFileService.ToRelative(root, full);
        long size = isDir ? DirectorySize(full) : new FileInfo(full).Length;

        lock (Gate)
        {
            string trashRoot = TrashRoot(root);
            string itemsRoot = Path.Combine(trashRoot, ItemsDirectoryName);
            Directory.CreateDirectory(itemsRoot);

            string id = NewId();
            string itemDir = Path.Combine(itemsRoot, id);
            Directory.CreateDirectory(itemDir);
            string target = Path.Combine(itemDir, name);
            try
            {
                if (isDir)
                    Directory.Move(full, target);
                else
                    File.Move(full, target);
            }
            catch
            {
                TryDeleteDirectory(itemDir);
                throw;
            }

            var entry = new TrashEntry
            {
                Id = id,
                Name = name,
                OriginalPath = originalPath,
                IsDir = isDir,
                DeletedAt = DateTimeOffset.UtcNow.ToString("O"),
                Size = size,
            };
            List<TrashEntry> index = LoadIndex(root);
            index.Add(entry);
            try
            {
                SaveIndex(root, index);
            }
            catch
            {
                try
                {
                    if (isDir)
                        Directory.Move(target, full);
                    else
                        File.Move(target, full);
                }
                catch
                {
                    // 回滚失败时保留回收站副本
                }
                TryDeleteDirectory(itemDir);
                throw;
            }
            return entry;
        }
    }

    /// <summary>列出回收站中仍然存在的项目（按删除时间倒序）。</summary>
    public static List<TrashEntry> List(string root)
    {
        lock (Gate)
        {
            string trashRoot = TrashRoot(root);
            if (!Directory.Exists(trashRoot))
                return [];
            List<TrashEntry> index = LoadIndex(root);
            var valid = new List<TrashEntry>(index.Count);
            bool changed = false;
            foreach (TrashEntry entry in index)
            {
                if (!IsValidEntry(entry) || !ItemExists(root, entry))
                {
                    changed = true;
                    continue;
                }
                valid.Add(entry);
            }
            if (changed)
            {
                try { SaveIndex(root, valid); } catch { }
            }
            return valid
                .OrderByDescending(e => e.DeletedAt, StringComparer.Ordinal)
                .ToList();
        }
    }

    /// <summary>把回收站中的项目恢复到原位置；原位置已被占用时自动改用「名称 (已恢复)」。</summary>
    public static string Restore(string root, string trashId)
    {
        if (string.IsNullOrWhiteSpace(trashId))
            throw new InvalidOperationException("回收站项目 Id 不能为空");
        lock (Gate)
        {
            List<TrashEntry> index = LoadIndex(root);
            TrashEntry entry = index.FirstOrDefault(e => string.Equals(e.Id, trashId, StringComparison.Ordinal))
                ?? throw new InvalidOperationException("回收站中不存在该项目");
            if (!IsValidEntry(entry))
                throw new InvalidOperationException("回收站记录无效");
            string item = ItemPath(root, entry);
            bool isDir = Directory.Exists(item);
            if (!isDir && !File.Exists(item))
                throw new InvalidOperationException("回收站中的文件已丢失");

            string target = WorkspaceFileService.ResolvePath(root, entry.OriginalPath);
            if (IsInsideTrash(root, target) || string.Equals(target, Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("无法恢复到原位置");
            string? parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);
            target = UniqueRestorePath(target, isDir || entry.IsDir);

            try
            {
                if (isDir)
                    Directory.Move(item, target);
                else
                    File.Move(item, target);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"恢复失败：{ex.Message}", ex);
            }

            index.Remove(entry);
            SaveIndex(root, index);
            TryDeleteDirectory(Path.Combine(TrashRoot(root), ItemsDirectoryName, entry.Id));
            return WorkspaceFileService.ToRelative(root, target);
        }
    }

    /// <summary>永久删除回收站中的某一项。</summary>
    public static void DeletePermanently(string root, string trashId)
    {
        if (string.IsNullOrWhiteSpace(trashId))
            throw new InvalidOperationException("回收站项目 Id 不能为空");
        lock (Gate)
        {
            List<TrashEntry> index = LoadIndex(root);
            TrashEntry entry = index.FirstOrDefault(e => string.Equals(e.Id, trashId, StringComparison.Ordinal))
                ?? throw new InvalidOperationException("回收站中不存在该项目");
            if (IsValidEntry(entry))
            {
                string item = ItemPath(root, entry);
                try
                {
                    if (Directory.Exists(item))
                        Directory.Delete(item, recursive: true);
                    else if (File.Exists(item))
                        File.Delete(item);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"永久删除失败：{ex.Message}", ex);
                }
            }
            index.Remove(entry);
            SaveIndex(root, index);
            TryDeleteDirectory(Path.Combine(TrashRoot(root), ItemsDirectoryName, entry.Id));
        }
    }

    /// <summary>清空回收站中的全部项目。</summary>
    public static void Empty(string root)
    {
        lock (Gate)
        {
            string trashRoot = TrashRoot(root);
            if (!Directory.Exists(trashRoot))
                return;
            try
            {
                Directory.Delete(trashRoot, recursive: true);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"清空回收站失败：{ex.Message}", ex);
            }
        }
    }

    private static string ItemPath(string root, TrashEntry entry) =>
        Path.Combine(TrashRoot(root), ItemsDirectoryName, entry.Id, entry.Name);

    private static bool ItemExists(string root, TrashEntry entry)
    {
        string item = ItemPath(root, entry);
        return File.Exists(item) || Directory.Exists(item);
    }

    private static bool IsValidEntry(TrashEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Id) || !IsSafeSegment(entry.Id))
            return false;
        if (string.IsNullOrWhiteSpace(entry.Name) || !IsSafeSegment(entry.Name))
            return false;
        return true;
    }

    private static bool IsSafeSegment(string value)
    {
        if (value is "." or "..")
            return false;
        if (value.IndexOfAny(['/', '\\', ':']) >= 0)
            return false;
        if (value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return false;
        return string.Equals(Path.GetFileName(value), value, StringComparison.Ordinal);
    }

    private static bool IsInsideTrash(string root, string full)
    {
        string trashRoot = TrashRoot(root);
        string candidate = Path.GetFullPath(full);
        return string.Equals(candidate, trashRoot, StringComparison.OrdinalIgnoreCase)
            || candidate.StartsWith(trashRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string UniqueRestorePath(string targetFull, bool isDir)
    {
        if (!File.Exists(targetFull) && !Directory.Exists(targetFull))
            return targetFull;
        string dir = Path.GetDirectoryName(targetFull)!;
        string name = Path.GetFileName(targetFull);
        string stem = isDir ? name : Path.GetFileNameWithoutExtension(name);
        string ext = isDir ? "" : Path.GetExtension(name);
        for (int i = 1; i < 10000; i++)
        {
            string suffix = i == 1 ? " (已恢复)" : $" (已恢复 {i})";
            string candidate = Path.Combine(dir, stem + suffix + ext);
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
                return candidate;
        }
        return Path.Combine(dir, $"{stem} (已恢复 {Guid.NewGuid():N}){ext}");
    }

    private static long DirectorySize(string dir)
    {
        long total = 0;
        try
        {
            var pending = new Stack<string>();
            pending.Push(dir);
            while (pending.Count > 0)
            {
                string current = pending.Pop();
                foreach (string file in Directory.EnumerateFiles(current))
                {
                    try { total += new FileInfo(file).Length; } catch { }
                }
                foreach (string sub in Directory.EnumerateDirectories(current))
                {
                    try
                    {
                        if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) == 0)
                            pending.Push(sub);
                    }
                    catch { }
                }
            }
        }
        catch
        {
            // 统计失败时使用已累计的大小
        }
        return total;
    }

    private static List<TrashEntry> LoadIndex(string root)
    {
        string file = Path.Combine(TrashRoot(root), IndexFileName);
        try
        {
            if (!File.Exists(file))
                return [];
            List<TrashEntry>? list = JsonSerializer.Deserialize<List<TrashEntry>>(File.ReadAllText(file), JsonOptions);
            return list ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static void SaveIndex(string root, List<TrashEntry> entries)
    {
        string file = Path.Combine(TrashRoot(root), IndexFileName);
        AtomicFile.WriteAllText(file, JsonSerializer.Serialize(entries, JsonOptions));
    }

    private static string NewId() =>
        $"{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds():x}-{Guid.NewGuid().ToString("N")[..8]}";

    private static void TryDeleteDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // 清理空目录失败忽略
        }
    }
}
