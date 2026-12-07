using System.Diagnostics;

namespace Crew.App.Services;

/// <summary>
/// The command-line tools Crew can't do without: Claude Code (claude), the coding agent Crew starts, and GitHub's CLI
/// (gh) for pull requests, merging and reviews. When any is missing Crew says so once a run, in one notification with
/// an Install button: one Terminal tab installs every missing tool and signs in to each, then Crew restarts so it finds
/// them on the new PATH. One tab for all of them, because the restart would end a second install still running.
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

    /// <summary>At start: when a tool is missing, the notification with the Install button.</summary>
    public static void CheckAtStart() => _ = Task.Run(() =>
    {
        if (Missing() is { Count: > 0 } missing) Toasts.ShowMissingTools(missing);
    });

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
