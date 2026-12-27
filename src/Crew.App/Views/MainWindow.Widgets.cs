using Crew.App.Services;
using Crew.Core.Board;
using Crew.Core.Widgets;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>
/// Widget tabs. Every installed (saved) widget is in the sidebar's launcher; the pinned ones (<see cref="WidgetPins"/>:
/// all of them until the first unpin, and each new install) also sit before Home (first in the strip, as browsers keep
/// pinned tabs), shown as the sidebar's buttons, their tabs only their icon, with no ✕. An unpinned one runs from
/// Crew's start with no tab; the launcher opens it as an ordinary tab (icon, name, ⋯ and ✕), whose ✕ only hides it
/// again. The sidebar's + opens the Marketplace to add one. A widget being built (not saved yet) shows its icon, name,
/// ⋯ and ✕ until it's saved, then is pinned.
/// </summary>
public sealed partial class MainWindow
{
    private const string WidgetTag = "widget:";
    private readonly Dictionary<TabViewItem, WidgetPage> _widgetPages = [];
    private readonly Dictionary<TabViewItem, UIElement> _widgetHeaders = [];
    private IReadOnlyList<Crew.Core.Jira.JiraIssue> _shownIssues = [];
    private IssuePreview? _panelPreview;
    private ContextWindow? _lastWindow;

    private void StartWidgets()
    {
        FileHandlerHost.Start();
        var host = WidgetHost.Instance;
        host.Snapshot = Snapshot;
        host.FullScreenChanged = WidgetFullScreen;
        host.FocusIssue = key =>
        {
            _tabs.SelectedItem = _home;
            ShowTaskPanel(key);
        };
        AppWindow.Changed += (_, e) => { if (e.DidSizeChange || e.DidPresenterChange || e.DidVisibilityChange) RaiseWindowEvent(); };
        _pages.SizeChanged += (_, _) => RaiseWindowEvent();
        Closed += async (_, _) =>
        {
            foreach (var page in _widgetPages.Values.ToList()) await page.CloseAsync(discard: !page.Saved);
        };
        Hook(() => host.ButtonsChanged += CardButtonsChanged, () => host.ButtonsChanged -= CardButtonsChanged);
        // A new Crew carries new gallery files: widgets installed from the gallery that nobody changed take them now.
        // One whose assets have to be downloaded first keeps its old copy for now (WidgetUpdates, below).
        WidgetUpdates.Clean();
        var gallery = WidgetUpdates.Gallery();
        var updates = new List<(string Id, GalleryItem Item)>();
        var preinstalled = new List<GalleryItem>();
        try
        {
            var updated = host.Store.UpdateFromGallery(gallery, WidgetUpdates.Packs, updates);
            if (updated.Count > 0) Log.Write($"widgets: updated from the gallery: {string.Join(", ", updated)}");
        }
        catch (Exception ex) { Log.Write($"widgets: update from the gallery: {ex.Message}"); }
        // Gallery widgets marked preinstalled: put in once, the first start that has them (one removed stays removed).
        try
        {
            var added = host.Store.InstallPreinstalled(gallery, WidgetUpdates.Packs, preinstalled);
            if (added.Count > 0) Log.Write($"widgets: preinstalled: {string.Join(", ", added)}");
        }
        catch (Exception ex) { Log.Write($"widgets: preinstall: {ex.Message}"); }
        // The pinned ones first, in the sidebar's order; then the others, running with no tab (in the launcher).
        var saved = host.Store.LoadSaved();
        _widgetPins = new WidgetPins(_host.Settings.PinnedWidgets, saved.Select(i => i.Id));
        foreach (var id in _widgetPins.Pinned) AddWidgetTab(new WidgetPage(id, isNew: false, Pinned, Removed), select: false);
        foreach (var info in saved.Where(i => !_widgetPins.IsPinned(i.Id)))
            AddWidgetTab(new WidgetPage(info.Id, isNew: false, Pinned, Removed), select: false);
        WidgetUpdates.Start(updates, preinstalled);
    }

