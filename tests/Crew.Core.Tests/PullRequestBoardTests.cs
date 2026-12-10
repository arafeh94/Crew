using System.Text.Json;
using Crew.Core.Git;
using Crew.Core.Settings;

namespace Crew.Core.Tests;

public class PullRequestBoardTests
{
    /// <summary>Answers gh per repo folder: the one query's JSON, or throws for a repo set to fail. Counts the calls.</summary>
    private sealed class FakeGh : IGitRunner
    {
        public Dictionary<string, string> Answers { get; } = [];
        public HashSet<string> Failing { get; } = [];
        public List<string> Calls { get; } = [];

        public Task<string> RunAsync(string repo, IReadOnlyList<string> args, CancellationToken ct)
        {
            lock (Calls) Calls.Add(repo);
            if (Failing.Contains(repo)) throw new InvalidOperationException("gh: not logged in");
            return Task.FromResult(Answers.TryGetValue(repo, out var json) ? json : Answer(""));
        }
    }

    private static string Pr(int n, string updated) => $"[{Node(n, updated)}]";

    private static string Node(int n, string updated) =>
        $$"""{"number":{{n}},"title":"t{{n}}","headRefName":"h","baseRefName":"dev","url":"u","author":{"login":"a"},"isDraft":false,"updatedAt":"{{updated}}","state":"OPEN"}""";

    private static string Answer(string open, string v0 = "", string v1 = "") =>
        $$$$"""{"data":{"viewer":{"login":"a"},"repository":{"squashMergeAllowed":false,"open":{"nodes":[{{{{open}}}}]},"v1":{"nodes":[{{{{v1}}}}]}},"v0":{"nodes":[{{{{v0}}}}]}}}""";

    private static readonly PrFilter[] Every = [.. PullRequestBoard.BuiltInViews.Select(v => v.Filter)];

    [Fact]
    public async Task Every_view_of_every_repo_takes_one_call_per_repo()
    {
        var gh = new FakeGh();
        gh.Answers["C:/a"] = Answer(Node(1, "2026-12-03T10:00:00Z"), v0: Node(1, "2026-12-03T10:00:00Z"));
        gh.Answers["C:/b"] = Answer(Node(2, "2026-12-03T12:00:00Z"), v1: Node(9, "2026-12-01T12:00:00Z"));
        var r = await new PullRequestBoard(new PullRequests(gh)).ReadAsync(["C:/a", "C:/b"], Every, default);
        Assert.Equal(["C:/a", "C:/b"], gh.Calls.Order()); // two repos, six views: two calls
        IEnumerable<int> Of(string view) => r.Of(PullRequestBoard.BuiltInViews.Single(v => v.Name == view).Filter).Select(p => p.Pr.Number);
        Assert.Equal([2, 1], Of("All open")); // newest first
        Assert.Equal([2, 1], Of("Hidden")); // the same list: Crew picks the hidden ones
        Assert.Equal([2, 1], Of("My PRs")); // by "a", who is signed in
        Assert.Equal([1], Of("Needs my review"));
        Assert.Equal([9], Of("Recently merged"));
        Assert.Empty(Of("Drafts"));
        Assert.Equal(["merge", "rebase"], r.Repos["C:/a"].Allowed.Order());
        Assert.Empty(r.Failed);
    }

    [Fact]
    public async Task One_failing_repo_does_not_hide_the_others()
    {
        var gh = new FakeGh();
        gh.Failing.Add("C:/bad");
        gh.Answers["C:/ok"] = Answer(Node(5, "2026-12-03T10:00:00Z"));
        var r = await new PullRequestBoard(new PullRequests(gh)).ReadAsync(["C:/bad", "C:/ok"], Every, default);
        Assert.Single(r.Of(new PrFilter()));
        var failed = Assert.Single(r.Failed);
        Assert.Equal("C:/bad", failed.Repo);
        Assert.Contains("not logged in", failed.Error);
    }

