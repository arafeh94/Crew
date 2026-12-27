using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Git;
using Crew.Core.Handlers;
using Crew.Core.Settings;
using Crew.Core.Sql;

namespace Crew.Core.Tests;

/// <summary>Ask Claude's follow-ups carry on the session behind the thread's last answer.</summary>
public class GitSessionTests
{
    private static readonly GitState State = new("app", "dev", false, [], []);

    private sealed class SessionRelay : IRelay
    {
        public List<AskRequest> Asked { get; } = [];
        public string Session { get; set; } = "s-1";

        public Task<AskResult> AskAsync(AskRequest r, CancellationToken ct)
        {
            Asked.Add(r);
            return Task.FromResult(new AskResult("{\"answer\": \"done\", \"next\": []}", null, r.Provider, r.Model, null, 5, 900, 20, 800, 3, 40_000, r.Session ?? Session));
        }

        public Task<IReadOnlyList<RelayProviderModels>> ModelsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<RelayProviderModels>>([]);
    }

    private static CrewSettings Claude() => new() { GitAskReadOnly = false, GitModel = new ModelRef("claude", "opus") };

    [Fact]
    public async Task The_next_question_goes_on_in_the_session_with_only_what_is_new()
    {
        var relay = new SessionRelay();
        var s = Claude();
        var (first, _, _) = await GitAssist.AskAsync(relay, State, [], "fix the build", s, CancellationToken.None, folder: "C:/repo");
        Assert.Null(relay.Asked[0].Session);
        Assert.Equal(("s-1", "claude", 40_000L), (first!.Session!.Id, first.Session.Provider, first.Session.Context));

        await GitAssist.AskAsync(relay, State with { Current = "main" }, [(true, "fix the build"), (false, "done")], "and the tests?", s, CancellationToken.None,
            folder: "C:/repo", session: first.Session, missed: [(false, "The run failed: exit 1")]);
        var next = relay.Asked[1];
        Assert.Equal("s-1", next.Session);
        Assert.Contains("Checked out: main", next.Prompt);
        Assert.Contains("Crew: The run failed: exit 1", next.Prompt);
        Assert.Contains("Question: and the tests?", next.Prompt);
        Assert.DoesNotContain("The conversation so far", next.Prompt);
        Assert.Contains("The conversation so far", next.FreshPrompt!); // when the session is gone
        Assert.True(next.Prompt.Length < next.FreshPrompt!.Length / 3, $"{next.Prompt.Length} of {next.FreshPrompt.Length}");
    }

    [Fact]
    public async Task Read_only_goes_on_in_its_session_too()
    {
        var relay = new SessionRelay();
        var s = Claude();
        s.GitAskReadOnly = true;
        var (first, _, _) = await GitAssist.AskAsync(relay, State, [], "why?", s, CancellationToken.None, folder: "C:/repo");
        Assert.Equal("readonly", first!.Session!.Mode);
        await GitAssist.AskAsync(relay, State, [(true, "why?")], "go on", s, CancellationToken.None, folder: "C:/repo", session: first.Session);
        Assert.Equal(("s-1", "readonly"), (relay.Asked[1].Session, relay.Asked[1].Mode));
        Assert.Contains("Local branches", relay.Asked[1].Prompt); // it may not run git: what's on screen is sent
        s.GitAskReadOnly = false; // it was told it only reads: Auto starts its own
        await GitAssist.AskAsync(relay, State, [(true, "why?")], "fix it", s, CancellationToken.None, folder: "C:/repo", session: first.Session);
        Assert.Null(relay.Asked[2].Session);
    }

    [Fact]
    public void A_session_is_left_when_it_is_old_full_or_another_model_s()
    {
        var now = DateTimeOffset.Now;
        var m = new ModelRef("claude", "opus");
        var session = new GitSession("s", "claude", "opus", "auto", now, 40_000);
        Assert.True(session.Carries(m, "auto", now));
        Assert.False(session.Carries(m, "readonly", now));
        Assert.False(session.Carries(m with { Model = "sonnet" }, "auto", now));
        Assert.False(session.Carries(m, "auto", now.AddHours(1)));
        Assert.False((session with { Context = GitSession.MaxContext }).Carries(m, "auto", now));
        Assert.False((session with { Context = 0 }).Carries(m, "auto", now)); // Relay didn't say how full it is
    }

    [Fact]
    public void A_skill_the_session_has_is_not_sent_again()
    {
        var file = Path.GetTempFileName();
        File.WriteAllText(file, "HOW TO DRAW");
        var skill = new FileSkill("figcraft", "FigCraft", [".figcraft"], file);
        var s = State with { OpenFile = "a.figcraft", Skills = [skill], OpenSkill = skill, OpenSkillText = "HOW TO DRAW" };
        var session = new GitSession("s", "claude", "opus", "auto", DateTimeOffset.Now, 1);
        Assert.Contains("HOW TO DRAW", GitAssist.FollowUp(s, session, [], "go on", DateTimeOffset.Now));
        Assert.DoesNotContain("HOW TO DRAW", GitAssist.FollowUp(s, session with { Skills = ["figcraft"] }, [], "go on", DateTimeOffset.Now));
        File.Delete(file);
    }

    [Theory]
    [InlineData("No conversation found with session ID: 1", 0, true)]
    [InlineData("ollama has no [resume] section, so it can't carry on a session", 0, true)]
    [InlineData("You've hit your limit", 0, false)]
    [InlineData("No conversation found with session ID: 1", 10, false)] // it answered: asking again would pay twice
    public void A_gone_session_is_told_from_other_failures(string error, long tokens, bool gone) =>
        Assert.Equal(gone, RelayClient.SessionGone(new AskResult(null, null, null, null, error, 1, tokens)));

    [Fact]
    public void Asked_tables_are_described_and_a_part_of_a_name_finds_them()
    {
        var schema = new SqlSchemaInfo([
            new("orders", "public", ["id", "user_id"], [new("id", "int", false, true), new("user_id", "int", false)]),
            new("order_items", "public", ["id"]), new("users", "auth", ["id"])], [new("orders", "user_id", "users", "id")]);
        Assert.Equal("3 tables: orders, order_items, auth.users", SqlSchemaText.Of(schema, null));
        Assert.Equal("orders\n  id int primary key\n  user_id int not null\n  user_id -> users.id", SqlSchemaText.Of(schema, ["ORDERS"]));
        Assert.Contains("order_items", SqlSchemaText.Of(schema, ["order"]));
        Assert.Contains("referenced by orders.user_id", SqlSchemaText.Of(schema, ["auth.users"]));
        Assert.Contains("No table like nope", SqlSchemaText.Of(schema, ["nope"]));
    }
}
