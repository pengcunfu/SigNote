using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using SigNote.Core.Sync.Models;
using SigNote.Core.Sync.Services;
using SigNote.Server;
using SigNote.Server.Security;
using SigNote.Server.Storage;
using SigNote.Server.Sync;

namespace SigNote.Tests;

public class SyncPathTests
{
    [Theory]
    [InlineData("a.md")]
    [InlineData("笔记/读书清单.md")]
    [InlineData("assets/img-1.png")]
    public void Validate_AcceptsRelativePaths(string path)
    {
        Assert.Null(SyncPath.Validate(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/etc/passwd")]
    [InlineData("a/")]
    [InlineData("../a.md")]
    [InlineData("a/../../b.md")]
    [InlineData("a\\b.md")]
    [InlineData(".git/config")]
    [InlineData("a/.hidden")]
    [InlineData("CON")]
    [InlineData("a/b:c.md")]
    public void Validate_RejectsUnsafePaths(string path)
    {
        Assert.NotNull(SyncPath.Validate(path));
    }
}

public class PasswordHasherTests
{
    [Fact]
    public void Hash_AndVerify_RoundTrip()
    {
        (string hash, string salt) = PasswordHasher.Hash("secret123");
        Assert.True(PasswordHasher.Verify("secret123", hash, salt));
        Assert.False(PasswordHasher.Verify("wrong", hash, salt));
    }
}

public class ServerStoreSyncTests : IDisposable
{
    private readonly TempWorkspace _dir = new();
    private readonly ServerStore _store;
    private readonly UserRecord _user;
    private readonly SpaceInfo _space;

    public ServerStoreSyncTests()
    {
        _store = new ServerStore(Path.Combine(_dir.Root, "server-data"));
        _user = _store.Register("alice", "secret123")!;
        _space = _store.CreateSpace(_user.Id, "notes")!;
    }

    public void Dispose()
    {
        _store.Dispose();
        _dir.Dispose();
    }

    private static SyncChange Upload(string path, string content, string? hashOverride = null)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        return new SyncChange
        {
            Path = path,
            Hash = hashOverride ?? PasswordHasher.Sha256Hex(bytes),
            ContentBase64 = Convert.ToBase64String(bytes),
            MtimeMs = 1000,
        };
    }

    [Fact]
    public void ProcessSync_UploadsAndReturnsChangesAfterCursor()
    {
        SyncResponse first = _store.ProcessSync(_user.Id, _space.Id, new SyncRequest
        {
            Cursor = 0,
            Changes = [Upload("a.md", "hello")],
        });

        Assert.Equal(1, first.Cursor);
        Assert.Contains("a.md", first.AcceptedUploads);
        SyncFile file = Assert.Single(first.Files);
        Assert.Equal("a.md", file.Path);
        Assert.Equal("hello", Encoding.UTF8.GetString(Convert.FromBase64String(file.ContentBase64!)));

        // 同一游标再拉一次仍能拿到变更；游标推进后为空
        SyncResponse sameCursor = _store.ProcessSync(_user.Id, _space.Id, new SyncRequest { Cursor = 0 });
        Assert.Single(sameCursor.Files);
        SyncResponse advanced = _store.ProcessSync(_user.Id, _space.Id, new SyncRequest { Cursor = 1 });
        Assert.Empty(advanced.Files);
    }

    [Fact]
    public void ProcessSync_ConcurrentEdit_KeepsServerVersionAndReportsConflict()
    {
        _store.ProcessSync(_user.Id, _space.Id, new SyncRequest { Cursor = 0, Changes = [Upload("a.md", "v1")] });
        // 另一个客户端在游标 1 之后改成了 v2
        _store.ProcessSync(_user.Id, _space.Id, new SyncRequest { Cursor = 1, Changes = [Upload("a.md", "v2")] });

        // 拿着旧游标 1 的客户端又提交了 v3
        SyncResponse response = _store.ProcessSync(_user.Id, _space.Id, new SyncRequest
        {
            Cursor = 1,
            Changes = [Upload("a.md", "v3")],
        });

        SyncConflict conflict = Assert.Single(response.Conflicts);
        Assert.Equal("a.md", conflict.Path);
        Assert.Equal("v2", Encoding.UTF8.GetString(Convert.FromBase64String(conflict.ServerContentBase64!)));
        Assert.Empty(response.AcceptedUploads);

        // 服务端保持 v2
        SyncResponse pull = _store.ProcessSync(_user.Id, _space.Id, new SyncRequest { Cursor = 1 });
        SyncFile file = Assert.Single(pull.Files);
        Assert.Equal("v2", Encoding.UTF8.GetString(Convert.FromBase64String(file.ContentBase64!)));
    }

    [Fact]
    public void ProcessSync_DeletePropagates()
    {
        _store.ProcessSync(_user.Id, _space.Id, new SyncRequest { Cursor = 0, Changes = [Upload("a.md", "hello")] });

        SyncResponse deleted = _store.ProcessSync(_user.Id, _space.Id, new SyncRequest
        {
            Cursor = 1,
            Changes = [new SyncChange { Path = "a.md", Deleted = true }],
        });
        Assert.Contains("a.md", deleted.AcceptedDeletes);
        Assert.True(Assert.Single(deleted.Files).Deleted);
    }

    [Fact]
    public void ProcessSync_RejectsInvalidPathAndHashMismatch()
    {
        Assert.Throws<SyncValidationException>(() => _store.ProcessSync(_user.Id, _space.Id, new SyncRequest
        {
            Changes = [Upload("../evil.md", "x")],
        }));
        Assert.Throws<SyncValidationException>(() => _store.ProcessSync(_user.Id, _space.Id, new SyncRequest
        {
            Changes = [Upload("a.md", "x", hashOverride: new string('0', 64))],
        }));
    }

    [Fact]
    public void ProcessSync_ReuploadRepairsMissingBlob()
    {
        const string content = "# 需要修复的文本";
        _store.ProcessSync(_user.Id, _space.Id, new SyncRequest { Cursor = 0, Changes = [Upload("a.md", content)] });
        string hash = HashOf(content);
        string blobFile = Path.Combine(BlobRoot, "text", hash[..2], hash);
        File.Delete(blobFile);
        using (var conn = new SqliteConnection($"Data Source={DataDb}"))
        {
            conn.Open();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM text_contents";
            cmd.ExecuteNonQuery();
        }

        // 客户端重新上传相同内容（例如本地清单丢失后重建）：服务端应补回缺失的 blob
        _store.ProcessSync(_user.Id, _space.Id, new SyncRequest { Cursor = 1, Changes = [Upload("a.md", content)] });
        Assert.True(File.Exists(blobFile));

        SyncResponse pull = _store.ProcessSync(_user.Id, _space.Id, new SyncRequest { Cursor = 0 });
        SyncFile file = Assert.Single(pull.Files);
        Assert.Equal(content, Encoding.UTF8.GetString(Convert.FromBase64String(file.ContentBase64!)));
    }

    [Fact]
    public void ProcessSync_RejectsOtherUsersSpace()
    {
        UserRecord bob = _store.Register("bob", "secret123")!;
        Assert.Throws<SpaceNotFoundException>(() =>
            _store.ProcessSync(bob.Id, _space.Id, new SyncRequest()));
    }

    private string BlobRoot => Path.Combine(_dir.Root, "server-data", "blobs");

    private string DataDb => Path.Combine(_dir.Root, "server-data", "signote-server.db");

    private static string HashOf(string content) =>
        PasswordHasher.Sha256Hex(Encoding.UTF8.GetBytes(content));

    [Fact]
    public void ProcessSync_StoresTextImagesAndAttachmentsSeparately()
    {
        const string text = "# 笔记内容";
        const string image = "fake-png-bytes";
        const string attachment = "fake-pdf-bytes";
        SyncResponse response = _store.ProcessSync(_user.Id, _space.Id, new SyncRequest
        {
            Cursor = 0,
            Changes =
            [
                Upload("notes/a.md", text),
                Upload("assets/p.png", image),
                Upload("files/doc.pdf", attachment),
            ],
        });
        Assert.Equal(3, response.AcceptedUploads.Count);

        string textHash = HashOf(text);
        string imageHash = HashOf(image);
        string attachmentHash = HashOf(attachment);
        Assert.True(File.Exists(Path.Combine(BlobRoot, "text", textHash[..2], textHash)));
        Assert.True(File.Exists(Path.Combine(BlobRoot, "images", imageHash[..2], imageHash)));
        Assert.True(File.Exists(Path.Combine(BlobRoot, "attachments", attachmentHash[..2], attachmentHash)));
        Assert.False(File.Exists(Path.Combine(BlobRoot, textHash[..2], textHash)));
        Assert.False(File.Exists(Path.Combine(BlobRoot, imageHash[..2], imageHash)));
        Assert.False(File.Exists(Path.Combine(BlobRoot, attachmentHash[..2], attachmentHash)));

        SyncResponse pull = _store.ProcessSync(_user.Id, _space.Id, new SyncRequest { Cursor = 0 });
        var byPath = pull.Files.ToDictionary(f => f.Path);
        Assert.Equal(text, Encoding.UTF8.GetString(Convert.FromBase64String(byPath["notes/a.md"].ContentBase64!)));
        Assert.Equal(image, Encoding.UTF8.GetString(Convert.FromBase64String(byPath["assets/p.png"].ContentBase64!)));
        Assert.Equal(attachment, Encoding.UTF8.GetString(Convert.FromBase64String(byPath["files/doc.pdf"].ContentBase64!)));
    }

    [Fact]
    public void ProcessSync_TextSurvivesBlobFileLoss()
    {
        const string content = "# 绝不能丢的文本";
        _store.ProcessSync(_user.Id, _space.Id, new SyncRequest { Cursor = 0, Changes = [Upload("a.md", content)] });

        string hash = HashOf(content);
        string blobFile = Path.Combine(BlobRoot, "text", hash[..2], hash);
        Assert.True(File.Exists(blobFile));
        File.Delete(blobFile);

        SyncResponse pull = _store.ProcessSync(_user.Id, _space.Id, new SyncRequest { Cursor = 0 });
        SyncFile file = Assert.Single(pull.Files);
        Assert.Equal(content, Encoding.UTF8.GetString(Convert.FromBase64String(file.ContentBase64!)));
        Assert.True(File.Exists(blobFile)); // 从 SQLite 副本自动补回磁盘镜像
    }

    [Fact]
    public void ProcessSync_TextSurvivesDatabaseCopyLoss()
    {
        const string content = "# 磁盘镜像兜底";
        _store.ProcessSync(_user.Id, _space.Id, new SyncRequest { Cursor = 0, Changes = [Upload("a.md", content)] });

        using (var conn = new SqliteConnection($"Data Source={DataDb}"))
        {
            conn.Open();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM text_contents";
            cmd.ExecuteNonQuery();
        }

        SyncResponse pull = _store.ProcessSync(_user.Id, _space.Id, new SyncRequest { Cursor = 0 });
        SyncFile file = Assert.Single(pull.Files);
        Assert.Equal(content, Encoding.UTF8.GetString(Convert.FromBase64String(file.ContentBase64!)));
    }

    [Fact]
    public void ProcessSync_ReadsCorruptBlobAsMissingInsteadOfReturningGarbage()
    {
        const string content = "# 完整内容";
        _store.ProcessSync(_user.Id, _space.Id, new SyncRequest { Cursor = 0, Changes = [Upload("a.md", content)] });
        string hash = HashOf(content);
        string blobFile = Path.Combine(BlobRoot, "text", hash[..2], hash);
        File.WriteAllText(blobFile, "corrupted");

        using (var conn = new SqliteConnection($"Data Source={DataDb}"))
        {
            conn.Open();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM text_contents";
            cmd.ExecuteNonQuery();
        }

        // SQLite 副本和磁盘镜像都损坏 / 缺失时宁可返回缺失，也不能把坏内容当正常数据下发
        SyncResponse pull = _store.ProcessSync(_user.Id, _space.Id, new SyncRequest { Cursor = 0 });
        SyncFile file = Assert.Single(pull.Files);
        Assert.Null(file.ContentBase64);
    }

    [Fact]
    public void ServerStore_MigratesLegacyBlobsIntoCategories()
    {
        string dataDir = Path.Combine(_dir.Root, "legacy-data");
        const string text = "# 旧版文本";
        const string image = "old-image";
        string textHash = HashOf(text);
        string imageHash = HashOf(image);
        string userId;
        string spaceId;

        using (var legacyStore = new ServerStore(dataDir))
        {
            UserRecord user = legacyStore.Register("legacy", "secret123")!;
            SpaceInfo space = legacyStore.CreateSpace(user.Id, "old")!;
            userId = user.Id;
            spaceId = space.Id;
            string blobs = Path.Combine(dataDir, "blobs");
            foreach ((string path, string content, string hash) in new[]
                     {
                         ("a.md", text, textHash),
                         ("p.png", image, imageHash),
                     })
            {
                string legacy = Path.Combine(blobs, hash[..2], hash);
                Directory.CreateDirectory(Path.GetDirectoryName(legacy)!);
                File.WriteAllText(legacy, content);
                using SqliteConnection conn = new($"Data Source={Path.Combine(dataDir, "signote-server.db")}");
                conn.Open();
                using SqliteCommand insert = conn.CreateCommand();
                insert.CommandText =
                    "INSERT INTO files (space_id, path, hash, size, mtime_ms, rev, deleted, updated_at) VALUES ($sid, $p, $h, $size, 0, 1, 0, 'x')";
                insert.Parameters.AddWithValue("$sid", spaceId);
                insert.Parameters.AddWithValue("$p", path);
                insert.Parameters.AddWithValue("$h", hash);
                insert.Parameters.AddWithValue("$size", Encoding.UTF8.GetByteCount(content));
                insert.ExecuteNonQuery();
                using SqliteCommand update = conn.CreateCommand();
                update.CommandText = "UPDATE spaces SET rev = 1 WHERE id = $id";
                update.Parameters.AddWithValue("$id", spaceId);
                update.ExecuteNonQuery();
            }
        }

        // 重新打开存储时自动迁移旧版 blob 到分类目录
        using var reopened = new ServerStore(dataDir);
        string blobsRoot = Path.Combine(dataDir, "blobs");
        Assert.True(File.Exists(Path.Combine(blobsRoot, "text", textHash[..2], textHash)));
        Assert.True(File.Exists(Path.Combine(blobsRoot, "images", imageHash[..2], imageHash)));
        Assert.False(File.Exists(Path.Combine(blobsRoot, textHash[..2], textHash)));
        Assert.False(File.Exists(Path.Combine(blobsRoot, imageHash[..2], imageHash)));

        SyncResponse pull = reopened.ProcessSync(userId, spaceId, new SyncRequest { Cursor = 0 });
        var byPath = pull.Files.ToDictionary(f => f.Path);
        Assert.Equal(text, Encoding.UTF8.GetString(Convert.FromBase64String(byPath["a.md"].ContentBase64!)));
        Assert.Equal(image, Encoding.UTF8.GetString(Convert.FromBase64String(byPath["p.png"].ContentBase64!)));
    }
}

public class SyncEndToEndTests : IAsyncLifetime
{
    private readonly TempWorkspace _root = new();
    private ServerStore _store = null!;
    private WebApplication _app = null!;
    private string _url = null!;

    private string ServerData => Path.Combine(_root.Root, "server-data");
    private string DirA => Path.Combine(_root.Root, "ws-a");
    private string DirB => Path.Combine(_root.Root, "ws-b");

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(DirA);
        Directory.CreateDirectory(DirB);
        _store = new ServerStore(ServerData);
        _app = ServerApp.Build([], _store, "http://127.0.0.1:0", new ServerOptions { AllowRegistration = true });
        await _app.StartAsync();
        _url = _app.Urls.First();
    }

    public async Task DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        _store.Dispose();
        _root.Dispose();
    }

