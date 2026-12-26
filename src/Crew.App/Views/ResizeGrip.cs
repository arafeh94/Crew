using Crew.App.Services;
using Crew.Core.Layout;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>
/// A line to drag between two panes (a list beside its content, the Git tab's panels, Home's side panel, the bottom
/// panel, the slide-in panel's left edge): invisible, shown only by the resize cursor. Left or right, or up or down when
/// <c>vertical</c>. The pane is laid out in pixels, and its share of the whole is kept (<see cref="PaneShare"/>,
/// <see cref="SavedWidth"/>): when the window changes size (maximize, another screen) it takes its share of the new
/// size, so the proportions stay.
/// </summary>
internal sealed class ResizeGrip : Grid
{
    private readonly bool _vertical;

#if CREW_TEST
    /// <summary>A drag by some pixels, for the test copy.</summary>
    internal static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, Action<double>> Drags = [];
#endif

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
    /// <paramref name="keepRight"/> px; its share of the grid's width is kept in <paramref name="kept"/>; with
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
        var split = new Split(grid, () => Pane.Of(column()), () => grid.ActualWidth, kept, min, max, keepRight);
        split.Drag(grip, +1);
        // A double-click: the width that shows the list whole, when the list can tell (the diff's longest file name).
        if (fit is not null)
            grip.DoubleTapped += (_, e) =>
            {
                e.Handled = true;
                split.Fit(fit());
            };
        grid.Children.Add(grip);
        return grip;
    }

    /// <summary>
    /// A panel on the right of <paramref name="grid"/> (Git's assistant, Home's side panel), in column
    /// <paramref name="index"/>: a grip on its left edge drags it from <paramref name="min"/> to <paramref name="max"/>,
    /// always leaving the rest <paramref name="keepLeft"/> px; its share of the grid's width is kept in
    /// <paramref name="kept"/>. Returns the grip, already in the grid.
    /// </summary>
    public static ResizeGrip RightColumn(Grid grid, ColumnDefinition column, int index, SavedWidth kept, double min, double max, double keepLeft, string name)
    {
        var grip = new ResizeGrip { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-4, -3, 0, -3) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grip, name);
        Grid.SetColumn(grip, index);
        Grid.SetRowSpan(grip, 20);
        new Split(grid, () => Pane.Of(column), () => grid.ActualWidth, kept, min, max, keepLeft).Drag(grip, -1);
        grid.Children.Add(grip);
        return grip;
    }

    /// <summary>
    /// A row over another (Git's commit graph over the commit), row <paramref name="index"/> over
    /// <paramref name="below"/>: a grip on its bottom edge drags the line between them, each keeping at least
    /// <paramref name="min"/> / <paramref name="keepBelow"/> px; its share of the two is kept in <paramref name="kept"/>
    /// (<see cref="Size"/> gives it back). Returns the grip, already in the grid.
    /// </summary>
    public static ResizeGrip TopRow(Grid grid, RowDefinition row, int index, RowDefinition below, SavedWidth kept, double min, double keepBelow, string name)
    {
        var grip = new ResizeGrip(vertical: true);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grip, name);
        Grid.SetRow(grip, index);
        Grid.SetColumnSpan(grip, 20);
        new Split(grid, () => Pane.Of(row), () => row.ActualHeight + below.ActualHeight, kept, min, double.PositiveInfinity, keepBelow).Drag(grip, +1);
        grid.Children.Add(grip);
        return grip;
    }

    /// <summary>
    /// A panel along the bottom of <paramref name="grid"/> (row <paramref name="index"/>, under <paramref name="above"/>:
    /// the bottom panel, the Git tab's changes): the grip on its top edge sizes it, and its share of the two rows is kept
    /// in <paramref name="kept"/>. Returns the grip, already in the grid.
    /// </summary>
    public static ResizeGrip BottomRow(Grid grid, RowDefinition row, int index, RowDefinition above, SavedWidth kept, double min, double keepAbove, string name)
    {
        var grip = new ResizeGrip(vertical: true) { VerticalAlignment = VerticalAlignment.Top };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grip, name);
        Grid.SetRow(grip, index);
        Grid.SetColumnSpan(grip, 20);
        new Split(grid, () => Pane.Of(row), () => row.ActualHeight + above.ActualHeight, kept, min, double.PositiveInfinity, keepAbove).Drag(grip, -1);
        grid.Children.Add(grip);
        return grip;
    }

    /// <summary>
    /// A pane's size when its page sets it (built, unfolded, opened): the pixels its share gave it last, a size kept in
    /// pixels before shares, else <paramref name="fallback"/>. The grid's next size change puts it at its share.
    /// </summary>
    public static GridLength Size(SavedWidth kept, GridLength fallback) =>
        kept.Pixels is { } px ? new GridLength(px)
        : kept.Share is null && kept.Value is { } old ? new GridLength(old)
        : fallback;

    /// <summary>A list column's width: <see cref="Size"/>, with <paramref name="fallback"/> and old pixels within the limits.</summary>
    public static GridLength ColumnWidth(SavedWidth kept, double fallback, double min, double max) =>
        kept.Pixels is { } px ? new GridLength(px)
        : new GridLength(Math.Clamp(kept.Share is null ? kept.Value ?? fallback : fallback, min, max));

    /// <summary>
    /// A drag on the grip: <paramref name="start"/> gives the size when it begins, <paramref name="move"/> gets that
    /// size and how far the pointer has moved since (px, right or down is +), <paramref name="done"/> runs when it ends.
    /// </summary>
    public void Drag(UIElement relativeTo, Func<double> start, Action<double, double> move, Action done)
    {
#if CREW_TEST
        Drags.AddOrUpdate(this, by => { move(start(), by); done(); });
#endif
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

    /// <summary>A column or a row: the same to a split.</summary>
    private sealed record Pane(Func<GridLength> Get, Action<GridLength> Set, Func<double> Actual)
    {
        public static Pane? Of(ColumnDefinition? c) => c is null ? null : new(() => c.Width, w => c.Width = w, () => c.ActualWidth);

        public static Pane? Of(RowDefinition? r) => r is null ? null : new(() => r.Height, h => r.Height = h, () => r.ActualHeight);
    }

    /// <summary>
    /// The pane a grip sizes, in pixels, and its share of <c>total</c> (the grid's width for a column; the two rows a line
    /// divides for a row). A drag sets both. When the grid changes size, the pane takes its share of the new size: each
    /// pane on its own, so dragging one line never moves another. A pane with no share yet (its first look, a size kept
    /// in pixels before shares) keeps its pixels and takes the share they make; one at a star default needs none.
    /// </summary>
    private sealed class Split
    {
        private readonly Grid _grid;
        private readonly Func<Pane?> _pane;
        private readonly Func<double> _total;
        private readonly SavedWidth _kept;
        private readonly double _min, _max, _keep;

        public Split(Grid grid, Func<Pane?> pane, Func<double> total, SavedWidth kept, double min, double max, double keep)
        {
            _grid = grid;
            _pane = pane;
            _total = total;
            _kept = kept;
            _min = min;
            _max = max;
            _keep = keep;
            grid.SizeChanged += (_, _) => Follow();
        }

        /// <summary>The grid changed size (its first layout, maximize, another screen): the pane takes its share of it.</summary>
        private void Follow()
        {
            var total = _total();
            if (total <= 0 || _pane() is not { } p) return;
            var now = p.Get();
            if (_kept.Share is not { } share)
            {
                if (now.IsAbsolute && p.Actual() > 0) _kept.Remember(p.Actual() / total);
                return;
            }
            var size = PaneShare.Scaled(share, total, _min, _keep);
            _kept.Pixels = size;
            if (now.IsAuto || now.IsAbsolute && now.Value <= 0) return; // folded or closed: it opens at this size
            if (now.IsStar || Math.Abs(now.Value - size) > 0.5) p.Set(new GridLength(size));
        }

        /// <summary>Wires the grip: <paramref name="sign"/> +1 when right or down makes the pane bigger, -1 when left or up does.</summary>
        public void Drag(ResizeGrip grip, int sign) =>
            grip.Drag(_grid, () => _pane()?.Actual() ?? 0,
                (start, moved) => Set(total => PaneShare.Dragged(start, sign * moved, total, _min, _max, _keep)),
                Save);

        /// <summary>A double-click's size (the list whole), within the drag's limits.</summary>
        public void Fit(double want)
        {
            Set(total => PaneShare.Within(want, total, _min, _max, _keep));
            Save();
        }

        private void Set(Func<double, double> size)
        {
            var total = _total();
            if (total <= 0 || _pane() is not { } p) return;
            var px = size(total);
            p.Set(new GridLength(px));
            _kept.Pixels = px;
            _kept.Remember(px / total);
        }

        private void Save()
        {
            if (_kept.Share is { } share) _kept.SaveShare(share);
        }
    }
}

