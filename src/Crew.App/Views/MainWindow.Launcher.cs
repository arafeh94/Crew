using Crew.App.Services;
using Crew.Core.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>
/// The widget launcher, from the sidebar's grid button (<see cref="WidgetLauncher"/>): every installed widget as a large
/// tile over the whole window right of the sidebar, with a search, the one on screen picked and the Marketplace last.
/// The button opens and closes it; a tile opens its widget in a tab (an ordinary one at the end of the strip, or,
/// pinned, its sidebar button's) and closes it, as does Esc, a click on its background or a pick in the sidebar. Widgets
/// pin as any tab does (Pin tab / Unpin tab): from the tile (the pin on hover, or its right-click menu) or the tab's
/// menu. The pinned ones are the sidebar's buttons below the launcher (<see cref="WidgetPins"/>, kept in Settings), the
/// others are a tab while open and otherwise only here. Its tiles are built once per widget and kept, so opening it
/// again, a search or a pin only re-arranges them.
/// </summary>
public sealed partial class MainWindow
{
    private WidgetPins _widgetPins = new([], []);
    private WidgetLauncher? _launcher;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _launcherWarm;
    /// <summary>The tab selected when the launcher opened: another one picked (the sidebar, the strip) closes it.</summary>
    private object? _launcherOver;