    private SyncService NewClient(string name) =>
        new(new SyncConfigStore(Path.Combine(_root.Root, $"{name}.json")), new SyncClient());

    [Fact]
    public async Task EnsureAutoBackup_CreatesSpaceAndBinds()
    {
        using SyncService client = NewClient("auto");
        await client.RegisterAsync(_url, "alice", "secret123");
        await client.EnsureAutoBackupAsync("ws-auto", DirA, "我的文件夹");

        SyncStatus status = client.GetStatus("ws-auto");
        Assert.True(status.Bound);
        Assert.Equal("我的文件夹", status.SpaceName);
        List<SyncSpaceInfo> spaces = await client.ListSpacesAsync();
        Assert.Single(spaces);
        Assert.Equal("我的文件夹", spaces[0].Name);
    }

    [Fact]
    public async Task EnsureAutoBackup_OnNewDeviceBindsExistingSpaceAndDownloads()
    {
        using SyncService deviceA = NewClient("device-a");
        await deviceA.RegisterAsync(_url, "alice", "secret123");
        SyncSpaceInfo space = await deviceA.CreateSpaceAsync("我的笔记");
        deviceA.BindSpace("ws-a", space);
        await File.WriteAllTextAsync(Path.Combine(DirA, "a.md"), "from device A");
        await deviceA.SyncNowAsync("ws-a", DirA);

        // 新设备登录同一账号并打开同名工作区：自动绑定已有空间而不是新建，并拉取云端文件
        using SyncService deviceB = NewClient("device-b");
        await deviceB.LoginAsync(_url, "alice", "secret123");
        await deviceB.EnsureAutoBackupAsync("ws-b", DirB, "我的笔记");
        SyncStatus status = deviceB.GetStatus("ws-b");
        Assert.True(status.Bound);
        Assert.Equal(space.Id, status.SpaceId);
        Assert.Single(await deviceB.ListSpacesAsync());

        await deviceB.SyncNowAsync("ws-b", DirB);
        Assert.Equal("from device A", await File.ReadAllTextAsync(Path.Combine(DirB, "a.md")));
    }

