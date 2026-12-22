using Microsoft.Data.Sqlite;
using SigNote.Server.Admin;
using SigNote.Server.Security;
using SigNote.Server.Sync;

namespace SigNote.Server.Storage;

public sealed record UserRecord(
    string Id,
    string Username,
    string PasswordHash,
    string PasswordSalt,
    bool IsAdmin = false,
    bool Disabled = false,
    string CreatedAt = "",
    string? LastLoginAt = null);

public sealed record SpaceRecord(string Id, string Name, long Rev, string CreatedAt);

/// <summary>登录校验结果：区分「账号或密码错误」与「账号已被禁用」。</summary>
public sealed record AuthOutcome(UserRecord? User, bool Disabled);

/// <summary>
/// 服务端存储：SQLite 保存账号、令牌、同步空间与文件元数据。
/// 文件内容按 SHA-256 内容寻址，并按类型分开存放：
/// 文本（笔记等）同时写入 SQLite 的 text_contents 表与 blobs/text 镜像目录，图片存 blobs/images，附件存 blobs/attachments。
/// 单连接 + 进程内锁，适合单实例自托管部署。
/// </summary>
public sealed class ServerStore : IDisposable
{
    public const long MaxFileSize = 8 * 1024 * 1024;
    private const int MaxChangesPerRequest = 2000;

    private sealed class FileRow
    {
        public string Hash { get; init; } = "";
        public long Size { get; init; }
        public long MtimeMs { get; init; }
        public long Rev { get; init; }
        public bool Deleted { get; init; }
    }

    private readonly SqliteConnection _conn;
    private readonly object _gate = new();
    private readonly string _blobDir;

    public string DataDirectory { get; }

