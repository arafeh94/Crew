using Crew.Core.State;

namespace Crew.Core.Signals;

/// <summary>
/// One thing Crew did or noticed, as broadcast on <see cref="CrewBus"/>: a Jira change the poll found, an issue or
/// comment Crew made, a Crew notice, a terminal that finished. Title and Body are what a person reads (the Inbox's
/// words for it).
/// </summary>
/// <param name="Kind">One of <see cref="SignalKinds"/>.</param>
/// <param name="ByMe">The lead did it (through Crew or in Jira).</param>
public record CrewSignal(string Kind, string Title, string Body, string? IssueKey, bool ByMe, DateTimeOffset At)
{
    /// <summary>Title and body as one text (what a decision model reads).</summary>
    public string Text => Body.Length > 0 ? $"{Title}\n{Body}" : Title;
}

/// <summary>A kind of signal: its key, and how a rule names it ("When a comment …").</summary>
public record SignalKind(string Key, string Label);

public static class SignalKinds
{
    public const string Comment = "comment", Reply = "reply", Status = "status", Assigned = "assigned", Unassigned = "unassigned",
        Started = "started", Notice = "notice", IssueCreated = "issue_created", IssueEdited = "issue_edited",
        CommentPosted = "comment_posted", TerminalDone = "terminal_done";

    /// <summary>Every kind, in the order a rule's event menu lists them.</summary>
    public static readonly IReadOnlyList<SignalKind> All =
    [
        new(Comment, "a comment"),
        new(Reply, "a reply to me"),
        new(Status, "a status change"),
        new(Assigned, "an assignment"),
        new(Unassigned, "an unassignment"),
        new(Started, "work started"),
        new(Notice, "a Crew notice"),
        new(IssueCreated, "an issue I created"),
        new(IssueEdited, "an issue I changed"),
        new(CommentPosted, "a comment I posted"),
        new(TerminalDone, "a terminal finished"),
    ];

    /// <summary>The kind of a change the Jira poll found.</summary>
    public static string Of(EventKind k) => k switch
    {
        EventKind.Commented => Comment,
        EventKind.Replied => Reply,
        EventKind.StatusChanged => Status,
        EventKind.Assigned => Assigned,
        EventKind.Unassigned => Unassigned,
        EventKind.Started => Started,
        _ => Notice,
    };

    /// <summary>How people read a kind ("a comment"); the key itself when it isn't known.</summary>
    public static string Label(string key) => All.FirstOrDefault(k => k.Key == key)?.Label ?? key;
}

/// <summary>
/// The broadcast: everything Crew does or notices is published here, and anything can listen (the decision model,
/// first). A listener that throws doesn't stop the others.
/// </summary>
public static class CrewBus
{
    public static event Action<CrewSignal>? Published;

    public static void Publish(CrewSignal signal)
    {
        if (Published is not { } listeners) return;
        foreach (var listen in listeners.GetInvocationList().Cast<Action<CrewSignal>>())
        {
            try { listen(signal); }
            catch (Exception) { /* one listener's failure isn't the broadcaster's */ }
        }
    }
}
