using Crew.Core.Ai;
using Crew.Core.Git;
using Crew.Core.Settings;

namespace Crew.Core.Tests;

public class GitCompareTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "crew-compare-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    [Fact]
    public void A_model_is_asked_alone_with_nothing_to_fall_back_on()
    {
        var s = new CrewSettings { AiChain = [new ModelRef("claude", "claude-opus-5-6"), new ModelRef("ori", "gpt")], AiFallbackToAuto = true, GitAskReadOnly = true };
        var only = GitCompare.Only(s, new ModelRef("opencode", "deepseek-free"));
        Assert.Equal(["opencode/deepseek-free"], only.ChainFor(AiJob.Git).Select(m => m.Id));
        Assert.True(only.GitAskReadOnly); // the rest is as it was
        Assert.Equal(2, s.AiChain.Count); // and the settings themselves aren't touched
    }

    [Fact]
    public void Each_model_gets_its_own_branch()
    {
        var taken = new HashSet<string> { "claude/cache-modules-opus-5-6" };
        Assert.Equal("claude/cache-modules-opus-5-6-2", GitCompare.BranchFor("claude/cache-modules", new ModelRef("claude-work", "claude-opus-5-6"), taken));
        Assert.Equal("claude/cache-modules-gpt-6-3-astra", GitCompare.BranchFor("claude/cache-modules", new ModelRef("ori", "openai/gpt-6.3-astra"), taken));
        Assert.Equal("claude/cache-modules-ori", GitCompare.BranchFor("claude/cache-modules", new ModelRef("ori", null), taken));
    }

    [Fact]
    public void A_cards_compare_is_kept_in_its_turn()
    {
        var member = new GitCompare.Member("g1", "ori/gpt", "claude/x-gpt");
        var plan = GitCompare.PlanOf("Cache it", "", "dev", "abc", "ready", member);
        Assert.Equal(member, GitCompare.MemberOf(plan));
        Assert.Null(GitCompare.MemberOf(GitCompare.PlanOf("Cache it", "", "dev", "abc", "committed")));
        Assert.Equal(new ModelRef("ori", "openai/gpt-6.3"), GitCompare.ModelOf("ori/openai/gpt-6.3"));
        Assert.Equal("ori/openai/gpt-6.3", GitCompare.ModelOf("ori/openai/gpt-6.3").Id);
    }

    [Fact]
    public void Picks_are_tallied_per_model_per_repo()
    {
        var path = Path.Combine(_dir, "git-compare.json");
        var store = new CompareStore(path);
        store.SetModels(@"C:\code\api", ["a/1", "b/2", "c/3", "d/4"]);
        store.Ran(@"C:\code\api", ["a/1", "b/2"]);
        store.Ran(@"C:\code\api", ["a/1", "b/2"]);
        store.Picked(@"C:\code\api", "a/1");

        var again = new CompareStore(path); // read back from the file
        Assert.Equal(["a/1", "b/2", "c/3"], again.Models(@"C:\Code\API\")); // three at most; the path's case and end don't matter
        Assert.Equal("picked 1 of 2", again.Note(@"C:\code\api", "a/1"));
        Assert.Equal("picked 0 of 2", again.Note(@"C:\code\api", "b/2"));
        Assert.Equal("new here", again.Note(@"C:\code\api", "c/3"));
        Assert.Equal("new here", again.Note(@"C:\code\web", "a/1"));
    }
}
