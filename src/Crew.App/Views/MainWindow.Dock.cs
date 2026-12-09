using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The bottom panel, as in an IDE: any tab (a terminal, an issue, a diff, a widget…) can move there, under the page
/// in the tab area, with its own strip, + and ⌄ for terminals, and a handle to size it. Right-click a tab → Move to
/// bottom panel (and back: Move back to tabs), or drag it between the two strips. Behind the scenes the tab stays in
/// the main strip, hidden, so everything that opens or finds it works as before: selecting it shows it down here.
/// </summary>
public sealed partial class MainWindow
{
    private readonly TabView _dock = new()
    {
        IsAddTabButtonVisible = true,
        CanReorderTabs = true,
        CanDragTabs = true,
        AllowDropTabs = true,
        TabWidthMode = TabViewWidthMode.SizeToContent,
    };
    private readonly Grid _dockPages = new();
    private readonly Grid _dockPanel = new() { Visibility = Visibility.Collapsed };
    private readonly RowDefinition _dockRow = new() { Height = new GridLength(0) };
    private readonly DockHandle _dockHandle = new() { Visibility = Visibility.Collapsed };
    private readonly Border _dropZone = new() { Visibility = Visibility.Collapsed };
    private readonly Button _dockFold = IconButton("\uE70D", "Minimize panel");
    private Button _dockTerminalMenu = null!;

    /// <summary>A docked tab (hidden in the main strip) → its tab in the bottom panel.</summary>
    private readonly Dictionary<TabViewItem, TabViewItem> _docked = [];
    private readonly Dictionary<TabViewItem, (long Header, long Icon)> _dockWatch = [];
    /// <summary>The docked tab whose page shows (a widget there is told it shows and hides, as in the main strip).</summary>
    private TabViewItem? _dockShown;

    /// <summary>Docked terminals by id, kept across windows (a theme change makes a new one; its terminals come back docked).</summary>
    private static readonly HashSet<string> DockedTerminals = [];

    /// <summary>The terminal about to open under <paramref name="id"/> opens in the bottom panel (e.g. Auto resolve's).</summary>
    public static void OpenDocked(string id) => DockedTerminals.Add(id);
    private static bool _dockFolded;
    private long _dockOpenedAt;

    /// <summary>The tab area's main tabs, most recently shown last (where a tab goes back to; current_tab's "before").</summary>
    private readonly List<TabViewItem> _tabHistory = [];

    /// <summary>
    /// The tab being dragged, from the tab area or from the panel (set as the drag starts, cleared when it ends). Kept
    /// here, not in the drag's data: in a desktop app the drag goes through Windows (OLE), and an object put in its
    /// properties doesn't come out the other side, so the drop was refused.
    /// </summary>
    private TabViewItem? _dragFromTabs, _dragFromDock;
    private const double DockMin = 120, PagesMin = 160;

