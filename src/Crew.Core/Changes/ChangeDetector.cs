using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.State;

namespace Crew.Core.Changes;

public static class ChangeDetector
{
    public static IReadOnlyList<CrewEvent> Detect(JiraIssue issue, ChangeHistory history, CrewSettings s)
    {
        var team = s.Team.ToDictionary(m => m.AccountId, m => m.DisplayName);
        JiraUser Named(JiraUser u) => team.TryGetValue(u.AccountId, out var n) ? u with { DisplayName = n } : u;

        var actor = history.Author is null ? null : Named(history.Author);
        var byMe = actor != null && s.MyAccountId != null && actor.AccountId == s.MyAccountId;
        var events = new List<CrewEvent>();

        CrewEvent Ev(EventKind kind, JiraUser member, string? from, string? to) =>
            new(history.Id, issue.Key, issue.Summary, kind, member, actor, from, to, history.Created, byMe);

        foreach (var item in history.Items)
        {
            if (string.Equals(item.Field, "status", StringComparison.OrdinalIgnoreCase))
            {
                if (issue.Assignee is null || !team.ContainsKey(issue.Assignee.AccountId)) continue;
                var member = Named(issue.Assignee);
                var started = IsInProgress(item.ToText, s) && !IsInProgress(item.FromText, s)
                              && actor?.AccountId == member.AccountId;
                events.Add(Ev(started ? EventKind.Started : EventKind.StatusChanged, member, item.FromText, item.ToText));
            }
            else if (string.Equals(item.Field, "assignee", StringComparison.OrdinalIgnoreCase))
            {
                if (item.From is { } fromId && team.TryGetValue(fromId, out var fromName))
                    events.Add(Ev(EventKind.Unassigned, new JiraUser(fromId, fromName), item.FromText, item.ToText));
                if (item.To is { } toId && team.TryGetValue(toId, out var toName))
                    events.Add(Ev(EventKind.Assigned, new JiraUser(toId, toName), item.FromText, item.ToText));
            }
        }
        return events;
    }

    public static bool ShouldToast(CrewEvent e, CrewSettings s) =>
        e.Kind != EventKind.Notice && (!e.ByMe || s.AlertOnMyChanges);

    public static bool IsInProgress(string? status, CrewSettings s) =>
        status != null && s.InProgressStatuses.Any(x => string.Equals(x.Trim(), status.Trim(), StringComparison.OrdinalIgnoreCase));
}
