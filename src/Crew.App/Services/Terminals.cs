using System.Diagnostics;
using System.Text;
using Crew.Core.Terminal;

namespace Crew.App.Services;

/// <summary>
/// One run in a Terminal tab: a program in a pseudo-console, and what it printed (kept, capped, so a new view (the
/// window rebuilt for a theme) shows it again). It never closes on its own: when the program ends the session stays,
/// says so, and can run again.
/// </summary>
public sealed class TerminalSession
{
    private const int Keep = 2 * 1024 * 1024; // characters of output kept for a new view

    private readonly object _gate = new();
    private readonly StringBuilder _output = new();
    private Func<ProcessStartInfo> _make;
    private PseudoConsole? _pty;
    private Action<string>? _viewer;
    private (int Cols, int Rows) _size = (120, 30);

    /// <summary>Its id: the tab's tag ("term:" + id), and what its agent sends Crew's tools (X-Crew-Terminal).</summary>
    public string Id { get; }
    public string Title { get; }
    public bool Running { get; private set; }
    /// <summary>The folder it started in (its project's, for a run or a command); null before it starts.</summary>
    public string? Folder { get; private set; }
    /// <summary>The last run's exit code, null while running (or when it couldn't start).</summary>
    public int? ExitCode { get; private set; }
    /// <summary>It ended because <see cref="Stop"/> ended it.</summary>
    public bool Stopped { get; private set; }

    /// <summary>Running changed (started, ended). On a background thread.</summary>
    public event Action? Changed;

    /// <summary>
    /// Ask AI's Fix for a run Crew started (a run configuration, the tests): its tab shows Fix beside its name once
    /// it ends with an exit code other than 0, until it runs again. Null: no Fix.
    /// </summary>
    public Action? Fix { get; set; }

    /// <summary>Whether its tab shows Fix: a run of Crew's that failed.</summary>
    public bool ShowsFix => Fix is not null && Failed;

    /// <summary>Its last run ended with an exit code other than 0.</summary>
    public bool Failed => !Running && ExitCode is not (null or 0);

    internal TerminalSession(string title, Func<ProcessStartInfo> make, string? id = null)
    {
        Id = id ?? Terminals.NewId();
        Title = title;
        _make = make;
    }

    /// <summary>
    /// The program's environment when its start info changes Crew's own (a run configuration's .env files, an agent's
    /// variables); null when it doesn't, and the program gets Crew's as before.
    /// </summary>
    private static IEnumerable<KeyValuePair<string, string?>>? ChangedEnvironment(ProcessStartInfo psi)
    {
        var own = Environment.GetEnvironmentVariables();
        var env = psi.Environment;
        var same = env.Count == own.Count && env.All(e => own[e.Key] is string v && v == e.Value);
        return same ? null : env;
    }

    /// <summary>Starts (again). Returns why it couldn't, or null.</summary>
    public string? Start()
    {
        ProcessStartInfo psi;
        string line;
        try
        {
            psi = _make();
            line = psi.ArgumentList.Count > 0 ? CommandLine.Join(psi.FileName, psi.ArgumentList)
                : CommandLine.Quote(psi.FileName) + (string.IsNullOrEmpty(psi.Arguments) ? "" : " " + psi.Arguments);
        }
        catch (Exception ex) { return ex.Message; }
        Folder = string.IsNullOrEmpty(psi.WorkingDirectory) ? Environment.CurrentDirectory : psi.WorkingDirectory;
        PseudoConsole pty;
        try { pty = PseudoConsole.Start(line, string.IsNullOrEmpty(psi.WorkingDirectory) ? Environment.CurrentDirectory : psi.WorkingDirectory, _size.Cols, _size.Rows, ChangedEnvironment(psi)); }
        catch (Exception ex)
        {
            Log.Write($"terminal {Title}: {ex.Message}");
            return $"Couldn't start {Path.GetFileName(psi.FileName)}: {ex.Message}";
        }
        lock (_gate)
        {
            _pty?.Dispose();
            _pty = pty;
            Running = true;
            ExitCode = null;
            Stopped = false;
        }
        pty.Output += Emit;
        pty.Exited += code =>
        {
            lock (_gate)
            {
                if (_pty != pty) return; // an older run
                Running = false;
                ExitCode = code;
            }
            Emit($"\r\n\x1b[0m\x1b[90m[exited with code {code}]\x1b[0m\r\n");
            Changed?.Invoke();
            Crew.Core.Signals.CrewBus.Publish(new Crew.Core.Signals.CrewSignal(Crew.Core.Signals.SignalKinds.TerminalDone,
                $"{Title} finished", code == 0 ? "It finished without errors." : $"It stopped with exit code {code}.", null, ByMe: true, DateTimeOffset.UtcNow));
        };
        pty.Listen();
        Changed?.Invoke();
        return null;
    }