    [Fact]
    public async Task EnsureAutoBackup_NewWorkspaceCreatesOwnSpaceWithoutPullingOtherWorkspaceFiles()
    {
        using SyncService client = NewClient("auto-multi");
        await client.RegisterAsync(_url, "alice", "secret123");

        SyncSpaceInfo existing = await client.CreateSpaceAsync("已有工作区");
        client.BindSpace("ws-old", existing);
        await File.WriteAllTextAsync(Path.Combine(DirA, "old.md"), "old data");
        await client.SyncNowAsync("ws-old", DirA);

        // 新建空工作区时，即使云端只有一个空间，也不能复用其他工作区的空间并拉取旧文件
        await client.EnsureAutoBackupAsync("ws-new", DirB, "新建工作区");
        SyncStatus status = client.GetStatus("ws-new");
        Assert.True(status.Bound);
        Assert.NotEqual(existing.Id, status.SpaceId);
        Assert.Equal("新建工作区", status.SpaceName);
        List<SyncSpaceInfo> spaces = await client.ListSpacesAsync();
        Assert.Equal(2, spaces.Count);

        SyncSummary summary = await client.SyncNowAsync("ws-new", DirB);
        Assert.Equal(0, summary.Downloaded);
        Assert.False(File.Exists(Path.Combine(DirB, "old.md")));
    }

