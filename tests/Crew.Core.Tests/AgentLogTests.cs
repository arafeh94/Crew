using Crew.Core.Ai;

namespace Crew.Core.Tests;

/// <summary>An agent's log, its changes and its permission questions, as Relay tells them.</summary>
public class AgentLogTests
{
    [Fact]
    public void A_log_read_in_pieces_has_only_this_questions_turns()
    {
        var log = new AgentLog(firstTurn: 2, lastTurn: 2);
        const string all = """
            ["turn","1"]
            ["text","before"]
            ["turn","2"]
            ["text","I'll look "]
            ["text","first."]
            ["step","Reading cart.py"]
            ["text","Done."]
            ["turn","3"]
            ["step","Reading later.py"]

            """;
        for (var i = 0; i < all.Length; i += 7) log.Add(all.Substring(i, Math.Min(7, all.Length - i)), i + 7);
        Assert.Equal([(true, "I'll look first."), (false, "Reading cart.py"), (true, "Done.")], log.Lines.Select(l => (l.Said, l.Text)));
    }

    [Fact]
    public void Its_changes_have_each_files_state_and_lines()
    {
        var c = AgentChanges.Parse("""{"added":["docs/a.md"],"modified":["b.png"],"deleted":["c.py"],"files":{"root":"C:/r","before":"1","after":"2","lines":[["docs/a.md",3,0],["b.png",null,null],["c.py",0,9]]}}""")!;
        Assert.Equal([new("docs/a.md", "A", 3, 0), new("b.png", "M", null, null), new("c.py", "D", 0, 9)], c.Files);
        Assert.Null(AgentChanges.Parse("""{"added":[],"modified":[],"deleted":[]}"""));
    }

    [Fact]
    public void A_stopped_agent_waits_for_nothing_and_keeps_only_its_own_turns()
    {
        var runs = new AgentRuns();
        void Hear(string json) => runs.Apply(StreamedText.Event(json)!, DateTimeOffset.UnixEpoch);
        Hear("""{"agent":"a","state":"running","title":"Tests"}""");
        Hear("""{"agent":"a","task":"t1","turn":2}""");
        runs.End(DateTimeOffset.UnixEpoch);
        Assert.Equal((2L, 2L), (runs.All[0].Turn, runs.All[0].LastTurn));
        Hear("""{"agent":"a","task":"t1","question":{"tool":"Bash","input":{"command":"npm install"}}}"""); // told late
        Assert.Null(runs.Waits);
    }

    [Fact]
    public void An_agent_waits_until_its_question_is_answered()
    {
        var runs = new AgentRuns();
        void Hear(string json) => Assert.True(runs.Apply(StreamedText.Event(json)!, DateTimeOffset.UnixEpoch));
        Hear("""{"agent":"a","state":"running","title":"Tests","name":"Maya","role":"Developer"}""");
        Hear("""{"agent":"a","task":"t1","turn":2}""");
        Hear("""{"agent":"a","task":"t1","question":{"tool":"Bash","input":{"command":"npm install"}}}""");
        Assert.Equal(new RelayQuestion("Bash", "Wants to run a command", "npm install"), runs.All[0].Asks);
        Assert.Equal("Maya", runs.Waits);
        Hear("""{"agent":"a","task":"t1","question":null}""");
        Assert.Null(runs.Waits);
        Hear("""{"task":"ask-1","question":{"tool":"Edit","input":{"file_path":"x.py"}}}"""); // the asked model's own
        Assert.Equal(("", "ask-1", "x.py"), (runs.Waits, runs.Task, runs.Asks!.On));
        Hear("""{"agent":"a","task":"t1","turn":2,"last":3}""");
        Hear("""{"agent":"a","state":"done","ms":5,"report":"ok"}""");
        var kept = Assert.Single(AgentRuns.From(runs.Kept(DateTimeOffset.UnixEpoch)!).All);
        Assert.Equal(("t1", 2L, 3L), (kept.Task, kept.Turn, kept.LastTurn));
    }

    [Fact]
    public void A_file_in_an_agents_own_copy_is_named_as_in_the_folder() =>
        Assert.Equal("Read src/cart.py", new WorkStep("Reading …/worktrees/ask-2396ef147c374c81-1/src/cart.py", default).Title);
}
