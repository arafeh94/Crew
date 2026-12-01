using Crew.Core.Jira;

namespace Crew.Core.State;

/// <summary>Commented: someone commented on a team member's issue. Replied: a comment answering you (on an issue you
/// commented on, or @mentioning you). For both, To holds the comment text.</summary>
public enum EventKind { Started, StatusChanged, Assigned, Unassigned, Notice, Commented, Replied }

/// <summary>Something the lead did about an action card: posted a comment, or marked it done.</summary>
public record ActionTaken(string Target, string Kind, string Note, string? Url, DateTimeOffset At)
{
    public const int ShowForDays = 7;

    public static string TargetOf(string? issueKey, string person) => issueKey ?? "person:" + person;
}

/// <summary>
/// One change to a team member's work. <see cref="EventKind.Notice"/> events have
/// HistoryId "notice:{guid}", IssueKey "" and the text in Summary.
/// </summary>
public record CrewEvent(
    string HistoryId,
    string IssueKey,
    string Summary,
    EventKind Kind,
    JiraUser Member,
    JiraUser? Actor,
    string? From,
    string? To,
    DateTimeOffset At,
    bool ByMe)
{
    public static CrewEvent Notice(string text, DateTimeOffset at) =>
        new("notice:" + Guid.NewGuid().ToString("N"), "", text, EventKind.Notice, new JiraUser("", "Crew"), null, null, null, at, false);
}
