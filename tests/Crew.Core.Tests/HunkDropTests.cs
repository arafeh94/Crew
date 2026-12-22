using Crew.Core.Git;

namespace Crew.Core.Tests;

public class HunkDropTests
{
    private const string Before = "a\nb\nc\nd\ne\n";

    [Fact]
    public void A_changed_hunk_goes_back_and_the_others_stay()
    {
        var after = "a\nB\nc\nd\nE\n"; // b → B (line 2), e → E (line 5)
        Assert.Equal("a\nb\nc\nd\nE\n", HunkDrop.Apply(Before, after, [new Hunk(2, 2, 2, 2)]));
        Assert.Equal(Before, HunkDrop.Apply(Before, after, [new Hunk(2, 2, 2, 2), new Hunk(5, 5, 5, 5)]));
    }

    [Fact]
    public void Added_lines_go_and_removed_lines_come_back()
    {
        var added = "a\nb\nnew1\nnew2\nc\nd\ne\n"; // inserted after old line 2
        Assert.Equal(Before, HunkDrop.Apply(Before, added, [new Hunk(2, 0, 3, 4)]));
        var removed = "a\nd\ne\n"; // b and c went; they were after new line 1
        Assert.Equal(Before, HunkDrop.Apply(Before, removed, [new Hunk(2, 3, 1, 0)]));
    }

    [Fact]
    public void Hunks_of_different_sizes_keep_their_lines_apart()
    {
        var after = "x\ny\nz\na\nb\nc\n"; // three lines added at the top, d and e removed at the end
        var drops = new[] { new Hunk(0, 0, 1, 3), new Hunk(4, 5, 6, 0) };
        Assert.Equal("a\nb\nc\nd\ne\n", HunkDrop.Apply(Before, after, drops));
        Assert.Equal("a\nb\nc\n", HunkDrop.Apply(Before, after, [drops[0]]));
        Assert.Equal("x\ny\nz\na\nb\nc\nd\ne\n", HunkDrop.Apply(Before, after, [drops[1]]));
    }

    [Fact]
    public void Line_endings_are_kept()
    {
        var before = "a\r\nb\r\nc";
        var after = "a\r\nB\r\nc\r\nd";
        Assert.Equal("a\r\nb\r\nc\r\nd", HunkDrop.Apply(before, after, [new Hunk(2, 2, 2, 2)]));
        // The old last line (no ending) is followed by a kept one now: it gets the file's ending.
        Assert.Equal("a\r\nB\r\nc", HunkDrop.Apply(before, after, [new Hunk(3, 3, 3, 4)]));
    }

    [Fact]
    public void The_subject_counts_the_hunks()
    {
        Assert.Equal("Drop 1 hunk of \"Fix\"", HunkDrop.Subject(1, "Fix"));
        Assert.Equal("Drop 3 hunks of \"Fix\"", HunkDrop.Subject(3, "Fix"));
        Assert.Equal("12\u201319", new Hunk(10, 11, 12, 19).Lines);
        Assert.Equal("after 41", new Hunk(42, 44, 41, 0).Lines);
    }
}
