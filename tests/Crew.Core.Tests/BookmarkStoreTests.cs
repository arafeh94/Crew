using Crew.Core.Git;

namespace Crew.Core.Tests;

/// <summary>The Files tab's bookmarks: kept per repo and file, in order, across restarts, and moved with a renamed file.</summary>
public class BookmarkStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "crew-bookmarks-" + Guid.NewGuid().ToString("N")[..8]);
    private string File_ => Path.Combine(_dir, "bookmarks.json");

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); }
        catch (IOException) { } // never made, or still held
    }

    [Fact]
    public void Lines_are_kept_sorted_once_each_and_survive_a_restart()
    {
        var store = new BookmarkStore(File_);
        Assert.True(store.Set(@"C:\repo", "app/x.py", [40, 12, 12, 0]));
        Assert.False(store.Set(@"C:\repo", "app/x.py", [12, 40]));
        store.Set(@"C:\repo", "a.md", [3]);
        store.Set(@"C:\other", "b.py", [1]);

        var again = new BookmarkStore(File_);
        Assert.Equal([12, 40], again.Lines(@"c:\REPO", "app/x.py"));
        Assert.Equal([new Bookmark("a.md", 3), new Bookmark("app/x.py", 12), new Bookmark("app/x.py", 40)], again.List(@"C:\repo"));
        Assert.Empty(again.Lines(@"C:\repo", "b.py"));
    }

    [Fact]
    public void Clearing_a_file_removes_it_and_a_rename_moves_its_bookmarks()
    {
        var store = new BookmarkStore(File_);
        store.Set("r", "app/a.py", [1]);
        store.Set("r", "app/sub/b.py", [2]);
        store.Set("r", "apple.py", [3]);
        store.Move("r", "app", "lib");
        Assert.Equal([new Bookmark("apple.py", 3), new Bookmark("lib/a.py", 1), new Bookmark("lib/sub/b.py", 2)], store.List("r"));
        store.Move("r", "lib/a.py", "lib/c.py");
        Assert.Equal([1], store.Lines("r", "lib/c.py"));
        store.Set("r", "lib/c.py", []);
        Assert.Equal([new Bookmark("apple.py", 3), new Bookmark("lib/sub/b.py", 2)], new BookmarkStore(File_).List("r"));
    }
}
