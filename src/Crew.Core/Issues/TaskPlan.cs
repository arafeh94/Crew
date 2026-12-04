using Crew.Core.Jira;

namespace Crew.Core.Issues;

/// <summary>
/// What the lead sets when handing out a task: a difficulty tier (points counted toward the month)
/// and the expected completion date. Saved in Jira as Story Points and Due date.
/// </summary>
public record TaskPlan(int Points, DateOnly Due)
{
    /// <summary>The allowed difficulty tiers (Fibonacci).</summary>
    public static readonly int[] Tiers = [1, 2, 3, 5, 8, 13, 21];

    /// <summary>Jira names for the points field: company-managed and team-managed projects differ.</summary>
    public static readonly string[] PointsFieldNames = ["Story Points", "Story point estimate"];

    public const string DueField = "duedate";

    /// <summary>The nearest tier at or below n (4 → 3, 20 → 13, 99 → 21); 1 for anything smaller.</summary>
    public static int RoundDown(int n) => Tiers.Where(t => t <= n).DefaultIfEmpty(Tiers[0]).Last();

    /// <summary>Null when the plan is usable, else what to fix.</summary>
    public static string? Problem(int? points, DateOnly? due, DateOnly today)
    {
        if (points is not { } p) return "Pick a difficulty tier.";
        if (!Tiers.Contains(p)) return $"{p} is not a tier ({string.Join(", ", Tiers)}).";
        if (due is not { } d) return "Pick an expected completion date.";
        if (d < today) return "The expected completion date is in the past.";
        return null;
    }
}

public static class TaskPlans
{
    /// <summary>Writes the tier and due date to the issue. Fails (changing nothing) if either field can't be set on it.</summary>
    public static async Task ApplyAsync(IJiraClient jira, string issueKey, TaskPlan plan, CancellationToken ct)
    {
        var editable = await jira.EditableFieldsAsync(issueKey, ct);
        var pointsFields = editable
            .Where(f => TaskPlan.PointsFieldNames.Any(n => n.Equals(f.Value, StringComparison.OrdinalIgnoreCase)))
            .Select(f => f.Key)
            .ToList();
        if (pointsFields.Count == 0)
            throw new JiraException(400, $"{issueKey} has no Story Points field you can edit. Add \"Story Points\" to the project's edit screen in Jira.");
        if (!editable.ContainsKey(TaskPlan.DueField))
            throw new JiraException(400, $"{issueKey} has no Due date field you can edit. Add \"Due date\" to the project's edit screen in Jira.");

        var fields = new Dictionary<string, object?> { [TaskPlan.DueField] = plan.Due.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) };
        foreach (var id in pointsFields) fields[id] = plan.Points;
        await jira.UpdateFieldsAsync(issueKey, fields, ct);
    }
}
