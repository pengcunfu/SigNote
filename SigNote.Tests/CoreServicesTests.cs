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
    private readonly string _workspacesRoot;

    public WorkspaceServiceTests()
    {
        _storeFile = Path.Combine(_ws.Root, "data", "workspaces.json");
        _workspacesRoot = Path.Combine(_ws.Root, "data", "Workspaces");
    }

    public void Dispose() => _ws.Dispose();

    private WorkspaceService NewService() => new(_storeFile, _workspacesRoot);

    [Fact]
    public void Create_CreatesFolderUnderWorkspacesRootAndActivates()
    {
        var service = NewService();
        Workspace ws = service.Create("Java");

        Assert.Equal("Java", ws.Name);
        Assert.True(Directory.Exists(ws.Path));
        Assert.StartsWith(Path.GetFullPath(_workspacesRoot), ws.Path, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ws.Id, service.Current?.Id);
        Assert.Single(service.ListRecent());
    }

    [Fact]
    public void Create_SameNameGetsUniqueFolder()
    {
        var service = NewService();
        Workspace first = service.Create("Java");
        Workspace second = service.Create("Java");

        Assert.NotEqual(first.Id, second.Id);
        Assert.NotEqual(first.Path, second.Path);
        Assert.Equal("Java (2)", second.Name);
        Assert.Equal(2, service.ListRecent().Count);
    }

    [Fact]
    public void Open_RejectsPathOutsideWorkspacesRoot()
    {
        var service = NewService();
        string external = Path.Combine(_ws.Root, "external");
        Directory.CreateDirectory(external);

        Assert.Throws<InvalidOperationException>(() => service.Open(external));
    }

    [Fact]
    public void Open_InsideRootRegistersAndReusesSameId()
    {
        var service = NewService();
        string dir = Path.Combine(_workspacesRoot, "Python");
        Directory.CreateDirectory(dir);
        Workspace first = service.Open(dir);
        Workspace second = service.Open(dir + Path.DirectorySeparatorChar);

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(Path.GetFullPath(dir), first.Path);
        Assert.Equal(first.Id, service.Current?.Id);
        Assert.Single(service.ListRecent());
    }

    [Fact]
    public void Open_MissingDirectoryThrows()
    {
        var service = NewService();
        Assert.Throws<InvalidOperationException>(() => service.Open(Path.Combine(_workspacesRoot, "missing")));
    }

    [Fact]
    public void Create_PersistsAcrossInstances()
    {
        var service = NewService();
        Workspace ws = service.Create("Java");

        var reloaded = NewService();
        Assert.Equal(ws.Id, reloaded.Current?.Id);
    }

    [Fact]
    public void Close_KeepsRecentButClearsCurrent()
    {
        var service = NewService();
        service.Create("Java");
        service.Close();

        Assert.Null(service.Current);
        Assert.Single(service.ListRecent());
    }

    [Fact]
    public void RemoveRecent_RemovesItemButKeepsFolder()
    {
        var service = NewService();
        Workspace ws = service.Create("Java");
        service.RemoveRecent(ws.Id);

        Assert.Null(service.Current);
        Assert.Empty(service.ListRecent());
        Assert.True(Directory.Exists(ws.Path));
    }

    [Fact]
    public void MultipleWorkspaces_ActivateSwitchesCurrentAndKeepsAll()
    {
        var service = NewService();
        Workspace java = service.Create("Java");
        Workspace python = service.Create("Python");
        Assert.Equal(python.Id, service.Current?.Id);
        Assert.Equal(2, service.ListRecent().Count);

        Workspace activated = service.Activate(java.Id);
        Assert.Equal(java.Id, activated.Id);
        Assert.Equal(java.Id, service.Current?.Id);
        Assert.Equal(2, service.ListRecent().Count);

        var reloaded = NewService();
        Assert.Equal(java.Id, reloaded.Current?.Id);
        Assert.Equal(2, reloaded.ListRecent().Count);
    }

    [Fact]
    public void Rename_UpdatesDisplayNameOnly()
    {
        var service = NewService();
        Workspace ws = service.Create("Java");

        Workspace renamed = service.Rename(ws.Id, "  我的知识库  ");
        Assert.Equal("我的知识库", renamed.Name);
        Assert.Equal(ws.Path, renamed.Path);
        Assert.Equal("我的知识库", NewService().Get(ws.Id)?.Name);
    }

    [Fact]
    public void ImportFolder_CopiesExternalFolderIntoWorkspacesRoot()
    {
        var service = NewService();
        string external = Path.Combine(_ws.Root, "external-python");
        Directory.CreateDirectory(external);
        File.WriteAllText(Path.Combine(external, "a.md"), "# A");

        Workspace ws = service.ImportFolder(external);

        Assert.StartsWith(Path.GetFullPath(_workspacesRoot), ws.Path, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(Path.GetFullPath(external), Path.GetFullPath(ws.Path));
        Assert.True(File.Exists(Path.Combine(ws.Path, "a.md")));
        Assert.True(File.Exists(Path.Combine(external, "a.md")));
        Assert.Equal(ws.Id, service.Current?.Id);
    }

    [Fact]
    public void ImportFolder_ExistingFolderInsideRootRegistersWithoutCopying()
    {
        var service = NewService();
        string dir = Path.Combine(_workspacesRoot, "已有工作区");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "note.md"), "# Note");

        Workspace ws = service.ImportFolder(dir);

        Assert.Equal(Path.GetFullPath(dir), Path.GetFullPath(ws.Path));
        Assert.True(File.Exists(Path.Combine(ws.Path, "note.md")));
        Assert.Equal(ws.Id, service.Current?.Id);
    }

    [Fact]
    public void LegacyExternalWorkspace_IsMigratedIntoWorkspacesRoot()
    {
        string external = Path.Combine(_ws.Root, "legacy-java");
        Directory.CreateDirectory(external);
        File.WriteAllText(Path.Combine(external, "legacy.md"), "# Legacy");
        Directory.CreateDirectory(Path.GetDirectoryName(_storeFile)!);
        string escaped = external.Replace("\\", "\\\\");
        string json = $"{{\"currentId\":\"legacy1\",\"items\":[{{\"id\":\"legacy1\",\"name\":\"Java\",\"path\":\"{escaped}\",\"lastOpenedAt\":\"2026-01-01T00:00:00.0000000+00:00\"}}]}}";
        File.WriteAllText(_storeFile, json);

        var service = NewService();
        Workspace? ws = service.Get("legacy1");
        Assert.NotNull(ws);
        Assert.StartsWith(Path.GetFullPath(_workspacesRoot), ws!.Path, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(ws.Path, "legacy.md")));
        Assert.Equal("legacy1", service.Current?.Id);
    }

    [Fact]
    public void SetCover_PresetPersistsAndRejectsUnknown()
    {
        var service = NewService();
        Workspace ws = service.Create("Java");

        Workspace updated = service.SetCover(ws.Id, "preset:ocean");
        Assert.Equal("preset:ocean", updated.Cover);
        Assert.Equal("preset:ocean", NewService().Get(ws.Id)?.Cover);

        Workspace cleared = service.SetCover(ws.Id, null);
        Assert.Null(cleared.Cover);

        Assert.Throws<InvalidOperationException>(() => service.SetCover(ws.Id, "preset:unknown"));
        Assert.Throws<InvalidOperationException>(() => service.SetCover(ws.Id, "http://example.com/a.png"));
        Assert.Throws<InvalidOperationException>(() => service.SetCover("missing", "preset:ocean"));
    }

    [Fact]
    public void PickCover_CopiesIntoCoverDirectoryAndResolves()
    {
        var service = NewService();
        Workspace ws = service.Create("Java");
        string source = Path.Combine(_ws.Root, "cover.PNG");
        File.WriteAllBytes(source, [0x89, 0x50, 0x4E, 0x47]);

        Workspace updated = service.PickCover(ws.Id, source);

        Assert.NotNull(updated.Cover);
        Assert.StartsWith("file:", updated.Cover);
        Assert.True(File.Exists(source));
        string? resolved = service.ResolveCoverFile(ws.Id);
        Assert.NotNull(resolved);
        Assert.StartsWith(Path.GetFullPath(service.CoversRoot), resolved!, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(resolved));
        Assert.Equal("file:", updated.Cover![..5]);
        Assert.Equal(".png", Path.GetExtension(resolved));
    }

    [Fact]
    public void SetCover_ReplacingImageDeletesOldFile()
    {
        var service = NewService();
        Workspace ws = service.Create("Java");
        string source = Path.Combine(_ws.Root, "cover.jpg");
        File.WriteAllBytes(source, [0xFF, 0xD8, 0xFF]);

        Workspace picked = service.PickCover(ws.Id, source);
        string? firstFile = service.ResolveCoverFile(ws.Id);
        Assert.NotNull(firstFile);

        service.SetCover(ws.Id, "preset:aurora");
        Assert.False(File.Exists(firstFile));
        Assert.Null(service.ResolveCoverFile(ws.Id));

        service.PickCover(ws.Id, source);
        string? secondFile = service.ResolveCoverFile(ws.Id);
        Assert.NotNull(secondFile);
        service.PickCover(ws.Id, source);
        Assert.False(File.Exists(secondFile));
    }

    [Fact]
    public void RemoveRecent_DeletesCustomCoverFile()
    {
        var service = NewService();
        Workspace ws = service.Create("Java");
        string source = Path.Combine(_ws.Root, "cover.webp");
        File.WriteAllBytes(source, [1, 2, 3]);
        service.PickCover(ws.Id, source);
        string? coverFile = service.ResolveCoverFile(ws.Id);
        Assert.NotNull(coverFile);

        service.RemoveRecent(ws.Id);

        Assert.False(File.Exists(coverFile));
    }

    [Fact]
    public void PickCover_RejectsUnsupportedFile()
    {
        var service = NewService();
        Workspace ws = service.Create("Java");
        string source = Path.Combine(_ws.Root, "note.txt");
        File.WriteAllText(source, "hello");

        Assert.Throws<InvalidOperationException>(() => service.PickCover(ws.Id, source));
        Assert.Throws<InvalidOperationException>(() => service.PickCover(ws.Id, Path.Combine(_ws.Root, "missing.png")));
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

    [Fact]
    public void Session_MultiWorkspaceRoundTrips()
    {
        string file = Path.Combine(_ws.Root, "session.json");
        new SessionStore(file).Save(new SessionState
        {
            WorkspaceId = "w2",
            ActiveWorkspaceId = "w2",
            Workspaces =
            [
                new WorkspaceSessionState { WorkspaceId = "w1", OpenFiles = ["java/a.md"], ActiveFile = "java/a.md", Mode = "source" },
                new WorkspaceSessionState { WorkspaceId = "w2", OpenFiles = ["python/b.md"], ActiveFile = "python/b.md" },
            ],
        });

        SessionState loaded = new SessionStore(file).Load();
        Assert.Equal("w2", loaded.ActiveWorkspaceId);
        Assert.Equal(2, loaded.Workspaces.Count);
        Assert.Equal("java/a.md", loaded.Workspaces[0].OpenFiles[0]);
        Assert.Equal("source", loaded.Workspaces[0].Mode);
    }
}
