using System.Text.Json;
using System.Text.RegularExpressions;

namespace Crew.Core.Git;

public record PullRequest(int Number, string Title, string Head, string Base, string Url, string Author, bool Draft);

/// <summary>
/// Where one reviewer stands on a pull request: their latest review, or Pending while a review is asked of them.
/// ReviewAgain: they asked for changes, then the author pushed commits or asked them again: their turn (the changes
/// they asked for still block the merge until they approve, as on GitHub).
/// </summary>
public enum PrReviewState { Pending, Commented, ChangesRequested, Approved, ReviewAgain }

/// <param name="NewCommits">ReviewAgain: the commits pushed since their review (0: the author asked them again).</param>
public record PrReviewer(string Login, PrReviewState State, int NewCommits = 0);

/// <summary>A pull request as the Pull Requests page lists it. Repo: the repo's folder on this PC. HeadSha: its newest commit ("" when not known).</summary>
public record PrDetails(PullRequest Pr, string Repo, IReadOnlyList<string> Labels, IReadOnlyList<string> Assignees, IReadOnlyList<PrReviewer> Reviewers,
    string ReviewDecision, string Mergeable, int Comments, int Additions, int Deletions, DateTimeOffset UpdatedAt, string State, string HeadSha = "")
{
    /// <summary>
    /// Merges when GitHub would let it: not a draft, nobody asking for changes, no review still required, and no
    /// conflicts (MERGEABLE, not CONFLICTING or UNKNOWN yet). Repos that don't require reviews leave the review
    /// decision empty: an approval isn't needed there.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool CanMerge => MergeBlocker is null;

    /// <summary>Why it can't merge, in a few words ("draft", "changes requested", "needs approval", "conflicts with dev"), or null.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? MergeBlocker =>
        Pr.Draft ? "draft"
        : ReviewDecision == "CHANGES_REQUESTED" || Reviewers.Any(r => r.State is PrReviewState.ChangesRequested or PrReviewState.ReviewAgain) ? "changes requested"
        : ReviewDecision == "REVIEW_REQUIRED" ? "needs approval"
        : Mergeable == "CONFLICTING" ? "conflicts with " + Pr.Base
        : Mergeable != "MERGEABLE" ? "GitHub is still checking it"
        : null;

    /// <summary>
    /// A blocker (<see cref="MergeBlocker"/>, or the pull request's state) in a word or two, for the merge button's
    /// label: "Conflicts", "Draft", "Needs approval", "Changes requested", "Checking…", "Closed", "Merged".
    /// </summary>
    public static string BlockerLabel(string blocker) => blocker.ToLowerInvariant() switch
    {
        var b when b.StartsWith("conflicts", StringComparison.Ordinal) => "Conflicts",
        "draft" => "Draft",
        "needs approval" => "Needs approval",
        "changes requested" => "Changes requested",
        var b when b.Contains("checking", StringComparison.Ordinal) => "Checking…",
        "closed" => "Closed",
        "merged" => "Merged",
        _ => "Can't merge",
    };
}

/// <summary>
/// What to list. State: open, closed, merged or all. Author, Label, Assignee: as gh takes them ("@me" works).
/// Review: required, approved, changes_requested, requested-me or reviewed-me. Search: GitHub search text.
/// </summary>
/// <param name="Hidden">Crew's own: the pull requests hidden on this PC (Hide in a row's menu) instead of the others. gh never sees it.</param>
public record PrFilter(string State = "open", string? Author = null, string? Label = null, string? Assignee = null, string? Review = null, string? Search = null, bool Hidden = false);

/// <summary>Open pull requests of a project's GitHub repo, and merging one, through the GitHub CLI (gh).</summary>
public sealed class PullRequests(IGitRunner gh)
{
    /// <summary>The repo's open pull requests, newest first.</summary>
    public async Task<IReadOnlyList<PullRequest>> OpenAsync(string repo, CancellationToken ct) =>
        Parse(await gh.RunAsync(repo, ["pr", "list", "--state", "open", "--limit", "50", "--json", "number,title,headRefName,baseRefName,url,author,isDraft"], ct));

    /// <summary>
    /// The fields a list of pull requests reads. Not commits: gh expands each commit's authors, and 100 pull requests'
    /// commits' authors pass GitHub's 500,000-node limit (the whole list then fails).
    /// </summary>
    public const string ListFields = "number,title,headRefName,baseRefName,url,author,isDraft,labels,assignees,reviewRequests,latestReviews,reviewDecision,comments,additions,deletions,updatedAt,mergeable,state,headRefOid";

    /// <summary>One pull request's fields: the list's, and its commits (whether some came after a review: Review again).</summary>
    public const string DetailFields = ListFields + ",commits";