    [Fact]
    public async Task TwoWorkspaces_SyncConflictAndDelete()
    {
        using SyncService clientA = NewClient("client-a");
        using SyncService clientB = NewClient("client-b");

        SyncAuthResult registered = await clientA.RegisterAsync(_url, "alice", "secret123");
        Assert.Equal("alice", registered.Username);

        SyncSpaceInfo space = await clientA.CreateSpaceAsync("notes");
        clientA.BindSpace("ws-a", space);

        SyncAuthResult loggedIn = await clientB.LoginAsync(_url, "alice", "secret123");
        SyncSpaceInfo? sameSpace = loggedIn.Spaces.FirstOrDefault(s => s.Id == space.Id);
        Assert.NotNull(sameSpace);
        clientB.BindSpace("ws-b", sameSpace!);

        await File.WriteAllTextAsync(Path.Combine(DirA, "a.md"), "hello");
        Directory.CreateDirectory(Path.Combine(DirA, "sub"));
        await File.WriteAllTextAsync(Path.Combine(DirA, "sub", "b.md"), "world");

        SyncSummary uploadA = await clientA.SyncNowAsync("ws-a", DirA);
        Assert.Equal(2, uploadA.Uploaded);

        SyncSummary downloadB = await clientB.SyncNowAsync("ws-b", DirB);
        Assert.Equal(2, downloadB.Downloaded);
        Assert.Equal("hello", await File.ReadAllTextAsync(Path.Combine(DirB, "a.md")));
        Assert.Equal("world", await File.ReadAllTextAsync(Path.Combine(DirB, "sub", "b.md")));

        // B 修改后上传，A 拉取
        await File.WriteAllTextAsync(Path.Combine(DirB, "a.md"), "from B");
        Assert.Equal(1, (await clientB.SyncNowAsync("ws-b", DirB)).Uploaded);
        SyncSummary pullA = await clientA.SyncNowAsync("ws-a", DirA);
        Assert.Equal(1, pullA.Downloaded);
        Assert.Equal("from B", await File.ReadAllTextAsync(Path.Combine(DirA, "a.md")));

        // 双方同时修改 a.md：A 先上传，B 冲突时保留本地副本并采用服务端版本
        await File.WriteAllTextAsync(Path.Combine(DirA, "a.md"), "from A");
        await File.WriteAllTextAsync(Path.Combine(DirB, "a.md"), "from B2");
        await clientA.SyncNowAsync("ws-a", DirA);
        SyncSummary conflictB = await clientB.SyncNowAsync("ws-b", DirB);
        Assert.Equal(1, conflictB.Conflicts);
        string conflictCopy = Assert.Single(conflictB.ConflictFiles);
        Assert.Equal("from B2", await File.ReadAllTextAsync(Path.Combine(DirB, conflictCopy)));
        Assert.Equal("from A", await File.ReadAllTextAsync(Path.Combine(DirB, "a.md")));

        // 冲突副本在下一轮同步中上传，A 拉取后也能看到
        SyncSummary pullA2 = await clientA.SyncNowAsync("ws-a", DirA);
        Assert.Equal(1, pullA2.Downloaded);
        Assert.Equal("from B2", await File.ReadAllTextAsync(Path.Combine(DirA, conflictCopy)));

        // A 删除 sub/b.md，B 同步后本地删除
        File.Delete(Path.Combine(DirA, "sub", "b.md"));
        SyncSummary deleteA = await clientA.SyncNowAsync("ws-a", DirA);
        Assert.Equal(1, deleteA.DeletedRemote);
        SyncSummary deleteB = await clientB.SyncNowAsync("ws-b", DirB);
        Assert.Equal(1, deleteB.DeletedLocal);
        Assert.False(File.Exists(Path.Combine(DirB, "sub", "b.md")));

        // 再同步一次应无事可做
        SyncSummary idleA = await clientA.SyncNowAsync("ws-a", DirA);
        SyncSummary idleB = await clientB.SyncNowAsync("ws-b", DirB);
        Assert.Equal(0, idleA.Uploaded + idleA.Downloaded + idleA.DeletedLocal + idleA.DeletedRemote);
        Assert.Equal(0, idleB.Uploaded + idleB.Downloaded + idleB.DeletedLocal + idleB.DeletedRemote);
    }

