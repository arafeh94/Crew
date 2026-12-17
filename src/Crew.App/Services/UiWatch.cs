using System.Diagnostics;
using Microsoft.UI.Dispatching;

namespace Crew.App.Services;

/// <summary>
/// Finds what makes Crew feel laggy. A background thread asks the UI thread to answer every quarter second; when it
/// takes longer than <see cref="BlockedMs"/>, crew.log gets "lag: UI thread blocked N ms (what was running)".
/// Work on the UI thread names itself with <see cref="Doing"/>, which also logs its own time when it is slow.
/// </summary>
public static class UiWatch
{
    /// <summary>A pause people notice: a missed frame or two is fine, this is a stutter.</summary>
    public const int BlockedMs = 150;

    /// <summary>UI work slower than this logs its time ("timing: ui home board 84 ms").</summary>
    public const int SlowMs = 50;

    private static string _doing = "";

    /// <summary>Stuck this long, the UI thread's call stack goes to crew.log ("lag stack:"): what froze it.</summary>
    public const int StackMs = 3000;

    private static int _uiThread;
    private static long _lastStack;

    public static void Start(DispatcherQueue ui)
    {
        _uiThread = Environment.CurrentManagedThreadId; // Start runs on the UI thread (App.OnLaunched)
        var thread = new Thread(() => Watch(ui)) { IsBackground = true, Name = "crew-ui-watch", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    private static void Watch(DispatcherQueue ui)
    {
        while (true)
        {
            Thread.Sleep(250);
            using var answered = new ManualResetEventSlim();
            var asked = Stopwatch.GetTimestamp();
            if (!ui.TryEnqueue(DispatcherQueuePriority.High, answered.Set)) return; // the UI thread is gone
            if (answered.Wait(BlockedMs)) continue;
            var doing = Volatile.Read(ref _doing); // what the UI thread is busy with now
            // A freeze people see ("Not responding" comes at 5 s): read what the UI thread runs, at most once a minute.
            if (!answered.Wait(StackMs - BlockedMs) && Stopwatch.GetElapsedTime(_lastStack).TotalSeconds > 60)
            {
                _lastStack = Stopwatch.GetTimestamp();
                LogStack();
            }
            if (!answered.Wait(TimeSpan.FromSeconds(30))) { Log.Write($"lag: UI thread blocked over 30 s ({Name(doing)})"); continue; }
            Log.Write($"lag: UI thread blocked {Stopwatch.GetElapsedTime(asked).TotalMilliseconds:0} ms ({Name(doing)})");
        }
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
            var thread = runtime.Threads.FirstOrDefault(t => t.ManagedThreadId == _uiThread);
            if (thread is null) { Log.Write("lag stack: the UI thread wasn't found"); return; }
            var frames = thread.EnumerateStackTrace().Take(80).Select(f => f.ToString()).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
            Log.Write($"lag stack (read in {watch.ElapsedMilliseconds} ms):\n  " + string.Join("\n  ", frames));
        }
        catch (Exception e) { Log.Write("lag stack: couldn't read it: " + e.Message); }
    }

    private static string Name(string doing) => doing.Length == 0 ? "unnamed work" : doing;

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
}