    /// <summary>The pages, the handle and the bottom panel, one above the other (in the window's second row).</summary>
    private Grid DockLayout(UIElement pages)
    {
        // The panel is a card of its own (as an IDE's tool window): rounded, apart from the page by a gap in the tab
        // bar's colour, its strip and its terminal on one surface, no line between them.
        var content = new Grid { Background = Brush("CrewStripBackground") };
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(_dockRow);
        content.Children.Add(pages);
        Grid.SetRow(_dockHandle, 1);
        content.Children.Add(_dockHandle);

        // The panel: its strip (tabs, +, ⌄ … minimize), then the docked pages.
        var p = Theme.Current;
        var clear = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _dock.Background = Theme.B(p.Card);
        _dock.Resources["TabViewBorderBrush"] = clear; // the line TabView draws under its strip
        _dock.Resources["TabViewSelectedItemBorderBrush"] = clear;
        _dock.Resources["TabViewItemHeaderBackgroundSelected"] = Theme.B(p.Card2);
        _dock.Resources["TabViewItemHeaderBackgroundSelectedPointerOver"] = Theme.B(p.Card2);
        _dock.Resources["TabViewItemHeaderBackgroundPointerOver"] = Theme.B(p.Card2);
        _dock.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        _dockTerminalMenu = TerminalMenuButton(dock: true);
        _dock.TabStripFooter = _dockTerminalMenu;
        var strip = new Grid { Background = Theme.B(p.Card) };
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        strip.Children.Add(_dock);
        _dockFold.Width = _dockFold.Height = 32; // as the ⌄ beside +
        _dockFold.VerticalAlignment = VerticalAlignment.Center;
        _dockFold.Margin = new Thickness(0, 0, 8, 0);
        _dockFold.Click += (_, _) => FoldDock(!_dockFolded);
        Grid.SetColumn(_dockFold, 1);
        strip.Children.Add(_dockFold);
        // Double-click the strip (a tab or the empty part, not a button): minimize, or bring it back up.
        strip.DoubleTapped += (_, e) =>
        {
            for (var d = e.OriginalSource as DependencyObject; d is not null && !ReferenceEquals(d, strip); d = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(d))
                if (d is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase) return;
            e.Handled = true;
            // A double-click on a tab while minimized: its first click already brought the panel up.
            if (Environment.TickCount64 - _dockOpenedAt < 800) return;
            FoldDock(!_dockFolded);
        };
        _dockPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _dockPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _dockPanel.Background = Theme.B(p.Card);
        _dockPanel.CornerRadius = new CornerRadius(8);
        _dockPanel.Margin = new Thickness(6, 6, 6, 6); // the gap above is where the handle is
        _dockPanel.Padding = new Thickness(0, 0, 0, 6);
        _dockPanel.Children.Add(strip);
        _dockPages.Margin = new Thickness(6, 0, 6, 0); // inside the rounded corners
        Grid.SetRow(_dockPages, 1);
        _dockPanel.Children.Add(_dockPages);
        Grid.SetRow(_dockPanel, 2);
        content.Children.Add(_dockPanel);

        _dock.SelectionChanged += (_, _) => ShowDockPage();
        _dock.TabItemsChanged += (_, _) => SaveTabsSoon();
        _dock.AddTabButtonClick += (_, _) => OpenTerminalProfile(Terminals.DefaultProfile(_host.Settings), _dockTerminalMenu, dock: true);
        _dock.TabCloseRequested += async (_, e) =>
        {
            if (e.Tab.Tag is TabViewItem t && await CloseWidgetTabAsync(t) && await CloseTerminalTabAsync(t)) _tabs.TabItems.Remove(t);
        };
        _dockHandle.Resized += height => SizeDock(height, save: false);
        _dockHandle.Done += () => SizeDock(_dockRow.Height.Value, save: true);
        _dockHandle.Height0 = () => _dockRow.Height.Value;
        content.SizeChanged += (_, _) => { if (!_dockFolded && _docked.Count > 0) SizeDock(_dockRow.Height.Value, save: false); };

        // Dragging: a main tab onto the bottom panel (or the drop zone that shows while dragging), a docked tab onto
        // the main strip or off the panel.
        _tabs.CanDragTabs = true;
        _tabs.AllowDropTabs = true;
        _tabs.TabDragStarting += (_, e) =>
        {
            var tab = e.Tab ?? e.Item as TabViewItem;
            var can = tab is not null && CanDock(tab);
            Log.Write($"dock: drag starts on {(tab is null ? "no tab" : TabText(tab))}{(can ? "" : " (can't go in the panel)")}");
            if (!can) return;
            _dragFromTabs = tab;
            e.Data.RequestedOperation = DataPackageOperation.Move;
            _dropZone.Visibility = Visibility.Visible;
        };
        // The tab last pressed in the tab area: what a drag from there carries when the drag's start isn't heard.
        _tabs.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) =>
        {
            for (var o = e.OriginalSource as DependencyObject; o is not null; o = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(o))
                if (o is TabViewItem t)
                {
                    _pressedTab = t;
                    _pressedAt = Environment.TickCount64;
                    return;
                }
        }), true);
        _tabs.TabDragCompleted += (_, _) =>
        {
            _dragFromTabs = null;
            _dropZone.Visibility = Visibility.Collapsed;
        };
        _tabs.TabStripDragOver += (_, e) => Accept(e, _dragFromDock);
        _tabs.TabStripDrop += (_, e) =>
        {
            if (Take(ref _dragFromDock) is { } t) UndockTab(t, DropIndex(_tabs, e));
        };
        _dock.TabDragStarting += (_, e) =>
        {
            if (e.Tab.Tag is not TabViewItem t) return;
            _dragFromDock = t;
            e.Data.RequestedOperation = DataPackageOperation.Move;
        };
        _dock.TabDragCompleted += (_, _) => _dragFromDock = null;
        _dock.TabDroppedOutside += (_, e) => { if (e.Tab.Tag is TabViewItem t) UndockTab(t); }; // dragged off the panel
        // The whole strip takes a tab from the tab area (its tab list handles drags itself, so these hear them anyway).
        strip.AllowDrop = true;
        strip.AddHandler(UIElement.DragEnterEvent, new DragEventHandler((_, e) => LogDragIn(e, "the panel")), true);
        strip.AddHandler(UIElement.DragOverEvent, new DragEventHandler((_, e) => Accept(e, FromTabs(e))), true);
        strip.AddHandler(UIElement.DropEvent, new DragEventHandler((_, e) =>
        {
            var t = FromTabs(e);
            _dragFromTabs = null;
            _pressedTab = null;
            if (Take(ref t) is { } tab) DockTab(tab, DropIndex(_dock, e));
        }), true);