/// <summary>
/// A size the user dragged, kept in LocalState (one small file each), read the first time it's asked for: a
/// <see cref="Share"/> ("31.5%": of the page's width for a column, of the two rows a line divides, of the page for a
/// panel over it). A file from before shares holds pixels (<see cref="Value"/>), shown once and turned into a share.
/// The Git tab keeps its fold flags the same way (<see cref="Value"/>, <see cref="Save"/>).
/// </summary>
internal sealed class SavedWidth(string file)
{
    private double? _share, _value;
    private bool _read;

    public double? Share
    {
        get
        {
            Read();
            return _share;
        }
    }

    public double? Value
    {
        get
        {
            Read();
            return _value;
        }
    }

    /// <summary>The pixels its share gave the pane last (this run), for a page that sets the size again (unfolds, opens).</summary>
    public double? Pixels { get; set; }

    /// <summary>A share in memory only (a pane's first look, or a drag still going): the file keeps what was dragged.</summary>
    public void Remember(double share)
    {
        Read();
        _share = share;
    }

    /// <summary>Writes the share (after a drag ends).</summary>
    public void SaveShare(double share)
    {
        Remember(share);
        Write(PaneShare.Format(share));
    }

    /// <summary>Writes a plain number (the Git tab's fold flags).</summary>
    public void Save(double value)
    {
        Read();
        _value = value;
        _share = null;
        Write(Math.Round(value).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private void Read()
    {
        if (_read) return;
        _read = true;
        try
        {
            var path = Path();
            if (System.IO.File.Exists(path)) (_share, _value) = PaneShare.Parse(System.IO.File.ReadAllText(path));
        }
        catch (System.IO.IOException) { }
    }

    private void Write(string text)
    {
        try { System.IO.File.WriteAllText(Path(), text); }
        catch (System.IO.IOException ex) { Log.Write($"{file}: " + ex.Message); }
    }

    private string Path() => System.IO.Path.Combine(Paths.LocalState, file);
}
