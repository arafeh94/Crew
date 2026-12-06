using Crew.Core.Board;
using Crew.Core.Polling;
using Crew.Core.State;
using Crew.Core.Tests.Fakes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using static Crew.Core.Tests.ChangeDetectorTests;

namespace Crew.Core.Tests;

/// <summary>A change made from Crew reads that one issue from Jira and patches the board, not a whole poll.</summary>
public sealed class BoardPatchTests : IDisposable
{
    private readonly SqliteConnection _keepAlive;
    private readonly StateStore _state;
    private readonly FakeJira _jira = new();
    private readonly Poller _poller;

    public BoardPatchTests()
    {
        var cs = $"Data Source=patch-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        _keepAlive = new SqliteConnection(cs);
        _keepAlive.Open();
        _state = new StateStore(cs);
        _poller = new Poller(_jira, _state, () => { var s = TestSettings(); s.InProgressStatuses = ["In Progress", "In Review"]; return s; }, new FakeTimeProvider(T0));
    }

    public void Dispose() { _state.Dispose(); _keepAlive.Dispose(); }

    [Fact]
    public async Task One_changed_issue_is_read_alone_and_patched_into_the_board()
    {
        var other = Issue(Sara) with { Key = "PROJ-2", Summary = "Other" };
        _state.SaveBoard([Issue(Sara), other]);
        _jira.Board.Add(Issue(Sara) with { Status = "In Review" }); // PROJ-1 moved; Jira's board would also drop PROJ-2

        var board = await _poller.RefreshIssueAsync("proj-1", CancellationToken.None);

        Assert.EndsWith(") AND key = \"PROJ-1\"", Assert.Single(_jira.Jqls)); // one query, for that issue only
        Assert.Equal(["PROJ-1", "PROJ-2"], board.Select(i => i.Key));          // PROJ-2 untouched: it wasn't asked about
        Assert.Equal("In Review", board[0].Status);
        Assert.Equal(board, _state.LoadBoard());
    }

    [Fact]
    public async Task An_issue_that_left_the_board_is_taken_off_alone()
    {
        _state.SaveBoard([Issue(Sara), Issue(Sara) with { Key = "PROJ-2" }]);
        var board = await _poller.RefreshIssueAsync("PROJ-1", CancellationToken.None); // Jira no longer returns it
        Assert.Equal(["PROJ-2"], board.Select(i => i.Key));
    }

    [Fact]
    public void A_move_made_in_crew_patches_the_board_without_asking_jira()
    {
        var at = T0.AddHours(1);
        var board = new[] { Issue(Sara), Issue(Sara) with { Key = "PROJ-2" } };
        string[] working = ["In Progress", "In Review"];

        var (moved, ask) = BoardPatch.Moved(board, "proj-1", new("5", "Review", "In Review", "indeterminate"), at, working);
        Assert.False(ask);
        Assert.Equal(("In Review", (DateTimeOffset?)at), (moved[0].Status, moved[0].StatusCategoryChanged));
        Assert.Equal(board[1], moved[1]);

        (moved, ask) = BoardPatch.Moved(board, "PROJ-1", new("6", "Pause", "Paused", "indeterminate"), at, working);
        Assert.Equal(["PROJ-2"], moved.Select(i => i.Key)); // left the in-progress board
        Assert.False(ask);

        (_, ask) = BoardPatch.Moved(board, "PROJ-9", new("7", "Start", "In Progress", "indeterminate"), at, working);
        Assert.True(ask); // moved onto the board and Crew has no copy: the one case that reads Jira

        (moved, ask) = BoardPatch.Moved(board, "PROJ-1", new("6", "Pause", "Paused", "indeterminate"), at); // a searched board
        Assert.Equal("Paused", moved[0].Status);
        Assert.False(ask);
    }

    [Fact]
    public void A_new_issue_goes_at_the_end_and_the_query_drops_its_order()
    {
        var board = BoardPatch.With([Issue(Sara)], "PROJ-9", Issue(Sara) with { Key = "PROJ-9" });
        Assert.Equal(["PROJ-1", "PROJ-9"], board.Select(i => i.Key));
        Assert.Equal("(project in (\"P\") AND status = \"x\") AND key = \"P-1\"", BoardPatch.OneIssue("project in (\"P\") AND status = \"x\" ORDER BY updated DESC", " p-1"));
    }
}
