using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using SuiLanNote.Core.Sync.Models;

namespace SuiLanNote.Core.Sync.Services;

/// <summary>同步配置持久化（数据目录下 sync.json，含访问令牌与各工作区的同步游标）。</summary>
public sealed class SyncConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _file;
    private readonly object _gate = new();
    private SyncConfig _config;

    public SyncConfigStore(string? file = null)
    {
        _file = file ?? AppPaths.SyncFile;
        _config = Load();
    }

    public SyncConfig Get()
    {
        lock (_gate)
            return Clone(_config);
    }

    public void Update(Action<SyncConfig> mutate)
    {
        lock (_gate)
        {
            mutate(_config);
            Normalize(_config);
            Save();
        }
    }

    private static void Normalize(SyncConfig config)
    {
        config.ServerUrl ??= "";
        config.Username ??= "";
        config.Token ??= "";
        config.Workspaces ??= new Dictionary<string, SyncBinding>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, SyncBinding> pair in config.Workspaces.ToList())
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value is null)
            {
                config.Workspaces.Remove(pair.Key);
                continue;
            }
            pair.Value.SpaceId ??= "";
            pair.Value.SpaceName ??= "";
            pair.Value.Files ??= new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    private static SyncConfig Clone(SyncConfig source)
    {
        var copy = new SyncConfig
        {
            ServerUrl = source.ServerUrl,
            Username = source.Username,
            Token = source.Token,
            AutoSync = source.AutoSync,
            Workspaces = new Dictionary<string, SyncBinding>(StringComparer.Ordinal),
        };
        foreach (KeyValuePair<string, SyncBinding> pair in source.Workspaces)
        {
            SyncBinding binding = pair.Value;
            copy.Workspaces[pair.Key] = new SyncBinding
            {
                SpaceId = binding.SpaceId,
                SpaceName = binding.SpaceName,
                Cursor = binding.Cursor,
                Files = new Dictionary<string, string>(binding.Files, StringComparer.Ordinal),
                LastSyncAt = binding.LastSyncAt,
                LastError = binding.LastError,
                LastSummary = binding.LastSummary is null ? null : CloneSummary(binding.LastSummary),
            };
        }
        return copy;
    }

    private static SyncSummary CloneSummary(SyncSummary s) => new()
    {
        Uploaded = s.Uploaded,
        Downloaded = s.Downloaded,
        DeletedLocal = s.DeletedLocal,
        DeletedRemote = s.DeletedRemote,
        Conflicts = s.Conflicts,
        ConflictFiles = [.. s.ConflictFiles],
        Cursor = s.Cursor,
        SyncedAt = s.SyncedAt,
    };

    private SyncConfig Load()
    {
        try
        {
            if (!File.Exists(_file))
                return new SyncConfig();
            SyncConfig? loaded = JsonSerializer.Deserialize<SyncConfig>(File.ReadAllText(_file), JsonOptions);
            if (loaded is null)
                return new SyncConfig();
            // 反序列化得到的字典使用默认比较器，统一换成 Ordinal
            loaded.Workspaces = new Dictionary<string, SyncBinding>(loaded.Workspaces ?? [], StringComparer.Ordinal);
            foreach (SyncBinding binding in loaded.Workspaces.Values)
                binding.Files = new Dictionary<string, string>(binding.Files ?? [], StringComparer.Ordinal);
            Normalize(loaded);
            return loaded;
        }
        catch
        {
            return new SyncConfig();
        }
    }

    private void Save()
    {
        try
        {
            AtomicFile.WriteAllText(_file, JsonSerializer.Serialize(_config, JsonOptions));
        }
        catch
        {
            // 持久化失败不影响当前会话
        }
    }
}
