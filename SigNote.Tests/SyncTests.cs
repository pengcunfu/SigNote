using System.Text;
using Microsoft.AspNetCore.Builder;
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
    public void ProcessSync_RejectsOtherUsersSpace()
    {
        UserRecord bob = _store.Register("bob", "secret123")!;
        Assert.Throws<SpaceNotFoundException>(() =>
            _store.ProcessSync(bob.Id, _space.Id, new SyncRequest()));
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

        // 新设备登录同一账号并打开文件夹：自动绑定已有空间而不是新建，并拉取云端文件
        using SyncService deviceB = NewClient("device-b");
        await deviceB.LoginAsync(_url, "alice", "secret123");
        await deviceB.EnsureAutoBackupAsync("ws-b", DirB, "另一台设备");
        SyncStatus status = deviceB.GetStatus("ws-b");
        Assert.True(status.Bound);
        Assert.Equal(space.Id, status.SpaceId);
        Assert.Single(await deviceB.ListSpacesAsync());

        await deviceB.SyncNowAsync("ws-b", DirB);
        Assert.Equal("from device A", await File.ReadAllTextAsync(Path.Combine(DirB, "a.md")));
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