    /// <summary>
    /// Runs it again in the same tab, as <paramref name="make"/> now says: what runs ends first, all of it (its port is
    /// free for the new one), and the tab starts empty. Returns why it couldn't start, or null.
    /// </summary>
    public string? Restart(Func<ProcessStartInfo> make)
    {
        PseudoConsole? old;
        lock (_gate) (old, _pty, _make) = (_pty, null, make);
        if (old is not null) ProcessTree.End(old.ProcessId, old.Dispose, TimeSpan.FromSeconds(3));
        lock (_gate) _output.Clear();
        Emit("\x1bc"); // the tab's screen starts over
        if (Start() is not { } error) return null;
        lock (_gate) Running = false;
        Changed?.Invoke();
        return error;
    }

    /// <summary>A view starts showing this session: everything kept so far, then each new piece (until <see cref="Detach"/>).</summary>
    public string Attach(Action<string> viewer)
    {
        lock (_gate)
        {
            _viewer = viewer;
            return _output.ToString();
        }
    }

    public void Detach(Action<string> viewer)
    {
        lock (_gate) if (_viewer == viewer) _viewer = null;
    }

    private void Emit(string text)
    {
        Action<string>? viewer;
        lock (_gate)
        {
            _output.Append(text);
            if (_output.Length > Keep) _output.Remove(0, _output.Length - Keep * 3 / 4);
            viewer = _viewer;
        }
        viewer?.Invoke(text);
    }

    public void Write(string text) => _pty?.Write(text);

    /// <summary>
    /// The end of its output as plain text (escape sequences taken out), for an agent asking what the terminal shows
    /// when its view can't say (no view yet). A full-screen program's output reads poorly this way; the view is better.
    /// </summary>
    public string Tail(int chars)
    {
        string raw;
        lock (_gate) raw = _output.Length <= chars * 4 ? _output.ToString() : _output.ToString(_output.Length - chars * 4, chars * 4);
        var plain = System.Text.RegularExpressions.Regex.Replace(raw, @"\x1B(\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(\x07|\x1B\\)|[@-Z\\-_])", "");
        plain = plain.Replace("\r\n", "\n").Replace('\r', '\n');
        return plain.Length <= chars ? plain : plain[^chars..];
    }

    /// <summary>What a screen shows of its output, line by line, with what scrolled off: programs draw a screen again whenever its size changes.</summary>
    public string Shown(int chars)
    {
        string raw;
        (int Cols, int Rows) size;
        lock (_gate) (raw, size) = (_output.ToString(Math.Max(0, _output.Length - chars), Math.Min(chars, _output.Length)), _size);
        return string.Join('\n', Crew.Core.Phone.PhoneTerminal.Lines(raw, size.Cols, size.Rows));
    }

    public void Resize(int cols, int rows)
    {
        _size = (cols, rows);
        _pty?.Resize(cols, rows);
    }

