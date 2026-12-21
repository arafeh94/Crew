using Crew.App.Services;
using Crew.Core.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;
using Windows.System;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The widget launcher, as macOS's Launchpad or Ubuntu's Show Applications: a layer over the whole window right of the
/// sidebar (the tab strip and the page), on the page colour, with a large search box at the top and every installed
/// widget as a large tile (its icon in a rounded square, its name under it) in a centred grid whose columns follow the
/// window's width, the Marketplace last. The sidebar stays usable beside it; its launcher button opens and closes it.
/// <para>
/// Typing searches (<see cref="LauncherTiles"/>: by name, best match first), the arrows move a highlight through the
/// tiles, Enter opens the highlighted tile (the first match while typing), Esc clears the search and then closes, and a
/// click on the empty background closes. A tile opens its widget and closes the launcher; its right-click (or the pin on
/// hover) pins it as a tab pins (<see cref="TilePin"/>). The widget on screen is the picked tile
/// (<see cref="WindowHelpers.PickedMark"/>).
/// </para>
/// One tile per widget, built the first time it shows and kept by id: opening again, a search or a pin only re-arranges
/// the kept tiles or changes one in place. It fades and grows slightly in (150 ms) and out, on the GPU.
/// </summary>
public sealed class WidgetLauncher
{
    private const double TileWidth = 132, TileHeight = 150, Gap = 12, IconBox = 80, IconSize = 44;

    private readonly Action<string> _open;
    private readonly Action _marketplace;
    private readonly Func<string, bool> _pinned;
    private readonly Action<string, bool> _setPinned;
    private readonly string _pinLabel, _unpinLabel;

    private readonly Grid _root;
    private readonly ScaleTransform _zoom = new() { ScaleX = 1, ScaleY = 1 };
    private readonly TextBox _search = new()
    {
        PlaceholderText = "Search",
        FontSize = 16,
        Padding = new Thickness(0, 11, 0, 11), // SearchField adds the room at the sides
        CornerRadius = new CornerRadius(10),
        VerticalContentAlignment = VerticalAlignment.Center,
        IsSpellCheckEnabled = false,
    };
    private readonly Grid _searchField;
    private readonly ScrollViewer _scroll;
    private readonly TileGrid _grid = new() { CellWidth = TileWidth, CellHeight = TileHeight, Gap = Gap, MaxColumns = 7 };
    private readonly TextBlock _noMatch;
    private readonly SolidColorBrush _clear = new(Microsoft.UI.Colors.Transparent);
    private readonly SolidColorBrush _ring = Theme.B(Theme.Current.Accent);

    /// <summary>Every tile built so far, by widget id (and <see cref="LauncherTiles.Marketplace"/>).</summary>
    private readonly Dictionary<string, Tile> _tiles = new(StringComparer.Ordinal);
    private IReadOnlyList<(string Id, string Name, string Glyph)> _widgets = [];
    /// <summary>The tiles shown now, in order, by id.</summary>
    private IReadOnlyList<string> _order = [];
    private int _lit = -1;
    private Tile? _litTile;
    private Tile? _pickedTile;
    private Storyboard? _motion;
    private FrameworkElement? _focusBefore;

    /// <summary>One widget's tile: its card (the clickable, highlighted element), icon, name and picked mark.</summary>
    private sealed class Tile(Border card, FontIcon icon, TextBlock name, Grid picked)
    {
        public Border Card { get; } = card;
        public FontIcon Icon { get; } = icon;
        public TextBlock Name { get; } = name;
        public Grid Picked { get; } = picked;

