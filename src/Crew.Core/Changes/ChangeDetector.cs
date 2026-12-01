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

    /// <summary>
    /// A new comment as an event: Replied when it answers you (you commented earlier on the issue, or it @mentions you),
    /// Commented when a team member wrote it or it is on a team member's issue; otherwise null. Your own comments: null.
    /// </summary>
    /// <param name="earlier">The issue's comments before this one.</param>
    public static CrewEvent? Comment(JiraIssue issue, JiraComment c, IEnumerable<JiraComment> earlier, CrewSettings s)
    {
        if (c.Author is null) return null;
        var me = s.MyAccountId;
        if (me != null && c.Author.AccountId == me) return null; // you know what you wrote
        var team = s.Team.ToDictionary(m => m.AccountId, m => m.DisplayName);
        JiraUser Named(JiraUser u) => team.TryGetValue(u.AccountId, out var n) ? u with { DisplayName = n } : u;

        var author = Named(c.Author);
        var reply = me != null && (c.Mentions.Contains(me) || earlier.Any(e => e.Author?.AccountId == me));
        JiraUser? member = team.ContainsKey(author.AccountId) ? author
            : issue.Assignee is { } a && team.ContainsKey(a.AccountId) ? Named(a)
            : null;
        if (!reply && member is null) return null;
        return new CrewEvent("comment:" + c.Id, issue.Key, issue.Summary, reply ? EventKind.Replied : EventKind.Commented,
            member ?? author, author, null, Snippet(c.Text), c.Created, false);
    }

    /// <summary>One line of the comment for the feed and toasts.</summary>
    public static string Snippet(string text)
    {
        var one = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
        return one.Length <= 140 ? one : one[..139].TrimEnd() + "…";
    }

    /// <summary>Toasts for changes and replies to you; other comments only go to the feed (they'd be too many).</summary>
    public static bool ShouldToast(CrewEvent e, CrewSettings s) =>
        e.Kind is not (EventKind.Notice or EventKind.Commented) && (!e.ByMe || s.AlertOnMyChanges);

    public static bool IsInProgress(string? status, CrewSettings s) =>
        status != null && s.InProgressStatuses.Any(x => string.Equals(x.Trim(), status.Trim(), StringComparison.OrdinalIgnoreCase));
}
