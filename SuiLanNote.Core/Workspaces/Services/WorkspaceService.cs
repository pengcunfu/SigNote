using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using SuiLanNote.Core.Workspaces.Models;

namespace SuiLanNote.Core.Workspaces.Services;

/// <summary>
/// 工作区登记表：当前工作区 + 最近打开的文件夹（最多保留 12 个），持久化到 workspaces.json。
/// 同一路径始终复用同一个 Id，便于前端与文件监听按 Id 关联。
/// </summary>
public sealed class WorkspaceService
{
    private const int MaxRecent = 12;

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
    private readonly object _gate = new();
    private Store _store;

    public WorkspaceService(string? file = null)
    {
        _file = file ?? AppPaths.WorkspacesFile;
        _store = Load();
    }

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

    /// <summary>打开（并登记）一个文件夹作为当前工作区；路径不存在时抛出异常。</summary>
    public Workspace Open(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("工作区路径不能为空");
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim()));
        if (!Directory.Exists(full))
            throw new InvalidOperationException($"文件夹不存在：{full}");

        lock (_gate)
        {
            Workspace? workspace = _store.Items.FirstOrDefault(
                w => string.Equals(w.Path, full, StringComparison.OrdinalIgnoreCase));
            if (workspace is null)
            {
                workspace = new Workspace
                {
                    Id = Guid.NewGuid().ToString("N")[..12],
                    Name = Path.GetFileName(full) is { Length: > 0 } name ? name : full,
                    Path = full,
                };
                _store.Items.Add(workspace);
            }
            workspace.LastOpenedAt = DateTimeOffset.UtcNow.ToString("O");
            _store.CurrentId = workspace.Id;
            Trim();
            Save();
            return workspace;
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
            _store.Items.RemoveAll(w => w.Id == id);
            if (_store.CurrentId == id)
                _store.CurrentId = null;
            Save();
        }
    }

    /// <summary>当前工作区失效（文件夹被删除）时清理。</summary>
    public void PruneMissing()
    {
        lock (_gate)
        {
            _store.Items.RemoveAll(w => !Directory.Exists(w.Path));
            if (_store.CurrentId is not null && _store.Items.All(w => w.Id != _store.CurrentId))
                _store.CurrentId = null;
            Save();
        }
    }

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
