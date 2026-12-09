using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The pinned tabs (pinned issues, reports, widgets…) in a sidebar down the window's left, full height, as in
/// Firefox: the toggle on top, then one button per pinned tab, then + (the widget launcher, where widgets pin).
/// The toggle hides it: then only the toggle is left, before the tabs, and Crew remembers which. The pinned tabs
/// stay tabs underneath (their pages, menus, saving and reopening as before), hidden in the strip; a button selects
/// its tab. One button per tab, built once and kept: a pin, unpin or move only places it.
/// </summary>
public sealed partial class MainWindow
{
    private const double SideWidth = 48;
    private readonly Grid _sidebar = new() { Width = SideWidth };
    private readonly StackPanel _sidePins = new() { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Dictionary<TabViewItem, SideEntry> _sideButtons = [];
    private Button _sideToggle = null!;
    private Button _sideAdd = null!;

    /// <summary>A pinned tab's place in the sidebar: the cell in the stack, the open tab's background and mark, the button.</summary>
    private sealed record SideEntry(Grid Cell, Border Back, Border Mark, Button Button);

    private bool SidebarHidden => _host.Settings.SidebarHidden;

    /// <summary>Builds the sidebar (once) and places the toggle where it belongs.</summary>
    private UIElement Sidebar()
    {
        _sidebar.Background = Brush("CrewStripBackground");
        _sidebar.BorderBrush = Theme.B(Theme.Current.Border);
        _sidebar.BorderThickness = new Thickness(0, 0, 1, 0);
        _sidebar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _sidebar.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _sideToggle = SideButton(new FontIcon { Glyph = "\uE90C", FontSize = 15 }, "Hide sidebar");
        _sideToggle.Click += (_, _) => SetSidebarHidden(!SidebarHidden);
        _sideAdd = SideButton(new FontIcon { Glyph = "\uE710", FontSize = 13 }, "Pin a widget");
        _sideAdd.Click += (_, _) => OpenLauncher(_sideAdd);
        var column = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center, Children = { _sidePins, _sideAdd } };
        Grid.SetRow(column, 1);
        _sidebar.Children.Add(column);
        _tabs.SelectionChanged += (_, _) => ShowSideSelection();
        PlaceSideToggle();
        return _sidebar;
    }

    /// <summary>A sidebar button: a caption button (the title bar's look and hover), square and rounded.</summary>
    private static Button SideButton(UIElement icon, string name)
    {
        var b = CaptionButton(icon, name, 34);
        b.Width = 36;
        b.CornerRadius = new CornerRadius(7);
        b.HorizontalAlignment = HorizontalAlignment.Center;
        return b;
    }

    /// <summary>Open: the toggle tops the sidebar. Hidden: the sidebar goes and the toggle leads the tab strip.</summary>
    private void PlaceSideToggle()
    {
        if (_sideToggle.Parent is Panel holder) holder.Children.Remove(_sideToggle);
        if (ReferenceEquals(_tabs.TabStripHeader, _sideToggle)) _tabs.TabStripHeader = null;
        if (SidebarHidden)
        {
            _sideToggle.Margin = new Thickness(6, 4, 2, 0);
            _sideToggle.VerticalAlignment = VerticalAlignment.Top;
            _tabs.TabStripHeader = _sideToggle;
            _sidebar.Visibility = Visibility.Collapsed;
        }
        else
        {
            _sideToggle.Margin = new Thickness(0, 6, 0, 6);
            _sidebar.Children.Add(_sideToggle);
            _sidebar.Visibility = Visibility.Visible;
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_sideToggle, SidebarHidden ? "Show sidebar" : "Hide sidebar");
        SizeTabs();
    }

    /// <summary>Hides or shows the sidebar and remembers it (Settings).</summary>
    private void SetSidebarHidden(bool hidden)
    {
        void Remember(Crew.Core.Settings.CrewSettings s) => s.SidebarHidden = hidden;
        Remember(_host.Settings);
        var onDisk = _host.SettingsStore.Load();
        Remember(onDisk);
        _host.SettingsStore.Save(onDisk);
        PlaceSideToggle();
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
            if (_tabs.TabItems.Contains(t) && !_docked.ContainsKey(t)) t.Visibility = Visibility.Visible;
        }
        for (var i = 0; i < pinned.Count; i++)
        {
            var t = pinned[i];
            var entry = SideEntryOf(t);
            t.Visibility = Visibility.Collapsed; // in the sidebar, not the strip
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(entry.Button, SideName(t));
            var at = _sidePins.Children.IndexOf(entry.Cell);
            if (at == i) continue;
            if (at >= 0) _sidePins.Children.RemoveAt(at);
            _sidePins.Children.Insert(i, entry.Cell);
        }
        // Tabs gone for good (a removed widget, a closed tab) drop their button.
        foreach (var gone in _sideButtons.Keys.Where(t => !_tabs.TabItems.Contains(t) && !_widgetPages.ContainsKey(t)).ToList())
            _sideButtons.Remove(gone);
        ShowSideSelection();
    }

    private static string SideName(TabViewItem t) =>
        Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(t) is { Length: > 0 } name ? name : "Pinned tab";

    /// <summary>A pinned tab's button (made the first time): its icon, following the tab's; a click selects the tab.</summary>
    private SideEntry SideEntryOf(TabViewItem t)
    {
        if (_sideButtons.TryGetValue(t, out var known)) return known;
        var icon = new IconSourceElement { IconSource = t.IconSource ?? new FontIconSource { Glyph = "\uE718" }, Width = 16, Height = 16 };
        t.RegisterPropertyChangedCallback(TabViewItem.IconSourceProperty, (_, _) => icon.IconSource = t.IconSource ?? new FontIconSource { Glyph = "\uE718" });
        var button = SideButton(icon, SideName(t));
        button.Click += (_, _) => _tabs.SelectedItem = t;
        button.ContextFlyout = t.ContextFlyout; // right-click: the tab's own menu (Unpin, the widget's items…)
        var mark = new Border
        {
            Width = 3,
            Height = 18,
            CornerRadius = new CornerRadius(1.5),
            Background = Theme.B(Theme.Current.Accent),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(-6, 0, 0, 0),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        var back = new Border { CornerRadius = new CornerRadius(7), Child = button };
        var entry = new SideEntry(new Grid { Children = { back, mark } }, back, mark, button);
        _sideButtons[t] = entry;
        return entry;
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
