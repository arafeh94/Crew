using Crew.Core.Teams;

namespace Crew.Core.Settings;

/// <summary>
/// The notification at start when something Crew needs on this PC isn't installed: what it says and which buttons it
/// has. The command-line tools Crew can't do without (Claude Code, GitHub's CLI) bring it, with Install. The Teams app
/// is optional (<see cref="TeamsApp"/>): it never brings the notification alone, since it would come at every start for
/// something Crew works without (setup's Teams step says it instead); when the notification shows anyway and Teams is
/// missing too, it says so and offers Get Teams.
/// </summary>
public static class MissingTools
{
    /// <param name="Name">Its name, e.g. "Claude Code".</param>
    /// <param name="Command">What Crew runs, e.g. "claude".</param>
    /// <param name="Why">What needs it.</param>
    public sealed record Tool(string Name, string Command, string Why);

    /// <param name="GetTeams">Also a Get Teams button: Microsoft's download page in the browser.</param>
    public sealed record Notice(string Title, string Body, bool GetTeams);

    /// <summary>The notification for these missing required tools and the Teams app's probe; null when none is missing.</summary>
    public static Notice? AtStart(IReadOnlyList<Tool> tools, bool? teamsApp)
    {
        if (tools.Count == 0) return null;
        var teams = TeamsApp.Missing(teamsApp);
        var names = tools.Select(t => t.Name).Concat(teams ? [TeamsApp.Name] : []).ToList();
        var title = names.Count == 1 ? $"{names[0]} isn't installed" : $"{And(names)} aren't installed";
        var says = tools.Select(t => $"{t.Name} ({t.Command}): {t.Why}").Concat(teams ? [$"{TeamsApp.Name}: {TeamsApp.Why}"] : []);
        // With Teams in the list, Install names what it installs: Teams comes from Get Teams.
        var install = teams ? And(tools.Select(t => t.Name).ToList()) : tools.Count == 1 ? "it" : "them";
        return new(title, string.Join("; ", says) + $". Install {install} now? Crew restarts when it's done.", teams);
    }

    /// <summary>"A", "A and B", "A, B and C".</summary>
    private static string And(IReadOnlyList<string> names) =>
        names.Count <= 1 ? string.Concat(names) : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];
}