    /// <summary>Pinned in the sidebar: installed (saved) and among the pins. One being built isn't until it's saved.</summary>
    private bool IsPinned(WidgetPage page) => _widgetPins.IsPinned(page.Id) && page.Saved;

    private IReadOnlyList<WidgetButton> _cardButtons = [];

    /// <summary>Board rows draw widgets' card buttons when they are built: redraw the board when those change.</summary>
    private void CardButtonsChanged()
    {
        var now = WidgetHost.Instance.Buttons(ButtonPlaces.Card).Select(x => x.Button).ToList();
        if (now.SequenceEqual(_cardButtons)) return;
        _cardButtons = now;
        RenderBoard();
    }

    /// <summary>A card button's payload: the row's issue and what the row shows about it.</summary>
    private static CardClick CardPayload(TaskRow t) => new(
        WidgetHost.IssueOf(t.Key, new IssuePreview(t.Summary, t.Type, t.Status, t.InStatus, t.Priority)),
        Math.Round(t.InStatus.TotalHours, 1),
        t.Stale,
        t.SubtasksTotal > 0 ? new ContextSubtasks(t.SubtasksDone, t.SubtasksTotal) : null);

    /// <summary>A title-bar button's payload: the selected tab, and the issue on screen in it.</summary>
    private TitlebarClick TitlebarPayload() => _tabs.SelectedItem switch
    {
        var home when ReferenceEquals(home, _home) => new("home", FocusedIssue()),
        TabViewItem { Tag: string tag } when tag.StartsWith(WidgetTag, StringComparison.Ordinal) => new("widget", null),
        TabViewItem { Tag: string key } when !key.Contains(':') => new("issue", WidgetHost.IssueOf(key)),
        _ => new("other", null),
    };

    /// <summary>
    /// A widget's tab: one per widget. One already open (asleep, say, when its title-bar button is clicked) is shown,
    /// which wakes it, never a second page over the same folder: uninstalling one of two left the other reading a
    /// deleted folder, and Crew closed.
    /// </summary>
    public void AddInstalledWidget(string id, bool select = true)
    {
        if (_widgetPages.Values.Any(p => p.Id == id))
        {
            if (select) OpenWidget(id);
            return;
        }
        // Just installed (the Marketplace, an unpacked pack): pinned, so it shows in the sidebar as it always did.
        if (_widgetPins.Install(id)) SaveWidgetPins();
        AddWidgetTab(new WidgetPage(id, isNew: false, Pinned, Removed), select);
    }

    public void ReloadWidget(string id, bool select = true)
    {
        var (item, page) = _widgetPages.FirstOrDefault(e => e.Value.Id == id);
        if (page is null) { AddInstalledWidget(id, select); return; }
        page.Reinstalled();
        if (select) OpenWidget(id);
    }

    /// <summary>The user has this widget open, or had it since it loaded: not one to change under them.</summary>
    public bool WidgetInUse(string id) => _widgetPages.Values.FirstOrDefault(p => p.Id == id) is { InUse: true };

    /// <summary>A background update replaced its files: its page loads them if it's running, nothing comes to the front.</summary>
    public void WidgetUpdated(string id) => _widgetPages.Values.FirstOrDefault(p => p.Id == id)?.Updated();

    public void SelectWidget(string id) => OpenWidget(id);

    /// <summary>Uninstalls a widget from outside its tab (the gallery list's Remove): asks first, at the Remove button. True when it went.</summary>
    public async Task<bool> UninstallWidgetAsync(string id, FrameworkElement at)
    {
        if (_widgetPages.Values.FirstOrDefault(p => p.Id == id) is { } page) return await page.UninstallAsync(at);
        var store = WidgetHost.Instance.Store;
        if (!await InlineConfirm.AtAsync(at, $"Uninstall {store.Get(id).Name}?", "Uninstall", "The widget and everything it saved are deleted.")) return false;
        store.Delete(id);
        if (_widgetPins.Uninstall(id)) SaveWidgetPins();
        return true;
    }