    /// <summary>
    /// The launcher's layer, for the window's root grid (over the tab strip and the page, right of the sidebar). Built
    /// with the window, empty: its tiles are built the first time it opens. A pick in the sidebar or the strip closes it.
    /// </summary>
    private UIElement LauncherLayer()
    {
        var launcher = _launcher = new WidgetLauncher(OpenWidget, OpenWidgetStoreTab, id => _widgetPins.IsPinned(id), SetWidgetPinned,
            PinTabText, UnpinTabText, // the same pin as a tab's
            () => _host.Settings.LauncherLayout, SaveLauncherLayout,
            () => _host.Settings.LauncherAutoGroup, SaveLauncherAutoGroup, WidgetKind,
            id => _widgetPages.Values.FirstOrDefault(p => p.Id == id)?.Color ?? WidgetColors.Of(id, null), // every installed widget has its page
            UninstallWidgetAsync);
        // Checked once the change settles: a pin from the launcher slides the selection onto the tab it puts in and
        // puts it back (SetWidgetPinned), and that's no reason to close.
        _tabs.SelectionChanged += (_, _) =>
        {
            if (!launcher.IsOpen) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (launcher.IsOpen && !ReferenceEquals(_tabs.SelectedItem, _launcherOver)) launcher.Close();
            });
        };
        // Its tiles built ahead, once the window has drawn and Crew is idle (the widgets' pages are listed by then).
        // Kept in a field: a timer nothing refers to can be collected before it fires (it did: no warm-up ran).
        var warm = _launcherWarm = DispatcherQueue.CreateTimer();
        warm.Interval = TimeSpan.FromSeconds(4);
        warm.IsRepeating = false;
        warm.Tick += (_, _) =>
        {
            _launcherWarm = null;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => launcher.Prepare(LauncherWidgets()));
        };
        warm.Start();
        return launcher.Root;
    }

    /// <summary>The installed widgets, by their pages (kept up to date with each widget): no widget file is read.</summary>
    private List<(string Id, string Name, string Glyph)> LauncherWidgets() => _widgetPages.Values
        .Where(p => _widgetPins.IsInstalled(p.Id))
        .Select(p => (p.Id, p.Name, p.Icon))
        .ToList();

    /// <summary>The sidebar's launcher button: opens the launcher, or closes it when it is open.</summary>
    private void ToggleLauncher()
    {
        if (_launcher is null) return;
        if (_launcher.IsOpen)
        {
            _launcher.Close();
            return;
        }
        var tiles = LauncherWidgets();
        // The widget on screen is the picked tile.
        var shown = _tabs.SelectedItem is TabViewItem t && _widgetPages.TryGetValue(t, out var page) ? page.Id : "";
        _launcherOver = _tabs.SelectedItem;
        _launcher.Show(tiles, shown);
    }

    /// <summary>
    /// Pins a widget (its button joins the sidebar's, last; its tab goes before Home, out of the bottom panel) or
    /// unpins it (its button leaves the sidebar; on screen, it stays as an ordinary tab just after Home, else it is only
    /// in the launcher, still running). Saved in Settings.
    /// </summary>
    private void SetWidgetPinned(string id, bool pin)
    {
        if (!(pin ? _widgetPins.Pin(id) : _widgetPins.Unpin(id))) return;
        SaveWidgetPins();
        Log.Write($"widgets: {(pin ? "pinned" : "unpinned")} {id}");
        var item = _widgetPages.FirstOrDefault(e => e.Value.Id == id).Key;
        if (item is null) return;
        var was = _tabs.SelectedItem;
        var selected = ReferenceEquals(was, item);
        if (pin && _docked.ContainsKey(item)) UndockTab(item, select: false); // pinned tabs live in the sidebar
        Restyle(item); // its header and ✕; the sidebar takes its button or lets it go
        if (pin)
        {
            if (_tabs.TabItems.Contains(item)) MoveTab(item, PinnedEnd);
            else _tabs.TabItems.Insert(PinnedEnd(), item); // from the launcher only: its page was running hidden
        }
        else if (selected) MoveTab(item, () => PinnedEnd() + 1);
        else if (!_docked.ContainsKey(item)) _tabs.TabItems.Remove(item);
        // A tab put in before the selected one slides the selection onto it (TabView keeps the index): put it back.
        if (was is not null && _tabs.TabItems.Contains(was) && !ReferenceEquals(_tabs.SelectedItem, was)) _tabs.SelectedItem = was;
    }

    /// <summary>
    /// A widget menu's Pin tab / Unpin tab, as every tab's (its sidebar button's right-click, its tab's ⋯ and
    /// right-click), for an installed widget. True when it was added.
    /// </summary>
    private bool AddWidgetPinItem(MenuFlyout menu, WidgetPage page)
    {
        if (!_widgetPins.IsInstalled(page.Id)) return false;
        var pinned = _widgetPins.IsPinned(page.Id);
        if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(PinTabItem(pinned, () => SetWidgetPinned(page.Id, !pinned)));
        return true;
    }

    /// <summary>The pinned widgets in the order the strip (and so the sidebar) shows them now, saved when it changed.</summary>
    private void SaveWidgetOrder()
    {
        var order = _tabs.TabItems.OfType<TabViewItem>()
            .Select(t => _widgetPages.TryGetValue(t, out var p) ? p.Id : null)
            .OfType<string>();
        if (_widgetPins.Order(order)) SaveWidgetPins();
    }

    /// <summary>Each widget's kind (its meta.json's "type"), read once per widget.</summary>
    private readonly Dictionary<string, string?> _widgetKinds = new(StringComparer.Ordinal);

    private string? WidgetKind(string id)
    {
        if (_widgetKinds.TryGetValue(id, out var kind)) return kind;
        try { kind = Crew.Core.Widgets.Gallery.TypeOf(WidgetHost.Instance.Store.CurrentDir(id)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { kind = null; }
        return _widgetKinds[id] = kind;
    }

    private void SaveLauncherAutoGroup(bool on)
    {
        _host.Settings.LauncherAutoGroup = on;
        var onDisk = _host.SettingsStore.Load();
        onDisk.LauncherAutoGroup = on;
        _host.SettingsStore.Save(onDisk);
    }

    /// <summary>The launcher as the owner arranged it (dragged tiles, folders), kept in Settings as the pins are.</summary>
    private void SaveLauncherLayout(List<Crew.Core.Widgets.LauncherEntry> layout)
    {
        _host.Settings.LauncherLayout = layout;
        var onDisk = _host.SettingsStore.Load();
        onDisk.LauncherLayout = layout;
        _host.SettingsStore.Save(onDisk);
    }

    /// <summary>Keeps the pins in Settings (and in the copy Crew holds), as the sidebar's other state is kept.</summary>
    private void SaveWidgetPins()
    {
        var ids = _widgetPins.ToSettings();
        void Remember(Crew.Core.Settings.CrewSettings s) => s.PinnedWidgets = [.. ids];
        Remember(_host.Settings);
        var onDisk = _host.SettingsStore.Load();
        Remember(onDisk);
        _host.SettingsStore.Save(onDisk);
    }
}