    [Fact]
    public async Task Sync_MissingWorkspaceDoesNotDeleteCloudFiles()
    {
        using SyncService clientA = NewClient("offline-a");
        using SyncService clientB = NewClient("offline-b");
        await clientA.RegisterAsync(_url, "alice", "secret123");
        SyncSpaceInfo space = await clientA.CreateSpaceAsync("offline");
        clientA.BindSpace("ws-a", space);
        await clientB.LoginAsync(_url, "alice", "secret123");
        clientB.BindSpace("ws-b", space);

        await File.WriteAllTextAsync(Path.Combine(DirA, "a.md"), "precious");
        await clientA.SyncNowAsync("ws-a", DirA);
        await clientB.SyncNowAsync("ws-b", DirB);
        Assert.Equal("precious", await File.ReadAllTextAsync(Path.Combine(DirB, "a.md")));

        // 工作区目录暂时不可访问（外接盘未挂载 / 路径失效）：同步必须失败，不能把云端文件全删掉
        string offline = DirA + "-offline";
        Directory.Move(DirA, offline);
        try
        {
            SyncApiException error = await Assert.ThrowsAsync<SyncApiException>(() => clientA.SyncNowAsync("ws-a", DirA));
            Assert.Equal("workspace_missing", error.Code);

            await clientB.SyncNowAsync("ws-b", DirB);
            Assert.True(File.Exists(Path.Combine(DirB, "a.md")));
            Assert.Equal("precious", await File.ReadAllTextAsync(Path.Combine(DirB, "a.md")));
        }
        finally
        {
            Directory.Move(offline, DirA);
        }

        // 恢复后本地文件仍在，再次同步不产生删除
        SyncSummary afterRecover = await clientA.SyncNowAsync("ws-a", DirA);
        Assert.Equal(0, afterRecover.DeletedRemote);
        Assert.Equal(0, afterRecover.DeletedLocal);
        await clientB.SyncNowAsync("ws-b", DirB);
        Assert.Equal("precious", await File.ReadAllTextAsync(Path.Combine(DirB, "a.md")));
    }

