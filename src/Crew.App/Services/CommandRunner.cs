using System.Diagnostics;
using System.IO;
using Crew.Core.Settings;

namespace Crew.App.Services;

/// <summary>
/// Runs a saved project command (Settings → Projects → Commands): through an agent, or in a terminal window that
/// opens in the project folder and stays open so the output can be read.
/// </summary>
public static class CommandRunner
{
    /// <summary>The programs a command can run with: the agents, then the shells. The id is what Settings saves.</summary>
    public static IReadOnlyList<(string Id, string Label)> Programs =>
        [.. ClaudeLauncher.Providers, ("terminal", "Terminal (cmd)"), ("powershell", "PowerShell")];

    public static string Label(string program) => Programs.FirstOrDefault(p => p.Id == program).Label ?? program;

    public static bool IsAgent(string program) => ClaudeLauncher.Providers.Any(p => p.Id == program);

    /// <summary>Runs it. Returns an error, or null.</summary>
    /// <param name="terminal">Its terminal's id, when picked beforehand (to open it in the bottom panel).</param>
    /// <param name="env">Variables added to a terminal command's environment (a run configuration's .env files).</param>
    /// <param name="show">Goes to its tab (false: what the person looks at stays).</param>
    public static string? Run(ProjectCommand c, CrewSettings s, string? terminal = null, IReadOnlyDictionary<string, string>? env = null, bool show = true)
    {
        if (!c.Runnable) return "The command is empty. Fill it in Settings → Projects → Commands.";
        if (!Directory.Exists(c.Project)) return $"The folder {c.Project} doesn't exist. Fix it in Settings → Projects.";
        var title = string.IsNullOrWhiteSpace(c.Title) ? c.Command : c.Title;
        if (IsAgent(c.Program))
            // The runner set for the default agent applies when the command uses that same agent.
            return ClaudeLauncher.RunCommand(c.Program, c.Program == s.AgentProvider ? s.AgentRunner : null, c.Project, title, c.Command, terminal, show);
        try
        {
            var start = c.Program == "powershell"
                ? new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
                : new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"));
            start.WorkingDirectory = c.Project;
            start.UseShellExecute = false; // a console program started from a window app gets its own window
            start.CreateNoWindow = false;
            if (c.Program == "powershell")
                foreach (var a in new[] { "-NoLogo", "-Command", c.Command }) start.ArgumentList.Add(a);
            else start.Arguments = "/c " + c.Command; // cmd reads the rest of the line; the tab stays when it ends
            foreach (var (k, v) in env ?? new Dictionary<string, string>()) start.Environment[k] = v;
            return Terminals.Open(title, () => start, id: terminal, show: show) is { } error ? $"Couldn't run {title}: {error}" : null;
        }
        catch (Exception ex) { return $"Couldn't run {title}: {ex.Message}"; }
    }

    /// <summary>What "{" offers in a command: the branch picker, and the pull request's values when it's a merge method.</summary>
    public static IReadOnlyList<(string, string)> Placeholders(bool merge) =>
    [
        ("branch", "a base branch, picked when it runs"),
        ("branch:Target", "the same, asked as Target (rename after the colon)"),
        .. merge
            ?
            [
                ("pr", "the pull request's number"),
                ("title", "its title"),
                ("head", "its branch"),
                ("base", "the branch it merges into"),
                ("repo", "owner/name on GitHub"),
                ("url", "its GitHub link"),
                ("issue", "the Jira key in its title or branch"),
            ]
            : Array.Empty<(string, string)>(),
    ];
}
