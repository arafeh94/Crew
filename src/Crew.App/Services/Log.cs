using System.Collections.Concurrent;
using System.Text;

namespace Crew.App.Services;

/// <summary>
/// Errors and timings, to LocalState\crew.log (kept under 1 MB). Never logs secrets.
/// <para>
/// Lines are written by a thread of their own: a write to a busy disk can take many seconds (a large archive being
/// extracted), and done on the UI thread it froze the window that long. Before the process ends, <see cref="Flush"/>
/// waits for what is still queued.
/// </para>
/// </summary>
public static class Log
{
    /// <summary>Lines kept while the disk doesn't take them; more than this are dropped (and counted).</summary>
    private const int MaxWaiting = 10_000;

    private static readonly BlockingCollection<(string? Text, ManualResetEventSlim? Reached)> Waiting = new();
    private static int _dropped;

    private static string FilePath => Path.Combine(Paths.LocalState, "crew.log");

    static Log()
    {
        new Thread(WriteWaiting) { IsBackground = true, Name = "crew-log" }.Start();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Flush(TimeSpan.FromSeconds(2));
    }

    public static void Error(string where, Exception ex) => Write($"{where}: {ex}");

    /// <summary>Queues a line, stamped with the time now. Never waits for the disk.</summary>
    public static void Write(string line)
    {
        if (Waiting.Count >= MaxWaiting) { Interlocked.Increment(ref _dropped); return; }
        Waiting.Add(($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}", null));
    }

    /// <summary>Waits until every line queued so far is in the file, at most this long. For when the process is about to end.</summary>
    public static void Flush(TimeSpan atMost)
    {
        var reached = new ManualResetEventSlim(); // not disposed: the log's thread may set it after the wait gave up
        Waiting.Add((null, reached));
        reached.Wait(atMost);
    }

    private static void WriteWaiting()
    {
        var text = new StringBuilder();
        var reached = new List<ManualResetEventSlim>();
        foreach (var first in Waiting.GetConsumingEnumerable())
        {
            // Everything waiting goes in one write.
            var next = first;
            do
            {
                text.Append(next.Text);
                if (next.Reached is not null) reached.Add(next.Reached);
            }
            while (text.Length < 1_000_000 && Waiting.TryTake(out next));
            if (Interlocked.Exchange(ref _dropped, 0) is var dropped and > 0)
                text.Append($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} log: {dropped} lines dropped, the disk was too slow{Environment.NewLine}");
            try
            {
                if (text.Length > 0)
                {
                    var f = new FileInfo(FilePath);
                    if (f.Exists && f.Length > 1_000_000) f.Delete();
                    File.AppendAllText(FilePath, text.ToString());
                }
            }
            catch (Exception) { /* the log can't be written: Crew goes on without these lines */ }
            text.Clear();
            foreach (var r in reached) r.Set();
            reached.Clear();
        }
    }
}
