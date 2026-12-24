using System.Diagnostics;
using Crew.Core.Git;
using Crew.Core.Updates;

namespace Crew.App.Services;

/// <summary>
/// Updates, on a click. Looks at start and every few hours, notifies once per new version, and Update (the
/// notification's button, or Settings → General) installs it:
/// - installed from a clone (build\package.ps1 -Install wrote source.json): new commits on origin/main (git fetch only);
///   Update runs build\update.ps1: take GitHub's main whatever the clone holds (its own work is kept aside),
///   package.ps1 -Install, start Crew again.
/// - installed from a GitHub release (no source.json): the latest release; Update downloads its MSIX, checks it
///   against its SHA-256 and installs it, then starts Crew again.
/// Relay has no updater of its own: when it has a newer release, Update installs that too (<see cref="RelayReleases"/>), in
/// its own task beside Crew's. When only Relay is behind, Crew stays open.
/// </summary>
public static class Updates
{
    /// <summary>The Update buttons' icon (header and Settings → General): a download, not circling arrows like Refresh.</summary>
    public const string Glyph = "";

    private static readonly TimeSpan Every = TimeSpan.FromHours(3);
    private const string TaskName = "Crew update";
    private static readonly UpdateChecker Checker = new(new ProcessGitRunner());
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Timer? _timer;

    private static string SourcePath => Path.Combine(Paths.LocalState, "source.json");
    private static string SeenPath => Path.Combine(Paths.LocalState, "update-seen.txt");
    /// <summary>build\update.ps1 writes "ok", or "failed" and the reason on the next line.</summary>
    private static string ResultPath => Path.Combine(Paths.LocalState, "update-result.txt");

    /// <summary>The clone Crew was installed from; null when it wasn't installed with build\package.ps1 -Install.</summary>
    public static UpdateSource? Source => UpdateSource.Load(SourcePath);

    /// <summary>Installed from a GitHub release: no clone to pull, so updates come from the releases.</summary>
    public static bool FromRelease => Source is null && Installed is not null;

    private static Version? Installed => App.Version() is { } v && Version.TryParse(v, out var x) ? x : null;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private static readonly ReleaseChecker Releases = new(Http);
    private static Release? _release;

    private const string RelayTask = "Crew relay update";
    private static readonly RelayReleases Relays = new(Http);
    private static string RelayScriptPath => Path.Combine(Paths.LocalState, "update-relay.ps1");
    private static string RelayResultPath => Path.Combine(Paths.LocalState, "update-relay-result.txt");

    /// <summary>The last check's answer (null before the first one).</summary>
    public static UpdateStatus? Status { get; private set; }

    /// <summary>Why the last check failed (offline, folder gone), or null.</summary>
    public static string? Error { get; private set; }

    /// <summary>Raised after each check, on a background thread.</summary>
    public static event Action? Changed;

    /// <summary>Update was asked for while terminals ran: it starts by itself when the last one finishes.</summary>
    public static bool WaitingForTerminals { get; private set; }

    public static void Start()
    {
        ReportLastRun();
        _ = ReportRelayAsync();
        Terminals.AllDone += () =>
        {
            if (!WaitingForTerminals) return;
            WaitingForTerminals = false;
            App.RunOnUi(() => { if (Run() is { } why) Toasts.ShowText("Couldn't update Crew", why); });
        };
        if (Source is null && !FromRelease) { Log.Write("updates: not installed from a clone or a release, so no update checks"); return; }
        _timer = new Timer(_ => _ = CheckAsync(notify: true), null, TimeSpan.FromMinutes(1), Every);
    }

    /// <param name="notify">Show the Windows notification when there is a new commit to install.</param>
    public static async Task CheckAsync(bool notify = false)
    {
        if (Source is null && !FromRelease) return;
        await Gate.WaitAsync();
        try
        {
            if (Source is { } clone) Status = await Checker.CheckAsync(clone, CancellationToken.None);
            else
            {
                _release = await Releases.LatestAsync(CancellationToken.None);
                Status = ReleaseChecker.StatusOf(_release, Installed!);
            }
            Error = null;
            Status = Status with { Relay = await NewerRelayAsync() };
            var news = Status.Relay is { } relay ? $"{Status.Latest} relay {relay}" : Status.Latest;
            if (notify && Status.Ready && Seen() != news)
            {
                File.WriteAllText(SeenPath, news);
                Toasts.ShowUpdate(Status);
            }
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            Log.Write("updates: " + ex.Message);
        }
        finally { Gate.Release(); }
        Changed?.Invoke();
    }

