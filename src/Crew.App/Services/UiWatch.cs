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

    public static void Start(DispatcherQueue ui)
    {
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
            if (!answered.Wait(TimeSpan.FromSeconds(30))) { Log.Write($"lag: UI thread blocked over 30 s ({Name(doing)})"); continue; }
            Log.Write($"lag: UI thread blocked {Stopwatch.GetElapsedTime(asked).TotalMilliseconds:0} ms ({Name(doing)})");
        }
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
}
