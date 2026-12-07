using Crew.Core.Board;
using Crew.Core.Jira;
using Xunit;

namespace Crew.Core.Tests;

public class BoardPinsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);

    private static JiraIssue I(string key, string status = "In Progress") => new(key, key, status, null, null, T0, T0, 0, 0);

    private static readonly Dictionary<string, JiraIssue> None = new(StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void Toggle_pins_last_unpins_and_keeps_keys_clean()
    {
        var pins = BoardPins.Toggle(["p-1", "junk", "P-1"], " p-2 ");
        Assert.Equal(["P-1", "P-2"], pins);
        Assert.Equal(["P-2"], BoardPins.Toggle(pins, "p-1"));
        Assert.Equal(["P-1", "P-2"], BoardPins.Toggle(pins, "not a key"));
        Assert.True(BoardPins.Has(pins, "p-2"));
    }

    [Fact]
    public void Split_takes_pins_off_the_board_in_pin_order()
    {
        var (pinned, rest) = BoardPins.Split([I("P-1"), I("P-2"), I("P-3")], ["P-3", "p-1"], None);
        Assert.Equal(["P-3", "P-1"], pinned.Select(i => i.Key));
        Assert.Equal(["P-2"], rest.Select(i => i.Key));
    }

    [Fact]
    public void Split_shows_a_pin_off_the_board_from_its_own_read_and_prefers_the_board_copy()
    {
        var held = new Dictionary<string, JiraIssue>(StringComparer.OrdinalIgnoreCase) { ["P-9"] = I("P-9", "Done"), ["P-1"] = I("P-1", "Old") };
        var (pinned, rest) = BoardPins.Split([I("P-1"), I("P-2")], ["P-9", "P-1", "P-404"], held);
        Assert.Equal([("P-9", "Done"), ("P-1", "In Progress")], pinned.Select(i => (i.Key, i.Status)));
        Assert.Equal(["P-2"], rest.Select(i => i.Key));
    }

    [Fact]
    public void Missing_is_the_pins_neither_on_the_board_nor_read()
    {
        var held = new Dictionary<string, JiraIssue>(StringComparer.OrdinalIgnoreCase) { ["P-9"] = I("P-9") };
        Assert.Equal(["P-404"], BoardPins.Missing(["P-1", "P-9", "p-404", "junk"], [I("P-1")], held));
    }

    [Fact]
    public void Jql_asks_for_the_keys_whatever_their_status()
    {
        Assert.Equal("key in (\"P-1\",\"AB-22\")", BoardPins.Jql(["p-1", "AB-22", "x\" OR 1=1"]));
    }
}
