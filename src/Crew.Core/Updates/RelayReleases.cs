using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Crew.Core.Updates;

/// <summary>
/// Relay's updates: it has no updater of its own, so Crew's Update installs its latest GitHub release too, with Relay's
/// own installer (install.ps1 at that release, which checks the download and keeps config, keys and providers). Only
/// where Relay already runs.
/// </summary>
public sealed class RelayReleases(HttpClient http)
{
    public const string Repo = "arafeh94/relay";

    /// <summary>The tag to install ("v0.3.0") when a newer release than the running Relay is out; else null.</summary>
    /// <param name="relay">Where Relay answers on this PC (its /health says the version).</param>
    public async Task<string?> NewerAsync(Uri relay, CancellationToken ct)
    {
        if (InstalledOf(await http.GetStringAsync(new Uri(relay, "/health"), ct)) is not { } installed) return null;
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases/latest");
        req.Headers.UserAgent.Add(new ProductInfoHeaderValue("Crew-update-check", "1"));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var res = await http.SendAsync(req, ct);
        return res.IsSuccessStatusCode ? Newer(await res.Content.ReadAsStringAsync(ct), installed) : null;
    }

    /// <summary>The version in Relay's /health answer, or null when it isn't Relay's.</summary>
    public static Version? InstalledOf(string health)
    {
        try
        {
            var root = JsonNode.Parse(health);
            return (string?)root?["name"] == "relay" && Version.TryParse((string?)root["version"], out var v) ? v : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>The release's tag when it is a version newer than <paramref name="installed"/>; else null.</summary>
    public static string? Newer(string release, Version installed)
    {
        try
        {
            var tag = (string?)JsonNode.Parse(release)?["tag_name"] ?? "";
            return Regex.IsMatch(tag, @"^v\d{1,5}\.\d{1,5}\.\d{1,5}\z") && Version.Parse(tag[1..]) > installed ? tag : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>
    /// The script that updates Relay, outside Crew (a one-time task): the same runtime as now, and neither the login
    /// entry nor the Claude Code entry when the user has none. It writes "ok", or "failed" and why, to
    /// <paramref name="resultPath"/>, and deletes itself when done.
    /// </summary>
    public static string Script(string tag, string resultPath, string taskName)
    {
        static string Q(string v) => "'" + v.Replace("'", "''") + "'";
        return """
            # Written by Crew for its Update button: installs Relay's new release with Relay's own installer.
            $ErrorActionPreference = 'Stop'
            try {
                [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
                $with = @{ Version = @TAG; Runtime = 'rust' }
                $cmd = Join-Path $env:LOCALAPPDATA 'Relay\bin\relay.cmd'
                if ((Test-Path -LiteralPath $cmd) -and (Get-Content -LiteralPath $cmd -Raw) -match 'relay\.js') { $with.Runtime = 'node' }
                if (-not (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name Relay -ErrorAction SilentlyContinue)) { $with.NoAutostart = $true }
                if (-not (Test-Path -LiteralPath (Join-Path $env:USERPROFILE '.claude\skills\relay-provider'))) { $with.NoClaude = $true }
                $installer = Invoke-RestMethod ('https://raw.githubusercontent.com/@REPO/' + @TAG + '/install.ps1') -UseBasicParsing
                & ([scriptblock]::Create($installer)) @with
                [System.IO.File]::WriteAllText(@RESULT, "ok`n" + @TAG)
            } catch {
                [System.IO.File]::WriteAllText(@RESULT, "failed`n$($_.Exception.Message)")
            } finally {
                schtasks /delete /tn @TASK /f *> $null
                Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue
            }
            """.Replace("@TAG", Q(tag)).Replace("@REPO", Repo).Replace("@RESULT", Q(resultPath)).Replace("@TASK", Q(taskName));
    }
}
