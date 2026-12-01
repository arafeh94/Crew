using Crew.Core.State;

namespace Crew.Core.Changes;

/// <summary>Toast and feed copy. Must match the spec's "Event text" table exactly.</summary>
public static class EventText
{
    public static (string Title, string Body) For(CrewEvent e)
    {
        var member = e.Member.DisplayName;
        var actor = e.Actor?.DisplayName ?? "Jira";
        return e.Kind switch
        {
            EventKind.Started => ($"{member} started {e.IssueKey}", e.Summary),
            EventKind.StatusChanged when e.Actor?.AccountId == e.Member.AccountId =>
                ($"{member} moved {e.IssueKey}: {e.From} → {e.To}", e.Summary),
            EventKind.StatusChanged => ($"{actor} moved {member}'s {e.IssueKey}: {e.From} → {e.To}", e.Summary),
            EventKind.Assigned => ($"{e.IssueKey} assigned to {member}", $"{e.Summary} · by {actor}"),
            EventKind.Unassigned => ($"{member} unassigned from {e.IssueKey}", $"{e.Summary} · by {actor}"),
            EventKind.Replied => ($"{actor} replied on {e.IssueKey}", $"“{e.To}” · {e.Summary}"),
            EventKind.Commented => ($"{actor} commented on {e.IssueKey}", $"“{e.To}” · {e.Summary}"),
            _ => ("Crew", e.Summary),
        };
    }

    public static (string Title, string Body) Batch(int n) => ($"{n} team updates", "Open Crew to see them all");
}
