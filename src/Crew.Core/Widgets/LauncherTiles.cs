using System.Globalization;

namespace Crew.Core.Widgets;

/// <summary>
/// The widget launcher's tiles: which show for what's typed in its search, in what order, and where the arrow keys take
/// the highlight.
/// <para>
/// Nothing typed: every installed widget by name (case ignored, the id breaks a tie). Something typed: only the widgets
/// whose name has it (case and accents ignored), best first: names that start with it, then names with a word that
/// starts with it, then the rest, by name within each. The Marketplace is the last tile either way.
/// </para>
/// </summary>
public static class LauncherTiles
{
    /// <summary>The Marketplace tile's id: never a widget's (a widget id is a folder name).</summary>
    public const string Marketplace = "\u0001marketplace";

    private const CompareOptions Loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

    /// <summary>The tiles to show for <paramref name="query"/>, in order, by id; <see cref="Marketplace"/> last.</summary>
    public static IReadOnlyList<string> Show(IEnumerable<(string Id, string Name)> widgets, string? query)
    {
        var text = query?.Trim() ?? "";
        var byName = StringComparer.CurrentCultureIgnoreCase;
        var shown = widgets
            .DistinctBy(w => w.Id, StringComparer.Ordinal)
            .Select(w => (w.Id, w.Name, Rank: text.Length == 0 ? 0 : Rank(w.Name, text)))
            .Where(w => w.Rank >= 0)
            .OrderBy(w => w.Rank)
            .ThenBy(w => w.Name, byName)
            .ThenBy(w => w.Id, StringComparer.Ordinal)
            .Select(w => w.Id)
            .ToList();
        shown.Add(Marketplace);
        return shown;
    }

    /// <summary>How well <paramref name="name"/> matches: 0 it starts with the text, 1 a word in it does, 2 it has it, -1 not at all.</summary>
    internal static int Rank(string name, string text)
    {
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        var best = -1;
        for (var from = 0; from < name.Length;)
        {
            var at = compare.IndexOf(name, text, from, Loose);
            if (at < 0) break;
            var rank = at == 0 ? 0 : char.IsLetterOrDigit(name[at - 1]) ? 2 : 1;
            if (best < 0 || rank < best) best = rank;
            if (best == 0) break;
            from = at + 1;
        }
        return best;
    }

    /// <summary>
    /// Where an arrow key takes the highlight in a grid of <paramref name="count"/> tiles, <paramref name="columns"/> to
    /// a row: <paramref name="dx"/> one tile left or right (on to the next row's first, back to the row above's last),
    /// <paramref name="dy"/> a row up or down. The first arrow (nothing lit, <paramref name="at"/> below 0) lights the
    /// first tile. Down onto a shorter last row lights its last tile; past an edge the highlight stays. -1: no tiles.
    /// </summary>
    public static int Move(int at, int count, int columns, int dx, int dy)
    {
        if (count <= 0) return -1;
        if (at < 0 || at >= count) return 0;
        var cols = Math.Max(1, columns);
        if (dx != 0) return Math.Clamp(at + Math.Sign(dx), 0, count - 1);
        if (dy > 0)
        {
            if (at + cols < count) return at + cols;
            return at / cols < (count - 1) / cols ? count - 1 : at; // a row below, shorter than this one
        }
        if (dy < 0) return at - cols >= 0 ? at - cols : at;
        return at;
    }
}