    [Fact]
    public async Task Sync_OversizedLocalFileIsNotDeletedFromCloudOrLocal()
    {
        using SyncService clientA = NewClient("big-a");
        using SyncService clientB = NewClient("big-b");
        await clientA.RegisterAsync(_url, "alice", "secret123");
        SyncSpaceInfo space = await clientA.CreateSpaceAsync("big");
        clientA.BindSpace("ws-a", space);
        await clientB.LoginAsync(_url, "alice", "secret123");
        clientB.BindSpace("ws-b", space);

        string fileA = Path.Combine(DirA, "a.md");
        await File.WriteAllTextAsync(fileA, "small version");
        await clientA.SyncNowAsync("ws-a", DirA);
        await clientB.SyncNowAsync("ws-b", DirB);
        Assert.Equal("small version", await File.ReadAllTextAsync(Path.Combine(DirB, "a.md")));

        // 本地文件变成超过 8 MB 被扫描跳过：不能当成删除同步到云端，也不能被云端删除记录删掉本地文件
        byte[] large = new byte[9 * 1024 * 1024];
        await File.WriteAllBytesAsync(fileA, large);
        SyncSummary summaryA = await clientA.SyncNowAsync("ws-a", DirA);
        Assert.Equal(0, summaryA.DeletedRemote);
        Assert.True(File.Exists(fileA));

        await clientB.SyncNowAsync("ws-b", DirB);
        Assert.True(File.Exists(Path.Combine(DirB, "a.md")));
        Assert.Equal("small version", await File.ReadAllTextAsync(Path.Combine(DirB, "a.md")));

        // A 再同步也不会删本地大文件
        await clientA.SyncNowAsync("ws-a", DirA);
        Assert.True(File.Exists(fileA));
        Assert.Equal(large.Length, new FileInfo(fileA).Length);
    }

