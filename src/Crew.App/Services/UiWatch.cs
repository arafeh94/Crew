using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace Crew.App.Services;

/// <summary>
/// Finds what makes Crew feel laggy. A background thread asks the UI thread to answer every quarter second; when it
/// takes longer than <see cref="BlockedMs"/>, crew.log gets "lag: UI thread blocked N ms (what was running)".
/// Work on the UI thread names itself with <see cref="Doing"/>, which also logs its own time when it is slow.
/// <para>
/// It also gets Crew out of a freeze it can't leave by itself: WinUI's dispatcher queue stops running anything (no
/// redraw, no await coming back) while the UI thread sits idle and still answers Win32 messages. It happened during
/// Review with Claude and several times since: the queue's wake message was lost, so after about a second it's sent
/// again (<see cref="UiQueueWake"/>) and Crew goes on. If that doesn't help, after <see cref="StoppedAfter"/> with no
/// answer from the queue but answers from the thread (so it isn't busy), Crew saves a small dump of itself
/// (crew-stuck.dmp beside crew.log) and starts again, its tabs as they were.
/// </para>
/// </summary>
public static class UiWatch
{
    /// <summary>A pause people notice: a missed frame or two is fine, this is a stutter.</summary>
    public const int BlockedMs = 150;

    /// <summary>UI work slower than this logs its time ("timing: ui home board 84 ms").</summary>
    public const int SlowMs = 50;

    /// <summary>How long the queue runs nothing, the thread idle, before Crew starts again.</summary>
    public static readonly TimeSpan StoppedAfter = TimeSpan.FromSeconds(10);

    /// <summary>How long the queue runs nothing before it's checked for a lost wake (<see cref="UiQueueWake"/>).</summary>
    private const int WakeAfterMs = 1000;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private static string _doing = "";
    private static uint _uiThread;

    /// <summary>Stuck this long, the UI thread's call stack goes to crew.log ("lag stack:"): what froze it.</summary>
    public const int StackMs = 3000;

    private static long _lastStack;

    private static string MarkPath => Path.Combine(Paths.LocalState, "stuck-restart.txt");
    private static string DumpPath => Path.Combine(Paths.LocalState, "crew-stuck.dmp");