    /// <summary>Stops the program and all it started; its tab stays, with what it printed. Not for the UI thread.</summary>
    public void Stop()
    {
        PseudoConsole? pty;
        lock (_gate) (pty, _pty) = (_pty, null);
        if (pty is null) return;
        ProcessTree.End(pty.ProcessId, pty.Dispose, TimeSpan.FromSeconds(3));
        lock (_gate)
        {
            Running = false;
            ExitCode = 0; // stopped by the user: not a failure to fix
            Stopped = true;
        }
        Emit("\r\n\x1b[0m\x1b[90m[stopped]\x1b[0m\r\n");
        Changed?.Invoke();
    }

    /// <summary>Ends the program and lets go of it (its tab closed).</summary>
    public void Close()
    {
        PseudoConsole? pty;
        lock (_gate) { pty = _pty; _pty = null; Running = false; _viewer = null; }
        pty?.Dispose();
        Changed?.Invoke();
    }
}

/// <summary>
/// Every Terminal tab's session. They belong to Crew, not to a window: a theme change rebuilds the window and the
/// tabs come back. Quitting with sessions running asks first; an update waits for them (<see cref="AllDone"/>).
/// </summary>
public static class Terminals
{
    private static readonly List<TerminalSession> Sessions = [];

    public static IReadOnlyList<TerminalSession> All
    {
        get { lock (Sessions) return [.. Sessions]; }
    }

    public static int RunningCount
    {
        get { lock (Sessions) return Sessions.Count(s => s.Running); }
    }

    /// <summary>A session ended (or closed) and none is running now. On a background thread.</summary>
    public static event Action? AllDone;

    /// <summary>A session started again, ended or closed. On a background thread.</summary>
    public static event Action? Changed;

    /// <summary>
    /// Runs it in a new Terminal tab (Crew comes to the front). <paramref name="make"/> is called for each run (Run
    /// again too), so one-shot files it writes are written again. Returns why it couldn't start, or null.
    /// </summary>
    /// <param name="ended">Called with the exit code each time its program ends (on a background thread).</param>
    /// <param name="id">Its id, when picked beforehand (<see cref="NewId"/>) for the files it starts with. An open tab's:
    /// it restarts there (<see cref="TerminalSession.Restart"/>; it waits for the old run to end, so not on the UI thread).</param>
    /// <param name="show">Goes to its tab (false: the tab is added, what's in front stays).</param>
    public static string? Open(string title, Func<ProcessStartInfo> make, Action<int?>? ended = null, string? id = null, bool show = true)
    {
        if (Find(id) is { } again) return again.Restart(make);
        var session = new TerminalSession(title, make, id);
        if (ended is not null) session.Changed += () => { if (!session.Running) ended(session.ExitCode); };
        if (session.Start() is { } error) return error;
        lock (Sessions) Sessions.Add(session);
        session.Changed += () => { if (!session.Running && RunningCount == 0) AllDone?.Invoke(); };
        session.Changed += () => Changed?.Invoke();
        MyAppsDoor.Busy(RunningCount > 0); // Changed says it from here on (Updates.Start)
        App.RunOnUi(() => App.OpenTerminal(session, show));
        return null;
    }

    /// <summary>Crew's own terminals, when Settings has none: PowerShell (7 when installed) as the default, and Command Prompt.</summary>
    public static IReadOnlyList<Crew.Core.Settings.TerminalProfile> DefaultProfiles()
    {
        var pwsh = ClaudeLauncher.Resolve("pwsh.exe") is not null;
        return
        [
            new() { Name = "PowerShell", Command = pwsh ? "pwsh -NoLogo" : "powershell -NoLogo", Default = true },
            new() { Name = "Command Prompt", Command = "cmd" },
        ];
    }

    /// <summary>The terminals the tab bar offers: Settings' own, else <see cref="DefaultProfiles"/>.</summary>
    public static IReadOnlyList<Crew.Core.Settings.TerminalProfile> Profiles(Crew.Core.Settings.CrewSettings s) =>
        s.TerminalProfiles.Any(p => p.Command.Trim().Length > 0) ? s.TerminalProfiles.Where(p => p.Command.Trim().Length > 0).ToList() : DefaultProfiles();