    [Fact]
    public void Branch_kinds()
    {
        Assert.Equal(BranchKind.Critical, PullRequestBoard.Kind("Main"));
        Assert.Equal(BranchKind.Critical, PullRequestBoard.Kind("master"));
        Assert.Equal(BranchKind.Warning, PullRequestBoard.Kind("uat"));
        Assert.Equal(BranchKind.Warning, PullRequestBoard.Kind("staging"));
        Assert.Equal(BranchKind.Neutral, PullRequestBoard.Kind("dev"));
        Assert.Equal(BranchKind.Critical, PullRequestBoard.Kind("prod", critical: ["prod"]));
        Assert.Equal(BranchKind.Neutral, PullRequestBoard.Kind("main", critical: ["prod"]));
    }

    [Fact]
    public void Unread_until_seen_after_update()
    {
        var p = PullRequests.ParseDetails("C:/r", Pr(9, "2026-12-03T10:00:00Z"))[0];
        Assert.True(PullRequestBoard.IsUnread(p, new Dictionary<string, DateTimeOffset>()));
        Assert.False(PullRequestBoard.IsUnread(p, new Dictionary<string, DateTimeOffset> { ["C:/r#9"] = DateTimeOffset.Parse("2026-12-03T11:00:00Z") }));
        Assert.True(PullRequestBoard.IsUnread(p, new Dictionary<string, DateTimeOffset> { ["C:/r#9"] = DateTimeOffset.Parse("2026-12-03T09:00:00Z") }));
    }

    [Fact]
    public void Built_in_views_are_the_spec_five_and_Hidden()
    {
        Assert.Equal(["Needs my review", "My PRs", "All open", "Drafts", "Recently merged", "Hidden"], PullRequestBoard.BuiltInViews.Select(v => v.Name));
        Assert.Equal("requested-me", PullRequestBoard.BuiltInViews[0].Filter.Review);
        Assert.Equal("@me", PullRequestBoard.BuiltInViews[1].Filter.Author);
        Assert.Equal("merged", PullRequestBoard.BuiltInViews[4].Filter.State);
    }

    [Fact]
    public void Settings_round_trip_saved_filters()
    {
        var s = new CrewSettings();
        s.PrSavedFilters.Add(new SavedView("Backend bugs", new PrFilter(Label: "bug")));
        s.PrSeen["C:/r#9"] = DateTimeOffset.Parse("2026-12-03T11:00:00Z");
        s.PrRepoScope.Add("C:/r");
        var back = JsonSerializer.Deserialize<CrewSettings>(JsonSerializer.Serialize(s, SettingsStore.Json), SettingsStore.Json)!;
        Assert.Equal(s.PrSavedFilters, back.PrSavedFilters);
        Assert.Equal(s.PrSeen["C:/r#9"], back.PrSeen["c:/R#9"]); // keys ignore case
        Assert.Equal(["C:/r"], back.PrRepoScope);
        Assert.Null(back.CriticalBranches);
    }

    [Fact]
    public void Hidden_prs_show_only_in_the_Hidden_view()
    {
        var pr = PullRequests.ParseDetails("C:/a", Pr(1, "2026-12-03T10:00:00Z"))[0];
        var hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "c:/A#1" };
        var hiddenView = PullRequestBoard.BuiltInViews.Single(v => v.Name == "Hidden").Filter;
        Assert.False(PullRequestBoard.Shows(pr, new PrFilter(), hidden));
        Assert.True(PullRequestBoard.Shows(pr, hiddenView, hidden));
        Assert.True(PullRequestBoard.Shows(pr, new PrFilter(), new HashSet<string>()));
        Assert.Equal(PullRequests.ListArgs(new PrFilter()), PullRequests.ListArgs(hiddenView)); // gh never sees it
        var s = new CrewSettings { PrHidden = ["C:/a#1"] };
        var back = JsonSerializer.Deserialize<CrewSettings>(JsonSerializer.Serialize(s, SettingsStore.Json), SettingsStore.Json)!;
        Assert.Contains("c:/A#1", back.PrHidden);
    }
}
