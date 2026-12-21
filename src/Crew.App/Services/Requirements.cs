using System.Diagnostics;
using Crew.Core.Settings;
using Crew.Core.Teams;

namespace Crew.App.Services;

/// <summary>
/// What Crew needs on this PC besides its settings. The command-line tools it can't do without: Claude Code (claude),
/// the coding agent Crew starts, and GitHub's CLI (gh) for pull requests, merging and reviews. When any is missing Crew
/// says so once a run, in one notification with an Install button: one Terminal tab installs every missing tool and
/// signs in to each, then Crew restarts so it finds them on the new PATH. One tab for all of them, because the restart
/// would end a second install still running. Optional: the Microsoft Teams app (<see cref="TeamsAppAsync"/>), for Join
/// and Open in Teams; without it they open on the web. <see cref="MissingTools"/> says what the notification says.
/// </summary>
public static class Requirements
{
    /// <param name="Command">What Crew runs; found the way the agent launcher finds programs.</param>
    /// <param name="Why">What needs it, for the notification.</param>
    /// <param name="Install">The PowerShell that installs it.</param>
    /// <param name="SignIn">The PowerShell that signs in when it isn't signed in yet.</param>
    public sealed record Tool(string Name, string Command, string Why, string Install, string SignIn)
    {
        public bool Installed => ClaudeLauncher.Resolve(Command) is not null;
    }

    public static readonly Tool Claude = new("Claude Code", ClaudeLauncher.DefaultCli,
        "Crew's coding agent runs on it",
        // Its own PowerShell: an exit inside Anthropic's installer would otherwise end the whole tab.
        "powershell -NoProfile -ExecutionPolicy Bypass -Command 'irm https://claude.ai/install.ps1 | iex'",
        "claude auth status *> $null; if ($LASTEXITCODE -ne 0) { Write-Host 'Sign in to Claude:' -ForegroundColor Cyan; claude auth login }");

    public static readonly Tool Gh = new("GitHub CLI", "gh",
        "pull requests, merging and reviews need it",
        "winget install --id GitHub.cli -e --accept-source-agreements --accept-package-agreements",
        "gh auth status 2>$null; if ($LASTEXITCODE -ne 0) { Write-Host 'Sign in to GitHub:' -ForegroundColor Cyan; gh auth login }");

    public static readonly IReadOnlyList<Tool> All = [Claude, Gh];

    public static List<Tool> Missing() => All.Where(t => !t.Installed).ToList();

    /// <summary>
    /// At start, side by side: Windows asked about the Teams app (Join uses the answer), and, when a tool is missing, the
    /// notification with the Install button. Only then does it wait for Windows' answer, at most
    /// <see cref="TeamsWait"/>: Get Teams comes with it when the answer is in by then and says Teams is missing (setup's
    /// Teams step says it anyway).
    /// </summary>
    public static void CheckAtStart()
    {
        var teams = Task.Run(async () =>
        {
            var found = await TeamsAppAsync(recheck: true);
            if (TeamsApp.Missing(found)) Log.Write("requirements: no Teams app (nothing takes msteams: links): Join and Open in Teams open on the web");
            return found;
        });
        _ = Task.Run(async () =>
        {
            var tools = Missing().Select(t => new MissingTools.Tool(t.Name, t.Command, t.Why)).ToList();
            if (tools.Count == 0) return;
            await Task.WhenAny(teams, Task.Delay(TeamsWait));
            if (MissingTools.AtStart(tools, teams.IsCompletedSuccessfully ? teams.Result : null) is { } notice) Toasts.ShowMissingTools(notice);
        });
    }

    /// <summary>How long the missing-tools notification waits for Windows' answer about Teams.</summary>
    private static readonly TimeSpan TeamsWait = TimeSpan.FromMilliseconds(1500);

    private static bool? _teamsApp;
    private static bool _teamsAsked;

    /// <summary>
    /// Whether an app on this PC takes msteams: links (new Teams or classic), as Windows says: true, false, or null when
    /// it couldn't say. Asked without starting anything. Kept, and asked again only with <paramref name="recheck"/>
    /// (the check at start, setup's Teams step each time it shows, its Retry, and Join while the last answer isn't yes:
    /// <see cref="TeamsApp.AskAgain"/>), as Teams can be installed while Crew runs.
    /// </summary>
    public static async Task<bool?> TeamsAppAsync(bool recheck = false)
    {
        if (_teamsAsked && !recheck) return _teamsApp;
        bool? found;
        try
        {
            var support = await Windows.System.Launcher.QueryUriSupportAsync(new Uri("msteams://teams.microsoft.com/"), Windows.System.LaunchQuerySupportType.Uri);
            found = support == Windows.System.LaunchQuerySupportStatus.Available;
        }
        catch (Exception ex)
        {
            Log.Write("requirements: can't tell whether the Teams app is here: " + ex.Message);
            found = null;
        }
        _teamsApp = found;
        _teamsAsked = true;
        return found;
    }

    /// <summary>The last answer of <see cref="TeamsAppAsync"/>, without asking; null before the first.</summary>
    public static bool? TeamsAppKnown => _teamsApp;

    /// <summary>The script that installs these tools, then signs in to each. Exits 1 when one didn't install.</summary>
    private static string Script(IReadOnlyList<Tool> tools)
    {
        var lines = new List<string>
        {
            "$ErrorActionPreference = 'Continue'",
            "$failed = $false",
            "function Update-ToolPath { $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User') + \";$HOME\\.local\\bin;$env:APPDATA\\npm\" }",
        };
        foreach (var t in tools)
        {
            lines.Add($"Write-Host 'Installing {t.Name} ({t.Command})...' -ForegroundColor Cyan");
            lines.Add(t.Install);
            lines.Add("Update-ToolPath");
            lines.Add($"if (Get-Command {t.Command} -ErrorAction SilentlyContinue) {{ {t.SignIn} }} else {{ Write-Host '{t.Name} was not installed.' -ForegroundColor Red; $failed = $true }}");
        }
        lines.Add("if ($failed) { exit 1 }");
        lines.Add("Write-Host 'Done. Restarting Crew...' -ForegroundColor Green");
        lines.Add("Start-Sleep -Seconds 2");
        lines.Add("exit 0");
        return string.Join("\n", lines);
    }

    /// <summary>
    /// Installs the missing tools in a Terminal tab; when it ends well, Crew restarts. Returns why it couldn't start,
    /// or null (also when nothing is missing any more).
    /// </summary>
    public static string? Install()
    {
        var tools = Missing();
        if (tools.Count == 0) return null;
        var restarted = false;
        return Terminals.Open(tools.Count == 1 ? $"Install {tools[0].Name}" : "Install tools", () =>
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
            {
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            };
            foreach (var a in new[] { "-NoLogo", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", Script(tools) }) psi.ArgumentList.Add(a);
            return psi;
        }, ended: code =>
        {
            if (code != 0 || restarted) return; // failed: the tab stays open with what went wrong (Run again)
            restarted = true;
            App.RunOnUi(App.Restart);
        });
    }
}
