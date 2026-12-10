namespace Crew.Core.Git;

/// <summary>The board's pull requests, newest first, and the repos whose gh call failed (with gh's message).</summary>
public record BoardResult(IReadOnlyList<PrDetails> Prs, IReadOnlyList<(string Repo, string Error)> Failed);

/// <summary>How risky a PR's target branch is: main/master Critical, staging/uat Warning, anything else Neutral.</summary>
public enum BranchKind { Neutral, Warning, Critical }

/// <summary>A named filter: the built-in views on the Pull Requests page and the ones the user saves.</summary>
public record SavedView(string Name, PrFilter Filter);

/// <summary>Every project's pull requests in one list, for the Pull Requests page.</summary>
public sealed class PullRequestBoard(PullRequests prs)
{
    /// <summary>
    /// Lists each repo in parallel. A repo that fails (not logged in, not on GitHub, offline) doesn't hide the others.
    /// <paramref name="arrived"/> hears each repo's list as soon as it comes (from a background thread).
    /// </summary>
    public async Task<BoardResult> LoadAsync(IReadOnlyList<string> repos, PrFilter f, CancellationToken ct,
        Action<string, IReadOnlyList<PrDetails>>? arrived = null)
    {
        var results = await Task.WhenAll(repos.Select(async repo =>
        {
            try
            {
                var list = await prs.ListAsync(repo, f, ct);
                arrived?.Invoke(repo, list);
                return (repo, prs: list, error: (string?)null);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { return (repo, prs: (IReadOnlyList<PrDetails>)[], error: ex.Message); }
        }));
        return new BoardResult(
            results.SelectMany(r => r.prs).OrderByDescending(p => p.UpdatedAt).ToList(),
            results.Where(r => r.error is not null).Select(r => (r.repo, r.error!)).ToList());
    }

    /// <summary>One pull request (opened from a notification); null when gh doesn't find it.</summary>
    public Task<PrDetails?> DetailsAsync(string repo, int number, CancellationToken ct) => prs.DetailsAsync(repo, number, ct);

    /// <summary>How many PRs the filter lists across the repos (numbers only, cheap); null when every repo failed.</summary>
    public async Task<int?> CountAsync(IReadOnlyList<string> repos, PrFilter f, CancellationToken ct)
    {
        var counts = await Task.WhenAll(repos.Select(async repo =>
        {
            try { return (int?)await prs.CountAsync(repo, f, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { return null; }
        }));
        return counts.All(c => c is null) ? null : counts.Sum(c => c ?? 0);
    }

    public static readonly IReadOnlyList<string> DefaultCritical = ["main", "master"];
    public static readonly IReadOnlyList<string> DefaultWarning = ["staging", "uat"];

    public static BranchKind Kind(string baseBranch, IReadOnlyCollection<string>? critical = null, IReadOnlyCollection<string>? warning = null)
    {
        bool In(IEnumerable<string> set) => set.Any(b => b.Equals(baseBranch, StringComparison.OrdinalIgnoreCase));
        return In(critical ?? DefaultCritical) ? BranchKind.Critical : In(warning ?? DefaultWarning) ? BranchKind.Warning : BranchKind.Neutral;
    }

    /// <summary>The key a PR is remembered by in <c>PrSeen</c>.</summary>
    public static string SeenKey(PrDetails p) => $"{p.Repo}#{p.Pr.Number}";

    /// <summary>
    /// Whether two reads of a pull request say the same (the record's own equality compares its lists by reference, so
    /// every fetch looked like a change): a row showing the one can stay for the other.
    /// </summary>
    public static bool SameContent(PrDetails a, PrDetails b) => ReferenceEquals(a, b)
        || (a.Labels.SequenceEqual(b.Labels) && a.Assignees.SequenceEqual(b.Assignees) && a.Reviewers.SequenceEqual(b.Reviewers)
            && a == b with { Labels = a.Labels, Assignees = a.Assignees, Reviewers = a.Reviewers });

    /// <summary>Never opened, or changed since it was last opened.</summary>
    public static bool IsUnread(PrDetails p, IReadOnlyDictionary<string, DateTimeOffset> seen) =>
        !seen.TryGetValue(SeenKey(p), out var at) || p.UpdatedAt > at;

    /// <summary>
    /// Whether the filter's list shows the PR: the Hidden view shows only those hidden on this PC (by their
    /// <see cref="SeenKey"/>), every other view only the rest.
    /// </summary>
    public static bool Shows(PrDetails p, PrFilter f, IReadOnlySet<string> hidden) => f.Hidden == hidden.Contains(SeenKey(p));

    public static readonly IReadOnlyList<SavedView> BuiltInViews =
    [
        new("Needs my review", new PrFilter(Review: "requested-me")),
        new("My PRs", new PrFilter(Author: "@me")),
        new("All open", new PrFilter()),
        new("Drafts", new PrFilter(Search: "draft:true")),
        new("Recently merged", new PrFilter(State: "merged")),
        new("Hidden", new PrFilter(Hidden: true)),
    ];
}
