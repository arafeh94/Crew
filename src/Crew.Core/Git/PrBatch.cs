using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Crew.Core.Git;

/// <summary>One repo's answer: each filter's pull requests, and the merge methods the repo allows.</summary>
public sealed record RepoPrs(IReadOnlyDictionary<PrFilter, IReadOnlyList<PrDetails>> Lists, IReadOnlySet<string> Allowed);

/// <summary>
/// Everything the Pull Requests page shows of a repo, in one call to GitHub: the lists of all its views (so their counts
/// too) and the merge methods. Asked view by view it was a call per view and repo, 10 for a refresh of two repos.
/// The open pull requests are always read whole, and a filter they can answer (by author, label, assignee, drafts) is
/// answered from them; the others (a review asked of me, free search text, merged) get their own part of the query.
/// </summary>
public static class PrBatch
{
    /// <summary>At most this many open pull requests, and of the closed and merged ones (slow for GitHub) the latest few.</summary>
    private const int MostOpen = 100, MostDone = 40;

    private const string Draft = "draft:true";

    /// <summary>What GitHub lists for a filter: Hidden is Crew's own, so it reads as the same list without it.</summary>
    public static PrFilter Asked(PrFilter f) => f.Hidden ? f with { Hidden = false } : f;

    private static string State(PrFilter f) => string.IsNullOrWhiteSpace(f.State) ? "open" : f.State;

    /// <summary>Whether the repo's open pull requests answer the filter by themselves.</summary>
    private static bool FromOpen(PrFilter f) => State(f) == "open" && string.IsNullOrWhiteSpace(f.Review)
        && (string.IsNullOrWhiteSpace(f.Search) || f.Search.Trim() == Draft);

    /// <summary>A filter by state alone: the repo's own list, else a search.</summary>
    private static bool StateOnly(PrFilter f) => string.IsNullOrWhiteSpace(f.Author) && string.IsNullOrWhiteSpace(f.Label)
        && string.IsNullOrWhiteSpace(f.Assignee) && string.IsNullOrWhiteSpace(f.Review) && string.IsNullOrWhiteSpace(f.Search);

    /// <summary>The filters that need their own part of the query, each once, in order: the answer's v0, v1…</summary>
    private static List<PrFilter> Parts(IEnumerable<PrFilter> filters) => filters.Select(Asked).Distinct().Where(f => !FromOpen(f)).ToList();

    /// <summary>gh's arguments for the one call. gh fills {owner} and {repo} in from the folder it runs in.</summary>
    public static IReadOnlyList<string> Args(IEnumerable<PrFilter> filters)
    {
        var parts = Parts(filters);
        var args = new List<string>();
        var (vars, inRepo, searches) = (new StringBuilder("$owner:String!,$name:String!"), new StringBuilder(), new StringBuilder());
        var done = false;
        for (var i = 0; i < parts.Count; i++)
        {
            var f = parts[i];
            var state = State(f);
            // GitHub works out "can it merge" one by one, the slow part of the answer: not for what is merged or closed.
            var fields = state is "merged" or "closed" ? "Done" : "Full";
            done |= fields == "Done";
            if (StateOnly(f))
            {
                var states = state switch { "merged" => "MERGED", "closed" => "CLOSED,MERGED", _ => "OPEN,CLOSED,MERGED" };
                inRepo.Append(CultureInfo.InvariantCulture, $" v{i}: pullRequests(states:[{states}],first:{MostDone},orderBy:{{field:CREATED_AT,direction:DESC}}) {{ nodes {{ ...{fields} }} }}");
                continue;
            }
            vars.Append(CultureInfo.InvariantCulture, $",$q{i}:String!");
            searches.Append(CultureInfo.InvariantCulture, $" v{i}: search(query:$q{i},type:ISSUE,first:{(state == "open" ? MostOpen : MostDone)}) {{ nodes {{ ...{fields} }} }}");
            args.AddRange(["-F", $"q{i}={SearchText(f)}"]);
        }
        var query = $"query({vars}) {{ viewer {{ login }} repository(owner:$owner,name:$name) {{ mergeCommitAllowed squashMergeAllowed rebaseMergeAllowed"
            + $" open: pullRequests(states:OPEN,first:{MostOpen},orderBy:{{field:CREATED_AT,direction:DESC}}) {{ nodes {{ ...Full }} }}{inRepo} }}{searches} }}"
            + Full + (done ? Fragment("Done", "") : "");
        return ["api", "graphql", "-f", "query=" + query, "-F", "owner={owner}", "-F", "name={repo}", .. args];
    }

