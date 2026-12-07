using Crew.Core.Activity;
using Crew.Core.Jira;
using Crew.Core.State;

namespace Crew.Core.Tests;

public class ActivityFeedTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 18, 0, 0, TimeSpan.Zero);
    private static readonly JiraUser Ahmad = new("a1", "Ahmad Hammoud");
    private static readonly JiraUser Marwa = new("m1", "Marwa");

    private static CrewEvent Ev(string id, EventKind kind, string key, JiraUser member, double hoursAgo,
        string? from = null, string? to = null, JiraUser? actor = null) =>
        new(id, key, "Summary", kind, member, actor ?? member, from, to, Now.AddHours(-hoursAgo), false);

    [Fact]
    public void Fold_JoinsRepliesInARow_ByTheSamePersonOnTheSameIssue()
    {
        var items = ActivityFeed.Fold([
            Ev("comment:4", EventKind.Replied, "P-1127", Ahmad, 1, to: "fourth"),
            Ev("comment:3", EventKind.Replied, "P-1127", Ahmad, 2, to: "third"),
            Ev("comment:2", EventKind.Replied, "P-1127", Ahmad, 3, to: "second"),
            Ev("comment:1", EventKind.Replied, "P-1127", Ahmad, 4, to: "first"),
        ]);

        var item = Assert.Single(items);
        Assert.Equal(4, item.Count);
        Assert.Equal("comment:4", item.Latest.HistoryId); // the quote shows the newest
        Assert.Equal("comment:1", item.Key);              // the key is the oldest
        Assert.Equal("4", item.CommentId);
        Assert.Equal("+3", ActivityFeed.FoldLabel(item));
    }

    [Fact]
    public void Fold_KeepsTheKey_WhenANewerReplyFoldsIn()
    {
        var before = ActivityFeed.Fold([Ev("comment:1", EventKind.Replied, "P-1", Ahmad, 2, to: "a")]);
        var after = ActivityFeed.Fold([
            Ev("comment:2", EventKind.Replied, "P-1", Ahmad, 1, to: "b"),
            Ev("comment:1", EventKind.Replied, "P-1", Ahmad, 2, to: "a"),
        ]);

        Assert.Equal(before[0].Key, after[0].Key);
    }

    [Fact]
    public void Fold_SplitsOnAnotherIssue_PersonKindOrAnEventBetween()
    {
        var items = ActivityFeed.Fold([
            Ev("comment:5", EventKind.Replied, "P-1", Ahmad, 1, to: "a"),
            Ev("comment:4", EventKind.Replied, "P-2", Ahmad, 2, to: "b"),   // other issue
            Ev("comment:3", EventKind.Replied, "P-2", Marwa, 3, to: "c"),   // other person
            Ev("comment:2", EventKind.Commented, "P-2", Marwa, 4, to: "d"), // other kind
            Ev("h:1", EventKind.StatusChanged, "P-2", Marwa, 5, "In Progress", "In Review"),
            Ev("comment:1", EventKind.Commented, "P-2", Marwa, 6, to: "e"), // not next to comment:2
        ]);

        Assert.Equal(6, items.Count);
        Assert.All(items, i => Assert.Equal(1, i.Count));
    }

    [Fact]
    public void Fold_NeverJoinsStatusChanges()
    {
        var items = ActivityFeed.Fold([
            Ev("h:2", EventKind.StatusChanged, "P-1", Ahmad, 1, "To Do", "In Progress"),
            Ev("h:1", EventKind.StatusChanged, "P-1", Ahmad, 2, "New", "To Do"),
        ]);

        Assert.Equal(2, items.Count);
    }

    [Fact]
    public void Fold_GivesEachRowItsOwnKey_WhenOneJiraChangeHoldsSeveralEvents()
    {
        // A reassignment: Marwa unassigned and Ahmad assigned under one history id, plus a status change in it.
        var items = ActivityFeed.Fold([
            Ev("22108", EventKind.Assigned, "P-1", Ahmad, 1),
            Ev("22108", EventKind.Unassigned, "P-1", Marwa, 1),
            Ev("22108", EventKind.StatusChanged, "P-1", Ahmad, 1, "In DEV QA", "In QA"),
            Ev("22108", EventKind.Assigned, "P-2", Ahmad, 1),
        ]);

        Assert.Equal(["22108", "22108|Unassigned", "22108|StatusChanged", "22108|Assigned"], items.Select(i => i.Key));
        Assert.Equal(items.Count, items.Select(i => i.Key).Distinct().Count());
    }

    [Fact]
    public void FoldLabel_CountsTimes_WhenTheNewestHasNoText()
    {
        var item = Assert.Single(ActivityFeed.Fold([
            Ev("comment:2", EventKind.Replied, "P-1", Ahmad, 1, to: ""),
            Ev("comment:1", EventKind.Replied, "P-1", Ahmad, 2, to: "image only"),
        ]));

        Assert.Null(item.Quote);
        Assert.Equal("2×", ActivityFeed.FoldLabel(item));
    }

    [Fact]
    public void StatusTab_ShowsOnlyStatusChanges()
    {
        var items = ActivityFeed.Fold([
            Ev("h:1", EventKind.StatusChanged, "P-1", Ahmad, 1, "New", "To Do"),
            Ev("comment:1", EventKind.Replied, "P-2", Ahmad, 2, to: "a"),
            Ev("h:2", EventKind.Assigned, "P-3", Marwa, 3),
            Ev("h:3", EventKind.Started, "P-4", Marwa, 4, "To Do", "In Progress"),
        ]);

        Assert.Equal(["h:1", "h:3"], items.Where(i => ActivityFeed.Shows(i, ActivityTab.Status)).Select(i => i.Key));
        Assert.Equal(4, items.Count(i => ActivityFeed.Shows(i, ActivityTab.All)));
    }

    [Fact]
    public void ByDay_GroupsUnderTodayYesterdayAndDates_InTheGivenZone()
    {
        var items = ActivityFeed.Fold([
            Ev("h:1", EventKind.Assigned, "P-1", Ahmad, 2),   // 16:00 UTC on 5 Dec
            Ev("h:2", EventKind.Assigned, "P-2", Ahmad, 20),  // 22:00 UTC on 4 Dec
            Ev("h:3", EventKind.Assigned, "P-3", Ahmad, 50),  // 16:00 UTC on 3 Dec
        ]);

        var utc = ActivityFeed.ByDay(items, Now, TimeZoneInfo.Utc);
        Assert.Equal(["Today", "Yesterday", "Thu 3 Dec"], utc.Select(d => d.Label));

        // Three hours ahead, 22:00 on the 4th is already the 5th: it moves under Today.
        var plus3 = TimeZoneInfo.CreateCustomTimeZone("plus3", TimeSpan.FromHours(3), "plus3", "plus3");
        Assert.Equal([2, 1], ActivityFeed.ByDay(items, Now, plus3).Select(d => d.Items.Count));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("   ", null)]
    [InlineData("Short one", "“Short one”")]
    [InlineData("Clarified Requirements:\n  the API returns 404", "“Clarified Require…”")]
    public void Quote_IsOneShortLine(string? text, string? expected) =>
        Assert.Equal(expected, ActivityFeed.Quote(text));

    [Theory]
    [InlineData(0.5, "now")]
    [InlineData(5, "5m")]
    [InlineData(120, "2h")]
    [InlineData(60 * 26, "1d")]
    public void Time_IsCompact(double minutesAgo, string expected) =>
        Assert.Equal(expected, ActivityFeed.Time(Now.AddMinutes(-minutesAgo), Now));

    [Fact]
    public void IssueNumber_DropsTheProjectKey() =>
        Assert.Equal("1127", ActivityFeed.Fold([Ev("h:1", EventKind.Assigned, "PROJ-1127", Ahmad, 1)])[0].IssueNumber);
}
