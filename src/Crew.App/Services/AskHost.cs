using System.Text;
using Crew.Core.Ask;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.Teams;

namespace Crew.App.Services;

/// <summary>
/// A proposed step made ready to approve: who, what and exactly which issues it means, checked with Jira and Teams
/// (read only). A step for a group holds every issue its search found, and remembers which are done.
/// </summary>
public sealed class AskTodo(AskStep step)
{
    public AskStep Step { get; } = step;
    public string Type => Step.Type;
    public string Text { get; set; } = step.Text;
    /// <summary>The issues it's for, in the order they are done. Empty for a message, a new issue, a merge.</summary>
    public IReadOnlyList<JiraIssue> Issues { get; set; } = [];
    public HashSet<string> Finished { get; } = [];
    /// <summary>Each issue's possible moves; the status they go to.</summary>
    public Dictionary<string, IReadOnlyList<Transition>> Moves { get; } = [];
    public string Status { get; set; } = "";
    /// <summary>Who an issue is assigned to or a message goes to; a message can go to a <see cref="Chat"/> instead.</summary>
    public TeamMember? Person { get; set; }
    public ChatThread? Chat { get; set; }
    /// <summary>What a Crew tool gave back.</summary>
    public string Result { get; set; } = "";
    public bool Unknown { get; set; }
    public bool On { get; set; } = true;
    public bool Done { get; set; }
    public string? Error { get; set; }
    /// <summary>Something to know before approving: issues left out, or that it can't be undone.</summary>
    public string? Note { get; set; }

    public bool ForIssues => Type is AskSteps.Move or AskSteps.Assign or AskSteps.Priority or AskSteps.Due or AskSteps.Comment
        || Type == AskSteps.Jira && (Step.Issue.Length > 0 || Step.Jql.Length > 0);

    /// <summary>Nothing left to pick: it can run.</summary>
    public bool Ready => (!ForIssues || Issues.Count > 0) && Type switch
    {
        AskSteps.Move => Status.Length > 0,
        AskSteps.Assign => Person is not null || Unassign,
        AskSteps.Message => (Chat is not null || Person is not null) && Text.Trim().Length > 0,
        AskSteps.Comment or AskSteps.Create => Text.Trim().Length > 0,
        _ => !Unknown,
    };

