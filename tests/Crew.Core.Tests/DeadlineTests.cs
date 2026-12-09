using Crew.Core.Board;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Tests;

public class DeadlineTests
{
    private static readonly DateOnly Today = new(2026, 12, 9); // a Wednesday

    [Fact]
    public void Board_ReadsOnOneLine()
    {
        Assert.Equal("Today", Deadline.Board(Today, Today));
        Assert.Equal("In 2d", Deadline.Board(Today.AddDays(2), Today));
        Assert.Equal("In 1d", Deadline.Board(Today.AddDays(1), Today));
        Assert.Equal("Late 5d", Deadline.Board(Today.AddDays(-5), Today));
        Assert.Equal("In 29d", Deadline.Board(Today.AddDays(29), Today));
        Assert.Equal("Late 2m", Deadline.Board(Today.AddDays(-65), Today));
        Assert.Equal("In 1y", Deadline.Board(Today.AddDays(400), Today));
    }

    [Fact]
    public void Long_AndAfter()
    {
        Assert.Equal("Fri, Dec 11", Deadline.Long(Today.AddDays(2)));
        Assert.Equal("· in 2 days", Deadline.After(Today.AddDays(2), Today));
        Assert.Equal("· today", Deadline.After(Today, Today));
        Assert.Equal("· 1d late", Deadline.After(Today.AddDays(-1), Today));
    }

    [Fact]
    public void Tone_LateTodayLater()
    {
        Assert.Equal(DueTone.Late, Deadline.Tone(Today.AddDays(-1), Today));
        Assert.Equal(DueTone.Today, Deadline.Tone(Today, Today));
        Assert.Equal(DueTone.Later, Deadline.Tone(Today.AddDays(1), Today));
    }

    private static readonly JiraUser Me = new("me", "Me"), Other = new("o", "Other");

    private static JiraIssue I(string key, DateOnly? due, JiraUser? assignee = null, JiraUser? reporter = null, string cat = "indeterminate",
        Dictionary<string, IReadOnlyList<string>>? roles = null, string status = "In Progress") =>
        new(key, "s", status, assignee, null, DateTimeOffset.UnixEpoch, null, 0, 0, StatusCategory: cat, Reporter: reporter, Roles: roles, Due: due);

    [Fact]
    public void Mine_AnyRole_NearestFirst_NoDueLast_WaitingWhenAssignee()
    {
        var issues = new[]
        {
            I("A-1", Today.AddDays(5), assignee: Me),
            I("A-2", null, reporter: Me),
            I("A-3", Today.AddDays(-2), assignee: Other, roles: new() { ["customfield_10050"] = ["me"] }),
            I("A-4", Today, assignee: Other, reporter: Other),                    // not mine
            I("A-5", Today.AddDays(-9), assignee: Me, cat: "done"),               // done: left out
        };
        var mine = MyDeadlines.Of(issues, "me", new Dictionary<string, string> { ["customfield_10050"] = "QA" });
        Assert.Equal(["A-3", "A-1", "A-2"], mine.Select(d => d.Issue.Key));
        Assert.Equal(["QA"], mine[0].Roles);
        Assert.False(mine[0].WaitingForMe);
        Assert.True(mine[1].WaitingForMe);
        Assert.Equal(["Reporter"], mine[2].Roles);
    }

    [Fact]
    public void Mine_LeavesOut_TheDonePhase_ButNotOtherSections()
    {
        var s = new Crew.Core.Settings.CrewSettings
        {
            StatusSections = new()
            {
                ["Done"] = "Finish", ["Ready for Release"] = "Finish",
                ["Paused"] = "Stop", ["Cancelled"] = "Stop",
                ["In Progress"] = "Progression",
            },
        };
        var issues = new[]
        {
            I("A-1", Today, assignee: Me, status: "Ready for Release"), // with Done in Finish: left out
            I("A-2", Today, assignee: Me, status: "Paused"),            // Stop holds Cancelled, not a done status: kept
            I("A-3", Today, assignee: Me),                               // In Progress: kept
            I("A-4", Today, assignee: Me, status: "Planning"),           // in no section: kept
        };
        var mine = MyDeadlines.Of(issues, "me", donePhase: s.InDonePhase);
        Assert.Equal(["A-2", "A-3", "A-4"], mine.Select(d => d.Issue.Key));
    }

    [Fact]
    public void Jql_ListsEveryRoleFieldTheSearchesRead()
    {
        var jql = MyDeadlines.Jql(["PROJ", "OPS"], ["customfield_10050", "bad field"]);
        Assert.Equal("project in (\"PROJ\", \"OPS\") AND statusCategory != Done AND (assignee = currentUser() OR reporter = currentUser() OR cf[10050] = currentUser()) ORDER BY duedate ASC, updated DESC", jql);
    }
}
