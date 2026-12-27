using Crew.Core.Ai;

namespace Crew.Core.Tests;

public class AiLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "crew-ailog-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 11, 20, 0, TimeSpan.Zero);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private AiLog Log(int keep = 7) => new(_dir, () => Now, keep);

    [Fact]
    public void A_call_runs_then_ends_with_its_answer_tokens_and_time()
    {
        var log = Log();
        var changes = new List<AiCall>();
        log.Changed += changes.Add;
        AiCall call;
        using (AiLog.As("Comment writer", "PROJ-7")) call = log.Start("ask", "write it", "code", null, null, "readonly");
        Assert.True(call.Running);
        Assert.Equal(("Comment writer", "PROJ-7"), (call.Feature, call.IssueKey));

        log.End(call, "done", null, "claude", "sonnet", 6100, 6200, 340);
        var day = log.Day(AiLog.DayOf(Now));
        var only = Assert.Single(day);
        Assert.False(only.Running);
        Assert.Equal(("done", "claude", "sonnet", 6100L, 6540L), (only.Answer, only.Provider, only.Model, only.DurationMs, only.Tokens));
        Assert.Equal((6200L, 340L), log.Tokens(AiLog.DayOf(Now)));
        Assert.Equal(2, changes.Count);
    }

    [Fact]
    public void A_call_keeps_its_model_calls_cached_tokens_and_steps_and_older_lines_still_load()
    {
        var log = Log();
        var call = log.Start("ask", "q", null, "claude", "opus", "auto", resumed: true);
        log.End(call, "a", null, "claude", "opus", 10, 1000, 50, tokensCached: 900, calls: 7, steps: ["Reading a.cs", "Running dotnet test"]);

        var kept = Assert.Single(Log().Day(AiLog.DayOf(Now))); // read back from the file
        Assert.Equal((7, 900L, 100L, true), (kept.Calls, kept.TokensCached, kept.TokensNew, kept.Resumed));
        Assert.Equal(["Reading a.cs", "Running dotnet test"], kept.Steps!);

        var file = Directory.GetFiles(_dir).Single();
        var plain = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllLines(file)[^1])!.AsObject();
        foreach (var name in new[] { "TokensCached", "Calls", "Steps", "Resumed", "TokensNew" })
            foreach (var key in plain.Select(p => p.Key).Where(k => k.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList()) plain.Remove(key);
        File.WriteAllText(file, plain.ToJsonString() + "\n");
        var old = Assert.Single(Log().Day(AiLog.DayOf(Now)));
        Assert.Equal((0, 0L, 1000L), (old.Calls, old.TokensCached, old.TokensIn));
        Assert.Null(old.Steps);
    }

    [Fact]
    public void Without_a_label_a_call_is_Other_and_the_innermost_label_wins_but_Default_keeps_the_outer_one()
    {
        var log = Log();
        Assert.Equal(AiLog.Other, log.Start("ask", "p", null, null, null, null).Feature);
        using (AiLog.As("Widget · Chat"))
        {
            using (AiLog.Default("Widget chat")) Assert.Equal("Widget · Chat", log.Start("ask", "p", null, null, null, null).Feature);
            using (AiLog.As("Comment writer")) Assert.Equal("Comment writer", log.Start("ask", "p", null, null, null, null).Feature);
            Assert.Equal("Widget · Chat", log.Start("ask", "p", null, null, null, null).Feature);
        }
        Assert.Equal(AiLog.Other, log.Start("ask", "p", null, null, null, null).Feature);
    }

    [Fact]
    public void Finished_calls_are_read_back_after_a_restart_and_an_error_marks_a_call_failed()
    {
        var log = Log();
        log.End(log.Start("ask", "p1", null, null, null, null), null, "prompt too long", "antigravity", "gemini", 200);
        log.Start("ask", "still running", null, null, null, null); // lost on restart: only finished calls are written

        var again = Log();
        var call = Assert.Single(again.Day(AiLog.DayOf(Now)));
        Assert.True(call.Failed);
        Assert.Equal(("prompt too long", "antigravity", "p1"), (call.Error, call.Provider, call.Prompt));
    }

    [Fact]
    public void Days_older_than_a_week_are_deleted_and_the_days_list_starts_today()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "2026-11-20.jsonl"), "");
        File.WriteAllText(Path.Combine(_dir, "2026-12-05.jsonl"), "");
        var log = Log();
        Assert.False(File.Exists(Path.Combine(_dir, "2026-11-20.jsonl")));
        Assert.Equal([new DateOnly(2026, 12, 8), new DateOnly(2026, 12, 5)], log.Days());
    }

    [Fact]
    public void The_month_count_adds_every_day_of_the_month_even_those_whose_calls_were_deleted()
    {
        void Spend(DateTimeOffset at, long tin, long tout)
        {
            var log = new AiLog(_dir, () => at);
            log.End(log.Start("ask", "q", null, null, null, null), "a", null, "claude", "sonnet", 10, tin, tout);
        }
        Spend(new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero), 5000, 500); // last month: not counted
        Spend(new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero), 1000, 100);   // this month, older than a week by Now
        Spend(new(2026, 12, 5, 9, 0, 0, TimeSpan.Zero), 2000, 200);
        var log = Log();
        Assert.False(File.Exists(Path.Combine(_dir, "2026-12-01.jsonl"))); // its calls went, its tokens stay
        log.End(log.Start("ask", "q", null, null, null, null), "a", null, "claude", "sonnet", 10, 300, 30);
        Assert.Equal((3300L, 330L), log.MonthTokens(AiLog.DayOf(Now)));
        Assert.Equal((3300L, 330L), Log().MonthTokens(AiLog.DayOf(Now))); // after a restart too
        Assert.Equal((5000L, 500L), Log().MonthTokens(new DateOnly(2026, 11, 30)));
        Assert.Equal(new DateOnly(2026, 12, 1), AiLog.MonthOf(Now));
    }

    [Fact]
    public void Calls_are_kept_for_30_days_or_as_many_as_set()
    {
        foreach (var ago in new[] { 40, 29, 10 })
        {
            var then = new AiLog(_dir, () => Now.AddDays(-ago), 90);
            then.End(then.Start("ask", "p", null, null, null, null), "a", null, null, null, 10);
        }
        int[] Ago(AiLog log) => [.. log.Days().Select(d => AiLog.DayOf(Now).DayNumber - d.DayNumber)];
        Assert.Equal([0, 10, 29, 40], Ago(Log(90)));
        Assert.Equal(30, new Crew.Core.Settings.CrewSettings().AiLogDays);
        Assert.Equal([0, 10, 29], Ago(new AiLog(_dir, () => Now)));
        Assert.Equal([0, 10], Ago(Log(14)));
    }

    [Fact]
    public void The_latest_day_is_the_last_one_with_calls_until_today_has_one()
    {
        Assert.Equal(new DateOnly(2026, 12, 8), Log().LatestDay()); // nothing logged: today
        var before = new AiLog(_dir, () => Now.AddDays(-2));
        before.End(before.Start("ask", "p", null, null, null, null), "a", null, null, null, 10);
        var log = Log();
        Assert.Equal(new DateOnly(2026, 12, 6), log.LatestDay());
        log.Start("ask", "p", null, null, null, null); // running counts too
        Assert.Equal(new DateOnly(2026, 12, 8), log.LatestDay());
    }

    [Fact]
    public void Token_counts_are_short()
    {
        Assert.Equal(["940", "1.2k", "48k", "1.5M"], new long[] { 940, 1240, 48_200, 1_500_000 }.Select(AiLog.Short));
    }

    [Fact]
    public void Relay_answers_carry_their_tokens()
    {
        var r = RelayClient.ParseAsk("""{"answer":"ok","provider":"p","model":"m","tokens_in":10940,"tokens_out":27,"duration_ms":3404}""", 5);
        Assert.Equal((10940L, 27L), (r.TokensIn, r.TokensOut));
    }

    [Fact]
    public void A_long_command_is_kept_short_in_the_log()
    {
        Assert.Equal("Running git status", AiLog.ShortStep("Running git status"));
        Assert.Equal("Running python -c \"…", AiLog.ShortStep("Running python -c \"\nprint(1)\""));
        Assert.Equal(new string('a', 100) + "…", AiLog.ShortStep(new string('a', 300)));
    }
}
