namespace Crew.Core.AppChanges;

/// <summary>
/// Restart on a change: a PowerShell script, run as a one-time scheduled task (as build\update.ps1 is), that installs
/// Crew from the change's clone with build\package.ps1 -Install -NoTests and starts it again. Installing closes Crew.
/// </summary>
public static class AppChangeInstall
{
    public const string TaskName = "Crew app change";

    /// <param name="clone">The change's clone, holding the agent's tested and built change.</param>
    /// <param name="source">The user's own clone, Crew was installed from: its signing thumbprint is copied over, and its
    /// source.json is put back after the install, so Crew's updates keep following the user's clone.</param>
    /// <param name="sourceJson">Crew's LocalState\source.json.</param>
    /// <param name="result">Where the script writes "ok", or "failed" and the reason on the next line.</param>
    public static string Script(string clone, string source, string sourceJson, string result) => $$"""
        # Installs Crew from a Self heal or Idea! clone, then starts Crew again. Written and started by Crew's Restart.
        $ErrorActionPreference = 'Stop'
        $Host.UI.RawUI.WindowTitle = 'Installing the new Crew'
        $clone = {{Q(clone)}}
        $source = {{Q(source)}}
        $sourceJson = {{Q(sourceJson)}}
        $result = {{Q(result)}}
        $pfn = (Get-AppxPackage Crew).PackageFamilyName
        $kept = if (Test-Path $sourceJson) { [System.IO.File]::ReadAllText($sourceJson) } else { $null }
        $ok = $false
        try {
            Write-Host "== Installing Crew from $clone"
            Copy-Item (Join-Path $source 'build\crew.thumbprint') (Join-Path $clone 'build\crew.thumbprint') -Force
            & (Join-Path $clone 'build\package.ps1') -Install -NoTests
            $ok = $true
            [System.IO.File]::WriteAllText($result, "ok`n")
        } catch {
            Write-Host $_ -ForegroundColor Red
            [System.IO.File]::WriteAllText($result, "failed`n$($_.Exception.Message)")
        } finally {
            if ($null -ne $kept) { [System.IO.File]::WriteAllText($sourceJson, $kept) }
            schtasks /delete /tn '{{TaskName}}' /f *> $null
        }
        if (-not (Get-Process Crew.App -ErrorAction SilentlyContinue)) { Start-Process "shell:AppsFolder\$pfn!App" }
        if (-not $ok) { Read-Host 'The new Crew was not installed. Press Enter to close' }
        """;

    /// <summary>The script's result file: (true, null) installed, (false, reason) failed, null not written yet.</summary>
    public static (bool Ok, string? Error)? Read(string result)
    {
        try
        {
            if (!File.Exists(result)) return null;
            var lines = File.ReadAllText(result).Split('\n', 2);
            var head = lines[0].Trim();
            if (head == "ok") return (true, null);
            if (head == "failed") return (false, lines.Length > 1 && lines[1].Trim().Length > 0 ? lines[1].Trim() : "the install failed");
            return null;
        }
        catch (IOException) { return null; }
    }

    private static string Q(string v) => "'" + v.Replace("'", "''") + "'";
}
