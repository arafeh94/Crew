using System.Text.Json;
using Crew.Core.Widgets;

namespace Crew.Core.Tests;

public class WidgetButtonsTests
{
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Reads_buttons_with_their_places()
    {
        var b = WidgetButtons.Read(J("""
            [{"id":"log","place":"issue","icon":"","label":"Log time"},
             {"id":"log","place":"card","icon":""},
             {"id":"mute","place":"titlebar","icon":"","label":"Mute"}]
            """));
        Assert.Equal(3, b.Count);
        Assert.Equal(new WidgetButton("log", "issue", "", "Log time"), b[0]);
        Assert.Equal("log", b[1].Label); // no label: the id names it
        Assert.Equal("titlebar", b[2].Place);
    }

    [Theory]
    [InlineData("""[{"id":"a","icon":"x"}]""", "place")]
    [InlineData("""[{"id":"a","place":"sidebar","icon":"x"}]""", "place")]
    [InlineData("""[{"place":"tab","icon":"x"}]""", "id")]
    [InlineData("""[{"id":"a","place":"tab","icon":"xyz"}]""", "glyph")]
    [InlineData("""[{"id":"a","place":"tab","icon":"x"},{"id":"a","place":"tab","icon":"y"}]""", "two tab buttons")]
    [InlineData("""{"id":"a"}""", "list")]
    public void Rejects_bad_lists(string json, string says) =>
        Assert.Contains(says, Assert.Throws<ArgumentException>(() => WidgetButtons.Read(J(json))).Message);

    [Fact]
    public void At_most_three_per_place()
    {
        var four = "[" + string.Join(",", Enumerable.Range(0, 4).Select(i => $$"""{"id":"b{{i}}","place":"card","icon":"x"}""")) + "]";
        Assert.Contains("at most 3 card", Assert.Throws<ArgumentException>(() => WidgetButtons.Read(J(four))).Message);
        var spread = "[" + string.Join(",", ButtonPlaces.All.SelectMany(p => Enumerable.Range(0, 3).Select(i => $$"""{"id":"b{{i}}","place":"{{p}}","icon":"x"}"""))) + "]";
        Assert.Equal(ButtonPlaces.All.Count * 3, WidgetButtons.Read(J(spread)).Count);
    }

    [Fact]
    public void Tab_buttons_go_on_the_tab()
    {
        var b = WidgetButtons.Read(J("""[{"id":"toggle","icon":"","label":"Play"}]"""), ButtonPlaces.Tab);
        Assert.Equal("tab", Assert.Single(b).Place);
    }

    [Fact]
    public void Empty_or_null_clears()
    {
        Assert.Empty(WidgetButtons.Read(J("[]")));
        Assert.Empty(WidgetButtons.Read(J("null")));
        Assert.Empty(WidgetButtons.Read(default));
    }

    [Fact]
    public void Every_place_is_documented_with_its_payload()
    {
        var doc = WidgetPrompt.Reference();
        foreach (var p in ButtonPlaces.All) Assert.Contains($"| `{p}` |", doc);
        Assert.Contains("`button`", doc);
    }
}

public class NotificationKindsTests
{
    [Theory]
    [InlineData("Sam Astor commented on AB-12", "comment")]
    [InlineData("Sam Astor replied on AB-12", "comment")]
    [InlineData("Sam Astor moved AB-12: In Progress → In Review", "status")]
    [InlineData("Lee moved Sam Astor's AB-12: To Do → In Progress", "status")]
    [InlineData("AB-12 assigned to Sam Astor", "assigned")]
    [InlineData("Sam Astor unassigned from AB-12", "unassigned")]
    [InlineData("Sam Astor started AB-12", "started")]
    [InlineData("Music is ready", "other")]
    [InlineData("3 team updates", "other")]
    public void Reads_the_kind_from_the_title(string title, string kind) => Assert.Equal(kind, NotificationKinds.Of(title));