    [Fact]
    public async Task Sync_InvalidLongPathDoesNotBlockOtherFiles()
    {
        using SyncService clientA = NewClient("long-a");
        using SyncService clientB = NewClient("long-b");
        await clientA.RegisterAsync(_url, "alice", "secret123");
        SyncSpaceInfo space = await clientA.CreateSpaceAsync("long");
        clientA.BindSpace("ws-a", space);
        await clientB.LoginAsync(_url, "alice", "secret123");
        clientB.BindSpace("ws-b", space);

        string longName = new string('n', 130) + ".md";
        string longFileA = Path.Combine(DirA, longName);
        await File.WriteAllTextAsync(longFileA, "long name");
        await File.WriteAllTextAsync(Path.Combine(DirA, "normal.md"), "normal");

        SyncSummary summaryA = await clientA.SyncNowAsync("ws-a", DirA);
        Assert.Equal(1, summaryA.Uploaded);
        Assert.True(File.Exists(longFileA));

        await clientB.SyncNowAsync("ws-b", DirB);
        Assert.Equal("normal", await File.ReadAllTextAsync(Path.Combine(DirB, "normal.md")));
        Assert.False(File.Exists(Path.Combine(DirB, longName)));

        // 再次同步不报错，也不删除本地超长文件名文件
        SyncSummary again = await clientA.SyncNowAsync("ws-a", DirA);
        Assert.Equal(0, again.DeletedRemote);
        Assert.True(File.Exists(longFileA));
    }

    [Fact]
    public async Task Sync_ConflictKeepsLocalFileWhenOverwriteFails()
    {
        using SyncService clientA = NewClient("ro-a");
        using SyncService clientB = NewClient("ro-b");
        await clientA.RegisterAsync(_url, "alice", "secret123");
        SyncSpaceInfo space = await clientA.CreateSpaceAsync("ro");
        clientA.BindSpace("ws-a", space);
        await clientB.LoginAsync(_url, "alice", "secret123");
        clientB.BindSpace("ws-b", space);

        string fileA = Path.Combine(DirA, "a.md");
        string fileB = Path.Combine(DirB, "a.md");
        await File.WriteAllTextAsync(fileA, "v1");
        await clientA.SyncNowAsync("ws-a", DirA);
        await clientB.SyncNowAsync("ws-b", DirB);

        await File.WriteAllTextAsync(fileA, "from A");
        await clientA.SyncNowAsync("ws-a", DirA);
        await File.WriteAllTextAsync(fileB, "from B");

        // 模拟目标文件被占用 / 不可写：冲突处理失败时必须中止同步并保留本地内容
        File.SetAttributes(fileB, FileAttributes.ReadOnly);
        try
        {
            await Assert.ThrowsAsync<SyncApiException>(() => clientB.SyncNowAsync("ws-b", DirB));
            Assert.Equal("from B", await File.ReadAllTextAsync(fileB));
        }
        finally
        {
            File.SetAttributes(fileB, FileAttributes.Normal);
        }

        // 解除占用后重试：本地版本保存为冲突副本，服务端版本写回主文件，双方都不丢
        SyncSummary retry = await clientB.SyncNowAsync("ws-b", DirB);
        Assert.True(retry.Conflicts >= 1);
        Assert.Equal("from A", await File.ReadAllTextAsync(fileB));
        bool hasLocalCopy = retry.ConflictFiles.Any(p => File.ReadAllText(Path.Combine(DirB, p)) == "from B");
        Assert.True(hasLocalCopy);
    }

    [Fact]
    public async Task Sync_EmptyFileUploadsAndDownloads()
    {
        using SyncService clientA = NewClient("empty-a");
        using SyncService clientB = NewClient("empty-b");
        await clientA.RegisterAsync(_url, "alice", "secret123");
        SyncSpaceInfo space = await clientA.CreateSpaceAsync("empty");
        clientA.BindSpace("ws-a", space);
        await clientB.LoginAsync(_url, "alice", "secret123");
        clientB.BindSpace("ws-b", space);

        string emptyA = Path.Combine(DirA, "empty.md");
        await File.WriteAllBytesAsync(emptyA, []);
        SyncSummary upload = await clientA.SyncNowAsync("ws-a", DirA);
        Assert.Equal(1, upload.Uploaded);

        SyncSummary download = await clientB.SyncNowAsync("ws-b", DirB);
        Assert.Equal(1, download.Downloaded);
        Assert.True(File.Exists(Path.Combine(DirB, "empty.md")));
        Assert.Equal(0, new FileInfo(Path.Combine(DirB, "empty.md")).Length);

        // 再次同步不报错
        await clientA.SyncNowAsync("ws-a", DirA);
        await clientB.SyncNowAsync("ws-b", DirB);
    }

