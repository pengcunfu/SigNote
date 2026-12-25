namespace SigNote.Core.Sync.Models;

/// <summary>同步账号与各工作区的绑定关系（sync.json）。</summary>
public sealed class SyncConfig
{
    public string ServerUrl { get; set; } = "";
    public string Username { get; set; } = "";
    public string Token { get; set; } = "";
    public bool AutoSync { get; set; } = true;
    /// <summary>工作区 Id → 同步绑定。</summary>
    public Dictionary<string, SyncBinding> Workspaces { get; set; } = new(StringComparer.Ordinal);
}

public sealed class SyncBinding
{
    public string SpaceId { get; set; } = "";
    public string SpaceName { get; set; } = "";
    /// <summary>上次同步完成时的服务端空间版本号。</summary>
    public long Cursor { get; set; }
    /// <summary>上次同步后本地与服务器一致的文件清单：相对路径 → SHA-256。</summary>
    public Dictionary<string, string> Files { get; set; } = new(StringComparer.Ordinal);
    public string? LastSyncAt { get; set; }
    public string? LastError { get; set; }
    public SyncSummary? LastSummary { get; set; }
}

public sealed class SyncSummary
{
    public int Uploaded { get; set; }
    public int Downloaded { get; set; }
    public int DeletedLocal { get; set; }
    public int DeletedRemote { get; set; }
    public int Conflicts { get; set; }
    public List<string> ConflictFiles { get; set; } = [];
    public long Cursor { get; set; }
    public string SyncedAt { get; set; } = "";
}

public sealed class SyncStatus
{
    public string? WorkspaceId { get; set; }
    public bool LoggedIn { get; set; }
    public string ServerUrl { get; set; } = "";
    /// <summary>由 .env 配置（或在线版默认）的云端备份服务器地址（SIGNOTE_SYNC_SERVER_URL）。</summary>
    public string ConfiguredServerUrl { get; set; } = "";
    public string Username { get; set; } = "";
    public bool AutoSync { get; set; } = true;
    public bool Bound { get; set; }
    public string? SpaceId { get; set; }
    public string? SpaceName { get; set; }
    public long Cursor { get; set; }
    public string? LastSyncAt { get; set; }
    public string? LastError { get; set; }
    public bool Syncing { get; set; }
    public SyncSummary? LastSummary { get; set; }
}

public sealed class SyncSpaceInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public long Rev { get; set; }
    public int FileCount { get; set; }
    public string CreatedAt { get; set; } = "";
}

public sealed class SyncAuthResult
{
    public string ServerUrl { get; set; } = "";
    public string Username { get; set; } = "";
    public List<SyncSpaceInfo> Spaces { get; set; } = [];
}

/// <summary>同步接口错误（code 与服务器返回的错误码一致，network 表示连接失败）。</summary>
public sealed class SyncApiException : Exception
{
    public string Code { get; }

    public SyncApiException(string code, string message) : base(message)
    {
        Code = code;
    }
}

// ------------------------------------------------------------------ 线上协议 DTO（与服务端 camelCase JSON 对应）

public sealed class SyncAuthResponseDto
{
    public string Token { get; set; } = "";
    public string Username { get; set; } = "";
    public bool IsAdmin { get; set; }
}

public sealed class SyncSpaceDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public long Rev { get; set; }
    public int FileCount { get; set; }
    public string CreatedAt { get; set; } = "";
}

public sealed class SyncSpacesResponseDto
{
    public List<SyncSpaceDto> Items { get; set; } = [];
}

public sealed class SyncRequestDto
{
    public long Cursor { get; set; }
    public List<SyncChangeDto> Changes { get; set; } = [];
}

public sealed class SyncChangeDto
{
    public string Path { get; set; } = "";
    public string Hash { get; set; } = "";
    public long MtimeMs { get; set; }
    public bool Deleted { get; set; }
    public string? ContentBase64 { get; set; }
}

public sealed class SyncResponseDto
{
    public long Cursor { get; set; }
    public List<SyncFileDto> Files { get; set; } = [];
    public List<SyncConflictDto> Conflicts { get; set; } = [];
    public List<string> AcceptedUploads { get; set; } = [];
    public List<string> AcceptedDeletes { get; set; } = [];
}

public sealed class SyncFileDto
{
    public string Path { get; set; } = "";
    public string Hash { get; set; } = "";
    public long Size { get; set; }
    public long MtimeMs { get; set; }
    public long Rev { get; set; }
    public bool Deleted { get; set; }
    public string? ContentBase64 { get; set; }
}

public sealed class SyncConflictDto
{
    public string Path { get; set; } = "";
    public string ServerHash { get; set; } = "";
    public long ServerSize { get; set; }
    public long ServerMtimeMs { get; set; }
    public string? ServerContentBase64 { get; set; }
}
