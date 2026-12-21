using SigNote.Core.Documents.Services;
using SigNote.Core.Search.Services;
using SigNote.Core.Session.Services;
using SigNote.Core.Settings.Services;
using SigNote.Core.Workspaces.Models;
using SigNote.Core.Workspaces.Services;

namespace SigNote.Tests;

public class WorkspaceServiceTests : IDisposable
{
    private readonly TempWorkspace _ws = new();
    private readonly string _storeFile;

    public WorkspaceServiceTests()
    {
        _storeFile = Path.Combine(_ws.Root, "data", "workspaces.json");
    }

    public void Dispose() => _ws.Dispose();

    [Fact]
    public void Open_RegistersAndReusesSameId()
    {
        var service = new WorkspaceService(_storeFile);
        Workspace first = service.Open(_ws.Root);
        Workspace second = service.Open(_ws.Root + Path.DirectorySeparatorChar);

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(Path.GetFullPath(_ws.Root), first.Path);
        Assert.Equal(first.Id, service.Current?.Id);
        Assert.Single(service.ListRecent());
    }

    [Fact]
    public void Open_PersistsAcrossInstances()
    {
        var service = new WorkspaceService(_storeFile);
        Workspace ws = service.Open(_ws.Root);

        var reloaded = new WorkspaceService(_storeFile);
        Assert.Equal(ws.Id, reloaded.Current?.Id);
    }

    [Fact]
    public void Open_MissingDirectoryThrows()
    {
        var service = new WorkspaceService(_storeFile);
        Assert.Throws<InvalidOperationException>(() => service.Open(Path.Combine(_ws.Root, "missing")));
    }

    [Fact]
    public void Close_KeepsRecentButClearsCurrent()
    {
        var service = new WorkspaceService(_storeFile);
        service.Open(_ws.Root);
        service.Close();

        Assert.Null(service.Current);
        Assert.Single(service.ListRecent());
    }

    [Fact]
    public void RemoveRecent_RemovesItem()
    {
        var service = new WorkspaceService(_storeFile);
        Workspace ws = service.Open(_ws.Root);
        service.RemoveRecent(ws.Id);

        Assert.Null(service.Current);
        Assert.Empty(service.ListRecent());
    }
}

public class DocumentServiceTests : IDisposable
{
    private readonly TempWorkspace _ws = new();
    private readonly DocumentService _docs = new();

    public void Dispose() => _ws.Dispose();

    [Fact]
    public void Read_NormalizesEolToLfAndReportsOriginal()
    {
        File.WriteAllBytes(Path.Combine(_ws.Root, "a.md"), System.Text.Encoding.UTF8.GetBytes("line1\r\nline2\r\n"));
        var result = _docs.Read(_ws.Root, "a.md");

        Assert.Equal("line1\nline2\n", result.Content);
        Assert.Equal("crlf", result.Eol);
        Assert.Equal("utf-8", result.Encoding);
        Assert.True(result.MtimeMs > 0);
    }

    [Fact]
    public void Save_PreservesCrlfAndUtf8Bom()
    {
        File.WriteAllBytes(Path.Combine(_ws.Root, "bom.md"), [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes("旧\r\n")]);
        var read = _docs.Read(_ws.Root, "bom.md");
        var saved = _docs.Save(_ws.Root, "bom.md", "新\n", read.MtimeMs, read.Eol, read.Encoding);

        Assert.True(saved.Ok);
        byte[] bytes = File.ReadAllBytes(Path.Combine(_ws.Root, "bom.md"));
        Assert.Equal(0xEF, bytes[0]);
        string text = System.Text.Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        Assert.Equal("新\r\n", text);
    }

    [Fact]
    public void Save_DetectsExternalModificationConflict()
    {
        string path = Path.Combine(_ws.Root, "c.md");
        File.WriteAllText(path, "v1");
        var read = _docs.Read(_ws.Root, "c.md");

        // 模拟外部修改（把 mtime 往后拨）
        File.WriteAllText(path, "external");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(10));

        var saved = _docs.Save(_ws.Root, "c.md", "mine", read.MtimeMs, "lf", "utf-8");
        Assert.False(saved.Ok);
        Assert.True(saved.Conflict);
        Assert.Equal("external", File.ReadAllText(path));

