using System.Diagnostics;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Crew.App.Services;

/// <summary>
/// What .NET's garbage collector did between two moments: collections by generation and the time it held every
/// thread. A freeze with no named work behind it may be this.
/// </summary>
public readonly record struct GcMark(int Gen0, int Gen1, int Gen2, TimeSpan Paused, long FullAt)
{
    public static GcMark Now() => new(GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2), GC.GetTotalPauseDuration(), GcReasons.Count);

    /// <summary>"gc paused 12 ms (gen0 +3, gen2 +1)", or "" when it didn't collect since <paramref name="before"/>.</summary>
    public string Since(GcMark before)
    {
        int g0 = Gen0 - before.Gen0, g1 = Gen1 - before.Gen1, g2 = Gen2 - before.Gen2;
        if (g0 + g1 + g2 == 0) return "";
        var gens = string.Join(", ", new[] { (0, g0), (1, g1), (2, g2) }.Where(g => g.Item2 > 0).Select(g => $"gen{g.Item1} +{g.Item2}"));
        var why = g2 > 0 ? GcReasons.Since(before.FullAt) : "";
        return $"gc paused {(Paused - before.Paused).TotalMilliseconds:0} ms ({gens}{(why.Length > 0 ? "; full ones: " + why : "")})";
    }
}

/// <summary>
/// Why each full (gen2) collection started, as the runtime says it (its GC events, read in the process): "induced"
/// means something asked for it (WinUI asks .NET for one when many XAML objects .NET holds were made), "large
/// objects" an allocation over 85 KB, "low memory" the machine. Kept for <see cref="GcMark.Since"/>.
/// </summary>
public sealed class GcReasons : System.Diagnostics.Tracing.EventListener
{
    private static readonly string[] Names =
    [
        "small objects", "induced", "low memory", "empty", "large objects", "no room (small)", "no room (large)",
        "induced, not forced", "internal", "induced (low memory)", "induced, compacting", "low memory (host)",
        "provisional", "low memory (host, blocking)",
    ];
    private static readonly object Lock = new();
    private static readonly List<string> Seen = [];
    private static GcReasons? _on;

    /// <summary>Full collections seen so far.</summary>
    public static long Count { get { lock (Lock) return Seen.Count; } }

    /// <summary>Starts listening (once).</summary>
    public static void Start() => _on ??= new GcReasons();

    /// <summary>The reasons of the full collections after the first <paramref name="from"/>: "induced ×3, large objects ×1".</summary>
    public static string Since(long from)
    {
        lock (Lock)
            return string.Join(", ", Seen.Skip((int)Math.Min(from, Seen.Count)).GroupBy(r => r).Select(g => $"{g.Key} ×{g.Count()}"));
    }

    protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource source)
    {
        if (source.Name == "Microsoft-Windows-DotNETRuntime")
            EnableEvents(source, System.Diagnostics.Tracing.EventLevel.Informational, (System.Diagnostics.Tracing.EventKeywords)0x1); // GC
    }

    protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs e)
    {
        if (e.EventName is null || !e.EventName.StartsWith("GCStart", StringComparison.Ordinal) || e.PayloadNames is null) return;
        var depth = e.PayloadNames.IndexOf("Depth");
        var reason = e.PayloadNames.IndexOf("Reason");
        if (depth < 0 || reason < 0 || Convert.ToInt32(e.Payload![depth]) != 2) return;
        var r = Convert.ToInt32(e.Payload![reason]);
        lock (Lock)
        {
            Seen.Add(r >= 0 && r < Names.Length ? Names[r] : "reason " + r);
            if (Seen.Count > 10000) Seen.RemoveRange(0, 5000);
        }
    }
}

/// <summary>
/// Measures a scroll, to find what makes it stutter: from the first move of a scroll to 600 ms after its last, the
/// time between frames (one over 33 ms is a frame people see missed), the garbage collector's pauses, and what the
/// list says it did meanwhile (rows filled). One <c>timing: … scroll</c> line per scroll in crew.log.
/// </summary>
public sealed class ScrollProbe
{
    private readonly string _name;
    private readonly Func<string>? _work;
    private readonly List<double> _gaps = [];
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _settle;
    private TimeSpan _lastFrame;
    private bool _on;
    private GcMark _gc;
    private long _started;

    /// <param name="work">What the list did during the scroll ("rows filled 40 in 6 ms"), read and reset at its end.</param>
    public ScrollProbe(ScrollViewer scroll, string name, Func<string>? work = null)
    {
        (_name, _work) = (name, work);
        _settle = scroll.DispatcherQueue.CreateTimer();
        _settle.Interval = TimeSpan.FromMilliseconds(600);
        _settle.IsRepeating = false;
        _settle.Tick += (_, _) => Stop();
        scroll.ViewChanged += (_, _) =>
        {
            if (!_on) Start();
            _settle.Stop();
            _settle.Start();
        };
    }

    private void Start()
    {
        _on = true;
        _gaps.Clear();
        _lastFrame = TimeSpan.Zero;
        _gc = GcMark.Now();
        _started = Stopwatch.GetTimestamp();
        _work?.Invoke(); // starts the list's count afresh
        CompositionTarget.Rendering += Frame;
    }

    private void Frame(object? sender, object e)
    {
        if (e is not RenderingEventArgs r) return;
        if (_lastFrame != TimeSpan.Zero) _gaps.Add((r.RenderingTime - _lastFrame).TotalMilliseconds);
        _lastFrame = r.RenderingTime;
    }

    private void Stop()
    {
        CompositionTarget.Rendering -= Frame;
        _on = false;
        if (_gaps.Count < 3) return;
        var sorted = _gaps.OrderBy(g => g).ToList();
        double At(double q) => sorted[Math.Min(sorted.Count - 1, (int)(q * sorted.Count))];
        var slow = _gaps.Count(g => g > 33);
        var gc = GcMark.Now().Since(_gc);
        var work = _work?.Invoke() ?? "";
        var ms = Stopwatch.GetElapsedTime(_started).TotalMilliseconds - 600;
        Log.Write($"timing: {_name} scroll {ms:0} ms — frames p50/p95/max {At(0.5):0.0}/{At(0.95):0.0}/{sorted[^1]:0.0} ms, {slow} of {_gaps.Count} over 33 ms" +
                  (work.Length > 0 ? "; " + work : "") + (gc.Length > 0 ? "; " + gc : ""));
    }
}
