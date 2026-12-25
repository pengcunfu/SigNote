using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using SigNote.Core.Files.Services;
using SigNote.Core.Workspaces.Models;

namespace SigNote.Core.Workspaces.Services;

/// <summary>
/// 工作区登记表：所有工作区都创建在应用数据目录下的 Workspaces 文件夹中，
/// 避免用户误删或移动笔记文件夹；支持新建工作区、导入外部文件夹为工作区。
/// 持久化到 workspaces.json，同一路径始终复用同一个 Id，便于文件监听与同步按 Id 关联。
/// </summary>
public sealed class WorkspaceService
{
    private const int MaxRecent = 50;
    private const int MaxNameLength = 80;
    private const string PresetCoverPrefix = "preset:";
    private const string FileCoverPrefix = "file:";
    private const long MaxCoverBytes = 20 * 1024 * 1024;

    private static readonly HashSet<string> PresetCovers = new(StringComparer.Ordinal)
    {
        "aurora", "sunset", "ocean", "forest", "lavender", "rose", "sand", "midnight",
    };

    private static readonly HashSet<string> AllowedCoverExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp",
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed class Store
    {
        public string? CurrentId { get; set; }
        public List<Workspace> Items { get; set; } = [];
    }

    private readonly string _file;
    private readonly string _root;
    private readonly string _covers;
    private readonly object _gate = new();
    private Store _store;

