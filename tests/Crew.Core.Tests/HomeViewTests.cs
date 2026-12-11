using Crew.Core.Board;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Tests;

public class HomeViewTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 10, 0, 0, TimeSpan.FromHours(2));

    private static CrewSettings S(Action<CrewSettings>? change = null)
    {
        var s = new CrewSettings
        {
            ProjectKeys = ["PROJ"],
            InProgressStatuses = ["In Progress"],
            Team = [new("a1", "Sara", "Dev"), new("b1", "Omar", "QA"), new("c1", "Lina", "Dev"), new("d1", "Adam", null)],
        };
        HomeViews.AddBuiltIn(s);
        change?.Invoke(s);
        return s;
    }

    private static JiraIssue I(string key, string type = "Task", string? priority = null, DateOnly? due = null, string? epic = null, int daysOld = 0, string category = "indeterminate") =>
        new(key, "t", "In Progress", null, priority, Now.AddDays(-daysOld), null, 0, 0, StatusCategory: category, Type: type, EpicKey: epic, Due: due);

    [Fact]
    public void The_two_built_in_views_are_what_the_clear_and_reset_buttons_did()
    {
        var s = S();
        Assert.Equal(["All", "In Progress"], s.HomeViews.Select(v => v.Name));
        Assert.All(s.HomeViews, v => Assert.True(HomeViews.BuiltIn(v)));
        Assert.Equal("In Progress", HomeViews.Shown(s)!.Name); // a board no one touched

        HomeViews.Show(s, s.HomeViews[0]);
        Assert.Equal(BoardFilter.All, BoardFilter.Status(s));
        Assert.Equal(BoardGrouping.None, BoardGrouping.Current(s));
        Assert.Equal("All", HomeViews.Shown(s)!.Name);

        HomeViews.AddBuiltIn(s); // only once
        Assert.Equal(2, s.HomeViews.Count);
    }

    [Fact]
    public void In_Progress_takes_over_the_old_start_grouping_and_changed_built_ins_stay_changed()
    {
        var s = new CrewSettings { BoardGroupByDefault = BoardGrouping.Epic };
        HomeViews.AddBuiltIn(s);
        Assert.Equal(BoardGrouping.Epic, s.HomeViews.Single(v => v.Id == HomeViews.InProgressId).GroupBy);

        s.HomeViews[0] = s.HomeViews[0] with { Name = "Everything", GroupBy = BoardGrouping.Status };
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var store = new SettingsStore(file);
            s.HomeViews.Add(new HomeView { Name = "Late bugs", Types = ["Bug"], Filters = new ViewFilters { Due = ViewFilters.Overdue, Epics = [new("PROJ-9", "Login")] } });
            store.Save(s);
            var back = store.Load();
            Assert.Equal(["Everything", "In Progress", "Late bugs"], back.HomeViews.Select(v => v.Name));
            Assert.True(HomeViews.Same(s.HomeViews[2], back.HomeViews[2]));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void A_view_shown_is_the_board_and_any_other_filter_makes_it_custom()
    {
        var view = new HomeView
        {
            Name = "QA", Types = ["Bug", "Task"], Statuses = ["In Review", "In QA"], People = ["group:Dev", "b1"],
            Filters = new ViewFilters { Priorities = ["High"] }, GroupBy = BoardGrouping.Status, Sort = BoardSort.Priority,
        };
        var s = S(x => { x.BoardMember = "a1"; x.BoardStatus = "Done"; x.HomeViews.Add(view); });
        Assert.Null(HomeViews.Shown(s));

        HomeViews.Show(s, view);
        Assert.Same(view, HomeViews.Shown(s));
        Assert.Null(s.BoardMember);
        Assert.Equal(["a1", "b1", "c1"], BoardFilter.Shown(s).Select(m => m.AccountId));
        Assert.Equal("project in (\"PROJ\") AND assignee in (\"a1\",\"b1\",\"c1\") AND status in (\"In Review\",\"In QA\") AND issuetype in (\"Bug\",\"Task\")"
            + " AND priority in (\"High\") ORDER BY updated DESC", BoardFilter.Jql(s));

        HomeViews.SetStatuses(s, ["Done"]); // the board's own picker
        Assert.Null(HomeViews.Shown(s));
        Assert.Equal("Done", BoardFilter.Status(s));
        var kept = HomeViews.Now(s); // what New view starts from
        Assert.Equal(["Done"], kept.Statuses);
        Assert.Equal(["Bug", "Task"], kept.Types);
    }

    [Fact]
    public void Two_views_showing_the_same_the_picked_one_is_the_one_shown()
    {
        var s = S(x => x.HomeViews.Add(x.HomeViews[0] with { Id = "x", Name = "Copy of All" }));
        HomeViews.Show(s, s.HomeViews[2]);
        Assert.Equal("Copy of All", HomeViews.Shown(s)!.Name);
        HomeViews.Show(s, s.HomeViews[0]);
        Assert.Equal("All", HomeViews.Shown(s)!.Name);
    }

    [Fact]
    public void Me_and_unassigned_stand_alone_and_a_custom_status_filter_reads_as_its_statuses()
    {
        var s = S(x => HomeViews.SetPeople(x, ["me", "a1"]));
        Assert.True(s.BoardMineOnly);
        Assert.Empty(s.BoardPeople);
        Assert.Equal(["me"], HomeViews.Now(s).People);
        HomeViews.SetPeople(s, ["unassigned"]);
        Assert.Contains("assignee is EMPTY", BoardFilter.Jql(s));

        s.CustomStatusFilters = [new("Testing", ["In QA", "In Review"])];
        s.BoardStatus = BoardFilter.CustomTag + "Testing";
        Assert.Equal(["In QA", "In Review"], HomeViews.Now(s).Statuses);
    }

    [Theory]
    [InlineData(ViewFilters.Overdue, " AND due < startOfDay() AND statusCategory != Done", "late")]
    [InlineData(ViewFilters.Today, " AND due >= startOfDay() AND due < startOfDay(\"+1d\")", "today")]
    [InlineData(ViewFilters.Week, " AND due >= startOfDay() AND due < startOfDay(\"+7d\")", "today,in6")]
    [InlineData(ViewFilters.NoDue, " AND due is EMPTY", "none")]
    public void Due_dates_filter_the_same_in_Jira_and_in_Crew(string due, string jql, string keys)
    {
        var day = DateOnly.FromDateTime(Now.DateTime);
        JiraIssue[] issues =
        [
            I("late", due: day.AddDays(-1)), I("lateDone", due: day.AddDays(-1), category: "done"), I("today", due: day),
            I("in6", due: day.AddDays(6)), I("in7", due: day.AddDays(7)), I("none"),
        ];
        var f = new ViewFilters { Due = due };
        Assert.Equal(jql, f.Jql());
        Assert.Equal(keys, string.Join(",", issues.Where(i => f.Matches(i, Now)).Select(i => i.Key)));
    }

    [Fact]
    public void Priority_epic_and_last_update_filter_too()
    {
        JiraIssue[] issues = [I("a", priority: "High", epic: "PROJ-9"), I("b", priority: "Low", daysOld: 8), I("c", priority: "highest", epic: "PROJ-9", daysOld: 40)];
        string Keys(ViewFilters f) => string.Join(",", issues.Where(i => f.Matches(i, Now)).Select(i => i.Key));
        Assert.Equal("a,c", Keys(new() { Priorities = ["High", "Highest"] }));
        Assert.Equal("a,c", Keys(new() { Epics = [new("proj-9", "Login")] }));
        Assert.Equal("a", Keys(new() { Updated = "7" }));
        Assert.Equal("b,c", Keys(new() { Updated = "-7" }));
        Assert.Equal(" AND parent in (\"PROJ-9\") AND updated < -7d", new ViewFilters { Epics = [new("PROJ-9", "Login")], Updated = "-7" }.Jql());
        Assert.Equal(" AND updated >= -7d", new ViewFilters { Updated = "7" }.Jql());
        Assert.Equal("", new ViewFilters { Due = "nonsense", Updated = "nonsense" }.Jql());
        Assert.Equal("a,b,c", Keys(new() { Due = "nonsense", Updated = "nonsense" }));
    }

    [Fact]
    public void A_view_reads_as_one_line_and_its_filters_come_off_one_by_one()
    {
        var f = new ViewFilters { Priorities = ["High"], Due = ViewFilters.Overdue, Epics = [new("PROJ-9", "Login")], Updated = "30" };
        Assert.Equal(["Priority: High", "Due: overdue", "Epic: Login", "Updated: last 30 days"], f.Set().Select(x => x.Text));
        foreach (var (kind, _) in ViewFilters.Kinds) f = f.Without(kind);
        Assert.Empty(f.Set());

        string? Name(string id) => id == "a1" ? "Sara" : null;
        Assert.Equal("All types · All states · Everyone · No grouping", HomeViews.Line(S().HomeViews[0], Name));
        Assert.Equal("Bug · In QA · Dev, Sara · Due: overdue · By user · Sorted by priority", HomeViews.Line(new HomeView
        {
            Types = ["Bug"], Statuses = ["In QA"], People = ["group:Dev", "a1", "gone"], Filters = new() { Due = "overdue" }, Sort = BoardSort.Priority,
        }, Name));
        Assert.Equal("New view 2", HomeViews.FreeName(["All", "new view"]));
    }
}
