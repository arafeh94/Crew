namespace Crew.Core.Updates;

/// <summary>
/// What Crew does once WinUI has stopped laying out its windows. After "Layout cycle detected" WinUI never lays out or
/// draws a window of the UI thread again, even with the exception handled: the window freezes on its last frame and is
/// black when shown again (only a WebView2 in it, the diff's lines, still paints), and a new window is black too. Only a
/// new process draws, so Crew restarts itself. It asks first (a Windows notification: nothing in a window can show any
/// more) while terminals run, since a restart ends them, and when it already restarted for this a short while ago, so a
/// cycle at every start can't restart it over and over.
/// </summary>
public sealed class LayoutRecovery(string folder)
{
    /// <summary>WinUI's E_LAYOUTCYCLE: the HResult of its LayoutCycleException.</summary>
    public const int LayoutCycle = unchecked((int)0x802B0014);

    /// <summary>A stop this soon after the last restart for one asks instead of restarting again.</summary>
    public static readonly TimeSpan Gap = TimeSpan.FromMinutes(10);

    public enum Step { Restart, Ask }

    /// <summary>Restart by itself, unless terminals run or it restarted for this less than <see cref="Gap"/> ago.</summary>
    public static Step Decide(int runningTerminals, DateTimeOffset? lastRestart, DateTimeOffset now) =>
        runningTerminals == 0 && (lastRestart is not { } last || now - last >= Gap || now < last) ? Step.Restart : Step.Ask;

    private const string Notice = "notice";

    private string FilePath => Path.Combine(folder, "layout-restart.txt");

    /// <summary>When Crew last restarted itself for this; null when it never did (or the note can't be read).</summary>
    public DateTimeOffset? LastRestart => Read() is { } lines && lines.Length > 0
        && DateTimeOffset.TryParse(lines[0], null, System.Globalization.DateTimeStyles.RoundtripKind, out var at) ? at : null;

    /// <summary>Notes a restart about to happen; the next start says why, once (<see cref="TakeNotice"/>).</summary>
    public void Restarting(DateTimeOffset now)
    {
        try { File.WriteAllLines(FilePath, [now.ToString("O"), Notice]); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>True once after Crew restarted itself for this, so the new Crew can say why its window went and came back.</summary>
    public bool TakeNotice()
    {
        if (Read() is not { Length: > 1 } lines || lines[1] != Notice) return false;
        try { File.WriteAllLines(FilePath, [lines[0]]); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return true;
    }

    private string[]? Read()
    {
        try { return File.Exists(FilePath) ? File.ReadAllLines(FilePath) : null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }
}