    public ServerStore(string dataDir)
    {
        DataDirectory = Path.GetFullPath(dataDir);
        Directory.CreateDirectory(DataDirectory);
        _blobDir = Path.Combine(DataDirectory, "blobs");
        Directory.CreateDirectory(_blobDir);
        string dbPath = Path.Combine(DataDirectory, "signote-server.db");
        _conn = new SqliteConnection($"Data Source={dbPath}");
        _conn.Open();
        Exec("PRAGMA journal_mode=WAL;");
        Exec("PRAGMA busy_timeout=5000;");
        Exec("""
            CREATE TABLE IF NOT EXISTS users (
                id TEXT PRIMARY KEY,
                username TEXT NOT NULL UNIQUE COLLATE NOCASE,
                password_hash TEXT NOT NULL,
                password_salt TEXT NOT NULL,
                created_at TEXT NOT NULL,
                is_admin INTEGER NOT NULL DEFAULT 0,
                disabled INTEGER NOT NULL DEFAULT 0,
                last_login_at TEXT
            );
            CREATE TABLE IF NOT EXISTS settings (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS tokens (
                token_hash TEXT PRIMARY KEY,
                user_id TEXT NOT NULL,
                created_at TEXT NOT NULL,
                expires_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS spaces (
                id TEXT PRIMARY KEY,
                user_id TEXT NOT NULL,
                name TEXT NOT NULL,
                rev INTEGER NOT NULL DEFAULT 0,
                created_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS files (
                space_id TEXT NOT NULL,
                path TEXT NOT NULL,
                hash TEXT NOT NULL,
                size INTEGER NOT NULL,
                mtime_ms INTEGER NOT NULL,
                rev INTEGER NOT NULL,
                deleted INTEGER NOT NULL DEFAULT 0,
                updated_at TEXT NOT NULL,
                PRIMARY KEY (space_id, path)
            );
            CREATE INDEX IF NOT EXISTS idx_files_space_rev ON files(space_id, rev);
            CREATE TABLE IF NOT EXISTS text_contents (
                hash TEXT PRIMARY KEY,
                content BLOB NOT NULL,
                size INTEGER NOT NULL,
                updated_at TEXT NOT NULL
            );
            """);

        // 旧数据库升级：补齐管理后台需要的列
        EnsureColumn("users", "is_admin", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("users", "disabled", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("users", "last_login_at", "TEXT");

        // 旧版所有内容混放在 blobs/<前两位>/<hash>，启动时按文件类型迁移到分类目录
        MigrateLegacyBlobs();
    }

    private void EnsureColumn(string table, string column, string definition)
    {
        bool exists = false;
        using (SqliteCommand info = Command(null, $"PRAGMA table_info({table})"))
        using (SqliteDataReader reader = info.ExecuteReader())
        {
            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                {
                    exists = true;
                    break;
                }
            }
        }
        if (!exists)
            Exec($"ALTER TABLE {table} ADD COLUMN {column} {definition}");
    }

    // ------------------------------------------------------------------ 账号

    public static string? ValidateUsername(string? username)
    {
        if (string.IsNullOrWhiteSpace(username))
            return "用户名不能为空";
        if (username.Length is < 3 or > 32)
            return "用户名长度需为 3 到 32 个字符";
        foreach (char c in username)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or '@'))
                return "用户名只能包含字母、数字、下划线、短横线、点和 @";
        }
        return null;
    }

    public static string? ValidatePassword(string? password)
    {
        if (string.IsNullOrEmpty(password))
            return "密码不能为空";
        if (password.Length is < 6 or > 128)
            return "密码长度需为 6 到 128 个字符";
        return null;
    }

    /// <summary>注册账号；用户名已存在时返回 null。注册账号一律为普通用户，管理员由 .env 预设或后台创建。</summary>
    public UserRecord? Register(string username, string password)
    {
        lock (_gate)
        {
            using (SqliteCommand check = Command(null, "SELECT id FROM users WHERE username = $u", ("$u", username)))
            {
                if (check.ExecuteScalar() is not null)
                    return null;
            }
            (string hash, string salt) = PasswordHasher.Hash(password);
            string id = Guid.NewGuid().ToString("N");
            string createdAt = DateTimeOffset.UtcNow.ToString("O");
            using (SqliteCommand insert = Command(null,
                "INSERT INTO users (id, username, password_hash, password_salt, created_at, is_admin, disabled) VALUES ($id, $u, $h, $s, $c, 0, 0)",
                ("$id", id), ("$u", username), ("$h", hash), ("$s", salt), ("$c", createdAt)))
            {
                insert.ExecuteNonQuery();
            }
            return new UserRecord(id, username, hash, salt, false, false, createdAt);
        }
    }

    public AuthOutcome Authenticate(string username, string password)
    {
        lock (_gate)
        {
            using SqliteCommand cmd = Command(null,
                "SELECT id, username, password_hash, password_salt, is_admin, disabled, created_at, last_login_at FROM users WHERE username = $u",
                ("$u", username));
            using SqliteDataReader reader = cmd.ExecuteReader();
            if (!reader.Read())
                return new AuthOutcome(null, false);
            var user = new UserRecord(
                reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.GetInt64(4) != 0, reader.GetInt64(5) != 0, reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7));
            if (!PasswordHasher.Verify(password, user.PasswordHash, user.PasswordSalt))
                return new AuthOutcome(null, false);
            if (user.Disabled)
                return new AuthOutcome(null, true);
            string now = DateTimeOffset.UtcNow.ToString("O");
            using (SqliteCommand touch = Command(null, "UPDATE users SET last_login_at = $now WHERE id = $id", ("$now", now), ("$id", user.Id)))
                touch.ExecuteNonQuery();
            return new AuthOutcome(user with { LastLoginAt = now }, false);
        }
    }

    public string CreateToken(string userId, TimeSpan lifetime)
    {
        lock (_gate)
        {
            string token = PasswordHasher.CreateToken();
            string tokenHash = PasswordHasher.HashToken(token);
            string now = DateTimeOffset.UtcNow.ToString("O");
            string expires = DateTimeOffset.UtcNow.Add(lifetime).ToString("O");
            using (SqliteCommand cleanup = Command(null,
                "DELETE FROM tokens WHERE expires_at <= $now", ("$now", now)))
            {
                cleanup.ExecuteNonQuery();
            }
            using (SqliteCommand insert = Command(null,
                "INSERT INTO tokens (token_hash, user_id, created_at, expires_at) VALUES ($h, $u, $c, $e)",
                ("$h", tokenHash), ("$u", userId), ("$c", now), ("$e", expires)))
            {
                insert.ExecuteNonQuery();
            }
            return token;
        }
    }

    public UserRecord? AuthenticateToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
            return null;
        lock (_gate)
        {
            string tokenHash = PasswordHasher.HashToken(token);
            using SqliteCommand cmd = Command(null,
                """
                SELECT u.id, u.username, u.password_hash, u.password_salt, t.expires_at,
                       u.is_admin, u.disabled, u.created_at, u.last_login_at
                FROM tokens t JOIN users u ON u.id = t.user_id
                WHERE t.token_hash = $h
                """,
                ("$h", tokenHash));
            using SqliteDataReader reader = cmd.ExecuteReader();
            if (!reader.Read())
                return null;
            if (!DateTimeOffset.TryParse(reader.GetString(4), out DateTimeOffset expires) || expires <= DateTimeOffset.UtcNow)
                return null;
            if (reader.GetInt64(6) != 0)
                return null;
            return new UserRecord(
                reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.GetInt64(5) != 0, false, reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8));
        }
    }

    public void RevokeToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
            return;
        lock (_gate)
        {
            using SqliteCommand cmd = Command(null, "DELETE FROM tokens WHERE token_hash = $h", ("$h", PasswordHasher.HashToken(token)));
            cmd.ExecuteNonQuery();
        }
    }

    // ------------------------------------------------------------------ 管理后台

    /// <summary>
    /// 按 .env / 环境变量预设管理员账号：不存在则创建；已存在则确保为管理员、解除禁用，
    /// 并将密码同步为配置值（密码变化时吊销该账号已有令牌）。
    /// </summary>
    public UserRecord? EnsureBootstrapAdmin(string username, string password)
    {
        username = username.Trim();
        if (ValidateUsername(username) is not null || ValidatePassword(password) is not null)
            return null;
        lock (_gate)
        {
            using SqliteCommand find = Command(null,
                "SELECT id, username, password_hash, password_salt, is_admin, disabled, created_at, last_login_at FROM users WHERE username = $u",
                ("$u", username));
            using (SqliteDataReader reader = find.ExecuteReader())
            {
                if (reader.Read())
                {
                    var existing = new UserRecord(
                        reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                        reader.GetInt64(4) != 0, reader.GetInt64(5) != 0, reader.GetString(6),
                        reader.IsDBNull(7) ? null : reader.GetString(7));
                    bool passwordMatches = PasswordHasher.Verify(password, existing.PasswordHash, existing.PasswordSalt);
                    if (!existing.IsAdmin || existing.Disabled || !passwordMatches)
                    {
                        string hash = existing.PasswordHash;
                        string salt = existing.PasswordSalt;
                        if (!passwordMatches)
                            (hash, salt) = PasswordHasher.Hash(password);
                        using SqliteCommand update = Command(null,
                            "UPDATE users SET is_admin = 1, disabled = 0, password_hash = $h, password_salt = $s WHERE id = $id",
                            ("$h", hash), ("$s", salt), ("$id", existing.Id));
                        update.ExecuteNonQuery();
                        if (!passwordMatches)
                        {
                            using SqliteCommand revoke = Command(null,
                                "DELETE FROM tokens WHERE user_id = $id", ("$id", existing.Id));
                            revoke.ExecuteNonQuery();
                        }
                        existing = existing with { IsAdmin = true, Disabled = false, PasswordHash = hash, PasswordSalt = salt };
                    }
                    return existing;
                }
            }
            return CreateUserLocked(username, password, isAdmin: true);
        }
    }

    public UserRecord? FindUserById(string userId)
    {
        lock (_gate)
            return FindUserByIdLocked(userId);
    }

    public int CountAdmins()
    {
        lock (_gate)
        {
            using SqliteCommand cmd = Command(null, "SELECT COUNT(*) FROM users WHERE is_admin = 1 AND disabled = 0");
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public List<AdminUserInfo> ListUsers(string? query)
    {
        lock (_gate)
        {
            string? pattern = string.IsNullOrWhiteSpace(query)
                ? null
                : "%" + EscapeLike(query.Trim()) + "%";
            using SqliteCommand cmd = Command(null,
                """
                SELECT u.id, u.username, u.is_admin, u.disabled, u.created_at, u.last_login_at,
                       (SELECT COUNT(*) FROM spaces s WHERE s.user_id = u.id),
                       (SELECT COUNT(*) FROM files f JOIN spaces s ON s.id = f.space_id
                        WHERE s.user_id = u.id AND f.deleted = 0),
                       (SELECT COALESCE(SUM(f.size), 0) FROM files f JOIN spaces s ON s.id = f.space_id
                        WHERE s.user_id = u.id AND f.deleted = 0)
                FROM users u
                WHERE ($pattern IS NULL OR u.username LIKE $pattern ESCAPE '\')
                ORDER BY u.created_at DESC, u.username
                """,
                ("$pattern", pattern));
            using SqliteDataReader reader = cmd.ExecuteReader();
            var list = new List<AdminUserInfo>();
            while (reader.Read())
            {
                list.Add(new AdminUserInfo
                {
                    Id = reader.GetString(0),
                    Username = reader.GetString(1),
                    IsAdmin = reader.GetInt64(2) != 0,
                    Disabled = reader.GetInt64(3) != 0,
                    CreatedAt = reader.GetString(4),
                    LastLoginAt = reader.IsDBNull(5) ? null : reader.GetString(5),
                    SpaceCount = reader.GetInt32(6),
                    FileCount = reader.GetInt32(7),
                    StorageBytes = reader.GetInt64(8),
                });
            }
            return list;
        }
    }

    public AdminUserInfo? GetUserInfo(string userId)
    {
        lock (_gate)
            return GetUserInfoLocked(userId);
    }

    /// <summary>管理员创建账号；用户名已存在时返回 null。</summary>
    public UserRecord? CreateUser(string username, string password, bool isAdmin)
    {
        lock (_gate)
        {
            using SqliteCommand check = Command(null, "SELECT id FROM users WHERE username = $u", ("$u", username));
            if (check.ExecuteScalar() is not null)
                return null;
            return CreateUserLocked(username, password, isAdmin);
        }
    }

    private UserRecord CreateUserLocked(string username, string password, bool isAdmin)
    {
        (string hash, string salt) = PasswordHasher.Hash(password);
        string id = Guid.NewGuid().ToString("N");
        string createdAt = DateTimeOffset.UtcNow.ToString("O");
        using SqliteCommand insert = Command(null,
            "INSERT INTO users (id, username, password_hash, password_salt, created_at, is_admin, disabled) VALUES ($id, $u, $h, $s, $c, $a, 0)",
            ("$id", id), ("$u", username), ("$h", hash), ("$s", salt), ("$c", createdAt), ("$a", isAdmin ? 1 : 0));
        insert.ExecuteNonQuery();
        return new UserRecord(id, username, hash, salt, isAdmin, false, createdAt);
    }

    /// <summary>管理员更新账号：禁用 / 启用、设为 / 取消管理员、重置密码。禁用或重置密码会吊销该用户全部令牌。</summary>
    public UserRecord? UpdateUser(string userId, bool? disabled, bool? isAdmin, string? password)
    {
        lock (_gate)
        {
            UserRecord? existing = FindUserByIdLocked(userId);
            if (existing is null)
                return null;
            bool newDisabled = disabled ?? existing.Disabled;
            bool newAdmin = isAdmin ?? existing.IsAdmin;
            string hash = existing.PasswordHash;
            string salt = existing.PasswordSalt;
            if (password is not null)
                (hash, salt) = PasswordHasher.Hash(password);
            using (SqliteCommand update = Command(null,
                "UPDATE users SET disabled = $d, is_admin = $a, password_hash = $h, password_salt = $s WHERE id = $id",
                ("$d", newDisabled ? 1 : 0), ("$a", newAdmin ? 1 : 0), ("$h", hash), ("$s", salt), ("$id", userId)))
            {
                update.ExecuteNonQuery();
            }
            if (newDisabled || password is not null)
            {
                using SqliteCommand revoke = Command(null, "DELETE FROM tokens WHERE user_id = $id", ("$id", userId));
                revoke.ExecuteNonQuery();
            }
            return existing with { Disabled = newDisabled, IsAdmin = newAdmin, PasswordHash = hash, PasswordSalt = salt };
        }
    }

    public bool DeleteUser(string userId)
    {
        lock (_gate)
        {
            using SqliteTransaction tx = _conn.BeginTransaction();
            using (SqliteCommand tokens = Command(tx, "DELETE FROM tokens WHERE user_id = $id", ("$id", userId)))
                tokens.ExecuteNonQuery();
            using (SqliteCommand files = Command(tx,
                "DELETE FROM files WHERE space_id IN (SELECT id FROM spaces WHERE user_id = $id)", ("$id", userId)))
                files.ExecuteNonQuery();
            using (SqliteCommand spaces = Command(tx, "DELETE FROM spaces WHERE user_id = $id", ("$id", userId)))
                spaces.ExecuteNonQuery();
            using (SqliteCommand user = Command(tx, "DELETE FROM users WHERE id = $id", ("$id", userId)))
            {
                if (user.ExecuteNonQuery() == 0)
                {
                    tx.Rollback();
                    return false;
                }
            }
            tx.Commit();
            GcBlobsLocked();
            return true;
        }
    }

    public AdminOverview GetOverview()
    {
        lock (_gate)
        {
            AdminOverview overview = new();
            using (SqliteCommand cmd = Command(null,
                """
                SELECT
                    (SELECT COUNT(*) FROM users),
                    (SELECT COUNT(*) FROM users WHERE disabled = 0),
                    (SELECT COUNT(*) FROM users WHERE is_admin = 1 AND disabled = 0),
                    (SELECT COUNT(*) FROM spaces),
                    (SELECT COUNT(*) FROM files WHERE deleted = 0),
                    (SELECT COALESCE(SUM(size), 0) FROM files WHERE deleted = 0)
                """))
            using (SqliteDataReader reader = cmd.ExecuteReader())
            {
                if (reader.Read())
                {
                    overview.UserCount = reader.GetInt32(0);
                    overview.ActiveUserCount = reader.GetInt32(1);
                    overview.AdminCount = reader.GetInt32(2);
                    overview.SpaceCount = reader.GetInt32(3);
                    overview.FileCount = reader.GetInt32(4);
                    overview.StorageBytes = reader.GetInt64(5);
                }
            }
            try
            {
                foreach (string file in Directory.EnumerateFiles(_blobDir, "*", SearchOption.AllDirectories))
                {
                    if (file.Contains(".tmp-", StringComparison.Ordinal))
                        continue;
                    overview.BlobCount++;
                    overview.BlobBytes += new FileInfo(file).Length;
                }
            }
            catch
            {
                // 统计失败不影响总览其余字段
            }
            return overview;
        }
    }

    public List<AdminSpaceInfo>? ListUserSpaces(string userId)
    {
        lock (_gate)
        {
            if (FindUserByIdLocked(userId) is null)
                return null;
            using SqliteCommand cmd = Command(null,
                """
                SELECT s.id, s.name, s.rev, s.created_at,
                       (SELECT COUNT(*) FROM files f WHERE f.space_id = s.id AND f.deleted = 0),
                       (SELECT COALESCE(SUM(f.size), 0) FROM files f WHERE f.space_id = s.id AND f.deleted = 0),
                       (SELECT MAX(f.updated_at) FROM files f WHERE f.space_id = s.id)
                FROM spaces s
                WHERE s.user_id = $uid
                ORDER BY s.created_at, s.name
                """,
                ("$uid", userId));
            using SqliteDataReader reader = cmd.ExecuteReader();
            var list = new List<AdminSpaceInfo>();
            while (reader.Read())
            {
                list.Add(new AdminSpaceInfo
                {
                    Id = reader.GetString(0),
                    Name = reader.GetString(1),
                    Rev = reader.GetInt64(2),
                    CreatedAt = reader.GetString(3),
                    FileCount = reader.GetInt32(4),
                    StorageBytes = reader.GetInt64(5),
                    UpdatedAt = reader.IsDBNull(6) ? null : reader.GetString(6),
                });
            }
            return list;
        }
    }

    public List<AdminFileInfo>? ListSpaceFiles(string spaceId)
    {
        lock (_gate)
        {
            using (SqliteCommand exists = Command(null, "SELECT 1 FROM spaces WHERE id = $id", ("$id", spaceId)))
            {
                if (exists.ExecuteScalar() is null)
                    return null;
            }
            using SqliteCommand cmd = Command(null,
                "SELECT path, hash, size, mtime_ms, rev, deleted, updated_at FROM files WHERE space_id = $sid ORDER BY deleted, path",
                ("$sid", spaceId));
            using SqliteDataReader reader = cmd.ExecuteReader();
            var list = new List<AdminFileInfo>();
            while (reader.Read())
            {
                list.Add(new AdminFileInfo
                {
                    Path = reader.GetString(0),
                    Hash = reader.GetString(1),
                    Size = reader.GetInt64(2),
                    MtimeMs = reader.GetInt64(3),
                    Rev = reader.GetInt64(4),
                    Deleted = reader.GetInt64(5) != 0,
                    UpdatedAt = reader.GetString(6),
                });
            }
            return list;
        }
    }

    public bool DeleteSpaceAsAdmin(string spaceId)
    {
        lock (_gate)
        {
            using (SqliteCommand files = Command(null, "DELETE FROM files WHERE space_id = $sid", ("$sid", spaceId)))
                files.ExecuteNonQuery();
            using SqliteCommand space = Command(null, "DELETE FROM spaces WHERE id = $sid", ("$sid", spaceId));
            if (space.ExecuteNonQuery() == 0)
                return false;
            GcBlobsLocked();
            return true;
        }
    }

    // ------------------------------------------------------------------ 设置

    public string? GetSetting(string key)
    {
        lock (_gate)
        {
            using SqliteCommand cmd = Command(null, "SELECT value FROM settings WHERE key = $k", ("$k", key));
            return cmd.ExecuteScalar() as string;
        }
    }

    public void SetSetting(string key, string value)
    {
        lock (_gate)
        {
            using SqliteCommand cmd = Command(null,
                "INSERT INTO settings (key, value) VALUES ($k, $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
                ("$k", key), ("$v", value));
            cmd.ExecuteNonQuery();
        }
    }

    public bool GetBoolSetting(string key, bool fallback)
    {
        string? value = GetSetting(key);
        if (value is null)
            return fallback;
        return value is "1" or "true" or "True" or "TRUE";
    }

    private static string EscapeLike(string text) =>
        text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private UserRecord? FindUserByIdLocked(string userId)
    {
        using SqliteCommand cmd = Command(null,
            "SELECT id, username, password_hash, password_salt, is_admin, disabled, created_at, last_login_at FROM users WHERE id = $id",
            ("$id", userId));
        using SqliteDataReader reader = cmd.ExecuteReader();
        return reader.Read()
            ? new UserRecord(
                reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.GetInt64(4) != 0, reader.GetInt64(5) != 0, reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7))
            : null;
    }

    private AdminUserInfo? GetUserInfoLocked(string userId)
    {
        using SqliteCommand cmd = Command(null,
            """
            SELECT u.id, u.username, u.is_admin, u.disabled, u.created_at, u.last_login_at,
                   (SELECT COUNT(*) FROM spaces s WHERE s.user_id = u.id),
                   (SELECT COUNT(*) FROM files f JOIN spaces s ON s.id = f.space_id
                    WHERE s.user_id = u.id AND f.deleted = 0),
                   (SELECT COALESCE(SUM(f.size), 0) FROM files f JOIN spaces s ON s.id = f.space_id
                    WHERE s.user_id = u.id AND f.deleted = 0)
            FROM users u WHERE u.id = $id
            """,
            ("$id", userId));
        using SqliteDataReader reader = cmd.ExecuteReader();
        if (!reader.Read())
            return null;
        return new AdminUserInfo
        {
            Id = reader.GetString(0),
            Username = reader.GetString(1),
            IsAdmin = reader.GetInt64(2) != 0,
            Disabled = reader.GetInt64(3) != 0,
            CreatedAt = reader.GetString(4),
            LastLoginAt = reader.IsDBNull(5) ? null : reader.GetString(5),
            SpaceCount = reader.GetInt32(6),
            FileCount = reader.GetInt32(7),
            StorageBytes = reader.GetInt64(8),
        };
    }

    /// <summary>删除不再被任何未删除文件引用的 blob 内容（删除用户 / 空间后回收磁盘）。</summary>
    private void GcBlobsLocked()
    {
        try
        {
            var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (SqliteCommand cmd = Command(null, "SELECT DISTINCT hash FROM files WHERE deleted = 0"))
            using (SqliteDataReader reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                    referenced.Add(reader.GetString(0));
            }
            // 文本内容表同样只保留仍被引用的版本
            using (SqliteCommand cleanup = Command(null,
                "DELETE FROM text_contents WHERE hash NOT IN (SELECT DISTINCT hash FROM files WHERE deleted = 0)"))
                cleanup.ExecuteNonQuery();
            foreach (string file in Directory.EnumerateFiles(_blobDir, "*", SearchOption.AllDirectories))
            {
                if (file.Contains(".tmp-", StringComparison.Ordinal))
                    continue;
                string name = Path.GetFileName(file);
                if (!referenced.Contains(name))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
        catch
        {
            // 清理失败不影响主流程
        }
    }

    // ------------------------------------------------------------------ 空间

    public List<SpaceInfo> ListSpaces(string userId)
    {
        lock (_gate)
        {
            using SqliteCommand cmd = Command(null,
                """
                SELECT s.id, s.name, s.rev, s.created_at,
                       (SELECT COUNT(*) FROM files f WHERE f.space_id = s.id AND f.deleted = 0)
                FROM spaces s
                WHERE s.user_id = $uid
                ORDER BY s.created_at, s.name
                """,
                ("$uid", userId));
            using SqliteDataReader reader = cmd.ExecuteReader();
            var list = new List<SpaceInfo>();
            while (reader.Read())
            {
                list.Add(new SpaceInfo
                {
                    Id = reader.GetString(0),
                    Name = reader.GetString(1),
                    Rev = reader.GetInt64(2),
                    CreatedAt = reader.GetString(3),
                    FileCount = reader.GetInt32(4),
                });
            }
            return list;
        }
    }

    public SpaceInfo? CreateSpace(string userId, string name)
    {
        name = (name ?? "").Trim();
        if (name.Length is < 1 or > 64 || name.Any(char.IsControl))
            throw new SyncValidationException("空间名称长度需为 1 到 64 个字符，且不能包含控制字符");
        lock (_gate)
        {
            string id = Guid.NewGuid().ToString("N")[..12];
            string createdAt = DateTimeOffset.UtcNow.ToString("O");
            using SqliteCommand cmd = Command(null,
                "INSERT INTO spaces (id, user_id, name, rev, created_at) VALUES ($id, $uid, $n, 0, $c)",
                ("$id", id), ("$uid", userId), ("$n", name), ("$c", createdAt));
            cmd.ExecuteNonQuery();
            return new SpaceInfo { Id = id, Name = name, Rev = 0, FileCount = 0, CreatedAt = createdAt };
        }
    }

    public bool DeleteSpace(string userId, string spaceId)
    {
        lock (_gate)
        {
            using SqliteCommand deleteFiles = Command(null, "DELETE FROM files WHERE space_id = $sid", ("$sid", spaceId));
            deleteFiles.ExecuteNonQuery();
            using SqliteCommand deleteSpace = Command(null, "DELETE FROM spaces WHERE id = $sid AND user_id = $uid", ("$sid", spaceId), ("$uid", userId));
            return deleteSpace.ExecuteNonQuery() > 0;
        }
    }

    // ------------------------------------------------------------------ 同步

    public SyncResponse ProcessSync(string userId, string spaceId, SyncRequest request)
    {
        lock (_gate)
        {
            SpaceRecord? space = FindSpace(userId, spaceId) ?? throw new SpaceNotFoundException();
            if (request.Changes.Count > MaxChangesPerRequest)
                throw new SyncValidationException($"单次同步变更过多（最多 {MaxChangesPerRequest} 个文件）");

            // 先整体校验路径与内容大小，避免处理到一半才失败
            foreach (SyncChange change in request.Changes)
            {
                string? pathError = SyncPath.Validate(change.Path);
                if (pathError is not null)
                    throw new SyncValidationException($"{pathError}：{change.Path}");
                if (!change.Deleted)
                {
                    if (change.ContentBase64 is null)
                        throw new SyncValidationException($"缺少文件内容：{change.Path}");
                    if (change.ContentBase64.Length > (MaxFileSize * 4 / 3) + 16)
                        throw new SyncValidationException($"文件过大：{change.Path}");
                }
            }

            long cursor = Math.Clamp(request.Cursor, 0, space.Rev);
            long rev = space.Rev;
            string now = DateTimeOffset.UtcNow.ToString("O");
            SyncResponse response = new();

            using (SqliteTransaction tx = _conn.BeginTransaction())
            {
                foreach (SyncChange change in request.Changes)
                {
                    string path = change.Path;
                    FileRow? existing = GetFileRow(tx, spaceId, path);

                    if (change.Deleted)
                    {
                        if (existing is null || existing.Deleted)
                            continue;
                        if (existing.Rev <= cursor)
                        {
                            rev++;
                            UpsertFileRow(tx, spaceId, path, existing.Hash, existing.Size, existing.MtimeMs, rev, deleted: true, now);
                            response.AcceptedDeletes.Add(path);
                        }
                        // 否则服务端在客户端游标之后有更新：保留服务端版本，随后的拉取会把它带回客户端
                        continue;
                    }

                    byte[] bytes;
                    try
                    {
                        bytes = Convert.FromBase64String(change.ContentBase64!);
                    }
                    catch (FormatException)
                    {
                        throw new SyncValidationException($"文件内容不是有效的 Base64：{path}");
                    }
                    if (bytes.Length > MaxFileSize)
                        throw new SyncValidationException($"文件过大：{path}");
                    string hash = PasswordHasher.Sha256Hex(bytes);
                    if (!string.IsNullOrEmpty(change.Hash) && !string.Equals(change.Hash, hash, StringComparison.OrdinalIgnoreCase))
                        throw new SyncValidationException($"文件哈希不匹配：{path}");

                    if (existing is null)
                    {
                        WriteBlob(tx, path, hash, bytes);
                        rev++;
                        UpsertFileRow(tx, spaceId, path, hash, bytes.Length, change.MtimeMs, rev, deleted: false, now);
                        response.AcceptedUploads.Add(path);
                        continue;
                    }
                    if (existing.Deleted)
                    {
                        // 服务端已删除但客户端仍有该文件：以客户端为准恢复
                        WriteBlob(tx, path, hash, bytes);
                        rev++;
                        UpsertFileRow(tx, spaceId, path, hash, bytes.Length, change.MtimeMs, rev, deleted: false, now);
                        response.AcceptedUploads.Add(path);
                        continue;
                    }
                    if (string.Equals(existing.Hash, hash, StringComparison.Ordinal))
                    {
                        // 元数据一致但服务端内容可能缺失 / 损坏：用客户端本次上传的内容补回，
                        // 并推进版本让其他设备也能重新拉取到恢复后的内容
                        if (BlobNeedsRepair(tx, path, hash, bytes))
                        {
                            WriteBlob(tx, path, hash, bytes);
                            rev++;
                            UpsertFileRow(tx, spaceId, path, hash, existing.Size, existing.MtimeMs, rev, deleted: false, now);
                            response.AcceptedUploads.Add(path);
                        }
                        continue;
                    }
                    if (existing.Rev <= cursor)
                    {
                        WriteBlob(tx, path, hash, bytes);
                        rev++;
                        UpsertFileRow(tx, spaceId, path, hash, bytes.Length, change.MtimeMs, rev, deleted: false, now);
                        response.AcceptedUploads.Add(path);
                        continue;
                    }

                    // 双方自客户端游标以来都修改了同一文件：保留服务端版本，返回服务端内容供客户端生成冲突副本
                    byte[]? serverBytes = ReadBlob(tx, path, existing.Hash);
                    response.Conflicts.Add(new SyncConflict
                    {
                        Path = path,
                        ServerHash = existing.Hash,
                        ServerSize = existing.Size,
                        ServerMtimeMs = existing.MtimeMs,
                        ServerContentBase64 = serverBytes is null ? null : Convert.ToBase64String(serverBytes),
                    });
                }

                if (rev != space.Rev)
                {
                    using SqliteCommand update = Command(tx, "UPDATE spaces SET rev = $rev WHERE id = $id", ("$rev", rev), ("$id", spaceId));
                    update.ExecuteNonQuery();
                }

                // 拉取游标之后的所有变更（包括本次刚接受的写入与删除）
                var rows = new List<SyncFile>();
                using (SqliteCommand select = Command(tx,
                    "SELECT path, hash, size, mtime_ms, rev, deleted FROM files WHERE space_id = $sid AND rev > $cursor ORDER BY rev, path",
                    ("$sid", spaceId), ("$cursor", cursor)))
                using (SqliteDataReader reader = select.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        rows.Add(new SyncFile
                        {
                            Path = reader.GetString(0),
                            Hash = reader.GetString(1),
                            Size = reader.GetInt64(2),
                            MtimeMs = reader.GetInt64(3),
                            Rev = reader.GetInt64(4),
                            Deleted = reader.GetInt64(5) != 0,
                        });
                    }
                }
                foreach (SyncFile row in rows)
                {
                    if (!row.Deleted)
                    {
                        byte[]? blob = ReadBlob(tx, row.Path, row.Hash);
                        row.ContentBase64 = blob is null ? null : Convert.ToBase64String(blob);
                    }
                    response.Files.Add(row);
                }

                tx.Commit();
            }

            response.Cursor = rev;
            return response;
        }
    }

    private SpaceRecord? FindSpace(string userId, string spaceId)
    {
        using SqliteCommand cmd = Command(null,
            "SELECT id, name, rev, created_at FROM spaces WHERE id = $id AND user_id = $uid",
            ("$id", spaceId), ("$uid", userId));
        using SqliteDataReader reader = cmd.ExecuteReader();
        return reader.Read()
            ? new SpaceRecord(reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetString(3))
            : null;
    }

    private FileRow? GetFileRow(SqliteTransaction tx, string spaceId, string path)
    {
        using SqliteCommand cmd = Command(tx,
            "SELECT hash, size, mtime_ms, rev, deleted FROM files WHERE space_id = $sid AND path = $p",
            ("$sid", spaceId), ("$p", path));
        using SqliteDataReader reader = cmd.ExecuteReader();
        return reader.Read()
            ? new FileRow
            {
                Hash = reader.GetString(0),
                Size = reader.GetInt64(1),
                MtimeMs = reader.GetInt64(2),
                Rev = reader.GetInt64(3),
                Deleted = reader.GetInt64(4) != 0,
            }
            : null;
    }

    private void UpsertFileRow(
        SqliteTransaction tx, string spaceId, string path, string hash, long size, long mtimeMs, long rev, bool deleted, string now)
    {
        using SqliteCommand cmd = Command(tx,
            """
            INSERT INTO files (space_id, path, hash, size, mtime_ms, rev, deleted, updated_at)
            VALUES ($sid, $p, $h, $size, $mtime, $rev, $del, $now)
            ON CONFLICT(space_id, path) DO UPDATE SET
                hash = excluded.hash,
                size = excluded.size,
                mtime_ms = excluded.mtime_ms,
                rev = excluded.rev,
                deleted = excluded.deleted,
                updated_at = excluded.updated_at
            """,
            ("$sid", spaceId), ("$p", path), ("$h", hash), ("$size", size), ("$mtime", mtimeMs),
            ("$rev", rev), ("$del", deleted ? 1 : 0), ("$now", now));
        cmd.ExecuteNonQuery();
    }

    // ------------------------------------------------------------------ Blob

    private string BlobPath(string hash, BlobCategory category) =>
        Path.Combine(_blobDir, BlobCategories.DirectoryName(category), hash[..2], hash);

    private string LegacyBlobPath(string hash) => Path.Combine(_blobDir, hash[..2], hash);

    private static bool BlobMatches(string path, string hash, long expectedSize)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != expectedSize)
                return false;
            byte[] existing = File.ReadAllBytes(path);
            return string.Equals(PasswordHasher.Sha256Hex(existing), hash, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static void WriteBlobFile(string path, byte[] bytes)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        string temp = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            throw;
        }
    }

    /// <summary>
    /// 写入内容：按路径类型分目录存放；文本另外写入 SQLite（与元数据同一事务），形成两份独立副本。
    /// 目标已存在时会校验内容哈希，损坏的旧副本会被重写。
    /// </summary>
    private void WriteBlob(SqliteTransaction tx, string path, string hash, byte[] bytes)
    {
        BlobCategory category = BlobCategories.Classify(path);
        string blobPath = BlobPath(hash, category);
        if (!BlobMatches(blobPath, hash, bytes.Length))
            WriteBlobFile(blobPath, bytes);
        if (category == BlobCategory.Text)
            SaveTextContent(tx, hash, bytes);
    }

    /// <summary>
    /// 读取内容并校验 SHA-256。文本优先读 SQLite 权威副本（缺失时用磁盘镜像自愈），
    /// 其余类型按分类目录 → 其他分类目录 → 旧版根目录顺序查找，绝不返回哈希不匹配的内容。
    /// </summary>
    private byte[]? ReadBlob(SqliteTransaction tx, string path, string hash)
    {
        if (hash.Length < 2)
            return null;
        BlobCategory category = BlobCategories.Classify(path);
        if (category == BlobCategory.Text)
        {
            byte[]? fromDb = ReadTextContent(tx, hash);
            if (fromDb is not null && string.Equals(PasswordHasher.Sha256Hex(fromDb), hash, StringComparison.OrdinalIgnoreCase))
            {
                string textPath = BlobPath(hash, BlobCategory.Text);
                if (!BlobMatches(textPath, hash, fromDb.Length))
                {
                    try { WriteBlobFile(textPath, fromDb); } catch { }
                }
                return fromDb;
            }
            byte[]? fromDisk = ReadBlobFile(category, hash);
            if (fromDisk is not null)
            {
                // 数据库副本缺失或损坏：用校验通过的磁盘副本补回
                SaveTextContent(tx, hash, fromDisk);
                return fromDisk;
            }
            return null;
        }
        return ReadBlobFile(category, hash);
    }

    private byte[]? ReadBlobFile(BlobCategory category, string hash)
    {
        var candidates = new List<string>
        {
            BlobPath(hash, category),
            BlobPath(hash, BlobCategory.Text),
            BlobPath(hash, BlobCategory.Image),
            BlobPath(hash, BlobCategory.Attachment),
            LegacyBlobPath(hash),
        };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string candidate in candidates)
        {
            if (!seen.Add(candidate) || !File.Exists(candidate))
                continue;
            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(candidate);
            }
            catch
            {
                continue;
            }
            if (string.Equals(PasswordHasher.Sha256Hex(bytes), hash, StringComparison.OrdinalIgnoreCase))
                return bytes;
        }
        return null;
    }

    private bool BlobNeedsRepair(SqliteTransaction tx, string path, string hash, byte[] bytes)
    {
        BlobCategory category = BlobCategories.Classify(path);
        if (category == BlobCategory.Text)
        {
            byte[]? db = ReadTextContent(tx, hash);
            if (db is null || !string.Equals(PasswordHasher.Sha256Hex(db), hash, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return !BlobMatches(BlobPath(hash, category), hash, bytes.Length);
    }

    private byte[]? ReadTextContent(SqliteTransaction tx, string hash)
    {
        using SqliteCommand cmd = Command(tx, "SELECT content FROM text_contents WHERE hash = $h", ("$h", hash));
        return cmd.ExecuteScalar() as byte[];
    }

    private void SaveTextContent(SqliteTransaction tx, string hash, byte[] bytes)
    {
        using SqliteCommand cmd = Command(tx,
            """
            INSERT INTO text_contents (hash, content, size, updated_at) VALUES ($h, $c, $s, $now)
            ON CONFLICT(hash) DO UPDATE SET
                content = excluded.content,
                size = excluded.size,
                updated_at = excluded.updated_at
            """,
            ("$h", hash), ("$c", bytes), ("$s", (long)bytes.Length), ("$now", DateTimeOffset.UtcNow.ToString("O")));
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// 把旧版混放在 blobs/&lt;前两位&gt;/&lt;hash&gt; 的内容迁移到分类目录：
    /// 文本同时写入 text_contents；无法校验或无法确定引用的旧文件保持原样，仍可被读取。
    /// </summary>
    private void MigrateLegacyBlobs()
    {
        try
        {
            if (!Directory.Exists(_blobDir))
                return;
            string[] legacyDirs;
            try { legacyDirs = Directory.GetDirectories(_blobDir); }
            catch { return; }
            foreach (string dir in legacyDirs)
            {
                string dirName = Path.GetFileName(dir);
                if (dirName is "text" or "images" or "attachments" || dirName.Length != 2)
                    continue;
                string[] files;
                try { files = Directory.GetFiles(dir); }
                catch { continue; }
                foreach (string legacy in files)
                {
                    if (legacy.Contains(".tmp-", StringComparison.Ordinal))
                        continue;
                    string hash = Path.GetFileName(legacy);
                    if (hash.Length < 2)
                        continue;
                    byte[] bytes;
                    try { bytes = File.ReadAllBytes(legacy); }
                    catch { continue; }
                    if (!string.Equals(PasswordHasher.Sha256Hex(bytes), hash, StringComparison.OrdinalIgnoreCase))
                        continue; // 损坏的旧文件不迁移，避免把坏内容写进新存储

                    string? refPath = FindAnyPathForHash(hash);
                    BlobCategory category = refPath is null ? BlobCategory.Attachment : BlobCategories.Classify(refPath);
                    string target = BlobPath(hash, category);
                    try
                    {
                        if (!BlobMatches(target, hash, bytes.Length))
                            WriteBlobFile(target, bytes);
                    }
                    catch
                    {
                        continue; // 目标写入失败时保留旧文件
                    }
                    if (category == BlobCategory.Text)
                    {
                        using SqliteTransaction tx = _conn.BeginTransaction();
                        SaveTextContent(tx, hash, bytes);
                        tx.Commit();
                    }
                    try { File.Delete(legacy); } catch { }
                }
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(dir).Any())
                        Directory.Delete(dir);
                }
                catch
                {
                    // 目录清理失败不影响使用
                }
            }
        }
        catch
        {
            // 迁移失败不影响启动，旧版 blob 仍可被 ReadBlob 回退读取
        }
    }

    private string? FindAnyPathForHash(string hash)
    {
        using SqliteCommand cmd = Command(null,
            "SELECT path FROM files WHERE hash = $h ORDER BY deleted, rev DESC LIMIT 1", ("$h", hash));
        return cmd.ExecuteScalar() as string;
    }

    // ------------------------------------------------------------------ SQL 辅助

    private SqliteCommand Command(SqliteTransaction? tx, string sql, params (string Name, object? Value)[] args)
    {
        SqliteCommand cmd = _conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach ((string name, object? value) in args)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    private void Exec(string sql)
    {
        using SqliteCommand cmd = _conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _conn.Dispose();
        }
    }
}
