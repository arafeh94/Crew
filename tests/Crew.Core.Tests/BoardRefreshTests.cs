using Crew.Core.Board;
using Crew.Core.Jira;
using Crew.Core.Polling;
using Crew.Core.State;
using Crew.Core.Tests.Fakes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using static Crew.Core.Tests.ChangeDetectorTests;

namespace Crew.Core.Tests;

/// <summary>
/// A board kept in memory asks Jira only what changed: the keys updated since the last look, then only the issues whose
/// update time differs. The poll keeps the in-progress board from the issues it read anyway, without searching it.
/// </summary>
public sealed class BoardRefreshTests : IDisposable
{
    private readonly SqliteConnection _keepAlive;
    private readonly StateStore _state;
    private readonly FakeJira _jira = new();
    private readonly FakeTimeProvider _clock = new(T0);
    private readonly CancellationToken _ct = CancellationToken.None;
    private static readonly JiraUser Fred = new("a2", "Fred");
    private static readonly JiraUser Outsider = new("zz", "Outsider");

    public BoardRefreshTests()
    {
        var cs = $"Data Source=refresh-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        _keepAlive = new SqliteConnection(cs);
        _keepAlive.Open();
        _state = new StateStore(cs);
    }

    public void Dispose() { _state.Dispose(); _keepAlive.Dispose(); }

    private static JiraIssue Issue(string key, JiraUser? who, string status = "In Progress", DateTimeOffset? updated = null) =>
        new(key, "Title " + key, status, who, null, updated ?? T0, null, 0, 0);

    private static string Updated(params (string Key, DateTimeOffset At)[] issues) =>
        "{\"issues\":[" + string.Join(",", issues.Select(i => $"{{\"key\":\"{i.Key}\",\"fields\":{{\"updated\":\"{i.At:yyyy-MM-ddTHH:mm:ss.fff}+0000\"}}}}")) + "]}";

    [Fact]
    public void A_query_narrowed_to_some_keys_drops_its_order()
    {
        Assert.Equal("(project = \"P\") AND key in (\"PROJ-1\",\"PROJ-2\")", BoardPatch.Keys("project = \"P\" ORDER BY rank", ["proj-1", " PROJ-2"]));
    }

    [Fact]
    public void Asked_issues_take_their_place_join_or_leave_and_the_rest_stay()
    {
        var board = new[] { Issue("PROJ-1", Sara), Issue("PROJ-2", Sara), Issue("PROJ-3", Sara) };
        var fresh = new[] { Issue("PROJ-2", Fred), Issue("PROJ-9", Sara) };
        var result = BoardPatch.WithMany(board, ["PROJ-2", "PROJ-3", "PROJ-9"], fresh);
        Assert.Equal(["PROJ-1", "PROJ-2", "PROJ-9"], result.Select(i => i.Key));
        Assert.Equal(Fred, result[1].Assignee);
        Assert.Same(board[0], result[0]);
    }

    [Fact]
    public void An_edit_follows_the_in_progress_boards_rule()
    {
        var team = new HashSet<string> { "a1", "a2" };
        string[] working = ["In Progress", "In Review"];
        var board = new[] { Issue("PROJ-1", Sara), Issue("PROJ-2", Fred) };

        var (renamed, ask) = BoardPatch.Apply(board, new IssuePatch("PROJ-1") { Summary = "New" }, team, working);
        Assert.Equal(("New", false), (renamed[0].Summary, ask));

        (var gone, ask) = BoardPatch.Apply(board, IssuePatch.Assigned("PROJ-1", Outsider), team, working);
        Assert.Equal(["PROJ-2"], gone.Select(i => i.Key)); // given to someone off the team
        (gone, _) = BoardPatch.Apply(board, new IssuePatch("PROJ-2") { Status = "Done" }, team, working);
        Assert.Equal(["PROJ-1"], gone.Select(i => i.Key)); // moved out of the in-progress statuses

        Assert.True(BoardPatch.Apply(board, new IssuePatch("PROJ-7") { Status = "In Review" }, team, working).Ask); // may have joined
        Assert.False(BoardPatch.Apply(board, new IssuePatch("PROJ-7") { Summary = "x" }, team, working).Ask);
    }

