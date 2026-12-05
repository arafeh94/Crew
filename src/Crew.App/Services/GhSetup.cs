using System.Diagnostics;

namespace Crew.App.Services;

/// <summary>
/// GitHub's CLI (gh): pull requests, merging and reviews go through it. When it's missing Crew says so once a run, in a
/// notification with an Install button: a Terminal tab installs it (winget), signs in (gh auth login), and Crew
/// restarts so it finds gh on the new PATH.
/// </summary>
public static class GhSetup
{
    private const string Script = """
        $ErrorActionPreference = 'Continue'
        Write-Host 'Installing GitHub CLI (gh)...' -ForegroundColor Cyan
        winget install --id GitHub.cli -e --accept-source-agreements --accept-package-agreements
        $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
        if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { Write-Host 'gh was not installed.' -ForegroundColor Red; exit 1 }
        gh auth status 2>$null
        if ($LASTEXITCODE -ne 0) { Write-Host 'Sign in to GitHub:' -ForegroundColor Cyan; gh auth login }
        Write-Host 'Done. Restarting Crew...' -ForegroundColor Green
        Start-Sleep -Seconds 2
        exit 0
        """;

    public static bool Installed => ClaudeLauncher.Resolve("gh") is not null;

    /// <summary>At start: when gh is missing, the notification with the Install button.</summary>
    public static void CheckAtStart() => _ = Task.Run(() =>
    {
        if (!Installed) Toasts.ShowGhMissing();
    });

    /// <summary>Installs gh in a Terminal tab; when it ends well, Crew restarts. Returns why it couldn't start, or null.</summary>
    public static string? Install()
    {
        var restarted = false;
        return Terminals.Open("Install GitHub CLI", () =>
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
            {
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            };
            foreach (var a in new[] { "-NoLogo", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", Script }) psi.ArgumentList.Add(a);
            return psi;
        }, ended: code =>
        {
            if (code != 0 || restarted) return; // failed: the tab stays open with what went wrong (Run again)
            restarted = true;
            App.RunOnUi(App.Restart);
        });
    }
}
