namespace SuiLanNote.Core.Files.Services;

/// <summary>
/// 工作区文件监听：防抖后把受影响的相对目录列表抛给宿主，用于刷新文件树与检测外部修改。
/// </summary>
public sealed class FileWatcherService : IDisposable
{
    public sealed class ChangeEvent
    {
        public string WorkspaceId { get; set; } = "";
        public List<string> Dirs { get; set; } = [];
        public List<string> Paths { get; set; } = [];
        public bool Full { get; set; }
    }

    private sealed class Entry : IDisposable
    {
        public required FileSystemWatcher Watcher { get; init; }
        public required Timer Timer { get; init; }
        public required string Root { get; init; }
        public required string WorkspaceId { get; init; }
        public readonly object Gate = new();
        public readonly HashSet<string> Dirs = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Paths = new(StringComparer.OrdinalIgnoreCase);
        public bool Full;

        public void Dispose()
        {
            try { Watcher.EnableRaisingEvents = false; } catch { }
            try { Watcher.Dispose(); } catch { }
            try { Timer.Dispose(); } catch { }
        }
    }

    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private bool _disposed;

    public event Action<ChangeEvent>? Changed;

    public void Watch(string workspaceId, string root)
    {
        Unwatch(workspaceId);
        if (!Directory.Exists(root))
            return;

        var watcher = new FileSystemWatcher(root)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName
                | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
            InternalBufferSize = 64 * 1024,
        };

        Entry? entry = null;
        Timer? timer = null;
        timer = new Timer(_ => Flush(entry!), null, Timeout.Infinite, Timeout.Infinite);
        entry = new Entry
        {
            Watcher = watcher,
            Timer = timer,
            Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)),
            WorkspaceId = workspaceId,
        };

        watcher.Changed += (_, e) => Record(entry, e.FullPath);
        watcher.Created += (_, e) => Record(entry, e.FullPath);
        watcher.Deleted += (_, e) => Record(entry, e.FullPath);
        watcher.Renamed += (_, e) =>
        {
            Record(entry, e.OldFullPath);
            Record(entry, e.FullPath);
        };
        watcher.Error += (_, _) =>
        {
            lock (entry.Gate)
                entry.Full = true;
            try { entry.Timer.Change(400, Timeout.Infinite); } catch { }
        };

        watcher.EnableRaisingEvents = true;

        lock (_gate)
        {
            if (_disposed)
            {
                entry.Dispose();
                return;
            }
            _entries[workspaceId] = entry;
        }
    }

    public void Unwatch(string workspaceId)
    {
        Entry? entry;
        lock (_gate)
        {
            if (!_entries.Remove(workspaceId, out entry))
                return;
        }
        entry.Dispose();
    }

    public void Dispose()
    {
        List<Entry> entries;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            entries = _entries.Values.ToList();
            _entries.Clear();
        }
        foreach (Entry entry in entries)
            entry.Dispose();
    }

    private static void Record(Entry entry, string fullPath)
    {
        try
        {
            string rel;
            try
            {
                rel = WorkspaceFileService.ToRelative(entry.Root, fullPath);
            }
            catch
            {
                return;
            }
            if (rel.Length == 0)
                return;

            string[] segments = rel.Split('/', StringSplitOptions.RemoveEmptyEntries);
            foreach (string segment in segments)
            {
                if (WorkspaceFileService.IgnoredNames.Contains(segment) || segment.StartsWith('.'))
                    return;
            }

            string dirRel = segments.Length <= 1 ? "" : string.Join('/', segments[..^1]);
            lock (entry.Gate)
            {
                if (entry.Dirs.Count >= 60 || entry.Paths.Count >= 200)
                {
                    entry.Full = true;
                }
                else
                {
                    entry.Dirs.Add(dirRel);
                    entry.Paths.Add(rel);
                }
            }
            try { entry.Timer.Change(350, Timeout.Infinite); } catch { }
        }
        catch
        {
            // 路径解析异常时忽略该事件
        }
    }

    private void Flush(Entry entry)
    {
        ChangeEvent? evt = null;
        lock (entry.Gate)
        {
            if (entry.Dirs.Count == 0 && !entry.Full)
                return;
            evt = new ChangeEvent
            {
                WorkspaceId = entry.WorkspaceId,
                Dirs = entry.Dirs.ToList(),
                Paths = entry.Paths.ToList(),
                Full = entry.Full,
            };
            entry.Dirs.Clear();
            entry.Paths.Clear();
            entry.Full = false;
        }
        try
        {
            Changed?.Invoke(evt);
        }
        catch
        {
            // 回调异常不影响监听
        }
    }
}
