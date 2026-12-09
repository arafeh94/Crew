using Crew.Core.Jira;

namespace Crew.Core.Board;

/// <summary>
/// When a task is stale, the one rule for the board's mark, the team counts and the AI brief: still open
/// <see cref="Settings.CrewSettings.StaleDays"/> days (3 by default) or more past its due date. A task with no due date,
/// or done, is never stale (the owner's rule, 2026-12-09; it was "no update for N days" before).
/// </summary>
public static class Staleness
{
    public static bool IsStale(JiraIssue i, int days, DateTimeOffset now) => IsStale(i, days, DateOnly.FromDateTime(now.LocalDateTime));

    public static bool IsStale(JiraIssue i, int days, DateOnly today) =>
        i.Due is { } due && !string.Equals(i.StatusCategory, "done", StringComparison.OrdinalIgnoreCase) && today >= due.AddDays(days);

    /// <summary>Days past the due date (0 when not due yet or no due date): what the AI is told beside STALE.</summary>
    public static int DaysOverdue(JiraIssue i, DateTimeOffset now) =>
        i.Due is { } due ? Math.Max(0, DateOnly.FromDateTime(now.LocalDateTime).DayNumber - due.DayNumber) : 0;
}
