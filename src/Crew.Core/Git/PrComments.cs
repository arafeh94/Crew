using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Crew.Core.Issues;

namespace Crew.Core.Git;

/// <summary>A comment in a review thread: Claude's (posted by Crew, marked in its body) or a person's.</summary>
/// <param name="Id">GitHub's id for the comment (replies go to it), 0 while only in Crew.</param>
/// <param name="Severity">Claude's: bug, risk, suggestion or question; null for a person's.</param>
/// <param name="Mine">Written by the user (on GitHub, from their account): they can edit it.</param>
public sealed record ThreadNote(long Id, string Author, DateTimeOffset At, string Text, bool Claude, string? Severity = null, bool Mine = false)
{
    /// <summary>The user can change its text: theirs, and not one of Claude's (posted from their account, but Claude's words).</summary>
    public bool Editable => Mine && !Claude;
}

/// <summary>A conversation on a line of a file in a pull request, as GitHub keeps it.</summary>
/// <param name="Id">GitHub's thread id (to resolve it), or "" for one kept only in Crew (no pull request).</param>
/// <param name="Line">The line of the branch's version it is on (of the base's version when <paramref name="Left"/>).</param>
/// <param name="Left">On GitHub's left side: a line the branch deleted, numbered in the base's version.</param>
public sealed record ReviewThread(string Id, string Path, int Line, bool Resolved, string? ResolvedBy, IReadOnlyList<ThreadNote> Notes, bool Left = false)
{
    public bool ByClaude => Notes.Count > 0 && Notes[0].Claude;
    public string? Severity => Notes.Count > 0 ? Notes[0].Severity : null;
    public bool Local => Id.Length == 0;
}

/// <summary>A pull request as it is now (null when GitHub has none by that number), its review threads, and Claude's latest verdict.</summary>
public sealed record PrReview(PrDetails? Details, IReadOnlyList<ReviewThread> Threads, (string Text, DateTimeOffset At)? Verdict);

/// <summary>
/// The review on GitHub, through its CLI (gh) in the repo's folder: Claude's comments are posted on the pull request's
/// diff lines (each one a thread, from the user's GitHub account, marked as Claude's), replies go under them,
/// resolving is GitHub's "Resolve conversation", and Claude's verdict is a comment on the pull request.
/// </summary>
public sealed partial class PrComments(IGitRunner gh)
{
    private const string Summary = "<!-- crew-review-summary -->";

    [GeneratedRegex(@"<!--\s*crew-review\s+severity=(\w+)(?:\s+line=(\d+))?\s*-->")]
    private static partial Regex MarkRx();

    [GeneratedRegex(@"\A\s*\*\*(?:Crew AI|Claude)\*\*[^\n]*\n")]
    private static partial Regex HeadRx();

    /// <summary>
    /// The body posted for one of Claude's comments; <paramref name="onFile"/> when GitHub took it on the file, not the
    /// line. Its fix is a paragraph of its own (<see cref="RecommendationLead"/>), which <see cref="Advice"/> finds again.
    /// </summary>
    public static string Body(ReviewComment c, bool onFile = false)
    {
        var label = char.ToUpperInvariant(c.Severity[0]) + c.Severity[1..];
        return $"**Crew AI** · {label}{(onFile ? $" · line {c.Line}" : "")}\n\n{Words(c)}\n\n<!-- crew-review severity={c.Severity} line={c.Line} -->";
    }

    /// <summary>A comment's words as people read them (on GitHub, and kept in Crew without a pull request): the text, then the recommendation's paragraph.</summary>
    public static string Words(ReviewComment c) => c.Fix is { Length: > 0 } f ? $"{c.Text}\n\n{RecommendationLead} {f}" : c.Text;

    /// <summary>How the recommendation's paragraph starts in a posted comment (bold on GitHub).</summary>
    public const string RecommendationLead = "**Recommendation:**";

    [GeneratedRegex(@"(?:\A|\n\s*\n)\s*\*\*Recommendation:\*\*\s*(?<fix>[\s\S]+?)\s*\z")]
    private static partial Regex RecommendationRx();