    /// <summary>The one + opens: the profile marked default, else the first.</summary>
    public static Crew.Core.Settings.TerminalProfile DefaultProfile(Crew.Core.Settings.CrewSettings s)
    {
        var all = Profiles(s);
        return all.FirstOrDefault(p => p.Default) ?? all[0];
    }

    /// <summary>
    /// Opens a terminal profile in a new tab: its command line (<paramref name="command"/> when its inputs were
    /// filled in) in its folder. A program found on PATH runs as is (.cmd and .bat through cmd); anything else, such
    /// as a function from the PowerShell profile, runs through Windows PowerShell. Returns why it couldn't, or null.
    /// </summary>
    /// <param name="id">The new terminal's id, when the caller needs it first (to open it in the bottom panel).</param>
    /// <param name="ended">As in <see cref="Open"/>.</param>
    /// <param name="show">As in <see cref="Open"/>.</param>
    /// <param name="env">Variables for its environment (a project's: its .env files, its venv on PATH).</param>
    public static string? OpenProfile(Crew.Core.Settings.TerminalProfile p, string? command = null, string? id = null, IReadOnlyDictionary<string, string>? env = null,
        Action<int?>? ended = null, bool show = true)
    {
        var text = (command ?? p.Command).Trim();
        var words = ClaudeLauncher.SplitCommand(text);
        if (words.Count == 0) return $"{p.Name} has no command. Set one in Settings → Terminals.";
        var folder = string.IsNullOrWhiteSpace(p.Folder) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : p.Folder.Trim();
        if (!Directory.Exists(folder)) return $"The folder {folder} doesn't exist. Fix it in Settings → Terminals.";
        var title = string.IsNullOrWhiteSpace(p.Name) ? words[0] : p.Name.Trim();
        // Crew's tools (CrewMcp) for a Claude Code terminal, naming this terminal: only while the local API runs.
        id ??= NewId();
        var mcp = p.CrewTools ? LocalApi.McpConfigFor(id) : null;
        return Open(title, () =>
        {
            ProcessStartInfo start;
            if (ClaudeLauncher.Resolve(words[0]) is var (program, before))
            {
                if (Path.GetExtension(program).ToLowerInvariant() is ".cmd" or ".bat")
                    start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
                    {
                        Arguments = "/c " + text + (mcp is null ? "" : $" --mcp-config \"{mcp}\""),
                    };
                else
                {
                    start = new ProcessStartInfo(program);
                    foreach (var a in before.Concat(words.Skip(1))) start.ArgumentList.Add(a);
                    if (mcp is not null) { start.ArgumentList.Add("--mcp-config"); start.ArgumentList.Add(mcp); }
                }
            }
            else
            {
                // A PowerShell profile command (claude-work, claude-ultra): it passes the extra arguments on (@args).
                start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"));
                var line = text + (mcp is null ? "" : " --mcp-config '" + mcp.Replace("'", "''") + "'");
                foreach (var a in new[] { "-NoLogo", "-Command", line }) start.ArgumentList.Add(a);
            }
            start.WorkingDirectory = folder;
            foreach (var (k, v) in env ?? new Dictionary<string, string>()) start.Environment[k] = v;
            return start;
        }, ended, id, show);
    }

    /// <summary>A new terminal's id (8 hex characters).</summary>
    public static string NewId() => Guid.NewGuid().ToString("N")[..8];

    /// <summary>The running session with this id, or null.</summary>
    public static TerminalSession? Find(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        lock (Sessions) return Sessions.FirstOrDefault(s => s.Id == id);
    }

    /// <summary>Its tab closed: the program ends and the session goes.</summary>
    public static void Remove(TerminalSession session)
    {
        lock (Sessions) Sessions.Remove(session);
        session.Close();
        LocalApi.ForgetTerminal(session.Id);
    }

    /// <summary>Crew quits: every program ends.</summary>
    public static void CloseAll()
    {
        foreach (var s in All) Remove(s);
    }
}
