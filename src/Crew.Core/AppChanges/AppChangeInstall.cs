namespace Crew.Core.AppChanges;

/// <summary>
/// Restart on a change: a PowerShell script, run as a one-time scheduled task (as build\update.ps1 is), that installs
/// Crew from the change's clone with build\package.ps1 -Install -NoTests and starts it again. Installing closes Crew.
/// </summary>
public static class AppChangeInstall
{
    public const string TaskName = "Crew app change";

    /// <param name="clone">The change's clone, holding the agent's tested and built change.</param>
    /// <param name="source">The user's own clone, when Crew was installed from one: its signing thumbprint is used, and
    /// its source.json is put back after the install, so Crew's updates keep following that clone. Null for a release
    /// install: the clone's build\make-cert.ps1 makes (or reuses) a signing certificate on this PC, Windows asks once to
    /// trust it, and source.json is removed after the install, so updates keep coming from the releases.</param>
    /// <param name="sourceJson">Crew's LocalState\source.json.</param>
    /// <param name="result">Where the script writes "ok", or "failed" and the reason on the next line.</param>
    public static string Script(string clone, string? source, string sourceJson, string result) => $$"""
        # Installs Crew from a Self heal or Idea! clone, then starts Crew again. Written and started by Crew's Restart.
        # The build is signed on this PC with a CN=Crew certificate (the release's subject too), so it installs over
        # the Crew that runs now, a release or a build, and keeps its settings.
        $ErrorActionPreference = 'Stop'
        $Host.UI.RawUI.WindowTitle = 'Installing the new Crew'
        $clone = {{Q(clone)}}
        $source = {{(source is null ? "$null" : Q(source))}}
        $sourceJson = {{Q(sourceJson)}}
        $result = {{Q(result)}}
        $pfn = (Get-AppxPackage Crew).PackageFamilyName
        $kept = if (Test-Path $sourceJson) { [System.IO.File]::ReadAllText($sourceJson) } else { $null }
        $ok = $false
        try {
            Write-Host "== Installing Crew from $clone"
            $thumbFile = Join-Path $clone 'build\crew.thumbprint'
            $fromSource = if ($source) { Join-Path $source 'build\crew.thumbprint' } else { $null }
            if ($fromSource -and (Test-Path $fromSource)) { Copy-Item $fromSource $thumbFile -Force }
            else { & (Join-Path $clone 'build\make-cert.ps1') }
            $thumb = ([System.IO.File]::ReadAllText($thumbFile)).Trim()
            if (-not (Get-ChildItem Cert:\LocalMachine\TrustedPeople | Where-Object Thumbprint -eq $thumb)) {
                Write-Host '== Trusting the signing certificate: Windows asks for permission, once'
                $cer = Join-Path $clone 'build\crew.cer'
                Export-Certificate -Cert "Cert:\CurrentUser\My\$thumb" -FilePath $cer | Out-Null
                $trust = "Import-Certificate -FilePath '" + $cer.Replace("'", "''") + "' -CertStoreLocation Cert:\LocalMachine\TrustedPeople -ErrorAction Stop | Out-Null"
                $encoded = [Convert]::ToBase64String([System.Text.Encoding]::Unicode.GetBytes($trust))
                try { Start-Process powershell.exe -Verb RunAs -Wait -ArgumentList '-NoProfile', '-EncodedCommand', $encoded }
                catch { throw "Windows wasn't allowed to trust the signing certificate, so it can't install the new Crew." }
                if (-not (Get-ChildItem Cert:\LocalMachine\TrustedPeople | Where-Object Thumbprint -eq $thumb)) {
                    throw "The signing certificate isn't trusted, so Windows can't install the new Crew."
                }
            }
            & (Join-Path $clone 'build\package.ps1') -Install -NoTests
            $ok = $true
            [System.IO.File]::WriteAllText($result, "ok`n")
        } catch {
            Write-Host $_ -ForegroundColor Red
            [System.IO.File]::WriteAllText($result, "failed`n$($_.Exception.Message)")
        } finally {
            # package.ps1 points source.json at this clone: put back what was there (nothing, for a release install).
            if ($null -ne $kept) { [System.IO.File]::WriteAllText($sourceJson, $kept) }
            elseif (Test-Path $sourceJson) { Remove-Item $sourceJson -Force }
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