    [Fact]
    public async Task Sync_MissingServerBlobDoesNotBlockOtherFilesAndCanBeRepaired()
    {
        using SyncService clientA = NewClient("repair-a");
        using SyncService clientB = NewClient("repair-b");
        await clientA.RegisterAsync(_url, "alice", "secret123");
        SyncSpaceInfo space = await clientA.CreateSpaceAsync("repair");
        clientA.BindSpace("ws-a", space);
        await clientB.LoginAsync(_url, "alice", "secret123");
        clientB.BindSpace("ws-b", space);

        await File.WriteAllTextAsync(Path.Combine(DirA, "a.md"), "alpha");
        await File.WriteAllTextAsync(Path.Combine(DirA, "b.md"), "beta");
        await clientA.SyncNowAsync("ws-a", DirA);

        // 模拟服务端 alpha 的两份副本都丢了
        string alphaHash = PasswordHasher.Sha256Hex(Encoding.UTF8.GetBytes("alpha"));
        string blobFile = Path.Combine(ServerData, "blobs", "text", alphaHash[..2], alphaHash);
        if (File.Exists(blobFile))
            File.Delete(blobFile);
        using (var conn = new SqliteConnection($"Data Source={Path.Combine(ServerData, "signote-server.db")}"))
        {
            conn.Open();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM text_contents WHERE hash = $h";
            cmd.Parameters.AddWithValue("$h", alphaHash);
            cmd.ExecuteNonQuery();
        }

        // 新客户端拉取：拿不到 alpha 内容也不报错，其他文件照常同步
        SyncSummary downloadB = await clientB.SyncNowAsync("ws-b", DirB);
        Assert.Equal("beta", await File.ReadAllTextAsync(Path.Combine(DirB, "b.md")));
        Assert.False(File.Exists(Path.Combine(DirB, "a.md")));
        Assert.True(downloadB.Downloaded >= 1);

        // 本地有 alpha 的新设备重新上传相同内容，服务端补回缺失 blob，其他设备可恢复
        using SyncService clientA2 = NewClient("repair-a2");
        await clientA2.LoginAsync(_url, "alice", "secret123");
        clientA2.BindSpace("ws-a2", space);
        await clientA2.SyncNowAsync("ws-a2", DirA);

        await clientB.SyncNowAsync("ws-b", DirB);
        Assert.Equal("alpha", await File.ReadAllTextAsync(Path.Combine(DirB, "a.md")));
    }

    [Fact]
    public async Task Sync_RequiresLoginAndBinding()
    {
        using SyncService client = NewClient("client-x");
        await Assert.ThrowsAsync<SyncApiException>(() => client.SyncNowAsync("ws-x", DirA));

        await Assert.ThrowsAsync<SyncApiException>(() => client.RegisterAsync(_url, "ab", "secret123"));
        await Assert.ThrowsAsync<SyncApiException>(() => client.RegisterAsync(_url, "alice", "123"));
        await client.RegisterAsync(_url, "alice", "secret123");
        SyncApiException error = await Assert.ThrowsAsync<SyncApiException>(() => client.SyncNowAsync("ws-x", DirA));
        Assert.Equal("not_bound", error.Code);

        await Assert.ThrowsAsync<SyncApiException>(() => client.LoginAsync(_url, "alice", "wrong-password"));
    }
}

public class SyncServerUrlTests
{
    [Fact]
    public void GetConfiguredServerUrl_DefaultsToOnlineServer_AndHonorsOverrides()
    {
        string? previousSync = Environment.GetEnvironmentVariable("SIGNOTE_SYNC_SERVER_URL");
        string? previousServer = Environment.GetEnvironmentVariable("SIGNOTE_SERVER_URL");
        try
        {
            Environment.SetEnvironmentVariable("SIGNOTE_SYNC_SERVER_URL", null);
            Environment.SetEnvironmentVariable("SIGNOTE_SERVER_URL", null);
            Assert.Equal("https://notes.sigxor.cn", SyncService.GetConfiguredServerUrl());

            Environment.SetEnvironmentVariable("SIGNOTE_SERVER_URL", "https://self-hosted.example");
            Assert.Equal("https://self-hosted.example", SyncService.GetConfiguredServerUrl());

            Environment.SetEnvironmentVariable("SIGNOTE_SYNC_SERVER_URL", "https://sync.example/");
            Assert.Equal("https://sync.example/", SyncService.GetConfiguredServerUrl());
        }
        finally
        {
            Environment.SetEnvironmentVariable("SIGNOTE_SYNC_SERVER_URL", previousSync);
            Environment.SetEnvironmentVariable("SIGNOTE_SERVER_URL", previousServer);
        }
    }
}
