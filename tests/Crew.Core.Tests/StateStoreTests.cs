using Crew.Core.Jira;
using Crew.Core.State;
using Microsoft.Data.Sqlite;

namespace Crew.Core.Tests;

public sealed class StateStoreTests : IDisposable
{
    private readonly SqliteConnection _keepAlive;
    private readonly StateStore _s;
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    public StateStoreTests()
    {
        var cs = $"Data Source=crew-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        _keepAlive = new SqliteConnection(cs);
        _keepAlive.Open();
        _s = new StateStore(cs);
    }

    public void Dispose() { _s.Dispose(); _keepAlive.Dispose(); }

    public static CrewEvent Ev(string id, DateTimeOffset at) =>
        new(id, "I-1", "Fix", EventKind.Started, new JiraUser("a1", "Sara"), new JiraUser("a1", "Sara"), "To Do", "In Progress", at, false);

    [Fact]
    public void Cursor_RoundTrips()
    {
        Assert.Null(_s.GetCursor());
        var t = new DateTimeOffset(2026, 11, 30, 11, 5, 3, TimeSpan.FromHours(2));
        _s.SetCursor(t);
        Assert.Equal(t, _s.GetCursor());
    }

    [Fact]
    public void MarkSeen_ThenIsSeen_True()
    {
        Assert.False(_s.IsSeen("h1"));
        _s.MarkSeen(["h1", "h2"]);
        Assert.True(_s.IsSeen("h1"));
        Assert.True(_s.IsSeen("h2"));
        Assert.False(_s.IsSeen("h3"));
    }

    [Fact]
    public void AddEvents_KeepsNewest500()
    {
        _s.AddEvents(Enumerable.Range(0, 510).Select(i => Ev($"h{i}", T0.AddMinutes(i))));
        var all = _s.RecentEvents(1000);
        Assert.Equal(500, all.Count);
        Assert.Equal("h509", all[0].HistoryId);
        Assert.Equal("h10", all[^1].HistoryId);
    }

    [Fact]
    public void Board_RoundTrips()
    {
        Assert.Empty(_s.LoadBoard());
        var board = new List<JiraIssue>
        {
            new("I-1", "Fix", "In Progress", new JiraUser("a1", "S"), "High", T0, T0.AddHours(-1), 3, 2),
        };
        _s.SaveBoard(board);
        Assert.Equal(board, _s.LoadBoard());
    }

    [Fact]
    public void RecentEvents_Since_Filters()
    {
        _s.AddEvents([Ev("old", T0.AddDays(-2)), Ev("new", T0)]);
        var recent = _s.RecentEvents(10, T0.AddDays(-1));
        Assert.Equal("new", Assert.Single(recent).HistoryId);
        Assert.Equal(Ev("new", T0), recent[0]);
    }

    [Fact]
    public void ActionsTaken_LatestWithinWindow_CaseInsensitive()
    {
        Assert.Null(_s.LastAction("PROJ-1", T0.AddDays(-7)));
        _s.RecordAction("proj-1", "comment", "@Sara hi", "u1", T0.AddDays(-10));
        Assert.Null(_s.LastAction("PROJ-1", T0.AddDays(-7))); // too old
        _s.RecordAction("PROJ-1", "comment", "@Sara again", "u2", T0.AddHours(-2));
        _s.RecordAction("PROJ-1", "done", "sorted", null, T0.AddHours(-1));
        var t = _s.LastAction("Proj-1", T0.AddDays(-7))!;
        Assert.Equal(("done", "sorted", (string?)null, T0.AddHours(-1)), (t.Kind, t.Note, t.Url, t.At));
        _s.RecordAction(ActionTaken.TargetOf(null, "Fred"), "done", "x", null, T0);
        Assert.NotNull(_s.LastAction("person:fred", T0.AddDays(-1)));
    }

    [Fact]
    public void Brief_RoundTrips()
    {
        Assert.Null(_s.LoadBrief());
        _s.SaveBrief("{\"headline\":\"x\"}", "opencode", "m1", T0);
        var b = _s.LoadBrief()!.Value;
        Assert.Equal(("{\"headline\":\"x\"}", "opencode", "m1", T0), (b.Json, b.Provider, b.Model, b.At));
        _s.SetLastDailyBrief(new DateOnly(2026, 11, 30));
        Assert.Equal(new DateOnly(2026, 11, 30), _s.LastDailyBrief());
    }
}
