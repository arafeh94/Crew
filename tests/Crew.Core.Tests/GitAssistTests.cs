using Crew.Core.Ai;
using Crew.Core.Git;

namespace Crew.Core.Tests;

public class GitAssistTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private static LocalBranch B(string name, int ahead, int behind, bool current = false, string? upstream = "origin/x") =>
        new(name, upstream, ahead, behind, false, "last", Now.AddHours(-2), current, current ? "C:/repo" : "");

    [Fact]
    public void Suggestions_pull_push_pr_and_old_stashes()
    {
        var state = new GitState("Crew", "ship", false, [B("ship", 2, 3, current: true), B("dev", 0, 1), B("app", 0, 4)],
            [new StashEntry("stash@{0}", "WIP", Now.AddDays(-9))],
            LastPullAll: [new BranchPull("jeff", PullOutcome.Skipped, Reason: "it would conflict")]);
        var kinds = GitAssist.Suggestions(state, "main", Now).Select(s => s.Kind).ToList();
        Assert.Equal([GitSuggestionKind.Pull, GitSuggestionKind.PullAll, GitSuggestionKind.Push, GitSuggestionKind.CreatePr, GitSuggestionKind.Stashes, GitSuggestionKind.Ask], kinds);
        Assert.Equal("Pull 3 new commits on ship", GitAssist.Suggestions(state, "main", Now)[0].Text);
        Assert.Equal("Why was jeff skipped?", GitAssist.Suggestions(state, "main", Now)[^1].Text);
    }

    [Fact]
    public void No_pr_suggestion_on_the_main_branch()
    {
        var state = new GitState("Crew", "main", false, [B("main", 0, 0, current: true)], []);
        Assert.Empty(GitAssist.Suggestions(state, "main", Now));
    }

    [Fact]
    public void Commands_to_run_are_offered_only_where_a_change_could_be()
    {
        var state = new GitState("Crew", "ship", false, [B("ship", 0, 0, current: true)], []);
        var auto = GitAssist.Prompt(state, [], "run them", Now, reads: true, changes: true);
        Assert.Contains(GitAgent.RunGuide.Trim(), auto);
        Assert.Contains("\"run\" only for a command that keeps running", auto);
        var readOnly = GitAssist.Prompt(state, [], "run them", Now, reads: true, changes: false);
        Assert.DoesNotContain("\"run\"", readOnly);
    }

    [Theory]
    [InlineData(3, "at most 3 at once")]
    [InlineData(0, "Work alone")]
    public async Task Agents_are_capped_as_set_where_the_provider_has_them(int most, string told)
    {
        var state = new GitState("Crew", "ship", false, [B("ship", 0, 0, current: true)], []);
        var s = new Crew.Core.Settings.CrewSettings { GitAskAgents = most };
        s.SetJobModel(AiJob.Git, new ModelRef("claude-work", "claude-sonnet-5-6"));
        async Task<AskRequest> Asked(bool has)
        {
            AskRequest? got = null;
            GitSession? began = null;
            var relay = new Heard(r =>
            {
                got = r;
                r.OnEvent!(new RelayEvent(Session: "s1"));
                return new AskResult("""{"answer":"ok"}""", null, "claude-work", "claude-sonnet-5-6", null, 1);
            });
            await GitAssist.AskAsync(relay, state, [], "why?", s, CancellationToken.None, folder: "C:/repo", live: new GitAskLive(_ => has, Began: b => began = b));
            Assert.Equal(("s1", "auto"), (began!.Id, began.Mode));
            Assert.True(began.Carries(new ModelRef("claude-work", "claude-sonnet-5-6"), "auto", DateTimeOffset.Now));
            return got!;
        }
        var with = await Asked(has: true);
        Assert.Equal(most, with.Agents);
        Assert.Contains(told, with.Prompt);
        var without = await Asked(has: false);
        Assert.Null(without.Agents);
        Assert.DoesNotContain("You can have agents", without.Prompt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void It_works_alone_unless_agents_are_asked_for_or_the_work_is_too_big(bool named)
    {
        var told = GitAgent.AgentsGuide(3, handOff: false, named);
        Assert.Contains("Work alone unless", told);
        Assert.Contains("The developer asks for agents, or names one.", told);
        Assert.Contains("alone from what you know", told); // what it read before a stop isn't handed to one that starts over
        Assert.Contains("you already know (files, lines, findings)", told);
        Assert.StartsWith("Work alone: no agents", GitAgent.AgentsGuide(0, handOff: true, named));

        var always = GitAgent.AgentsGuide(3, handOff: false, named, always: true);
        Assert.Contains("don't answer this one alone", always);
        Assert.DoesNotContain("Work alone unless", always);
        Assert.StartsWith("Work alone: no agents", GitAgent.AgentsGuide(0, handOff: true, named, always: true)); // Off wins
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Agents_on_for_every_question_are_said_in_a_new_session_and_in_one_carried_on(bool carried)
    {
        var state = new GitState("Crew", "ship", false, [B("ship", 0, 0, current: true)], []);
        var s = new Crew.Core.Settings.CrewSettings { GitAskAgentsAlways = true };
        s.SetJobModel(AiJob.Git, new ModelRef("claude-work", "claude-sonnet-5-6"));
        var session = carried ? new GitSession("s1", "claude-work", "claude-sonnet-5-6", "auto", DateTimeOffset.Now, 1000) : null;
        AskRequest? got = null;
        await GitAssist.AskAsync(new Heard(r => { got = r; return new AskResult("""{"answer":"ok"}""", null, "claude-work", "claude-sonnet-5-6", null, 1); }),
            state, [], "check it", s, CancellationToken.None, folder: "C:/repo", session: session, live: new GitAskLive(_ => true) { Leads = _ => true });
        Assert.Equal(carried ? "s1" : null, got!.Session);
        Assert.Contains("don't answer this one alone", got.Prompt);
    }

    [Fact]
    public void An_answer_takes_the_form_the_question_needs()
    {
        var state = new GitState("Crew", "ship", false, [B("ship", 0, 0, current: true)], []);
        var prompt = GitAssist.Prompt(state, [], "check the added routes", DateTimeOffset.Now, reads: true);
        Assert.StartsWith("You work for a developer in Crew", prompt);
        Assert.Contains("a table when several things share the same facts", prompt);
        Assert.DoesNotContain("no headings", prompt);
        Assert.Contains("Pull all branches", prompt); // still names Crew's buttons
        Assert.Contains("say what you couldn't check and why", prompt);
    }

    [Fact]
    public async Task Its_named_agents_go_with_the_question_where_the_model_can_lead_them()
    {
        var state = new GitState("Crew", "ship", false, [B("ship", 0, 0, current: true)], []);
        var s = new Crew.Core.Settings.CrewSettings
        {
            GitAskAgents = 2,
            AgentRoles = [new AgentRole { Name = "Database expert", About = "Checks migrations.", Edits = false }],
            GitAskTeam = [new() { Name = "Maya", Role = "Developer" }, new() { Name = "Omar", Role = "Database expert", Provider = "codex", Model = "gpt-5.6-luna" }, new() { Name = "Lena", Role = "Tester" }],
        };
        s.SetJobModel(AiJob.Git, new ModelRef("claude-work", "claude-sonnet-5-6"));
        async Task<AskRequest> Asked(bool leads)
        {
            AskRequest? got = null;
            await GitAssist.AskAsync(new Heard(r => { got = r; return new AskResult("""{"answer":"ok"}""", null, "claude-work", "claude-sonnet-5-6", null, 1); }),
                state, [], "check it", s, CancellationToken.None, folder: "C:/repo", live: new GitAskLive(_ => true) { Leads = _ => leads, Thread = "t1" });
            return got!;
        }
        var r = await Asked(leads: true);
        Assert.Equal(["Maya", "Omar"], r.Team!.Select(m => m.Name)); // Lena is kept for when three may work
        Assert.Equal((null, null, "auto"), (r.Team![0].Provider, r.Team[0].Model, r.Team[0].Mode));
        Assert.Equal(("codex", "gpt-5.6-luna", "readonly", "Checks migrations."), (r.Team[1].Provider, r.Team[1].Model, r.Team[1].Mode, r.Team[1].About));
        Assert.Contains("You lead 2 agents", r.Prompt);
        Assert.DoesNotContain("You can have agents", r.Prompt);
        var alone = await Asked(leads: false);
        Assert.Null(alone.Team);
        Assert.Equal(("t1", null), (r.Conversation, alone.Conversation)); // they remember the thread
        Assert.Contains("You can have agents, at most 2 at once", alone.Prompt);
        s.GitAskAgents = 0;
        Assert.Null((await Asked(leads: true)).Team);
    }

    [Fact]
    public void New_agents_have_their_own_names_and_take_any_part()
    {
        AgentMember[] mine = [new() { Name = "Maya", Role = "Tester" }];
        var team = AgentTeam.Filled(mine, GitAgent.MaxAgents, new Random(1));
        Assert.Equal(GitAgent.MaxAgents, team.Count);
        Assert.Same(mine[0], team[0]);
        Assert.Equal("Tester", team[0].Role); // the user's own pick stays
        Assert.All(team.Skip(1), m => Assert.Equal(AgentTeam.Anything, m.Role));
        Assert.Equal(AgentTeam.Anything, AgentTeam.WellKnown[0].Name);
        Assert.True(AgentTeam.WellKnown[0].Edits);
        Assert.Equal(team.Count, team.Select(m => m.Name).Distinct().Count());
        Assert.All(team, m => Assert.True(m.SameAsChat && AgentTeam.CanName(team, team.IndexOf(m), m.Name)));
        Assert.Equal(team, AgentTeam.Filled(team, 3, new Random(1))); // fewer at once keeps the rest

        Assert.All(new[] { "", "  ", "lead", "ALL", "maya", "a\"b", new string('x', 25) }, n => Assert.False(AgentTeam.CanName(team, 1, n)));
        var s = new Crew.Core.Settings.CrewSettings();
        Assert.Equal(["Give it a name", "There is a tester already", "Say what it does", null],
            new[] { ("", "x"), ("tester", "x"), ("Expert", " "), ("Expert", "x") }.Select(r => AgentTeam.Problem(s, r.Item1, r.Item2)));
        Assert.False(AgentTeam.Role(s, "Gone").Edits);
    }

    [Fact]
    public void Agents_and_roles_are_kept_in_the_settings()
    {
        var s = new Crew.Core.Settings.CrewSettings { GitAskTeam = [new() { Name = "Omar", Role = "Expert", Provider = "codex", Model = "m" }], AgentRoles = [new() { Name = "Expert", About = "x", Edits = true }] };
        var json = System.Text.Json.JsonSerializer.Serialize(s);
        var back = System.Text.Json.JsonSerializer.Deserialize<Crew.Core.Settings.CrewSettings>(json)!;
        Assert.Equal(("Omar", "Expert", "codex", "m"), (back.GitAskTeam[0].Name, back.GitAskTeam[0].Role, back.GitAskTeam[0].Provider, back.GitAskTeam[0].Model));
        Assert.True(AgentTeam.Role(back, "expert").Edits);
        Assert.DoesNotContain("SameAsChat", json);
    }

    private sealed class Heard(Func<AskRequest, AskResult> answer) : IRelay
    {
        public Task<AskResult> AskAsync(AskRequest r, CancellationToken ct) => Task.FromResult(answer(r));
        public Task<IReadOnlyList<RelayProviderModels>> ModelsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<RelayProviderModels>>([]);
    }

    [Fact]
    public void A_provider_has_agents_when_its_file_or_its_base_says_so()
    {
        string? Read(string p) => p switch
        {
            "claude" => "name = \"claude\"\n[agents]\noff = [\"--disallowedTools\", \"Agent\"]\n",
            "work" => "name = \"work\"\nextends = \"claude\"\n",
            "codex" => "name = \"codex\"\n",
            _ => null,
        };
        Assert.True(RelayAgents.HasAgents("claude", Read));
        Assert.True(RelayAgents.HasAgents("work", Read));
        Assert.False(RelayAgents.HasAgents("codex", Read));
        Assert.False(RelayAgents.HasAgents("gone", Read));
        Assert.False(RelayAgents.LeadsTeam("claude", Read));
        string? Leads(string p) => p == "claude" ? Read(p) + "team = [\"--mcp-config\", \"{relay_mcp_config}\"]\n" : Read(p);
        Assert.True(RelayAgents.LeadsTeam("claude", Leads) && RelayAgents.LeadsTeam("work", Leads));
    }

    [Fact]
    public void A_linked_project_names_every_repository_and_starts_no_agents()
    {
        var state = new GitState("Shop", "main", false, [], [], OpenFile: "shop_web/src/app.ts", On: "shop_web",
            Linked: new LinkedChat("Shop", [new LinkedPart("shop_backend", "C:/a/shop_backend", "main", false), new LinkedPart("shop_web", "C:/a/shop_web", "dev", true)]));
        var prompt = GitAssist.Prompt(state, [], "add it", Now, reads: true, changes: true);
        Assert.Contains("- shop_backend: C:/a/shop_backend, on main\n", prompt.ReplaceLineEndings("\n"));
        Assert.Contains("- shop_web: C:/a/shop_web, on dev (uncommitted changes)", prompt);
        Assert.Contains("You're in shop_backend's folder.", prompt);
        Assert.Contains("Open on screen: shop_web/src/app.ts", prompt);
        Assert.DoesNotContain("Repository: Shop", prompt);
        Assert.DoesNotContain("linked in Crew", GitAssist.Prompt(state with { Linked = null }, [], "add it", Now, reads: true));

        var json = System.Text.Json.JsonDocument.Parse("""{"answer":"ok","agents":[{"title":"t","task":"x"}],"run":[{"title":"Web","command":"npm run dev","repo":"shop_web"},{"title":"Api","command":"npm run dev","repo":"shop_backend"}]}""").RootElement;
        var answer = GitAgent.Parse(new AskResult(null, json, null, null, null, 0), "", [])!;
        Assert.Null(answer.Agents);
        Assert.Equal(["shop_web", "shop_backend"], answer.Run!.Select(r => r.Repo));
    }

    [Fact]
    public void Prompt_has_the_state_the_history_and_a_cut_diff()
    {
        var commit = new LogCommit("9c1f2b0aaaa", ["1e44d6a"], "Ahmad", Now.AddHours(-3), "FeedRow: refit");
        var state = new GitState("Crew", "ship", true, [B("ship", 1, 0, current: true)], [], SelectedCommit: commit,
            CommitFiles: [new CommitFile("FeedRow.cs", null, "M", 6, 1)], CommitDiff: new string('x', GitAssist.MaxDiff + 50));
        var prompt = GitAssist.Prompt(state, [(true, "hi"), (false, "hello")], "Explain it", Now);
        Assert.Contains("Checked out: ship (uncommitted changes)", prompt);
        Assert.Contains("- ship [current]: origin/x ↑1 ↓0", prompt);
        Assert.Contains("Selected commit: 9c1f2b0 \"FeedRow: refit\" by Ahmad, 3h ago", prompt);
        Assert.Contains("M FeedRow.cs +6 −1", prompt);
        Assert.Contains("(only the start: it's long)", prompt);
        Assert.DoesNotContain(new string('x', GitAssist.MaxDiff + 1), prompt);
        Assert.Contains("Developer: hi", prompt);
        Assert.Contains("Question: Explain it", prompt);
    }

    [Fact]
    public void A_file_open_from_Files_is_the_one_in_the_folder_not_a_diff()
    {
        var state = new GitState("Crew", "ship", false, [B("ship", 0, 0, current: true)], [], OpenFile: "docs/story.md");
        var prompt = GitAssist.Prompt(state, [], "what's missing here?", Now);
        Assert.Contains("Open on screen: docs/story.md, as it is in the folder now.", prompt);
        Assert.DoesNotContain("its diff in", prompt);
    }

    [Fact]
    public void The_open_file_is_named_and_only_its_diff_is_sent()
    {
        CommitFile[] files = [new("a.py", null, "M", 1, 0), new("crud/offered_course.py", null, "M", 1, 0), new("z.py", null, "M", 1, 0)];
        Assert.Equal(["crud/offered_course.py"], GitAssist.DiffFiles(files, "crud/offered_course.py", whole: false).Select(f => f.Path));
        Assert.Equal(["crud/offered_course.py", "a.py", "z.py"], GitAssist.DiffFiles(files, "crud/offered_course.py", whole: true).Select(f => f.Path)); // Explain
        Assert.Equal(files, GitAssist.DiffFiles(files, null, whole: false));

        var state = new GitState("Crew", "ship", false, [B("ship", 0, 0, current: true)], [],
            SelectedCommit: new LogCommit("00be11faaaa", ["f82e2f5"], "Souheir", Now.AddHours(-3), "Bank new flow"), CommitFiles: files, CommitDiff: "+subject_id", OpenFile: "crud/offered_course.py");
        Assert.Contains("Open on screen: crud/offered_course.py", GitAssist.Prompt(state, [], "what does this do?", Now));
        Assert.DoesNotContain("Open on screen", GitAssist.Prompt(state with { OpenFile = null }, [], "what does this do?", Now));
    }

    [Fact]
    public void An_ordinary_question_carries_little()
    {
        var commit = new LogCommit("9c1f2b0aaaa", ["1e44d6a"], "Ahmad", Now.AddHours(-3), "Refit");
        var branches = Enumerable.Range(0, 25).Select(i => B("quiet" + i, 0, 0)).Append(B("ship", 1, 0, current: true)).Append(B("late", 0, 5)).ToList();
        var state = new GitState("Crew", "ship", false, branches, [], SelectedCommit: commit,
            CommitFiles: Enumerable.Range(0, 40).Select(i => new CommitFile($"f{i}.cs", null, "M", 1, 0)).ToList(), CommitDiff: new string('x', GitAssist.MaxDiff));
        var prompt = GitAssist.Prompt(state, [(false, new string('y', 5000))], "why?", Now);
        Assert.DoesNotContain(new string('x', GitAssist.ShortDiff + 1), prompt);
        Assert.DoesNotContain(new string('y', 601), prompt);
        Assert.Contains("- late: origin/x ↑0 ↓5", prompt);
        Assert.DoesNotContain("- quiet0", prompt);
        Assert.Contains("25 more, in sync or never pushed: quiet0, quiet1", prompt);
        Assert.Contains("and 25 more", prompt);
        Assert.Contains("- quiet7: ", GitAssist.Prompt(state, [], "is quiet7 old?", Now)); // named in the question
        var explain = GitAssist.Prompt(state with { WholeCommit = true }, [], "Explain it", Now);
        Assert.Contains(new string('x', GitAssist.MaxDiff), explain);
        Assert.DoesNotContain("Local branches", explain);
        var pulled = GitAssist.Prompt(state with { LastPullAll = [new("a", PullOutcome.UpToDate), new("b", PullOutcome.UpToDate), new("late", PullOutcome.Skipped, Reason: "it would conflict")] }, [], "why?", Now);
        Assert.Contains("- late: skipped, it would conflict", pulled);
        Assert.Contains("- 2 already up to date", pulled);
    }

    [Fact]
    public void A_model_that_reads_for_itself_is_told_where_to_look_not_sent_the_contents()
    {
        var state = new GitState("Crew", "ship", true, [B("ship", 1, 0, current: true), B("late", 0, 5)], [new StashEntry("stash@{0}", "WIP", Now)],
            LastPullAll: [new BranchPull("jeff", PullOutcome.Skipped, Reason: "it would conflict")], SelectedBranch: "ship",
            SelectedCommit: new LogCommit("00be11faaaa", ["f82e2f5"], "Souheir", Now.AddHours(-3), "Bank new flow"),
            CommitFiles: [new CommitFile("z.py", null, "M", 1, 0)], CommitDiff: "+subject_id", OpenFile: "crud/offered_course.py");
        var prompt = GitAssist.Prompt(state, [], "what does this do?", Now, reads: true);
        Assert.Contains("Checked out: ship (uncommitted changes)", prompt);
        Assert.Contains("Selected commit: 00be11f", prompt);
        Assert.Contains("Open on screen: crud/offered_course.py, its diff in 00be11f", prompt);
        Assert.Contains("jeff (it would conflict)", prompt); // Crew's own doing: git can't tell it
        Assert.Contains("For a change or a fix, work here", prompt); // Auto works in the folder itself
        Assert.Contains("Only read", GitAssist.Prompt(state, [], "what does this do?", Now, reads: true, changes: false));
        foreach (var sent in new[] { "+subject_id", "Local branches", "WIP", "z.py" }) Assert.DoesNotContain(sent, prompt);
    }

    [Theory]
    [InlineData("claude", "auto")]
    [InlineData("codex", "auto")]
    [InlineData("opencode", "readonly")]
    [InlineData("deepcode", "readonly")]
    [InlineData("claude-ollama-laptop", "readonly")]
    public void Auto_only_for_the_providers_that_have_it(string provider, string mode)
    {
        Assert.Equal(mode, GitAssist.ModeFor(new ModelRef(provider, "m"), readOnly: false));
        Assert.Equal("readonly", GitAssist.ModeFor(new ModelRef(provider, "m"), readOnly: true));
    }

    [Fact]
    public async Task Each_model_is_asked_in_its_own_mode_in_the_repos_folder()
    {
        var relay = new ModeRelay();
        var s = new Crew.Core.Settings.CrewSettings { GitModel = new ModelRef("claude", "opus"), AiChain = [new ModelRef("opencode", "free")] };
        Assert.True(GitAssist.NeedsDiff(s, readOnly: false)); // the second one can't look for itself
        var state = new GitState("Crew", "ship", false, [B("ship", 0, 0, current: true)], []);
        var (answer, _, _) = await GitAssist.AskAsync(relay, state, [], "hi", s, CancellationToken.None, folder: "C:/repo");
        Assert.Equal("fine", answer?.Text);
        Assert.Equal([("claude", "auto", "C:/repo"), ("opencode", "readonly", "C:/repo")], relay.Asked.Select(r => (r.Provider, r.Mode, r.Cwd)));
        Assert.DoesNotContain("Local branches", relay.Asked[0].Prompt);
        Assert.Contains("Local branches", relay.Asked[1].Prompt);
    }

    [Fact]
    public async Task In_Auto_the_model_works_in_the_folder_itself_with_no_time_limit()
    {
        var relay = new Fakes.FakeRelay();
        relay.Results.Enqueue(new AskResult("""{"answer":"Fixed it.","plan":{"branch":"x","steps":["Edit"],"message":"Edit"}}""", null, "claude", "m", null, 0));
        var s = new Crew.Core.Settings.CrewSettings { GitModel = new ModelRef("claude", "m") };
        var state = new GitState("Crew", "ship", false, [B("ship", 0, 0, current: true)], []);
        var (answer, _, _) = await GitAssist.AskAsync(relay, state, [], "fix the build", s, CancellationToken.None, folder: "C:/repo", readsGit: p => p == "claude");
        Assert.Null(answer?.Plan); // it did the work: no copy of the branch to carry it out
        Assert.Equal(("auto", "C:/repo"), (relay.Requests[0].Mode, relay.Requests[0].Cwd)); // not lowered to read only
        Assert.Equal(RelayClient.NoLimit, relay.Requests[0].TimeLimit);
        Assert.Contains("You have full access to the developer's checkout", relay.Requests[0].Prompt);
        Assert.DoesNotContain("Local branches", relay.Requests[0].Prompt); // it looks for itself

        var reading = new Fakes.FakeRelay();
        reading.Results.Enqueue(new AskResult("""{"answer":"It's fine."}""", null, "claude", "m", null, 0));
        var ro = new Crew.Core.Settings.CrewSettings { GitModel = new ModelRef("claude", "m"), GitAskReadOnly = true };
        await GitAssist.AskAsync(reading, state, [], "why?", ro, CancellationToken.None, folder: "C:/repo", readsGit: p => p == "claude");
        Assert.Equal("readonly", reading.Requests[0].Mode);
        Assert.Equal(RelayClient.NoLimit, reading.Requests[0].TimeLimit);
    }

    [Fact]
    public void A_reply_wrapped_twice_is_read_as_one()
    {
        static AskResult Reply(string answer) => new(null, System.Text.Json.JsonSerializer.SerializeToElement(new { answer }), null, null, null, 0);
        var twice = GitAgent.Parse(Reply("""{"answer":"Sure.","plan":{"branch":"x","steps":["Edit"],"message":"Edit it"}}"""), "ship", []);
        Assert.Equal("Sure.", twice?.Text);
        Assert.Equal(("ship", "Edit it"), (twice?.Plan?.From, twice?.Plan?.Message));
        var half = GitAgent.Parse(new AskResult("""{"answer":"{\"answer\":\"Sure.\"}","plan":{"branch":"x","steps":["Edit"],"message":"Edit it"}}""", null, null, null, null, 0), "ship", []);
        Assert.Equal(("Sure.", "Edit it"), (half?.Text, half?.Plan?.Message)); // only its words wrapped, the plan outside
        Assert.Equal("{\"a\": 1}", GitAgent.Parse(Reply("{\"a\": 1}"), "ship", [])?.Text); // an answer that is JSON stays as it is
    }

    [Theory]
    [InlineData("readonly = [\"--tools\", \"Read,Grep,Glob,Bash\", \"--permission-mode\", \"default\"]", true)]
    [InlineData("readonly = [\"--tools\", \"Read,Grep,Glob,Bash,ToolSearch\",\n            \"--setting-sources\", \"\"]", true)] // as Relay ships it
    [InlineData("readonly = [\"--tools\", \"Read,Grep,Glob\"]", false)]
    [InlineData("readonly = [\"--sandbox\", \"read-only\"]", false)]
    [InlineData("max = \"auto\"", false)]
    public void Read_only_runs_git_when_its_tools_have_a_shell(string line, bool runs)
    {
        string? Read(string p) => p == "claude" ? "name = \"claude\"\n[permissions]\n" + line : p == "work" ? "extends = \"claude\"" : null;
        Assert.Equal(runs, RelayAgents.ReadOnlyRunsGit("claude", Read));
        Assert.Equal(runs, RelayAgents.ReadOnlyRunsGit("work", Read));
        Assert.False(RelayAgents.ReadOnlyRunsGit("gone", Read));
        Assert.False(RelayAgents.ReadOnlyRunsGit(null, Read));
    }

    [Fact]
    public async Task Read_only_is_never_asked_to_work()
    {
        const string reply = """{"answer":"Sure.","run":[{"title":"Dev","command":"npm run dev"}]}""";
        var state = new GitState("Crew", "ship", false, [B("ship", 0, 0, current: true)], []);
        async Task<(string? Mode, int Run)> Ask(string provider, bool readOnly, GitState? on = null)
        {
            var relay = new Fakes.FakeRelay();
            relay.Results.Enqueue(new AskResult(reply, null, provider, "m", null, 0));
            var s = new Crew.Core.Settings.CrewSettings { GitModel = new ModelRef(provider, "m"), GitAskReadOnly = readOnly };
            var answer = (await GitAssist.AskAsync(relay, on ?? state, [], "edit it", s, CancellationToken.None, folder: "C:/repo")).Answer;
            Assert.True(relay.Requests[0].OwnTools); // Relay gives a read-only mode the ones that only read
            return (relay.Requests[0].Mode, answer?.Run?.Count ?? 0);
        }
        Assert.Equal(("auto", 1), await Ask("claude", readOnly: false));
        Assert.Equal(("readonly", 0), await Ask("claude", readOnly: true));
        Assert.Equal(("readonly", 0), await Ask("opencode", readOnly: false)); // no auto mode: it only reads
        Assert.Equal(("auto", 1), await Ask("claude", readOnly: false, state with { Current = "" })); // detached: it still works in the folder
    }

    [Fact]
    public async Task A_read_only_question_reads_even_with_the_box_in_Auto()
    {
        const string reply = """{"answer":"The plan.","plan":{"branch":"x","steps":["Edit"],"message":"Edit"}}""";
        var relay = new Fakes.FakeRelay();
        relay.Results.Enqueue(new AskResult(reply, null, "claude", "m", null, 0));
        var s = new Crew.Core.Settings.CrewSettings { GitModel = new ModelRef("claude", "m"), GitAskReadOnly = false };
        Assert.True(GitAssist.Auto(s)); // the box says Auto
        var state = new GitState("Crew", "ship", false, [B("ship", 0, 0, current: true)], []);
        var (answer, _, _) = await GitAssist.AskAsync(relay, state, [], "plan it", s, CancellationToken.None, folder: "C:/repo", readOnly: true);
        Assert.Equal("The plan.", answer?.Text);
        Assert.Null(answer?.Plan); // no change comes back, so none starts
        Assert.Equal(("readonly", "C:/repo"), (relay.Requests[0].Mode, relay.Requests[0].Cwd));
        Assert.Contains(GitAgent.ReadOnlyGuide, relay.Requests[0].Prompt);
        Assert.False(s.GitAskReadOnly); // the box's own mode is left as it was
    }

    [Fact]
    public void Do_it_sends_the_answer_whole_and_the_turns_before_it_cut()
    {
        var state = new GitState("Crew", "ship", false, [B("ship", 0, 0, current: true)], []);
        var answer = "1. Add a retry to `src/push.rs:40`\n" + new string('p', 3000) + "\n6. Run the tests";
        var prompt = GitAssist.Prompt(state, [(true, new string('q', 2000)), (false, new string('y', 2000))], GitAssist.CarryOut(answer), Now, reads: true);
        Assert.Contains(answer, prompt); // all of it, far past 600 characters: its last step too
        Assert.Contains("Developer: " + new string('q', 600) + "…", prompt); // the turns before it keep their cut
        Assert.DoesNotContain(new string('q', 601), prompt);
        Assert.DoesNotContain(new string('y', 601), prompt);
    }

    [Fact]
    public async Task Do_it_asks_in_Auto_with_the_whole_answer_and_does_the_work()
    {
        var relay = new Fakes.FakeRelay();
        relay.Results.Enqueue(new AskResult("""{"answer":"On it.","plan":{"branch":"retry","steps":["Edit"],"message":"Add a retry"}}""", null, "claude", "m", null, 0));
        var s = new Crew.Core.Settings.CrewSettings { GitModel = new ModelRef("claude", "m") };
        Assert.True(GitAssist.CanAuto(s));
        var state = new GitState("Crew", "ship", false, [B("ship", 0, 0, current: true)], []);
        var answer = "The plan: " + new string('p', 2000) + " and the end.";
        var (got, _, _) = await GitAssist.AskAsync(relay, state, [(true, "Plan PROJ-1")], GitAssist.CarryOut(answer), s, CancellationToken.None, folder: "C:/repo");
        Assert.Equal("On it.", got?.Text);
        Assert.Null(got?.Plan); // done in the folder, not on a copy
        Assert.Equal("auto", relay.Requests[0].Mode);
        Assert.Contains(answer, relay.Requests[0].Prompt);
        Assert.False(GitAssist.CanAuto(new Crew.Core.Settings.CrewSettings { GitModel = new ModelRef("opencode", "m") })); // no Do it there
    }

    /// <summary>The first model fails, the second answers.</summary>
    private sealed class ModeRelay : IRelay
    {
        public List<AskRequest> Asked { get; } = [];
        public Task<IReadOnlyList<RelayProviderModels>> ModelsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<RelayProviderModels>>([]);
        public Task<AskResult> AskAsync(AskRequest r, CancellationToken ct)
        {
            Asked.Add(r);
            return Task.FromResult(new AskResult(Asked.Count == 1 ? null : "{\"answer\":\"fine\"}", null, r.Provider, r.Model, Asked.Count == 1 ? "busy" : null, 0));
        }
    }

    [Fact]
    public void By_names_the_provider_and_model_that_answered()
    {
        static AskResult R(string? provider, string? model) => new("a", null, provider, model, null, 0);
        Assert.Equal("claude · opus", GitAssist.By(R("claude", "opus")));
        Assert.Equal("ollama", GitAssist.By(R("ollama", " ")));
        Assert.Equal("codex", GitAssist.By(R("codex", "codex")));
        Assert.Null(GitAssist.By(R(null, null)));
    }

    [Fact]
    public void Starters_are_about_the_picked_commit()
    {
        var commit = new LogCommit("6f13b17aaaa", ["1e44d6a"], "Arafeh", Now.AddHours(-11), "Fix lockdown check");
        var state = new GitState("Crew", "dev", true, [B("dev", 0, 0, current: true)], [], SelectedCommit: commit);
        var auto = GitAssist.Starters(state, "main", auto: true);
        Assert.Equal("For the commit you picked · 6f13b17", auto.Label);
        Assert.Equal([GitStarterKind.Review, GitStarterKind.Explain, GitStarterKind.Tests, GitStarterKind.RunTests], auto.Items.Select(s => s.Kind));
        Assert.Equal("Bugs and risks in 6f13b17", auto.Items[0].Sub);
        Assert.True(auto.Items[0].Whole);
        Assert.Equal(GitAssist.ExplainPrompt(commit), auto.Items[1].Prompt); // the same question as the Explain button
        Assert.Contains("6f13b17 \"Fix lockdown check\"", auto.Items[2].Prompt);
        // Read only changes nothing: no tests to write or run.
        Assert.Equal([GitStarterKind.Review, GitStarterKind.Explain], GitAssist.Starters(state, "main", auto: false).Items.Select(s => s.Kind));
    }

    [Fact]
    public void Starters_on_a_branch_review_it_against_main_and_the_uncommitted_changes_first()
    {
        var state = new GitState("Crew", "dev", true, [B("dev", 2, 0, current: true)], []);
        var starters = GitAssist.Starters(state, "main", auto: true);
        Assert.Equal("On dev", starters.Label);
        Assert.Equal([GitStarterKind.ReviewChanges, GitStarterKind.Review, GitStarterKind.Describe, GitStarterKind.Tests], starters.Items.Select(s => s.Kind));
        Assert.Equal("Review dev", starters.Items[1].Title);
        Assert.Contains("against main", starters.Items[1].Prompt);

        // Another branch picked: the uncommitted changes are the checked-out one's, so they aren't offered.
        var other = GitAssist.Starters(state with { SelectedBranch = "feature" }, "main", auto: false);
        Assert.Equal("On feature", other.Label);
        Assert.Equal([GitStarterKind.Review, GitStarterKind.Describe], other.Items.Select(s => s.Kind));
    }

    [Fact]
    public void Starters_on_the_main_branch_look_around()
    {
        var state = new GitState("Crew", "main", false, [B("main", 0, 0, current: true)], []);
        Assert.Equal([GitStarterKind.Explain, GitStarterKind.Tour, GitStarterKind.RunTests], GitAssist.Starters(state, "main", auto: true).Items.Select(s => s.Kind));
        Assert.Equal([GitStarterKind.Explain, GitStarterKind.Tour], GitAssist.Starters(state, null, auto: false).Items.Select(s => s.Kind));
    }

    [Theory]
    [InlineData("claude-opus-5-5", "Opus 5.5")]
    [InlineData("claude · claude-sonnet-5-5", "Sonnet 5.5")]
    [InlineData("claude-work · opus", "Opus")]
    [InlineData("ollama · qwen3:8b", "qwen3:8b")]
    [InlineData("codex", "codex")]
    public void Model_names_read_as_people_say_them(string modelOrBy, string expected) =>
        Assert.Equal(expected, RelayAgentCli.ModelName(modelOrBy));

    [Fact]
    public void An_answer_is_Claudes_with_its_model_or_another_models_by_name()
    {
        Assert.Equal(("Claude", "Opus 5.5", true), RelayAgentCli.Speaker("claude-work · claude-opus-5-5"));
        Assert.Equal(("Claude", null, true), RelayAgentCli.Speaker("claude"));
        Assert.Equal(("Crew AI", null, true), RelayAgentCli.Speaker(null));
        Assert.Equal(("Claude", "Sonnet", true), RelayAgentCli.Speaker("work · sonnet"));
        Assert.Equal(("qwen3:8b", null, false), RelayAgentCli.Speaker("ollama · qwen3:8b"));
    }
}
