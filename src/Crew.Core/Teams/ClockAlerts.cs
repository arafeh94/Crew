namespace Crew.Core.Teams;

/// <summary>A teammate's clock moved between two reads of the team (in, on a break, out).</summary>
public sealed record ClockChange(string UserId, string Name, ClockState From, ClockState To)
{
    /// <summary>"Sam clocked in", "Sam is on a break", "Sam is back from a break", "Sam clocked out".</summary>
    public string Text => (From, To) switch
    {
        (ClockState.Break, ClockState.In) => $"{Name} is back from a break",
        (_, ClockState.In) => $"{Name} clocked in",
        (_, ClockState.Break) => $"{Name} is on a break",
        _ => $"{Name} clocked out",
    };
}

/// <summary>
/// The attendance bell (the clock panel and the team strip): what changed on the team between two reads, for a
/// notification. Someone missing from one read counts as out.
/// </summary>
public static class ClockAlerts
{
    public static IReadOnlyList<ClockChange> Changes(IReadOnlyList<TeamClock> before, IReadOnlyList<TeamClock> after)
    {
        var was = before.GroupBy(p => p.UserId).ToDictionary(g => g.Key, g => g.First().State);
        var changes = new List<ClockChange>();
        foreach (var p in after)
        {
            var from = was.GetValueOrDefault(p.UserId, ClockState.Out);
            if (from != p.State) changes.Add(new ClockChange(p.UserId, p.Name, from, p.State));
        }
        return changes;
    }

    /// <summary>One notification for a read: the change itself, or "3 changes on the team" with each on its own line.</summary>
    public static (string Title, string Body) Notification(IReadOnlyList<ClockChange> changes) =>
        changes.Count == 1
            ? (changes[0].Text, "Team attendance")
            : ($"{changes.Count} changes on the team", string.Join("\n", changes.Select(c => c.Text)));
}