        /// <summary>A renamed widget or a new icon changes the kept tile in place.</summary>
        public void Show(string label, string glyph)
        {
            if (Name.Text != label)
            {
                Name.Text = label;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Card, label);
            }
            if (Icon.Glyph != glyph) Icon.Glyph = glyph;
        }
    }

    /// <param name="open">Opens a widget (its tab), after the launcher starts closing.</param>
    /// <param name="marketplace">Opens the Marketplace (the last tile).</param>
    /// <param name="pinned">Whether a widget is pinned (asked as its pin or menu shows).</param>
    /// <param name="setPinned">Pins or unpins a widget; the launcher stays open.</param>
    public WidgetLauncher(Action<string> open, Action marketplace, Func<string, bool> pinned, Action<string, bool> setPinned,
        string pinLabel, string unpinLabel)
    {
        _open = open;
        _marketplace = marketplace;
        _pinned = pinned;
        _setPinned = setPinned;
        _pinLabel = pinLabel;
        _unpinLabel = unpinLabel;
        var p = Theme.Current;

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_search, "Search widgets");
        _searchField = SearchField(_search);
        foreach (var icon in _searchField.Children.OfType<FontIcon>()) icon.FontSize = 15; // the box is taller than most
        _searchField.Width = 480;
        _searchField.HorizontalAlignment = HorizontalAlignment.Center;
        _searchField.Margin = new Thickness(24, 72, 24, 20); // clear of the title bar, which drags the window
        _noMatch = new TextBlock
        {
            Text = "No match",
            FontSize = 14,
            Foreground = Theme.B(p.Text3),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 12),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        Grid.SetRow(_noMatch, 1);

        _grid.HorizontalAlignment = HorizontalAlignment.Center;
        _grid.VerticalAlignment = VerticalAlignment.Top;
        _scroll = new ScrollViewer
        {
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new Grid { Padding = new Thickness(40, 4, 40, 48), Children = { _grid } },
        };
        Grid.SetRow(_scroll, 2);
        _search.TextChanged += (_, _) =>
        {
            Arrange();
            _scroll.ChangeView(null, 0, null, disableAnimation: true); // the best match is at the top
        };

        var body = new Grid
        {
            RenderTransform = _zoom,
            RenderTransformOrigin = new Point(0.5, 0.3),
            Children = { _searchField, _noMatch, _scroll },
        };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _root = new Grid
        {
            Background = Theme.B(p.Page, 0xFA), // the page, almost solid: what's behind barely shows
            Visibility = Visibility.Collapsed,
            Opacity = 0,
            Children = { body },
        };
        _root.PreviewKeyDown += OnKey;
        // A click on the empty background (between and around the tiles, beside the search) closes.
        _root.Tapped += (_, e) =>
        {
            if (e.Handled || Inside(e.OriginalSource as DependencyObject)) return;
            e.Handled = true;
            Close();
        };
    }

    /// <summary>The layer: over the tab strip and the page, right of the sidebar (MainWindow's root grid).</summary>
    public UIElement Root => _root;

    public bool IsOpen { get; private set; }

    /// <summary>
    /// Opens over the window with every installed widget (<paramref name="widgets"/>: id, name, icon), the one on screen
    /// (<paramref name="shown"/>) picked, the search empty and focused.
    /// </summary>
    public void Show(IReadOnlyList<(string Id, string Name, string Glyph)> widgets, string shown)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        _widgets = widgets;
        var built = Sync();
        var buildMs = watch.ElapsedMilliseconds;
        Pick(shown);
        _search.Text = "";
        Arrange();
        _scroll.ChangeView(null, 0, null, disableAnimation: true);
        if (built > 0)
        {
            // The first opening builds the tiles; logged once they are laid out, so slowness shows in crew.log.
            void Laid(object? sender, object e)
            {
                _grid.LayoutUpdated -= Laid;
                Log.Write($"timing: widget launcher built {built} of {_tiles.Count} tiles in {buildMs} ms, shown in {watch.ElapsedMilliseconds} ms");
            }
            _grid.LayoutUpdated += Laid;
        }
        if (IsOpen) return;
        IsOpen = true;
        _focusBefore = _root.XamlRoot is { } xamlRoot ? FocusManager.GetFocusedElement(xamlRoot) as FrameworkElement : null;
        _root.IsHitTestVisible = true; // opened while being prepared
        _root.Visibility = Visibility.Visible;
        Animate(open: true);
        // Typing searches at once. The first time, the box has no template until it is laid out: once it is.
        if (!_search.Focus(FocusState.Programmatic))
            _root.DispatcherQueue.TryEnqueue(() => { if (IsOpen) _search.Focus(FocusState.Programmatic); });
    }

    /// <summary>
    /// Builds the tiles ahead, while Crew is idle after it starts, and lays them out once unseen (WinUI applies their
    /// templates on the first layout), so the first opening only shows them: built on that click it took ~0.9 s.
    /// Nothing happens while it is open; a later opening builds only widgets installed since.
    /// </summary>
    public void Prepare(IReadOnlyList<(string Id, string Name, string Glyph)> widgets)
    {
        if (IsOpen) return;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        _widgets = widgets;
        var built = Sync();
        if (built == 0) return;
        var buildMs = watch.ElapsedMilliseconds;
        // Laid out at no opacity and not hit: unseen, and clicks go through to the page.
        _root.Opacity = 0;
        _root.IsHitTestVisible = false;
        _root.Visibility = Visibility.Visible;
        Arrange();
        void Laid(object? sender, object e)
        {
            _grid.LayoutUpdated -= Laid;
            _root.IsHitTestVisible = true;
            if (!IsOpen) _root.Visibility = Visibility.Collapsed;
            Log.Write($"timing: widget launcher prepared {built} tiles in {buildMs} ms, laid out in {watch.ElapsedMilliseconds} ms");
        }
        _grid.LayoutUpdated += Laid;
    }

    /// <summary>Closes (fading out), giving the focus back to what had it before.</summary>
    public void Close()
    {
        if (!IsOpen) return;
        IsOpen = false;
        Light(-1);
        // Before the fade, so typing stops going into the search at once.
        if (_focusBefore is { IsLoaded: true } before && !ReferenceEquals(before, _search)) before.Focus(FocusState.Programmatic);
        _focusBefore = null;
        Animate(open: false);
    }

    /// <summary>Fades and scales the launcher in (150 ms, easing out) or out (110 ms, easing in), or at once with animations off.</summary>
    private void Animate(bool open)
    {
        _motion?.Stop();
        _motion = null;
        // The values it ends on are its own (a Stop goes back to them), the animation runs from where it starts.
        _root.Opacity = open ? 1 : 0;
        _zoom.ScaleX = _zoom.ScaleY = open ? 1 : 0.98;
        if (!new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
        {
            if (!open) _root.Visibility = Visibility.Collapsed;
            return;
        }
        var time = new Duration(TimeSpan.FromMilliseconds(open ? 150 : 110));
        var ease = new CubicEase { EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseIn };
        DoubleAnimation Run(DependencyObject target, string property, double from, double to)
        {
            var a = new DoubleAnimation { From = from, To = to, Duration = time, EasingFunction = ease };
            Storyboard.SetTarget(a, target);
            Storyboard.SetTargetProperty(a, property);
            return a;
        }
        var motion = _motion = new Storyboard
        {
            Children =
            {
                Run(_root, "Opacity", open ? 0 : 1, open ? 1 : 0),
                Run(_zoom, "ScaleX", open ? 0.97 : 1, open ? 1 : 0.98),
                Run(_zoom, "ScaleY", open ? 0.97 : 1, open ? 1 : 0.98),
            },
        };
        motion.Completed += (_, _) =>
        {
            if (!ReferenceEquals(_motion, motion)) return;
            _motion = null;
            if (!IsOpen) _root.Visibility = Visibility.Collapsed;
        };
        motion.Begin();
    }

    /// <summary>
    /// Builds the tiles of widgets that have none yet (and the Marketplace's), in the order they show without a search,
    /// changes the kept ones whose name or icon changed, and drops those of widgets no longer installed. Returns how many
    /// it built.
    /// </summary>
    private int Sync()
    {
        var built = 0;
        var widgets = new Dictionary<string, (string Name, string Glyph)>(StringComparer.Ordinal);
        foreach (var (id, name, glyph) in _widgets) widgets.TryAdd(id, (name, glyph));
        foreach (var id in LauncherTiles.Show(widgets.Select(w => (w.Key, w.Value.Name)), ""))
        {
            var (name, glyph) = id == LauncherTiles.Marketplace ? ("Marketplace", "\uE710") : widgets[id];
            if (_tiles.TryGetValue(id, out var kept)) kept.Show(name, glyph);
            else
            {
                AddTile(id, name, glyph);
                built++;
            }
        }
        foreach (var gone in _tiles.Keys.Where(id => id != LauncherTiles.Marketplace && !widgets.ContainsKey(id)).ToList())
        {
            var tile = _tiles[gone];
            if (ReferenceEquals(_litTile, tile)) _litTile = null;
            if (ReferenceEquals(_pickedTile, tile)) _pickedTile = null;
            _grid.Children.Remove(tile.Card);
            _tiles.Remove(gone);
        }
        return built;
    }

    private void AddTile(string id, string name, string glyph)
    {
        var tile = NewTile(id, name, glyph);
        _tiles[id] = tile;
        _grid.Children.Add(tile.Card);
    }

    /// <summary>
    /// One tile: the icon large in a rounded square in the card colour, the name under it (two lines at most, its full
    /// name on a long hover when cut), the picked mark under both and, for a widget, its pin.
    /// </summary>
    private Tile NewTile(string id, string name, string glyph)
    {
        var p = Theme.Current;
        var marketplace = id == LauncherTiles.Marketplace;
        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = marketplace ? 32 : IconSize, // + is a lighter mark than a widget's icon
            Foreground = Theme.B(marketplace ? p.Text2 : p.Text1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var square = new Border
        {
            Width = IconBox,
            Height = IconBox,
            CornerRadius = new CornerRadius(20),
            Background = Theme.B(p.Card),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = icon,
        };
        var label = new TextBlock
        {
            Text = name,
            FontSize = 13,
            Foreground = Theme.B(p.Text1),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var picked = PickedMark(radius: 12, inset: 24);
        var content = new Grid
        {
            Children =
            {
                picked,
                new StackPanel
                {
                    Spacing = 10,
                    Margin = new Thickness(8, 14, 8, 8),
                    VerticalAlignment = VerticalAlignment.Top,
                    Children = { square, label },
                },
            },
        };
        var card = new Border
        {
            Width = TileWidth,
            Height = TileHeight,
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(2), // the keyboard's highlight, clear until lit
            BorderBrush = _clear,
            Background = _clear,
            Child = content,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card, name);
        // Cut to two lines: the full name on a long hover (no hint that repeats a name shown whole).
        label.IsTextTrimmedChanged += (_, _) => Hint(card, label.IsTextTrimmed ? label.Text : "");
        Button? pin = null;
        if (!marketplace)
        {
            pin = TilePin.Attach(card, () => _pinned(id), () => _setPinned(id, !_pinned(id)), _pinLabel, _unpinLabel);
            pin.Margin = new Thickness(0, 6, 6, 0);
            content.Children.Add(pin);
            // The menu's pick leaves the launcher open: typing goes on into the search.
            if (card.ContextFlyout is { } menu) menu.Closed += (_, _) => { if (IsOpen) _search.Focus(FocusState.Programmatic); };
        }
        Pressable(card, () => Run(id), pin is null ? [] : new FrameworkElement[] { pin });
        card.Tapped += (_, e) => e.Handled = true; // a tile, not the background
        return new Tile(card, icon, label, picked);
    }

    /// <summary>Opens a tile: closes the launcher, then opens the widget or the Marketplace.</summary>
    private void Run(string id)
    {
        if (!IsOpen) return;
        Close();
        if (id == LauncherTiles.Marketplace) _marketplace();
        else _open(id);
    }

    /// <summary>The widget on screen gets the picked mark; the tile that had it loses it.</summary>
    private void Pick(string shown)
    {
        var tile = shown.Length > 0 && _tiles.TryGetValue(shown, out var t) ? t : null;
        if (ReferenceEquals(tile, _pickedTile)) return;
        if (_pickedTile is not null) _pickedTile.Picked.Visibility = Visibility.Collapsed;
        _pickedTile = tile;
        if (tile is not null) tile.Picked.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// Shows the kept tiles the search leaves, in <see cref="LauncherTiles"/>' order (only those that change move), and
    /// lights the first while something is typed: what Enter opens.
    /// </summary>
    private void Arrange()
    {
        var typed = _search.Text.Trim().Length > 0;
        _order = LauncherTiles.Show(_widgets.Select(w => (w.Id, w.Name)), _search.Text);
        var shown = new HashSet<string>(_order, StringComparer.Ordinal);
        foreach (var (id, tile) in _tiles)
        {
            var v = shown.Contains(id) ? Visibility.Visible : Visibility.Collapsed;
            if (tile.Card.Visibility != v) tile.Card.Visibility = v;
        }
        _grid.Order = [.. _order.Where(_tiles.ContainsKey).Select(id => (UIElement)_tiles[id].Card)];
        // Screen readers count the tiles in the order shown (the grid's children stay in the order they were built).
        for (var i = 0; i < _grid.Order.Count; i++)
        {
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetPositionInSet(_grid.Order[i], i + 1);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetSizeOfSet(_grid.Order[i], _grid.Order.Count);
        }
        _noMatch.Visibility = typed && _order.Count <= 1 ? Visibility.Visible : Visibility.Collapsed;
        Light(typed ? 0 : -1);
    }

    /// <summary>Highlights the tile at <paramref name="at"/> in the order shown (-1: none): a ring in the accent.</summary>
    private void Light(int at)
    {
        var tile = at >= 0 && at < _order.Count && _tiles.TryGetValue(_order[at], out var t) ? t : null;
        _lit = tile is null ? -1 : at;
        if (ReferenceEquals(tile, _litTile)) return;
        if (_litTile is not null) _litTile.Card.BorderBrush = _clear;
        _litTile = tile;
        if (tile is not null) tile.Card.BorderBrush = _ring;
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (!IsOpen) return;
        switch (e.Key)
        {
            case VirtualKey.Escape:
                if (_search.Text.Length > 0) _search.Text = ""; // the search first, as the board's
                else Close();
                break;
            case VirtualKey.Enter:
                if (_lit >= 0 && _lit < _order.Count) Run(_order[_lit]);
                break;
            case VirtualKey.Left: Move(-1, 0); break;
            case VirtualKey.Right: Move(1, 0); break;
            case VirtualKey.Up: Move(0, -1); break;
            case VirtualKey.Down: Move(0, 1); break;
            case VirtualKey.Tab: break; // the focus stays in the launcher, not on the page under it
            default: return;
        }
        e.Handled = true;
    }

    private void Move(int dx, int dy)
    {
        Light(LauncherTiles.Move(_lit, _order.Count, _grid.Columns, dx, dy));
        _litTile?.Card.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true });
    }

    /// <summary>The click was on the search or the scroll bar, not the background (a tile's click never comes here).</summary>
    private bool Inside(DependencyObject? source)
    {
        for (var n = source; n is not null && !ReferenceEquals(n, _root); n = VisualTreeHelper.GetParent(n))
            if (ReferenceEquals(n, _searchField) || n is ScrollBar) return true;
        return false;
    }

    /// <summary>
    /// The tiles in rows of equal cells: as many columns as fit the width (at most <see cref="MaxColumns"/>), the rows
    /// centred, in <see cref="Order"/>; tiles not in it take no room. Few tiles (a search) are a short row, centred too.
    /// </summary>
    private sealed partial class TileGrid : Panel
    {
        public double CellWidth { get; init; }
        public double CellHeight { get; init; }
        public double Gap { get; init; }
        public int MaxColumns { get; init; } = 7;

        /// <summary>The tiles shown, in order. Set it, and the grid lays them out again.</summary>
        public IReadOnlyList<UIElement> Order
        {
            get => _order;
            set
            {
                _order = value;
                InvalidateMeasure();
                InvalidateArrange();
            }
        }
        private IReadOnlyList<UIElement> _order = [];

        /// <summary>The tiles to a row in the last layout: where Up and Down go.</summary>
        public int Columns { get; private set; } = 1;

        /// <summary>The columns the width took at the last measure: the arrange keeps them (it can get a hair less).</summary>
        private int _fit = 1;

        private int Fit(double width) =>
            double.IsInfinity(width) || double.IsNaN(width) ? MaxColumns
            : Math.Clamp((int)Math.Floor((width + Gap + 0.5) / (CellWidth + Gap)), 1, MaxColumns);

        private double WidthOf(int columns) => columns * CellWidth + (columns - 1) * Gap;

        protected override Size MeasureOverride(Size available)
        {
            var cell = new Size(CellWidth, CellHeight);
            foreach (var child in Children) child.Measure(cell);
            _fit = Fit(available.Width);
            var count = _order.Count;
            if (count == 0) return new Size(0, 0);
            var columns = Math.Min(_fit, count);
            var rows = (count + columns - 1) / columns;
            return new Size(WidthOf(columns), rows * CellHeight + (rows - 1) * Gap);
        }

        protected override Size ArrangeOverride(Size final)
        {
            var count = _order.Count;
            var columns = Math.Max(1, Math.Min(_fit, count));
            Columns = columns;
            var left = Math.Max(0, (final.Width - WidthOf(columns)) / 2);
            var placed = new HashSet<UIElement>();
            for (var i = 0; i < count; i++)
            {
                var child = _order[i];
                placed.Add(child);
                child.Arrange(new Rect(left + i % columns * (CellWidth + Gap), i / columns * (CellHeight + Gap), CellWidth, CellHeight));
            }
            foreach (var child in Children)
                if (!placed.Contains(child)) child.Arrange(new Rect(0, 0, 0, 0));
            return final;
        }
    }
}