    [Fact]
    public void Every_kind_of_event_text_is_known()
    {
        // The titles EventText writes, one per kind of change: none falls through to "other".
        foreach (var kind in Enum.GetValues<Crew.Core.State.EventKind>().Where(k => k != Crew.Core.State.EventKind.Notice))
        foreach (var actor in new[] { "1", "2" }) // a move by the member themselves, and by someone else
        {
            var e = new Crew.Core.State.CrewEvent("h", "AB-12", "Fix it", kind, new Crew.Core.Jira.JiraUser("1", "Sam Astor"),
                new Crew.Core.Jira.JiraUser(actor, "Lee"), "In Progress", "In Review", DateTimeOffset.UtcNow, false);
            var (title, _) = Crew.Core.Changes.EventText.For(e);
            Assert.NotEqual("other", NotificationKinds.Of(title));
        }
    }
}

public class InboxButtonsTests
{
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Inbox_buttons_can_name_the_kinds_they_show_on()
    {
        var b = Assert.Single(WidgetButtons.Read(J("""[{"id":"chat","place":"inbox","icon":"x","label":"Jira Chat","kinds":["comment"]}]""")));
        Assert.True(b.ShowsOn("comment"));
        Assert.False(b.ShowsOn("status"));
        Assert.True(Assert.Single(WidgetButtons.Read(J("""[{"id":"all","place":"inbox","icon":"x"}]"""))).ShowsOn("status"));
    }

    [Theory]
    [InlineData("""[{"id":"a","place":"card","icon":"x","kinds":["comment"]}]""", "only for inbox")]
    [InlineData("""[{"id":"a","place":"inbox","icon":"x","kinds":["comments"]}]""", "isn't a notification kind")]
    [InlineData("""[{"id":"a","place":"inbox","icon":"x","kinds":"comment"}]""", "is a list")]
    public void Rejects_bad_kinds(string json, string says) =>
        Assert.Contains(says, Assert.Throws<ArgumentException>(() => WidgetButtons.Read(J(json))).Message);

    [Fact]
    public void Buttons_with_the_same_kinds_are_equal() =>
        Assert.Equal(WidgetButtons.Read(J("""[{"id":"a","place":"inbox","icon":"x","kinds":["comment"]}]""")),
            WidgetButtons.Read(J("""[{"id":"a","place":"inbox","icon":"x","kinds":["comment"]}]""")));
}

public class ButtonPathTests
{
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void A_button_can_draw_its_own_icon_from_a_path()
    {
        var b = Assert.Single(WidgetButtons.Read(J("""[{"id":"a","place":"comments","icon":"x","path":"M1,1 L15,1 L8,15 Z"}]""")));
        Assert.Equal("M1,1 L15,1 L8,15 Z", b.Path);
        // A path alone is enough: no glyph needed.
        Assert.Null(Assert.Single(WidgetButtons.Read(J("""[{"id":"a","place":"card","icon":"x"}]"""))).Path);
        Assert.Equal("", Assert.Single(WidgetButtons.Read(J("""[{"id":"a","place":"card","path":"M0,0 H16 V16 Z"}]"""))).Icon);
    }

    [Theory]
    [InlineData("""[{"id":"a","place":"card","path":"<svg/>"}]""", "path is SVG path data")]
    [InlineData("""[{"id":"a","place":"card"}]""", "or give a path")]
    public void Rejects_what_is_not_path_data(string json, string says) =>
        Assert.Contains(says, Assert.Throws<ArgumentException>(() => WidgetButtons.Read(J(json))).Message);

    [Fact]
    public void Rejects_paths_that_are_too_long()
    {
        var huge = "M0,0" + string.Concat(Enumerable.Repeat(" L1,1", 900));
        Assert.Contains("at most", Assert.Throws<ArgumentException>(() => WidgetButtons.Read(J($$"""[{"id":"a","place":"card","path":"{{huge}}"}]"""))).Message);
    }

    [Fact]
    public void A_changed_path_is_a_changed_button() =>
        Assert.NotEqual(new WidgetButton("a", "card", "x", "a", Path: "M0,0 Z"), new WidgetButton("a", "card", "x", "a", Path: "M1,1 Z"));

    [Fact]
    public void The_widget_reference_documents_every_place() =>
        Assert.All(ButtonPlaces.All, p => Assert.Contains($"| `{p}` |", WidgetPrompt.Reference()));
}