    /// <summary>Starts watching. Call it on the UI thread.</summary>
    public static void Start(DispatcherQueue ui)
    {
        _uiThread = GetCurrentThreadId();
        var thread = new Thread(() => Watch(ui)) { IsBackground = true, Name = "crew-ui-watch", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    private static void Watch(DispatcherQueue ui)
    {
        var silent = TimeSpan.Zero; // how long the queue has run nothing
        var declined = false;       // "Not now" to a restart: not asked again in this freeze
        while (true)
        {
            Thread.Sleep(250);
            using var answered = new ManualResetEventSlim();
            var asked = Stopwatch.GetTimestamp();
            if (!ui.TryEnqueue(DispatcherQueuePriority.High, answered.Set)) return; // the UI thread is gone
            if (answered.Wait(BlockedMs)) { (silent, declined) = (TimeSpan.Zero, false); continue; }
            var doing = Volatile.Read(ref _doing); // what the UI thread is busy with now
            // The queue runs nothing though its thread is idle: it lost its wake. Sent again, it goes on where it was.
            if (!answered.Wait(WakeAfterMs) && ThreadAnswers() && !answered.Wait(250) && ThreadAnswers() && !answered.IsSet)
            {
                LogWindows();
                if (UiQueueWake.Send(_uiThread) && answered.Wait(2000))
                {
                    Log.Write($"lag: the UI queue had stopped (its wake was lost), woken again after {Stopwatch.GetElapsedTime(asked).TotalMilliseconds:0} ms");
                    (silent, declined) = (TimeSpan.Zero, false);
                    continue;
                }
                Log.Write("lag: the UI queue stopped and a new wake didn't start it");
            }
            // A freeze people see ("Not responding" comes at 5 s): read what the UI thread runs, at most once a minute.
            if (!answered.Wait(StackMs - BlockedMs) && Stopwatch.GetElapsedTime(_lastStack).TotalSeconds > 60)
            {
                _lastStack = Stopwatch.GetTimestamp();
                LogStack();
            }
            if (!answered.Wait(Patience))
            {
                var was = silent;
                silent = was + Patience;
                if (was == TimeSpan.Zero || (int)(was.TotalSeconds / 30) != (int)(silent.TotalSeconds / 30))
                    Log.Write($"lag: UI thread blocked over {silent.TotalSeconds:0} s ({Name(doing)})");
                // Idle for sure: it takes messages again and again, and the queue still ran nothing in between.
                if (silent >= StoppedAfter && !declined && ThreadAnswers() && !answered.Wait(1000) && ThreadAnswers() && !answered.Wait(1000))
                {
                    LogWindows();
                    declined = !Recover();
                }
                continue;
            }
            (silent, declined) = (TimeSpan.Zero, false);
            Log.Write($"lag: UI thread blocked {Stopwatch.GetElapsedTime(asked).TotalMilliseconds:0} ms ({Name(doing)})");
        }
    }

    /// <summary>
    /// The queue stopped while the thread is idle: saves a dump and starts Crew again (asking first while terminals
    /// run, since they end). False when the person said not now.
    /// </summary>
    private static bool Recover()
    {
        Log.Write($"lag: the UI thread is idle but its queue runs nothing (WinUI's dispatcher stopped {StoppedAfter.TotalSeconds:0} s ago): saving {Path.GetFileName(DumpPath)}, starting Crew again");
        SaveDump();
        if (Terminals.RunningCount is var running and > 0)
        {
            var them = running == 1 ? "1 terminal is" : $"{running} terminals are";
            var yes = MessageBoxW(IntPtr.Zero, $"Crew's window stopped updating and can't recover by itself.\n\nRestart Crew? {them} running in Crew and will end.",
                "Crew", MbYesNo | MbIconWarning | MbTopMost | MbSetForeground) == IdYes;
            if (!yes) { Log.Write("lag: restart declined (terminals running)"); return false; }
        }
        try { File.WriteAllText(MarkPath, DateTimeOffset.Now.ToString("o")); } catch (IOException) { }
        App.RestartStuck();
        return true;
    }

    /// <summary>After a restart because the window had stopped: a notification says so (once).</summary>
    public static void ReportRestart()
    {
        if (!File.Exists(MarkPath)) return;
        try { File.Delete(MarkPath); } catch (IOException) { return; }
        Toasts.ShowText("Crew restarted", "Its window had stopped updating, so Crew started again.");
    }

    /// <summary>
    /// Whether the UI thread takes a Win32 message within 2 s: it's idle in its message loop (a busy thread doesn't
    /// take one). Asked of any of its windows.
    /// </summary>
    private static bool ThreadAnswers()
    {
        var window = IntPtr.Zero;
        EnumThreadWindows(_uiThread, (h, _) => { window = h; return false; }, IntPtr.Zero);
        if (window == IntPtr.Zero) return false;
        return SendMessageTimeoutW(window, 0 /* WM_NULL */, IntPtr.Zero, IntPtr.Zero, SmtoAbortIfHung, 2000, out _) != IntPtr.Zero;
    }

    /// <summary>
    /// What the UI thread was in when the queue stopped, to find the cause: a menu, a drag or a move that didn't end, who
    /// has the mouse and the keys, and the thread's visible windows (by class, no titles).
    /// </summary>
    private static void LogWindows()
    {
        var gui = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        var known = GetGUIThreadInfo(_uiThread, ref gui);
        var windows = new List<string>();
        EnumThreadWindows(_uiThread, (h, _) => { if (IsWindowVisible(h)) windows.Add(ClassOf(h)); return true; }, IntPtr.Zero);
        Log.Write("lag: stopped queue: " + (known
            ? $"flags 0x{gui.Flags:x}, active {ClassOf(gui.Active)}, focus {ClassOf(gui.Focus)}, capture {ClassOf(gui.Capture)}, menu {ClassOf(gui.MenuOwner)}, moving {ClassOf(gui.MoveSize)}"
            : "no thread info") + $"; windows: {string.Join(", ", windows)}");
    }

    private static string ClassOf(IntPtr window)
    {
        if (window == IntPtr.Zero) return "none";
        var name = new char[128];
        return new string(name, 0, GetClassNameW(window, name, name.Length));
    }

    /// <summary>Threads, their stacks and handles (not the whole memory): enough to see where WinUI's dispatcher stopped.</summary>
    private static void SaveDump()
    {
        try
        {
            using var file = new FileStream(DumpPath, FileMode.Create, FileAccess.Write);
            using var self = Process.GetCurrentProcess();
            const int type = 0x1 /* data segs */ | 0x4 /* handles */ | 0x20 /* unloaded modules */ | 0x40 /* memory the stacks point at */
                | 0x100 /* process and thread data */ | 0x800 /* memory info */ | 0x1000 /* thread info */;
            if (!MiniDumpWriteDump(self.Handle, (uint)self.Id, file.SafeFileHandle.DangerousGetHandle(), type, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero))
                Log.Write($"lag: dump failed ({Marshal.GetLastWin32Error()})");
        }
        catch (Exception ex) { Log.Write("lag: dump failed: " + ex.Message); }
    }

    /// <summary>
    /// The UI thread's managed call stack, read from a snapshot of this process (ClrMD): the snapshot is a copy, so the
    /// UI thread isn't touched and Crew keeps running while it's read.
    /// </summary>
    private static void LogStack()
    {
        try
        {
            var watch = Stopwatch.StartNew();
            using var target = Microsoft.Diagnostics.Runtime.DataTarget.CreateSnapshotAndAttach(Environment.ProcessId);
            using var runtime = target.ClrVersions[0].CreateRuntime();
            var thread = runtime.Threads.FirstOrDefault(t => t.OSThreadId == _uiThread);
            if (thread is null) { Log.Write("lag stack: the UI thread wasn't found"); return; }
            var frames = thread.EnumerateStackTrace().Take(80).Select(f => f.ToString()).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
            Log.Write($"lag stack (read in {watch.ElapsedMilliseconds} ms):\n  " + string.Join("\n  ", frames));
        }
        catch (Exception e) { Log.Write("lag stack: couldn't read it: " + e.Message); }
    }

    private static string Name(string doing) => doing.Length == 0 ? "unnamed work" : doing;

    /// <summary>The UI work running now, as <see cref="Doing"/> named it ("unnamed work" when none did).</summary>
    public static string Now => Name(Volatile.Read(ref _doing));

    /// <summary>Names UI work while it runs (for "lag:" lines) and logs its time when slower than <see cref="SlowMs"/>.</summary>
    public static Scope Doing(string what) => new(what);

    public readonly struct Scope : IDisposable
    {
        private readonly string _what;
        private readonly string _before;
        private readonly long _started;

        public Scope(string what)
        {
            _what = what;
            _before = Interlocked.Exchange(ref _doing, what);
            _started = Stopwatch.GetTimestamp();
        }

        public void Dispose()
        {
            Volatile.Write(ref _doing, _before);
            var ms = Stopwatch.GetElapsedTime(_started).TotalMilliseconds;
            if (ms >= SlowMs) Log.Write($"timing: ui {_what} {ms:0} ms");
        }
    }

    private const uint SmtoAbortIfHung = 0x2;
    private const uint MbYesNo = 0x4, MbIconWarning = 0x30, MbTopMost = 0x40000, MbSetForeground = 0x10000;
    private const int IdYes = 6;

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size;
        public uint Flags;
        public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hwnd, [Out] char[] name, int max);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool EnumThreadWindows(uint threadId, EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeoutMs, out IntPtr result);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);

    [DllImport("dbghelp.dll", SetLastError = true)]
    private static extern bool MiniDumpWriteDump(IntPtr process, uint processId, IntPtr file, int type, IntPtr exception, IntPtr userStream, IntPtr callback);
}
