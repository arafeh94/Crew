using Crew.App.Services;
using Crew.Core.Layout;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>
/// A line to drag between two panes (a list beside its content, the Git tab's panels, Home's side panel, the bottom
/// panel, the slide-in panel's left edge): invisible, shown only by the resize cursor. Left or right, or up or down when
/// <c>vertical</c>. A size is a share, not pixels (<see cref="PaneShare"/>): the dragged pane is a star weight against
/// the star pane beside it, so a bigger or smaller window (maximize, another screen) keeps the same proportions.
/// <see cref="SavedWidth"/> keeps the share.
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
    /// drags it, at least <paramref name="min"/>, to <paramref name="max"/> at most, always leaving the star column
    /// beside it <paramref name="keepRight"/> px; its share is kept in <paramref name="kept"/>; with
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
        var split = new Split(grid, () => Pane.Of(column()), () => Pane.Of(StarBeside(grid, column(), after: true)), kept, min);
        split.Drag(grip, +1, max, keepRight);
        // A double-click: the width that shows the list whole, when the list can tell (the diff's longest file name).
        if (fit is not null)
            grip.DoubleTapped += (_, e) =>
            {
                e.Handled = true;
                split.Fit(fit(), max, keepRight);
            };
        grid.Children.Add(grip);
        return grip;
    }

    /// <summary>
    /// A panel on the right of <paramref name="grid"/> (Git's assistant, Home's side panel), in column
    /// <paramref name="index"/>: a grip on its left edge drags it, at least <paramref name="min"/>, to
    /// <paramref name="max"/> at most, always leaving the star column beside it <paramref name="keepLeft"/> px; its share
    /// is kept in <paramref name="kept"/>. Returns the grip, already in the grid.
    /// </summary>
    public static ResizeGrip RightColumn(Grid grid, ColumnDefinition column, int index, SavedWidth kept, double min, double max, double keepLeft, string name)
    {
        var grip = new ResizeGrip { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-4, -3, 0, -3) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grip, name);
        Grid.SetColumn(grip, index);
        Grid.SetRowSpan(grip, 20);
        new Split(grid, () => Pane.Of(column), () => Pane.Of(StarBeside(grid, column, after: false)), kept, min).Drag(grip, -1, max, keepLeft);
        grid.Children.Add(grip);
        return grip;
    }

    /// <summary>
    /// A row over another (Git's commit graph over the commit), row <paramref name="index"/> over the star row
    /// <paramref name="below"/>: a grip on its bottom edge drags the line between them, each keeping at least
    /// <paramref name="min"/> / <paramref name="keepBelow"/> px; its share is kept in <paramref name="kept"/>
    /// (<see cref="Size"/> gives it back). Returns the grip, already in the grid.
    /// </summary>
    public static ResizeGrip TopRow(Grid grid, RowDefinition row, int index, RowDefinition below, SavedWidth kept, double min, double keepBelow, string name)
    {
        var grip = new ResizeGrip(vertical: true);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grip, name);
        Grid.SetRow(grip, index);
        Grid.SetColumnSpan(grip, 20);
        new Split(grid, () => Pane.Of(row), () => Pane.Of(below), kept, min).Drag(grip, +1, double.PositiveInfinity, keepBelow);
        grid.Children.Add(grip);
        return grip;
    }

    /// <summary>
    /// A panel along the bottom of <paramref name="grid"/> (row <paramref name="index"/>, under the star row
    /// <paramref name="above"/>: the bottom panel, the Git tab's changes): the grip on its top edge sizes it, and its
    /// share is kept in <paramref name="kept"/>. Returns the grip, already in the grid.
    /// </summary>
    public static ResizeGrip BottomRow(Grid grid, RowDefinition row, int index, RowDefinition above, SavedWidth kept, double min, double keepAbove, string name)
    {
        var grip = new ResizeGrip(vertical: true) { VerticalAlignment = VerticalAlignment.Top };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grip, name);
        Grid.SetRow(grip, index);
        Grid.SetColumnSpan(grip, 20);
        new Split(grid, () => Pane.Of(row), () => Pane.Of(above), kept, min).Drag(grip, -1, double.PositiveInfinity, keepAbove);
        grid.Children.Add(grip);
        return grip;
    }

    /// <summary>
    /// A pane's size: the share the user dragged (a star weight, against a 1* pane beside it), a size kept in pixels
    /// before shares, else <paramref name="fallback"/>. A size in pixels becomes its share once laid out.
    /// </summary>
    public static GridLength Size(SavedWidth kept, GridLength fallback) =>
        kept.Share is { } share ? Star(share) : kept.Value is { } px ? new GridLength(px) : fallback;

    /// <summary>A list column's width: <see cref="Size"/>, with <paramref name="fallback"/> pixels and old pixels within the limits.</summary>
    public static GridLength ColumnWidth(SavedWidth kept, double fallback, double min, double max) =>
        kept.Share is { } share ? Star(share) : new(Math.Clamp(kept.Value ?? fallback, min, max));

    private static GridLength Star(double share) => new(PaneShare.Weight(share), GridUnitType.Star);

    /// <summary>The nearest star column after (or before) <paramref name="pane"/>: the one that takes the rest.</summary>
    private static ColumnDefinition? StarBeside(Grid grid, ColumnDefinition? pane, bool after)
    {
        if (pane is null) return null;
        var columns = grid.ColumnDefinitions;
        var at = columns.IndexOf(pane);
        if (at < 0) return null;
        var step = after ? 1 : -1;
        for (var i = at + step; i >= 0 && i < columns.Count; i += step)
            if (columns[i].Width.IsStar) return columns[i];
        return null;
    }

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

    /// <summary>A column or a row: the same to a split.</summary>
    private sealed record Pane(DependencyObject Definition, DependencyProperty SizeProperty, Func<GridLength> Get, Action<GridLength> Set,
        Func<double> Actual, Action<double> Least)
    {
        public static Pane? Of(ColumnDefinition? c) => c is null ? null
            : new(c, ColumnDefinition.WidthProperty, () => c.Width, w => c.Width = w, () => c.ActualWidth, m => c.MinWidth = m);

        public static Pane? Of(RowDefinition? r) => r is null ? null
            : new(r, RowDefinition.HeightProperty, () => r.Height, h => r.Height = h, () => r.ActualHeight, m => r.MinHeight = m);
    }

    /// <summary>
    /// The pane a grip sizes and the star pane beside it that takes the rest. The pane is a star weight for its share,
    /// so WinUI keeps the proportion at any window size. One still in pixels (its first look, a size kept before shares,
    /// a panel opened at a default) becomes its share once both are laid out, at the size it shows.
    /// </summary>
    private sealed class Split
    {
        private readonly Grid _grid;
        private readonly Func<Pane?> _pane, _beside;
        private readonly SavedWidth _kept;
        private readonly double _min;
        private DependencyObject? _watched;
        private bool _waiting;

        public Split(Grid grid, Func<Pane?> pane, Func<Pane?> beside, SavedWidth kept, double min)
        {
            _grid = grid;
            _pane = pane;
            _beside = beside;
            _kept = kept;
            _min = min;
            grid.SizeChanged += (_, _) => Settle(); // its first layout, a page shown again, a rebuilt column
            Watch();
        }

        /// <summary>A pane in pixels becomes its share of the two, at the sizes they have now.</summary>
        private void Settle()
        {
            Watch();
            if (_pane() is not { } p || _beside() is not { } b || !p.Get().IsAbsolute) return;
            double size = p.Actual(), other = b.Actual();
            if (size <= 0 || other <= 0) return;
            Apply(PaneShare.Of(size, other));
        }

        /// <summary>Gives the pane <paramref name="share"/> of the two (in memory; a drag's end writes it).</summary>
        private void Apply(double share)
        {
            if (_pane() is not { } p || _beside() is not { } b) return;
            _kept.Remember(share);
            var beside = b.Get();
            p.Set(new GridLength(PaneShare.Weight(share, beside.IsStar ? beside.Value : 1), GridUnitType.Star));
        }

        /// <summary>
        /// Follows the pane's size as its page sets it (folded to Auto, closed to 0, opened in pixels): held at its least
        /// only while it's a share, so a folded strip stays narrow, and turned into its share after the next layout when
        /// it's pixels.
        /// </summary>
        private void Watch()
        {
            if (_pane() is not { } p || ReferenceEquals(p.Definition, _watched)) return;
            _watched = p.Definition;
            p.Definition.RegisterPropertyChangedCallback(p.SizeProperty, (_, _) => Changed(p));
            Changed(p);
        }

        private void Changed(Pane p)
        {
            var size = p.Get();
            p.Least(size.IsStar ? _min : 0);
            if (size.IsAbsolute && size.Value > 0) SettleAfterLayout();
        }

        private void SettleAfterLayout()
        {
            if (_waiting) return;
            _waiting = true;
            EventHandler<object>? once = null;
            once = (_, _) =>
            {
                _grid.LayoutUpdated -= once;
                _waiting = false;
                Settle();
            };
            _grid.LayoutUpdated += once;
        }

        /// <summary>
        /// Wires the grip: <paramref name="sign"/> +1 when right or down makes the pane bigger, -1 when left or up does.
        /// The pane stays within its least and <paramref name="max"/>, leaving the pane beside it <paramref name="keep"/>.
        /// </summary>
        public void Drag(ResizeGrip grip, int sign, double max, double keep)
        {
            double pair = 0;
            grip.Drag(_grid,
                () =>
                {
                    var size = _pane()?.Actual() ?? 0;
                    pair = size + (_beside()?.Actual() ?? 0);
                    return size;
                },
                (start, moved) =>
                {
                    if (pair <= 0) return;
                    var size = PaneShare.Dragged(start, sign * moved, pair, _min, max, keep);
                    Apply(PaneShare.Of(size, pair - size));
                },
                Save);
        }

        /// <summary>A double-click's size (the list whole), within the drag's limits.</summary>
        public void Fit(double want, double max, double keep)
        {
            if (_pane() is not { } p || _beside() is not { } b) return;
            var pair = p.Actual() + b.Actual();
            if (pair <= 0) return;
            var size = Math.Clamp(want, _min, Math.Max(_min, Math.Min(max, pair - keep)));
            Apply(PaneShare.Of(size, pair - size));
            Save();
        }

        private void Save()
        {
            if (_kept.Share is { } share) _kept.SaveShare(share);
        }
    }
}

/// <summary>
/// A size the user dragged, kept in LocalState (one small file each), read the first time it's asked for: a
/// <see cref="Share"/> ("31.5%": of the two panes a line divides, or of the page for a panel over it). A file from
/// before shares holds pixels (<see cref="Value"/>), shown once and turned into a share. The Git tab keeps its fold
/// flags the same way (<see cref="Value"/>, <see cref="Save"/>).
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
