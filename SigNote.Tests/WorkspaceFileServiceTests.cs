using SigNote.Core.Files.Models;
using SigNote.Core.Files.Services;

namespace SigNote.Tests;

public sealed class TempWorkspace : IDisposable
{
    public string Root { get; }

    public TempWorkspace()
    {
        Root = Path.Combine(Path.GetTempPath(), "signote-test-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(Root);
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); } catch { }
    }
}

public class WorkspaceFileServiceTests : IDisposable
{
    private readonly TempWorkspace _ws = new();

    public void Dispose() => _ws.Dispose();

    [Fact]
    public void ResolvePath_AllowsPathsInsideRoot()
    {
        string full = WorkspaceFileService.ResolvePath(_ws.Root, "sub/a.md");
        Assert.Equal(Path.Combine(_ws.Root, "sub", "a.md"), full);
    }

    [Theory]
    [InlineData("../outside.md")]
    [InlineData("sub/../../outside.md")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("/etc/passwd")]
    public void ResolvePath_RejectsEscapes(string relative)
    {
        Assert.Throws<ArgumentException>(() => WorkspaceFileService.ResolvePath(_ws.Root, relative));
    }

    [Fact]
    public void ResolvePath_EmptyReturnsRoot()
    {
        Assert.Equal(Path.GetFullPath(_ws.Root), WorkspaceFileService.ResolvePath(_ws.Root, ""));
    }

    [Fact]
    public void ListDirectory_ReturnsDirsFirstAndOnlyNoteFiles()
    {
        Directory.CreateDirectory(Path.Combine(_ws.Root, "zeta"));
        Directory.CreateDirectory(Path.Combine(_ws.Root, ".git"));
        Directory.CreateDirectory(Path.Combine(_ws.Root, "node_modules"));
        File.WriteAllText(Path.Combine(_ws.Root, "b.md"), "");
        File.WriteAllText(Path.Combine(_ws.Root, "a.txt"), "");
        File.WriteAllText(Path.Combine(_ws.Root, "image.png"), "");
        File.WriteAllText(Path.Combine(_ws.Root, ".hidden.md"), "");

        List<FileEntry> entries = WorkspaceFileService.ListDirectory(_ws.Root);

        Assert.Equal(["zeta", "a.txt", "b.md"], entries.Select(e => e.Name).ToArray());
        Assert.True(entries[0].IsDir);
        Assert.Equal("zeta", entries[0].Path);
        Assert.False(entries[1].IsDir);
    }

    [Fact]
    public void ListDirectory_SubdirectoryUsesRelativePaths()
    {
        Directory.CreateDirectory(Path.Combine(_ws.Root, "notes"));
        File.WriteAllText(Path.Combine(_ws.Root, "notes", "x.md"), "hi");

        List<FileEntry> entries = WorkspaceFileService.ListDirectory(_ws.Root, "notes");

        Assert.Single(entries);
        Assert.Equal("notes/x.md", entries[0].Path);
        Assert.Equal(2, entries[0].Size);
    }

    [Fact]
    public void ListAllNotes_SkipsIgnoredDirectories()
    {
        Directory.CreateDirectory(Path.Combine(_ws.Root, "a"));
        Directory.CreateDirectory(Path.Combine(_ws.Root, ".git"));
        Directory.CreateDirectory(Path.Combine(_ws.Root, "node_modules"));
        File.WriteAllText(Path.Combine(_ws.Root, "root.md"), "");
        File.WriteAllText(Path.Combine(_ws.Root, "a", "deep.md"), "");
        File.WriteAllText(Path.Combine(_ws.Root, ".git", "x.md"), "");
        File.WriteAllText(Path.Combine(_ws.Root, "node_modules", "y.md"), "");

        List<string> files = WorkspaceFileService.ListAllNotes(_ws.Root);

        Assert.Equal(["a/deep.md", "root.md"], files.ToArray());
    }

    [Fact]
    public void Create_AppendsMarkdownExtension()
    {
        string rel = WorkspaceFileService.Create(_ws.Root, "", "笔记", isDir: false);

        Assert.Equal("笔记.md", rel);
        Assert.True(File.Exists(Path.Combine(_ws.Root, "笔记.md")));
    }

    [Fact]
    public void Create_KeepsExplicitExtension_AndRejectsDuplicates()
    {
        string rel = WorkspaceFileService.Create(_ws.Root, "", "readme.txt", isDir: false);
        Assert.Equal("readme.txt", rel);
        Assert.Throws<IOException>(() => WorkspaceFileService.Create(_ws.Root, "", "readme.txt", isDir: false));
    }

