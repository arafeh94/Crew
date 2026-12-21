using System.Globalization;
using Crew.App.Services;

namespace Crew.App.Views;

/// <summary>
/// The code size in every diff (Ctrl + wheel, Ctrl +/−, the Diff tab's A− / A+): the code and its line numbers, not
/// the rest of the page. One size for all of them, kept in LocalState. Also whether long lines wrap (the Diff tab's
/// Wrap lines): off by default, so they scroll sideways and a line stays level with its other side.
/// </summary>
internal static class DiffText
{
    private const double Points = 12.5, Step = 0.1, Min = 0.8, Max = 1.8;
    private static string SavedIn => Path.Combine(Paths.LocalState, "diff-text.txt");
    private static string WrapIn => Path.Combine(Paths.LocalState, "diff-wrap.txt");
    private static double? _scale;
    private static bool? _wrap;

    /// <summary>The size or the wrapping changed: the diffs on screen take it.</summary>
    public static event Action? Changed;

    /// <summary>Long lines wrap in every diff (off: they scroll sideways).</summary>
    public static bool Wrap
    {
        get
        {
            if (_wrap is { } known) return known;
            try { _wrap = File.Exists(WrapIn) && File.ReadAllText(WrapIn).Trim() == "1"; }
            catch (IOException) { _wrap = false; }
            return _wrap.Value;
        }
    }

    /// <summary>Wrap lines on or off, for every diff.</summary>
    public static void ToggleWrap()
    {
        _wrap = !Wrap;
        Changed?.Invoke();
        try { File.WriteAllText(WrapIn, _wrap.Value ? "1" : "0"); }
        catch (IOException ex) { Log.Write("diff wrap: " + ex.Message); }
    }

    /// <summary>The code size in pixels.</summary>
    public static double Px => Math.Round(Points * Scale * 2) / 2;
    public static bool CanShrink => Scale > Min + 0.001;
    public static bool CanGrow => Scale < Max - 0.001;

    private static double Scale
    {
        get
        {
            if (_scale is { } known) return known;
            var z = 1.0;
            try
            {
                if (File.Exists(SavedIn) && double.TryParse(File.ReadAllText(SavedIn).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var saved))
                    z = Math.Clamp(saved, Min, Max);
            }
            catch (IOException) { }
            _scale = z;
            return z;
        }
    }

    /// <summary>Larger (+1) or smaller (−1), one step.</summary>
    public static void By(int steps)
    {
        var z = Math.Round(Math.Clamp(Scale + steps * Step, Min, Max), 2);
        if (Math.Abs(z - Scale) < 0.001) return;
        _scale = z;
        Changed?.Invoke();
        try { File.WriteAllText(SavedIn, z.ToString(CultureInfo.InvariantCulture)); }
        catch (IOException ex) { Log.Write("diff text size: " + ex.Message); }
    }
}
