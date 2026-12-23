using Crew.Core.Git;

namespace Crew.Core.Tests;

public sealed class WorkSnapshotTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("crew-snap-").FullName;

    public void Dispose() => Directory.Delete(_root, true);

    private void Write(string rel, string text, DateTime at)
    {
        var p = Path.Combine(_root, rel);
        File.WriteAllText(p, text);
        File.SetLastWriteTimeUtc(p, at);
    }

    [Fact]
    public void The_files_a_work_changed_are_new_ones_written_ones_and_ones_put_back()
    {
        var t = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        Write("a.txt", "a", t);
        Write("b.txt", "b", t);
        Write("c.txt", "c", t);
        var before = WorkSnapshot.Of(_root, [new("a.txt", "M"), new("b.txt", "M"), new("c.txt", "M")]);

        Write("a.txt", "a2", t.AddMinutes(1)); // edited again
        Write("d.txt", "d", t);                 // made
        var after = WorkSnapshot.Of(_root, [new("a.txt", "M"), new("b.txt", "M"), new("d.txt", "?", Untracked: true)]); // c.txt put back

        Assert.Equal(["a.txt", "c.txt", "d.txt"], WorkSnapshot.Changed(before, after));
        Assert.Empty(WorkSnapshot.Changed(after, WorkSnapshot.Of(_root, [new("a.txt", "M"), new("b.txt", "M"), new("d.txt", "?", Untracked: true)])));
    }
}
