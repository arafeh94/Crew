using Crew.App.Services;
using Crew.Core.Ai;
using Crew.Core.Board;
using Crew.Core.Changes;
using Crew.Core.Polling;
using Crew.Core.Settings;
using Crew.Core.State;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>Board (left); new issue, action cards and activity feed (right).</summary>
public sealed class MainWindow : Window
{
    private const string Everyone = "";
    private readonly AppHost _host = AppHost.Instance;
    private readonly StackPanel _members = new() { Spacing = 12 };
    private readonly StackPanel _feed = new() { Spacing = 0 };
    private readonly PeoplePicker _filter = new(180);
    private readonly TextBlock _status = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
    private readonly QuickIssuePanel _quick = new();
    private readonly ActionsPanel _actions = new();
    private readonly Button _refresh = IconButton("\uE72C", "Refresh now");
    // Board view: Everyone, Assigned to me, or one team member (top right of the board).
    private const string ViewMine = "me";
    private const string ViewUnassigned = "unassigned";
    private readonly PeoplePicker _view = new(180);
    private readonly GridPicker _statusFilter = new(minWidth: 150);
    private readonly GridPicker _typeFilter = new(minWidth: 140);
    private IReadOnlyList<Crew.Core.Jira.JiraIssue>? _found; // board search result (BoardFilter.NeedsSearch); null while loading
    private string? _foundJql; // the search _found answers
    private string? _foundError;
    private int _searchRun; // which search is current; an older one's result is dropped
    private bool _allowClose;

    public MainWindow()
    {
        Setup(this, "Crew", 1180, 780);
        AppWindow.Closing += (w, e) =>
        {
            if (_allowClose) return;
            e.Cancel = true;
            w.Hide();
        };
        _actions.NewTaskFor = _quick.Prefill;
        _actions.RevealTask = RevealTask;
        Content = Tabs(Layout());
        if (Content is FrameworkElement root) root.RequestedTheme = Theme.ElementTheme;
        // Caption buttons (min/max/close) in the theme's colours.
        var tb = AppWindow.TitleBar;
        tb.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        tb.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        tb.ButtonForegroundColor = Theme.Parse(Theme.Current.Text2);
        tb.ButtonHoverBackgroundColor = Theme.Parse(Theme.Current.Card);
        tb.ButtonHoverForegroundColor = Theme.Parse(Theme.Current.Text1);
        tb.ButtonPressedBackgroundColor = Theme.Parse(Theme.Current.Card);
        tb.ButtonPressedForegroundColor = Theme.Parse(Theme.Current.Text1);
        tb.ButtonInactiveForegroundColor = Theme.Parse(Theme.Current.Text3);
        tb.PreferredHeightOption = Microsoft.UI.Windowing.TitleBarHeightOption.Tall; // as tall as the tab strip
        _host.Polled += OnPolled;
        Closed += (_, _) => _host.Polled -= OnPolled;
        Render();
    }

    public void BringToFront()
    {
        Render();
        WindowHelpers.BringToFront(this);
    }

    private readonly TabView _tabs = new()
    {
        IsAddTabButtonVisible = false,
        CanReorderTabs = true,
        TabWidthMode = TabViewWidthMode.Equal,
    };

    /// <summary>Tab title as an element: TabView auto-adds a hover hint for plain-string headers, which we don't want.</summary>
    private static TextBlock TabTitle(string text) => new() { Text = text, TextTrimming = TextTrimming.CharacterEllipsis };

    /// <summary>Tab pages sit on the solid page colour so the selected tab joins its page.</summary>
    private static UIElement Page(UIElement content) => new Grid
    {
        Background = Brush("CrewPageBackground"),
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch,
        Children = { content },
    };
    private TabViewItem _home = null!;