        _dropZone.Height = 72;
        _dropZone.Margin = new Thickness(16, 0, 16, 16);
        _dropZone.VerticalAlignment = VerticalAlignment.Bottom;
        _dropZone.CornerRadius = new CornerRadius(8);
        _dropZone.BorderThickness = new Thickness(1);
        _dropZone.BorderBrush = Theme.B(p.Accent);
        _dropZone.Background = Theme.Soft(p.Accent);
        _dropZone.AllowDrop = true;
        _dropZone.Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new FontIcon { Glyph = "\uE90E", FontSize = 16, Foreground = Theme.B(p.AccentText) },
                new TextBlock { Text = "Bottom panel", Foreground = Theme.B(p.AccentText) },
            },
        };
        _dropZone.DragEnter += (_, e) => LogDragIn(e, "the drop zone");
        _dropZone.DragOver += (_, e) => Accept(e, FromTabs(e));
        _dropZone.Drop += (_, e) =>
        {
            _dropZone.Visibility = Visibility.Collapsed;
            var t = FromTabs(e);
            _dragFromTabs = null;
            _pressedTab = null;
            if (Take(ref t) is { } tab) DockTab(tab);
        };
        Grid.SetRowSpan(_dropZone, 3);
        Canvas.SetZIndex(_dropZone, 20);
        content.Children.Add(_dropZone);
        return content;
    }

    private TabViewItem? _pressedTab;
    private long _pressedAt;

    /// <summary>
    /// The tab-area tab being dragged: the one the drag's start named, else the one just pressed there (pressed in the
    /// last 15 s, and the drag carries no files or text, so it isn't something dragged in from another app).
    /// </summary>
    private TabViewItem? FromTabs(DragEventArgs e)
    {
        if (_dragFromTabs is not null) return _dragFromTabs;
        if (_pressedTab is not { } t || Environment.TickCount64 - _pressedAt > 15_000 || !CanDock(t)) return null;
        var d = e.DataView;
        if (d.Contains(StandardDataFormats.StorageItems) || d.Contains(StandardDataFormats.Text) || d.Contains(StandardDataFormats.WebLink)) return null;
        return t;
    }

    private void LogDragIn(DragEventArgs e, string where)
    {
        var t = FromTabs(e);
        Log.Write($"dock: drag enters {where}: {(t is null ? "nothing from the tab area" : TabText(t))}{(_dragFromTabs is null && t is not null ? " (by the press)" : "")}");
    }

    /// <summary>Takes a drag over this target when <paramref name="dragged"/> is the kind it takes.</summary>
    private static void Accept(DragEventArgs e, TabViewItem? dragged)
    {
        if (dragged is null) return;
        e.AcceptedOperation = DataPackageOperation.Move;
        e.Handled = true;
        e.DragUIOverride.IsCaptionVisible = false;
        e.DragUIOverride.IsGlyphVisible = false;
    }

    /// <summary>The dragged tab, once (the drop ends the drag), and logged.</summary>
    private static TabViewItem? Take(ref TabViewItem? dragged)
    {
        var t = dragged;
        dragged = null;
        if (t is not null) Log.Write($"dock: dropped {TabText(t)}");
        return t;
    }

    /// <summary>Where a dropped tab goes in a strip: before the first shown tab whose middle is right of the pointer.</summary>
    private static int DropIndex(TabView strip, DragEventArgs e)
    {
        var items = strip.TabItems.OfType<TabViewItem>().ToList();
        for (var i = 0; i < items.Count; i++)
            if (items[i].Visibility == Visibility.Visible && items[i].ActualWidth > 0 && e.GetPosition(items[i]).X < items[i].ActualWidth / 2)
                return i;
        return items.Count;
    }

    /// <summary>Crew, Inbox and Settings stay up top; a pinned tab is unpinned first.</summary>
    private bool CanDock(TabViewItem t) =>
        !ReferenceEquals(t, _home) && !ReferenceEquals(t, _inboxTab) && !ReferenceEquals(t, _settingsTab) && !ReferenceEquals(t, _gitTab)
        && !IsPinnedTab(t) && !_docked.ContainsKey(t) && _tabs.TabItems.Contains(t);

    /// <summary>Moves a tab into the bottom panel (at <paramref name="at"/> in its strip, else last) and shows it there.</summary>
    private void DockTab(TabViewItem t, int? at = null, bool show = true)
    {
        if (!CanDock(t)) return;
        if (ReferenceEquals(_tabs.SelectedItem, t)) _tabs.SelectedItem = PreviousMainTab(t);
        var title = TabTitle(TabText(t));
        var proxy = new TabViewItem
        {
            Header = title,
            IconSource = t.IconSource,
            IsClosable = t.IsClosable,
            Tag = t,
            KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden,
        };
        // Its title and icon follow the tab's (an issue's summary arrives, a terminal finishes).
        _dockWatch[t] = (
            t.RegisterPropertyChangedCallback(TabViewItem.HeaderProperty, (_, _) => title.Text = TabText(t)),
            t.RegisterPropertyChangedCallback(TabViewItem.IconSourceProperty, (_, _) => proxy.IconSource = t.IconSource));
        var back = new MenuFlyoutItem { Text = "Move back to tabs", Icon = new FontIcon { Glyph = "\uE740" } };
        back.Click += (_, _) => UndockTab(t);
        proxy.ContextFlyout = new MenuFlyout { Items = { back } };
        proxy.Tapped += (_, _) => // the shown tab clicked while minimized
        {
            if (!_dockFolded) return;
            FoldDock(false);
            _dockOpenedAt = Environment.TickCount64;
        };
        _docked[t] = proxy;
        t.Visibility = Visibility.Collapsed;
        if (_tabPages.TryGetValue(t, out var page)) MovePage(page, _dockPages);
        if (TerminalId(t) is { } id) DockedTerminals.Add(id);
        _dock.TabItems.Insert(Math.Clamp(at ?? _dock.TabItems.Count, 0, _dock.TabItems.Count), proxy);
        UpdateDock();
        if (show || _dock.SelectedItem is null) _dock.SelectedItem = proxy; // the panel never shows no page
        if (show) FoldDock(false);
        SizeTabs();
        ShowDockPage();
    }

    /// <summary>Moves a docked tab back to the main strip (at <paramref name="at"/>, after Crew) and selects it.</summary>
    private void UndockTab(TabViewItem t, int? at = null, bool select = true)
    {
        if (!Undock(t)) return;
        if (_tabPages.TryGetValue(t, out var page)) MovePage(page, _pages);
        if (at is { } i) MoveTab(t, () => Math.Max(i, PinnedEnd() + 1));
        if (select) _tabs.SelectedItem = t;
        SyncPages();
    }

    /// <summary>Takes the tab's place in the panel away and shows it in the main strip again. False: it wasn't docked.</summary>
    private bool Undock(TabViewItem t)
    {
        if (!_docked.Remove(t, out var proxy)) return false;
        if (_dockWatch.Remove(t, out var watch))
        {
            t.UnregisterPropertyChangedCallback(TabViewItem.HeaderProperty, watch.Header);
            t.UnregisterPropertyChangedCallback(TabViewItem.IconSourceProperty, watch.Icon);
        }
        _dock.TabItems.Remove(proxy);
        t.Visibility = Visibility.Visible;
        if (TerminalId(t) is { } id) DockedTerminals.Remove(id);
        if (ReferenceEquals(_dockShown, t)) { WidgetShown(t, false); _dockShown = null; }
        UpdateDock();
        SizeTabs();
        return true;
    }

    /// <summary>
    /// After the main strip's tabs change: a docked tab that left it (closed, or a widget's tab hidden) leaves the
    /// panel too; a page that stays (a saved widget keeps running) goes back with the others.
    /// </summary>
    private void SyncDock()
    {
        if (_moving) return;
        foreach (var t in _docked.Keys.Where(t => !_tabs.TabItems.Contains(t)).ToList())
            if (Undock(t) && _tabPages.TryGetValue(t, out var page)) MovePage(page, _pages);
        _tabHistory.RemoveAll(t => !_tabs.TabItems.Contains(t));
    }

    private static void MovePage(UIElement page, Panel to)
    {
        if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(page) is Panel from)
        {
            if (ReferenceEquals(from, to)) return;
            from.Children.Remove(page);
        }
        to.Children.Add(page);
    }

    /// <summary>Shown when it has tabs; its height from Settings (dragged last time), or just its strip when minimized.</summary>
    private void UpdateDock()
    {
        var any = _docked.Count > 0;
        _dockPanel.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        _dockHandle.Visibility = any && !_dockFolded ? Visibility.Visible : Visibility.Collapsed;
        _dockPages.Visibility = _dockFolded ? Visibility.Collapsed : Visibility.Visible;
        _dockFold.Content = new FontIcon { Glyph = _dockFolded ? "\uE70E" : "\uE70D", FontSize = 14 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_dockFold, _dockFolded ? "Restore panel" : "Minimize panel");
        if (!any) _dockRow.Height = new GridLength(0);
        else if (_dockFolded) _dockRow.Height = GridLength.Auto;
        else SizeDock(_host.Settings.BottomPanelHeight, save: false);
    }

    /// <summary>Minimized: only the panel's strip (a click on a tab brings it back up).</summary>
    private void FoldDock(bool fold)
    {
        if (_dockFolded == fold && _dockRow.Height.IsAbsolute == !fold) { ShowDockPage(); return; }
        _dockFolded = fold;
        UpdateDock();
        ShowDockPage();
    }

    /// <summary>The panel's height, kept between the strip's minimum and leaving room for the page above.</summary>
    private void SizeDock(double height, bool save)
    {
        if (_docked.Count == 0 || _dockFolded) return;
        var room = (_dockPanel.Parent as FrameworkElement)?.ActualHeight ?? 0;
        var max = room > 0 ? Math.Max(DockMin, room - PagesMin) : double.MaxValue;
        height = Math.Clamp(height, DockMin, max);
        if (Math.Abs(_dockRow.Height.Value - height) > 0.5 || !_dockRow.Height.IsAbsolute) _dockRow.Height = new GridLength(height);
        if (!save) return;
        _host.Settings.BottomPanelHeight = height;
        var onDisk = _host.SettingsStore.Load();
        onDisk.BottomPanelHeight = height;
        _host.SettingsStore.Save(onDisk);
    }

    /// <summary>Shows the panel's selected tab's page (none while minimized); a widget there hears it shows or hides.</summary>
    private void ShowDockPage()
    {
        var selected = (_dock.SelectedItem as TabViewItem)?.Tag as TabViewItem;
        foreach (var (t, _) in _docked)
            if (_tabPages.TryGetValue(t, out var page))
                page.Visibility = ReferenceEquals(t, selected) ? Visibility.Visible : Visibility.Collapsed;
        var shown = _dockFolded ? null : selected;
        if (ReferenceEquals(shown, _dockShown)) return;
        if (_dockShown is { } before) WidgetShown(before, false);
        _dockShown = shown;
        if (shown is not null) WidgetShown(shown, true);
    }

    /// <summary>A docked tab was selected (opened again, a terminal's agent, Ctrl+Tab): it shows in the panel; the tab area keeps its tab.</summary>
    private void TrackMainSelection(SelectionChangedEventArgs e)
    {
        if (_tabs.SelectedItem is not TabViewItem t) return;
        if (_docked.TryGetValue(t, out var proxy))
        {
            _tabs.SelectedItem = e.RemovedItems.OfType<TabViewItem>().FirstOrDefault(r => _tabs.TabItems.Contains(r) && !_docked.ContainsKey(r)) ?? PreviousMainTab(t);
            _dock.SelectedItem = proxy;
            FoldDock(false);
            return;
        }
        _tabHistory.Remove(t);
        _tabHistory.Add(t);
    }

    /// <summary>The tab shown before <paramref name="except"/> in the tab area (Crew when none).</summary>
    private TabViewItem PreviousMainTab(TabViewItem? except) =>
        _tabHistory.LastOrDefault(x => !ReferenceEquals(x, except) && _tabs.TabItems.Contains(x) && !_docked.ContainsKey(x)) ?? _home;

    /// <summary>A tab's title as text (an issue's "KEY · summary", a widget's name, a pinned tab's name).</summary>
    private static string TabText(TabViewItem t) => t.Header switch
    {
        TextBlock tb => tb.Text,
        Panel p when p.Children.OfType<TextBlock>().FirstOrDefault() is { } tb => tb.Text,
        _ => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(t) is { Length: > 0 } name ? name : "Tab",
    };

    private static string? TerminalId(TabViewItem t) => t.Tag is string tag && tag.StartsWith("term:", StringComparison.Ordinal) ? tag[5..] : null;

    /// <summary>Right-click a tab: Move to bottom panel (a widget's tab gets it at the end of its own menu).</summary>
    private void AddDockItem(MenuFlyout menu, TabViewItem t)
    {
        if (!CanDock(t)) return;
        var dock = new MenuFlyoutItem { Text = "Move to bottom panel", Icon = new FontIcon { Glyph = "\uE90E" } };
        dock.Click += (_, _) => DockTab(t);
        if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(dock);
    }

    /// <summary>
    /// Shows <paramref name="layer"/> over the Crew terminal <paramref name="terminal"/> (a diff its agent asked for),
    /// with that terminal's tab shown, in the tab area or the bottom panel. The layer's close brings the terminal back;
    /// its Open in tab closes it and runs <paramref name="openInTab"/>. False: no such terminal here.
    /// </summary>
    public bool ShowOverTerminal(string? terminal, Func<Action, Action, UIElement> layer, Action openInTab)
    {
        if (terminal is null) return false;
        var tab = _terminals.Keys.FirstOrDefault(t => TerminalId(t) == terminal);
        if (tab is null) return false;
        var view = _terminals[tab].View;
        UIElement? shown = null;
        void Close() { if (shown is not null) view.CloseLayer(shown); }
        shown = Page(layer(() => { Close(); openInTab(); }, Close));
        view.ShowLayer(shown);
        _tabs.SelectedItem = tab; // in the panel when docked (TrackMainSelection)
        return true;
    }
}

