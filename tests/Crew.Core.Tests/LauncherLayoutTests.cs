using Crew.Core.Widgets;
using Xunit;

namespace Crew.Core.Tests;

public class LauncherLayoutTests
{
    private static readonly (string, string)[] Installed = [("c", "Chess"), ("a", "Backlog"), ("b", "Bug Hop"), ("d", "Sahra")];

    private static LauncherLayout Fresh()
    {
        var l = LauncherLayout.From(null);
        l.Sync(Installed);
        return l;
    }

    [Fact]
    public void A_new_layout_lists_every_widget_by_name()
    {
        Assert.Equal(["a", "b", "c", "d"], Fresh().Top);
    }

    [Fact]
    public void Moving_reorders_the_top_level()
    {
        var l = Fresh();
        Assert.True(l.Move("d", 0));
        Assert.Equal(["d", "a", "b", "c"], l.Top);
        Assert.False(l.Move("d", 0));
        Assert.True(l.Move("d", 99)); // clamped to the end
        Assert.Equal(["a", "b", "c", "d"], l.Top);
    }

    [Fact]
    public void Dropping_a_widget_on_another_makes_a_folder_in_the_targets_place()
    {
        var l = Fresh();
        var folder = l.Merge("d", "b");
        Assert.NotNull(folder);
        Assert.True(LauncherLayout.IsFolder(folder!));
        Assert.Equal(["a", folder, "c"], l.Top);
        Assert.Equal(["b", "d"], l.Items(folder!));
        Assert.Equal(LauncherLayout.DefaultFolderName, l.NameOf(folder!));
        Assert.Equal(folder, l.FolderOf("d"));
        Assert.Equal(["a", "b", "d", "c"], l.Widgets);
        // Onto a folder: in it, last.
        Assert.Equal(folder, l.Merge("a", folder!));
        Assert.Equal(["b", "d", "a"], l.Items(folder!));
        // A folder can't go in anything, a widget not on itself.
        Assert.Null(l.Merge(folder!, "c"));
        Assert.Null(l.Merge("c", "c"));
    }

    [Fact]
    public void Taking_the_last_but_one_widget_out_turns_the_folder_back_into_a_widget()
    {
        var l = Fresh();
        var folder = l.Merge("d", "b")!;
        Assert.True(l.MoveInFolder(folder, "d", 0));
        Assert.Equal(["d", "b"], l.Items(folder));
        Assert.True(l.TakeOut("d"));
        Assert.Equal(["a", "b", "d", "c"], l.Top); // the folder became b, d just after it
        Assert.Null(l.FolderOf("b"));
        Assert.Equal("", l.NameOf(folder));
    }

    [Fact]
    public void Folders_rename_and_round_trip_through_settings()
    {
        var l = Fresh();
        var folder = l.Merge("c", "a")!;
        Assert.True(l.Rename(folder, "  Games  "));
        Assert.False(l.Rename(folder, "   "));
        Assert.False(l.Rename(folder, "Games"));
        var back = LauncherLayout.From(l.ToSettings());
        Assert.Equal(l.Top, back.Top);
        Assert.Equal(["a", "c"], back.Items(folder));
        Assert.Equal("Games", back.NameOf(folder));
    }

    [Fact]
    public void Sync_drops_uninstalled_widgets_and_adds_new_ones_last()
    {
        var l = Fresh();
        var folder = l.Merge("b", "a")!;
        Assert.True(l.Sync([("a", "Backlog"), ("c", "Chess"), ("d", "Sahra"), ("e", "Connect"), ("f", "Arcade")]));
        // b left: the folder of one is a again; new ones last, by name.
        Assert.Equal(["a", "c", "d", "f", "e"], l.Top);
        Assert.Equal("", l.NameOf(folder));
        Assert.False(l.Sync([("a", "Backlog"), ("c", "Chess"), ("d", "Sahra"), ("e", "Connect"), ("f", "Arcade")]));
    }

    [Fact]
    public void Bad_saved_entries_are_left_out()
    {
        var saved = new List<LauncherEntry>
        {
            new() { Id = "a" },
            new() { Id = "a" }, // twice
            new() { Id = "" },
            new() { Id = "not-a-folder-id", Items = ["b", "c"] },
            new() { Id = LauncherLayout.FolderPrefix + "1", Name = "", Items = ["b", "a", "c"] }, // a already placed
            new() { Id = LauncherLayout.FolderPrefix + "2", Items = ["d"] }, // one widget: becomes d
        };
        var l = LauncherLayout.From(saved);
        Assert.Equal(["a", LauncherLayout.FolderPrefix + "1", "d"], l.Top);
        Assert.Equal(["b", "c"], l.Items(LauncherLayout.FolderPrefix + "1"));
        Assert.Equal(LauncherLayout.DefaultFolderName, l.NameOf(LauncherLayout.FolderPrefix + "1"));
    }
}
