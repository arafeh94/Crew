using System.Diagnostics;
using Crew.Core.Git;
using Crew.Core.Updates;

namespace Crew.App.Services;

/// <summary>
/// Updates from git, on a click: looks for new commits on origin/main at start and every few hours (git fetch only),
/// notifies once per new commit, and Update (the notification's button, or Settings → General) runs build\update.ps1:
/// pull, build\package.ps1 -Install, start Crew again.
/// </summary>
public static class Updates
{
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

    /// <summary>The last check's answer (null before the first one).</summary>
    public static UpdateStatus? Status { get; private set; }

    /// <summary>Why the last check failed (offline, folder gone), or null.</summary>
    public static string? Error { get; private set; }

    /// <summary>Raised after each check, on a background thread.</summary>
    public static event Action? Changed;

    public static void Start()
    {
        ReportLastRun();
        if (Source is null) { Log.Write("updates: no source.json, so no update checks (install with build\\package.ps1 -Install)"); return; }
        _timer = new Timer(_ => _ = CheckAsync(notify: true), null, TimeSpan.FromMinutes(1), Every);
    }

    /// <param name="notify">Show the Windows notification when there is a new commit to install.</param>
    public static async Task CheckAsync(bool notify = false)
    {
        if (Source is not { } source) return;
        await Gate.WaitAsync();
        try
        {
            Status = await Checker.CheckAsync(source, CancellationToken.None);
            Error = null;
            if (notify && Status.Ready && Seen() != Status.Latest)
            {
                File.WriteAllText(SeenPath, Status.Latest);
                Toasts.ShowUpdate(Status.Behind, Status.Subject);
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
        if (Source is not { } source) return "Crew wasn't installed with build\\package.ps1 -Install, so it can't update itself.";
        if (Status?.Blocker is { } why) return why;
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
        App.Quit();
        return null;
    }

    private static void Schtasks(params string[] args)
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