    public WorkspaceService(string? file = null, string? workspacesRoot = null, string? coversRoot = null)
    {
        _file = file ?? AppPaths.WorkspacesFile;
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspacesRoot ?? AppPaths.WorkspacesDirectory));
        string coverDir = coversRoot
            ?? (file is null
                ? AppPaths.WorkspaceCoversDirectory
                : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file)) ?? Path.GetTempPath(), "workspace-covers"));
        _covers = Path.TrimEndingDirectorySeparator(Path.GetFullPath(coverDir));
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_covers);
        _store = Load();
        MigrateExternalWorkspaces();
    }

    /// <summary>工作区根目录（数据目录下的 Workspaces）。</summary>
    public string WorkspacesRoot => _root;

    /// <summary>自定义封面图片目录。</summary>
    public string CoversRoot => _covers;

    public Workspace? Current
    {
        get
        {
            lock (_gate)
                return _store.CurrentId is null
                    ? null
                    : _store.Items.FirstOrDefault(w => w.Id == _store.CurrentId);
        }
    }

    public IReadOnlyList<Workspace> ListRecent()
    {
        lock (_gate)
            return _store.Items.OrderByDescending(w => w.LastOpenedAt, StringComparer.Ordinal).ToList();
    }

    public Workspace? Get(string id)
    {
        lock (_gate)
            return _store.Items.FirstOrDefault(w => w.Id == id);
    }

    /// <summary>在数据目录下新建一个空工作区并设为当前工作区。</summary>
    public Workspace Create(string name)
    {
        string display = (name ?? "").Trim();
        if (display.Length == 0)
            throw new InvalidOperationException("工作区名称不能为空");
        if (display.Length > MaxNameLength)
            display = display[..MaxNameLength];
        try
        {
            WorkspaceFileService.ValidateName(display);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidOperationException(ex.Message);
        }

        lock (_gate)
        {
            string folderName = UniqueFolderName(display);
            string full = Path.Combine(_root, folderName);
            Directory.CreateDirectory(full);
            var workspace = new Workspace
            {
                Id = NewId(),
                Name = folderName,
                Path = full,
                LastOpenedAt = Now(),
            };
            _store.Items.Add(workspace);
            _store.CurrentId = workspace.Id;
            Trim();
            Save();
            return workspace;
        }
    }

    /// <summary>
    /// 导入外部文件夹为工作区：复制到数据目录下的 Workspaces 中（原文件夹保持不动）。
    /// 如果来源已经在数据目录下，则直接登记该文件夹，不再复制。
    /// </summary>
    public Workspace ImportFolder(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
            throw new InvalidOperationException("文件夹路径不能为空");
        string source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourcePath.Trim()));
        if (!Directory.Exists(source))
            throw new InvalidOperationException($"文件夹不存在：{source}");
        if (string.Equals(source, _root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("不能把工作区根目录本身导入为工作区");

        if (IsInsideRoot(source))
            return RegisterAndActivate(source, SafeFolderName(Path.GetFileName(source)));

        string baseName = SafeFolderName(Path.GetFileName(source));
        string folderName;
        string target;
        lock (_gate)
        {
            folderName = UniqueFolderName(baseName);
            target = Path.Combine(_root, folderName);
        }
        try
        {
            CopyDirectory(source, target);
        }
        catch (Exception ex)
        {
            TryDelete(target);
            throw new InvalidOperationException($"导入文件夹失败：{ex.Message}", ex);
        }
        return RegisterAndActivate(target, folderName);
    }

    /// <summary>打开（并登记）数据目录下的一个文件夹作为当前工作区；外部路径会被拒绝。</summary>
    public Workspace Open(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("工作区路径不能为空");
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim()));
        if (!IsInsideRoot(full))
            throw new InvalidOperationException("只能打开应用数据目录下的工作区文件夹，请使用「导入文件夹」");
        if (string.Equals(full, _root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("不能把工作区根目录本身作为工作区");
        if (!Directory.Exists(full))
            throw new InvalidOperationException($"文件夹不存在：{full}");
        return RegisterAndActivate(full, SafeFolderName(Path.GetFileName(full)));
    }

    /// <summary>切换到已登记的工作区（不改变其他工作区的登记状态）。</summary>
    public Workspace Activate(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new InvalidOperationException("工作区 Id 不能为空");
        lock (_gate)
        {
            Workspace workspace = _store.Items.FirstOrDefault(w => w.Id == id)
                ?? throw new InvalidOperationException("工作区不存在或已被移除");
            if (!IsInsideRoot(workspace.Path))
            {
                if (!Directory.Exists(workspace.Path))
                    throw new InvalidOperationException($"文件夹不存在：{workspace.Path}");
                try
                {
                    workspace.Path = CopyIntoRoot(workspace.Path, workspace.Name);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"旧工作区迁移到数据目录失败：{ex.Message}", ex);
                }
            }
            if (!Directory.Exists(workspace.Path))
                throw new InvalidOperationException($"文件夹不存在：{workspace.Path}");
            workspace.LastOpenedAt = Now();
            _store.CurrentId = workspace.Id;
            Save();
            return workspace;
        }
    }

    /// <summary>修改工作区显示名称（只改登记表里的名称，不重命名磁盘文件夹）。</summary>
    public Workspace Rename(string id, string name)
    {
        string trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0)
            throw new InvalidOperationException("工作区名称不能为空");
        if (trimmed.Length > MaxNameLength)
            trimmed = trimmed[..MaxNameLength];
        lock (_gate)
        {
            Workspace workspace = _store.Items.FirstOrDefault(w => w.Id == id)
                ?? throw new InvalidOperationException("工作区不存在或已被移除");
            workspace.Name = trimmed;
            Save();
            return workspace;
        }
    }

    /// <summary>
    /// 设置工作区封面：null / 空字符串恢复默认渐变，preset:&lt;id&gt; 使用预设渐变，
    /// file:&lt;文件名&gt; 使用已经导入到封面目录的图片。切换封面时会清理旧的自定义图片。
    /// </summary>
    public Workspace SetCover(string id, string? cover)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new InvalidOperationException("工作区 Id 不能为空");
        string? normalized = NormalizeCover(cover);
        lock (_gate)
        {
            Workspace workspace = _store.Items.FirstOrDefault(w => w.Id == id)
                ?? throw new InvalidOperationException("工作区不存在或已被移除");
            string? oldCover = workspace.Cover;
            if (!string.Equals(oldCover, normalized, StringComparison.Ordinal))
            {
                workspace.Cover = normalized;
                Save();
                DeleteCoverFile(oldCover);
            }
            return workspace;
        }
    }

    /// <summary>把外部图片复制到封面目录并设为工作区封面。</summary>
    public Workspace PickCover(string id, string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new InvalidOperationException("工作区 Id 不能为空");
        if (string.IsNullOrWhiteSpace(sourcePath))
            throw new InvalidOperationException("图片路径不能为空");
        string source = Path.GetFullPath(sourcePath.Trim());
        if (!File.Exists(source))
            throw new InvalidOperationException($"图片不存在：{source}");
        string ext = Path.GetExtension(source).ToLowerInvariant();
        if (!AllowedCoverExtensions.Contains(ext))
            throw new InvalidOperationException("仅支持 png、jpg、jpeg、webp、gif、bmp 格式的图片");
        long length = new FileInfo(source).Length;
        if (length <= 0)
            throw new InvalidOperationException("图片文件为空");
        if (length > MaxCoverBytes)
            throw new InvalidOperationException("封面图片不能超过 20 MB");

        lock (_gate)
        {
            Workspace workspace = _store.Items.FirstOrDefault(w => w.Id == id)
                ?? throw new InvalidOperationException("工作区不存在或已被移除");
            string fileName = $"{workspace.Id}-{Guid.NewGuid().ToString("N")[..8]}{ext}";
            string target = Path.Combine(_covers, fileName);
            try
            {
                File.Copy(source, target, overwrite: false);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"保存封面失败：{ex.Message}", ex);
            }
            string? oldCover = workspace.Cover;
            workspace.Cover = FileCoverPrefix + fileName;
            Save();
            DeleteCoverFile(oldCover);
            return workspace;
        }
    }

    /// <summary>解析工作区自定义封面图片的完整路径；未设置图片封面或文件不存在时返回 null。</summary>
    public string? ResolveCoverFile(string workspaceId)
    {
        Workspace? workspace;
        lock (_gate)
            workspace = _store.Items.FirstOrDefault(w => w.Id == workspaceId);
        string? cover = workspace?.Cover;
        if (cover is null || !cover.StartsWith(FileCoverPrefix, StringComparison.Ordinal))
            return null;
        string fileName = cover[FileCoverPrefix.Length..];
        if (!IsSafeCoverFileName(fileName))
            return null;
        string full = Path.Combine(_covers, fileName);
        return File.Exists(full) ? full : null;
    }

    private string? NormalizeCover(string? cover)
    {
        if (string.IsNullOrWhiteSpace(cover))
            return null;
        string value = cover.Trim();
        if (value.StartsWith(PresetCoverPrefix, StringComparison.Ordinal))
        {
            string preset = value[PresetCoverPrefix.Length..];
            if (!PresetCovers.Contains(preset))
                throw new InvalidOperationException("不支持的封面预设");
            return PresetCoverPrefix + preset;
        }
        if (value.StartsWith(FileCoverPrefix, StringComparison.Ordinal))
        {
            string fileName = value[FileCoverPrefix.Length..];
            if (!IsSafeCoverFileName(fileName) || !File.Exists(Path.Combine(_covers, fileName)))
                throw new InvalidOperationException("封面图片不存在，请重新选择");
            return FileCoverPrefix + fileName;
        }
        throw new InvalidOperationException("不支持的封面格式");
    }

    private static bool IsSafeCoverFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return false;
        if (fileName is "." or "..")
            return false;
        if (fileName.IndexOfAny(['/', '\\']) >= 0)
            return false;
        return string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal);
    }

    private void DeleteCoverFile(string? cover)
    {
        if (cover is null || !cover.StartsWith(FileCoverPrefix, StringComparison.Ordinal))
            return;
        string fileName = cover[FileCoverPrefix.Length..];
        if (!IsSafeCoverFileName(fileName))
            return;
        try
        {
            string full = Path.Combine(_covers, fileName);
            if (File.Exists(full))
                File.Delete(full);
        }
        catch
        {
            // 清理旧封面失败忽略
        }
    }

    /// <summary>关闭当前工作区（不删除磁盘文件，保留在最近列表里）。</summary>
    public void Close()
    {
        lock (_gate)
        {
            _store.CurrentId = null;
            Save();
        }
    }

    public void RemoveRecent(string id)
    {
        lock (_gate)
        {
            Workspace? removed = _store.Items.FirstOrDefault(w => w.Id == id);
            _store.Items.RemoveAll(w => w.Id == id);
            if (_store.CurrentId == id)
                _store.CurrentId = null;
            Save();
            if (removed is not null)
                DeleteCoverFile(removed.Cover);
        }
    }

    /// <summary>当前工作区失效（文件夹被删除）时清理。</summary>
    public void PruneMissing()
    {
        lock (_gate)
        {
            List<Workspace> missing = _store.Items.Where(w => !Directory.Exists(w.Path)).ToList();
            if (missing.Count == 0)
                return;
            _store.Items.RemoveAll(w => !Directory.Exists(w.Path));
            if (_store.CurrentId is not null && _store.Items.All(w => w.Id != _store.CurrentId))
                _store.CurrentId = null;
            Save();
            foreach (Workspace item in missing)
                DeleteCoverFile(item.Cover);
        }
    }

    private Workspace RegisterAndActivate(string full, string displayName)
    {
        lock (_gate)
        {
            Workspace? workspace = _store.Items.FirstOrDefault(
                w => string.Equals(w.Path, full, StringComparison.OrdinalIgnoreCase));
            if (workspace is null)
            {
                workspace = new Workspace
                {
                    Id = NewId(),
                    Name = displayName,
                    Path = full,
                };
                _store.Items.Add(workspace);
            }
            workspace.LastOpenedAt = Now();
            _store.CurrentId = workspace.Id;
            Trim();
            Save();
            return workspace;
        }
    }

    /// <summary>旧版本登记在用户自己文件夹里的工作区：启动时复制到数据目录并更新登记路径。</summary>
    private void MigrateExternalWorkspaces()
    {
        bool changed = false;
        foreach (Workspace item in _store.Items.ToList())
        {
            if (IsInsideRoot(item.Path))
                continue;
            if (!Directory.Exists(item.Path))
            {
                _store.Items.Remove(item);
                if (_store.CurrentId == item.Id)
                    _store.CurrentId = null;
                changed = true;
                continue;
            }
            try
            {
                item.Path = CopyIntoRoot(item.Path, item.Name);
                changed = true;
            }
            catch
            {
                // 复制失败时保留旧记录，下次切换 / 启动时重试
            }
        }
        if (changed)
            Save();
    }

    private string CopyIntoRoot(string source, string? preferredName)
    {
        string baseName = SafeFolderName(string.IsNullOrWhiteSpace(preferredName) ? Path.GetFileName(source) : preferredName);
        string folderName = UniqueFolderName(baseName);
        string target = Path.Combine(_root, folderName);
        try
        {
            CopyDirectory(source, target);
        }
        catch
        {
            TryDelete(target);
            throw;
        }
        return target;
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (string file in Directory.EnumerateFiles(source))
        {
            string name = Path.GetFileName(file);
            if (IsCopySkipped(name))
                continue;
            File.Copy(file, Path.Combine(target, name), overwrite: false);
        }
        foreach (string dir in Directory.EnumerateDirectories(source))
        {
            string name = Path.GetFileName(dir);
            if (IsCopySkipped(name))
                continue;
            try
            {
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                    continue;
            }
            catch
            {
                continue;
            }
            CopyDirectory(dir, Path.Combine(target, name));
        }
    }

    /// <summary>导入 / 迁移时跳过明显的噪音目录与 Office 临时文件，其它隐藏文件尽量保留。</summary>
    private static bool IsCopySkipped(string name) =>
        name.StartsWith("~$", StringComparison.Ordinal) || WorkspaceFileService.IgnoredNames.Contains(name);

    private static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // 清理失败忽略
        }
    }

    private string UniqueFolderName(string baseName)
    {
        string candidate = baseName;
        for (int i = 2; i < 10000; i++)
        {
            string full = Path.Combine(_root, candidate);
            if (!Directory.Exists(full) && !File.Exists(full))
                return candidate;
            candidate = $"{baseName} ({i})";
        }
        return $"{baseName} ({DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()})";
    }

    private static string SafeFolderName(string? name)
    {
        string trimmed = (name ?? "").Trim();
        if (trimmed.Length > MaxNameLength)
            trimmed = trimmed[..MaxNameLength];
        if (trimmed.Length == 0)
            return "工作区";
        try
        {
            WorkspaceFileService.ValidateName(trimmed);
            return trimmed;
        }
        catch (ArgumentException)
        {
            return "工作区";
        }
    }

    private bool IsInsideRoot(string path)
    {
        try
        {
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (string.Equals(full, _root, StringComparison.OrdinalIgnoreCase))
                return true;
            return full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string NewId() => Guid.NewGuid().ToString("N")[..12];

    private static string Now() => DateTimeOffset.UtcNow.ToString("O");

    private void Trim()
    {
        List<Workspace> ordered = _store.Items
            .OrderByDescending(w => w.LastOpenedAt, StringComparer.Ordinal)
            .ToList();
        if (ordered.Count <= MaxRecent)
            return;
        HashSet<string> keep = ordered.Take(MaxRecent).Select(w => w.Id).ToHashSet(StringComparer.Ordinal);
        if (_store.CurrentId is not null)
            keep.Add(_store.CurrentId);
        _store.Items = _store.Items.Where(w => keep.Contains(w.Id)).ToList();
    }

    private Store Load()
    {
        try
        {
            if (!File.Exists(_file))
                return new Store();
            Store? store = JsonSerializer.Deserialize<Store>(File.ReadAllText(_file), JsonOptions);
            if (store is null)
                return new Store();
            store.Items ??= [];
            store.Items.RemoveAll(w => string.IsNullOrWhiteSpace(w.Id) || string.IsNullOrWhiteSpace(w.Path));
            return store;
        }
        catch
        {
            return new Store();
        }
    }

    private void Save()
    {
        try
        {
            AtomicFile.WriteAllText(_file, JsonSerializer.Serialize(_store, JsonOptions));
        }
        catch
        {
            // 持久化失败不影响当前会话
        }
    }
}
