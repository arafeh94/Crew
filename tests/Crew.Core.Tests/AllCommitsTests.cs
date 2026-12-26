using Crew.Core.Git;

namespace Crew.Core.Tests;

public class AllCommitsTests
{
    private static readonly DateTimeOffset Day = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static LogCommit C(string hash, int minute, params string[] parents) => new(hash, parents, "Sam", Day.AddMinutes(minute), hash);
    private static RepoHistory Repo(string name, LogCommit[] commits, params (string, string)[] tips) =>
        new(name, commits, tips.ToDictionary(t => t.Item1, t => t.Item2), new HashSet<string> { "w3" }, "Sam");

    [Fact]
    public void Commits_of_all_repositories_are_one_list_with_lanes_side_by_side()
    {
        var back = Repo("back", [C("b3", 30, "b1"), C("b2", 20, "b1"), C("b1", 1)], ("dev", "b2"), ("feature/x", "b3"));
        var web = Repo("web", [C("w3", 25, "w2"), C("w2", 10)], ("dev", "w3"));
        var (rows, lanes) = AllCommits.Lay([back, web], ["dev"], 10);
        Assert.Equal(["b3", "w3", "b2", "w2", "b1"], rows.Select(r => r.Commit.Hash));
        Assert.Equal(["feature/x", "dev", "dev", "dev", "dev"], rows.Select(r => r.Branch));
        Assert.Equal(3, lanes); // two in back, one in web
        Assert.Equal([0, 2, 1, 2, 0], rows.Select(r => r.Lane));
        Assert.Equal([true, false, true, true, true], rows.Select(r => r.Pushed));
        Assert.Empty(rows[0].Before);
        Assert.Equal([new OpenLane(0, 0)], rows[1].Others);
        Assert.Equal([new OpenLane(2, 1)], rows[2].Others); // web's line passes back's commit
        Assert.Empty(rows[4].Others); // web began above
        Assert.Equal(["b3", "w3"], AllCommits.Lay([back, web], ["dev"], 2).Rows.Select(r => r.Commit.Hash));
    }

    [Fact]
    public void A_merged_branch_that_is_gone_goes_to_the_branch_it_was_merged_in()
    {
        LogCommit[] commits = [C("m", 9, "a", "x"), C("x", 8, "a"), C("a", 1)];
        var on = AllCommits.BranchOf(commits, new Dictionary<string, string> { ["new"] = "m", ["main"] = "m" }, ["main"]);
        Assert.Equal(["main", "main", "main"], commits.Select(c => on[c.Hash]));
        var tips = AllCommits.Tips("refs/remotes/origin/HEAD\u001f1\nrefs/remotes/origin/dev\u001f2\nrefs/heads/dev\u001f3\nrefs/remotes/origin/only\u001f4\n");
        Assert.Equal(["dev", "dev\n", "only"], tips.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("3", tips["dev"]);
    }
}