    /// <summary>Explorer-style tabs in the title bar: the board is the fixed first tab; issues open as tabs.</summary>
    private UIElement Tabs(UIElement board)
    {
        _home = new TabViewItem
        {
            Header = TabTitle("Crew"),
            IsClosable = false,
            IconSource = new SymbolIconSource { Symbol = Symbol.Home },
            Content = Page(board),
        };
        _tabs.Background = Brush("CrewStripBackground");
        _tabs.TabItems.Add(_home);
        _tabs.SelectedItem = _home;
        // No shortcut hints ("Ctrl+F4") on tabs: they can get stuck on screen. The shortcuts still work.
        _tabs.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        _tabs.TabItemsChanged += (_, _) =>
        {
            foreach (var t in _tabs.TabItems.OfType<TabViewItem>()) t.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        };
        _home.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        _tabs.TabCloseRequested += (_, e) => _tabs.TabItems.Remove(e.Tab);

        // Empty space right of the tabs drags the window; keep clear of the caption buttons.
        var drag = new Grid { Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), MinWidth = 230 };
        drag.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        drag.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // Widget mode sits in the title bar, just left of the minimize button.
        _widgetButton.Click += (_, _) => App.EnterWidgetMode();
        _widgetButton.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(_widgetButton, 1);
        drag.Children.Add(_widgetButton);
        _widgetButton.LayoutUpdated += (_, _) => UpdateTitleBarButton();
        _tabs.TabStripFooter = drag;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(drag);
        // Solid page colour behind the tab content, so short pages don't show the window backdrop below them.
        return new Grid { Background = Brush("CrewPageBackground"), Children = { _tabs } };
    }

    private readonly Button _widgetButton = CaptionButton(EnterCompactIcon, "Widget mode (keep on top)");
    private Windows.Graphics.RectInt32 _passthrough;

    /// <summary>
    /// Keeps the widget button clear of the caption buttons and clickable: the title bar is a drag region,
    /// so its area is registered as pass-through for pointer input.
    /// </summary>
    private void UpdateTitleBarButton()
    {
        if (_widgetButton.XamlRoot is null || _widgetButton.ActualWidth == 0) return;
        var scale = _widgetButton.XamlRoot.RasterizationScale;
        // Flush against minimize, and exactly as tall as the caption buttons.
        var right = AppWindow.TitleBar.RightInset / scale;
        var height = AppWindow.TitleBar.Height / scale;
        if (Math.Abs(_widgetButton.Margin.Right - right) > 0.5 || (height > 0 && Math.Abs(_widgetButton.Height - height) > 0.5))
        {
            _widgetButton.Margin = new Thickness(0, 0, right, 0);
            if (height > 0) _widgetButton.Height = height;
            return; // layout runs again with the new size
        }
        var b = _widgetButton.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, _widgetButton.ActualWidth, _widgetButton.ActualHeight));
        var rect = new Windows.Graphics.RectInt32((int)(b.X * scale), (int)(b.Y * scale), (int)(b.Width * scale), (int)(b.Height * scale));
        if (rect.Equals(_passthrough)) return;
        _passthrough = rect;
        Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(AppWindow.Id)
            .SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough, [rect]);
    }

    private TabViewItem? _settingsTab;
    private TabViewItem? _notificationsTab;
    private readonly InfoBadge _badge = new()
    {
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, 2, 2, 0),
        IsHitTestVisible = false,
        Background = Theme.B(Theme.Current.Critical),
    };

    private void UpdateBadge()
    {
        var n = _host.Notifications().Count;
        _badge.Value = n;
        _badge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Opens the Notifications tab (model errors) or switches to it.</summary>
    public void OpenNotificationsTab()
    {
        if (_notificationsTab is null || !_tabs.TabItems.Contains(_notificationsTab))
        {
            _notificationsTab = new TabViewItem
            {
                Header = TabTitle("Notifications"),
                IconSource = new SymbolIconSource { Symbol = Symbol.Important },
                Content = Page(new NotificationsPage().Root),
            };
            _tabs.TabItems.Add(_notificationsTab);
        }
        _tabs.SelectedItem = _notificationsTab;
    }

    /// <summary>Opens Settings in a tab (or switches to it). Save/Cancel close the tab.</summary>
    public void OpenSettingsTab()
    {
        if (_settingsTab is null || !_tabs.TabItems.Contains(_settingsTab))
        {
            // Show the tab at once with a skeleton; build the (large) form on the next UI turn.
            // TabView shows a tab's content as it was when selected, so swap the child of a fixed holder.
            var holder = new Grid { Background = Brush("CrewPageBackground"), Children = { SkeletonForm() } };
            var item = new TabViewItem
            {
                Header = TabTitle("Settings"),
                IconSource = new SymbolIconSource { Symbol = Symbol.Setting },
                Content = holder,
            };
            _settingsTab = item;
            _tabs.TabItems.Add(item);
            _tabs.SelectedItem = item;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var page = new SettingsPage();
                page.CloseRequested += () =>
                {
                    _tabs.TabItems.Remove(item);
                    _tabs.SelectedItem = _home;
                    Render();
                };
                holder.Children.Clear();
                holder.Children.Add(page.Root);
                Log.Write($"timing: settings form built in {sw.ElapsedMilliseconds} ms");
            });
            return;
        }
        _tabs.SelectedItem = _settingsTab;
    }

    /// <summary>Opens the issue in a tab, or switches to it if it is already open.</summary>
    /// <param name="select">False = open in the background (middle click); the AI analysis starts either way.</param>
    public void OpenIssueTab(string issueKey, bool select = true)
    {
        var key = issueKey.ToUpperInvariant();
        var existing = _tabs.TabItems.OfType<TabViewItem>().FirstOrDefault(t => t.Tag as string == key);
        if (existing is null)
        {
            var page = new IssuePage(key, () => _tabs.SelectedItem = _home);
            existing = new TabViewItem
            {
                Header = TabTitle(key),
                Tag = key,
                IconSource = new SymbolIconSource { Symbol = Symbol.Document },
                Content = Opening(Page(page.Root)),
            };
            var item = existing;
            page.TitleChanged += summary =>
            {
                item.Header = TabTitle(summary.Length > 26 ? $"{key} · {summary[..25].TrimEnd()}…" : $"{key} · {summary}");
            };
            _tabs.TabItems.Add(existing);
        }
        if (select) _tabs.SelectedItem = existing;
    }

    /// <summary>A new tab's page slides up and fades in once, the first time it shows (not on every revisit).</summary>
    private static UIElement Opening(UIElement page)
    {
        if (page is not FrameworkElement fe) return page;
        fe.Transitions = [new Microsoft.UI.Xaml.Media.Animation.EntranceThemeTransition { FromVerticalOffset = 28, IsStaggeringEnabled = false }];
        async void Done(object _, RoutedEventArgs __)
        {
            fe.Loaded -= Done;
            await Task.Delay(1000); // let the animation finish, then drop it so switching back doesn't replay it
            fe.Transitions = null;
        }
        fe.Loaded += Done;
        return fe;
    }

    public void CloseForQuit()
    {
        _allowClose = true;
        Close();
    }

    private void OnPolled(PollResult result) => App.RunOnUi(() =>
    {
        Render();
        if (BoardFilter.NeedsSearch(_host.Settings)) _ = SearchBoardAsync(keepOld: true);
    });

    /// <summary>The board view picked in the dropdown: "" everyone, "me", "group:Name", or a member's account id. Saved.</summary>
    private void SetView(string view)
    {
        var mine = view == ViewMine;
        var unassigned = view == ViewUnassigned;
        var group = view.StartsWith(GroupTag, StringComparison.Ordinal) ? view[GroupTag.Length..] : null;
        var member = mine || unassigned || group is not null || view == Everyone ? null : view;
        var s = _host.Settings;
        if (s.BoardMineOnly == mine && s.BoardUnassigned == unassigned && s.BoardMember == member && s.BoardGroup == group) return;
        SaveBoardFilters(x => { x.BoardMineOnly = mine; x.BoardUnassigned = unassigned; x.BoardMember = member; x.BoardGroup = group; });
    }

    private const string GroupTag = PeoplePicker.GroupTag;

    /// <summary>Applies a filter change to the live settings and the settings file, then redraws the board from the top.</summary>
    private void SaveBoardFilters(Action<CrewSettings> change)
    {
        change(_host.Settings);
        var s = _host.SettingsStore.Load();
        change(s);
        _host.SettingsStore.Save(s);
        RenderBoard();
        _boardScroll.ChangeView(null, 0, null, disableAnimation: true);
    }

    private void RenderViewFilter()
    {
        var s = _host.Settings;
        var current = s.BoardMineOnly ? ViewMine
            : BoardFilter.Unassigned(s) ? ViewUnassigned
            : s.Team.Any(m => m.AccountId == s.BoardMember) ? s.BoardMember!
            : s.BoardGroup is { } g && TeamGroups.Members(s.Team, g).Count > 0 ? GroupTag + TeamGroups.Names(s.Team).First(n => n.Equals(g.Trim(), StringComparison.OrdinalIgnoreCase))
            : Everyone;
        _view.Set([(Everyone, "Everyone"), (ViewMine, "Assigned to me"), (ViewUnassigned, "Unassigned")], s.Team, current);

        _statusFilter.Set(BoardFilter.Statuses.Select(x => (x.Key, x.Label, Glyphs.BoardStatus(x.Key))).ToList(), BoardFilter.Status(s));
    }

    /// <summary>"All types" plus the types on the board (and the chosen one, so it stays selectable).</summary>
    private void RenderTypeFilter(IReadOnlyList<Crew.Core.Jira.JiraIssue> issues)
    {
        var chosen = _host.Settings.BoardType ?? "";
        var types = BoardFilter.Types(issues, _host.Settings.BoardType).Select(t => (t, t, Glyphs.Type(t)));
        _typeFilter.Set(types.Prepend(("", "All types", Glyphs.Type(""))).ToList(), chosen);
    }

    /// <summary>Runs the board's Jira search for the current filters and redraws when it answers.</summary>
    private async Task SearchBoardAsync(bool keepOld)
    {
        var jql = BoardFilter.Jql(_host.Settings);
        var run = ++_searchRun;
        if (!keepOld || _foundJql != jql) { _found = null; _foundError = null; }
        _foundJql = jql;
        try
        {
            var list = await _host.Jira.SearchAsync(jql, CancellationToken.None, max: 300);
            if (run != _searchRun) return;
            _found = list;
            _foundError = null;
        }
        catch (Exception ex)
        {
            if (run != _searchRun) return;
            Log.Write("board search: " + ex.Message);
            _foundError = "Couldn't load issues: " + ex.Message;
            _found ??= [];
        }
        RenderBoard();
    }

    private UIElement Layout()
    {
        var settings = IconButton("\uE713", "Settings");
        var bell = IconButton("\uEA8F", "Notifications");
        var discord = IconButton("\uE7F6", "Join Discord meet");
        discord.Click += async (_, _) =>
        {
            if (Uri.TryCreate(_host.Settings.DiscordChannels.FirstOrDefault()?.Url, UriKind.Absolute, out var url))
                await OpenLinkAsync(url);
        };
        bell.Click += (_, _) => OpenNotificationsTab();
        var bellHolder = new Grid { Children = { bell, _badge } };
        _host.NotificationsChanged += () => App.RunOnUi(UpdateBadge);
        UpdateBadge();
        settings.Click += (_, _) => App.ShowSettings();
        _view.Changed += SetView;
        _statusFilter.Changed += v =>
        {
            if (v != BoardFilter.Status(_host.Settings)) SaveBoardFilters(x => x.BoardStatus = v);
        };
        _typeFilter.Changed += v =>
        {
            var type = v.Length == 0 ? null : v;
            if (type != _host.Settings.BoardType) SaveBoardFilters(x => x.BoardType = type);
        };
        _refresh.Click += async (_, _) =>
        {
            _refresh.IsEnabled = false;
            try
            {
                await App.RefreshNowAsync();
                if (BoardFilter.NeedsSearch(_host.Settings)) await SearchBoardAsync(keepOld: true);
            }
            finally { _refresh.IsEnabled = true; Render(); }
        };
        _filter.Changed += _ => RenderFeed();

        var header = new Grid { Padding = new Thickness(24, 16, 24, 8), ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = Text("Crew", "TitleTextBlockStyle");
        var statusBox = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _status } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { discord, bellHolder, _refresh, settings } };
        Grid.SetColumn(statusBox, 1);
        Grid.SetColumn(buttons, 2);
        header.Children.Add(title);
        header.Children.Add(statusBox);
        header.Children.Add(buttons);

        var boardHeader = new Grid { ColumnSpacing = 8 };
        boardHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        boardHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var boardTitle = Text("Team", "SubtitleTextBlockStyle");
        boardTitle.VerticalAlignment = VerticalAlignment.Center;
        boardHeader.Children.Add(boardTitle);
        var filters = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _typeFilter.Root, _statusFilter.Root, _view.Root } };
        Grid.SetColumn(filters, 1);
        boardHeader.Children.Add(filters);
        var left = _boardScroll = new ScrollViewer
        {
            Content = new StackPanel { Spacing = 16, Children = { boardHeader, _members } },
            Padding = new Thickness(24, 8, 12, 24),
        };


        var feedHeader = new Grid { ColumnSpacing = 8 };
        feedHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        feedHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        feedHeader.Children.Add(Text("Activity", "SubtitleTextBlockStyle"));
        Grid.SetColumn((FrameworkElement)_filter.Root, 1);
        feedHeader.Children.Add(_filter.Root);

        var rightStack = new StackPanel { Spacing = 16, Children = { _quick.Root, _actions.Root, feedHeader, _feed } };
        var rightScroll = new ScrollViewer { Padding = new Thickness(12, 8, 24, 24), Content = rightStack };
        var right = new Grid();
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var jump = SectionTabs(rightScroll, rightStack, [("", "New issue", (FrameworkElement)_quick.Root), ("\uE9D5", "Actions", (FrameworkElement)_actions.Root), ("", "Activity", feedHeader)]);
        Grid.SetRow(rightScroll, 1);
        right.Children.Add(jump);
        right.Children.Add(rightScroll);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        Grid.SetColumn(right, 1);
        body.Children.Add(left);
        body.Children.Add(right);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(body, 1);
        root.Children.Add(header);
        root.Children.Add(body);
        return root;
    }

    /// <summary>
    /// A segmented control over a scrolling column: picking a segment scrolls to its section; scrolling moves the
    /// highlight to the section at the top (the last one once the column is scrolled to the bottom).
    /// </summary>
    private static UIElement SectionTabs(ScrollViewer scroll, FrameworkElement content, IReadOnlyList<(string Glyph, string Label, FrameworkElement Section)> sections)
    {
        var row = new Grid { ColumnSpacing = 2 };
        var segments = new List<(Border Box, FontIcon Icon, TextBlock Label)>();
        var selected = 0;
        var scrolling = false; // a click is scrolling: don't move the highlight on the way

        void Paint()
        {
            for (var i = 0; i < segments.Count; i++)
            {
                var (box, icon, label) = segments[i];
                var on = i == selected;
                box.Background = on ? Brush("CardBackgroundFillColorDefaultBrush") : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
                box.BorderBrush = on ? Brush("CardStrokeColorDefaultBrush") : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
                var fg = Brush(on ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
                icon.Foreground = fg;
                label.Foreground = fg;
            }
        }

        double Top(FrameworkElement e) => e.TransformToVisual(content).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;

        for (var i = 0; i < sections.Count; i++)
        {
            var index = i;
            var icon = new FontIcon { Glyph = sections[i].Glyph, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            var label = new TextBlock { Text = sections[i].Label, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            var box = new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 5, 8, 6),
                Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, HorizontalAlignment = HorizontalAlignment.Center, Children = { icon, label } },
            };
            box.PointerEntered += (_, _) => { if (index != selected) { icon.Foreground = Brush("TextFillColorPrimaryBrush"); label.Foreground = icon.Foreground; } };
            box.PointerExited += (_, _) => Paint();
            box.Tapped += (_, _) =>
            {
                selected = index;
                Paint();
                if (!sections[index].Section.IsLoaded) return;
                var target = Math.Clamp(Top(sections[index].Section) - 8, 0, scroll.ScrollableHeight);
                if (Math.Abs(target - scroll.VerticalOffset) < 1) return; // already there: no ViewChanged would follow
                scrolling = true;
                scroll.ChangeView(null, target, null);
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(box, i);
            row.Children.Add(box);
            segments.Add((box, icon, label));
        }
        Paint();

        scroll.ViewChanged += (_, e) =>
        {
            if (e.IsIntermediate) return;
            if (scrolling) { scrolling = false; return; }
            var y = scroll.VerticalOffset;
            selected = scroll.ScrollableHeight > 0 && y >= scroll.ScrollableHeight - 2 ? sections.Count - 1
                : sections.Select((s, i) => (s, i)).LastOrDefault(x => x.s.Section.IsLoaded && Top(x.s.Section) - 24 <= y).i;
            Paint();
        };

        // Same left/right inset as the cards in the column below.
        return new Border
        {
            Margin = new Thickness(12, 8, 24, 0),
            Padding = new Thickness(3),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = Brush("CardStrokeColorDefaultBrush"),
            Background = Brush("CardBackgroundFillColorSecondaryBrush"),
            Child = row,
        };
    }

    private void Render()
    {
        RenderStatus();
        RenderViewFilter();
        RenderBoard();
        RenderFilter();
        RenderFeed();
    }

    private void RenderStatus()
    {
        var last = _host.Last;
        if (!_host.IsConfigured) { _status.Text = "Not connected to Jira — open Settings"; return; }
        if (last is null) { _status.Text = "Waiting for the first poll…"; return; }
        _status.Text = last.Ok ? $"Last poll {last.At.ToLocalTime():HH:mm:ss}" : $"Last poll failed at {last.At.ToLocalTime():HH:mm}: {last.Error}";
        _status.Foreground = Brush(last.Ok ? "TextFillColorSecondaryBrush" : "SystemFillColorCautionBrush");
    }

    /// <summary>Board rows by issue key, rebuilt on every render.</summary>
    private readonly Dictionary<string, FrameworkElement> _taskViews = new(StringComparer.OrdinalIgnoreCase);

    private ScrollViewer _boardScroll = null!;

    /// <summary>Scrolls the board to the issue and flashes it; opens the issue tab if it isn't on the board.</summary>
    public void RevealTask(string issueKey)
    {
        if (!_taskViews.TryGetValue(issueKey, out var view))
        {
            Log.Write($"reveal {issueKey}: not on the board, opening its tab");
            OpenIssueTab(issueKey);
            return;
        }
        _tabs.SelectedItem = _home;
        if (view.IsLoaded && view.ActualHeight > 0)
        {
            Log.Write($"reveal {issueKey}: flash");
            ScrollTo(view);
            Flash(issueKey, view);
            return;
        }

        // The home tab was hidden: wait until the row is laid out again.
        Log.Write($"reveal {issueKey}: waiting for the board to lay out");
        void Ready(object? _, object __)
        {
            if (view.ActualHeight == 0) return;
            view.LayoutUpdated -= Ready;
            ScrollTo(view);
            Flash(issueKey, view);
        }
        view.LayoutUpdated += Ready;
    }

    /// <summary>Scrolls so the row sits about a third of the way down the board.</summary>
    private void ScrollTo(FrameworkElement view)
    {
        var y = view.TransformToVisual(_members).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
        var target = Math.Max(0, y - _boardScroll.ViewportHeight * 0.3);
        _boardScroll.ChangeView(null, target, null, disableAnimation: false);
    }

    // The flash in progress. Each board row has its own highlight layer (TaskView). Its opacity is animated on the
    // compositor thread, so the fade stays smooth while the UI thread scrolls or re-renders the board.
    private const double FlashIn = 0.25, FlashHold = 1.0, FlashTotal = 3.0;
    private string? _flashKey;
    private Border? _flashLayer;
    private DateTime _flashStarted;
    private int _flashRun; // which animation is current; a stopped one's Completed must not touch a newer one

    private static Microsoft.UI.Composition.Visual VisualOf(UIElement e) =>
        Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(e);

    private void EndFlash()
    {
        _flashRun++;
        if (_flashLayer is not null)
        {
            var v = VisualOf(_flashLayer);
            v.StopAnimation("Opacity");
            v.Opacity = 0;
        }
        _flashKey = null;
        _flashLayer = null;
    }

    /// <summary>A soft accent glow behind the row: quick to appear, then a slow fade back to normal.</summary>
    private void Flash(string issueKey, FrameworkElement view)
    {
        if (!_flashLayers.TryGetValue(issueKey, out var layer)) return;
        EndFlash(); // a new click replaces a flash still running
        var v = VisualOf(layer);
        var c = v.Compositor;
        var anim = c.CreateScalarKeyFrameAnimation();
        anim.Duration = TimeSpan.FromSeconds(FlashTotal);
        anim.InsertKeyFrame(0f, 0f);
        anim.InsertKeyFrame((float)(FlashIn / FlashTotal), 1f, EaseOut(c));
        anim.InsertKeyFrame((float)(FlashHold / FlashTotal), 1f); // hold while the scroll lands
        anim.InsertKeyFrame(1f, 0f, EaseInOut(c));
        Run(issueKey, layer, anim, DateTime.UtcNow);
    }

    private void Run(string issueKey, Border layer, Microsoft.UI.Composition.ScalarKeyFrameAnimation anim, DateTime started)
    {
        var v = VisualOf(layer);
        var run = ++_flashRun;
        var batch = v.Compositor.CreateScopedBatch(Microsoft.UI.Composition.CompositionBatchTypes.Animation);
        v.StartAnimation("Opacity", anim);
        batch.End();
        batch.Completed += (_, _) =>
        {
            if (run != _flashRun) return;
            v.Opacity = 0;
            _flashKey = null;
            _flashLayer = null;
        };
        _flashKey = issueKey;
        _flashLayer = layer;
        _flashStarted = started;
    }

    private static Microsoft.UI.Composition.CompositionEasingFunction EaseOut(Microsoft.UI.Composition.Compositor c) =>
        c.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(0.25f, 0.1f), new System.Numerics.Vector2(0.25f, 1f));

    private static Microsoft.UI.Composition.CompositionEasingFunction EaseInOut(Microsoft.UI.Composition.Compositor c) =>
        c.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(0.37f, 0f), new System.Numerics.Vector2(0.63f, 1f));

    /// <summary>After a re-render, the new row for the same issue picks up the glow and finishes the fade.</summary>
    private void CarryFlash()
    {
        if (_flashKey is not { } key || _flashLayer is null) return;
        var elapsed = (DateTime.UtcNow - _flashStarted).TotalSeconds;
        _flashLayer = null; // the old row is gone
        _flashRun++;
        if (elapsed >= FlashTotal || !_flashLayers.TryGetValue(key, out var layer)) { _flashKey = null; return; }

        var c = VisualOf(layer).Compositor;
        var anim = c.CreateScalarKeyFrameAnimation();
        var remaining = FlashTotal - elapsed;
        anim.Duration = TimeSpan.FromSeconds(remaining);
        if (elapsed < FlashHold)
        {
            anim.InsertKeyFrame(0f, 1f);
            anim.InsertKeyFrame((float)((FlashHold - elapsed) / remaining), 1f);
        }
        else
        {
            // Roughly where the fade was: ease-in-out is near linear in the middle.
            anim.InsertKeyFrame(0f, (float)(1 - (elapsed - FlashHold) / (FlashTotal - FlashHold)));
        }
        anim.InsertKeyFrame(1f, 0f, EaseInOut(c));
        Run(key, layer, anim, _flashStarted);
    }

    /// <summary>Highlight layers by issue key, rebuilt on every render.</summary>
    private readonly Dictionary<string, Border> _flashLayers = new(StringComparer.OrdinalIgnoreCase);

    private void RenderBoard()
    {
        _members.Children.Clear();
        _taskViews.Clear();
        _flashLayers.Clear();
        var s = _host.Settings;
        if (!s.BoardMineOnly && !BoardFilter.Unassigned(s) && s.Team.Count == 0)
        {
            RenderTypeFilter([]);
            _members.Children.Add(Card(Text("No team yet. Open Settings → Team → Load team from Jira.")));
            return;
        }
        IReadOnlyList<Crew.Core.Jira.JiraIssue>? all;
        if (BoardFilter.NeedsSearch(s))
        {
            if (_foundJql != BoardFilter.Jql(s)) _ = SearchBoardAsync(keepOld: false); // filters changed: clears _found first
            all = _found;
        }
        else all = _host.State.LoadBoard();
        RenderTypeFilter(all ?? []);
        if (all is null)
        {
            _members.Children.Add(Card(SkeletonLines(4)));
            return;
        }
        if (_foundError is not null && BoardFilter.NeedsSearch(s))
            _members.Children.Add(Text(_foundError, "CaptionTextBlockStyle", "SystemFillColorCriticalBrush"));
        var issues = BoardFilter.ByType(all, s.BoardType);
        if (s.BoardMineOnly || BoardFilter.Unassigned(s))
        {
            RenderList(s.BoardMineOnly ? "Assigned to me" : "Unassigned", issues);
            return;
        }
        var working = BoardFilter.Status(s) == BoardFilter.Working;
        var rows = BoardView.Build(issues, s, DateTimeOffset.UtcNow);
        if (s.BoardMember is not null || s.BoardGroup is not null)
        {
            var shown = BoardFilter.Shown(s).Select(m => m.AccountId).ToHashSet();
            var only = rows.Where(r => shown.Contains(r.Member.AccountId)).ToList();
            if (only.Count > 0) rows = only;
        }
        foreach (var row in rows)
        {
            var panel = new StackPanel { Spacing = 6 };
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = Text(row.Member.DisplayName, "BodyStrongTextBlockStyle");
            name.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(name);
            panel.Children.Add(head);
            if (row.Tasks.Count == 0 && !working)
                panel.Children.Add(Text("No issues match the filters", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
            else if (row.Tasks.Count == 0)
            {
                panel.Children.Add(Text("Nothing in progress", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
                var first = row.Member.DisplayName.Split(' ', '.', '_')[0];
                var member = row.Member;
                var picker = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
                var give = new HyperlinkButton
                {
                    Padding = new Thickness(0),
                    Content = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 6,
                        Children = { new FontIcon { Glyph = "\uE710", FontSize = 12 }, new TextBlock { Text = $"Give {first} a task" } },
                    },
                };
                // The picker stays hidden until asked for; click again to close it.
                give.Click += (_, _) => picker.Content = picker.Content is null
                    ? ActionControls.Build(
                        new ActionSpec(Crew.Core.Issues.SupportedActions.AssignWork, $"Give {first} a task", null, null, null, null),
                        null, member, msg => { _status.Text = msg; picker.Content = null; }, _quick.Prefill, primary: true)
                    : null;
                panel.Children.Add(give);
                panel.Children.Add(picker);
            }
            foreach (var t in row.Tasks) panel.Children.Add(TaskView(t));
            _members.Children.Add(Card(panel));
        }
        CarryFlash();
    }

    /// <summary>The "Assigned to me" board: one card of your issues that match the filters.</summary>
    /// <summary>One card listing the issues, for views that aren't per person ("Assigned to me", "Unassigned").</summary>
    private void RenderList(string title, IReadOnlyList<Crew.Core.Jira.JiraIssue> issues)
    {
        var panel = new StackPanel { Spacing = 6 };
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(Text(title, "BodyStrongTextBlockStyle"));
        var count = Text(issues.Count.ToString(), "CaptionTextBlockStyle", "TextFillColorTertiaryBrush");
        count.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(count, 1);
        head.Children.Add(count);
        panel.Children.Add(head);
        if (issues.Count == 0)
            panel.Children.Add(Text("No issues match the filters", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
        foreach (var t in BoardView.Rows(issues, _host.Settings, DateTimeOffset.UtcNow)) panel.Children.Add(TaskView(t));
        _members.Children.Add(Card(panel));
        CarryFlash();
    }

    private UIElement TaskView(TaskRow t)
    {
        var line1 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var (glyph, brush) = PriorityGlyph(t.Priority);
        if (glyph != null)
            line1.Children.Add(new FontIcon { Glyph = glyph, FontSize = 12, Foreground = Brush(brush), VerticalAlignment = VerticalAlignment.Center });
        line1.Children.Add(new TextBlock { Text = t.Key, FontWeight = FontWeights.SemiBold });
        line1.Children.Add(new TextBlock { Text = t.Summary, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 460 });

        var meta = new List<string> { t.Status, BoardView.FormatDuration(t.InStatus) + " in status" };
        if (t.Type is { } type) meta.Insert(0, type);
        if (t.SubtasksTotal > 0) meta.Add($"subtasks {t.SubtasksDone}/{t.SubtasksTotal}");
        var line2 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        line2.Children.Add(Text(string.Join(" · ", meta), "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"));
        if (t.Stale)
            line2.Children.Add(new Border
            {
                Background = Brush("SystemFillColorCautionBackgroundBrush"),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 0, 6, 1),
                Child = Text("stale", "CaptionTextBlockStyle", "SystemFillColorCautionBrush"),
            });

        var link = new HyperlinkButton
        {
            Padding = new Thickness(6, 4, 6, 4),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Foreground = Brush("TextFillColorPrimaryBrush"),
            Content = new StackPanel { Spacing = 2, Children = { line1, line2 } },
        };
        link.Click += (_, _) => OpenIssueTab(t.Key);
        // Middle click: open in a background tab (the AI starts working on it right away).
        link.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) =>
        {
            if (!e.GetCurrentPoint(link).Properties.IsMiddleButtonPressed) return;
            OpenIssueTab(t.Key, select: false);
            e.Handled = true;
        }), handledEventsToo: true);
        // Highlight layer behind the row, invisible until RevealTask flashes it.
        var accent = Theme.Parse(Theme.Current.Accent);
        var layer = new Border
        {
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb((byte)(Theme.Current.Dark ? 0x40 : 0x30), accent.R, accent.G, accent.B)),
            CornerRadius = new CornerRadius(4),
            IsHitTestVisible = false,
        };
        VisualOf(layer).Opacity = 0; // shown only by Flash, on the compositor
        var row = new Grid { Children = { layer, link } };
        _taskViews[t.Key] = row;
        _flashLayers[t.Key] = layer;
        return row;
    }

    private static (string? Glyph, string Brush) PriorityGlyph(string? p) => p?.ToLowerInvariant() switch
    {
        "highest" or "blocker" or "critical" => ("", "SystemFillColorCriticalBrush"), // up
        "high" or "major" => ("", "SystemFillColorCautionBrush"),
        "low" or "minor" => ("", "SystemFillColorAttentionBrush"), // down
        "lowest" or "trivial" => ("", "TextFillColorTertiaryBrush"),
        "medium" => ("", "TextFillColorSecondaryBrush"), // dash
        _ => (null, ""),
    };

    private void RenderFilter()
    {
        _filter.Set([(Everyone, "Everyone")], _host.Settings.Team, _filter.Selected);
    }

    private void RenderFeed()
    {
        _feed.Children.Clear();
        _feedRows.Clear();
        if (!_feedMenuHooked)
        {
            _feedMenuHooked = true;
            _feed.RightTapped += (_, e) => { ColumnMenu().ShowAt(_feed, e.GetPosition(_feed)); e.Handled = true; };
        }
        var who = _filter.Selected;
        var groupIds = who.StartsWith(GroupTag, StringComparison.Ordinal)
            ? TeamGroups.Members(_host.Settings.Team, who[GroupTag.Length..]).Select(m => m.AccountId).ToHashSet()
            : null;
        var now = DateTimeOffset.UtcNow;
        // Only the team ticked in Settings: events stored for people since removed from the team stay hidden.
        var team = _host.Settings.Team.Select(m => m.AccountId).ToHashSet();
        var events = _host.State.RecentEvents(StateStore.FeedLimit)
            .Where(e => e.Kind == EventKind.Notice || team.Contains(e.Member.AccountId))
            .Where(e => who == Everyone || e.Kind == EventKind.Notice || (who.StartsWith(GroupTag, StringComparison.Ordinal)
                ? groupIds!.Contains(e.Member.AccountId)
                : e.Member.AccountId == who))
            .ToList();
        if (events.Count == 0)
        {
            _feed.Children.Add(Text("No activity yet.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
            return;
        }
        var cols = _host.Settings.EffectiveFeedColumns().Where(c => c.Visible).ToList();
        _feed.Children.Add(HeaderRow(cols));
        foreach (var e in events)
        {
            if (e.Kind == EventKind.Notice)
            {
                var notice = FeedRow(cols);
                var first = 0;
                if (cols[0].Id == "When")
                {
                    notice.Children.Add(Cell(BoardView.Ago(e.At, now), "TextFillColorTertiaryBrush"));
                    first = 1;
                }
                var text = Cell(e.Summary, "TextFillColorSecondaryBrush");
                Grid.SetColumn(text, first);
                Grid.SetColumnSpan(text, cols.Count + 1 - first);
                notice.Children.Add(text);
                _feed.Children.Add(notice);
                continue;
            }
            var row = FeedRow(cols);
            for (var i = 0; i < cols.Count; i++)
            {
                var cell = EventCell(cols[i].Id, e, now);
                Grid.SetColumn(cell, i);
                row.Children.Add(cell);
            }
            var key = e.IssueKey;
            var link = new HyperlinkButton
            {
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Foreground = Brush("TextFillColorPrimaryBrush"),
                Content = row,
            };
            link.Click += (_, _) => OpenIssueTab(key);
            _feed.Children.Add(link);
        }
    }

    private static readonly Dictionary<string, string> ColumnTitles = new()
    {
        ["When"] = "When", ["Issue"] = "Issue", ["Person"] = "Person",
        ["Change"] = "Change", ["By"] = "By", ["Summary"] = "Summary",
    };

    private static TextBlock EventCell(string column, CrewEvent e, DateTimeOffset now)
    {
        var (person, change, by) = Columns(e);
        return column switch
        {
            "When" => Cell(BoardView.Ago(e.At, now), "TextFillColorTertiaryBrush"),
            "Issue" => Cell(IssueNumber(e.IssueKey), weight: FontWeights.SemiBold),
            "Person" => Cell(person),
            "Change" => Cell(change),
            "By" => Cell(e.ByMe ? "you" : by, "TextFillColorSecondaryBrush"),
            "Summary" => Cell(e.Summary, "TextFillColorSecondaryBrush"),
            _ => Cell(""),
        };
    }

    /// <summary>Who the event is about, what changed, and who did it.</summary>
    private static (string Person, string Change, string By) Columns(CrewEvent e)
    {
        var member = e.Member.DisplayName;
        var actor = e.Actor?.DisplayName ?? "Jira";
        return e.Kind switch
        {
            EventKind.Started => (member, "Started", member),
            EventKind.StatusChanged => (member, $"{e.From} → {e.To}", actor),
            EventKind.Assigned => (member, "Assigned", actor),
            EventKind.Unassigned => (member, "Unassigned", actor),
            EventKind.Commented => (member, "Commented: “" + e.To + "”", actor),
            EventKind.Replied => (member, "Replied: “" + e.To + "”", actor),
            _ => (member, "", actor),
        };
    }

    /// <summary>"INSTRUCT-1065" becomes "1065".</summary>
    private static string IssueNumber(string key) => key[(key.LastIndexOf('-') + 1)..];

    // Every row of the table (header included), so a column drag resizes them all at once.
    private readonly List<Grid> _feedRows = [];
    private bool _feedMenuHooked;
    private const double MinColumnWidth = 28;
    private const double CellGap = 10; // space between a cell's text and the next column

    /// <summary>A row with one fixed-width column per visible table column, then a filler.</summary>
    private Grid FeedRow(List<FeedColumn> cols)
    {
        var g = new Grid { Padding = new Thickness(6, 5, 6, 5) };
        foreach (var c in cols) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(c.Width) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _feedRows.Add(g);
        return g;
    }

    /// <summary>Column titles with a drag handle on each right edge.</summary>
    private Grid HeaderRow(List<FeedColumn> cols)
    {
        var row = FeedRow(cols);
        for (var i = 0; i < cols.Count; i++)
        {
            var title = Header(ColumnTitles[cols[i].Id]);
            title.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(title, i);
            row.Children.Add(title);

            var grip = new ResizeGrip();
            Grid.SetColumn(grip, i);
            row.Children.Add(grip);
            var index = i;
            double startX = 0, startWidth = 0;
            var dragging = false;
            grip.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
                dragging = grip.CapturePointer(e.Pointer);
                startX = e.GetCurrentPoint(_feed).Position.X;
                startWidth = row.ColumnDefinitions[index].Width.Value;
                e.Handled = true;
            };
            grip.PointerMoved += (_, e) =>
            {
                if (!dragging) return;
                var w = Math.Max(MinColumnWidth, Math.Round(startWidth + e.GetCurrentPoint(_feed).Position.X - startX));
                foreach (var r in _feedRows)
                    if (r.ColumnDefinitions.Count > index) r.ColumnDefinitions[index].Width = new GridLength(w);
                e.Handled = true;
            };
            grip.PointerReleased += (_, e) =>
            {
                if (!dragging) return;
                dragging = false;
                grip.ReleasePointerCapture(e.Pointer);
                var id = cols[index].Id;
                var width = row.ColumnDefinitions[index].Width.Value;
                SaveColumns(list => list.Select(c => c.Id == id ? c with { Width = width } : c).ToList());
                e.Handled = true;
            };
            grip.PointerCaptureLost += (_, _) => dragging = false;
        }
        return row;
    }

    /// <summary>A checkmark per column, like Task Manager. The last visible column can't be turned off.</summary>
    private MenuFlyout ColumnMenu()
    {
        var menu = new MenuFlyout();
        var cols = _host.Settings.EffectiveFeedColumns();
        var visible = cols.Count(c => c.Visible);
        foreach (var c in cols)
        {
            var item = new ToggleMenuFlyoutItem
            {
                Text = ColumnTitles[c.Id],
                IsChecked = c.Visible,
                IsEnabled = !(c.Visible && visible == 1),
            };
            var id = c.Id;
            item.Click += (_, _) =>
            {
                SaveColumns(list => list.Select(x => x.Id == id ? x with { Visible = !x.Visible } : x).ToList());
                RenderFeed();
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        var reset = new MenuFlyoutItem { Text = "Reset columns" };
        reset.Click += (_, _) => { SaveColumns(_ => CrewSettings.DefaultFeedColumns()); RenderFeed(); };
        menu.Items.Add(reset);
        return menu;
    }

    /// <summary>Changes the column layout and saves it to the settings file straight away.</summary>
    private void SaveColumns(Func<List<FeedColumn>, List<FeedColumn>> change)
    {
        var cols = change(_host.Settings.EffectiveFeedColumns());
        _host.Settings.FeedColumns = cols;
        var s = _host.SettingsStore.Load();
        s.FeedColumns = cols;
        _host.SettingsStore.Save(s);
    }

    private static TextBlock Cell(string text, string? brush = null, Windows.UI.Text.FontWeight? weight = null)
    {
        var t = Text(text, "CaptionTextBlockStyle", brush);
        t.TextWrapping = TextWrapping.NoWrap;
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        t.Margin = new Thickness(0, 0, CellGap, 0);
        if (weight is { } w) t.FontWeight = w;
        return t;
    }

    private static TextBlock Header(string text) => new()
    {
        Text = text.ToUpperInvariant(),
        FontSize = 10,
        FontWeight = FontWeights.SemiBold,
        CharacterSpacing = 80,
        Foreground = Brush("TextFillColorTertiaryBrush"),
        TextTrimming = TextTrimming.Clip,
        Margin = new Thickness(0, 0, CellGap, 0),
    };
}

/// <summary>The drag handle on a header cell's right edge: invisible, shown only by the resize cursor.</summary>
internal sealed class ResizeGrip : Grid
{
    public ResizeGrip()
    {
        Width = 9;
        Margin = new Thickness(0, -3, -4, -3);
        HorizontalAlignment = HorizontalAlignment.Right;
        Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.SizeWestEast);
    }
}