    [Fact]
    public void Create_DirectoryInSubfolder()
    {
        Directory.CreateDirectory(Path.Combine(_ws.Root, "a"));
        string rel = WorkspaceFileService.Create(_ws.Root, "a", "b.md", isDir: false);
        Assert.Equal("a/b.md", rel);
        Assert.True(File.Exists(Path.Combine(_ws.Root, "a", "b.md")));
    }

    [Fact]
    public void Rename_KeepsOriginalExtensionWhenMissing()
    {
        File.WriteAllText(Path.Combine(_ws.Root, "old.md"), "x");
        string rel = WorkspaceFileService.Rename(_ws.Root, "old.md", "新名字");

        Assert.Equal("新名字.md", rel);
        Assert.False(File.Exists(Path.Combine(_ws.Root, "old.md")));
        Assert.True(File.Exists(Path.Combine(_ws.Root, "新名字.md")));
    }

    [Fact]
    public void Rename_RejectsExistingTarget()
    {
        File.WriteAllText(Path.Combine(_ws.Root, "a.md"), "");
        File.WriteAllText(Path.Combine(_ws.Root, "b.md"), "");
        Assert.Throws<IOException>(() => WorkspaceFileService.Rename(_ws.Root, "a.md", "b.md"));
    }

    [Fact]
    public void Delete_RemovesFileAndDirectory()
    {
        File.WriteAllText(Path.Combine(_ws.Root, "a.md"), "");
        Directory.CreateDirectory(Path.Combine(_ws.Root, "dir"));
        File.WriteAllText(Path.Combine(_ws.Root, "dir", "b.md"), "");

        WorkspaceFileService.Delete(_ws.Root, "a.md", recycle: false);
        WorkspaceFileService.Delete(_ws.Root, "dir", recycle: false);

        Assert.False(File.Exists(Path.Combine(_ws.Root, "a.md")));
        Assert.False(Directory.Exists(Path.Combine(_ws.Root, "dir")));
        Assert.Throws<ArgumentException>(() => WorkspaceFileService.Delete(_ws.Root, "", recycle: false));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("a/b")]
    [InlineData("a:b")]
    [InlineData("a?b")]
    [InlineData("CON")]
    [InlineData("nul.md")]
    [InlineData("name.")]
    [InlineData(".hidden")]
    [InlineData(" lead")]
    public void ValidateName_RejectsInvalidNames(string name)
    {
        Assert.Throws<ArgumentException>(() => WorkspaceFileService.ValidateName(name));
    }

    [Theory]
    [InlineData("笔记.md")]
    [InlineData("My Note 1")]
    [InlineData("中文 名字.txt")]
    public void ValidateName_AcceptsNormalNames(string name)
    {
        WorkspaceFileService.ValidateName(name);
    }

    [Fact]
    public void ToRelative_RejectsOutsidePath()
    {
        string outside = Path.Combine(Path.GetTempPath(), "other.md");
        Assert.Throws<ArgumentException>(() => WorkspaceFileService.ToRelative(_ws.Root, outside));
        Assert.Equal("a/b.md", WorkspaceFileService.ToRelative(_ws.Root, Path.Combine(_ws.Root, "a", "b.md")));
    }

    [Fact]
    public void ImportFiles_CopiesIntoWorkspaceAndRenamesConflicts()
    {
        using var external = new TempWorkspace();
        string source = Path.Combine(external.Root, "a.md");
        File.WriteAllText(source, "# A");

        List<string> first = WorkspaceFileService.ImportFiles(_ws.Root, "", [source]);
        Assert.Equal(["a.md"], first);
        Assert.Equal("# A", File.ReadAllText(Path.Combine(_ws.Root, "a.md")));
        Assert.True(File.Exists(source));

        List<string> second = WorkspaceFileService.ImportFiles(_ws.Root, "", [source]);
        Assert.Equal(["a (2).md"], second);
        Assert.Equal("# A", File.ReadAllText(Path.Combine(_ws.Root, "a (2).md")));
    }

    [Fact]
    public void ImportFiles_FileInsideWorkspaceReturnsRelativeWithoutCopy()
    {
        string path = Path.Combine(_ws.Root, "inside.md");
        File.WriteAllText(path, "x");

        List<string> imported = WorkspaceFileService.ImportFiles(_ws.Root, "", [path]);

        Assert.Equal(["inside.md"], imported);
        Assert.Single(Directory.GetFiles(_ws.Root, "inside*.md"));
    }

    [Fact]
    public void ImportFiles_MissingSourceThrows()
    {
        Assert.Throws<FileNotFoundException>(() =>
            WorkspaceFileService.ImportFiles(_ws.Root, "", [Path.Combine(_ws.Root, "missing.md")]));
    }
}
