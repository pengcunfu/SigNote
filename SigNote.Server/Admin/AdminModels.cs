namespace SigNote.Server.Admin;

/// <summary>管理后台总览统计。</summary>
public sealed class AdminOverview
{
    public int UserCount { get; set; }
    public int ActiveUserCount { get; set; }
    public int AdminCount { get; set; }
    public int SpaceCount { get; set; }
    public int FileCount { get; set; }
    public long StorageBytes { get; set; }
    public int BlobCount { get; set; }
    public long BlobBytes { get; set; }
    public bool AllowRegistration { get; set; }
    public bool RegistrationLocked { get; set; }
    public string Version { get; set; } = "1.0.0";
}

/// <summary>管理后台用户列表条目（含同步空间与存储占用）。</summary>
public sealed class AdminUserInfo
{
    public string Id { get; set; } = "";
    public string Username { get; set; } = "";
    public bool IsAdmin { get; set; }
    public bool Disabled { get; set; }
    public string CreatedAt { get; set; } = "";
    public string? LastLoginAt { get; set; }
    public int SpaceCount { get; set; }
    public int FileCount { get; set; }
    public long StorageBytes { get; set; }
}

public sealed class AdminSpaceInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public long Rev { get; set; }
    public int FileCount { get; set; }
    public long StorageBytes { get; set; }
    public string CreatedAt { get; set; } = "";
    public string? UpdatedAt { get; set; }
}

public sealed class AdminFileInfo
{
    public string Path { get; set; } = "";
    public string Hash { get; set; } = "";
    public long Size { get; set; }
    public long MtimeMs { get; set; }
    public long Rev { get; set; }
    public bool Deleted { get; set; }
    public string UpdatedAt { get; set; } = "";
}

public sealed class AdminUserDetail
{
    public AdminUserInfo User { get; set; } = new();
    public List<AdminSpaceInfo> Spaces { get; set; } = [];
}

public sealed class AdminListResponse<T>
{
    public List<T> Items { get; set; } = [];
}

public sealed class AdminCreateUserRequest
{
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public bool IsAdmin { get; set; }
}

public sealed class AdminUpdateUserRequest
{
    public bool? Disabled { get; set; }
    public bool? IsAdmin { get; set; }
    public string? Password { get; set; }
}

public sealed class AdminSettings
{
    public bool AllowRegistration { get; set; }
    public bool RegistrationLocked { get; set; }
}

public sealed class AdminUpdateSettingsRequest
{
    public bool? AllowRegistration { get; set; }
}
