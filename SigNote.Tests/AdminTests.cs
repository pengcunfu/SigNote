using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using SigNote.Server;
using SigNote.Server.Admin;
using SigNote.Server.Security;
using SigNote.Server.Storage;
using SigNote.Server.Sync;

namespace SigNote.Tests;

public class ServerStoreAdminTests : IDisposable
{
    private readonly TempWorkspace _dir = new();
    private readonly ServerStore _store;

    public ServerStoreAdminTests()
    {
        _store = new ServerStore(Path.Combine(_dir.Root, "server-data"));
    }

    public void Dispose()
    {
        _store.Dispose();
        _dir.Dispose();
    }

    private static SyncChange Upload(string path, string content)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        return new SyncChange
        {
            Path = path,
            Hash = PasswordHasher.Sha256Hex(bytes),
            ContentBase64 = Convert.ToBase64String(bytes),
            MtimeMs = 1000,
        };
    }

    [Fact]
    public void RegisteredUsers_AreNotAdminByDefault()
    {
        UserRecord first = _store.Register("root", "secret123")!;
        UserRecord second = _store.Register("alice", "secret123")!;
        Assert.False(first.IsAdmin);
        Assert.False(second.IsAdmin);
        Assert.Equal(0, _store.CountAdmins());
    }

    [Fact]
    public void Authenticate_TracksLastLogin_AndRejectsDisabledUser()
    {
        UserRecord alice = _store.Register("alice", "secret123")!;
        string token = _store.CreateToken(alice.Id, TimeSpan.FromDays(1));

        AuthOutcome ok = _store.Authenticate("alice", "secret123");
        Assert.NotNull(ok.User);
        Assert.False(ok.Disabled);
        Assert.NotNull(ok.User!.LastLoginAt);

        Assert.NotNull(_store.AuthenticateToken(token));
        _store.UpdateUser(alice.Id, disabled: true, isAdmin: null, password: null);

        AuthOutcome disabled = _store.Authenticate("alice", "secret123");
        Assert.Null(disabled.User);
        Assert.True(disabled.Disabled);
        Assert.Null(_store.AuthenticateToken(token));
    }

    [Fact]
    public void UpdateUser_ResetPassword_RevokesOldTokens()
    {
        UserRecord alice = _store.Register("alice", "secret123")!;
        string token = _store.CreateToken(alice.Id, TimeSpan.FromDays(1));
        _store.UpdateUser(alice.Id, null, null, "newpass456");

        Assert.Null(_store.Authenticate("alice", "secret123").User);
        Assert.NotNull(_store.Authenticate("alice", "newpass456").User);
        Assert.Null(_store.AuthenticateToken(token));
    }

    [Fact]
    public void ListUsers_IncludesSpacesFilesAndStorage()
    {
        UserRecord alice = _store.Register("alice", "secret123")!;
        _store.Register("bob", "secret123");
        SpaceInfo space = _store.CreateSpace(alice.Id, "notes")!;
        _store.ProcessSync(alice.Id, space.Id, new SyncRequest { Changes = [Upload("a.md", "hello")] });

        List<AdminUserInfo> all = _store.ListUsers(null);
        Assert.Equal(2, all.Count);
        AdminUserInfo info = Assert.Single(all, u => u.Username == "alice");
        Assert.Equal(1, info.SpaceCount);
        Assert.Equal(1, info.FileCount);
        Assert.Equal(5, info.StorageBytes);

        AdminUserInfo filtered = Assert.Single(_store.ListUsers("bo"));
        Assert.Equal("bob", filtered.Username);
        Assert.Empty(_store.ListUsers("nobody"));
    }

    [Fact]
    public void DeleteUser_RemovesSpacesAndUnreferencedBlobs()
    {
        UserRecord alice = _store.Register("alice", "secret123")!;
        SpaceInfo space = _store.CreateSpace(alice.Id, "notes")!;
        _store.ProcessSync(alice.Id, space.Id, new SyncRequest { Changes = [Upload("a.md", "hello")] });
        string blobDir = Path.Combine(_store.DataDirectory, "blobs");
        Assert.Single(Directory.EnumerateFiles(blobDir, "*", SearchOption.AllDirectories));

        Assert.True(_store.DeleteUser(alice.Id));
        Assert.Null(_store.FindUserById(alice.Id));
        Assert.Null(_store.ListUserSpaces(alice.Id));
        Assert.Empty(Directory.EnumerateFiles(blobDir, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void Settings_RoundTrip()
    {
        Assert.True(_store.GetBoolSetting("allowRegistration", true));
        _store.SetSetting("allowRegistration", "0");
        Assert.False(_store.GetBoolSetting("allowRegistration", true));
        Assert.False(_store.GetBoolSetting("missing", false));
    }

    [Fact]
    public void EnsureBootstrapAdmin_CreatesOrPromotesUser()
    {
        // 允许邮箱形式的用户名（包含 @）
        UserRecord? emailAdmin = _store.EnsureBootstrapAdmin("admin@fireneb.com", "password1");
        Assert.NotNull(emailAdmin);
        Assert.True(emailAdmin!.IsAdmin);
        Assert.NotNull(_store.Authenticate("admin@fireneb.com", "password1").User);

        UserRecord? admin = _store.EnsureBootstrapAdmin("admin", "secret123");
        Assert.NotNull(admin);
        Assert.True(admin!.IsAdmin);
        Assert.NotNull(_store.Authenticate("admin", "secret123").User);

        // 已存在的普通用户会被提升为管理员，密码同步为预设值并吊销旧令牌
        UserRecord bob = _store.CreateUser("bob", "secret123", isAdmin: false)!;
        string bobToken = _store.CreateToken(bob.Id, TimeSpan.FromDays(1));
        UserRecord? promoted = _store.EnsureBootstrapAdmin("bob", "other-password");
        Assert.True(promoted!.IsAdmin);
        Assert.Equal(bob.Id, promoted.Id);
        Assert.Null(_store.Authenticate("bob", "secret123").User);
        Assert.NotNull(_store.Authenticate("bob", "other-password").User);
        Assert.Null(_store.AuthenticateToken(bobToken));
    }
}

public class AdminApiTests : IAsyncLifetime
{
    private readonly TempWorkspace _root = new();
    private ServerStore _store = null!;
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    private string ServerData => Path.Combine(_root.Root, "server-data");

    public async Task InitializeAsync()
    {
        _store = new ServerStore(ServerData);
        _app = ServerApp.Build([], _store, "http://127.0.0.1:0", new ServerOptions
        {
            AllowRegistration = true,
            AdminUsername = "admin",
            AdminPassword = "secret123",
        });
        await _app.StartAsync();
        _http = new HttpClient { BaseAddress = new Uri(_app.Urls.First()) };
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
        _store.Dispose();
        _root.Dispose();
    }

    private async Task<(string Token, JsonElement Json)> AuthAsync(string path, string username, string password)
    {
        HttpResponseMessage response = await _http.PostAsJsonAsync(path, new { username, password });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        JsonElement json = await response.Content.ReadFromJsonAsync<JsonElement>();
        return (json.GetProperty("token").GetString()!, json);
    }

    private async Task<string> AdminLoginAsync() =>
        (await AuthAsync("/api/admin/login", "admin", "secret123")).Token;

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token, object? body = null)
    {
        using HttpRequestMessage request = new(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return await _http.SendAsync(request);
    }

    [Fact]
    public async Task AdminEndpoints_RequireAdminRole()
    {
        (string adminToken, JsonElement admin) = await AuthAsync("/api/admin/login", "admin", "secret123");
        Assert.True(admin.GetProperty("isAdmin").GetBoolean());
        (string userToken, JsonElement user) = await AuthAsync("/api/auth/register", "bob", "secret123");
        Assert.False(user.GetProperty("isAdmin").GetBoolean());

        HttpResponseMessage ok = await SendAsync(HttpMethod.Get, "/api/admin/users", adminToken);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        HttpResponseMessage forbidden = await SendAsync(HttpMethod.Get, "/api/admin/users", userToken);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        // 普通账号不能登录管理后台
        HttpResponseMessage userAdminLogin = await _http.PostAsJsonAsync("/api/admin/login", new { username = "bob", password = "secret123" });
        Assert.Equal(HttpStatusCode.Forbidden, userAdminLogin.StatusCode);
        Assert.Equal("forbidden", await ReadErrorCodeAsync(userAdminLogin));

        HttpResponseMessage anonymous = await _http.GetAsync("/api/admin/users");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task Admin_CanManageUsers_DisableResetAndDelete()
    {
        string adminToken = await AdminLoginAsync();

        HttpResponseMessage created = await SendAsync(HttpMethod.Post, "/api/admin/users", adminToken,
            new { username = "charlie", password = "secret123", isAdmin = false });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        JsonElement createdUser = await created.Content.ReadFromJsonAsync<JsonElement>();
        string charlieId = createdUser.GetProperty("id").GetString()!;

        (string charlieToken, _) = await AuthAsync("/api/auth/login", "charlie", "secret123");

        // 禁用后登录与旧令牌都失效
        HttpResponseMessage disabled = await SendAsync(HttpMethod.Patch, $"/api/admin/users/{charlieId}", adminToken,
            new { disabled = true });
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        HttpResponseMessage loginDisabled = await _http.PostAsJsonAsync("/api/auth/login", new { username = "charlie", password = "secret123" });
        Assert.Equal(HttpStatusCode.Forbidden, loginDisabled.StatusCode);
        HttpResponseMessage tokenDisabled = await SendAsync(HttpMethod.Get, "/api/spaces", charlieToken);
        Assert.Equal(HttpStatusCode.Unauthorized, tokenDisabled.StatusCode);

        // 启用并重置密码
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Patch, $"/api/admin/users/{charlieId}", adminToken,
            new { disabled = false, password = "newpass456" })).StatusCode);
        Assert.False((await _http.PostAsJsonAsync("/api/auth/login", new { username = "charlie", password = "secret123" })).IsSuccessStatusCode);
        (_, _) = await AuthAsync("/api/auth/login", "charlie", "newpass456");

        // 删除用户
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Delete, $"/api/admin/users/{charlieId}", adminToken)).StatusCode);
        Assert.False((await _http.PostAsJsonAsync("/api/auth/login", new { username = "charlie", password = "newpass456" })).IsSuccessStatusCode);
    }

    [Fact]
    public async Task Admin_GuardsSelfAndLastAdmin()
    {
        string adminToken = await AdminLoginAsync();
        string adminId = _store.ListUsers(null).Single().Id;

        HttpResponseMessage disableSelf = await SendAsync(HttpMethod.Patch, $"/api/admin/users/{adminId}", adminToken,
            new { disabled = true });
        Assert.Equal(HttpStatusCode.BadRequest, disableSelf.StatusCode);

        HttpResponseMessage deleteSelf = await SendAsync(HttpMethod.Delete, $"/api/admin/users/{adminId}", adminToken);
        Assert.Equal(HttpStatusCode.BadRequest, deleteSelf.StatusCode);

        HttpResponseMessage demoteSelf = await SendAsync(HttpMethod.Patch, $"/api/admin/users/{adminId}", adminToken,
            new { isAdmin = false });
        Assert.Equal(HttpStatusCode.BadRequest, demoteSelf.StatusCode);
        Assert.Equal("last_admin", await ReadErrorCodeAsync(demoteSelf));

        // 再创建一个管理员后可以取消自己的管理员权限
        HttpResponseMessage created = await SendAsync(HttpMethod.Post, "/api/admin/users", adminToken,
            new { username = "admin2", password = "secret123", isAdmin = true });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Patch, $"/api/admin/users/{adminId}", adminToken,
            new { isAdmin = false })).StatusCode);
    }

    [Fact]
    public async Task Admin_CanInspectSpacesFilesAndDeleteSpace()
    {
        string adminToken = await AdminLoginAsync();
        string userId = _store.ListUsers(null).Single().Id;

        HttpResponseMessage spaceResponse = await _http.PostAsJsonAsync("/api/spaces", new { name = "notes" });
        // 没有令牌不能创建空间
        Assert.Equal(HttpStatusCode.Unauthorized, spaceResponse.StatusCode);

        HttpResponseMessage created = await SendAsync(HttpMethod.Post, "/api/spaces", adminToken, new { name = "notes" });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        JsonElement space = await created.Content.ReadFromJsonAsync<JsonElement>();
        string spaceId = space.GetProperty("id").GetString()!;

        byte[] bytes = Encoding.UTF8.GetBytes("hello admin");
        HttpResponseMessage sync = await SendAsync(HttpMethod.Post, $"/api/spaces/{spaceId}/sync", adminToken, new
        {
            cursor = 0L,
            changes = new[]
            {
                new
                {
                    path = "a.md",
                    hash = PasswordHasher.Sha256Hex(bytes),
                    mtimeMs = 1000L,
                    deleted = false,
                    contentBase64 = Convert.ToBase64String(bytes),
                },
            },
        });
        Assert.Equal(HttpStatusCode.OK, sync.StatusCode);

        JsonElement overview = await (await SendAsync(HttpMethod.Get, "/api/admin/overview", adminToken))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, overview.GetProperty("userCount").GetInt32());
        Assert.Equal(1, overview.GetProperty("spaceCount").GetInt32());
        Assert.Equal(1, overview.GetProperty("fileCount").GetInt32());
        Assert.Equal(bytes.Length, overview.GetProperty("storageBytes").GetInt64());

        JsonElement spaces = await (await SendAsync(HttpMethod.Get, $"/api/admin/users/{userId}/spaces", adminToken))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, spaces.GetProperty("items").GetArrayLength());

        JsonElement files = await (await SendAsync(HttpMethod.Get, $"/api/admin/spaces/{spaceId}/files", adminToken))
            .Content.ReadFromJsonAsync<JsonElement>();
        JsonElement file = Assert.Single(files.GetProperty("items").EnumerateArray().ToList());
        Assert.Equal("a.md", file.GetProperty("path").GetString());

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Delete, $"/api/admin/spaces/{spaceId}", adminToken)).StatusCode);
        JsonElement afterDelete = await (await SendAsync(HttpMethod.Get, $"/api/admin/overview", adminToken))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, afterDelete.GetProperty("spaceCount").GetInt32());
        Assert.Equal(0, afterDelete.GetProperty("blobCount").GetInt32());
    }

    [Fact]
    public async Task Admin_CanToggleRegistration()
    {
        string adminToken = await AdminLoginAsync();

        HttpResponseMessage off = await SendAsync(HttpMethod.Put, "/api/admin/settings", adminToken,
            new { allowRegistration = false });
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        HttpResponseMessage blocked = await _http.PostAsJsonAsync("/api/auth/register", new { username = "bob", password = "secret123" });
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        Assert.Equal("registration_disabled", await ReadErrorCodeAsync(blocked));

        HttpResponseMessage on = await SendAsync(HttpMethod.Put, "/api/admin/settings", adminToken,
            new { allowRegistration = true });
        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        await AuthAsync("/api/auth/register", "bob", "secret123");
    }

    [Fact]
    public async Task AdminPage_IsServed()
    {
        HttpResponseMessage response = await _http.GetAsync("/admin");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("text/html", response.Content.Headers.ContentType?.ToString() ?? "");
        string html = await response.Content.ReadAsStringAsync();
        Assert.Contains("SigNote 管理后台", html);

        HttpResponseMessage root = await _http.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, root.StatusCode);
        Assert.Contains("SigNote 管理后台", await root.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task BootstrapAdmin_FromOptions()
    {
        using TempWorkspace dir = new();
        using ServerStore store = new(Path.Combine(dir.Root, "data"));
        WebApplication app = ServerApp.Build([], store, "http://127.0.0.1:0", new ServerOptions
        {
            AllowRegistration = false,
            AdminUsername = "admin",
            AdminPassword = "secret123",
        });
        await app.StartAsync();
        try
        {
            using HttpClient http = new() { BaseAddress = new Uri(app.Urls.First()) };
            HttpResponseMessage response = await http.PostAsJsonAsync("/api/admin/login", new { username = "admin", password = "secret123" });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            JsonElement json = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(json.GetProperty("isAdmin").GetBoolean());
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    [Fact]
    public void DotEnv_LoadsValues_WithoutOverridingExistingEnvironment()
    {
        using TempWorkspace dir = new();
        string path = Path.Combine(dir.Root, ".env");
        File.WriteAllText(path, "# comment\nSIGNOTE_TEST_DOTENV_A=hello\nexport SIGNOTE_TEST_DOTENV_B=\"quoted value\"\nSIGNOTE_TEST_DOTENV_C='single'\nSIGNOTE_TEST_DOTENV_A_OVERRIDE=from-file\n");
        Environment.SetEnvironmentVariable("SIGNOTE_TEST_DOTENV_A_OVERRIDE", "from-env");
        try
        {
            Assert.Equal(path, DotEnv.Load(path));
            Assert.Equal("hello", Environment.GetEnvironmentVariable("SIGNOTE_TEST_DOTENV_A"));
            Assert.Equal("quoted value", Environment.GetEnvironmentVariable("SIGNOTE_TEST_DOTENV_B"));
            Assert.Equal("single", Environment.GetEnvironmentVariable("SIGNOTE_TEST_DOTENV_C"));
            Assert.Equal("from-env", Environment.GetEnvironmentVariable("SIGNOTE_TEST_DOTENV_A_OVERRIDE"));
        }
        finally
        {
            foreach (string key in new[]
            {
                "SIGNOTE_TEST_DOTENV_A", "SIGNOTE_TEST_DOTENV_B",
                "SIGNOTE_TEST_DOTENV_C", "SIGNOTE_TEST_DOTENV_A_OVERRIDE",
            })
            {
                Environment.SetEnvironmentVariable(key, null);
            }
        }
    }

    private static async Task<string?> ReadErrorCodeAsync(HttpResponseMessage response)
    {
        string text = await response.Content.ReadAsStringAsync();
        using JsonDocument doc = JsonDocument.Parse(text);
        return doc.RootElement.GetProperty("error").GetProperty("code").GetString();
    }
}
