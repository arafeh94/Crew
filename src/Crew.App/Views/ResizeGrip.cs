using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>
/// A side to drag left or right to resize something (the slide-in panel's left edge, Home's side panel): invisible,
/// shown only by the resize cursor. <see cref="Drag"/> wires the drag; <see cref="SavedWidth"/> keeps the width chosen.
/// </summary>
internal sealed class ResizeGrip : Grid
{
    public ResizeGrip()
    {
        Width = 9;
        Margin = new Thickness(0, -3, -4, -3);
        HorizontalAlignment = HorizontalAlignment.Right;
        Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.SizeWestEast);
    }

    /// <summary>
    /// A drag on the grip: <paramref name="start"/> gives the size when it begins, <paramref name="move"/> gets that
    /// size and how far the pointer has moved since (px, right is +), <paramref name="done"/> runs when it ends.
    /// </summary>
    public void Drag(UIElement relativeTo, Func<double> start, Action<double, double> move, Action done)
    {
        double startX = 0, startSize = 0;
        var dragging = false;
        PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            dragging = CapturePointer(e.Pointer);
            startX = e.GetCurrentPoint(relativeTo).Position.X;
            startSize = start();
            e.Handled = true;
        };
        PointerMoved += (_, e) =>
        {
            if (!dragging) return;
            move(startSize, e.GetCurrentPoint(relativeTo).Position.X - startX);
            e.Handled = true;
        };
        void End()
        {
            if (!dragging) return;
            dragging = false;
            done();
        }
        PointerReleased += (_, e) => { End(); ReleasePointerCapture(e.Pointer); e.Handled = true; };
        PointerCaptureLost += (_, _) => End();
        Tapped += (_, e) => e.Handled = true; // not a click on what lies under it (the slide-in panel closes on a click outside)
    }
}

/// <summary>A width the user dragged, kept in LocalState (one small file each), read the first time it's asked for.</summary>
internal sealed class SavedWidth(string file)
{
    private double? _value;
    private bool _read;

    public double? Value
    {
        get
        {
            if (_read) return _value;
            _read = true;
            try
            {
                var path = Path();
                if (System.IO.File.Exists(path) && double.TryParse(System.IO.File.ReadAllText(path).Trim(),
                    System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var w)) _value = w;
            }
            catch (System.IO.IOException) { }
            return _value;
        }
        set
        {
            _read = true;
            _value = value;
        }
    }

    /// <summary>Writes the width (after a drag ends).</summary>
    public void Save(double width)
    {
        Value = width;
        try { System.IO.File.WriteAllText(Path(), Math.Round(width).ToString(System.Globalization.CultureInfo.InvariantCulture)); }
        catch (System.IO.IOException ex) { Log.Write($"{file}: " + ex.Message); }
    }

    private string Path() => System.IO.Path.Combine(Paths.LocalState, file);
}
