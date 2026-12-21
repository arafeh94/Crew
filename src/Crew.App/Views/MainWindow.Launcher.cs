using Crew.App.Services;
using Crew.Core.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Crew.App.Views;

/// <summary>
/// The widget launcher, under the sidebar's toggle: every installed widget as a tile (its icon and name, by name) in a
/// grid that opens beside the button, with a search over it once there are many, and the Marketplace last. A tile opens
/// its widget as its sidebar button does and closes the launcher; Esc or a click outside closes it. Each tile pins or
/// unpins its widget (the pin on hover, or its right-click menu): the pinned ones are the sidebar's buttons below the
/// launcher (<see cref="WidgetPins"/>, kept in Settings), the others are only here. The grid is the shared
/// <see cref="GridPicker"/>: its tiles are built once per widget and kept, so a search or a pin only re-arranges them.
/// </summary>
public sealed partial class MainWindow
{
    private WidgetPins _widgetPins = new([], []);
    private GridPicker? _launcher;

    private void OpenLauncher(FrameworkElement anchor)
    {
        _launcher ??= NewLauncher();
        // Names and icons from the pages (kept up to date with each widget): no widget file is read to open it.
        var tiles = _widgetPages.Values
            .Where(p => _widgetPins.IsInstalled(p.Id))
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(p => p.Id, StringComparer.Ordinal)
            .Select(p => (p.Id, p.Name, p.Icon))
            .ToList();
        // The widget on screen is the highlighted tile.
        var shown = _tabs.SelectedItem is TabViewItem t && _widgetPages.TryGetValue(t, out var page) ? page.Id : "";
        _launcher.Set(tiles, shown);
        _launcher.OpenAt(anchor);
    }

    private GridPicker NewLauncher()
    {
        var picker = new GridPicker(columns: 4)
        {
            Header = "Widgets",
            Command = true,
            PinnedOf = id => _widgetPins.IsPinned(id),
            PinLabel = "Pin to sidebar",
            UnpinLabel = "Unpin from sidebar",
            SearchFrom = 9,
            MaxRows = 5,
            TileIconSize = 20,
            Placement = FlyoutPlacementMode.RightEdgeAlignedTop, // out of the sidebar, like a start menu
            TimingName = "widget launcher",
            Add = ("Marketplace", OpenWidgetStoreTab),
        };
        picker.Changed += OpenWidget;
        picker.PinChanged += SetWidgetPinned;
        return picker;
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
    /// A widget menu's Pin to sidebar / Unpin from sidebar (its sidebar button's right-click, its tab's ⋯ and
    /// right-click), for an installed widget. True when it was added.
    /// </summary>
    private bool AddWidgetPinItem(MenuFlyout menu, WidgetPage page)
    {
        if (!_widgetPins.IsInstalled(page.Id)) return false;
        var pinned = _widgetPins.IsPinned(page.Id);
        var item = new MenuFlyoutItem
        {
            Text = pinned ? "Unpin from sidebar" : "Pin to sidebar",
            Icon = new FontIcon { Glyph = pinned ? "\uE77A" : "\uE718" },
        };
        item.Click += (_, _) => SetWidgetPinned(page.Id, !pinned);
        if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(item);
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
