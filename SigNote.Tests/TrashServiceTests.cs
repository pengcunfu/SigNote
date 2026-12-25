using SigNote.Core.Files.Models;
using SigNote.Core.Files.Services;

namespace SigNote.Tests;

public class TrashServiceTests : IDisposable
{
    private readonly TempWorkspace _ws = new();

    public void Dispose() => _ws.Dispose();

    private string Root => _ws.Root;

    [Fact]
    public void Delete_DefaultMovesIntoTrashAndHidesFromListing()
    {
        File.WriteAllText(Path.Combine(Root, "a.md"), "hello");

        WorkspaceFileService.Delete(Root, "a.md");

        Assert.False(File.Exists(Path.Combine(Root, "a.md")));
        Assert.Empty(WorkspaceFileService.ListDirectory(Root));
        Assert.Empty(WorkspaceFileService.ListAllNotes(Root));
        List<TrashEntry> items = TrashService.List(Root);
        TrashEntry item = Assert.Single(items);
        Assert.Equal("a.md", item.Name);
        Assert.Equal("a.md", item.OriginalPath);
        Assert.False(item.IsDir);
        Assert.Equal(5, item.Size);
        Assert.False(string.IsNullOrWhiteSpace(item.DeletedAt));
        string stored = Path.Combine(TrashService.TrashRoot(Root), "items", item.Id, item.Name);
        Assert.True(File.Exists(stored));
        Assert.Equal("hello", File.ReadAllText(stored));
    }

    [Fact]
    public void Restore_FileReturnsToOriginalPath()
    {
        File.WriteAllText(Path.Combine(Root, "a.md"), "content");
        WorkspaceFileService.Delete(Root, "a.md");
        string id = Assert.Single(TrashService.List(Root)).Id;

        string restored = TrashService.Restore(Root, id);

        Assert.Equal("a.md", restored);
        Assert.Equal("content", File.ReadAllText(Path.Combine(Root, "a.md")));
        Assert.Empty(TrashService.List(Root));
    }

    [Fact]
    public void Restore_WhenTargetOccupiedUsesRestoredSuffix()
    {
        File.WriteAllText(Path.Combine(Root, "a.md"), "old");
        WorkspaceFileService.Delete(Root, "a.md");
        string id = Assert.Single(TrashService.List(Root)).Id;
        File.WriteAllText(Path.Combine(Root, "a.md"), "new");

        string restored = TrashService.Restore(Root, id);

        Assert.Equal("a (已恢复).md", restored);
        Assert.Equal("new", File.ReadAllText(Path.Combine(Root, "a.md")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(Root, "a (已恢复).md")));
    }

    [Fact]
    public void DeleteAndRestore_DirectoryPreservesContents()
    {
        Directory.CreateDirectory(Path.Combine(Root, "dir", "sub"));
        File.WriteAllText(Path.Combine(Root, "dir", "sub", "b.md"), "nested");
        File.WriteAllText(Path.Combine(Root, "dir", "a.md"), "top");

        WorkspaceFileService.Delete(Root, "dir");

        Assert.False(Directory.Exists(Path.Combine(Root, "dir")));
        TrashEntry entry = Assert.Single(TrashService.List(Root));
        Assert.True(entry.IsDir);
        Assert.Equal("dir", entry.OriginalPath);
        Assert.True(entry.Size > 0);

        string restored = TrashService.Restore(Root, entry.Id);

        Assert.Equal("dir", restored);
        Assert.Equal("nested", File.ReadAllText(Path.Combine(Root, "dir", "sub", "b.md")));
        Assert.Equal("top", File.ReadAllText(Path.Combine(Root, "dir", "a.md")));
        Assert.Empty(TrashService.List(Root));
    }

    [Fact]
    public void Restore_CreatesMissingParentDirectory()
    {
        Directory.CreateDirectory(Path.Combine(Root, "notes"));
        File.WriteAllText(Path.Combine(Root, "notes", "a.md"), "x");
        WorkspaceFileService.Delete(Root, "notes/a.md");
        Directory.Delete(Path.Combine(Root, "notes"));
        string id = Assert.Single(TrashService.List(Root)).Id;

        string restored = TrashService.Restore(Root, id);

        Assert.Equal("notes/a.md", restored);
        Assert.Equal("x", File.ReadAllText(Path.Combine(Root, "notes", "a.md")));
    }

    [Fact]
    public void DeletePermanently_RemovesItemAndEntry()
    {
        File.WriteAllText(Path.Combine(Root, "a.md"), "bye");
        WorkspaceFileService.Delete(Root, "a.md");
        TrashEntry entry = Assert.Single(TrashService.List(Root));

        TrashService.DeletePermanently(Root, entry.Id);

        Assert.Empty(TrashService.List(Root));
        Assert.False(File.Exists(Path.Combine(TrashService.TrashRoot(Root), "items", entry.Id, entry.Name)));
        Assert.Throws<InvalidOperationException>(() => TrashService.DeletePermanently(Root, entry.Id));
    }

    [Fact]
    public void Empty_RemovesAllEntries()
    {
        File.WriteAllText(Path.Combine(Root, "a.md"), "1");
        File.WriteAllText(Path.Combine(Root, "b.md"), "2");
        WorkspaceFileService.Delete(Root, "a.md");
        WorkspaceFileService.Delete(Root, "b.md");
        Assert.Equal(2, TrashService.List(Root).Count);

        TrashService.Empty(Root);

        Assert.Empty(TrashService.List(Root));
        Assert.False(Directory.Exists(TrashService.TrashRoot(Root)));
    }

    [Fact]
    public void TrashDirectory_IsProtectedFromDeletionAndEscape()
    {
        File.WriteAllText(Path.Combine(Root, "a.md"), "x");
        WorkspaceFileService.Delete(Root, "a.md");
        TrashEntry entry = Assert.Single(TrashService.List(Root));

        Assert.Throws<InvalidOperationException>(() => TrashService.MoveToTrash(Root, ".trash"));
        Assert.Throws<InvalidOperationException>(() =>
            WorkspaceFileService.Delete(Root, $".trash/items/{entry.Id}/{entry.Name}"));
        Assert.Throws<ArgumentException>(() => TrashService.MoveToTrash(Root, ""));
        Assert.Throws<InvalidOperationException>(() => TrashService.Restore(Root, "missing-id"));
    }

    [Fact]
    public void DeletePermanently_RejectsUnknownId()
    {
        Assert.Throws<InvalidOperationException>(() => TrashService.DeletePermanently(Root, "nope"));
    }
}
