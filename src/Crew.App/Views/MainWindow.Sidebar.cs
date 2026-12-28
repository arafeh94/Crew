using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The pinned tabs (pinned issues, reports, widgets…) in a sidebar down the window's left, as in Firefox: the toggle
/// at the start of the tab strip, then under it the widget launcher (every installed widget, where widgets pin), one
/// button per pinned tab, and + (the Marketplace); at its foot, the bottom panels' buttons (MainWindow.PanelButton). The strip and the sidebar share a colour, so together they frame
/// the page, whose top-left corner is rounded.
/// The toggle never moves: it slides the sidebar shut (the page takes the width) and open again, and Crew remembers
/// which. The pinned tabs stay tabs underneath (their pages, menus, saving and reopening as before), hidden in the
/// strip; a button selects its tab. One button per tab, built once and kept: a pin, unpin or move only places it.
/// </summary>
public sealed partial class MainWindow
{
    private const double SideWidth = 48;
    private readonly Grid _sidebar = new() { Width = SideWidth };
    private readonly StackPanel _sidePins = new() { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Dictionary<TabViewItem, SideEntry> _sideButtons = [];
    private Button _sideAdd = null!;
    /// <summary>A short line between the launcher and the pinned buttons, shown while there are any.</summary>
    private readonly Border _sideRule = new() { Width = 20, Height = 1, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false };
    /// <summary>The page's rounded top-left corner, drawn in the frame's colour (shown with the sidebar).</summary>
    private readonly Microsoft.UI.Xaml.Shapes.Path _sideCorner = new() { IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    /// <summary>The same at its bottom-left, while the bottom panel or the status line is under the page.</summary>
    private readonly Microsoft.UI.Xaml.Shapes.Path _sideFoot = new() { IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Visibility = Visibility.Collapsed };
    private Storyboard? _sideSlide;
    /// <summary>The buttons (their column, the panel buttons at the foot): they slide and fade (on the GPU) while the sidebar opens or shuts.</summary>
    private readonly Grid _sideBody = new();
    private readonly StackPanel _sideColumn = new() { Spacing = 4, Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
    /// <summary>The tab strip's start: the toggle, then the panel buttons while the sidebar is hidden.</summary>
    private readonly Grid _stripHeader = new();
    private readonly TranslateTransform _sideShift = new();

    /// <summary>A pinned tab's place in the sidebar: the cell in the stack, the open tab's background and mark, the button.</summary>
    private sealed record SideEntry(Grid Cell, Border Back, Border Mark, Button Button);

    private bool SidebarHidden => _host.Settings.SidebarHidden;

    /// <summary>
    /// Builds the sidebar (once): the toggle into the tab strip's start, the buttons' column, the page's corner.
    /// Returns the column, for row 1 column 0 of the window; the corner goes over the page's top-left.
    /// </summary>
    private (UIElement Column, UIElement Corner) Sidebar()
    {
        _sidebar.Background = Brush("CrewStripBackground");
        var toggle = SideButton(new FontIcon { Glyph = "\uE90C", FontSize = 16 }, "Hide sidebar");
        toggle.Click += (_, _) => SetSidebarHidden(!SidebarHidden, toggle);
        // As wide as the sidebar, so the tabs start where the page does.
        _stripHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SideWidth) });
        _stripHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _stripHeader.Children.Add(toggle);
        _tabs.TabStripHeader = _stripHeader;
        toggle.VerticalAlignment = VerticalAlignment.Center;
        _sideAdd = SideButton(new FontIcon { Glyph = "\uE710", FontSize = 14 }, "Marketplace");
        _sideAdd.Click += (_, _) => OpenWidgetStoreTab(); // + adds a widget from the Marketplace (pinned when installed)
        // Under the toggle: the launcher, every installed widget in a grid; the pinned ones are the buttons below it.
        var launcher = SideButton(new FontIcon { Glyph = "\uE71D", FontSize = 16 }, "Widgets"); // all apps: a grid of squares
        launcher.Click += (_, _) => ToggleLauncher(); // the whole window right of the sidebar, as Launchpad
        _sideRule.Background = Theme.B(Theme.Current.Border);
        _sideColumn.Children.Add(launcher);
        _sideColumn.Children.Add(_sideRule);
        _sideColumn.Children.Add(_sidePins);
        _sideColumn.Children.Add(_sideAdd);
        // The pins take what the panel buttons at the foot leave (many of them are cut there, never under it).
        _sideBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _sideBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _sideBody.RenderTransform = _sideShift;
        _sideBody.Children.Add(_sideColumn);
        _sidebar.Children.Add(_sideBody);
        BuildPanelButtons();
        PlacePanelButtons();
        _sidebar.Width = SidebarHidden ? 0 : SideWidth;
        _sidebar.Opacity = SidebarHidden ? 0 : 1;
        _sideCorner.Fill = Brush("CrewStripBackground");
        _sideCorner.Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), "M0,0 H10 A10,10 0 0 0 0,10 Z");
        _sideFoot.Fill = _sideCorner.Fill;
        _sideFoot.Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), "M0,0 A10,10 0 0 0 10,10 H0 Z");
        _sideFoot.Opacity = _sideCorner.Opacity = _sidebar.Opacity;
        Named(toggle, SidebarHidden ? "Show sidebar" : "Hide sidebar");
        _tabs.SelectionChanged += (_, _) => ShowSideSelection();
        return (_sidebar, _sideCorner);
    }

    /// <summary>The page's bottom-left corner is rounded only over something in the frame's colour, not at the window's edge.</summary>
    private void ShowSideFoot() =>
        _sideFoot.Visibility = _fullView is null && (PanelOpen || _statusLine.Visibility == Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>A sidebar button: flat and rounded, the icon bright, a soft fill on hover (the caption buttons' paint).</summary>
    private static Button SideButton(UIElement icon, string name)
    {
        var p = Theme.Current;
        var b = new Button
        {
            Content = icon,
            Width = 36,
            Height = 34,
            Padding = new Thickness(0),
            MinWidth = 0,
            MinHeight = 0,
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Center,
            IsTabStop = false,
            UseSystemFocusVisuals = false,
        };
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Paint(b, clear, Hex(p.Card), Hex(p.Card2), Hex(p.Text1), Hex(p.Text1), clear, clear);
        Named(b, name);
        return b;
    }

    /// <summary>
    /// A sidebar button's name: read by screen readers, and shown beside it on hover (the user asked for it: the icons
    /// alone don't say which tab is which). Set again when the tab's name changes.
    /// </summary>
    private static void Named(Button b, string name)
    {
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, name);
        Hint(b, name, Microsoft.UI.Xaml.Controls.Primitives.PlacementMode.Right);
    }

    /// <summary>
    /// Opens or shuts the sidebar and remembers it (Settings). Its width changes once (one layout of the page, not one a
    /// frame: animating the width redrew the whole page every frame and lagged); only the buttons slide and fade, on the
    /// GPU: in after it opens (120 ms), out before it shuts (90 ms).
    /// </summary>
    private void SetSidebarHidden(bool hidden, Button toggle)
    {
        void Remember(Crew.Core.Settings.CrewSettings s) => s.SidebarHidden = hidden;
        Remember(_host.Settings);
        var onDisk = _host.SettingsStore.Load();
        Remember(onDisk);
        _host.SettingsStore.Save(onDisk);
        Named(toggle, hidden ? "Show sidebar" : "Hide sidebar");
        if (hidden) _launcher?.Close(); // its button goes with the sidebar

        _sideSlide?.Stop(); // a second click mid-slide turns it around
        _sideSlide = null;
        if (!hidden)
        {
            _sidebar.Width = SideWidth;
            _sidebar.Opacity = _sideCorner.Opacity = _sideFoot.Opacity = 1;
            PlacePanelButtons();
            SizeTabs();
        }
        var time = TimeSpan.FromMilliseconds(hidden ? 90 : 120);
        var ease = new CubicEase { EasingMode = hidden ? EasingMode.EaseIn : EasingMode.EaseOut };
        var move = new DoubleAnimation { From = hidden ? 0 : -14, To = hidden ? -14 : 0, Duration = time, EasingFunction = ease };
        Storyboard.SetTarget(move, _sideShift);
        Storyboard.SetTargetProperty(move, "X");
        var fade = new DoubleAnimation { From = hidden ? 1 : 0, To = hidden ? 0 : 1, Duration = time, EasingFunction = ease };
        Storyboard.SetTarget(fade, _sideBody);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var slide = _sideSlide = new Storyboard { Children = { move, fade } };
        slide.Completed += (_, _) =>
        {
            if (!ReferenceEquals(_sideSlide, slide)) return;
            slide.Stop(); // back to the set values: the column in place, shown
            _sideSlide = null;
            if (!hidden) return;
            _sidebar.Width = 0;
            _sidebar.Opacity = _sideCorner.Opacity = _sideFoot.Opacity = 0;
            PlacePanelButtons();
            SizeTabs();
        };
        slide.Begin();
    }

    /// <summary>
    /// The pinned tabs' buttons in strip order: new pins get a button (built once), unpinned ones leave the sidebar
    /// and show in the strip again, the rest are only re-placed. Run when tabs come, go, move or are pinned.
    /// </summary>
    private void SyncSidebar()
    {
        if (_moving) return; // back in a moment (MoveTab syncs after)
        var pinned = _tabs.TabItems.OfType<TabViewItem>().Where(IsPinnedTab).ToList();
        foreach (var (t, entry) in _sideButtons)
        {
            if (pinned.Contains(t) || !_sidePins.Children.Contains(entry.Cell)) continue;
            _sidePins.Children.Remove(entry.Cell);
            // Back in the strip, or (an unpinned widget) out of it until the launcher opens it: shown when it's there.
            if (!_docked.ContainsKey(t)) t.Visibility = Visibility.Visible;
        }
        for (var i = 0; i < pinned.Count; i++)
        {
            var t = pinned[i];
            var entry = SideEntryOf(t);
            t.Visibility = Visibility.Collapsed; // in the sidebar, not the strip
            Named(entry.Button, SideName(t));
            var at = _sidePins.Children.IndexOf(entry.Cell);
            if (at == i) continue;
            if (at >= 0) _sidePins.Children.RemoveAt(at);
            _sidePins.Children.Insert(i, entry.Cell);
        }
        // Tabs gone for good (a removed widget, a closed tab) drop their button.
        foreach (var gone in _sideButtons.Keys.Where(t => !_tabs.TabItems.Contains(t) && !_widgetPages.ContainsKey(t)).ToList())
            _sideButtons.Remove(gone);
        _sideRule.Visibility = _sidePins.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowSideSelection();
    }

    private static string SideName(TabViewItem t) =>
        Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(t) is { Length: > 0 } name ? name : "Pinned tab";

    /// <summary>The tab's icon at the sidebar's size, whole (a glyph as a FontIcon; other icons as they are).</summary>
    private static UIElement SideIcon(TabViewItem t) => t.IconSource switch
    {
        FontIconSource f => new FontIcon { Glyph = f.Glyph, FontFamily = f.FontFamily, FontSize = 16 },
        { } s when WidgetIcon.DrawingOf(s) is { } drawing => new WidgetIcon { Icon = drawing, IconSize = 16, Foreground = Theme.B(Theme.Current.Text1) },
        SymbolIconSource s => new SymbolIcon { Symbol = s.Symbol },
        { } other => new IconSourceElement { IconSource = other },
        null => new FontIcon { Glyph = "\uE718", FontSize = 16 },
    };

    /// <summary>A pinned tab's button (made the first time): its icon, following the tab's; a click selects the tab.</summary>
    private SideEntry SideEntryOf(TabViewItem t)
    {
        if (_sideButtons.TryGetValue(t, out var known)) return known;
        var button = SideButton(SideIcon(t), SideName(t));
        t.RegisterPropertyChangedCallback(TabViewItem.IconSourceProperty, (_, _) => button.Content = SideIcon(t));
        button.Click += (_, _) =>
        {
            _launcher?.Close(); // the tab on screen already: still what the click is for
            _tabs.SelectedItem = t;
        };
        button.ContextFlyout = t.ContextFlyout; // right-click: the tab's own menu (Unpin, the widget's items…)
        var mark = SideMark();
        var back = new Border { CornerRadius = new CornerRadius(7), Child = button };
        var entry = new SideEntry(new Grid { Children = { back, mark } }, back, mark, button);
        _sideButtons[t] = entry;
        AddSideDrag(t, entry);
        return entry;
    }

    /// <summary>The accent mark at the sidebar's edge beside the button of what's open (hidden until it is).</summary>
    private static Border SideMark() => new()
    {
        Width = 3,
        Height = 16,
        CornerRadius = new CornerRadius(1.5),
        Background = Theme.B(Theme.Current.Accent),
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(-6, 0, 0, 0),
        Visibility = Visibility.Collapsed,
        IsHitTestVisible = false,
    };

    /// <summary>
    /// Drag a pinned tab's button up or down to reorder (as in the strip): past a few pixels it follows the pointer and
    /// the others make room; dropped, the tab moves among the pinned ones and the order is saved. A click without a
    /// drag still opens the tab (the button keeps the pointer until the drag starts).
    /// </summary>
    private void AddSideDrag(TabViewItem t, SideEntry entry)
    {
        var cell = entry.Cell;
        var shift = new TranslateTransform();
        cell.RenderTransform = shift;
        double? startY = null;
        var dragging = false;
        var from = 0;

        double Slot() => cell.ActualHeight + _sidePins.Spacing;
        int Target() => Math.Clamp(from + (int)Math.Round(shift.Y / Slot()), 0, _sidePins.Children.Count - 1);

        void MakeRoom()
        {
            var to = Target();
            for (var j = 0; j < _sidePins.Children.Count; j++)
            {
                if (_sidePins.Children[j] is not UIElement other || ReferenceEquals(other, cell)) continue;
                var y = from < to && j > from && j <= to ? -Slot() : from > to && j >= to && j < from ? Slot() : 0;
                if (other.RenderTransform is TranslateTransform moved) moved.Y = y;
                else other.RenderTransform = new TranslateTransform { Y = y };
            }
        }

        void Finish(bool drop)
        {
            if (startY is null) return;
            startY = null;
            if (!dragging) return;
            dragging = false;
            var to = Target();
            Canvas.SetZIndex(cell, 0);
            foreach (var c in _sidePins.Children)
                if (c.RenderTransform is TranslateTransform moved) moved.Y = 0;
            if (!drop || to == from) return;
            // Its place among the pinned tabs in the strip: where the one now at "to" is, once it's taken out.
            var pinned = _tabs.TabItems.OfType<TabViewItem>().Where(IsPinnedTab).Where(x => !ReferenceEquals(x, t)).ToList();
            var selected = ReferenceEquals(_tabs.SelectedItem, t);
            MoveTab(t, () => to < pinned.Count ? _tabs.TabItems.IndexOf(pinned[to]) : PinnedEnd());
            if (selected) _tabs.SelectedItem = t;
            SavePins();
        }

        cell.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) =>
        {
            if (!e.GetCurrentPoint(cell).Properties.IsLeftButtonPressed) return;
            startY = e.GetCurrentPoint(_sidePins).Position.Y;
            dragging = false;
        }), handledEventsToo: true);
        cell.AddHandler(UIElement.PointerMovedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) =>
        {
            if (startY is not { } y0) return;
            var dy = e.GetCurrentPoint(_sidePins).Position.Y - y0;
            if (!dragging)
            {
                if (Math.Abs(dy) < 6) return;
                dragging = true;
                from = _sidePins.Children.IndexOf(cell);
                Canvas.SetZIndex(cell, 1);
                cell.CapturePointer(e.Pointer); // from the button: no click when it's let go
            }
            shift.Y = dy;
            MakeRoom();
        }), handledEventsToo: true);
        cell.AddHandler(UIElement.PointerReleasedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) =>
        {
            if (dragging) cell.ReleasePointerCapture(e.Pointer);
            Finish(drop: true);
        }), handledEventsToo: true);
        cell.PointerCaptureLost += (_, _) => Finish(drop: dragging);
        cell.PointerCanceled += (_, _) => Finish(drop: false);
    }

    /// <summary>The open tab's button: its background and the accent mark at the sidebar's edge.</summary>
    private void ShowSideSelection()
    {
        foreach (var (t, entry) in _sideButtons)
        {
            var open = ReferenceEquals(_tabs.SelectedItem, t);
            entry.Mark.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            entry.Back.Background = open ? Theme.B(Theme.Current.Card) : null;
        }
    }
}
