using Crew.App.Services;
using Crew.Core.Board;
using Crew.Core.Widgets;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>Widget tabs: the + button, pinned widgets after Home (loaded at start, always awake), and what they see.</summary>
public sealed partial class MainWindow
{
    private const string WidgetTag = "widget:";
    private readonly Dictionary<TabViewItem, WidgetPage> _widgetPages = [];
    private IReadOnlyList<Crew.Core.Jira.JiraIssue> _shownIssues = [];
    private IssuePreview? _panelPreview;
    private ContextWindow? _lastWindow;

    private void StartWidgets()
    {
        var host = WidgetHost.Instance;
        host.Snapshot = Snapshot;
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
        host.ButtonsChanged += CardButtonsChanged;
        foreach (var info in host.Store.LoadSaved()) AddWidgetTab(new WidgetPage(info.Id, isNew: false, Pinned, Removed), select: false);
    }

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

    public void AddInstalledWidget(string id, bool select = true) => AddWidgetTab(new WidgetPage(id, isNew: false, Pinned, Removed), select);

    public void ReloadWidget(string id, bool select = true)
    {
        var (item, page) = _widgetPages.FirstOrDefault(e => e.Value.Id == id);
        if (page is null) { AddInstalledWidget(id, select); return; }
        page.Reinstalled();
        if (select) _tabs.SelectedItem = item;
    }

    public void SelectWidget(string id)
    {
        var item = _widgetPages.FirstOrDefault(e => e.Value.Id == id).Key;
        if (item is not null) _tabs.SelectedItem = item;
    }

    private void NewWidget()
    {
        var info = WidgetHost.Instance.Store.Create();
        AddWidgetTab(new WidgetPage(info.Id, isNew: true, Pinned, Removed), select: true);
    }

    private void AddWidgetTab(WidgetPage page, bool select)
    {
        // The header: the name, then the widget's Edit and Uninstall at the tab's end.
        var title = TabTitle(page.Name);
        var header = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch, ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        title.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn((FrameworkElement)page.Actions, 1);
        header.Children.Add(title);
        header.Children.Add(page.Actions);
        var item = new TabViewItem
        {
            Header = header,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IconSource = new FontIconSource { Glyph = page.Icon },
            Tag = WidgetTag + page.Id,
            IsClosable = !page.Saved,
            Content = page.Root,
        };
        page.HeaderChanged += () =>
        {
            title.Text = page.Name;
            item.IconSource = new FontIconSource { Glyph = page.Icon };
        };
        _widgetPages[item] = page;
        if (page.Saved) _tabs.TabItems.Insert(PinnedEnd(), item);
        else _tabs.TabItems.Add(item);
        if (select) _tabs.SelectedItem = item;
    }

    /// <summary>Where the next pinned widget goes: after Home and the pinned widgets before it.</summary>
    private int PinnedEnd()
    {
        var i = 1;
        while (i < _tabs.TabItems.Count && _tabs.TabItems[i] is TabViewItem t && _widgetPages.TryGetValue(t, out var p) && !t.IsClosable && p.Saved) i++;
        return i;
    }

    private void Pinned(WidgetPage page)
    {
        var item = _widgetPages.First(e => ReferenceEquals(e.Value, page)).Key;
        if (!item.IsClosable) return;
        _tabs.TabItems.Remove(item);
        item.IsClosable = false;
        _tabs.TabItems.Insert(PinnedEnd(), item);
        _tabs.SelectedItem = item;
    }

    private void Removed(WidgetPage page)
    {
        var item = _widgetPages.FirstOrDefault(e => ReferenceEquals(e.Value, page)).Key;
        if (item is null) return;
        _widgetPages.Remove(item);
        _tabs.TabItems.Remove(item);
    }

    /// <summary>
    /// A tab's ✕ (or Ctrl+F4). Widget tabs with one are never-saved widgets, thrown away on close; while the agent is
    /// building one, it asks first. False keeps the tab open.
    /// </summary>
    private async Task<bool> CloseWidgetTabAsync(TabViewItem tab)
    {
        if (!_widgetPages.TryGetValue(tab, out var page)) return true;
        if (!await page.ConfirmCloseAsync()) return false;
        _widgetPages.Remove(tab);
        _ = page.CloseAsync(discard: !page.Saved);
        return true;
    }

    /// <summary>A click on Crew's own controls (not inside a widget page) closes any widget's Downloads popup.</summary>
    private void CloseWidgetDownloads()
    {
        foreach (var page in _widgetPages.Values) page.CloseDownloads();
    }

    private void WidgetSelectionChanged(SelectionChangedEventArgs e)
    {
        foreach (var item in e.RemovedItems.OfType<TabViewItem>())
            if (_widgetPages.TryGetValue(item, out var page)) { page.CloseDownloads(); page.Post(Bridge.Event("hidden", null)); }
        foreach (var item in e.AddedItems.OfType<TabViewItem>())
            if (_widgetPages.TryGetValue(item, out var page)) page.Post(Bridge.Event("shown", null));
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
        var filter = new ContextFilter(s.BoardMember, s.BoardGroup, BoardFilter.Status(s), s.BoardType, s.BoardMineOnly, BoardFilter.Unassigned(s),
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
