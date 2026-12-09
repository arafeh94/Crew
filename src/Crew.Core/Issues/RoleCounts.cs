using Crew.Core.Jira;

namespace Crew.Core.Issues;

/// <summary>
/// How many open issues each person already holds in one role (Assignee, Lead, QA…), counted from issues Crew already
/// has (no Jira call): what the roles dropdown shows beside each name.
/// </summary>
public static class RoleCounts
{
    /// <summary>
    /// Open issues (not done) where each person is in <paramref name="fieldId"/>, by account id, leaving out
    /// <paramref name="exceptKey"/> (the issue being edited: "other tasks"). An issue that wasn't read with that field
    /// counts for nobody.
    /// </summary>
    public static IReadOnlyDictionary<string, int> Of(IEnumerable<JiraIssue> issues, string fieldId, string? exceptKey = null)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var i in issues)
        {
            if (i.StatusCategory == "done" || (exceptKey is not null && i.Key.Equals(exceptKey, StringComparison.OrdinalIgnoreCase))) continue;
            foreach (var id in Holders(i, fieldId).Distinct())
                counts[id] = counts.GetValueOrDefault(id) + 1;
        }
        return counts;
    }

    /// <summary>True when the issue was read with <paramref name="fieldId"/> (Assignee always is).</summary>
    public static bool Knows(JiraIssue issue, string fieldId) =>
        fieldId == AssignmentFields.Assignee || issue.Roles?.ContainsKey(fieldId) == true;

    /// <summary>The issue with <paramref name="accountId"/> (null: nobody) in <paramref name="fieldId"/>: a kept copy follows a change made in Crew.</summary>
    public static JiraIssue With(JiraIssue issue, string fieldId, string? accountId, string? displayName = null)
    {
        if (fieldId == AssignmentFields.Assignee)
            return issue with { Assignee = accountId is null ? null : new JiraUser(accountId, displayName ?? issue.Assignee?.DisplayName ?? "") };
        var roles = new Dictionary<string, IReadOnlyList<string>>(issue.Roles ?? new Dictionary<string, IReadOnlyList<string>>(), StringComparer.OrdinalIgnoreCase)
        {
            [fieldId] = accountId is null ? [] : [accountId],
        };
        return issue with { Roles = roles };
    }

    private static IEnumerable<string> Holders(JiraIssue i, string fieldId) =>
        fieldId == AssignmentFields.Assignee
            ? i.Assignee is { } a ? [a.AccountId] : []
            : i.Roles?.GetValueOrDefault(fieldId) ?? (IEnumerable<string>)[];
}
