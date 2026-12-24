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
/// The widget launcher, laid out as Ubuntu's Show Applications: a layer over the whole window right of the sidebar (the
/// tab strip and the page), with a rounded search box at the top centre and every installed widget as a large icon with
/// its name under it (no box around the tile: a soft rounded fill under the pointer or the keyboard), in pages of as
/// many rows and columns as fit, side by side, with a dot per page at the bottom. The Marketplace is last. The sidebar
/// stays usable beside it; its launcher button opens and closes it.
/// <para>
/// Typing searches (<see cref="LauncherTiles"/>: by name, best match first), the arrows move the highlight (on to the
/// next page at an edge), Page Up / Page Down, the wheel and the dots turn pages, Enter opens the highlighted tile (the
/// first match while typing), Esc clears the search and then closes, and a click on the empty background closes. A tile
/// opens its widget and closes the launcher; its right-click (or the pin on hover) pins it as a tab pins
/// (<see cref="TilePin"/>). The widget on screen has a dot under its name (<see cref="Pick"/>). Auto group (top right)
/// keeps widgets in a folder per kind (<see cref="LauncherLayout.Group"/>).
/// </para>
/// One tile per widget, built the first time it shows and kept by id: opening again, a search or a pin only re-arranges
/// the kept tiles or changes one in place. It fades and grows slightly in (150 ms) and out, on the GPU.
/// </summary>
public sealed class WidgetLauncher
{
    private const double TileWidth = 148, TileHeight = 156, Gap = 6, IconBox = 96, IconSize = 52;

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
        IsSpellCheckEnabled = false,
    };
    private readonly Grid _searchField;
    /// <summary>The pages, side by side in <see cref="_grid"/>, seen one at a time: a canvas (it lets the grid be as wide
    /// as all its pages) clipped to one page, the grid slid along by <see cref="_slide"/>.</summary>
    private readonly Canvas _pager = new();
    private readonly TranslateTransform _slide = new();
    private Storyboard? _sliding;
    private readonly TileGrid _grid = new() { CellWidth = TileWidth, CellHeight = TileHeight, Gap = Gap, MaxColumns = 8 };
    /// <summary>A dot per page, the current one bright; a click turns to its page.</summary>
    private readonly StackPanel _dots = new() { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 28) };
    private int _page;
    private DateTime _turned;
    /// <summary>A dragged tile resting at a page's edge turns the page (again each time it fires while it stays there).</summary>
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _edge;
    private int _edgeTurn;

    // ---- Auto group: a folder per kind of widget (meta.json's "type"), kept so as widgets come and go ----
    private readonly Func<bool> _autoGroup;
    private readonly Action<bool> _setAutoGroup;
    private readonly Func<string, string?> _kindOf;
    private readonly Func<string, string> _colorOf;
    private readonly Button _groupButton;
    private readonly FontIcon _groupIcon = new() { Glyph = "\uE8B7", FontSize = 16 };
    private readonly TextBlock _noMatch;
    private readonly SolidColorBrush _clear = new(Microsoft.UI.Colors.Transparent);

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

    // ---- The owner's arrangement: dragged tiles and folders (LauncherLayout, kept in Settings) ----
    private readonly Func<IEnumerable<LauncherEntry>?> _loadLayout;
    private readonly Action<List<LauncherEntry>> _saveLayout;
    private LauncherLayout? _layout;
    /// <summary>An open folder: the dim layer over the grid, its panel, its name and its own grid of the folder's tiles.</summary>
    private readonly Grid _folderLayer;
    private readonly Border _folderPanel;
    private readonly TextBlock _folderName;
    private readonly TileGrid _folderGrid = new() { CellWidth = TileWidth, CellHeight = TileHeight, Gap = FolderGap, MaxColumns = 4 };
    /// <summary>A folder's mini squares and the room between them (32 + 8 + 32: 12 px all round in the 96 px square).</summary>
    private const double MiniBox = 32, MiniGap = 8;
    /// <summary>An open folder's tiles: more room between them than the grid's.</summary>
    private const double FolderGap = 24;
    private string? _openFolder;
    /// <summary>A press on a tile that may become a drag: the tile's id and where it was pressed.</summary>
    private (string Id, Point At, Point Grab)? _press;
    private string? _drag;
    private string? _mergeTarget;
    /// <summary>The name the tile it would go into had, while it says "New folder".</summary>
    private string? _mergeLabel;
    private string? _dwellOn;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _dwell;
    /// <summary>Resting at an edge: where the others make room (in the order without the dragged tile), after a moment.</summary>
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _place;
    private int _placeAt = -1;
    private int _dropAt = -1;
    private bool _eatClick;
    private Point _pointer;

    /// <summary>One widget's tile: its card (the clickable element), icon, name, running dot and keyboard highlight.</summary>
    private sealed class Tile(Border card, Border square, FontIcon icon, TextBlock name, Grid picked, Border lit, Grid? minis = null)
    {
        public Border Card { get; } = card;
        /// <summary>The keyboard's highlight: the same soft rounded fill the pointer gives (Pressable), under the contents.</summary>
        public Border Lit { get; } = lit;
        /// <summary>The icon's rounded square: what lifts while dragged and grows when a tile can go into it.</summary>
        public Border Square { get; } = square;
        public FontIcon Icon { get; } = icon;
        public TextBlock Name { get; } = name;
        public Grid Picked { get; } = picked;
        /// <summary>A folder's tile: its first four widgets' icons, small, two by two.</summary>
        public Grid? Minis { get; } = minis;
        public TranslateTransform Shift { get; } = new();
        /// <summary>Its pin (a widget's), hidden while it's dragged.</summary>
        public Button? Pin { get; init; }
        /// <summary>The card's contents: what grows while the tile is dragged. Not the card itself, which follows the
        /// pointer by its RenderTransform (<see cref="Shift"/>), and WinUI refuses Scale's CenterPoint on an element
        /// whose RenderTransform is in use (it crashed the launcher on a drag).</summary>
        public UIElement Body => Card.Child;

        /// <summary>A widget's colour (its square tinted, its icon in the colour's text shade); null: a folder or the Marketplace.</summary>
        public string? Hex { get; private set; }

        /// <summary>The square's resting fill: the widget's tint, else the card colour.</summary>
        public Brush Fill => Hex is null ? Theme.B(Theme.Current.Card) : Theme.Soft(Hex);

        /// <summary>A widget's colour, changed in place.</summary>
        public void Paint(string hex)
        {
            if (Hex == hex) return;
            Hex = hex;
            Square.Background = Fill;
            Icon.Foreground = Theme.B(Theme.TextOn(hex));
        }

        /// <summary>A folder's name and its first four widgets' icons, each in its colour, changed in place.</summary>
        public void ShowFolder(string label, IReadOnlyList<(string Glyph, string Hex)> apps)
        {
            Show(label, "");
            if (Minis is null) return;
            for (var i = 0; i < Minis.Children.Count; i++)
                if (Minis.Children[i] is Border { Child: FontIcon mini } app)
                {
                    var on = i < apps.Count;
                    GalleryCards.SetIcon(mini, on ? apps[i].Glyph : "");
                    if (on)
                    {
                        app.Background = Theme.Soft(apps[i].Hex);
                        mini.Foreground = Theme.B(Theme.TextOn(apps[i].Hex));
                    }
                    app.Opacity = on ? 1 : 0; // an empty slot keeps its room, unseen
                }
        }

        /// <summary>A renamed widget or a new icon changes the kept tile in place.</summary>
        public void Show(string label, string glyph)
        {
            if (Name.Text != label)
            {
                Name.Text = label;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Card, label);
            }
            GalleryCards.SetIcon(Icon, glyph);
        }
    }

    /// <param name="open">Opens a widget (its tab), after the launcher starts closing.</param>
    /// <param name="marketplace">Opens the Marketplace (the last tile).</param>
    /// <param name="pinned">Whether a widget is pinned (asked as its pin or menu shows).</param>
    /// <param name="setPinned">Pins or unpins a widget; the launcher stays open.</param>
    /// <param name="loadLayout">The arrangement Settings kept; <paramref name="saveLayout"/> keeps a new one.</param>
    /// <param name="autoGroup">Whether Auto group is on (Settings); <paramref name="setAutoGroup"/> keeps a change.</param>
    /// <param name="kindOf">A widget's kind (meta.json's "type": game, report…), or null.</param>
    /// <param name="colorOf">A widget's colour role (WidgetColors): its icon is drawn in it.</param>
    /// <param name="uninstall">Asks at the tile, then uninstalls the widget: true when it went.</param>
    public WidgetLauncher(Action<string> open, Action marketplace, Func<string, bool> pinned, Action<string, bool> setPinned,
        string pinLabel, string unpinLabel, Func<IEnumerable<LauncherEntry>?> loadLayout, Action<List<LauncherEntry>> saveLayout,
        Func<bool> autoGroup, Action<bool> setAutoGroup, Func<string, string?> kindOf, Func<string, string> colorOf,
        Func<string, FrameworkElement, Task<bool>> uninstall)
    {
        _uninstall = uninstall;
        _colorOf = colorOf;
        _autoGroup = autoGroup;
        _setAutoGroup = setAutoGroup;
        _kindOf = kindOf;
        _loadLayout = loadLayout;
        _saveLayout = saveLayout;
        _open = open;
        _marketplace = marketplace;
        _pinned = pinned;
        _setPinned = setPinned;
        _pinLabel = pinLabel;
        _unpinLabel = unpinLabel;
        var p = Theme.Current;

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_search, "Search widgets");
        _searchField = SearchPill(_search);
        _searchField.Width = 360;
        _searchField.HorizontalAlignment = HorizontalAlignment.Center;
        _searchField.Margin = new Thickness(24, 64, 24, 28); // clear of the title bar, which drags the window

        // Auto group, at the top right: its icon in the accent while it's on.
        _groupButton = IconButton(_groupIcon, "Auto group");
        _groupButton.HorizontalAlignment = HorizontalAlignment.Right;
        _groupButton.VerticalAlignment = VerticalAlignment.Center;
        _groupButton.Margin = new Thickness(0, 64, 28, 28);
        _groupButton.Click += (_, _) => ToggleAutoGroup();
        ShowAutoGroup();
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

        _grid.HorizontalAlignment = HorizontalAlignment.Left;
        _grid.VerticalAlignment = VerticalAlignment.Top;
        _grid.RenderTransform = _slide;
        _pager.Children.Add(_grid);
        Grid.SetRow(_pager, 2);
        // A page is the room the pages have: as many rows and columns as fit it.
        _pager.SizeChanged += (_, e) =>
        {
            _pager.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
            _grid.PageWidth = e.NewSize.Width;
            _grid.PageHeight = e.NewSize.Height;
            _root!.DispatcherQueue.TryEnqueue(() => Turn(_page, animate: false));
        };
        _grid.LayoutUpdated += (_, _) => ShowDots();
        Grid.SetRow(_dots, 3);
        _search.TextChanged += (_, _) =>
        {
            if (_openFolder is not null && _search.Text.Length > 0) CloseFolder(); // a search looks through every folder
            Arrange();
            Turn(0, animate: false); // the best match is first
        };

        var top = new Grid { Children = { _searchField, _groupButton } };
        var body = new Grid
        {
            RenderTransform = _zoom,
            RenderTransformOrigin = new Point(0.5, 0.3),
            Children = { top, _noMatch, _pager, _dots },
        };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // An open folder: its panel over the grid, dimmed; its name renames in place.
        _folderName = new TextBlock { FontSize = 24, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Theme.B(p.Text1), HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var nameHost = new Grid { HorizontalAlignment = HorizontalAlignment.Center, MinWidth = 160, Children = { _folderName } };
        _folderName.Tapped += (_, e) => { e.Handled = true; RenameFolder(); };
        Hint(nameHost, "Rename");
        _folderPanel = new Border
        {
            Background = Theme.B(p.Page), // as the grid's page: the squares (card) and the hover fill (card2) show as there
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(28),
            Padding = new Thickness(40, 28, 40, 36),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel { Spacing = 24, Children = { nameHost, _folderGrid } },
        };
        _folderPanel.Tapped += (_, e) => e.Handled = true; // inside the panel: not the dim around it
        _folderLayer = new Grid
        {
            Background = Theme.B(p.Page, 0xC0),
            Visibility = Visibility.Collapsed,
            Children = { _folderPanel },
        };
        _folderLayer.Tapped += (_, e) => { e.Handled = true; CloseFolder(); };
        _dwell = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _dwell.Interval = TimeSpan.FromMilliseconds(350);
        _dwell.IsRepeating = false;
        _dwell.Tick += (_, _) => MergeReady();
        _place = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _place.Interval = TimeSpan.FromMilliseconds(150); // promptly, but not for a pointer just passing over
        _place.IsRepeating = false;
        _place.Tick += (_, _) => PlaceReady();
        _edge = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _edge.Interval = TimeSpan.FromMilliseconds(600);
        _edge.IsRepeating = true;
        _edge.Tick += (_, _) => TurnWhileDragging();
        _grid.LayoutUpdated += (_, _) => Follow();
        _folderGrid.LayoutUpdated += (_, _) => Follow();

        _root = new Grid
        {
            Background = Theme.B(p.Page), // solid: the board behind made it look muddy
            Visibility = Visibility.Collapsed,
            Opacity = 0,
            Children = { body, _folderLayer },
        };
        _root.PreviewKeyDown += OnKey;
        // The wheel turns pages (one a notch, not faster than one each 300 ms), even over a tile.
        _root.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, e) =>
        {
            if (!IsOpen || _openFolder is not null || _drag is not null) return;
            var delta = e.GetCurrentPoint(_root).Properties.MouseWheelDelta;
            if (delta == 0 || DateTime.UtcNow - _turned < TimeSpan.FromMilliseconds(300)) return;
            Turn(_page + (delta < 0 ? 1 : -1));
            e.Handled = true;
        }), handledEventsToo: true);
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
        Turn(0, animate: false);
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
        CancelDrag();
        if (_openFolder is not null) CloseFolder();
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
            if (_tiles.TryGetValue(id, out var kept))
            {
                kept.Show(name, glyph);
                if (WidgetHex(id) is { } hex) kept.Paint(hex);
            }
            else
            {
                AddTile(id, name, glyph);
                built++;
            }
        }
        // The owner's arrangement follows what's installed; each folder has a tile (its name, four small icons).
        _layout ??= LauncherLayout.From(_loadLayout());
        _layout.Sync(widgets.Select(w => (w.Key, w.Value.Name)));
        if (_autoGroup() && _drag is null && _layout.Group(Kinds())) SaveLayout(); // a new widget joins its kind's folder
        foreach (var folder in _layout.Top.Where(LauncherLayout.IsFolder))
        {
            if (!_tiles.TryGetValue(folder, out var tile))
            {
                tile = NewTile(folder, _layout.NameOf(folder), "");
                _tiles[folder] = tile;
                _grid.Children.Add(tile.Card);
                built++;
            }
            tile.ShowFolder(_layout.NameOf(folder), FolderGlyphs(folder));
        }
        foreach (var gone in _tiles.Keys.Where(id => id != LauncherTiles.Marketplace && !widgets.ContainsKey(id)
                     && !(LauncherLayout.IsFolder(id) && _layout.Top.Contains(id))).ToList())
        {
            var tile = _tiles[gone];
            if (ReferenceEquals(_litTile, tile)) _litTile = null;
            if (ReferenceEquals(_pickedTile, tile)) _pickedTile = null;
            if (tile.Card.Parent is Panel holder) holder.Children.Remove(tile.Card);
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
        var hex = WidgetHex(id);
        var icon = new FontIcon
        {
            Glyph = glyph,
            FontFamily = GalleryCards.IconFont(glyph),
            FontSize = marketplace ? 32 : IconSize, // + is a lighter mark than a widget's icon
            Foreground = Theme.B(hex is not null ? Theme.TextOn(hex) : marketplace ? p.Text2 : p.Text1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        // A folder: its first four widgets' icons, small, two by two.
        Grid? minis = null;
        if (LauncherLayout.IsFolder(id))
        {
            // Four small app squares, two by two, with room around them (as Launchpad's folder).
            minis = new Grid { RowSpacing = MiniGap, ColumnSpacing = MiniGap, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            for (var i = 0; i < 2; i++)
            {
                minis.RowDefinitions.Add(new RowDefinition { Height = new GridLength(MiniBox) });
                minis.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(MiniBox) });
            }
            for (var i = 0; i < 4; i++)
            {
                var app = new Border
                {
                    CornerRadius = new CornerRadius(9),
                    Background = Theme.B(p.Card2),
                    Child = new FontIcon { FontSize = 17, Foreground = Theme.B(p.Text1) },
                };
                Grid.SetRow(app, i / 2);
                Grid.SetColumn(app, i % 2);
                minis.Children.Add(app);
            }
        }
        var square = new Border
        {
            Width = IconBox,
            Height = IconBox,
            CornerRadius = new CornerRadius(26),
            Background = Theme.B(p.Card),
            BorderBrush = _clear, // the accent ring while a dragged tile would go into it (MergeReady)
            BorderThickness = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = minis ?? (UIElement)icon,
        };
        var label = new TextBlock
        {
            Text = name,
            FontSize = 13,
            Foreground = Theme.B(p.Text1),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.NoWrap, // one line, as Ubuntu's: the whole name on a long hover when cut
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        // The widget on screen: a dot under its name, as a dock marks a running app (with the accent ring on its
        // square, see Pick). A list's picked mark (a tinted block and a side bar) read as a broken highlight on a tile.
        var picked = new Grid
        {
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Children =
            {
                new Microsoft.UI.Xaml.Shapes.Ellipse
                {
                    Width = 5,
                    Height = 5,
                    Fill = Theme.B(p.AccentText),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, 9),
                },
            },
        };
        var lit = new Border { CornerRadius = new CornerRadius(18), Background = Theme.B(p.Card2), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        var content = new Grid
        {
            Children =
            {
                lit,
                picked,
                new StackPanel
                {
                    Spacing = 10,
                    Margin = new Thickness(8, 12, 8, 8),
                    VerticalAlignment = VerticalAlignment.Top,
                    Children = { square, label },
                },
            },
        };
        var card = new Border
        {
            Width = TileWidth,
            Height = TileHeight,
            CornerRadius = new CornerRadius(18),
            Background = _clear,
            Child = content,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card, name);
        // Cut to two lines: the full name on a long hover (no hint that repeats a name shown whole).
        label.IsTextTrimmedChanged += (_, _) => Hint(card, label.IsTextTrimmed ? label.Text : "");
        Button? pin = null;
        if (!marketplace && minis is null)
        {
            pin = TilePin.Attach(card, () => _pinned(id), () => _setPinned(id, !_pinned(id)), _pinLabel, _unpinLabel);
            pin.Margin = new Thickness(0, 6, 6, 0);
            content.Children.Add(pin);
            // The menu's pick leaves the launcher open: typing goes on into the search.
            if (card.ContextFlyout is MenuFlyout menu)
            {
                menu.Items.Add(new MenuFlyoutSeparator());
                menu.Items.Add(MenuItem("Uninstall", "\uE74D", () => _ = UninstallAsync(id, card)));
                menu.Closed += (_, _) => { if (IsOpen && !_asking) _search.Focus(FocusState.Programmatic); };
            }
        }
        Pressable(card, () => Run(id), pin is null ? [] : new FrameworkElement[] { pin });
        card.Tapped += (_, e) => e.Handled = true; // a tile, not the background
        var tile = new Tile(card, square, icon, label, picked, lit, minis) { Pin = pin };
        if (hex is not null) tile.Paint(hex);
        card.RenderTransform = tile.Shift;
        if (!marketplace) Draggable(tile, id);
        return tile;
    }

    private readonly Func<string, FrameworkElement, Task<bool>> _uninstall;

    /// <summary>Uninstall's question is open at a tile: the focus stays in it.</summary>
    private bool _asking;

    /// <summary>
    /// A tile's Uninstall: asks at the tile; when the widget went, only its tile goes and the others close up, the
    /// launcher (and the open folder, while it still has widgets) staying open.
    /// </summary>
    private async Task UninstallAsync(string id, FrameworkElement card)
    {
        if (_asking) return;
        _asking = true;
        var went = false;
        try { went = await _uninstall(id, card); }
        catch (Exception ex) { Log.Write($"widget launcher: uninstall {id}: {ex.Message}"); Toast(card, "Couldn't uninstall it", error: true); }
        finally { _asking = false; }
        if (went)
        {
            _widgets = [.. _widgets.Where(w => w.Id != id)];
            var folder = _openFolder;
            if (folder is not null) CloseFolder(); // its tiles back in the grid, where Sync takes the gone one out
            Sync();
            SaveLayout();
            Arrange();
            if (folder is not null && IsOpen && _layout is not null && _layout.Top.Contains(folder)) OpenFolder(folder);
        }
        if (IsOpen) _search.Focus(FocusState.Programmatic);
    }

    /// <summary>Opens a tile: closes the launcher, then opens the widget or the Marketplace.</summary>
    private void Run(string id)
    {
        if (!IsOpen) return;
        if (_drag is not null) return; // the release that ends a drag (its drop runs just after)
        if (_eatClick) { _eatClick = false; return; }
        if (LauncherLayout.IsFolder(id)) { OpenFolder(id); return; }
        Close();
        if (id == LauncherTiles.Marketplace) _marketplace();
        else _open(id);
    }

    /// <summary>The widget on screen gets the dot under its name, as Ubuntu marks a running app; the tile that had it loses it.</summary>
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
        if (_openFolder is not null) { ArrangeFolder(); return; }
        var typed = _search.Text.Trim().Length > 0;
        // Typed: the matching widgets, best first, wherever they are (in folders too). Not: the owner's arrangement.
        _order = typed || _layout is null
            ? LauncherTiles.Show(_widgets.Select(w => (w.Id, w.Name)), _search.Text)
            : [.. _layout.Top.Where(_tiles.ContainsKey), LauncherTiles.Marketplace];
        Place(_grid);
        // Screen readers count the tiles in the order shown (the grid's children stay in the order they were built).
        for (var i = 0; i < _grid.Order.Count; i++)
        {
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetPositionInSet(_grid.Order[i], i + 1);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetSizeOfSet(_grid.Order[i], _grid.Order.Count);
        }
        _noMatch.Visibility = typed && _order.Count <= 1 ? Visibility.Visible : Visibility.Collapsed;
        Light(typed ? 0 : -1);
    }

    /// <summary>Shows <see cref="_order"/>'s tiles in <paramref name="grid"/>, in that order; the others there take no room.</summary>
    private void Place(TileGrid grid)
    {
        var shown = new HashSet<string>(_order, StringComparer.Ordinal);
        foreach (var (id, tile) in _tiles)
        {
            if (!ReferenceEquals(tile.Card.Parent, grid)) continue;
            var v = shown.Contains(id) ? Visibility.Visible : Visibility.Collapsed;
            if (tile.Card.Visibility != v) tile.Card.Visibility = v;
        }
        grid.Order = [.. _order.Where(_tiles.ContainsKey).Select(id => (UIElement)_tiles[id].Card)];
    }

    // ---- Folders --------------------------------------------------------------------------------------------------

    /// <summary>A folder's first four widgets' icons, for its tile.</summary>
    private List<(string Glyph, string Hex)> FolderGlyphs(string folder) => _layout is null ? [] : _layout.Items(folder).Take(4)
        .Select(id => (_widgets.FirstOrDefault(w => w.Id == id).Glyph ?? "", WidgetHex(id) ?? Theme.Current.Accent)).ToList();

    /// <summary>A widget's colour (its role's theme colour); null for a folder or the Marketplace tile.</summary>
    private string? WidgetHex(string id) => id == LauncherTiles.Marketplace || LauncherLayout.IsFolder(id) ? null : Theme.RoleHex(_colorOf(id));

    /// <summary>Opens a folder over the grid: its widgets' tiles move into its panel (the same kept tiles).</summary>
    private void OpenFolder(string folder)
    {
        if (_layout is null || _layout.Items(folder).Count == 0) return;
        _openFolder = folder;
        Light(-1);
        foreach (var id in _layout.Items(folder))
        {
            if (!_tiles.TryGetValue(id, out var tile)) continue;
            if (tile.Card.Parent is Panel from && !ReferenceEquals(from, _folderGrid)) from.Children.Remove(tile.Card);
            if (tile.Card.Parent is null) _folderGrid.Children.Add(tile.Card);
        }
        _folderName.Text = _layout.NameOf(folder);
        _folderLayer.Visibility = Visibility.Visible;
        ArrangeFolder();
    }

    private void ArrangeFolder()
    {
        _order = _layout is null || _openFolder is null ? [] : [.. _layout.Items(_openFolder).Where(_tiles.ContainsKey)];
        Place(_folderGrid);
        _noMatch.Visibility = Visibility.Collapsed;
        Light(-1);
    }

    /// <summary>Closes the open folder: its tiles go back to the grid, its tile shows what's in it now.</summary>
    private void CloseFolder()
    {
        if (_openFolder is not { } folder) return;
        _openFolder = null;
        foreach (var card in _folderGrid.Children.ToList())
        {
            _folderGrid.Children.Remove(card);
            _grid.Children.Add(card);
        }
        _folderGrid.Order = [];
        _folderLayer.Visibility = Visibility.Collapsed;
        if (_layout is not null && _tiles.TryGetValue(folder, out var tile)) tile.ShowFolder(_layout.NameOf(folder), FolderGlyphs(folder));
        Arrange();
    }

    /// <summary>The open folder's name turns into a box (Enter keeps it, Esc leaves it).</summary>
    private void RenameFolder()
    {
        if (_openFolder is not { } folder || _layout is null) return;
        InlineRename.Start(_folderName, name =>
        {
            if (_layout.Rename(folder, name))
            {
                SaveLayout();
                _folderName.Text = _layout.NameOf(folder);
                if (_tiles.TryGetValue(folder, out var tile)) tile.ShowFolder(_layout.NameOf(folder), FolderGlyphs(folder));
            }
            return Task.FromResult(true);
        });
    }

    private void SaveLayout()
    {
        if (_layout is not null) _saveLayout(_layout.ToSettings());
    }

    // ---- Dragging tiles ---------------------------------------------------------------------------------------------

    private TileGrid Active => _openFolder is null ? _grid : _folderGrid;

    /// <summary>
    /// A tile can be dragged (not while a search is typed: the order is the matches' then). Pressed and moved a few
    /// pixels, it follows the pointer and the others slide aside to show where it lands; held over another tile's middle
    /// (400 ms) it goes into it, as a new folder or into that folder; dragged out of an open folder's panel, it leaves the
    /// folder. A short press is still a click.
    /// </summary>
    private void Draggable(Tile tile, string id)
    {
        var card = tile.Card;
        card.PointerPressed += (_, e) =>
        {
            _eatClick = false;
            if (!e.GetCurrentPoint(card).Properties.IsLeftButtonPressed || _layout is null) return;
            if (_openFolder is null && _search.Text.Trim().Length > 0) return;
            _press = (id, e.GetCurrentPoint(Active).Position, e.GetCurrentPoint(card).Position);
        };
        card.PointerMoved += (_, e) =>
        {
            if (_press is not { } press || press.Id != id) return;
            _pointer = e.GetCurrentPoint(Active).Position;
            if (_drag is null)
            {
                if (Math.Abs(_pointer.X - press.At.X) + Math.Abs(_pointer.Y - press.At.Y) < 8) return;
                StartDrag(id);
            }
            UpdateDrag();
        };
        void Finish()
        {
            // After the pointer event: a drop moves tiles between the grid and a folder, and a card taken off mid-event
            // made WinUI's input fail natively (see Pressable).
            if (_drag == id) AfterPointerEvent(EndDrag);
            else if (_press?.Id == id) _press = null;
        }
        card.PointerReleased += (_, _) => Finish();
        card.PointerCaptureLost += (_, _) => Finish();
    }

    private void StartDrag(string id)
    {
        _drag = id;
        _dropAt = -1;
        Light(-1);
        // Lifted: over everything, a little bigger, its square raised with a shadow, its name hidden.
        var tile = _tiles[id];
        Canvas.SetZIndex(tile.Card, 100);
        Grow(tile.Body, 1.08f);
        tile.Name.Opacity = 0;
        tile.Card.Background = _clear; // only the icon travels: not the pressed tile's grey box
        if (tile.Pin is { } pin) pin.Opacity = 0;
        tile.Square.Shadow ??= new ThemeShadow();
        tile.Square.Translation = new System.Numerics.Vector3(0, 0, 32);
    }

    /// <summary>Scales an element about its centre, eased (a dragged tile, a tile that can take it).</summary>
    private static void Grow(UIElement e, float to)
    {
        if (e is FrameworkElement f) e.CenterPoint = new System.Numerics.Vector3((float)f.ActualWidth / 2, (float)f.ActualHeight / 2, 0);
        e.ScaleTransition ??= new Vector3Transition { Duration = TimeSpan.FromMilliseconds(160) };
        e.Scale = new System.Numerics.Vector3(to, to, 1);
    }

    /// <summary>
    /// Moves tiles to a new order, each gliding from where it was to its new place (220 ms, eased), the dragged one
    /// staying on the pointer. WinUI's reposition transition moved them in odd ways.
    /// </summary>
    private void Glide(TileGrid grid, Action change)
    {
        var before = new Dictionary<UIElement, System.Numerics.Vector2>();
        foreach (var c in grid.Children)
            if (c.Visibility == Visibility.Visible) before[c] = new System.Numerics.Vector2(c.ActualOffset.X, c.ActualOffset.Y);
        change();
        grid.UpdateLayout();
        var dragged = _drag is { } d && _tiles.TryGetValue(d, out var t) ? t.Card : null;
        foreach (var c in grid.Children)
        {
            if (ReferenceEquals(c, dragged) || !before.TryGetValue(c, out var was)) continue;
            var by = was - new System.Numerics.Vector2(c.ActualOffset.X, c.ActualOffset.Y);
            if (by.LengthSquared() < 1) continue;
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(c, true);
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(c);
            var glide = visual.Compositor.CreateVector3KeyFrameAnimation();
            var ease = visual.Compositor.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(0.2f, 0.8f), new System.Numerics.Vector2(0.2f, 1f));
            glide.InsertKeyFrame(0, new System.Numerics.Vector3(by, 0));
            glide.InsertKeyFrame(1, System.Numerics.Vector3.Zero, ease);
            glide.Duration = TimeSpan.FromMilliseconds(220);
            visual.StartAnimation("Translation", glide);
        }
    }

    /// <summary>The dragged tile on the pointer; the others make room, or the tile under it waits to take it in.</summary>
    private void UpdateDrag()
    {
        if (_drag is not { } drag || _layout is null) return;
        Follow();
        var grid = Active;
        if (_openFolder is { } folder)
        {
            // Out of the panel: it will leave the folder.
            var inPanel = grid.TransformToVisual(_folderPanel).TransformPoint(_pointer);
            if (inPanel.X < 0 || inPanel.Y < 0 || inPanel.X > _folderPanel.ActualWidth || inPanel.Y > _folderPanel.ActualHeight)
            {
                StopPlace();
                _dropAt = -2;
                _folderPanel.Opacity = 0.6;
                return;
            }
            _folderPanel.Opacity = 1;
            if (_dropAt == -2) _dropAt = -1; // back in the panel: it stays in the folder
        }
        // As Launchpad: passing over tiles moves nothing. Resting on a tile's middle puts the dragged one into it (a
        // folder); resting at a tile's edge or in a gap makes room there. The shown order changes only at edges, so
        // the tile under the pointer's middle is always a real one, never the dragged tile's own preview.
        if (_openFolder is null)
        {
            // Held at the page's left or right edge: the page turns (again while it stays there).
            var onPage = _pointer.X - _page * _grid.PageWidth;
            var turn = onPage < 56 && _page > 0 ? -1 : onPage > _grid.PageWidth - 56 && _page < _grid.Pages - 1 ? 1 : 0;
            if (turn != _edgeTurn)
            {
                _edgeTurn = turn;
                _edge.Stop();
                if (turn != 0) _edge.Start();
            }
        }
        var (at, middle, left) = grid.IndexAt(_pointer);
        var over = at >= 0 && at < _order.Count ? _order[at] : null;
        if (_openFolder is null && middle && over is not null && over != drag && over != LauncherTiles.Marketplace && !LauncherLayout.IsFolder(drag))
        {
            StopPlace();
            if (_dwellOn == over) return;
            Unmerge();
            _dwellOn = over;
            _dwell.Stop();
            _dwell.Start();
            return;
        }
        _dwellOn = null;
        _dwell.Stop();
        Unmerge();
        if (over == drag) { StopPlace(); return; } // on its own place: it stays there
        var others = (_openFolder is { } f ? _layout.Items(f) : _layout.Top).Where(id => id != drag).ToList();
        var insert = over is null || over == LauncherTiles.Marketplace || others.IndexOf(over) < 0
            ? others.Count
            : others.IndexOf(over) + (left ? 0 : 1);
        if (insert == _placeAt) return;
        _placeAt = insert;
        _place.Stop();
        _place.Start();
    }

    /// <summary>Rested at an edge or in a gap: the others make room there.</summary>
    private void PlaceReady()
    {
        if (_drag is not { } drag || _layout is null || _placeAt < 0) return;
        Reorder(_openFolder is { } f ? [.. _layout.Items(f)] : [.. _layout.Top], drag, _placeAt);
    }

    private void StopPlace()
    {
        _place.Stop();
        _placeAt = -1;
    }

    /// <summary>Shows <paramref name="items"/> with the dragged tile at <paramref name="at"/> (the Marketplace stays last).</summary>
    private void Reorder(List<string> items, string drag, int at)
    {
        items.Remove(drag);
        at = Math.Clamp(at, 0, items.Count);
        if (at == _dropAt) return;
        _dropAt = at;
        items.Insert(at, drag);
        if (_openFolder is null) items.Add(LauncherTiles.Marketplace);
        Glide(Active, () =>
        {
            _order = items;
            Place(Active);
        });
    }

    /// <summary>Keeps the dragged tile under the pointer, where it was grabbed (its place in the grid moves under it).</summary>
    private void Follow()
    {
        if (_drag is not { } drag || _press is not { } press || !_tiles.TryGetValue(drag, out var tile)) return;
        var at = tile.Card.ActualOffset;
        tile.Shift.X = _pointer.X - press.Grab.X - at.X;
        tile.Shift.Y = _pointer.Y - press.Grab.Y - at.Y;
    }

    /// <summary>Held long enough over a tile: dropping now puts the dragged widget into it (ringed in the accent).</summary>
    private void MergeReady()
    {
        if (_drag is null || _dwellOn is not { } target || !_tiles.TryGetValue(target, out var tile)) return;
        _mergeTarget = target;
        // What a drop now does, said on the tile: it grows, lighter, ringed in the accent, its name "New folder" (or
        // "Add to Games"); the dragged one shrinks onto it.
        Grow(tile.Square, 1.15f);
        tile.Square.Background = Theme.B(Theme.Current.Card2);
        tile.Square.BorderBrush = Theme.B(Theme.Current.AccentText);
        _mergeLabel = tile.Name.Text;
        tile.Name.Text = LauncherLayout.IsFolder(target) ? $"Add to {_mergeLabel}" : "New folder";
        tile.Name.Foreground = Theme.B(Theme.Current.AccentText);
        if (_drag is { } drag && _tiles.TryGetValue(drag, out var dragged)) Grow(dragged.Body, 0.9f);
    }

    private void Unmerge()
    {
        if (_mergeTarget is { } was && _tiles.TryGetValue(was, out var tile))
        {
            Grow(tile.Square, 1);
            tile.Square.Background = tile.Fill;
            tile.Square.BorderBrush = _clear;
            if (_mergeLabel is not null) tile.Name.Text = _mergeLabel;
            tile.Name.Foreground = Theme.B(Theme.Current.Text1);
            _mergeLabel = null;
            if (_drag is { } drag && _tiles.TryGetValue(drag, out var dragged)) Grow(dragged.Body, 1.08f);
        }
        _mergeTarget = null;
    }

    /// <summary>Dropped: into a tile, out of the folder, or at the place shown. Kept in Settings.</summary>
    private void EndDrag()
    {
        if (_drag is not { } drag || _layout is null) return;
        var (merge, at, folder) = (_mergeTarget, _dropAt, _openFolder);
        Release();
        var changed = merge is not null ? _layout.Merge(drag, merge) is not null
            : folder is not null && at == -2 ? Out(drag)
            : folder is not null && at >= 0 ? _layout.MoveInFolder(folder, drag, at)
            : at >= 0 && _layout.Move(drag, at);
        if (changed) SaveLayout();
        Sync();
        if (_openFolder is { } open && _layout.Items(open).Count == 0) CloseFolder();
        if (_openFolder is not null) ArrangeFolder(); else Arrange();
    }

    /// <summary>Takes a widget out of the open folder and closes it: the widget lands just after the folder.</summary>
    private bool Out(string widget)
    {
        CloseFolder();
        return _layout?.TakeOut(widget) == true;
    }

    /// <summary>Esc while dragging: the tile goes back where it was.</summary>
    private void CancelDrag()
    {
        if (_drag is null) return;
        Release();
        if (_openFolder is not null) ArrangeFolder(); else Arrange();
    }

    /// <summary>The dragged tile back to normal; the release that ends the drag opens nothing.</summary>
    private void Release()
    {
        Unmerge();
        if (_drag is { } drag && _tiles.TryGetValue(drag, out var tile))
        {
            Grow(tile.Body, 1);
            tile.Name.Opacity = 1;
            if (tile.Pin is { } pin) pin.Opacity = 1;
            tile.Square.Translation = default;
            // Back into its place from where it was dropped, eased (not a jump).
            var settle = new Storyboard();
            foreach (var (axis, from) in new[] { ("X", tile.Shift.X), ("Y", tile.Shift.Y) })
            {
                var a = new DoubleAnimation { From = from, To = 0, Duration = TimeSpan.FromMilliseconds(180), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                Storyboard.SetTarget(a, tile.Shift);
                Storyboard.SetTargetProperty(a, axis);
                settle.Children.Add(a);
            }
            settle.Completed += (_, _) => Canvas.SetZIndex(tile.Card, 0);
            settle.Begin();
        }
        _drag = null;
        _press = null;
        _edge.Stop();
        _edgeTurn = 0;
        _dwell.Stop();
        _dwellOn = null;
        Unmerge();
        StopPlace();
        _dropAt = -1;
        _folderPanel.Opacity = 1;
        _eatClick = true;
        _root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _eatClick = false);
    }

    /// <summary>Highlights the tile at <paramref name="at"/> in the order shown (-1: none): the pointer's soft fill.</summary>
    private void Light(int at)
    {
        var tile = at >= 0 && at < _order.Count && _tiles.TryGetValue(_order[at], out var t) ? t : null;
        _lit = tile is null ? -1 : at;
        if (ReferenceEquals(tile, _litTile)) return;
        if (_litTile is not null) _litTile.Lit.Visibility = Visibility.Collapsed;
        _litTile = tile;
        if (tile is not null) tile.Lit.Visibility = Visibility.Visible;
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (!IsOpen) return;
        if (e.OriginalSource is TextBox box && !ReferenceEquals(box, _search)) return; // a folder's name being renamed
        switch (e.Key)
        {
            case VirtualKey.Escape:
                if (_drag is not null) CancelDrag();
                else if (_openFolder is not null) CloseFolder();
                else if (_search.Text.Length > 0) _search.Text = ""; // the search first, as the board's
                else Close();
                break;
            case VirtualKey.Enter:
                if (_lit >= 0 && _lit < _order.Count) Run(_order[_lit]);
                break;
            case VirtualKey.PageDown when _openFolder is null: Turn(_page + 1); break;
            case VirtualKey.PageUp when _openFolder is null: Turn(_page - 1); break;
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
        Light(LauncherTiles.Move(_lit, _order.Count, _openFolder is null ? _grid.Columns : _folderGrid.Columns, dx, dy));
        if (_openFolder is null && _lit >= 0) Turn(_grid.PageOf(_lit)); // on to the page the highlight went to
    }

    // ---- Pages ------------------------------------------------------------------------------------------------------

    /// <summary>Shows page <paramref name="page"/> (kept in range), sliding to it unless <paramref name="animate"/> is false.</summary>
    private void Turn(int page, bool animate = true)
    {
        page = Math.Clamp(page, 0, Math.Max(0, _grid.Pages - 1));
        if (page != _page) _turned = DateTime.UtcNow;
        _page = page;
        var to = -page * _grid.PageWidth;
        _sliding?.Stop();
        _sliding = null;
        if (!animate || !new Windows.UI.ViewManagement.UISettings().AnimationsEnabled || Math.Abs(_slide.X - to) < 1)
            _slide.X = to;
        else
        {
            // Eased across (260 ms), from where it is: a turn during a turn carries on from there.
            var from = _slide.X;
            _slide.X = to; // what a Stop goes back to
            var a = new DoubleAnimation { From = from, To = to, Duration = TimeSpan.FromMilliseconds(260), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            Storyboard.SetTarget(a, _slide);
            Storyboard.SetTargetProperty(a, "X");
            var slide = _sliding = new Storyboard { Children = { a } };
            slide.Completed += (_, _) => { if (ReferenceEquals(_sliding, slide)) _sliding = null; };
            slide.Begin();
        }
        PaintDots();
    }

    /// <summary>A dot per page (none for a single page), changed only when the count changes.</summary>
    private void ShowDots()
    {
        var pages = _openFolder is null && _grid.Pages > 1 ? _grid.Pages : 0;
        if (_dots.Children.Count == pages) return;
        while (_dots.Children.Count > pages) _dots.Children.RemoveAt(_dots.Children.Count - 1);
        while (_dots.Children.Count < pages)
        {
            var index = _dots.Children.Count;
            var dot = new Border
            {
                Width = 22,
                Height = 22,
                Background = _clear, // the room around the dot takes the click too
                Child = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(dot, $"Page {index + 1}");
            dot.Tapped += (_, e) => { e.Handled = true; Turn(index); };
            _dots.Children.Add(dot);
        }
        if (_page >= Math.Max(1, _grid.Pages)) Turn(_grid.Pages - 1, animate: false);
        PaintDots();
    }

    private void PaintDots()
    {
        var p = Theme.Current;
        for (var i = 0; i < _dots.Children.Count; i++)
            if (_dots.Children[i] is Border { Child: Microsoft.UI.Xaml.Shapes.Ellipse e })
                e.Fill = Theme.B(i == _page ? p.Text1 : p.Text3);
    }

    /// <summary>A dragged tile held at a page's left or right edge: the page turns, the tile stays on the pointer.</summary>
    private void TurnWhileDragging()
    {
        if (_drag is null || _edgeTurn == 0) { _edge.Stop(); return; }
        var to = Math.Clamp(_page + _edgeTurn, 0, Math.Max(0, _grid.Pages - 1));
        if (to == _page) { _edge.Stop(); return; }
        _pointer.X += (to - _page) * _grid.PageWidth; // the same place on screen, on the next page
        Turn(to);
        UpdateDrag();
    }

    // ---- Auto group ---------------------------------------------------------------------------------------------------

    /// <summary>Auto group on: every widget into its kind's folder. Off: the kinds' folders give their widgets back.</summary>
    private void ToggleAutoGroup()
    {
        var on = !_autoGroup();
        _setAutoGroup(on);
        if (_openFolder is not null) CloseFolder();
        if (_layout is not null)
        {
            var changed = on ? _layout.Group(Kinds())
                : _layout.Ungroup(Kinds().Values.OfType<string>().Concat(["game", "report", "utility", "chat"]).Select(LauncherLayout.KindName));
            if (changed) SaveLayout();
        }
        Log.Write($"widget launcher: auto group {(on ? "on" : "off")}");
        ShowAutoGroup();
        Sync();
        Arrange();
        Turn(0, animate: false);
    }

    private void ShowAutoGroup()
    {
        var on = _autoGroup();
        _groupIcon.Foreground = Theme.B(on ? Theme.Current.AccentText : Theme.Current.Text2);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_groupButton, on ? "Auto group: on" : "Auto group: off");
    }

    /// <summary>Each installed widget's kind.</summary>
    private Dictionary<string, string?> Kinds()
    {
        var kinds = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (id, _, _) in _widgets) kinds.TryAdd(id, _kindOf(id));
        return kinds;
    }

    /// <summary>The click was on the search or the scroll bar, not the background (a tile's click never comes here).</summary>
    private bool Inside(DependencyObject? source)
    {
        for (var n = source; n is not null && !ReferenceEquals(n, _root); n = VisualTreeHelper.GetParent(n))
            if (ReferenceEquals(n, _searchField) || ReferenceEquals(n, _groupButton) || ReferenceEquals(n, _dots) || n is ScrollBar) return true;
        return false;
    }

    /// <summary>
    /// The tiles in rows of equal cells: as many columns as fit the width (at most <see cref="MaxColumns"/>), the rows
    /// centred, in <see cref="Order"/>; tiles not in it take no room. Few tiles (a search) are a short row, centred too.
    /// Given a page size (<see cref="PageWidth"/>, <see cref="PageHeight"/>), as Ubuntu's app grid: pages of as many rows
    /// as fit the height, side by side, each its own centred grid.
    /// </summary>
    private sealed partial class TileGrid : Panel
    {
        public double CellWidth { get; init; }
        public double CellHeight { get; init; }
        public double Gap { get; init; }
        public int MaxColumns { get; init; } = 7;
        /// <summary>Room kept at a page's sides.</summary>
        private const double Side = 40;

        public double PageWidth
        {
            get => _pageWidth;
            set { if (value == _pageWidth) return; _pageWidth = value; InvalidateMeasure(); }
        }
        private double _pageWidth;

        /// <summary>0: one long grid (an open folder's).</summary>
        public double PageHeight
        {
            get => _pageHeight;
            set { if (value == _pageHeight) return; _pageHeight = value; InvalidateMeasure(); }
        }
        private double _pageHeight;

        private bool Paged => _pageWidth > 0 && _pageHeight > 0;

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

        /// <summary>Rows on a page; tiles on a page; pages (1 when not paged).</summary>
        public int Rows { get; private set; } = 1;
        public int PerPage => Math.Max(1, Columns * Rows);
        public int Pages => Paged ? Math.Max(1, (_order.Count + PerPage - 1) / PerPage) : 1;

        /// <summary>The page the tile at <paramref name="index"/> of the order is on.</summary>
        public int PageOf(int index) => Paged ? index / PerPage : 0;

        /// <summary>The columns the width took at the last measure: the arrange keeps them (it can get a hair less).</summary>
        private int _fit = 1;
        private double _left;
        /// <summary>From one tile to the next across and down: on pages, spread over the page's width as Ubuntu's grid is
        /// (up to <see cref="Spread"/> between tiles) with room between rows; otherwise the cell and the gap.</summary>
        private double _pitchX, _pitchY;
        private const double Spread = 72, RowRoom = 28;
        private double PitchX => _pitchX > 0 ? _pitchX : CellWidth + Gap;
        private double PitchY => _pitchY > 0 ? _pitchY : CellHeight + Gap;

        /// <summary>
        /// The place in the order under <paramref name="at"/> (the grid's own coordinates; past a row's end, its last;
        /// below the tiles, after them), and whether it's over the middle of the cell (its icon), not between tiles.
        /// </summary>
        public (int Index, bool Middle, bool Left) IndexAt(Point at)
        {
            var cols = Math.Max(1, Columns);
            var page = Paged ? Math.Clamp((int)Math.Floor(at.X / _pageWidth), 0, Pages - 1) : 0;
            var x = at.X - page * _pageWidth - _left;
            var col = Math.Clamp((int)Math.Floor((x + (PitchX - CellWidth) / 2) / PitchX), 0, cols - 1);
            var row = Math.Max(0, (int)Math.Floor(at.Y / PitchY));
            if (Paged) row = Math.Min(row, Rows - 1);
            var dx = x - col * PitchX;
            var dy = at.Y - row * PitchY;
            var middle = dx > CellWidth * 0.22 && dx < CellWidth * 0.78 && dy > CellHeight * 0.08 && dy < CellHeight * 0.66;
            return (Math.Min(page * (Paged ? PerPage : 0) + row * cols + col, _order.Count), middle, dx < CellWidth / 2);
        }

        private int Fit(double width) =>
            double.IsInfinity(width) || double.IsNaN(width) ? MaxColumns
            : Math.Clamp((int)Math.Floor((width + Gap + 0.5) / (CellWidth + Gap)), 1, MaxColumns);

        private double WidthOf(int columns) => columns * CellWidth + (columns - 1) * Gap;

        protected override Size MeasureOverride(Size available)
        {
            var cell = new Size(CellWidth, CellHeight);
            foreach (var child in Children) child.Measure(cell);
            var count = _order.Count;
            if (Paged)
            {
                var room = _pageWidth - 2 * Side;
                _fit = Fit(room);
                _pitchX = _fit > 1 ? Math.Clamp((room - CellWidth) / (_fit - 1), CellWidth + Gap, CellWidth + Spread) : CellWidth;
                _pitchY = CellHeight + RowRoom;
                Rows = Math.Max(1, (int)Math.Floor((_pageHeight + RowRoom) / _pitchY));
                Columns = Math.Max(1, Math.Min(_fit, Math.Max(1, count)));
                return new Size(Pages * _pageWidth, _pageHeight);
            }
            _pitchX = _pitchY = 0;
            _fit = Fit(available.Width);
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
            var pageWidth = Paged ? _pageWidth : final.Width;
            // Centred on the page as a full row is (a short row, a search's, sits where a full row starts: not jumping about).
            var rowWidth = (Paged ? Math.Max(1, _fit) - 1 : columns - 1) * PitchX + CellWidth;
            var left = _left = Math.Max(0, (pageWidth - rowWidth) / 2);
            var perPage = Paged ? columns * Rows : int.MaxValue;
            var placed = new HashSet<UIElement>();
            for (var i = 0; i < count; i++)
            {
                var child = _order[i];
                placed.Add(child);
                var (page, j) = Paged ? (i / perPage, i % perPage) : (0, i);
                child.Arrange(new Rect(page * pageWidth + left + j % columns * PitchX, j / columns * PitchY, CellWidth, CellHeight));
            }
            foreach (var child in Children)
                if (!placed.Contains(child)) child.Arrange(new Rect(0, 0, 0, 0));
            return final;
        }
    }
}