/// <summary>The line between the page and the bottom panel: drag it to size the panel (the resize cursor shows it).</summary>
internal sealed class DockHandle : Grid
{
    /// <summary>The new height while dragging, then Done once let go (to save it).</summary>
    public event Action<double>? Resized;
    public event Action? Done;
    public Func<double> Height0 { get; set; } = () => 0;
    private double _startY, _startHeight;
    private bool _dragging;

    public DockHandle()
    {
        Height = 6;
        Margin = new Thickness(0, 0, 0, -6); // over the gap between the page and the panel
        Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Canvas.SetZIndex(this, 5);
        ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.SizeNorthSouth);
        PointerPressed += (_, e) =>
        {
            if (!CapturePointer(e.Pointer)) return;
            _dragging = true;
            _startY = e.GetCurrentPoint(XamlRoot.Content).Position.Y;
            _startHeight = Height0();
            e.Handled = true;
        };
        PointerMoved += (_, e) =>
        {
            if (!_dragging) return;
            Resized?.Invoke(_startHeight - (e.GetCurrentPoint(XamlRoot.Content).Position.Y - _startY));
            e.Handled = true;
        };
        void End(object _, PointerRoutedEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            ReleasePointerCapture(e.Pointer);
            Done?.Invoke();
        }
        PointerReleased += End;
        PointerCaptureLost += (_, _) => { if (_dragging) { _dragging = false; Done?.Invoke(); } };
    }
}
