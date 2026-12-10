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
    public void The_open_file_is_named_and_its_diff_goes_first()
    {
        CommitFile[] files = [new("a.py", null, "M", 1, 0), new("crud/offered_course.py", null, "M", 1, 0), new("z.py", null, "M", 1, 0)];
        Assert.Equal(["crud/offered_course.py", "a.py", "z.py"], GitAssist.DiffOrder(files, "crud/offered_course.py").Select(f => f.Path));
        Assert.Equal(files, GitAssist.DiffOrder(files, null));

        var state = new GitState("Crew", "ship", false, [B("ship", 0, 0, current: true)], [],
            SelectedCommit: new LogCommit("00be11faaaa", ["f82e2f5"], "Souheir", Now.AddHours(-3), "Bank new flow"), CommitFiles: files, CommitDiff: "+subject_id", OpenFile: "crud/offered_course.py");
        Assert.Contains("Open on screen: crud/offered_course.py", GitAssist.Prompt(state, [], "what does this do?", Now));
        Assert.DoesNotContain("Open on screen", GitAssist.Prompt(state with { OpenFile = null }, [], "what does this do?", Now));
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
}
