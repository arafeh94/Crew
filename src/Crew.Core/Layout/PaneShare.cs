using System.Globalization;

namespace Crew.Core.Layout;

/// <summary>
/// A dragged pane's size as a share of the whole it sits in (a column of the page's width, a row of the two rows a line
/// divides), kept as "31.5%". The pane is laid out in pixels; when the window changes size (maximize, another screen)
/// it takes its share of the new size, so the proportions stay. A size kept before shares is a plain number of pixels.
/// </summary>
public static class PaneShare
{
    /// <summary>Never a pane of nothing, nor one that takes everything.</summary>
    public const double Least = 0.02, Most = 0.98;

    /// <summary>
    /// On a small window a pane's least size, and the room it leaves the rest, give way to this part of the whole each,
    /// so a line always drags.
    /// </summary>
    public const double Give = 0.3;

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

    /// <summary>
    /// A pane of <paramref name="size"/> px in a whole of <paramref name="total"/>: at least <paramref name="min"/>, at
    /// most <paramref name="max"/>, leaving the rest <paramref name="keep"/> (both giving way on a small window).
    /// </summary>
    public static double Within(double size, double total, double min, double max, double keep)
    {
        min = Math.Min(min, total * Give);
        keep = Math.Min(keep, total * Give);
        return Math.Clamp(size, min, Math.Max(min, Math.Min(max, total - keep)));
    }

    /// <summary>The pane's size for its <paramref name="share"/> of a whole now <paramref name="total"/> px: the share wins over a drag's most.</summary>
    public static double Scaled(double share, double total, double min, double keep) =>
        Within(share * total, total, min, double.PositiveInfinity, keep);

    /// <summary>
    /// A drag: the pane was <paramref name="start"/> px, the pointer moved <paramref name="moved"/> px (+ = bigger). It
    /// grows to <paramref name="max"/> at most, unless it was already past it (a window made bigger keeps the share, and
    /// the drag doesn't jump back).
    /// </summary>
    public static double Dragged(double start, double moved, double total, double min, double max, double keep) =>
        Within(start + moved, total, min, Math.Max(max, start), keep);
}