    /// <summary>
    /// gh's arguments for a filtered list: at most 100 open PRs, or the 40 most recent closed / merged ones (asking
    /// GitHub for 100 merged PRs with reviews and comments is slow and sometimes times out). The review filter rides
    /// in --search with the free text.
    /// </summary>
    public static IReadOnlyList<string> ListArgs(PrFilter f)
    {
        var state = string.IsNullOrWhiteSpace(f.State) ? "open" : f.State;
        var args = new List<string> { "pr", "list", "--state", state, "--limit", state == "open" ? "100" : "40", "--json", ListFields };
        void Add(string flag, string? value) { if (!string.IsNullOrWhiteSpace(value)) args.AddRange([flag, value.Trim()]); }
        Add("--author", f.Author);
        Add("--label", f.Label);
        Add("--assignee", f.Assignee);
        var review = ReviewSearch(f.Review);
        Add("--search", string.Join(' ', new[] { f.Search?.Trim(), review }.Where(s => !string.IsNullOrEmpty(s))));
        return args;
    }

    /// <summary>A review filter as GitHub search text; null for none.</summary>
    internal static string? ReviewSearch(string? review) => review switch
    {
        "required" => "review:required",
        "approved" => "review:approved",
        "changes_requested" => "review:changes_requested",
        "requested-me" => "review-requested:@me",
        "reviewed-me" => "reviewed-by:@me",
        _ => null,
    };

    /// <summary>Every filter's list of the repo, and its merge methods, in one call (<see cref="PrBatch"/>).</summary>
    public async Task<RepoPrs> ReadAsync(string repo, IReadOnlyCollection<PrFilter> filters, CancellationToken ct) =>
        PrBatch.Read(repo, filters, await RunListAsync(repo, PrBatch.Args(filters), ct));

    public async Task<IReadOnlyList<PrDetails>> ListAsync(string repo, PrFilter f, CancellationToken ct) =>
        ParseDetails(repo, await RunListAsync(repo, ListArgs(f), ct));

    /// <summary>One pull request, as the list shows it (opened from a notification); null when gh doesn't find it.</summary>
    public async Task<PrDetails?> DetailsAsync(string repo, int number, CancellationToken ct)
    {
        var json = (await RunListAsync(repo, ["pr", "view", number.ToString(System.Globalization.CultureInfo.InvariantCulture), "--json", DetailFields], ct)).Trim();
        return json.StartsWith('{') ? ParseDetails(repo, "[" + json + "]").FirstOrDefault() : null;
    }

    /// <summary>GitHub answering 502 / 503 / 504: it times out now and then under load, and a second try usually works.</summary>
    public static bool IsTransient(string message) =>
        Regex.IsMatch(message, "HTTP 50[234]|Bad Gateway|Gateway Time-?out|Service Unavailable", RegexOptions.IgnoreCase);

