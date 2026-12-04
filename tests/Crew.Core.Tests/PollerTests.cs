using Crew.Core.Jira;
using Crew.Core.Polling;
using Crew.Core.State;
using Crew.Core.Tests.Fakes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using static Crew.Core.Tests.ChangeDetectorTests;

namespace Crew.Core.Tests;

public sealed class PollerTests : IDisposable
{
    private readonly SqliteConnection _keepAlive;
    private readonly StateStore _state;
    private readonly FakeJira _jira = new();
    private readonly FakeTimeProvider _clock = new(T0);
    private readonly Poller _poller;
    private readonly CancellationToken _ct = CancellationToken.None;

    public PollerTests()
    {
        var cs = $"Data Source=poll-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        _keepAlive = new SqliteConnection(cs);
        _keepAlive.Open();
        _state = new StateStore(cs);
        _poller = new Poller(_jira, _state, TestSettings, _clock);
    }

    public void Dispose() { _state.Dispose(); _keepAlive.Dispose(); }

    private ChangeHistory StatusNow(JiraUser author, string id, string from = "To Do", string to = "In Progress") =>
        Status(author, from, to, id) with { Created = _clock.GetUtcNow() };

    private async Task BaselineAsync()
    {
        _jira.AddHistory(Issue(Sara), Status(Sara, "To Do", "In Progress", "old") with { Created = T0.AddDays(-1) });
        var r = await _poller.PollAsync(_ct);
        Assert.True(r.Ok);
    }

    [Fact]
    public async Task FirstPoll_Baselines_NoEvents()
    {
        _jira.Board.Add(Issue(Sara));
        _jira.AddHistory(Issue(Sara), Status(Sara, "To Do", "In Progress", "h1"));
        var r = await _poller.PollAsync(_ct);
        Assert.True(r.Ok);
        Assert.Empty(r.NewEvents);
        Assert.Empty(r.ToToast);
        Assert.Single(r.Board);
        Assert.True(_state.IsSeen("h1"));
        Assert.Equal(T0, _state.GetCursor());
        Assert.Single(_state.LoadBoard());
    }

    [Fact]
    public async Task Poll_NewComment_EmitsEventOnce()
    {
        await BaselineAsync();
        _clock.Advance(TimeSpan.FromMinutes(1));
        _jira.IssueComments["PROJ-1"] = [new JiraComment("c9", Fred, _clock.GetUtcNow(), "Done, please review", [])];
        var r = await _poller.PollAsync(_ct);
        var e = Assert.Single(r.NewEvents);
        Assert.Equal(EventKind.Commented, e.Kind);
        Assert.True(_state.IsSeen("comment:c9"));
        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Empty((await _poller.PollAsync(_ct)).NewEvents);
    }

    [Fact]
    public async Task Poll_NewHistory_EmitsEventOnce()
    {
        await BaselineAsync();
        _clock.Advance(TimeSpan.FromMinutes(1));
        _jira.AddHistory(Issue(Sara), StatusNow(Sara, "h2"));
        var r = await _poller.PollAsync(_ct);
        var e = Assert.Single(r.NewEvents);
        Assert.Equal(EventKind.Started, e.Kind);
        Assert.Single(r.ToToast);
        Assert.False(r.Batch);
        Assert.Contains(_state.RecentEvents(10), x => x.HistoryId == "h2");
    }

    [Fact]
    public async Task Poll_TwiceOverSameWindow_EmitsOnce()
    {
        await BaselineAsync();
        _clock.Advance(TimeSpan.FromMinutes(1));
        _jira.AddHistory(Issue(Sara), StatusNow(Sara, "h2"));
        Assert.Single((await _poller.PollAsync(_ct)).NewEvents);
        _clock.Advance(TimeSpan.FromMinutes(1));
        var again = await _poller.PollAsync(_ct); // Jira still returns the same issue in the overlap
        Assert.True(again.Ok);
        Assert.Empty(again.NewEvents);
        Assert.Single(_state.RecentEvents(10));
    }

    [Fact]
    public async Task Poll_JiraFails_KeepsCursor()
    {
        await BaselineAsync();
        _clock.Advance(TimeSpan.FromMinutes(1));
        _jira.AddHistory(Issue(Sara), StatusNow(Sara, "h2"));
        _jira.Throw = new JiraException(429, "rate limited");
        var failed = await _poller.PollAsync(_ct);
        Assert.False(failed.Ok);
        Assert.False(failed.AuthError);
        Assert.Equal("rate limited", failed.Error);
        Assert.Equal(T0, _state.GetCursor());

        _jira.Throw = null;
        _clock.Advance(TimeSpan.FromMinutes(1));
        var ok = await _poller.PollAsync(_ct);
        Assert.True(ok.Ok);
        Assert.Equal("h2", Assert.Single(ok.NewEvents).HistoryId);
    }

