using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>
/// A side to drag to resize something (the slide-in panel's left edge, Home's side panel, the Git tab's panels):
/// invisible, shown only by the resize cursor. Left or right, or up or down when <c>vertical</c>.
/// <see cref="Drag"/> wires the drag; <see cref="SavedWidth"/> keeps the size chosen.
/// </summary>
internal sealed class ResizeGrip : Grid
{
    private readonly bool _vertical;

    public ResizeGrip(bool vertical = false)
    {
        _vertical = vertical;
        if (vertical)
        {
            Height = 9;
            Margin = new Thickness(-3, 0, -3, -4);
            VerticalAlignment = VerticalAlignment.Bottom;
        }
        else
        {
            Width = 9;
            Margin = new Thickness(0, -3, -4, -3);
            HorizontalAlignment = HorizontalAlignment.Right;
        }
        Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(vertical
            ? Microsoft.UI.Input.InputSystemCursorShape.SizeNorthSouth
            : Microsoft.UI.Input.InputSystemCursorShape.SizeWestEast);
    }

    /// <summary>
    /// The one way a list beside its content (the diff's files, Pull Requests' views, Settings' sections, Reports'
    /// people, the Marketplace's widgets) resizes: a grip on the right edge of <paramref name="grid"/>'s first column
    /// drags it from <paramref name="min"/> to <paramref name="max"/>, always leaving the content
    /// <paramref name="keepRight"/> px; the width is kept in <paramref name="kept"/>; with
    /// <paramref name="fit"/>, a double-click sizes it to show the list whole. <paramref name="column"/> gives the
    /// column now (a page that rebuilds its columns hands the new one; null: no column, the drag does nothing). Returns
    /// the grip, already in the grid (hide it while the list isn't a column).
    /// </summary>
    public static ResizeGrip LeftColumn(Grid grid, Func<ColumnDefinition?> column, SavedWidth kept, double min, double max, double keepRight, string name,
        Func<double>? fit = null)
    {
        var grip = new ResizeGrip();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grip, name);
        Grid.SetColumn(grip, 0);
        Grid.SetRowSpan(grip, 20); // every row the grid has
        double Fit(double w) => Math.Clamp(w, min, Math.Max(min, Math.Min(max, grid.ActualWidth - keepRight)));
        grip.Drag(grid, () => column()?.ActualWidth ?? 0,
            (start, moved) => { if (column() is { } c) c.Width = new GridLength(Fit(start + moved)); },
            () => { if (column() is { } c) kept.Save(c.ActualWidth); });
        // A double-click: the width that shows the list whole, when the list can tell (the diff's longest file name).
        if (fit is not null)
            grip.DoubleTapped += (_, e) =>
            {
                e.Handled = true;
                if (column() is not { } c) return;
                var w = Fit(fit());
                c.Width = new GridLength(w);
                kept.Save(w);
            };
        grid.Children.Add(grip);
        return grip;
    }

    /// <summary>
    /// A panel on the right of <paramref name="grid"/> (Git's assistant), in column <paramref name="index"/>: a grip on
    /// its left edge drags it from <paramref name="min"/> to <paramref name="max"/>, always leaving the rest
    /// <paramref name="keepLeft"/> px; the width is kept in <paramref name="kept"/>. Returns the grip, already in the grid.
    /// </summary>
    public static ResizeGrip RightColumn(Grid grid, ColumnDefinition column, int index, SavedWidth kept, double min, double max, double keepLeft, string name)
    {
        var grip = new ResizeGrip { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-4, -3, 0, -3) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grip, name);
        Grid.SetColumn(grip, index);
        Grid.SetRowSpan(grip, 20);
        double Fit(double w) => Math.Clamp(w, min, Math.Max(min, Math.Min(max, grid.ActualWidth - keepLeft)));
        grip.Drag(grid, () => column.ActualWidth, (start, moved) => column.Width = new GridLength(Fit(start - moved)), () => kept.Save(column.ActualWidth));
        grid.Children.Add(grip);
        return grip;
    }

    /// <summary>
    /// A row over another (Git's commit graph over the commit), row <paramref name="index"/> over
    /// <paramref name="below"/>: a grip on its bottom edge drags the line between them, each keeping at least
    /// <paramref name="min"/> / <paramref name="keepBelow"/> px; the height is kept in <paramref name="kept"/>
    /// (<see cref="RowHeight"/> gives it back). Returns the grip, already in the grid.
    /// </summary>
    public static ResizeGrip TopRow(Grid grid, RowDefinition row, int index, RowDefinition below, SavedWidth kept, double min, double keepBelow, string name)
    {
        var grip = new ResizeGrip(vertical: true);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grip, name);
        Grid.SetRow(grip, index);
        Grid.SetColumnSpan(grip, 20);
        double both = 0;
        grip.Drag(grid, () => { both = row.ActualHeight + below.ActualHeight; return row.ActualHeight; },
            (start, moved) => row.Height = new GridLength(Math.Clamp(start + moved, min, Math.Max(min, both - keepBelow))),
            () => kept.Save(row.ActualHeight));
        grid.Children.Add(grip);
        return grip;
    }

    /// <summary>
    /// A panel along the bottom of <paramref name="grid"/> (row <paramref name="index"/>): the grip on its top edge sizes
    /// it, and its height is kept, so the rows above take what the window gives or takes.
    /// </summary>
    public static ResizeGrip BottomRow(Grid grid, RowDefinition row, int index, RowDefinition above, SavedWidth kept, double min, double keepAbove, string name)
    {
        var grip = new ResizeGrip(vertical: true) { VerticalAlignment = VerticalAlignment.Top };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grip, name);
        Grid.SetRow(grip, index);
        Grid.SetColumnSpan(grip, 20);
        double both = 0;
        grip.Drag(grid, () => { both = row.ActualHeight + above.ActualHeight; return row.ActualHeight; },
            (start, moved) => row.Height = new GridLength(Math.Clamp(start - moved, min, Math.Max(min, both - keepAbove))),
            () => kept.Save(row.ActualHeight));
        grid.Children.Add(grip);
        return grip;
    }

    /// <summary>A row's height: the one the user dragged (kept), else <paramref name="fallback"/>.</summary>
    public static GridLength RowHeight(SavedWidth kept, GridLength fallback) => kept.Value is { } h ? new GridLength(h) : fallback;

    /// <summary>A list column's width: the one the user dragged (kept), else <paramref name="fallback"/>, within the limits.</summary>
    public static GridLength ColumnWidth(SavedWidth kept, double fallback, double min, double max) =>
        new(Math.Clamp(kept.Value ?? fallback, min, max));

    /// <summary>
    /// A drag on the grip: <paramref name="start"/> gives the size when it begins, <paramref name="move"/> gets that
    /// size and how far the pointer has moved since (px, right or down is +), <paramref name="done"/> runs when it ends.
    /// </summary>
    public void Drag(UIElement relativeTo, Func<double> start, Action<double, double> move, Action done)
    {
        double startX = 0, startSize = 0;
        var dragging = false;
        PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            dragging = CapturePointer(e.Pointer);
            startX = At(e.GetCurrentPoint(relativeTo).Position);
            startSize = start();
            e.Handled = true;
        };
        PointerMoved += (_, e) =>
        {
            if (!dragging) return;
            move(startSize, At(e.GetCurrentPoint(relativeTo).Position) - startX);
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

    private double At(Windows.Foundation.Point p) => _vertical ? p.Y : p.X;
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
