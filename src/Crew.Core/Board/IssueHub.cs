using Crew.Core.Jira;

namespace Crew.Core.Board;

/// <summary>
/// What changed in one issue, field by field: only the fields set here change (null = left as it is). An edit made in
/// Crew sets the field it changed; a read from Jira sets every field it read. The board's row, the issue's tab and
/// Home's side panel each apply it to what they show and update those elements in place, nothing read again.
/// </summary>
public sealed record IssuePatch(string Key)
{
    public string? Summary { get; init; }
    public string? Type { get; init; }
    public string? Status { get; init; }
    public string? StatusCategory { get; init; }
    public DateTimeOffset? StatusChanged { get; init; }
    /// <summary>True when <see cref="Assignee"/> is set (null then means unassigned).</summary>
    public bool SetsAssignee { get; init; }
    public JiraUser? Assignee { get; init; }
    public string? Priority { get; init; }
    /// <summary>True when the epic is set (<see cref="EpicKey"/> null then means no epic).</summary>
    public bool SetsEpic { get; init; }
    public string? EpicKey { get; init; }
    public string? EpicSummary { get; init; }
    public DateTimeOffset? Updated { get; init; }
    /// <summary>True when <see cref="Due"/> is set (null then means no due date).</summary>
    public bool SetsDue { get; init; }
    public DateOnly? Due { get; init; }

    /// <summary>This change, then <paramref name="next"/>: each field as the later one set it.</summary>
    public IssuePatch Then(IssuePatch next) => this with
    {
        Summary = next.Summary ?? Summary,
        Type = next.Type ?? Type,
        Status = next.Status ?? Status,
        StatusCategory = next.Status is null ? StatusCategory : next.StatusCategory,
        StatusChanged = next.StatusChanged ?? StatusChanged,
        SetsAssignee = SetsAssignee || next.SetsAssignee,
        Assignee = next.SetsAssignee ? next.Assignee : Assignee,
        Priority = next.Priority ?? Priority,
        SetsEpic = SetsEpic || next.SetsEpic,
        EpicKey = next.SetsEpic ? next.EpicKey : EpicKey,
        EpicSummary = next.SetsEpic ? next.EpicSummary : EpicSummary,
        Updated = next.Updated ?? Updated,
        SetsDue = SetsDue || next.SetsDue,
        Due = next.SetsDue ? next.Due : Due,
    };

    public static IssuePatch Assigned(string key, JiraUser? who) => new(key) { SetsAssignee = true, Assignee = who };
    public static IssuePatch Epic(string key, string? epicKey, string? epicSummary) => new(key) { SetsEpic = true, EpicKey = epicKey, EpicSummary = epicSummary };
    public static IssuePatch DueOn(string key, DateOnly? due) => new(key) { SetsDue = true, Due = due };

    /// <summary>Everything a board read knows of the issue (Jira's copy).</summary>
    public static IssuePatch Of(JiraIssue i) => new(i.Key)
    {
        Type = i.Type,
        Summary = i.Summary,
        Status = i.Status,
        StatusCategory = i.StatusCategory,
        StatusChanged = i.StatusCategoryChanged,
        SetsAssignee = true,
        Assignee = i.Assignee,
        Priority = i.Priority,
        SetsEpic = true,
        EpicKey = i.EpicKey,
        EpicSummary = i.EpicSummary,
        Updated = i.Updated,
        SetsDue = true,
        Due = i.Due,
    };

    /// <summary>
    /// What a card read knows (<see cref="Jira.IJiraClient.SearchCardsAsync"/>): type, summary, status and assignee, and
    /// nothing it didn't read (epic, due date, priority and the update time stay as each view has them).
    /// </summary>
    public static IssuePatch Card(JiraIssue i) => new(i.Key)
    {
        Type = i.Type,
        Summary = i.Summary,
        Status = i.Status,
        StatusCategory = i.StatusCategory,
        SetsAssignee = true,
        Assignee = i.Assignee,
    };

    /// <summary>
    /// The issue as far as this patch says, for a view that had nothing of it (a key-only card): null unless it carries
    /// a summary and a status (a read, not an edit of one field).
    /// </summary>
    public JiraIssue? AsIssue() => Summary is null || Status is null ? null
        : ApplyTo(new JiraIssue(Key, "", "", null, null, default, null, 0, 0));

    /// <summary>Everything an issue read knows of the shared fields (Jira's copy).</summary>
    public static IssuePatch Of(IssueDetail i) => new(i.Key)
    {
        Type = i.Type,
        Summary = i.Summary,
        Status = i.Status,
        StatusCategory = i.StatusCategory,
        StatusChanged = i.StatusCategoryChanged,
        SetsAssignee = true,
        Assignee = i.Assignee,
        Priority = i.Priority,
        SetsEpic = true,
        EpicKey = IsEpic(i.Parent) ? i.Parent!.Key : null,
        EpicSummary = IsEpic(i.Parent) ? i.Parent!.Summary : null,
        Updated = i.Updated,
        SetsDue = true,
        Due = i.Due,
    };

    public JiraIssue ApplyTo(JiraIssue i) => i with
    {
        Type = Type ?? i.Type,
        Summary = Summary ?? i.Summary,
        Status = Status ?? i.Status,
        StatusCategory = Status is null ? i.StatusCategory : StatusCategory ?? i.StatusCategory,
        StatusCategoryChanged = StatusChanged ?? i.StatusCategoryChanged,
        Assignee = SetsAssignee ? Assignee : i.Assignee,
        Priority = Priority ?? i.Priority,
        EpicKey = SetsEpic ? EpicKey : i.EpicKey,
        EpicSummary = SetsEpic ? EpicSummary : i.EpicSummary,
        Updated = Updated ?? i.Updated,
        Due = SetsDue ? Due : i.Due,
    };

    /// <summary>
    /// The issue view's copy with these fields. An epic of null clears an epic parent but keeps a parent that isn't an
    /// epic (a sub-task's): the board only knows epics.
    /// </summary>
    public IssueDetail ApplyTo(IssueDetail i) => i with
    {
        Type = Type ?? i.Type,
        Summary = Summary ?? i.Summary,
        Status = Status ?? i.Status,
        StatusCategory = Status is null ? i.StatusCategory : StatusCategory ?? i.StatusCategory,
        StatusCategoryChanged = StatusChanged ?? i.StatusCategoryChanged,
        Assignee = SetsAssignee ? Assignee : i.Assignee,
        Priority = Priority ?? i.Priority,
        Parent = !SetsEpic ? i.Parent
            : EpicKey is { } key ? (i.Parent is { } p && p.Key.Equals(key, StringComparison.OrdinalIgnoreCase) && EpicSummary is null ? p : new IssueParent(key, EpicSummary ?? i.Parent?.Summary ?? "", "Epic"))
            : IsEpic(i.Parent) ? null : i.Parent,
        Updated = Updated ?? i.Updated,
        Due = SetsDue ? Due : i.Due,
    };

    private static bool IsEpic(IssueParent? p) => p is not null && string.Equals(p.Type, "Epic", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The one place an issue's change goes: the board, every open tab of it and Home's side panel listen, and each changes
/// only the elements the patch touches. Edits made in Crew publish what Jira accepted; reads from Jira publish what
/// they read, so every view of the issue shows the same thing without each asking Jira.
/// </summary>
public sealed class IssueHub
{
    /// <summary>Raised on the thread that published; listeners move to the UI themselves.</summary>
    public event Action<IssuePatch>? Changed;

    public void Publish(IssuePatch patch) =>
        Changed?.Invoke(patch with { Key = patch.Key.Trim().ToUpperInvariant() });
}
