using System.Text;
using Crew.Core.Ask;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.Teams;

namespace Crew.App.Services;

/// <summary>A proposed step made ready to approve: who or what it really means, checked with Jira and Teams (read only).</summary>
public sealed class AskTodo(AskStep step)
{
    public string Type { get; } = step.Type;
    public string Issue { get; } = step.Issue;
    public string Wanted { get; } = step.To;
    public string Text { get; set; } = step.Text;
    public string Status { get; set; } = "";
    public IReadOnlyList<Transition> Moves { get; set; } = [];
    public Transition? Move { get; set; }
    /// <summary>Who an issue is assigned to or a message goes to; a message can go to a <see cref="Chat"/> instead.</summary>
    public TeamMember? Person { get; set; }
    public ChatThread? Chat { get; set; }
    public bool On { get; set; } = true;
    public bool Done { get; set; }
    public string? Error { get; set; }

    /// <summary>Nothing left to pick: it can run.</summary>
    public bool Ready => Type switch
    {
        AskSteps.Move => Move is not null,
        AskSteps.Assign => Person is not null,
        AskSteps.Message => (Chat is not null || Person is not null) && Text.Trim().Length > 0,
        _ => Text.Trim().Length > 0,
    };
}

/// <summary>Ask Crew's hands (<see cref="AskCrew"/>): the facts it starts from, what it may read, and an approved step.</summary>
public static class AskHost
{
    private static AppHost Host => AppHost.Instance;
    private static readonly Crew.Core.Git.GitWorkbench Git = new(new Crew.Core.Git.ProcessGitRunner());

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
        var facts = new AskFacts(s.MyName() ?? "the user", s.MyAccountId, DateTimeOffset.Now, place, open, s.Team.Select(m => m.DisplayName).ToList(),
            ChatView.Ordered(TeamsChat.Instance.Chats).Select(c => (c.Title, c.Unread)).ToList(), s.GitRepos().Select(Name).ToList());
        return await AskCrew.AskAsync(Host.Relay, question, facts, before, (r, t) => ReadAsync(r, place, t), s, ct, Host.Health, r => progress(r.What switch
        {
            "issue" => "Reading " + r.Id, "chat" => "Reading the chat " + r.Id, "search" => "Searching for " + r.Id, "inbox" => "Reading your Inbox",
            "pull_requests" => "Reading the pull requests", "commits" => "Reading the commits", _ => "Reading the page",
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
            switch (step.Type)
            {
                case AskSteps.Move:
                    t.Status = (await Host.Jira.GetIssueAsync(step.Issue, ct)).Status;
                    t.Moves = await Host.MovesAsync(step.Issue, t.Status, ct);
                    t.Move = InsightService.FindTransition(step.To, t.Moves);
                    if (t.Move is null) t.Error = t.Status.Equals(step.To, StringComparison.OrdinalIgnoreCase) ? $"It's already in {t.Status}." : $"It can't move to {step.To}. Pick a status.";
                    break;
                case AskSteps.Assign:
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
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { t.Error = ex.Message; }
        return t;
    }));

    private static TeamMember? Person(string name) =>
        name.Trim().ToLowerInvariant() is "me" or "myself" ? Host.Settings.Me() : AskCrew.Named(name, Host.Settings.Team, m => m.DisplayName);

    /// <summary>Does one approved step. Throws with the reason when it can't be done.</summary>
    public static async Task RunAsync(AskTodo t)
    {
        Log.Write($"ask crew: {t.Type} {t.Issue}".TrimEnd());
        switch (t.Type)
        {
            case AskSteps.Move: await Host.TransitionAsync(t.Issue, t.Move!.ToStatus, CancellationToken.None, t.Moves); break;
            case AskSteps.Comment: await Host.PostCommentAsync(t.Issue, t.Text.Trim(), CancellationToken.None); break;
            case AskSteps.Assign: await Host.AssignAsync(t.Issue, t.Person!, CancellationToken.None); break;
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
        }
    }
}
