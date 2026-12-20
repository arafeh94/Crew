using Crew.Core.Git;
using Xunit;

namespace Crew.Core.Tests;

/// <summary>A stash as the Stashes list shows it: git's wording taken off, and the message Crew stashes with.</summary>
public class StashFaceTests
{
    [Theory]
    [InlineData("On dev: WIP on dev", "dev", "WIP on dev")]
    [InlineData("On feature/login: main.py, models.py", "feature/login", "main.py, models.py")]
    [InlineData("WIP on dev: 1a2b3c4 Add tests", "dev", "Add tests")]
    [InlineData("index on main: 1a2b3c4d5e Fix: the login", "main", "Fix: the login")]
    [InlineData("something else", "", "something else")]
    public void Git_s_wording_is_taken_off(string message, string branch, string title)
    {
        var face = new StashEntry("stash@{0}", message, DateTimeOffset.Now).Face();

        Assert.Equal((branch, title), face);
    }

    [Fact]
    public void Crew_s_stash_message_names_the_files()
    {
        Assert.Equal("Uncommitted changes", StashEntry.MessageFor([]));
        Assert.Equal("main.py", StashEntry.MessageFor(["app/main.py"]));
        Assert.Equal("main.py, models.py", StashEntry.MessageFor(["app/main.py", "app/models.py"]));
        Assert.Equal("main.py, models.py and 2 more", StashEntry.MessageFor(["app/main.py", "app/models.py", "a.txt", "b/c.md"]));
    }
}