    [Fact]
    public async Task Nothing_changed_is_one_small_call_and_a_change_reads_only_that_issue()
    {
        var refresh = new BoardRefresh(() => _jira, _clock);
        var board = new[] { Issue("PROJ-1", Sara, updated: T0), Issue("PROJ-2", Fred, updated: T0) };
        Assert.Null(await refresh.CheckAsync(["PROJ"], "project = \"PROJ\"", board, _ct)); // never searched: search it whole
        refresh.Searched(_clock.GetUtcNow());

        _clock.Advance(TimeSpan.FromSeconds(10));
        _jira.RawAnswer = (200, Updated(("PROJ-1", T0), ("PROJ-2", T0))); // the window returns what the board already holds
        var quiet = await refresh.CheckAsync(["PROJ"], "project = \"PROJ\"", board, _ct);
        Assert.Empty(quiet!.Asked);
        Assert.Empty(_jira.Jqls); // no search: the small read said nothing changed
        Assert.Contains("fields=updated", _jira.RawCalls.Single().Path);

        _clock.Advance(TimeSpan.FromSeconds(10));
        var later = T0.AddMinutes(1);
        _jira.RawAnswer = (200, Updated(("PROJ-1", T0), ("PROJ-2", later)));
        _jira.Board.Add(Issue("PROJ-2", Sara, "In Review", later));
        var moved = await refresh.CheckAsync(["PROJ"], "project = \"PROJ\"", board, _ct);
        Assert.Equal(["PROJ-2"], moved!.Asked);
        Assert.Contains("key in (\"PROJ-2\")", _jira.Jqls.Single());
        Assert.Equal(("In Review", Sara), (moved.Board[1].Status, moved.Board[1].Assignee));
    }

    [Fact]
    public async Task An_issue_off_the_board_is_asked_about_once_per_change()
    {
        var refresh = new BoardRefresh(() => _jira, _clock);
        refresh.Searched(_clock.GetUtcNow());
        IReadOnlyList<JiraIssue> board = [Issue("PROJ-1", Sara)];
        _jira.RawAnswer = (200, Updated(("PROJ-1", T0), ("PROJ-5", T0.AddMinutes(1)))); // PROJ-5 isn't on this board
        Assert.Equal(["PROJ-5"], (await refresh.CheckAsync(["PROJ"], "q", board, _ct))!.Asked);
        Assert.Empty((await refresh.CheckAsync(["PROJ"], "q", board, _ct))!.Asked); // same update time: not again
        _jira.RawAnswer = (200, Updated(("PROJ-1", T0), ("PROJ-5", T0.AddMinutes(2))));
        Assert.Equal(["PROJ-5"], (await refresh.CheckAsync(["PROJ"], "q", board, _ct))!.Asked); // changed again
    }

    [Fact]
    public async Task Each_look_reaches_back_to_the_last_one_and_a_long_gap_searches_whole()
    {
        var refresh = new BoardRefresh(() => _jira, _clock);
        refresh.Searched(_clock.GetUtcNow());
        _clock.Advance(TimeSpan.FromMinutes(7));
        _jira.RawAnswer = (200, Updated());
        await refresh.CheckAsync(["PROJ"], "q", [], _ct);
        Assert.Contains(Uri.EscapeDataString("updated >= -9m"), _jira.RawCalls.Single().Path);
        _clock.Advance(BoardRefresh.LongestGap + TimeSpan.FromMinutes(1));
        Assert.True(refresh.NeedsFullSearch);
    }

    [Fact]
    public async Task The_poll_keeps_its_board_from_the_changed_issues_without_searching_it()
    {
        var poller = new Poller(_jira, _state, TestSettings, _clock);
        _jira.Board.Add(Issue("PROJ-1", Sara));
        await poller.PollAsync(_ct); // first poll: the board searched whole
        Assert.Contains(_jira.Jqls, j => j.Contains("status in"));

        _clock.Advance(TimeSpan.FromMinutes(1));
        _jira.Jqls.Clear();
        _jira.Changed.Add(Issue("PROJ-1", Sara, "Done", T0.AddMinutes(1)));  // left the in-progress statuses
        _jira.Changed.Add(Issue("PROJ-4", Fred, "In Progress", T0.AddMinutes(1))); // joined
        var r = await poller.PollAsync(_ct);
        Assert.DoesNotContain(_jira.Jqls, j => j.Contains("status in")); // no board search
        Assert.Equal(["PROJ-4"], r.Board.Select(i => i.Key));
        Assert.Equal(["PROJ-4"], _state.LoadBoard().Select(i => i.Key));

        _clock.Advance(Poller.FullBoardEvery);
        _jira.Jqls.Clear();
        await poller.PollAsync(_ct);
        Assert.Contains(_jira.Jqls, j => j.Contains("status in")); // the safety net: whole again every so often
    }
}