    /// <summary>The GraphQL fragment "Full": every field <see cref="PullRequests.Details"/> reads of a pull request.</summary>
    internal static readonly string Full = Fragment("Full", " mergeable");

    private static string Fragment(string name, string more) => $" fragment {name} on PullRequest {{ number title headRefName headRefOid baseRefName url isDraft"
        + $" reviewDecision additions deletions updatedAt state{more} author {{ __typename login }} labels(first:20) {{ nodes {{ name }} }}"
        + " assignees(first:20) { nodes { login } }"
        + " reviewRequests(first:20) { nodes { requestedReviewer { ... on User { login } ... on Bot { login } ... on Mannequin { login } ... on Team { slug } } } }"
        + " latestReviews(first:20) { nodes { state submittedAt author { __typename login } } }"
        + " commits(last:30) { nodes { commit { committedDate } } } comments { totalCount } }";

    /// <summary>The filter as GitHub search text, newest first as gh lists them.</summary>
    public static string SearchText(PrFilter f)
    {
        var words = new List<string> { "repo:{owner}/{repo}", "is:pr" };
        if (State(f) is "open" or "closed" or "merged") words.Add("is:" + State(f));
        void Add(string name, string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var v = value.Trim().Replace("\"", "");
            words.Add(name + ":" + (v.Any(char.IsWhiteSpace) || v.Contains(':') ? $"\"{v}\"" : v));
        }
        Add("author", f.Author);
        Add("label", f.Label);
        Add("assignee", f.Assignee);
        if (PullRequests.ReviewSearch(f.Review) is { } review) words.Add(review);
        if (!string.IsNullOrWhiteSpace(f.Search)) words.Add(f.Search.Trim());
        if (f.Search?.Contains("sort:", StringComparison.OrdinalIgnoreCase) != true) words.Add("sort:created-desc");
        return string.Join(' ', words);
    }

    /// <summary>Each filter's list from the one answer.</summary>
    public static RepoPrs Read(string repo, IEnumerable<PrFilter> filters, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var data = doc.RootElement.GetProperty("data");
        var inRepo = data.GetProperty("repository");
        var me = data.TryGetProperty("viewer", out var v) && v.ValueKind == JsonValueKind.Object ? v.GetProperty("login").GetString() ?? "" : "";
        var open = List(repo, inRepo.GetProperty("open"));
        var asked = filters.Select(Asked).Distinct().ToList();
        var parts = Parts(asked);
        var lists = new Dictionary<PrFilter, IReadOnlyList<PrDetails>>();
        foreach (var f in asked)
        {
            if (FromOpen(f)) { lists[f] = open.Where(p => Fits(p, f, me)).ToList(); continue; }
            var name = "v" + parts.IndexOf(f).ToString(CultureInfo.InvariantCulture);
            lists[f] = List(repo, inRepo.TryGetProperty(name, out var own) ? own : data.GetProperty(name));
        }
        return new RepoPrs(lists, PullRequests.Allowed(inRepo.GetRawText()));
    }

    private static List<PrDetails> List(string repo, JsonElement connection) =>
        connection.GetProperty("nodes").EnumerateArray().Where(n => n.ValueKind == JsonValueKind.Object && n.TryGetProperty("number", out _))
            .Select(n => PullRequests.Details(repo, n)).ToList();

    private static bool Fits(PrDetails p, PrFilter f, string me)
    {
        bool Is(string who, string? wanted) => who.Equals(wanted!.Trim() == "@me" ? me : wanted.Trim(), StringComparison.OrdinalIgnoreCase);
        return (string.IsNullOrWhiteSpace(f.Author) || Is(p.Pr.Author, f.Author))
            && (string.IsNullOrWhiteSpace(f.Assignee) || p.Assignees.Any(a => Is(a, f.Assignee)))
            && (string.IsNullOrWhiteSpace(f.Label) || p.Labels.Contains(f.Label.Trim(), StringComparer.OrdinalIgnoreCase))
            && (string.IsNullOrWhiteSpace(f.Search) || p.Pr.Draft);
    }
}
