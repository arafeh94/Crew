using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;

namespace Crew.App.Views;

/// <summary>
/// Every element lit by the pointer (<see cref="WindowHelpers.Hover"/>, <see cref="WindowHelpers.Pressable"/>), so none
/// stays lit behind it. WinUI's PointerExited can't be relied on for that: it bubbles from the controls inside, its
/// position can still be in the row just left on a quick move, and no second one comes. So the pointer reaching another
/// element puts out the ones it isn't in, and while anything is lit the real cursor is checked a few times a second.
/// </summary>
internal static partial class HoverWatch
{
    private static readonly List<(FrameworkElement Element, Action Leave)> Lit = [];
    private static DispatcherTimer? _check;
    private static Windows.Foundation.Point _at;
    private static int _logged;

    /// <summary>The pointer came onto <paramref name="e"/>; <paramref name="leave"/> runs when it turns out to have left.</summary>
    public static void Enter(FrameworkElement e, Action leave)
    {
        foreach (var other in Lit.Where(l => l.Element != e && !Within(e, l.Element) && !Within(l.Element, e)).ToList()) PutOut(other);
        if (Lit.All(l => l.Element != e)) Lit.Add((e, leave));
        if (_check is null)
        {
            _check = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _check.Tick += (_, _) => Check();
        }
        _check.Start();
    }

    /// <summary>The element itself saw the pointer leave.</summary>
    public static void Left(FrameworkElement e)
    {
        Lit.RemoveAll(l => l.Element == e);
        if (Lit.Count == 0) _check?.Stop();
    }

    private static void Check()
    {
        foreach (var l in Lit.Where(l => !UnderCursor(l.Element)).ToList())
        {
            if (_logged++ < 20) Log.Write($"hover: {l.Element.ActualWidth:0}x{l.Element.ActualHeight:0} was still lit, put out (cursor {_at.X:0},{_at.Y:0} in the window)");
            PutOut(l);
        }
        if (Lit.Count == 0) _check?.Stop();
    }

    private static void PutOut((FrameworkElement Element, Action Leave) l)
    {
        Lit.Remove(l);
        l.Leave();
    }

    private static bool Within(DependencyObject inner, DependencyObject outer)
    {
        for (DependencyObject? at = inner; at is not null; at = VisualTreeHelper.GetParent(at))
            if (at == outer) return true;
        return false;
    }

    private static bool UnderCursor(FrameworkElement e)
    {
        if (!e.IsLoaded || e.XamlRoot is not { } root) return false;
        if (!GetCursorPos(out var cursor)) return true;
        _at = root.CoordinateConverter.ConvertScreenToLocal(new Windows.Graphics.PointInt32(cursor.X, cursor.Y));
        return VisualTreeHelper.FindElementsInHostCoordinates(_at, e).Any();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorPoint
    {
        public int X;
        public int Y;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out CursorPoint at);
}
