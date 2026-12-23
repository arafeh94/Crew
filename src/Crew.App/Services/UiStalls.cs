using System.Diagnostics;
using Microsoft.UI.Dispatching;

namespace Crew.App.Services;

/// <summary>
/// Logs when the UI thread was busy long enough to be felt (a scroll that stutters, a click that waits): a thread of
/// its own asks the UI thread for a turn every 100 ms and writes a <c>timing: ui thread busy</c> line when the turn came
/// late. The WebView2 editor gets its wheel and keys through this thread, so a busy one stutters there even while the
/// page draws on time. What was being done, when someone said (<see cref="Doing"/>), goes on the line.
/// </summary>
internal static class UiStalls
{
    /// <summary>A turn later than this is logged.</summary>
    private const int Felt = 120;

    private static string _doing = "";

    /// <summary>What the UI thread is doing now ("file open quiz.py"), for the next line; cleared by <see cref="Done"/>.</summary>
    public static IDisposable Doing(string what)
    {
        Volatile.Write(ref _doing, what);
        return new Done(what);
    }

    private sealed class Done(string what) : IDisposable
    {
        public void Dispose()
        {
            if (Volatile.Read(ref _doing) == what) Volatile.Write(ref _doing, "");
        }
    }

    public static void Start(DispatcherQueue ui)
    {
        var watch = new Thread(() =>
        {
            using var turn = new ManualResetEventSlim();
            while (true)
            {
                Thread.Sleep(100);
                turn.Reset();
                var asked = Stopwatch.GetTimestamp();
                var gc = GcMark.Now();
                var doing = Volatile.Read(ref _doing);
                if (!ui.TryEnqueue(DispatcherQueuePriority.High, turn.Set)) return; // the window is gone
                turn.Wait();
                var ms = Stopwatch.GetElapsedTime(asked).TotalMilliseconds;
                if (ms < Felt) continue;
                var what = doing.Length > 0 ? doing : Volatile.Read(ref _doing);
                var collected = GcMark.Now().Since(gc); // the collector holding every thread is a freeze no work names
                Log.Write($"timing: ui thread busy {ms:0} ms" + (what.Length > 0 ? " · " + what : "") + (collected.Length > 0 ? " · " + collected : ""));
            }
        })
        { IsBackground = true, Name = "ui stalls", Priority = ThreadPriority.BelowNormal };
        watch.Start();
    }
}