    public bool Unassign => Type == AskSteps.Assign && Step.To.Equals(AskSteps.Nobody, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Ask Crew's hands (<see cref="AskCrew"/>): the facts it starts from, what it may read, and an approved step.</summary>
public static class AskHost
{
    private static AppHost Host => AppHost.Instance;
    private static readonly Crew.Core.Git.GitWorkbench Git = new(new Crew.Core.Git.ProcessGitRunner());

    /// <summary>Crew's own tools, the ones its agents use, called from inside (the local API can be off).</summary>
    private static readonly Lazy<Crew.Core.Api.CrewMcp> Tools = new(() => new Crew.Core.Api.CrewMcp(Host, new Crew.Core.Api.CrewApi(Host, TimeProvider.System)));

    /// <summary>Off the UI thread, as when an agent calls them.</summary>
    private static Task<string> ToolAsync(string name, string arguments, bool readOnly, CancellationToken ct) =>
        Task.Run(() => Tools.Value.RunToolAsync(name, arguments, readOnly, ct), ct);

    /// <summary>The most issues one step changes; more are said, not dropped in silence.</summary>
    public const int MostIssues = 1000;

    public static AskRecent Recent { get; } = new(System.IO.Path.Combine(Paths.LocalState, "ask-recent.json"));

    /// <summary>An issue's basics for its tag: title, status, the user's part in it, where it can move (when known).</summary>
    public static AskPlace IssuePlace(string key, string selected)
    {
        key = key.ToUpperInvariant();
        var me = Host.Settings.MyAccountId;
        if (Host.CachedIssue(key)?.Issue is { } i)
        {
            var part = me is null ? "" : i.Assignee?.AccountId == me ? " · assigned to me" : i.Reporter?.AccountId == me ? " · reported by me" : "";
            var moves = Host.KnownMoves(key, i.Status) is { Count: > 0 } m ? "\nCan move to: " + string.Join(", ", m.Select(x => x.ToStatus).Distinct()) : "";
            return new AskPlace(AskPlaceKind.Issue, key, key, $"{i.Summary} · {i.Status} · assignee {i.Assignee?.DisplayName ?? "nobody"}{part}{moves}", selected);
        }
        return new AskPlace(AskPlaceKind.Issue, key, key, Host.OpenIssues.Kept?.FirstOrDefault(o => o.Key == key)?.Summary ?? "", selected);
    }

    public static async Task<(AskReply? Reply, string? Error)> AskAsync(string question, AskPlace place, IReadOnlyList<AskTurn> before, Action<string> progress, CancellationToken ct)
    {
        var s = Host.Settings;
        progress("Looking at your work");
        IReadOnlyList<JiraIssue> open = [];
        if (s.ProjectKeys.Count > 0) open = Host.OpenIssues.Kept ?? await Host.OpenIssues.ListAsync();
        IReadOnlyList<string> statuses = [];
        try { statuses = (await Host.StatusesAsync(ct)).Select(x => x.Name).Distinct().ToList(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write("ask crew: statuses: " + ex.Message); }
        var facts = new AskFacts(s.MyName() ?? "the user", s.MyAccountId, DateTimeOffset.Now, place, open, s.Team.Select(m => (m.DisplayName, m.AccountId)).ToList(),
            ChatView.Ordered(TeamsChat.Instance.Chats).Select(c => (c.Title, c.Unread)).ToList(), s.GitRepos().Select(Name).ToList(), statuses, s.ProjectKeys, Tools.Value.ToolLines());
        return await AskCrew.AskAsync(Host.Relay, question, facts, before, (r, t) => ReadAsync(r, place, t), s, ct, Host.Health, r => progress(r.What switch
        {
            "issue" => "Reading " + r.Id, "chat" => "Reading the chat " + r.Id, "search" => "Searching for " + r.Id, "jql" or "jira" => "Asking Jira", "inbox" => "Reading your Inbox",
            "pull_requests" => "Reading the pull requests", "commits" => "Reading the commits", "tool" => "Using " + r.Id.Split(' ')[0], "tool_help" => "Looking at Crew's tools", _ => "Reading the page",
        }));
    }

    private static string Name(string repo) => System.IO.Path.GetFileName(repo.TrimEnd('\\', '/'));

    private static async Task<string> ReadAsync(AskRead r, AskPlace place, CancellationToken ct)
    {
        switch (r.What)
        {
            case "issue":
            {
                var c = await Host.LoadIssueAsync(r.Id.ToUpperInvariant(), ct);
                var i = c.Issue;
                var b = new StringBuilder();
                b.AppendLine($"{i.Key}: {i.Summary} · {i.Type} · {i.Status} · assignee {i.Assignee?.DisplayName ?? "nobody"} · reporter {i.Reporter?.DisplayName ?? "?"} · updated {i.Updated:yyyy-MM-dd}");
                if (c.Transitions.Count > 0) b.AppendLine("Can move to: " + string.Join(", ", c.Transitions.Select(t => t.ToStatus).Distinct()));
                b.AppendLine("Description: " + Short(i.Description, 2500));
                foreach (var m in i.Comments.OrderBy(x => x.Created).TakeLast(10)) b.AppendLine($"Comment, {m.Author?.DisplayName}, {m.Created:yyyy-MM-dd HH:mm}: {Short(m.Text, 500)}");
                foreach (var h in c.History.OrderBy(x => x.Created).TakeLast(8))
                    b.AppendLine($"Changed, {h.Author?.DisplayName}, {h.Created:yyyy-MM-dd}: {string.Join("; ", h.Items.Select(x => x.ToString()).Select(x => Short(x, 160)))}");
                return b.ToString();
            }
            case "chat":
            {
                var chat = place.Kind == AskPlaceKind.Chat && (r.Id.Length == 0 || r.Id.Equals(place.Label, StringComparison.OrdinalIgnoreCase)) ? TeamsChat.Instance.Find(place.Id)
                    : AskCrew.Named(r.Id, TeamsChat.Instance.Chats, c => c.Title);
                if (chat is null) return "(no chat with that name)";
                var page = await TeamsChat.Instance.PeekAsync(chat.Id, ct);
                return page.Ok ? string.Join("\n", page.Value!.Messages.Where(p => !p.Deleted).OrderBy(p => p.At).Select(p => $"{p.At.ToLocalTime():MM-dd HH:mm} {p.FromName}{(p.Mine ? " (me)" : "")}: {Short(p.Text, 400)}"))
                    : "(couldn't read it: " + page.Error + ")";
            }
            case "search":
                return Lines(await Host.TextSearchAsync(r.Id, ct, 15), i => $"{i.Key} | {i.Summary} | {i.Status} | {i.Assignee?.DisplayName ?? "nobody"} | {i.Updated:yyyy-MM-dd}");
            case "jql":
            {
                var found = await Host.Jira.SearchAsync(Crew.Core.Board.JqlWriter.Scope(r.Id, Host.Settings.ProjectKeys), ct, MostIssues);
                return $"{found.Count}{(found.Count == MostIssues ? " or more" : "")} found\n" + Lines(found.Take(100), i => $"{i.Key} | {i.Summary} | {i.Status} | {i.Assignee?.DisplayName ?? "nobody"}");
            }
            case "jira":
            {
                var (status, body) = await Host.Jira.RawAsync("GET", r.Id, null, ct);
                return status is >= 200 and < 300 ? body : $"(Jira answered {status}: {Short(body, 300)})";
            }
            case "tool":
                var cut = r.Id.IndexOfAny([' ', '{']);
                return await ToolAsync(cut < 0 ? r.Id : r.Id[..cut], cut < 0 ? "" : r.Id[cut..], readOnly: true, ct);
            case "tool_help":
                return Tools.Value.ToolHelp(r.Id);
            case "inbox":
                return Lines(Host.Notifications().OrderByDescending(n => n.At).Take(25), n => $"{n.At.ToLocalTime():MM-dd HH:mm} {n.Title}: {Short(n.Body, 200)}");
            case "pull_requests":
                return System.Text.Json.JsonSerializer.Serialize(await Host.PullRequestsAsync(null, "open", ct));
            case "commits":
            {
                var repos = Host.Settings.GitRepos();
                var repo = repos.FirstOrDefault(p => Name(p).Equals(r.Id, StringComparison.OrdinalIgnoreCase)) ?? (place.Kind == AskPlaceKind.Repo ? repos.FirstOrDefault(p => Name(p) == place.Id) : null);
                if (repo is null) return "(no repository with that name)";
                return Lines(await Git.LogAsync(repo, ["--all"], 40, ct), c => $"{c.At.ToLocalTime():MM-dd HH:mm} {c.Author}: {c.Subject}");
            }
            default:
            {
                var tab = await App.CurrentTabAsync(ct);
                return tab.Text ?? (tab.IssueKey is { } key ? "The issue " + key : "(nothing to read)");
            }
        }
    }

    private static string Lines<T>(IEnumerable<T> all, Func<T, string> line) => string.Join("\n", all.Select(line));

    private static string Short(string? s, int max)
    {
        s = (s ?? "").Trim();
        return s.Length <= max ? s : s[..max] + "…";
    }

    /// <summary>What each step means, read from Jira and Teams. What can't be told is left for the user to pick.</summary>
    public static Task<AskTodo[]> PrepareAsync(IReadOnlyList<AskStep> steps, CancellationToken ct) => Task.WhenAll(steps.Select(async step =>
    {
        var t = new AskTodo(step);
        try
        {
            if (t.ForIssues)
            {
                await FindIssuesAsync(t, ct);
                if (t.Issues.Count == 0) return t;
            }
            switch (step.Type)
            {
                case AskSteps.Move:
                    // One look per kind of issue in a status: they share a workflow.
                    foreach (var same in t.Issues.GroupBy(i => (i.Key[..i.Key.LastIndexOf('-')], i.Type, i.Status)))
                    {
                        var moves = await Host.MovesAsync(same.First().Key, same.Key.Status, ct);
                        foreach (var i in same) t.Moves[i.Key] = moves;
                    }
                    SetStatus(t, step.To);
                    break;
                case AskSteps.Assign when !t.Unassign:
                    t.Person = Person(step.To);
                    if (t.Person is null) t.Error = $"Who is {step.To}? Pick a person.";
                    break;
                case AskSteps.Message:
                    var chats = TeamsChat.Instance.Chats;
                    t.Chat = chats.Where(c => c.Title.Equals(step.To, StringComparison.OrdinalIgnoreCase)).Take(2).ToList() is [var one] ? one : null;
                    if (t.Chat is null) t.Person = Person(step.To);
                    if (t.Chat is null && t.Person is null) t.Chat = AskCrew.Named(step.To, chats, c => c.Title);
                    if (t.Chat is null && t.Person is null) t.Error = $"Who is {step.To}? Pick a person.";
                    break;
                case AskSteps.Tool when !Tools.Value.HasTool(step.To):
                    t.Unknown = true;
                    t.Error = $"Crew has no tool called {step.To}.";
                    break;
                case AskSteps.Tool when step.To.StartsWith("delete", StringComparison.OrdinalIgnoreCase):
                    t.Note = "This can't be undone.";
                    break;
                case AskSteps.Jira when AskSteps.Call(step.To) is { Method: "DELETE" }:
                    t.Note = "This can't be undone.";
                    break;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { t.Error = ex.Message; t.Issues = []; }
        return t;
    }));

    /// <summary>The issues a step names, or every one its search finds in the user's projects.</summary>
    private static async Task FindIssuesAsync(AskTodo t, CancellationToken ct)
    {
        if (t.Step.Jql.Length > 0)
        {
            var found = await Host.Jira.SearchAsync(Crew.Core.Board.JqlWriter.Scope(t.Step.Jql, Host.Settings.ProjectKeys), ct, MostIssues + 1);
            t.Issues = found.Take(MostIssues).ToList();
            if (found.Count > MostIssues) t.Note = $"Only the first {MostIssues}: ask again for the rest.";
            if (found.Count == 0) t.Error = "No task matches this.";
            return;
        }
        var keys = t.Step.Issue.Split(',');
        var read = new List<JiraIssue>();
        foreach (var some in keys.Chunk(20)) read.AddRange(await Host.IssuesAsync(some, ct)); // it reads 20 at a time
        t.Issues = keys.Select(k => read.FirstOrDefault(i => i.Key == k)).OfType<JiraIssue>().ToList();
        if (t.Issues.Count < keys.Length) t.Note = "Not found in Jira: " + string.Join(", ", keys.Except(t.Issues.Select(i => i.Key)));
        if (t.Issues.Count == 0) (t.Error, t.Note) = (t.Note, null);
    }

    /// <summary>Where the issues move: the ones that are there already or can't go there are left out, and said.</summary>
    public static void SetStatus(AskTodo t, string status)
    {
        Transition? To(JiraIssue i) => InsightService.FindTransition(status, t.Moves.GetValueOrDefault(i.Key) ?? []);
        var there = t.Issues.Where(i => i.Status.Equals(status, StringComparison.OrdinalIgnoreCase)).ToList();
        var can = t.Issues.Except(there).Where(i => To(i) is not null).ToList();
        var cannot = t.Issues.Except(there).Except(can).ToList();
        if (can.Count == 0)
        {
            t.Status = "";
            t.Error = cannot.Count == 0 ? $"Already in {status}." : $"Jira doesn't allow a move to {status} from here. Pick a status.";
            return;
        }
        t.Error = null;
        t.Status = To(can[0])!.ToStatus;
        t.Issues = can;
        var notes = new List<string>();
        if (t.Note is { } said) notes.Add(said);
        if (there.Count > 0) notes.Add($"{there.Count} already there.");
        if (cannot.Count > 0) notes.Add($"Left out, Jira doesn't allow the move: {string.Join(", ", cannot.Select(i => $"{i.Key} ({i.Status})"))}");
        t.Note = notes.Count > 0 ? string.Join("\n", notes) : null;
    }

    private static TeamMember? Person(string name) =>
        name.Trim().ToLowerInvariant() is "me" or "myself" ? Host.Settings.Me() : AskCrew.Named(name, Host.Settings.Team, m => m.DisplayName);

    /// <summary>
    /// Does one approved step. A group's issues are done one by one: one that fails doesn't stop the others, and running
    /// it again does only what is left. Throws with what failed.
    /// </summary>
    /// <param name="progress">How many of the group are done.</param>
    /// <param name="stop">Stops between two issues.</param>
    public static async Task RunAsync(AskTodo t, Action<int, int> progress, CancellationToken stop)
    {
        Log.Write($"ask crew: {t.Type}{(t.ForIssues ? $", {t.Issues.Count} issue(s)" : "")}");
        if (t.ForIssues)
        {
            var failed = new List<string>();
            foreach (var i in t.Issues.Where(i => !t.Finished.Contains(i.Key)).ToList())
            {
                stop.ThrowIfCancellationRequested();
                try
                {
                    await RunOnAsync(t, i.Key);
                    t.Finished.Add(i.Key);
                }
                catch (Exception ex)
                {
                    Log.Write($"ask crew: {t.Type} {i.Key}: {ex.Message}");
                    failed.Add($"{i.Key}: {Short(ex.Message, 160)}");
                }
                progress(t.Finished.Count, t.Issues.Count);
            }
            if (failed.Count > 0) throw new InvalidOperationException($"{failed.Count} of {t.Issues.Count} didn't go:\n" + string.Join("\n", failed));
            return;
        }
        switch (t.Type)
        {
            case AskSteps.Message:
                var chat = t.Chat;
                if (chat is null)
                {
                    var made = await TeamsChat.Instance.ChatWithAsync(t.Person!.AccountId, t.Person.DisplayName);
                    chat = made.Ok ? made.Value! : throw new InvalidOperationException(made.Error ?? "Teams gave no chat with them.");
                }
                var sent = await TeamsChat.Instance.SendAsync(chat.Id, t.Text.ReplaceLineEndings("\n").Trim());
                if (!sent.Ok) throw new InvalidOperationException(sent.Error ?? "Teams didn't take the message.");
                break;
            case AskSteps.Create: App.NewIssue(t.Text.Trim()); break;
            case AskSteps.Merge:
                var (repo, number) = AskSteps.Pull(t.Step.To)!.Value;
                var said = await Host.MergePrAsync(repo, number, t.Text.Trim().Length > 0 ? t.Text : "merge", CancellationToken.None);
                if (!said.StartsWith("Merged", StringComparison.Ordinal)) throw new InvalidOperationException(said);
                break;
            case AskSteps.Open: Open(t.Step.To); break;
            case AskSteps.Jira: await CallAsync(t, null); break;
            case AskSteps.Tool: t.Result = await ToolAsync(t.Step.To, t.Text, readOnly: false, stop); break;
        }
    }

    private static async Task RunOnAsync(AskTodo t, string key)
    {
        var none = CancellationToken.None;
        switch (t.Type)
        {
            case AskSteps.Move: await Host.TransitionAsync(key, t.Status, none, t.Moves.GetValueOrDefault(key)); break;
            case AskSteps.Comment: await Host.PostCommentAsync(key, t.Text.Trim(), none); break;
            case AskSteps.Assign when t.Unassign: await Host.UnassignAsync(key, none); break;
            case AskSteps.Assign: await Host.AssignAsync(key, t.Person!, none); break;
            case AskSteps.Priority: await Host.SetPriorityAsync(key, t.Step.To, none); break;
            case AskSteps.Due: await Host.SetDueAsync(key, t.Step.To.Length == 0 ? null : DateOnly.ParseExact(t.Step.To, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), none); break;
            case AskSteps.Jira:
                await CallAsync(t, key);
                _ = Host.RefreshIssueAsync(key);
                break;
        }
    }

    private static async Task CallAsync(AskTodo t, string? key)
    {
        var (method, path) = AskSteps.Call(t.Step.To)!.Value;
        string Fill(string text) => key is null ? text : text.Replace("{key}", key, StringComparison.Ordinal);
        var (status, body) = await Host.Jira.RawAsync(method, Fill(path), t.Text.Trim().Length > 0 ? Fill(t.Text) : null, CancellationToken.None);
        if (status is < 200 or >= 300) throw new InvalidOperationException($"Jira answered {status}: {Short(body, 240)}");
    }

    private static void Open(string what)
    {
        if (Crew.Core.Board.BoardPins.IsKey(what)) App.OpenIssue(what.Trim().ToUpperInvariant());
        else if (AskSteps.Pull(what) is { } pr && Host.Settings.GitRepos().FirstOrDefault(p => Name(p).Equals(pr.Repo, StringComparison.OrdinalIgnoreCase)) is { } repo) App.OpenPrInPanel(repo, pr.Number);
        else if (!Host.OpenTab(what))
            App.OpenChat((AskCrew.Named(what, TeamsChat.Instance.Chats, c => c.Title) ?? throw new InvalidOperationException($"Crew has nothing called {what} to open.")).Id);
    }
}