    /// <summary>Relay's newer release, or null; Relay not running or GitHub not answering costs only this.</summary>
    private static async Task<string?> NewerRelayAsync()
    {
        if (File.Exists(RelayScriptPath)) return null; // being installed
        try { return await Relays.NewerAsync(Crew.Core.Ai.RelayClient.DefaultEndpoint, CancellationToken.None); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Log.Write("updates: relay: " + ex.Message);
            return null;
        }
    }

    /// <summary>Starts Relay's update in a task of its own, when it has one. A failure to start doesn't hold Crew's back.</summary>
    private static string? StartRelay()
    {
        if (Status?.Relay is not { } tag) return null;
        try
        {
            File.Delete(RelayResultPath);
            File.WriteAllText(RelayScriptPath, RelayReleases.Script(tag, RelayResultPath, RelayTask));
            Schtasks("/create", "/tn", RelayTask, "/sc", "once", "/st", "00:00", "/f",
                "/tr", $"powershell.exe -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"{RelayScriptPath}\"");
            Schtasks("/run", "/tn", RelayTask);
            Log.Write("updates: installing Relay " + tag);
            return null;
        }
        catch (Exception ex)
        {
            Log.Write("updates: relay: " + ex.Message);
            try { File.Delete(RelayScriptPath); } catch (IOException) { }
            return "Couldn't start Relay's update: " + ex.Message;
        }
    }

