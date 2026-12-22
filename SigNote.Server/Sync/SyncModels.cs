namespace SigNote.Server.Sync;

public sealed class RegisterRequest
{
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
}

public sealed class LoginRequest
{
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
}

public sealed class CreateSpaceRequest
{
    public string Name { get; set; } = "";
}

public sealed class AuthResponse
{
    public string Token { get; set; } = "";
    public string Username { get; set; } = "";
    public bool IsAdmin { get; set; }
}

public sealed class SpaceInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public long Rev { get; set; }
    public int FileCount { get; set; }
    public string CreatedAt { get; set; } = "";
}

public sealed class SpacesResponse
{
    public List<SpaceInfo> Items { get; set; } = [];
}

public sealed class SyncRequest
{
    /// <summary>客户端上次同步完成时的空间版本号。</summary>
    public long Cursor { get; set; }
    public List<SyncChange> Changes { get; set; } = [];
}

public sealed class SyncChange
{
    public string Path { get; set; } = "";
    public string Hash { get; set; } = "";
    public long MtimeMs { get; set; }
    public bool Deleted { get; set; }
    public string? ContentBase64 { get; set; }
}

public sealed class SyncResponse
{
    public long Cursor { get; set; }
    public List<SyncFile> Files { get; set; } = [];
    public List<SyncConflict> Conflicts { get; set; } = [];
    public List<string> AcceptedUploads { get; set; } = [];
    public List<string> AcceptedDeletes { get; set; } = [];
}

public sealed class SyncFile
{
    public string Path { get; set; } = "";
    public string Hash { get; set; } = "";
    public long Size { get; set; }
    public long MtimeMs { get; set; }
    public long Rev { get; set; }
    public bool Deleted { get; set; }
    public string? ContentBase64 { get; set; }
}

public sealed class SyncConflict
{
    public string Path { get; set; } = "";
    public string ServerHash { get; set; } = "";
    public long ServerSize { get; set; }
    public long ServerMtimeMs { get; set; }
    public string? ServerContentBase64 { get; set; }
}

public sealed class SyncValidationException(string message) : Exception(message);

public sealed class SpaceNotFoundException : Exception;