    /// <summary>
    /// Shows the widget's tab and selects it, as its sidebar button does: an unpinned one (opened from the launcher)
    /// comes back at the end of the strip.
    /// </summary>
    private void OpenWidget(string id)
    {
        var item = _widgetPages.FirstOrDefault(e => e.Value.Id == id).Key;
        if (item is null) return;
        if (!_tabs.TabItems.Contains(item)) _tabs.TabItems.Add(item);
        _tabs.SelectedItem = item;
    }

    /// <summary>Pinned: just the icon, no ✕. Unpinned (or not saved yet): the icon, name, ⋯ and ✕.</summary>
    private void Restyle(TabViewItem item)
    {
        var page = _widgetPages[item];
        var pinned = IsPinned(page);
        item.Header = pinned ? null : _widgetHeaders[item];
        item.IsClosable = !pinned;
        item.MinWidth = 0;
        item.Visibility = page.Saved ? Visibility.Visible : Visibility.Collapsed; // not built yet: the title bar's Widgets button is its tab
        SyncSidebar(); // pinned: in the sidebar; unpinned: back in the strip
    }

    /// <summary>
    /// The title bar's widgets button and the Marketplace's Create Widget: the widgets page ("What should your next widget do?" and the featured widgets).
    /// One already open and not yet built comes to the front instead of another empty one.
    /// </summary>
    public void OpenWidgetsPage()
    {
        if (_widgetPages.FirstOrDefault(e => !e.Value.Saved).Key is { } open)
        {
            if (!_tabs.TabItems.Contains(open)) _tabs.TabItems.Add(open);
            _tabs.SelectedItem = open;
            return;
        }
        NewWidget();
    }

    private void NewWidget()
    {
        var info = WidgetHost.Instance.Store.Create();
        AddWidgetTab(new WidgetPage(info.Id, isNew: true, Pinned, Removed), select: true);
    }

