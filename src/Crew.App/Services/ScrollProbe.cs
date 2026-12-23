using System.Diagnostics;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Crew.App.Services;

/// <summary>
/// What .NET's garbage collector did between two moments: collections by generation and the time it held every
/// thread. A freeze with no named work behind it may be this.
/// </summary>
public readonly record struct GcMark(int Gen0, int Gen1, int Gen2, TimeSpan Paused)
{
    public static GcMark Now() => new(GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2), GC.GetTotalPauseDuration());

    /// <summary>"gc paused 12 ms (gen0 +3, gen2 +1)", or "" when it didn't collect since <paramref name="before"/>.</summary>
    public string Since(GcMark before)
    {
        int g0 = Gen0 - before.Gen0, g1 = Gen1 - before.Gen1, g2 = Gen2 - before.Gen2;
        if (g0 + g1 + g2 == 0) return "";
        var gens = string.Join(", ", new[] { (0, g0), (1, g1), (2, g2) }.Where(g => g.Item2 > 0).Select(g => $"gen{g.Item1} +{g.Item2}"));
        return $"gc paused {(Paused - before.Paused).TotalMilliseconds:0} ms ({gens})";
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