    private async Task<string> RunListAsync(string repo, IReadOnlyList<string> args, CancellationToken ct)
    {
        try { return await gh.RunAsync(repo, args, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException && IsTransient(ex.Message))
        {
            await Task.Delay(800, ct);
            return await gh.RunAsync(repo, args, ct);
        }
    }

    /// <summary>
    /// gh's list as PrDetails, tolerating missing fields. Reviewers: everyone who reviewed (latest state each), then
    /// those asked who haven't; anyone asked again after reviewing is Pending.
    /// </summary>
    public static IReadOnlyList<PrDetails> ParseDetails(string repo, string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateArray().Select(p => Details(repo, p)).ToList();
    }

    /// <summary>One pull request, as gh writes it or as GraphQL does (lists under "nodes", a count as "totalCount").</summary>
    internal static PrDetails Details(string repo, JsonElement p)
    {
        static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        static int Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.Number => v.GetInt32(),
            JsonValueKind.Array => v.GetArrayLength(),
            JsonValueKind.Object => Int(v, "totalCount"),
            _ => 0,
        } : 0;
        static IEnumerable<JsonElement> Items(JsonElement e, string name) => !e.TryGetProperty(name, out var v) ? []
            : v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().ToList()
            : v.ValueKind == JsonValueKind.Object ? Items(v, "nodes") : [];
        // gh names a bot "app/dependabot"; GraphQL says dependabot, a Bot.
        static string Login(JsonElement e) => Str(e, "login") is { Length: > 0 } l ? (Str(e, "__typename") == "Bot" ? "app/" + l : l)
            : Str(e, "name") is { Length: > 0 } n ? n : Str(e, "slug");
        static DateTimeOffset? Time(JsonElement e, string name) => DateTimeOffset.TryParse(Str(e, name), System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? t : null;
        static string Asked(JsonElement e) => !e.TryGetProperty("requestedReviewer", out var r) ? Login(e) : r.ValueKind == JsonValueKind.Object ? Login(r) : "";
        var pr = new PullRequest(
            p.TryGetProperty("number", out var num) && num.ValueKind == JsonValueKind.Number ? num.GetInt32() : 0,
            Str(p, "title"), Str(p, "headRefName"), Str(p, "baseRefName"), Str(p, "url"),
            p.TryGetProperty("author", out var a) && a.ValueKind == JsonValueKind.Object ? Login(a) : "",
            p.TryGetProperty("isDraft", out var d) && d.ValueKind == JsonValueKind.True);
        var asked = Items(p, "reviewRequests").Select(Asked).Where(l => l.Length > 0).ToList();
        // When each commit landed (gh: commits[].committedDate; GraphQL: commits.nodes[].commit.committedDate).
        var commits = Items(p, "commits").Select(c => Time(c.TryGetProperty("commit", out var cc) && cc.ValueKind == JsonValueKind.Object ? cc : c, "committedDate"))
            .Where(t => t is not null).Select(t => t!.Value).ToList();
        var reviewers = new List<PrReviewer>();
        foreach (var r in Items(p, "latestReviews"))
        {
            // A bot that reviews keeps its plain name here, as gh writes it.
            var login = r.TryGetProperty("author", out var ra) && ra.ValueKind == JsonValueKind.Object ? Str(ra, "login") is { Length: > 0 } l ? l : Login(ra) : "";
            if (login.Length == 0) continue;
            var again = asked.Contains(login, StringComparer.OrdinalIgnoreCase);
            var newCommits = Time(r, "submittedAt") is { } sent ? commits.Count(c => c > sent) : 0;
            var state = Str(r, "state") == "CHANGES_REQUESTED" && (again || newCommits > 0) ? PrReviewState.ReviewAgain
                : again ? PrReviewState.Pending
                : Str(r, "state") switch
                {
                    "APPROVED" => PrReviewState.Approved,
                    "CHANGES_REQUESTED" => PrReviewState.ChangesRequested,
                    "PENDING" => PrReviewState.Pending,
                    _ => PrReviewState.Commented,
                };
            var reviewer = new PrReviewer(login, state, state == PrReviewState.ReviewAgain ? newCommits : 0);
            var at = reviewers.FindIndex(x => x.Login.Equals(login, StringComparison.OrdinalIgnoreCase));
            if (at >= 0) reviewers[at] = reviewer; else reviewers.Add(reviewer);
        }
        foreach (var login in asked)
            if (!reviewers.Any(x => x.Login.Equals(login, StringComparison.OrdinalIgnoreCase))) reviewers.Add(new PrReviewer(login, PrReviewState.Pending));
        return new PrDetails(pr, repo,
            Items(p, "labels").Select(l => Str(l, "name")).Where(n => n.Length > 0).ToList(),
            Items(p, "assignees").Select(Login).Where(n => n.Length > 0).ToList(),
            reviewers, Str(p, "reviewDecision"), Str(p, "mergeable"), Int(p, "comments"), Int(p, "additions"), Int(p, "deletions"),
            DateTimeOffset.TryParse(Str(p, "updatedAt"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var u) ? u : DateTimeOffset.MinValue,
            Str(p, "state"), Str(p, "headRefOid"));
    }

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

    private static readonly Regex IssueKey = new(@"(?<![A-Za-z0-9])[A-Z][A-Z0-9]+-\d+(?![0-9])");

    /// <summary>The Jira issue a pull request is for: a key in its title ("PROJ-12: …"), else in its branch (any case).</summary>
    /// <summary>The Jira key in a text, such as a branch name ("INSTRUCT-988-InstrucTwin", "feature/INSTRUCT-900-x"); null if none.</summary>
    public static string? IssueKeyIn(string text) => IssueKey.Match(text) is { Success: true } m ? m.Value : null;

    public static string? IssueKeyOf(PullRequest pr) =>
        IssueKey.Match(pr.Title) is { Success: true } t ? t.Value
        : IssueKey.Match(pr.Head.ToUpperInvariant()) is { Success: true } b ? b.Value
        : null;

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
        MergeAsync(repo, number, method, deleteBranch: false, subject: null, ct);

    /// <summary>
    /// Merges it, deleting its branch afterwards when asked, with the given commit subject. Deleting names the repo
    /// (--repo owner/name): run inside the clone without it, gh also deletes the local branch, and switches the clone
    /// to the base branch when that branch is checked out. Crew never changes someone's clone.
    /// </summary>
    public async Task MergeAsync(string repo, int number, string method, bool deleteBranch, string? subject, CancellationToken ct, string? head = null)
    {
        string? slug = null;
        if (deleteBranch)
        {
            slug = (await gh.RunAsync(repo, ["repo", "view", "--json", "nameWithOwner", "--jq", ".nameWithOwner"], ct)).Trim();
            if (slug.Length == 0) throw new InvalidOperationException("gh didn't name the GitHub repo, so the branch can't be deleted safely");
        }
        await gh.RunAsync(repo, MergeArgs(number, method, deleteBranch, subject, slug, head), ct);
    }

    /// <summary>gh's merge arguments; <paramref name="repoSlug"/> (owner/name) keeps gh away from the local clone.</summary>
    /// <param name="head">The commit it must still be at: GitHub refuses the merge when the branch moved.</param>
    public static IReadOnlyList<string> MergeArgs(int number, string method, bool deleteBranch, string? subject, string? repoSlug = null, string? head = null)
    {
        var args = new List<string> { "pr", "merge", number.ToString(), "--" + (Methods.Any(m => m.Id == method) ? method : "merge") };
        if (!string.IsNullOrWhiteSpace(repoSlug)) args.AddRange(["--repo", repoSlug.Trim()]);
        if (deleteBranch) args.Add("--delete-branch");
        if (!string.IsNullOrWhiteSpace(head)) args.AddRange(["--match-head-commit", head.Trim()]);
        if (!string.IsNullOrWhiteSpace(subject)) args.AddRange(["--subject", subject.Trim()]);
        return args;
    }

    /// <summary>
    /// Closes the pull request without merging, with a comment when one is given. Its branch is kept: gh's
    /// --delete-branch, run inside the clone, would delete the local branch too, and Crew never changes someone's clone.
    /// </summary>
    public async Task CloseAsync(string repo, int number, string? comment, CancellationToken ct) =>
        await gh.RunAsync(repo, CloseArgs(number, comment), ct);

    /// <summary>gh's arguments for your own review: Approve (a comment optional) or Request changes (GitHub needs one).</summary>
    public static IReadOnlyList<string> ReviewArgs(int number, bool approve, string? comment)
    {
        var args = new List<string> { "pr", "review", number.ToString(System.Globalization.CultureInfo.InvariantCulture), approve ? "--approve" : "--request-changes" };
        if (!string.IsNullOrWhiteSpace(comment)) args.AddRange(["--body", comment.Trim()]);
        return args;
    }

    /// <summary>Sends your review of the pull request (<see cref="ReviewArgs"/>).</summary>
    public async Task ReviewAsync(string repo, int number, bool approve, string? comment, CancellationToken ct)
    {
        if (!approve && string.IsNullOrWhiteSpace(comment)) throw new ArgumentException("Say what to change: GitHub needs a comment to request changes.");
        await gh.RunAsync(repo, ReviewArgs(number, approve, comment), ct);
    }

    /// <summary>Opens a pull request from <paramref name="head"/> into <paramref name="baseBranch"/>; returns its number (0 if gh didn't say).</summary>
    public async Task<int> CreateAsync(string repo, string head, string baseBranch, string title, string body, bool draft, CancellationToken ct) =>
        NumberIn(await gh.RunAsync(repo, CreateArgs(head, baseBranch, title, body, draft), ct));

    /// <summary>gh's arguments to open a pull request (an empty body still counts: gh would otherwise ask for one).</summary>
    public static IReadOnlyList<string> CreateArgs(string head, string baseBranch, string title, string body, bool draft)
    {
        var args = new List<string> { "pr", "create", "--head", head, "--base", baseBranch, "--title", title.Trim(), "--body", body.Trim() };
        if (draft) args.Add("--draft");
        return args;
    }

    /// <summary>The number at the end of the pull request's address gh prints (".../pull/143").</summary>
    public static int NumberIn(string output)
    {
        var url = UrlIn(output) ?? "";
        return int.TryParse(url[(url.LastIndexOf('/') + 1)..], out var n) ? n : 0;
    }

    /// <summary>The pull request's address, as gh prints it on its last line.</summary>
    public static string? UrlIn(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).LastOrDefault(l => l.Contains("/pull/"));

    /// <summary>gh's arguments to close a pull request; a blank comment adds none.</summary>
    public static IReadOnlyList<string> CloseArgs(int number, string? comment) =>
        string.IsNullOrWhiteSpace(comment) ? ["pr", "close", number.ToString()] : ["pr", "close", number.ToString(), "--comment", comment.Trim()];

    /// <summary>
    /// Asks for changes on the pull request: a review with "request changes" and the reason (GitHub requires one).
    /// GitHub refuses it on your own pull request; gh's error says so.
    /// </summary>
    public async Task RequestChangesAsync(string repo, int number, string body, CancellationToken ct) =>
        await gh.RunAsync(repo, RequestChangesArgs(number, body), ct);

    /// <summary>gh's arguments for a "request changes" review; the reason can't be blank.</summary>
    public static IReadOnlyList<string> RequestChangesArgs(int number, string body) =>
        string.IsNullOrWhiteSpace(body)
            ? throw new ArgumentException("Say what needs to change: GitHub needs a reason to request changes.")
            : ["pr", "review", number.ToString(), "--request-changes", "--body", body.Trim()];
}
