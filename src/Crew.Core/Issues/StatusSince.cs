using Crew.Core.Jira;

namespace Crew.Core.Issues;

/// <summary>
/// When an issue entered its current status and which status it came from, read from its change history: the
/// Status tile's "since 3d · from To Do".
/// </summary>
public static class StatusSince
{
    /// <summary>
    /// The latest history entry that moved the issue into <paramref name="status"/>: when, and the status before.
    /// With no such entry (created in that status, or the history is cut short), when Jira says the status
    /// category last changed, else when the issue was created; From is then null.
    /// </summary>
    public static (DateTimeOffset Since, string? From) Of(string status, IReadOnlyList<ChangeHistory> history, DateTimeOffset? categoryChanged, DateTimeOffset created)
    {
        var move = history
            .SelectMany(h => h.Items.Where(x => x.Field.Equals("status", StringComparison.OrdinalIgnoreCase)
                && string.Equals(x.ToText, status, StringComparison.OrdinalIgnoreCase)).Select(x => (h.Created, x.FromText)))
            .OrderByDescending(m => m.Created)
            .FirstOrDefault();
        if (move.Created != default) return (move.Created, string.IsNullOrWhiteSpace(move.FromText) ? null : move.FromText);
        return (categoryChanged ?? created, null);
    }
}
