using System.Text.Json;
using System.Text.RegularExpressions;

namespace Crew.Core.Git;

public record PullRequest(int Number, string Title, string Head, string Base, string Url, string Author, bool Draft);

/// <summary>Open pull requests of a project's GitHub repo, and merging one, through the GitHub CLI (gh).</summary>
public sealed class PullRequests(IGitRunner gh)
{
    /// <summary>The repo's open pull requests, newest first.</summary>
    public async Task<IReadOnlyList<PullRequest>> OpenAsync(string repo, CancellationToken ct) =>
        Parse(await gh.RunAsync(repo, ["pr", "list", "--state", "open", "--limit", "50", "--json", "number,title,headRefName,baseRefName,url,author,isDraft"], ct));

    public static IReadOnlyList<PullRequest> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateArray().Select(p => new PullRequest(
            p.GetProperty("number").GetInt32(),
            p.GetProperty("title").GetString() ?? "",
            p.GetProperty("headRefName").GetString() ?? "",
            p.GetProperty("baseRefName").GetString() ?? "",
            p.GetProperty("url").GetString() ?? "",
            p.TryGetProperty("author", out var a) && a.ValueKind == JsonValueKind.Object && a.TryGetProperty("login", out var l) ? l.GetString() ?? "" : "",
            p.TryGetProperty("isDraft", out var d) && d.ValueKind == JsonValueKind.True)).ToList();
    }

    /// <summary>
    /// The pull request for the issue: the one from the branch Crew created for it, else one whose branch or title
    /// names the key (how Jira's Development field links them too). Null when none or several match equally.
    /// </summary>
    public static PullRequest? ForIssue(IReadOnlyList<PullRequest> prs, string issueKey, string? branch = null)
    {
        if (branch is not null && prs.FirstOrDefault(p => p.Head.Equals(branch, StringComparison.OrdinalIgnoreCase)) is { } exact) return exact;
        var key = new Regex($@"(?<![A-Za-z0-9]){Regex.Escape(issueKey)}(?![0-9])", RegexOptions.IgnoreCase);
        var byBranch = prs.Where(p => key.IsMatch(p.Head)).ToList();
        if (byBranch.Count == 1) return byBranch[0];
        var byTitle = prs.Where(p => key.IsMatch(p.Title)).ToList();
        return byBranch.Count == 0 && byTitle.Count == 1 ? byTitle[0] : null;
    }

    /// <summary>gh's flag for the first merge method the repo allows: a merge commit, else squash, else rebase.</summary>
    public static string MethodFlag(string repoViewJson)
    {
        using var doc = JsonDocument.Parse(repoViewJson);
        bool Allowed(string name) => !doc.RootElement.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.True;
        return Allowed("mergeCommitAllowed") ? "--merge" : Allowed("squashMergeAllowed") ? "--squash" : "--rebase";
    }

    /// <summary>GitHub's merge methods: merge commit, squash and merge, rebase and merge.</summary>
    public static readonly IReadOnlyList<(string Id, string Label)> Methods = [("merge", "Merge"), ("squash", "Squash and merge"), ("rebase", "Rebase and merge")];

    /// <summary>Which methods the repo allows (merge, squash, rebase).</summary>
    public async Task<IReadOnlySet<string>> AllowedAsync(string repo, CancellationToken ct) =>
        Allowed(await gh.RunAsync(repo, ["repo", "view", "--json", "mergeCommitAllowed,squashMergeAllowed,rebaseMergeAllowed"], ct));

    public static IReadOnlySet<string> Allowed(string repoViewJson)
    {
        using var doc = JsonDocument.Parse(repoViewJson);
        bool On(string name) => !doc.RootElement.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.True;
        var result = new HashSet<string>();
        if (On("mergeCommitAllowed")) result.Add("merge");
        if (On("squashMergeAllowed")) result.Add("squash");
        if (On("rebaseMergeAllowed")) result.Add("rebase");
        return result;
    }

    /// <summary>Merges the pull request on GitHub (method: merge, squash or rebase). The branch is kept.</summary>
    public Task MergeAsync(string repo, int number, string method, CancellationToken ct) =>
        gh.RunAsync(repo, ["pr", "merge", number.ToString(), "--" + (Methods.Any(m => m.Id == method) ? method : "merge")], ct);
}