    // A sentence ends at . ! or ? after a word or a bracket, then a space and a capital or a `name` (not "e.g. Use").
    [GeneratedRegex(@"(?<=\S[.!?])(?<!\.\w\.)\s+(?=[A-Z`])")]
    private static partial Regex SentenceEndRx();

    /// <summary>How advice starts, for a comment posted before recommendations were a field of their own.</summary>
    private static readonly string[] AdviceStarts =
    [
        "Consider ", "Use ", "Add ", "Call ", "Move ", "Check ", "Wrap ", "Make ", "Return ", "Guard ", "Handle ", "Pass ",
        "Keep ", "Validate ", "Prefer ", "Replace ", "Remove ", "Avoid ", "Set ", "Store ", "Raise ", "Catch ", "Log ",
        "Either ", "Instead", "Try ", "Filter ", "Compare ", "Sort ", "Cache ", "Build ", "Skip ", "Default ", "Rename ",
        "Split ", "Fetch ", "Load ", "Run ", "Clamp ", "Limit ", "Reuse ", "Drop ", "Flush ", "Commit ", "Close ", "Await ",
        "It would be safer to ", "It's safer to ", "Better to ", "You could ", "You may want to ", "You might want to ",
    ];

    /// <summary>
    /// One of Claude's comments as the diff shows it: the explanation, and apart from it what to do: the recommendation
    /// (its own paragraph, or in an older comment a last sentence that gives advice) or, for a question, the question
    /// asked at the end. Null when it has neither (the whole text is the explanation).
    /// </summary>
    public static (string Text, string? Advice) Advice(string text, string? severity)
    {
        text = text.Trim();
        var m = RecommendationRx().Match(text);
        if (m.Success && m.Index > 0) return (text[..m.Index].Trim(), m.Groups["fix"].Value.Trim());
        var ends = SentenceEndRx().Matches(text);
        if (ends.Count == 0) return (text, null);
        var cut = ends[^1];
        var last = text[(cut.Index + cut.Length)..].Trim();
        var asks = severity == "question" && last.EndsWith('?');
        var advises = AdviceStarts.Any(s => last.StartsWith(s, StringComparison.Ordinal));
        return asks || advises ? (text[..cut.Index].Trim(), last) : (text, null);
    }

    /// <summary>The body posted for Claude's answer in a thread (Discuss): marked as Claude's, like its comments.</summary>
    public static string AnswerBody(string text) => $"**Crew AI**\n\n{text.Trim()}\n\n<!-- crew-review severity=answer -->";

    /// <summary>A comment's text as people read it, and whether Claude wrote it (with its severity and line).</summary>
    public static (string Text, bool Claude, string? Severity, int? Line) Read(string body)
    {
        var m = MarkRx().Match(body);
        if (!m.Success) return (body.Trim(), false, null, null);
        var text = MarkRx().Replace(body, "");
        text = HeadRx().Replace(text, "");
        int? line = m.Groups[2].Success && int.TryParse(m.Groups[2].Value, out var n) ? n : null;
        return (text.Trim(), true, m.Groups[1].Value.ToLowerInvariant(), line);
    }

    /// <summary>The pull request's head commit (comments are pinned to it).</summary>
    public async Task<string> HeadAsync(string repo, int number, CancellationToken ct) =>
        (await gh.RunAsync(repo, ["pr", "view", number.ToString(), "--json", "headRefOid", "--jq", ".headRefOid"], ct)).Trim();

    /// <summary>
    /// Posts one of Claude's comments on its line. A line GitHub's diff doesn't show (it only takes lines in or near a
    /// change) is posted on the file instead, naming the line.
    /// </summary>
    public async Task PostAsync(string repo, int number, string head, ReviewComment c, CancellationToken ct)
    {
        string[] Args(bool onFile) =>
        [
            "api", $"repos/{{owner}}/{{repo}}/pulls/{number}/comments", "-X", "POST",
            "-f", "body=" + Body(c, onFile), "-f", "commit_id=" + head, "-f", "path=" + c.Path,
            .. (onFile ? new[] { "-f", "subject_type=file" } : new[] { "-F", "line=" + c.Line, "-f", "side=RIGHT" }),
        ];
        try { await gh.RunAsync(repo, Args(false), ct); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("422")) { await gh.RunAsync(repo, Args(true), ct); }
    }

