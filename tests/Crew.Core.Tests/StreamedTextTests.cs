using Crew.Core.Ai;

namespace Crew.Core.Tests;

public class StreamedTextTests
{
    [Fact]
    public void Pieces_join_in_order_even_when_they_arrive_out_of_it()
    {
        var seen = new List<string>();
        var text = new StreamedText(seen.Add);
        text.Add(3, "Hel");
        text.Add(11, " you"); // before the one it follows
        Assert.Equal(["Hel"], seen);
        text.Add(7, "lo, ");
        text.Add(11, " you"); // again: already in
        text.Add(11, "");
        Assert.Equal(["Hel", "Hello,  you"], seen);
    }

    [Fact]
    public void Positions_are_in_bytes()
    {
        var seen = new List<string>();
        var text = new StreamedText(seen.Add);
        text.Add(4, "→ "); // 3 + 1 bytes
        text.Add(6, "ok");
        Assert.Equal("→ ok", seen[^1]);
    }

    [Fact]
    public void Steps_go_to_their_own_callback_and_leave_the_text_alone()
    {
        var (text, steps) = ("", new List<string>());
        var s = new StreamedText(t => text = t, steps.Add);
        s.Add(5, "Hello");
        s.Add(5, "\u001eReading src/app.rs");
        s.Add(11, " world");
        s.Add(11, "\u001e");
        Assert.Equal("Hello world", text);
        Assert.Equal(["Reading src/app.rs"], steps);
    }

    [Fact]
    public void An_asks_agents_are_followed_from_start_to_report()
    {
        var (text, runs, others) = ("", new AgentRuns(), new List<RelayEvent>());
        var at = DateTimeOffset.UnixEpoch;
        var s = new StreamedText(t => text = t, null, e => { if (!runs.Apply(e, at)) others.Add(e); });
        s.Add(0, "\u001d{\"session\":\"abc\"}");
        s.Add(0, "\u001d{\"said\":\"Splitting this up\"}");
        s.Add(0, "\u001d{\"agent\":\"t1\",\"state\":\"running\",\"title\":\"Read the login form\"}");
        s.Add(0, "\u001d{\"agent\":\"t2\",\"state\":\"running\",\"title\":\"Check the tests\",\"name\":\"Omar\",\"role\":\"Tester\",\"provider\":\"codex\",\"model\":null,\"stop\":\"t2\"}");
        s.Add(0, "\u001d{\"agent\":\"t1\",\"step\":\"Reading a.ts\"}");
        s.Add(0, "\u001d{\"agent\":\"t1\",\"state\":\"done\",\"report\":null,\"ms\":3000,\"tokens\":70}");
        s.Add(0, "\u001d{\"agent\":\"t1\",\"report\":\"It posts to /login\"}");
        s.Add(0, "\u001dnot json");
        s.Add(0, "\u001d{\"new\":1}");
        s.Add(2, "ok");
        Assert.Equal("ok", text);
        Assert.Equal(["abc", null], others.Select(e => e.Session));
        Assert.Equal("Splitting this up", others[1].Said);
        var (one, two) = (runs.All[0], runs.All[1]);
        Assert.Equal(("Read the login form", "done", "It posts to /login", TimeSpan.FromSeconds(3)), (one.Title, one.State, one.Report, one.Took));
        Assert.Equal(["Reading a.ts"], one.Steps);
        Assert.Equal(1, runs.Running);
        runs.End(at.AddSeconds(5));
        Assert.Equal(("stopped", TimeSpan.FromSeconds(5)), (two.State, two.Took));
        // An answer keeps them, and they come back the same.
        var kept = System.Text.Json.JsonSerializer.Deserialize<List<AgentWork>>(System.Text.Json.JsonSerializer.Serialize(runs.Kept(at)))!;
        var back = AgentRuns.From(kept);
        Assert.Equal(TimeSpan.FromSeconds(5), back.Took(at));
        Assert.Equal(("done", "It posts to /login", "Reading a.ts"), (back.All[0].State, back.All[0].Report, back.All[0].Steps[0]));
        Assert.Equal(("Omar", "Tester", "codex"), (back.All[1].Name, back.All[1].Role, back.All[1].Model));
        Assert.Null(back.All[0].Name);
        Assert.Null(new AgentRuns().Kept(at));
    }

    [Fact]
    public void An_agent_that_can_be_stopped_says_when_it_does_nothing_new()
    {
        var (runs, now) = (new AgentRuns(), DateTimeOffset.UnixEpoch);
        var s = new StreamedText(_ => { }, null, e => runs.Apply(e, now));
        s.Add(0, "\u001d{\"agent\":\"t1\",\"state\":\"running\",\"title\":\"Run the tests\",\"stop\":\"bg7\"}");
        s.Add(0, "\u001d{\"agent\":\"t2\",\"state\":\"running\",\"title\":\"Codex's\"}");
        var (one, two) = (runs.All[0], runs.All[1]);
        Assert.Equal((true, false), (one.CanStop, two.CanStop));
        Assert.Null(one.Quiet(now.AddSeconds(119)));
        now = now.AddMinutes(3);
        Assert.Equal(TimeSpan.FromMinutes(3), one.Quiet(now));
        Assert.Null(two.Quiet(now)); // its CLI doesn't tell its steps as they happen
        s.Add(0, "\u001d{\"agent\":\"t1\",\"step\":\"Reading a.ts\"}");
        Assert.Null(one.Quiet(now));
        s.Add(0, "\u001d{\"agent\":\"t1\",\"state\":\"stopped\"}");
        Assert.Null(one.Quiet(now.AddMinutes(9)));
    }

    [Fact]
    public void What_is_told_again_after_a_lost_connection_is_not_added_twice()
    {
        var runs = new AgentRuns();
        var now = DateTimeOffset.UnixEpoch;
        RelayEvent[] told = [new(Agent: "a", State: "running", Title: "Tests"), new(Agent: "a", Step: "one"), new(Agent: "a", Step: "two"), new(Agent: "a", State: "done", Ms: 5, Report: "ok")];
        foreach (var e in told) runs.Apply(e, now);
        runs.Again();
        foreach (var e in told) runs.Apply(e, now);
        runs.Apply(new(Agent: "a", Step: "three"), now);
        var a = Assert.Single(runs.All);
        Assert.Equal(["one", "two", "three"], a.Steps);
        Assert.Equal("done", a.State);
    }
}