        var forced = _docs.Save(_ws.Root, "c.md", "mine", read.MtimeMs, "lf", "utf-8", force: true);
        Assert.True(forced.Ok);
        Assert.Equal("mine", File.ReadAllText(path));
    }

    [Fact]
    public void Save_SameContentIsNotConflict()
    {
        string path = Path.Combine(_ws.Root, "d.md");
        File.WriteAllText(path, "same");
        var read = _docs.Read(_ws.Root, "d.md");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(10));

        var saved = _docs.Save(_ws.Root, "d.md", "same", read.MtimeMs, "lf", "utf-8");
        Assert.True(saved.Ok);
        Assert.False(saved.Conflict);
    }

    [Fact]
    public void Read_MissingFileThrows()
    {
        Assert.Throws<FileNotFoundException>(() => _docs.Read(_ws.Root, "nope.md"));
    }
}

public class SearchServiceTests : IDisposable
{
    private readonly TempWorkspace _ws = new();

    public void Dispose() => _ws.Dispose();

    [Fact]
    public void Search_FindsMatchesAcrossFilesWithLineNumbers()
    {
        File.WriteAllText(Path.Combine(_ws.Root, "a.md"), "第一行\n包含 Typora 关键词\n");
        Directory.CreateDirectory(Path.Combine(_ws.Root, "sub"));
        File.WriteAllText(Path.Combine(_ws.Root, "sub", "b.md"), "typora 小写\n");
        File.WriteAllText(Path.Combine(_ws.Root, "ignore.png"), "typora");
        Directory.CreateDirectory(Path.Combine(_ws.Root, ".git"));
        File.WriteAllText(Path.Combine(_ws.Root, ".git", "c.md"), "typora");

        var result = new WorkspaceSearchService().Search(_ws.Root, "typora");

        Assert.Equal(2, result.Matches.Count);
        Assert.Contains(result.Matches, m => m.Path == "a.md" && m.Line == 2);
        Assert.Contains(result.Matches, m => m.Path == "sub/b.md" && m.Line == 1);
    }

    [Fact]
    public void Search_CaseSensitive()
    {
        File.WriteAllText(Path.Combine(_ws.Root, "a.md"), "Typora\ntypora");
        var result = new WorkspaceSearchService().Search(_ws.Root, "Typora", caseSensitive: true);
        Assert.Single(result.Matches);
    }

    [Fact]
    public void Search_TruncatesAtMaxMatches()
    {
        File.WriteAllText(Path.Combine(_ws.Root, "a.md"), string.Join("\n", Enumerable.Repeat("hit", 50)));
        var result = new WorkspaceSearchService().Search(_ws.Root, "hit", maxMatches: 10);
        Assert.Equal(10, result.Matches.Count);
        Assert.True(result.Truncated);
    }

    [Fact]
    public void Search_EmptyQueryReturnsNothing()
    {
        File.WriteAllText(Path.Combine(_ws.Root, "a.md"), "abc");
        Assert.Empty(new WorkspaceSearchService().Search(_ws.Root, "").Matches);
    }
}

public class SettingsAndSessionTests : IDisposable
{
    private readonly TempWorkspace _ws = new();

    public void Dispose() => _ws.Dispose();

    [Fact]
    public void Settings_DefaultsAndNormalization()
    {
        var service = new SettingsService(Path.Combine(_ws.Root, "settings.json"));
        AppSettings defaults = service.Get();
        Assert.Equal("light", defaults.Theme);
        Assert.Equal(16, defaults.FontSize);
        Assert.True(defaults.AutoSave);
        Assert.True(defaults.AutoCheckUpdates);

        defaults.Theme = "dark";
        defaults.FontSize = 999;
        defaults.SidebarWidth = 10;
        defaults.DefaultMode = "bogus";
        defaults.AutoCheckUpdates = false;
        AppSettings updated = service.Update(defaults);

        Assert.Equal("dark", updated.Theme);
        Assert.Equal(32, updated.FontSize);
        Assert.Equal(180, updated.SidebarWidth);
        Assert.Equal("wysiwyg", updated.DefaultMode);
        Assert.False(updated.AutoCheckUpdates);

        var reloaded = new SettingsService(Path.Combine(_ws.Root, "settings.json"));
        Assert.Equal("dark", reloaded.Get().Theme);
        Assert.False(reloaded.Get().AutoCheckUpdates);
    }

    [Fact]
    public void Session_RoundTrips()
    {
        string file = Path.Combine(_ws.Root, "session.json");
        new SessionStore(file).Save(new SessionState
        {
            WorkspaceId = "w1",
            OpenFiles = ["a.md", "sub/b.md"],
            ActiveFile = "sub/b.md",
            SidebarTab = "outline",
        });

        SessionState loaded = new SessionStore(file).Load();
        Assert.Equal("w1", loaded.WorkspaceId);
        Assert.Equal(["a.md", "sub/b.md"], loaded.OpenFiles);
        Assert.Equal("sub/b.md", loaded.ActiveFile);
        Assert.Equal("outline", loaded.SidebarTab);
    }
}