    /// <summary>
    /// gh's arguments for a comment of your own on a file's lines: one line, or start..line, on the base's side (LEFT)
    /// or the branch's (RIGHT), pinned to the pull request's head commit. The text goes as it was typed.
    /// </summary>
    public static IReadOnlyList<string> CommentArgs(int number, string head, string path, bool left, int start, int line, string text)
    {
        var side = left ? "LEFT" : "RIGHT";
        var args = new List<string>
        {
            "api", $"repos/{{owner}}/{{repo}}/pulls/{number}/comments", "-X", "POST",
            "-f", "body=" + text, "-f", "commit_id=" + head, "-f", "path=" + path, "-F", "line=" + line, "-f", "side=" + side,
        };
        if (start > 0 && start < line) args.AddRange(["-F", "start_line=" + start, "-f", "start_side=" + side]);
        return args;
    }

    /// <summary>Posts a comment of your own on lines of a file (<see cref="CommentArgs"/>).</summary>
    public async Task CommentAsync(string repo, int number, string path, bool left, int start, int line, string text, CancellationToken ct)
    {
        var head = await HeadAsync(repo, number, ct);
        await gh.RunAsync(repo, CommentArgs(number, head, path, left, start, line, text), ct);
    }

    /// <summary>Replies in a thread (under its first comment).</summary>
    public Task ReplyAsync(string repo, int number, long commentId, string text, CancellationToken ct) =>
        gh.RunAsync(repo, ["api", $"repos/{{owner}}/{{repo}}/pulls/{number}/comments/{commentId}/replies", "-X", "POST", "-f", "body=" + text], ct);

    /// <summary>gh's arguments to change the text of a comment in a thread (one of the user's own).</summary>
    public static IReadOnlyList<string> EditArgs(long commentId, string text) =>
        ["api", $"repos/{{owner}}/{{repo}}/pulls/comments/{commentId}", "-X", "PATCH", "-f", "body=" + text];

    /// <summary>Changes the text of a comment of the user's own (<see cref="EditArgs"/>).</summary>
    public Task EditAsync(string repo, long commentId, string text, CancellationToken ct) => gh.RunAsync(repo, EditArgs(commentId, text), ct);

    public Task ResolveAsync(string repo, string threadId, CancellationToken ct) =>
        gh.RunAsync(repo, ["api", "graphql", "-f", "query=mutation($id:ID!){resolveReviewThread(input:{threadId:$id}){thread{isResolved}}}", "-f", "id=" + threadId], ct);

    private const string ThreadFields = "reviewThreads(first:100){nodes{id isResolved resolvedBy{login} path line originalLine diffSide " +
        "comments(first:50){nodes{databaseId body createdAt viewerDidAuthor author{login}}}}}";

    private static string Query(string fields) =>
        "query($owner:String!,$name:String!,$n:Int!){repository(owner:$owner,name:$name){pullRequest(number:$n){" + fields + "}}}";

    private Task<string> AskAsync(string repo, int number, string query, CancellationToken ct) =>
        gh.RunAsync(repo, ["api", "graphql", "-F", "owner={owner}", "-F", "name={repo}", "-F", "n=" + number, "-f", "query=" + query], ct);

    /// <summary>Everything the diff shows of a pull request beside its code, in one call: the pull request as it is now, its threads and Claude's latest verdict.</summary>
    public async Task<PrReview> ReviewAsync(string repo, int number, CancellationToken ct) =>
        ParseReview(repo, await AskAsync(repo, number, Query("...Full talk:comments(last:100){nodes{body createdAt}} " + ThreadFields) + PrBatch.Full, ct));

    public static PrReview ParseReview(string repo, string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return new PrReview(null, [], null);
        var pr = data.GetProperty("repository").GetProperty("pullRequest");
        if (pr.ValueKind != JsonValueKind.Object) return new PrReview(null, [], null);
        return new PrReview(PullRequests.Details(repo, pr), Threads(pr), Verdict(pr.GetProperty("talk").GetProperty("nodes")));
    }

