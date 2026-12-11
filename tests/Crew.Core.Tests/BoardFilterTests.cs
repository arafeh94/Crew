using Crew.Core.Board;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Tests;

public class BoardFilterTests
{
    private static CrewSettings S(Action<CrewSettings>? f = null)
    {
        var s = new CrewSettings
        {
            ProjectKeys = ["PROJ"],
            Team = [new("a1", "Ann"), new("b1", "Bob")],
            InProgressStatuses = ["In Progress"],
        };
        f?.Invoke(s);
        return s;
    }

    private static JiraIssue I(string key, string? type) =>
        new(key, "s", "In Progress", null, null, DateTimeOffset.UtcNow, null, 0, 0, Type: type);

    [Fact]
    public void Group_LimitsBoardToItsMembers_AndSurvivesSaving()
    {
        var s = S(x =>
        {
            x.Team = [new("a1", "Ann", "Backend"), new("b1", "Bob", "Mobile"), new("c1", "Cat", "backend ")];
            x.BoardGroup = "Backend";
        });
        Assert.Equal(["Backend", "Mobile"], TeamGroups.Names(s.Team));
        Assert.Equal(["a1", "c1"], BoardFilter.Shown(s).Select(m => m.AccountId));
        Assert.Contains("assignee in (\"a1\",\"c1\")", BoardFilter.Jql(S(x => { x.Team = s.Team; x.BoardGroup = "Backend"; x.BoardStatus = "To Do"; })));
        Assert.Equal(3, BoardFilter.Shown(S(x => { x.Team = s.Team; x.BoardGroup = "Gone"; })).Count); // empty group: everyone

        var path = Path.Combine(Path.GetTempPath(), "crew-groups-" + Guid.NewGuid().ToString("N")[..8] + ".json");
        try
        {
            var store = new SettingsStore(path);
            store.Save(s);
            var back = store.Load();
            Assert.Equal("Mobile", back.Team.Single(m => m.AccountId == "b1").Group);
            Assert.Equal("Backend", back.BoardGroup);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Default_is_in_progress_from_the_snapshot_other_statuses_search()
    {
        Assert.Equal("In Progress", BoardFilter.Status(S()));
        Assert.Equal("In Progress", BoardFilter.Status(S(s => s.BoardStatus = "working"))); // old saved key
        Assert.Equal("In Progress", BoardFilter.Status(S(s => s.BoardStatus = "done"))); // also an old key...
        Assert.Equal("Done", BoardFilter.Status(S(s => s.BoardStatus = "Done"))); // ...but this is Jira's status
        Assert.False(BoardFilter.NeedsSearch(S()));
        Assert.True(BoardFilter.NeedsSearch(S(s => s.BoardMineOnly = true)));
        Assert.True(BoardFilter.NeedsSearch(S(s => s.BoardStatus = "To Do")));
    }

    [Theory]
    [InlineData("To Do")]
    [InlineData("Under Refinement")]
    [InlineData("In Progress")]
    public void Jql_filters_exactly_on_the_status(string status) =>
        Assert.Contains(" AND status = \"" + status + "\" ORDER BY", BoardFilter.Jql(S(s => s.BoardStatus = status)));

    [Fact]
    public void All_has_no_status_condition()
    {
        var all = S(s => s.BoardStatus = BoardFilter.All);
        Assert.True(BoardFilter.NeedsSearch(all));
        Assert.EndsWith("assignee in (\"a1\",\"b1\") ORDER BY updated DESC", BoardFilter.Jql(all));
    }

    [Fact]
    public void Custom_filters_combine_statuses_and_round_trip()
    {
        var filters = BoardFilter.ParseCustom("Review & QA: In Review, In QA, in qa\r\n\r\nbad line\r\nEmpty:\r\nLater: Planned");
        Assert.Equal(["Review & QA", "Later"], filters.Select(f => f.Name));
        Assert.Equal(["In Review", "In QA"], filters[0].Statuses);
        Assert.Equal(filters, BoardFilter.ParseCustom(BoardFilter.FormatCustom(filters)), new FilterComparer());

        var s = S(x => { x.CustomStatusFilters = filters; x.BoardStatus = BoardFilter.CustomTag + "review & qa"; });
        Assert.Contains(" AND status in (\"In Review\",\"In QA\") ORDER BY", BoardFilter.Jql(s));
        Assert.Equal("In Progress", BoardFilter.Status(S(x => x.BoardStatus = BoardFilter.CustomTag + "Gone")));
    }

    private sealed class FilterComparer : IEqualityComparer<StatusFilter>
    {
        public bool Equals(StatusFilter? a, StatusFilter? b) => a!.Name == b!.Name && a.Statuses.SequenceEqual(b.Statuses);
        public int GetHashCode(StatusFilter f) => f.Name.GetHashCode();
    }

    [Fact]
    public void Statuses_are_offered_in_workflow_order()
    {
        var list = new[] { new JiraStatus("Done", "done"), new JiraStatus("In Review", "indeterminate"), new JiraStatus("To Do", "new"), new JiraStatus("In Progress", "indeterminate"), new JiraStatus("to do", "new") };
        Assert.Equal(["To Do", "In Progress", "In Review", "Done"], BoardFilter.Ordered(list).Select(x => x.Name));
    }

    [Fact]
    public void Jql_Who()
    {
        Assert.StartsWith("project in (\"PROJ\") AND assignee in (\"a1\",\"b1\") AND", BoardFilter.Jql(S()));
        Assert.Contains("AND assignee = currentUser() AND", BoardFilter.Jql(S(s => s.BoardMineOnly = true)));
        Assert.Contains("AND assignee = \"b1\" AND", BoardFilter.Jql(S(s => s.BoardMember = "b1")));
    }

    [Fact]
    public void Unassigned_SearchesIssuesWithNoAssignee()
    {
        var u = S(s => s.BoardUnassigned = true);
        Assert.True(BoardFilter.NeedsSearch(u));
        Assert.Contains("AND assignee is EMPTY AND status = \"In Progress\" ORDER BY", BoardFilter.Jql(u));
        Assert.False(BoardFilter.Unassigned(S(s => { s.BoardUnassigned = true; s.BoardMineOnly = true; })));
    }

    [Fact]
    public void Types_AndByType()
    {
        var issues = new[] { I("P-1", "Bug"), I("P-2", "Task"), I("P-3", "bug"), I("P-4", null) };
        Assert.Equal(["Bug", "Story", "Task"], BoardFilter.Types(issues, ["Story"]));
        Assert.Equal(["P-1", "P-3"], BoardFilter.ByView(issues, S(s => s.BoardType = "BUG"), DateTimeOffset.Now).Select(i => i.Key));
        Assert.Equal(4, BoardFilter.ByView(issues, S(), DateTimeOffset.Now).Count);
    }
}

public class BoardSearchTests
{
    private static Crew.Core.Jira.JiraIssue I(string key, string summary, string status, string? type, string? who) =>
        new(key, summary, status, who is null ? null : new Crew.Core.Jira.JiraUser("x", who), "Medium", DateTimeOffset.UtcNow, null, 0, 0, Type: type);

    [Fact]
    public void Every_word_must_match_any_field()
    {
        var issues = new[]
        {
            I("INSTRUCT-1075", "Intelligence Hub: login activity", "Won't Do", "Task", null),
            I("INSTRUCT-239", "Translation missing", "Won't Do", "Bug", "Layla Hammoud"),
            I("INSTRUCT-14", "Prompt engineering", "Under Refinement", "Task", null),
        };
        Assert.Equal(3, Crew.Core.Board.BoardFilter.BySearch(issues, "  ").Count);
        Assert.Equal(["INSTRUCT-1075"], Crew.Core.Board.BoardFilter.BySearch(issues, "hub LOGIN").Select(i => i.Key));
        Assert.Equal(["INSTRUCT-239"], Crew.Core.Board.BoardFilter.BySearch(issues, "bug layla").Select(i => i.Key));
        Assert.Equal(["INSTRUCT-14"], Crew.Core.Board.BoardFilter.BySearch(issues, "refinement").Select(i => i.Key));
        Assert.Empty(Crew.Core.Board.BoardFilter.BySearch(issues, "hub bug"));
    }

    [Fact]
    public void An_edit_made_in_Crew_shows_over_older_copies_until_Jira_has_a_newer_one()
    {
        var now = DateTimeOffset.UtcNow;
        var issue = I("INSTRUCT-1097", "Skill packages", "In Review", "Task", "Marwa");
        var edit = new Crew.Core.Board.IssuePatch("INSTRUCT-1097") { Status = "Done", StatusCategory = "done", StatusChanged = now, Summary = "Renamed" };
        var edits = new Dictionary<string, Crew.Core.Board.BoardEdit>(StringComparer.OrdinalIgnoreCase) { ["instruct-1097"] = new(edit, issue.Updated, now) };

        var moved = Assert.Single(Crew.Core.Board.BoardFilter.WithEdits([issue], edits, now.AddSeconds(5)));
        Assert.Equal(("Done", "Renamed", (DateTimeOffset?)now), (moved.Status, moved.Summary, moved.StatusCategoryChanged));
        var review = new Crew.Core.Settings.CrewSettings { BoardStatus = "In Review" };
        Assert.Empty(Crew.Core.Board.BoardFilter.StillMatching(Crew.Core.Board.BoardFilter.WithEdits([issue], edits, now), review));

        // Jira's copy after the edit (or a later change by someone else) shows as Jira has it.
        var newer = issue with { Updated = issue.Updated.AddSeconds(1), Status = "In QA" };
        Assert.Equal("In QA", Crew.Core.Board.BoardFilter.WithEdits([newer], edits, now)[0].Status);
        // And an edit is never held for long.
        Assert.Equal("In Review", Crew.Core.Board.BoardFilter.WithEdits([issue], edits, now + Crew.Core.Board.BoardFilter.EditShownFor)[0].Status);
    }

    [Fact]
    public void Search_results_that_moved_on_are_dropped()
    {
        var issues = new[]
        {
            I("INSTRUCT-1041", "Input length", "In Review", "Bug", "Fouad"),
            I("INSTRUCT-1097", "Skill packages", "Done", "Task", "Marwa"), // just moved; Jira's index still says In Review
        };
        var review = new Crew.Core.Settings.CrewSettings { BoardStatus = "In Review" };
        Assert.Equal(["INSTRUCT-1041"], Crew.Core.Board.BoardFilter.StillMatching(issues, review).Select(i => i.Key));

        var unassigned = new Crew.Core.Settings.CrewSettings { BoardStatus = Crew.Core.Board.BoardFilter.All, BoardUnassigned = true };
        Assert.Empty(Crew.Core.Board.BoardFilter.StillMatching(issues, unassigned)); // both have someone now
    }
}
