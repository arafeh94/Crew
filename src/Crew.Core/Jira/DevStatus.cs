using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Crew.Core.Git;

namespace Crew.Core.Jira;

/// <summary>
/// What Jira's Development panel counts for an issue (its GitHub, Bitbucket or GitLab link): from the issue's Development
/// field (read with the issue, no extra request) or Jira's dev-status summary. <see cref="Types"/>: the links that have
/// something, by name then id ("GitHub|oAuth-com.github.integration.production"), as the detail read wants them.
/// </summary>
public record DevSummary(int PullRequests, int Branches, int Commits, string? State, string Types)
{
    /// <summary>Jira knows of nothing for the issue.</summary>
    public static readonly DevSummary None = new(0, 0, 0, null, "");

    public bool Any => PullRequests > 0 || Branches > 0 || Commits > 0;

    public IReadOnlyList<string> ApplicationTypes => Types.Split('|', StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>A pull request Jira's Development panel lists. State: OPEN, MERGED or DECLINED.</summary>
public record JiraPullRequest(string Repo, string Title, string State, string Source, string Target, string Url, string? Author, DateTimeOffset Updated, int? Number)
{
    public bool Merged => State.Equals("MERGED", StringComparison.OrdinalIgnoreCase);
}

/// <summary>A branch Jira's Development panel lists (its last commit's time and author when Jira says).</summary>
public record JiraBranch(string Repo, string Name, string Url, DateTimeOffset? LastCommit, string? Author);

/// <summary>A commit Jira's Development panel lists.</summary>
public record JiraCommit(string Repo, string Hash, string Message, string? Author, DateTimeOffset? At);

/// <summary>An issue's pull requests, branches and commits as Jira's Development panel shows them.</summary>
public record DevInfo(IReadOnlyList<JiraPullRequest> PullRequests, IReadOnlyList<JiraBranch> Branches, IReadOnlyList<JiraCommit> Commits)
{
    public static readonly DevInfo None = new([], [], []);

    public bool Any => PullRequests.Count > 0 || Branches.Count > 0 || Commits.Count > 0;
}

/// <summary>
/// Reads Jira's development information: the Development field's summary, and the details of Jira's dev-status API
/// (/rest/dev-status/latest/issue/detail, what Jira's own issue page uses; not in its public docs), turned into the
/// same <see cref="GitFacts"/> the local repos give, so every view shows it the one way.
/// </summary>
public static partial class DevStatus
{
    /// <summary>The Development field's id on this site (customfield_10000…), from /rest/api/3/field. Null: the site has none.</summary>
    public static string? FieldId(JsonElement fields)
    {
        if (fields.ValueKind != JsonValueKind.Array) return null;
        string? byName = null;
        foreach (var f in fields.EnumerateArray())
        {
            var id = Str(f, "id");
            if (id is null || !f.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.Object) continue;
            var custom = Str(schema, "custom") ?? "";
            if (custom.EndsWith(":devsummarycf", StringComparison.OrdinalIgnoreCase) || custom.EndsWith(":devsummary", StringComparison.OrdinalIgnoreCase)) return id;
            if (byName is null && custom.Length > 0 && string.Equals(Str(f, "name"), "Development", StringComparison.Ordinal)) byName = id;
        }
        return byName;
    }

    /// <summary>
    /// The Development field's value: "{pullrequest={…}, json={"cachedValue":{"summary":{…}}}}" (a string), or null when
    /// Jira knows of nothing. <see cref="DevSummary.None"/> for nothing; null only when the value can't be read.
    /// </summary>
    public static DevSummary? FromField(JsonElement value)
    {
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return DevSummary.None;
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { } text) return null;
        var at = text.IndexOf("json=", StringComparison.Ordinal);
        if (at < 0) return text.Trim() is "" or "{}" ? DevSummary.None : null;
        try
        {
            // The JSON runs to the wrapper's own closing brace: read one value and ignore what follows.
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text[(at + 5)..]));
            using var doc = JsonDocument.ParseValue(ref reader);
            return doc.RootElement.TryGetProperty("cachedValue", out var cached) ? Summary(cached) : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The summary in {"summary":{"pullrequest":{"overall":{…},"byInstanceType":{…}},"branch":…,"repository":…}}.</summary>
    public static DevSummary Summary(JsonElement holder)
    {
        if (!holder.TryGetProperty("summary", out var s) || s.ValueKind != JsonValueKind.Object) return DevSummary.None;
        var names = new List<string>();
        var ids = new List<string>();
        int Count(string kind, out string? state)
        {
            state = null;
            if (!s.TryGetProperty(kind, out var part) || part.ValueKind != JsonValueKind.Object) return 0;
            if (part.TryGetProperty("byInstanceType", out var types) && types.ValueKind == JsonValueKind.Object)
                foreach (var t in types.EnumerateObject())
                {
                    ids.Add(t.Name);
                    if (Str(t.Value, "name") is { Length: > 0 } n) names.Add(n);
                }
            if (!part.TryGetProperty("overall", out var overall) || overall.ValueKind != JsonValueKind.Object) return 0;
            state = Str(overall, "state");
            return Int(overall, "count");
        }
        var prs = Count("pullrequest", out var prState);
        var branches = Count("branch", out _);
        var commits = Count("repository", out _);
        var types = names.Concat(ids).Where(t => !t.Contains('|')).Distinct(StringComparer.OrdinalIgnoreCase);
        return new DevSummary(prs, branches, commits, prState, string.Join('|', types));
    }

    /// <summary>The details in {"detail":[{"pullRequests":[…],"branches":[…],"repositories":[{"commits":[…]}]}]}.</summary>
    public static DevInfo Detail(JsonElement root)
    {
        var prs = new List<JiraPullRequest>();
        var branches = new List<JiraBranch>();
        var commits = new List<JiraCommit>();
        if (!root.TryGetProperty("detail", out var detail) || detail.ValueKind != JsonValueKind.Array) return DevInfo.None;
        foreach (var d in detail.EnumerateArray())
        {
            foreach (var p in Items(d, "pullRequests"))
            {
                var url = Str(p, "url") ?? "";
                prs.Add(new JiraPullRequest(
                    RepoName(Str(p, "repositoryName") ?? Str(p, "repositoryUrl") ?? url),
                    Str(p, "name") ?? "",
                    Str(p, "status") ?? "OPEN",
                    Branch(p, "source"),
                    Branch(p, "destination"),
                    url,
                    Name(p, "author"),
                    When(p, "lastUpdate") ?? DateTimeOffset.MinValue,
                    Number(Str(p, "id"), url)));
            }
            foreach (var b in Items(d, "branches"))
            {
                var repo = b.TryGetProperty("repository", out var r) && r.ValueKind == JsonValueKind.Object ? Str(r, "name") ?? Str(r, "url") : null;
                var last = b.TryGetProperty("lastCommit", out var lc) && lc.ValueKind == JsonValueKind.Object ? lc : default;
                branches.Add(new JiraBranch(RepoName(repo ?? Str(b, "url") ?? ""), Str(b, "name") ?? "", Str(b, "url") ?? "",
                    last.ValueKind == JsonValueKind.Object ? When(last, "authorTimestamp") : null,
                    last.ValueKind == JsonValueKind.Object ? Name(last, "author") : null));
            }
            foreach (var r in Items(d, "repositories"))
            {
                var repo = RepoName(Str(r, "name") ?? Str(r, "url") ?? "");
                foreach (var c in Items(r, "commits"))
                    commits.Add(new JiraCommit(repo, Str(c, "id") ?? Str(c, "displayId") ?? "", Str(c, "message") ?? "", Name(c, "author"), When(c, "authorTimestamp")));
            }
        }
        return new DevInfo(prs, branches, commits);
    }

    /// <summary>Several detail reads (pull requests, branches, commits) as one, each listed once.</summary>
    public static DevInfo Join(IEnumerable<DevInfo> parts)
    {
        var all = parts.ToList();
        return new DevInfo(
            all.SelectMany(p => p.PullRequests).DistinctBy(p => (p.Repo.ToLowerInvariant(), p.Url, p.Number, p.Source)).ToList(),
            all.SelectMany(p => p.Branches).DistinctBy(b => (b.Repo.ToLowerInvariant(), b.Name)).ToList(),
            all.SelectMany(p => p.Commits).DistinctBy(c => (c.Repo.ToLowerInvariant(), c.Hash)).ToList());
    }

    /// <summary>
    /// The issue's code facts from Jira: a branch per pull request source (merged into the targets of its merged pull
    /// requests: GitHub deletes a merged branch, the pull request stays), each branch Jira lists without one (not
    /// merged), and the commits. Commits' targets aren't known (only a local clone says where a commit got to).
    /// </summary>
    public static GitFacts Facts(string issueKey, DevInfo info)
    {
        var branches = new List<GitBranch>();
        var listed = info.Branches.ToList();
        foreach (var group in info.PullRequests.Where(p => p.Source.Length > 0)
                     .GroupBy(p => (Repo: p.Repo.ToLowerInvariant(), Source: p.Source)))
        {
            var latest = group.OrderByDescending(p => p.Updated).First();
            var branch = listed.FirstOrDefault(b => b.Repo.Equals(latest.Repo, StringComparison.OrdinalIgnoreCase) && b.Name == latest.Source);
            if (branch is not null) listed.Remove(branch);
            var into = group.Where(p => p.Merged).Select(p => p.Target).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var last = branch?.LastCommit is { } at && at > latest.Updated ? at : latest.Updated;
            var author = group.OrderBy(p => p.Updated).First().Author ?? branch?.Author;
            branches.Add(new GitBranch(latest.Repo, latest.Source, last, into.Count > 0 ? into : null, null, author,
                new GitPr(latest.Title, latest.State.ToUpperInvariant(), latest.Target, latest.Url, latest.Number)));
        }
        foreach (var b in listed.Where(b => b.Name.Length > 0))
            branches.Add(new GitBranch(b.Repo, b.Name, b.LastCommit ?? DateTimeOffset.MinValue, null, null, b.Author));
        var commits = info.Commits.Where(c => c.Hash.Length > 0)
            .Select(c => new GitCommit(c.Repo, c.Hash, FirstLine(c.Message), c.Author ?? "", c.At ?? DateTimeOffset.MinValue))
            .ToList();
        return new GitFacts(issueKey, branches, commits, [], GitFacts.Jira);
    }

    /// <summary>"org/repo" or a repository's address → "repo", as the local repos are named.</summary>
    public static string RepoName(string s)
    {
        var t = s.Trim().TrimEnd('/');
        if (t.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) t = t[..^4];
        // A pull request's or branch's address: the repo is the segment after the owner (github.com/org/repo/pull/12).
        var m = RepoInUrl().Match(t);
        if (m.Success) return m.Groups[1].Value;
        var slash = t.LastIndexOf('/');
        return slash >= 0 ? t[(slash + 1)..] : t;
    }

    [GeneratedRegex(@"^https?://[^/]+/[^/]+/([^/]+)(?:/|$)", RegexOptions.IgnoreCase)]
    private static partial Regex RepoInUrl();

    /// <summary>The pull request's number: Jira's id ("#12") or the end of its address (".../pull/12").</summary>
    public static int? Number(string? id, string url)
    {
        if (id is not null && int.TryParse(id.TrimStart('#'), NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return n;
        var m = PullNumber().Match(url);
        return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var u) ? u : null;
    }

    [GeneratedRegex(@"/(?:pull|pull-requests|merge_requests)/(\d+)")]
    private static partial Regex PullNumber();

    private static string FirstLine(string message)
    {
        var line = message.Replace("\r\n", "\n").Split('\n')[0].Trim();
        return line.Length > 0 ? line : message.Trim();
    }

    private static IEnumerable<JsonElement> Items(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : [];

    private static string Branch(JsonElement p, string side) =>
        p.TryGetProperty(side, out var s) && s.ValueKind == JsonValueKind.Object ? Str(s, "branch") ?? "" : "";

    private static string? Name(JsonElement e, string who) =>
        e.TryGetProperty(who, out var a) && a.ValueKind == JsonValueKind.Object && Str(a, "name") is { Length: > 0 } n ? n : null;

    /// <summary>An ISO time ("2026-12-17T13:04:01.000+0200") or milliseconds since 1970.</summary>
    private static DateTimeOffset? When(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var ms)) return DateTimeOffset.FromUnixTimeMilliseconds(ms);
        if (v.ValueKind != JsonValueKind.String || v.GetString() is not { Length: > 0 } s) return null;
        try { return JiraClient.ParseDate(s); }
        catch (FormatException) { return null; }
    }

    private static int Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null }
            : null;
}