    private void AddWidgetTab(WidgetPage page, bool select)
    {
        // The header (unpinned only): the name, then the widget's ⋯.
        var title = TabTitle(page.Name);
        title.VerticalAlignment = VerticalAlignment.Center;
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { title, page.Actions } };
        var pinned = IsPinned(page);
        var item = new TabViewItem
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IconSource = new FontIconSource { Glyph = page.Icon, FontFamily = GalleryCards.IconFont(page.Icon) },
            Tag = WidgetTag + page.Id,
            Content = page.Root,
            ContextFlyout = page.Menu, // right-click: the same menu as ⋯, the only way to it on a pinned (icon-only) tab
        };
        page.Menu.Opening += (_, _) => // after the widget's own items: Pin tab / Unpin tab, Move to bottom panel
        {
            var pin = AddWidgetPinItem(page.Menu, page);
            AddDockItem(page.Menu, item, separate: !pin);
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, page.Name);
        page.HeaderChanged += () =>
        {
            title.Text = page.Name;
            item.IconSource = new FontIconSource { Glyph = page.Icon, FontFamily = GalleryCards.IconFont(page.Icon) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, page.Name);
        };
        _widgetPages[item] = page;
        _widgetHeaders[item] = header;
        Restyle(item);
        if (pinned) _tabs.TabItems.Insert(PinnedEnd(), item);
        else if (select || !page.Saved) _tabs.TabItems.Add(item);
        else Park(item); // unpinned: in the launcher only, until it opens it
        if (select) _tabs.SelectedItem = item;
    }

    /// <summary>An unpinned widget at Crew's start: no tab, but its page joins the others (hidden) so it runs.</summary>
    private void Park(TabViewItem item)
    {
        if (item.Content is not UIElement page) return;
        item.Content = null;
        page.Visibility = Visibility.Collapsed;
        _tabPages[item] = page;
        _pages.Children.Add(page);
    }

    /// <summary>Where the next pinned widget goes: last of the pinned ones, just before Home.</summary>
    private int PinnedEnd() => Math.Max(0, _tabs.TabItems.IndexOf(_home));

    private bool IsPinnedTab(object item) => item is TabViewItem t && (_pinnedTabs.Contains(t) || _widgetPages.TryGetValue(t, out var p) && IsPinned(p));

    /// <summary>
    /// After a tab is dragged: pinned widgets stay first, then Home, then the rest, each keeping the order it was dragged
    /// into (a pinned tab dropped after Home goes back before it, any other tab dropped before Home goes after it).
    /// </summary>
    private void KeepPinnedFirst()
    {
        var items = _tabs.TabItems.Cast<object>().ToList();
        var want = items.Where(IsPinnedTab).Append(_home).Concat(items.Where(i => !IsPinnedTab(i) && !ReferenceEquals(i, _home))).ToList();
        if (!want.SequenceEqual(items))
        {
            var selected = _tabs.SelectedItem;
            for (var k = 0; k < want.Count; k++)
                if (!ReferenceEquals(_tabs.TabItems[k], want[k]) && want[k] is TabViewItem t)
                {
                    var at = k;
                    MoveTab(t, () => at);
                }
            _tabs.SelectedItem = selected;
        }
        SavePins(); // the pinned tabs' order, as dragged
    }

    /// <summary>
    /// A widget was saved. Saved the first time (just built), it is installed and pinned, as a new install is, and its
    /// tab joins the pinned ones; saved again after an edit, it keeps the pin it had (an unpinned one stays a tab).
    /// </summary>
    private void Pinned(WidgetPage page)
    {
        if (_widgetPins.Install(page.Id)) SaveWidgetPins();
        var item = _widgetPages.First(e => ReferenceEquals(e.Value, page)).Key;
        Restyle(item);
        if (!IsPinned(page) || _tabs.TabItems.IndexOf(item) is var at && at >= 0 && at < PinnedEnd()) return;
        if (_docked.ContainsKey(item)) UndockTab(item, select: false); // pinned tabs live in the sidebar
        MoveTab(item, PinnedEnd);
        _tabs.SelectedItem = item;
    }

    private void Removed(WidgetPage page)
    {
        if (_widgetPins.Uninstall(page.Id)) SaveWidgetPins();
        var item = _widgetPages.FirstOrDefault(e => ReferenceEquals(e.Value, page)).Key;
        if (item is null) return;
        var inStrip = _tabs.TabItems.Contains(item);
        _widgetPages.Remove(item);
        _widgetHeaders.Remove(item);
        if (inStrip) _tabs.TabItems.Remove(item);
        else
        {
            // In the launcher only (no tab): its hidden page and kept sidebar button go too.
            SyncPages();
            SyncSidebar();
        }
    }

    /// <summary>
    /// A tab's ✕ (or Ctrl+F4). A pinned widget's tab doesn't close (unpin it first). An unpinned saved widget's tab
    /// only hides: the widget keeps running and opens again from the launcher. A never-saved widget is thrown away on
    /// close; while the agent is building one, it asks first. False keeps the tab open.
    /// </summary>
    private async Task<bool> CloseWidgetTabAsync(TabViewItem tab)
    {
        if (!_widgetPages.TryGetValue(tab, out var page)) return true;
        if (page.Saved) return !IsPinned(page);
        if (!await page.ConfirmCloseAsync()) return false;
        _widgetPages.Remove(tab);
        _widgetHeaders.Remove(tab);
        _ = page.CloseAsync(discard: !page.Saved);
        return true;
    }

    private void WidgetSelectionChanged(SelectionChangedEventArgs e)
    {
        // A docked tab was picked: the tab area went straight back to its own tab (TrackMainSelection), which that
        // inner change already told the widgets about. Docked widgets hear it from the bottom panel (ShowDockPage).
        if (e.AddedItems.Count > 0 && !ReferenceEquals(e.AddedItems[0], _tabs.SelectedItem)) return;
        foreach (var item in e.RemovedItems.OfType<TabViewItem>())
            if (!_docked.ContainsKey(item)) WidgetShown(item, false);
        foreach (var item in e.AddedItems.OfType<TabViewItem>())
            if (!_docked.ContainsKey(item)) WidgetShown(item, true);
    }

    /// <summary>Tells a widget's page it shows (waking it if it slept, then the keyboard goes to it) or hides.</summary>
    private void WidgetShown(TabViewItem item, bool shown)
    {
        if (!_widgetPages.TryGetValue(item, out var page)) return;
        if (!shown)
        {
            page.Post(Bridge.Event("hidden", null));
            page.Hidden();
            return;
        }
        page.Shown(); // wakes it if it slept
        page.Post(Bridge.Event("shown", null));
        // After the tab draws: picking the tab leaves the keyboard on the tab strip.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, page.FocusPage);
    }

    private void BoardShown(IReadOnlyList<Crew.Core.Jira.JiraIssue> issues)
    {
        _shownIssues = issues;
        WidgetHost.Instance.Raise("boardChanged", Board());
    }

    private void RaiseFocusChanged() => WidgetHost.Instance.Raise("focusChanged", FocusedIssue());

    public void RaiseWindowEvent()
    {
        var now = WindowNow();
        if (now == _lastWindow) return;
        _lastWindow = now;
        WidgetHost.Instance.Raise("window", now);
    }

    private ContextWindow WindowNow()
    {
        var state = App.Compact ? "compact"
            : !AppWindow.IsVisible ? "minimized"
            : AppWindow.Presenter is OverlappedPresenter p ? p.State switch
            {
                OverlappedPresenterState.Maximized => "maximized",
                OverlappedPresenterState.Minimized => "minimized",
                _ => "normal",
            }
            : "normal";
        return new ContextWindow(Math.Round(_pages.ActualWidth), Math.Round(_pages.ActualHeight), state);
    }

    private ContextBoard Board()
    {
        var s = _host.Settings;
        // Several statuses or types (a view's) as their names, comma-separated.
        var filter = new ContextFilter(s.BoardMember, s.BoardGroup,
            BoardFilter.Status(s) is var status && status == BoardFilter.Several ? string.Join(", ", BoardFilter.StatusesShown(s)) : status,
            s.BoardTypes.Count > 0 ? string.Join(", ", s.BoardTypes) : s.BoardType, s.BoardMineOnly, BoardFilter.Unassigned(s),
            _search.Text.Length > 0 ? _search.Text : null);
        return new ContextBoard(filter, _shownIssues.Select(WidgetHost.Issue).ToList());
    }

    private ContextIssue? FocusedIssue()
    {
        if (_panel is not { } open) return null;
        if (_host.CachedIssue(open.Key) is { } ctx)
        {
            var d = ctx.Issue;
            return WidgetHost.Issue(d.Key, d.Summary, d.Status, d.Assignee?.DisplayName, d.Priority, d.Type);
        }
        if (_shownIssues.FirstOrDefault(i => i.Key == open.Key) is { } shown) return WidgetHost.Issue(shown);
        var p = _panelPreview;
        return WidgetHost.Issue(open.Key, p?.Summary ?? "", p?.Status ?? "", p?.Assignee, p?.Priority, p?.Type);
    }

    private WidgetContext Snapshot()
    {
        var s = _host.Settings;
        var board = _host.Last?.Board ?? [];
        var team = s.Team.Select(m => new ContextMember(m.AccountId, m.DisplayName,
            board.Where(i => i.Assignee?.AccountId == m.AccountId && s.InProgressStatuses.Contains(i.Status, StringComparer.OrdinalIgnoreCase))
                .Select(WidgetHost.Issue).ToList())).ToList();
        return new WidgetContext(
            new ContextUser(s.MyAccountId, s.MyDisplayName, s.JiraBaseUrl),
            WidgetHost.Clock(),
            WidgetHost.Instance.WorkHours,
            Board(),
            FocusedIssue(),
            team,
            WidgetHost.Instance.Actions,
            _host.Notifications().Select(WidgetHost.Notification).ToList(),
            s.ProjectPaths,
            WidgetHost.CurrentTheme(),
            WindowNow(),
            s.CustomStatusFilters.Where(f => f.Statuses.Count > 0).Select(f => new ContextStatusFilter(f.Name, f.Statuses)).ToList());
    }
}
