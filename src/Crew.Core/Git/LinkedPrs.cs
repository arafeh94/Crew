namespace Crew.Core.Git;

/// <summary>Where a repository of a linked project stands for a pull request from a branch.</summary>
/// <param name="Text">Said under its name: "3 commits", or why it gets none.</param>
/// <param name="Commits">The branch's commits the other branch hasn't got.</param>
/// <param name="Open">The address of the pull request the branch already has open.</param>
/// <param name="Push">The branch, or some of its commits, are only on this PC.</param>
public sealed record PrPart(string Repo, string Text, int Commits, string? Open = null, bool Push = false)
{
    public bool Ready => Commits > 0 && Open is null;
}

/// <summary>
/// One piece of work in several repositories: a pull request in each one the branch has commits in, each saying at
/// its end which others it goes with. One that fails is said, and the others stand.
/// </summary>
public sealed class LinkedPrs(IGitRunner git, IGitRunner gh)
{
    private readonly GitWorkbench _bench = new(git);

    public async Task<PrPart> ReadAsync(string repo, string branch, string into, CancellationToken ct)
    {
        if (await RangeAsync(repo, branch, into, ct) is not { } range)
            return new PrPart(repo, await RefAsync(repo, branch, ct) is null ? $"No {branch} here" : $"No {into} here", 0);
        var commits = await CountAsync(repo, range, ct);
        string? open = null;
        try
        {
            var json = await gh.RunAsync(repo, ["pr", "list", "--state", "open", "--head", branch, "--limit", "5", "--json", "url,isCrossRepository"], ct);
            using var doc = System.Text.Json.JsonDocument.Parse(json.Trim().Length == 0 ? "[]" : json);
            open = doc.RootElement.EnumerateArray().Where(p => !p.GetProperty("isCrossRepository").GetBoolean()).Select(p => p.GetProperty("url").GetString()).FirstOrDefault();
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { } // GitHub refuses a second one itself, and says so
        if (open is not null) return new PrPart(repo, $"#{PullRequests.NumberIn(open)} is open", commits, open);
        if (commits == 0) return new PrPart(repo, "Nothing to merge", 0);
        var local = await CommitAsync(repo, "refs/heads/" + branch, ct);
        var push = local is not null && local != await CommitAsync(repo, "refs/remotes/origin/" + branch, ct);
        return new PrPart(repo, commits == 1 ? "1 commit" : $"{commits} commits", commits, Push: push);
    }

    /// <summary>What a pull request from the branch holds, as git log takes it; null when a side isn't in the repository.</summary>
    public async Task<string?> RangeAsync(string repo, string branch, string into, CancellationToken ct) =>
        await CommitAsync(repo, "refs/remotes/origin/" + into, ct) is not null || await CommitAsync(repo, "refs/heads/" + into, ct) is not null
            ? await RefAsync(repo, branch, ct) is { } from
                ? $"{(await CommitAsync(repo, "refs/remotes/origin/" + into, ct) is not null ? "refs/remotes/origin/" : "refs/heads/")}{into}..{from}" : null
            : null;

    /// <summary>
    /// Opens the pull requests, then writes into each the addresses of the others, and of <paramref name="already"/>
    /// (ones the branch had open before).
    /// </summary>
    public async Task<IReadOnlyList<(PartResult Part, string? Url)>> CreateAsync(IReadOnlyList<PrPart> parts, string branch, string into, string title, string body, bool draft,
        IReadOnlyList<string> already, CancellationToken ct)
    {
        var made = await Task.WhenAll(parts.Select(async p =>
        {
            try
            {
                if (p.Push) await _bench.PushBranchAsync(p.Repo, branch, ct);
                var url = PullRequests.UrlIn(await gh.RunAsync(p.Repo, PullRequests.CreateArgs(branch, into, title, body, draft), ct));
                return (Part: new PartResult(p.Repo, true, url is null ? "opened" : $"opened #{PullRequests.NumberIn(url)}", 1), Url: url);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return (new PartResult(p.Repo, false, First(ex.Message)), null);
            }
        }));
        var all = already.Concat(made.Select(m => m.Url).OfType<string>()).ToList();
        if (all.Count < 2) return made;
        return await Task.WhenAll(made.Select(async m =>
        {
            if (m.Url is not { } url) return m;
            try
            {
                await gh.RunAsync(m.Part.Repo, ["pr", "edit", PullRequests.NumberIn(url).ToString(System.Globalization.CultureInfo.InvariantCulture), "--body", GoesWith(body, all.Where(u => u != url))], ct);
                return m;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return (m.Part with { Ok = false, Text = m.Part.Text + ", without the links to the others: " + First(ex.Message) }, m.Url);
            }
        }));
    }

    /// <summary>The description, and under it the pull requests it goes with (GitHub shows an address as owner/repo#12).</summary>
    public static string GoesWith(string body, IEnumerable<string> others) =>
        (body.Trim() + "\n\nGoes with:\n" + string.Join("\n", others.Select(u => "- " + u))).Trim();

    private async Task<string?> RefAsync(string repo, string branch, CancellationToken ct) =>
        await CommitAsync(repo, "refs/heads/" + branch, ct) is not null ? "refs/heads/" + branch
            : await CommitAsync(repo, "refs/remotes/origin/" + branch, ct) is not null ? "refs/remotes/origin/" + branch : null;

    private async Task<string?> CommitAsync(string repo, string name, CancellationToken ct)
    {
        try { return (await git.RunAsync(repo, ["rev-parse", "--verify", "--quiet", name + "^{commit}"], ct)).Trim() is { Length: > 0 } hash ? hash : null; }
        catch (Exception ex) when (ex is not OperationCanceledException) { return null; } // git's way of saying it isn't there
    }

    private async Task<int> CountAsync(string repo, string range, CancellationToken ct) =>
        int.TryParse((await git.RunAsync(repo, ["rev-list", "--count", range], ct)).Trim(), out var n) ? n : 0;

    private static string First(string message) => message.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? message;
}
