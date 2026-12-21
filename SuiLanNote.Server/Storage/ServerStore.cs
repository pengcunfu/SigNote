using Microsoft.Data.Sqlite;
using SuiLanNote.Server.Security;
using SuiLanNote.Server.Sync;

namespace SuiLanNote.Server.Storage;

public sealed record UserRecord(string Id, string Username, string PasswordHash, string PasswordSalt);

public sealed record SpaceRecord(string Id, string Name, long Rev, string CreatedAt);

/// <summary>
/// 服务端存储：SQLite 保存账号、令牌、同步空间与文件元数据，文件内容按 SHA-256 存于 blobs 目录。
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
        string dbPath = Path.Combine(DataDirectory, "suilannote-server.db");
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
                created_at TEXT NOT NULL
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
            """);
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
            if (!(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.'))
                return "用户名只能包含字母、数字、下划线、短横线和点";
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

    /// <summary>注册账号；用户名已存在时返回 null。</summary>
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
            using (SqliteCommand insert = Command(null,
                "INSERT INTO users (id, username, password_hash, password_salt, created_at) VALUES ($id, $u, $h, $s, $c)",
                ("$id", id), ("$u", username), ("$h", hash), ("$s", salt), ("$c", DateTimeOffset.UtcNow.ToString("O"))))
            {
                insert.ExecuteNonQuery();
            }
            return new UserRecord(id, username, hash, salt);
        }
    }

    public UserRecord? Authenticate(string username, string password)
    {
        lock (_gate)
        {
            using SqliteCommand cmd = Command(null,
                "SELECT id, username, password_hash, password_salt FROM users WHERE username = $u",
                ("$u", username));
            using SqliteDataReader reader = cmd.ExecuteReader();
            if (!reader.Read())
                return null;
            var user = new UserRecord(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3));
            return PasswordHasher.Verify(password, user.PasswordHash, user.PasswordSalt) ? user : null;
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
                SELECT u.id, u.username, u.password_hash, u.password_salt, t.expires_at
                FROM tokens t JOIN users u ON u.id = t.user_id
                WHERE t.token_hash = $h
                """,
                ("$h", tokenHash));
            using SqliteDataReader reader = cmd.ExecuteReader();
            if (!reader.Read())
                return null;
            if (!DateTimeOffset.TryParse(reader.GetString(4), out DateTimeOffset expires) || expires <= DateTimeOffset.UtcNow)
                return null;
            return new UserRecord(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3));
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
                        WriteBlob(hash, bytes);
                        rev++;
                        UpsertFileRow(tx, spaceId, path, hash, bytes.Length, change.MtimeMs, rev, deleted: false, now);
                        response.AcceptedUploads.Add(path);
                        continue;
                    }
                    if (existing.Deleted)
                    {
                        // 服务端已删除但客户端仍有该文件：以客户端为准恢复
                        WriteBlob(hash, bytes);
                        rev++;
                        UpsertFileRow(tx, spaceId, path, hash, bytes.Length, change.MtimeMs, rev, deleted: false, now);
                        response.AcceptedUploads.Add(path);
                        continue;
                    }
                    if (string.Equals(existing.Hash, hash, StringComparison.Ordinal))
                        continue;
                    if (existing.Rev <= cursor)
                    {
                        WriteBlob(hash, bytes);
                        rev++;
                        UpsertFileRow(tx, spaceId, path, hash, bytes.Length, change.MtimeMs, rev, deleted: false, now);
                        response.AcceptedUploads.Add(path);
                        continue;
                    }

                    // 双方自客户端游标以来都修改了同一文件：保留服务端版本，返回服务端内容供客户端生成冲突副本
                    byte[]? serverBytes = ReadBlob(existing.Hash);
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
                        byte[]? blob = ReadBlob(row.Hash);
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

    private string BlobPath(string hash) => Path.Combine(_blobDir, hash[..2], hash);

    private void WriteBlob(string hash, byte[] bytes)
    {
        string path = BlobPath(hash);
        if (File.Exists(path))
            return;
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        string temp = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
    }

    private byte[]? ReadBlob(string hash)
    {
        if (hash.Length < 2)
            return null;
        string path = BlobPath(hash);
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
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