    /// <summary>The pull request's review threads, on lines of files.</summary>
    public async Task<IReadOnlyList<ReviewThread>> ThreadsAsync(string repo, int number, CancellationToken ct) =>
        ParseThreads(await AskAsync(repo, number, Query(ThreadFields), ct));

    public static IReadOnlyList<ReviewThread> ParseThreads(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return [];
        var pr = data.GetProperty("repository").GetProperty("pullRequest");
        return pr.ValueKind == JsonValueKind.Object ? Threads(pr) : [];
    }

    private static List<ReviewThread> Threads(JsonElement pr)
    {
        var threads = new List<ReviewThread>();
        foreach (var t in pr.GetProperty("reviewThreads").GetProperty("nodes").EnumerateArray())
        {
            var notes = new List<ThreadNote>();
            int? marked = null;
            foreach (var c in t.GetProperty("comments").GetProperty("nodes").EnumerateArray())
            {
                var (text, claude, severity, line) = Read(Str(c, "body"));
                marked ??= line;
                notes.Add(new ThreadNote(c.TryGetProperty("databaseId", out var id) && id.TryGetInt64(out var n) ? n : 0,
                    c.TryGetProperty("author", out var a) && a.ValueKind == JsonValueKind.Object ? Str(a, "login") : "ghost",
                    DateTimeOffset.TryParse(Str(c, "createdAt"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : DateTimeOffset.MinValue,
                    text, claude, severity, c.TryGetProperty("viewerDidAuthor", out var mine) && mine.ValueKind == JsonValueKind.True));
            }
            if (notes.Count == 0) continue;
            int? Int(string name) => t.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
            threads.Add(new ReviewThread(Str(t, "id"), Str(t, "path"), Int("line") ?? marked ?? Int("originalLine") ?? 0,
                t.TryGetProperty("isResolved", out var r) && r.ValueKind == JsonValueKind.True,
                t.TryGetProperty("resolvedBy", out var by) && by.ValueKind == JsonValueKind.Object ? Str(by, "login") : null,
                notes, Str(t, "diffSide") == "LEFT"));
        }
        return threads;
    }

    /// <summary>The repo's people on GitHub (those who can be assigned: its collaborators), by login.</summary>
    public async Task<IReadOnlyList<string>> PeopleAsync(string repo, CancellationToken ct) =>
        ParsePeople(await gh.RunAsync(repo, ["api", "repos/{owner}/{repo}/assignees", "--paginate", "--jq", ".[].login"], ct));

    public static IReadOnlyList<string> ParsePeople(string lines) =>
        lines.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// @ suggestions for a reply: the thread's people first, then the repo's, whose login starts with (then contains)
    /// what was typed.
    /// </summary>
    public static IReadOnlyList<MentionSuggestion> Suggest(string partial, IEnumerable<string> inThread, IEnumerable<string> people)
    {
        var all = inThread.Concat(people).Where(l => l.Length > 0 && !l.EndsWith("[bot]")).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return all.Where(l => l.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
            .Concat(all.Where(l => !l.StartsWith(partial, StringComparison.OrdinalIgnoreCase) && l.Contains(partial, StringComparison.OrdinalIgnoreCase)))
            .Take(8).Select(l => new MentionSuggestion(l, "@" + l, false)).ToList();
    }

    /// <summary>Posts Claude's verdict as a comment on the pull request.</summary>
    public Task PostVerdictAsync(string repo, int number, string verdict, CancellationToken ct) =>
        gh.RunAsync(repo, ["pr", "comment", number.ToString(), "--body", $"**AI review**\n\n{verdict}\n\n{Summary}"], ct);

    /// <summary>Claude's latest verdict among the pull request's comments (oldest first), if any.</summary>
    private static (string Text, DateTimeOffset At)? Verdict(JsonElement comments)
    {
        (string, DateTimeOffset)? last = null;
        foreach (var c in comments.EnumerateArray())
        {
            var body = Str(c, "body");
            if (!body.Contains(Summary)) continue;
            var text = body.Replace(Summary, "").Replace("**AI review**", "").Replace("**Claude's review**", "").Trim();
            var at = DateTimeOffset.TryParse(Str(c, "createdAt"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : DateTimeOffset.MinValue;
            last = (text, at);
        }
        return last;
    }

    private static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
}