    /// <summary>Says how Relay's update went, once: its script deletes itself when it's done.</summary>
    private static async Task ReportRelayAsync()
    {
        try
        {
            for (var i = 0; i < 120 && File.Exists(RelayScriptPath); i++) await Task.Delay(TimeSpan.FromSeconds(5));
            if (File.Exists(RelayScriptPath)) File.Delete(RelayScriptPath); // stopped halfway (the PC turned off): offered again
            if (!File.Exists(RelayResultPath)) return;
            var lines = File.ReadAllLines(RelayResultPath);
            File.Delete(RelayResultPath);
            if (lines.FirstOrDefault()?.Trim() == "ok") Toasts.ShowText("Relay updated", $"Now on {lines.ElementAtOrDefault(1)?.Trim()}.");
            else Toasts.ShowText("Relay wasn't updated", string.Join(" ", lines.Skip(1)).Trim() is { Length: > 0 } m ? m : "The update stopped.", opensSettings: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write("updates: relay result: " + ex.Message); }
    }

    private static string? Seen()
    {
        try { return File.Exists(SeenPath) ? File.ReadAllText(SeenPath).Trim() : null; }
        catch (IOException) { return null; }
    }

    /// <summary>
    /// Starts build\update.ps1 and quits. It runs as a one-time scheduled task, outside Crew's package: installing the
    /// new version closes Crew and can close what Crew started. Returns why it can't start, or null.
    /// </summary>
    public static string? Run()
    {
        // Only Relay is behind: Crew stays open.
        if (Status is { Behind: 0, Relay: not null } only)
        {
            if (StartRelay() is { } relayWhy) return relayWhy;
            Status = only with { Relay = null };
            Changed?.Invoke();
            _ = ReportRelayAsync();
            return null;
        }
        // Updating restarts Crew, which would end what runs in its terminals: wait for them.
        if (Terminals.RunningCount is var running and > 0)
        {
            WaitingForTerminals = true;
            Changed?.Invoke();
            return running == 1 ? "Crew updates when the running terminal finishes." : $"Crew updates when the {running} running terminals finish.";
        }
        WaitingForTerminals = false;
        if (FromRelease) return RunRelease();
        if (Source is not { } source) return "Crew wasn't installed with build\\package.ps1 -Install, so it can't update itself.";
        var script = Path.Combine(source.Repo, "build", "update.ps1");
        if (!File.Exists(script)) return $"{script} is missing.";
        try
        {
            Schtasks("/create", "/tn", TaskName, "/sc", "once", "/st", "00:00", "/f",
                "/tr", $"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{script}\"");
            Schtasks("/run", "/tn", TaskName);
        }
        catch (Exception ex) { return "Couldn't start the update: " + ex.Message; }
        Log.Write("updates: started " + script);
        StartRelay();
        App.Quit();
        return null;
    }

    /// <summary>
    /// A release install's Update: writes update-release.ps1 (download, check the SHA-256, Add-AppxPackage, start
    /// Crew) into LocalState and runs it as a one-time task, as build\update.ps1 is run. Returns why it can't, or null.
    /// </summary>
    private static string? RunRelease()
    {
        if (_release is not { } r || Status is not { Behind: > 0 }) return "There's no newer Crew release to install.";
        var script = Path.Combine(Paths.LocalState, "update-release.ps1");
        string Q(string v) => "'" + v.Replace("'", "''") + "'";
        try
        {
            File.WriteAllText(script, ReleaseScript
                .Replace("@MSIX", Q(r.MsixUrl)).Replace("@SHA", Q(r.ShaUrl)).Replace("@RESULT", Q(ResultPath))
                .Replace("@PFN", Q(Windows.ApplicationModel.Package.Current.Id.FamilyName)).Replace("@TASK", Q(TaskName)));
            Schtasks("/create", "/tn", TaskName, "/sc", "once", "/st", "00:00", "/f",
                "/tr", $"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{script}\"");
            Schtasks("/run", "/tn", TaskName);
        }
        catch (Exception ex) { return "Couldn't start the update: " + ex.Message; }
        Log.Write($"updates: installing release {r.Tag}");
        StartRelay();
        App.Quit();
        return null;
    }

    private const string ReleaseScript = """
        # Written by Crew for its Update button (a release install): downloads the new MSIX, checks it, installs it.
        $ErrorActionPreference = 'Stop'
        $Host.UI.RawUI.WindowTitle = 'Updating Crew'
        $dir = Join-Path $env:TEMP 'crew-update'
        $ok = $false
        try {
            New-Item -ItemType Directory -Force $dir | Out-Null
            Write-Host '== Downloading Crew'
            $msix = Join-Path $dir 'Crew.msix'; $sha = "$msix.sha256"
            Invoke-WebRequest @MSIX -OutFile $msix -UseBasicParsing
            Invoke-WebRequest @SHA -OutFile $sha -UseBasicParsing
            $want = ((Get-Content $sha -Raw).Trim() -split '\s+')[0]
            if ((Get-FileHash $msix -Algorithm SHA256).Hash -ne $want) { throw 'The download is damaged (its checksum does not match).' }
            Write-Host '== Installing'
            Add-AppxPackage -Path $msix -ForceApplicationShutdown
            $ok = $true
            [System.IO.File]::WriteAllText(@RESULT, "ok`n")
        } catch {
            Write-Host $_ -ForegroundColor Red
            [System.IO.File]::WriteAllText(@RESULT, "failed`n$($_.Exception.Message)")
        } finally {
            schtasks /delete /tn @TASK /f *> $null
            Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
        }
        Start-Process ('shell:AppsFolder\' + @PFN + '!App')
        if (-not $ok) { Read-Host 'Crew was not updated. Press Enter to close' }
        """;

    /// <summary>Runs schtasks.exe (a one-time task outside Crew's package: also Fix issue's Restart).</summary>
    internal static void Schtasks(params string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("schtasks did not start");
        var err = p.StandardError.ReadToEnd();
        p.StandardOutput.ReadToEnd();
        p.WaitForExit(15000);
        if (p.ExitCode != 0) throw new InvalidOperationException(err.Trim() is { Length: > 0 } e ? e : $"schtasks exited with {p.ExitCode}");
    }

    /// <summary>After build\update.ps1 ran: says how it went, once.</summary>
    private static void ReportLastRun()
    {
        try
        {
            if (!File.Exists(ResultPath)) return;
            var lines = File.ReadAllLines(ResultPath);
            File.Delete(ResultPath);
            if (lines.FirstOrDefault()?.Trim() == "ok")
                Toasts.ShowText("Crew updated", $"Now on version {App.Version() ?? "?"}.");
            else
                Toasts.ShowText("Crew wasn't updated", string.Join(" ", lines.Skip(1)).Trim() is { Length: > 0 } m ? m : "The update stopped. Its window said why.", opensSettings: true);
        }
        catch (IOException ex) { Log.Write("updates: result: " + ex.Message); }
    }
}