    [Fact]
    public async Task Poll_401_SetsAuthError()
    {
        await BaselineAsync();
        _jira.Throw = new JiraException(401, "Jira rejected the token");
        var r = await _poller.PollAsync(_ct);
        Assert.False(r.Ok);
        Assert.True(r.AuthError);
    }

    [Fact]
    public async Task Poll_BadTokenButSearchesAnswerAnonymously_IsAuthError()
    {
        await BaselineAsync();
        _jira.ThrowOnMyself = new JiraException(401, "Jira rejected the email or API token (401)");
        var r = await _poller.PollAsync(_ct);
        Assert.False(r.Ok);
        Assert.True(r.AuthError);
        Assert.Equal(T0, _state.GetCursor());
    }

    [Fact]
    public async Task Poll_NetworkDown_NotOk()
    {
        await BaselineAsync();
        _jira.Throw = new HttpRequestException("no route");
        var r = await _poller.PollAsync(_ct);
        Assert.False(r.Ok);
        Assert.Equal(T0, _state.GetCursor());
    }

    [Fact]
    public async Task Poll_ManyEvents_MarksBatch()
    {
        await BaselineAsync();
        _clock.Advance(TimeSpan.FromMinutes(1));
        for (var i = 0; i < 6; i++)
            _jira.AddHistory(Issue(Sara) with { Key = $"PROJ-{10 + i}" }, StatusNow(Sara, $"n{i}"));
        var r = await _poller.PollAsync(_ct);
        Assert.True(r.Batch);
        Assert.Equal(6, r.ToToast.Count);
        Assert.Equal(6, r.NewEvents.Count);
    }

    [Fact]
    public async Task Poll_MyOwnChange_InFeedNotToasted()
    {
        await BaselineAsync();
        _clock.Advance(TimeSpan.FromMinutes(1));
        _jira.AddHistory(Issue(Sara), StatusNow(new JiraUser("me", "Me"), "mine", "In Progress", "In Review"));
        var r = await _poller.PollAsync(_ct);
        Assert.Single(r.NewEvents);
        Assert.Empty(r.ToToast);
    }

    [Fact]
    public async Task Poll_GapOver7Days_Rebaselines_WithNotice()
    {
        await BaselineAsync();
        _clock.Advance(TimeSpan.FromDays(8));
        _jira.AddHistory(Issue(Sara), StatusNow(Sara, "h2"));
        var r = await _poller.PollAsync(_ct);
        Assert.True(r.Ok);
        var notice = Assert.Single(r.NewEvents);
        Assert.Equal(EventKind.Notice, notice.Kind);
        Assert.StartsWith("Crew was off for more than 7 days; changes before ", notice.Summary);
        Assert.Empty(r.ToToast);
        Assert.True(_state.IsSeen("h2"));
        Assert.Equal(_clock.GetUtcNow(), _state.GetCursor());
    }

    [Fact]
    public async Task Poll_UsesRelativeMinutesWithOverlap()
    {
        await BaselineAsync();
        _clock.Advance(TimeSpan.FromMinutes(10));
        _jira.Jqls.Clear();
        await _poller.PollAsync(_ct);
        Assert.Contains(_jira.Jqls, j => j.Contains("updated >= -12m"));
    }

    [Fact]
    public async Task Poll_NoInProgressStatuses_SkipsTheBoardSearch()
    {
        // An empty list would make "status in ()", which Jira rejects: every poll failed.
        var poller = new Poller(_jira, _state, () => { var s = TestSettings(); s.InProgressStatuses = []; return s; }, _clock);
        _jira.Board.Add(Issue(Sara));
        var r = await poller.PollAsync(_ct);
        Assert.True(r.Ok);
        Assert.Empty(r.Board);
        Assert.DoesNotContain(_jira.Jqls, j => j.Contains("status in"));
    }

    [Fact]
    public async Task Poll_OldUnseenHistory_Ignored()
    {
        await BaselineAsync();
        _clock.Advance(TimeSpan.FromMinutes(1));
        // Issue just changed (e.g. summary edit) but carries an unseen status history from long ago.
        _jira.AddHistory(Issue(Sara) with { Key = "PROJ-99" }, Status(Sara, "To Do", "In Progress", "ancient") with { Created = T0.AddDays(-60) });
        Assert.Empty((await _poller.PollAsync(_ct)).NewEvents);
    }
}
