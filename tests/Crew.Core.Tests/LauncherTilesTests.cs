using Crew.Core.Widgets;

namespace Crew.Core.Tests;

public class LauncherTilesTests
{
    private static readonly (string Id, string Name)[] Widgets =
    [
        ("timer", "Timer"),
        ("notes", "notes"),
        ("standup", "Daily standup"),
        ("pr", "Pull requests"),
        ("cafe", "Café orders"),
        ("sprint", "Sprint timeline"),
    ];

    [Fact]
    public void Nothing_typed_shows_every_widget_by_name_ignoring_case_and_the_Marketplace_last()
    {
        Assert.Equal(
            ["cafe", "standup", "notes", "pr", "sprint", "timer", LauncherTiles.Marketplace],
            LauncherTiles.Show(Widgets, ""));
        Assert.Equal(LauncherTiles.Show(Widgets, ""), LauncherTiles.Show(Widgets, null));
        Assert.Equal(LauncherTiles.Show(Widgets, ""), LauncherTiles.Show(Widgets, "   "));
    }

    [Fact]
    public void The_same_name_twice_keeps_both_in_id_order_and_a_widget_listed_twice_shows_once()
    {
        var tiles = LauncherTiles.Show([("b", "Notes"), ("a", "Notes"), ("b", "Notes")], "");
        Assert.Equal(["a", "b", LauncherTiles.Marketplace], tiles);
    }

    [Fact]
    public void Typing_keeps_only_the_names_that_have_it_ignoring_case()
    {
        Assert.Equal(["notes", LauncherTiles.Marketplace], LauncherTiles.Show(Widgets, "NOT"));
        Assert.Equal(["pr", LauncherTiles.Marketplace], LauncherTiles.Show(Widgets, " requests "));
    }

    [Fact]
    public void Accents_are_ignored()
    {
        Assert.Equal(["cafe", LauncherTiles.Marketplace], LauncherTiles.Show(Widgets, "cafe"));
        Assert.Equal(["cafe", LauncherTiles.Marketplace], LauncherTiles.Show(Widgets, "CAFÉ"));
    }

    [Fact]
    public void Names_that_start_with_it_come_first_then_a_word_that_starts_with_it_then_the_rest()
    {
        (string, string)[] widgets = [("a", "Overtime"), ("b", "Sprint timer"), ("c", "Timeline"), ("d", "Team time")];
        // "Timeline" starts with it; "Sprint timer" and "Team time" have a word that does (by name); "Overtime" has it inside.
        Assert.Equal(["c", "b", "d", "a", LauncherTiles.Marketplace], LauncherTiles.Show(widgets, "time"));
    }

    [Fact]
    public void A_name_with_the_text_inside_and_at_a_word_counts_its_best_place()
    {
        (string, string)[] widgets = [("a", "Anytime planner"), ("b", "Sometime time")];
        // "Sometime time" has it inside "Sometime" and as the word "time": the word wins over "Anytime planner".
        Assert.Equal(["b", "a", LauncherTiles.Marketplace], LauncherTiles.Show(widgets, "time"));
    }

    [Fact]
    public void No_match_leaves_only_the_Marketplace()
    {
        Assert.Equal([LauncherTiles.Marketplace], LauncherTiles.Show(Widgets, "zzz"));
        Assert.Equal([LauncherTiles.Marketplace], LauncherTiles.Show([], ""));
    }

    [Theory]
    // 10 tiles, 4 to a row:  0 1 2 3 / 4 5 6 7 / 8 9
    [InlineData(-1, 1, 0, 0)] // the first arrow lights the first tile
    [InlineData(-1, 0, 1, 0)]
    [InlineData(0, 1, 0, 1)]
    [InlineData(3, 1, 0, 4)] // right off a row's end: the next row's first
    [InlineData(4, -1, 0, 3)] // left off a row's start: the row above's last
    [InlineData(0, -1, 0, 0)] // past the first: stays
    [InlineData(9, 1, 0, 9)] // past the last: stays
    [InlineData(1, 0, 1, 5)]
    [InlineData(5, 0, 1, 9)]
    [InlineData(6, 0, 1, 9)] // down onto a shorter last row: its last tile
    [InlineData(7, 0, 1, 9)]
    [InlineData(9, 0, 1, 9)] // the last row: stays
    [InlineData(9, 0, -1, 5)]
    [InlineData(2, 0, -1, 2)] // the first row: stays
    public void Arrows_move_the_highlight_through_the_grid(int at, int dx, int dy, int expected) =>
        Assert.Equal(expected, LauncherTiles.Move(at, 10, 4, dx, dy));

    [Fact]
    public void No_tiles_means_no_highlight_and_a_bad_column_count_counts_as_one()
    {
        Assert.Equal(-1, LauncherTiles.Move(0, 0, 4, 1, 0));
        Assert.Equal(1, LauncherTiles.Move(0, 3, 0, 0, 1));
        Assert.Equal(0, LauncherTiles.Move(7, 3, 4, 1, 0)); // a highlight no longer there starts again at the first
    }
}
