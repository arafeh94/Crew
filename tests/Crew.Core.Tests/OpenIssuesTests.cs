using Crew.Core.Board;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Tests.Fakes;
using Microsoft.Extensions.Time.Testing;
using static Crew.Core.Tests.ChangeDetectorTests;

namespace Crew.Core.Tests;

/// <summary>The one list of open issues every dialog offers from: created, changed, closed and deleted issues show in it.</summary>
public class OpenIssuesTests
{
    private readonly FakeJira _jira = new();
    private readonly FakeTimeProvider _clock = new(T0);
    private readonly List<string> _projects = ["PROJ"];
    private readonly OpenIssues _open;
    private int _changed;

    public OpenIssuesTests()
    {
        _open = new OpenIssues(() => _jira, () => _projects, _clock);
        _open.Changed += () => _changed++;
        _jira.RawRoute = (_, _) => (200, "{\"issues\":[" + string.Join(",", _jira.Board.Select(i =>
            $"{{\"key\":\"{i.Key}\",\"fields\":{{\"updated\":\"{i.Updated:yyyy-MM-ddTHH:mm:ss.fff}+0000\"}}}}")) + "]}");
    }

    private static JiraIssue Issue(string key, string type = "Task", int minutes = 0, string? title = null) =>
        new(key, title ?? "Title " + key, "To Do", null, null, T0.AddMinutes(minutes), null, 0, 0, StatusCategory: "new", Type: type);

    private void InJira(params JiraIssue[] issues) { _jira.Board.Clear(); _jira.Board.AddRange(issues); }

    private async Task<string[]> Check()
    {
        _clock.Advance(TimeSpan.FromSeconds(4)); // past the checks that share an answer
        return (await _open.CheckAsync()).Select(i => i.Key).ToArray();
    }

    [Fact]
    public async Task An_epic_made_outside_crew_shows_when_a_list_opens()
    {
        InJira(Issue("PROJ-1"));
        await _open.ListAsync();
        InJira(Issue("PROJ-1204", "Epic", 5), Issue("PROJ-1"));
        _jira.Jqls.Clear();
        Assert.Equal(["PROJ-1204", "PROJ-1"], await Check());
        Assert.Equal("Epic", _open.Kept![0].Type);
        Assert.Contains("\"PROJ-1204\"", Assert.Single(_jira.Jqls)); // only the new one was read whole
        Assert.DoesNotContain("\"PROJ-1\"", _jira.Jqls[0]);
    }

    [Fact]
    public async Task Deleted_and_closed_issues_leave_and_renamed_ones_follow()
    {
        InJira(Issue("PROJ-1"), Issue("PROJ-2"), Issue("PROJ-3"));
        await _open.ListAsync();
        InJira(Issue("PROJ-3", minutes: 2, title: "New title"), Issue("PROJ-1"));
        Assert.Equal(["PROJ-3", "PROJ-1"], await Check());
        Assert.Equal("New title", _open.Kept![0].Summary);
    }

    [Fact]
    public async Task A_check_that_finds_nothing_keeps_the_same_list_and_reads_no_issue()
    {
        InJira(Issue("PROJ-1"), Issue("PROJ-2"));
        var list = await _open.ListAsync();
        _jira.Jqls.Clear();
        _changed = 0;
        await Check();
        Assert.Same(list, _open.Kept);
        Assert.Empty(_jira.Jqls);
        Assert.Equal(0, _changed);

        var asked = _jira.RawCalls.Count;
        await _open.CheckAsync(); // another list opening right after shares that answer
        Assert.Equal(asked, _jira.RawCalls.Count);
    }

    [Fact]
    public async Task An_issue_created_here_stays_while_jiras_search_does_not_know_it_yet()
    {
        InJira(Issue("PROJ-1"));
        await _open.ListAsync();
        _open.Add(Issue("PROJ-9", "Epic"));
        Assert.Equal(["PROJ-9", "PROJ-1"], _open.Kept!.Select(i => i.Key));
        Assert.Equal(["PROJ-9", "PROJ-1"], await Check());

        InJira(Issue("PROJ-9", "Epic", 1, "Jira's copy"), Issue("PROJ-1"));
        Assert.Equal(["PROJ-9", "PROJ-1"], await Check());
        Assert.Equal("Jira's copy", _open.Kept![0].Summary);

        InJira(Issue("PROJ-1")); // deleted, and the time Jira gets to catch up is over
        _clock.Advance(OpenIssues.LocalFor);
        Assert.Equal(["PROJ-1"], await Check());
    }

    [Fact]
    public async Task One_created_before_the_list_was_read_is_in_it()
    {
        InJira(Issue("PROJ-1"));
        _open.Add(Issue("PROJ-9", "Epic"));
        Assert.Equal(["PROJ-9", "PROJ-1"], (await _open.ListAsync()).Select(i => i.Key));
    }

    [Fact]
    public async Task Changes_made_here_show_at_once_and_win_over_an_older_copy()
    {
        InJira(Issue("PROJ-1"), Issue("PROJ-2"));
        await _open.ListAsync();
        _open.Apply(new IssuePatch("PROJ-1") { Summary = "Renamed" });
        _open.Apply(new IssuePatch("PROJ-2") { Status = "Done", StatusCategory = "done" });
        _open.Apply(new IssuePatch("PROJ-77") { Summary = "Not in the list" });
        Assert.Equal("Renamed", Assert.Single(_open.Kept!).Summary);
        Assert.Equal(["PROJ-1"], await Check()); // Jira's search still has both as they were
        Assert.Equal("Renamed", _open.Kept![0].Summary);

        InJira(Issue("PROJ-2", minutes: 3), Issue("PROJ-1", minutes: 2, title: "Renamed again")); // reopened, renamed in Jira
        Assert.Equal(["PROJ-2", "PROJ-1"], await Check());
        Assert.Equal("Renamed again", _open.Kept![1].Summary);
    }

    [Fact]
    public async Task A_patch_read_from_jira_leaves_the_rest_for_the_next_check()
    {
        InJira(Issue("PROJ-1"));
        await _open.ListAsync();
        InJira(Issue("PROJ-1", "Epic", 1)); // it became an epic: a patch doesn't say so
        _open.Apply(IssuePatch.Of(_jira.Board[0]));
        await Check();
        Assert.Equal("Epic", _open.Kept![0].Type);
    }

    [Fact]
    public async Task Roles_follow_and_other_projects_read_their_own_list()
    {
        InJira(Issue("PROJ-1"));
        await _open.ListAsync();
        _open.SetRole("PROJ-1", "customfield_1", "a1", null);
        Assert.Equal(1, RoleCounts.Of(_open.Kept!, "customfield_1", null)["a1"]);
        _projects[0] = "OTHER";
        Assert.Null(_open.Kept);
        InJira(Issue("OTHER-1"));
        Assert.Equal(["OTHER-1"], await Check());
    }
}
