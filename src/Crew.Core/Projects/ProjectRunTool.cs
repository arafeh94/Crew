using Crew.Core.Settings;

namespace Crew.Core.Projects;

/// <summary>
/// The MCP tool project_run: one project's run settings (Project settings → Run), read with what Crew found in the
/// project, and set by an agent helping the developer set them up. Only the fields given change.
/// </summary>
public sealed record ProjectRunCall(string Action, string Repo, string? RunCommand = null, string? RunsIn = null, string? Browser = null,
    string? Address = null, string? TestCommand = null)
{
    public const string Browsers = "auto, crew, system, off";

    /// <summary>What Crew finds in the project: ▶'s guess and the tests' guess.</summary>
    public sealed record Found(RunGuess? Run, string Test);

    /// <summary>The settings as the agent reads them, with what Crew found (what an empty field falls back to).</summary>
    public static object Describe(string repo, ProjectSettings s, Found found) => new
    {
        project = repo,
        run = new
        {
            command = s.RunCommand,
            runs_in = s.RunProgram.Length == 0 ? "terminal" : s.RunProgram,
            browser = BrowserName(s.RunBrowser),
            address = s.RunAddress,
            found = found.Run is { } g ? new { command = g.Command, framework = g.Framework, web = g.Web, page = g.Page } : null,
        },
        tests = new { command = s.TestCommand, found = found.Test },
        notes = "Empty run.command or tests.command: Crew uses what it found. runs_in: terminal, powershell, or an agent " +
            "(the command is then its first message). browser: " + Browsers + " (auto: Crew's browser for a web app). address: what the " +
            "browser opens (empty: the first local address the run prints).",
    };

    /// <summary>Sets the fields given; an error for the agent, or null. Nothing changes when one is wrong.</summary>
    public static string? Apply(ProjectSettings s, ProjectRunCall call, IReadOnlyCollection<string> programs)
    {
        string? program = null, browser = null;
        if (call.RunsIn is { } r && (program = ProgramOf(r, programs)) is null) return $"runs_in: {r} isn't one of {string.Join(", ", programs)}.";
        if (call.Browser is { } b && (browser = BrowserOf(b)) is null) return $"browser: {b} isn't one of {Browsers}.";
        if (call.RunCommand is { } run) s.RunCommand = run.Trim();
        if (program is not null) s.RunProgram = program == "terminal" ? "" : program;
        if (browser is not null) s.RunBrowser = browser;
        if (call.Address is { } address) s.RunAddress = address.Trim();
        if (call.TestCommand is { } test) s.TestCommand = test.Trim();
        return null;
    }

    private static string? ProgramOf(string? name, IReadOnlyCollection<string> programs)
    {
        var n = string.IsNullOrWhiteSpace(name) ? "terminal" : name.Trim().ToLowerInvariant();
        return programs.FirstOrDefault(p => p.Equals(n, StringComparison.OrdinalIgnoreCase));
    }

    private static string BrowserName(string stored) => stored switch
    {
        ProjectSettings.On => "crew",
        ProjectSettings.System => "system",
        ProjectSettings.Off => "off",
        _ => "auto",
    };

    private static string? BrowserOf(string name) => name.Trim().ToLowerInvariant() switch
    {
        "auto" or "" => "",
        "crew" or "on" => ProjectSettings.On,
        "system" => ProjectSettings.System,
        "off" or "none" => ProjectSettings.Off,
        _ => null,
    };
}
