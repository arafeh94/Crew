using System.Globalization;

namespace Crew.Core.Layout;

/// <summary>
/// A dragged pane's size as a share, not pixels: its part of the two panes the line between them divides. Kept as
/// "31.5%", it becomes a star weight against the pane beside it, so a bigger or smaller window (maximize, another
/// screen) keeps the same proportions. A size kept before shares is a plain number of pixels.
/// </summary>
public static class PaneShare
{
    /// <summary>Never a pane of nothing, nor one that takes everything (its weight would be infinite).</summary>
    public const double Least = 0.02, Most = 0.98;

    /// <summary>A kept size: "31.5%" is a share (0.315); a plain number is pixels, from before shares (or a flag).</summary>
    public static (double? Share, double? Pixels) Parse(string? text)
    {
        var t = text?.Trim() ?? "";
        if (t.EndsWith('%'))
            return double.TryParse(t[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var percent) && double.IsFinite(percent)
                ? (Math.Clamp(percent / 100, Least, Most), null)
                : (null, null);
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var px) && double.IsFinite(px) ? (null, px) : (null, null);
    }

    /// <summary>How a share is kept: "31.5%".</summary>
    public static string Format(double share) =>
        Math.Round(Math.Clamp(share, Least, Most) * 100, 2).ToString(CultureInfo.InvariantCulture) + "%";

    /// <summary>The pane's star weight for <paramref name="share"/>, against the pane beside it weighing <paramref name="beside"/>.</summary>
    public static double Weight(double share, double beside = 1)
    {
        var s = Math.Clamp(share, Least, Most);
        return beside * s / (1 - s);
    }

    /// <summary>The share of a pane <paramref name="size"/> wide beside one <paramref name="other"/> wide.</summary>
    public static double Of(double size, double other) =>
        size + other > 0 ? Math.Clamp(size / (size + other), Least, Most) : 0.5;

    /// <summary>
    /// A drag: the pane was <paramref name="start"/> px, the pointer moved <paramref name="moved"/> px (+ = bigger), and
    /// the two panes have <paramref name="pair"/> px between them. The new size is at least <paramref name="min"/>,
    /// leaves the other pane <paramref name="keep"/>, and grows to <paramref name="max"/> at most, unless it was already
    /// past it (a window made bigger keeps the share, and the drag doesn't jump back).
    /// </summary>
    public static double Dragged(double start, double moved, double pair, double min, double max, double keep)
    {
        var most = Math.Min(Math.Max(max, start), pair - keep);
        return Math.Clamp(start + moved, min, Math.Max(min, most));
    }
}
