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

    [Fact]
    public void Auto_group_files_each_kind_in_its_folder_and_running_it_again_changes_nothing()
    {
        // a Backlog (utility), b Bug Hop (game), c Chess (game), d Sahra (no kind), e Quick Notes (utility), f Report (one report)
        var l = LauncherLayout.From(null);
        l.Sync([.. Installed, ("e", "Quick Notes"), ("f", "Weekly Standup")]);
        var kinds = new Dictionary<string, string?> { ["a"] = "utility", ["b"] = "game", ["c"] = "game", ["d"] = null, ["e"] = "utility", ["f"] = "report" };

        Assert.True(l.Group(kinds));

        var games = l.FolderOf("b")!;
        var tools = l.FolderOf("a")!;
        Assert.Equal("Games", l.NameOf(games));
        Assert.Equal(["b", "c"], l.Items(games));
        Assert.Equal("Utilities", l.NameOf(tools));
        Assert.Equal(["a", "e"], l.Items(tools));
        Assert.Equal([tools, games, "d", "f"], l.Top); // each folder where its kind's first widget was; d and the lone report stay

        l.MoveInFolder(games, "c", 0); // the owner's order in a folder holds
        Assert.False(l.Group(kinds));
        Assert.Equal(["c", "b"], l.Items(games));
    }

    [Fact]
    public void Auto_group_takes_a_widget_from_another_folder_and_ungroup_leaves_the_owners_folders()
    {
        var l = Fresh();
        var mine = l.Merge("d", "c")!; // the owner's folder: Chess and Sahra
        l.Rename(mine, "Fun");
        l.Group(new Dictionary<string, string?> { ["b"] = "game", ["c"] = "game" });

        var games = l.FolderOf("b")!;
        Assert.Equal(["b", "c"], l.Items(games));
        Assert.Null(l.FolderOf("d")); // its folder kept only Sahra, so it became Sahra again

        Assert.True(l.Ungroup(["Games", "Utilities"]));
        Assert.Equal(["a", "b", "c", "d"], l.Top);

        var fun = l.Merge("a", "d")!;
        l.Rename(fun, "Fun");
        Assert.False(l.Ungroup(["Games"]));
        Assert.Equal("Fun", l.NameOf(l.FolderOf("a")!));
    }

    [Fact]
    public void Kinds_name_their_folders()
    {
        Assert.Equal("Games", LauncherLayout.KindName("game"));
        Assert.Equal("Utilities", LauncherLayout.KindName("utility"));
        Assert.Equal("Widgets", LauncherLayout.KindName("widget"));
    }
}
