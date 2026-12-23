using Crew.App.Services;
using Crew.Core.Ai;
using Crew.Core.Board;
using Crew.Core.Changes;
using Crew.Core.Polling;
using Crew.Core.Settings;
using Crew.Core.State;
using Crew.Core.Widgets;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>Board (left); new issue, action cards and activity feed (right).</summary>
public sealed partial class MainWindow : Window
{
    private const string Everyone = "";
    private readonly AppHost _host = AppHost.Instance;
    private readonly StackPanel _members = new() { Spacing = 12 };
    private readonly StackPanel _feed = new() { Spacing = 0 };
    private readonly PeoplePicker _filter = new();
    private readonly TextBlock _status = Text("", "CaptionTextBlockStyle", Theme.B(Theme.Current.Text2));
    private readonly QuickIssuePanel _quick = new();
    private readonly ActionsPanel _actions = new();
    private readonly DeadlinesPanel _deadlines = new();
    private readonly Button _refresh = IconButton("\uE72C", "Refresh now");
    // Board view: Everyone, Assigned to me, or one team member (top right of the board).
    private const string ViewMine = "me";
    private const string ViewUnassigned = "unassigned";
    private readonly PeoplePicker _view = new();
    private readonly GridPicker _statusFilter = new();
    private readonly GridPicker _typeFilter = new();
    /// <summary>The board's sort order, last after the filters.</summary>
    /// <summary>The board's order: a filter icon badged with the chosen order's icon (no label).</summary>
    private readonly GridPicker _sortPicker = new() { Badged = GridPicker.SortArt }; // drawn: no font glyph is a sort icon
    /// <summary>
    /// The board's grouping (BoardGrouping): by user, by epic or none; between the people filter and the sort. Icon only,
    /// like the sort: a grid icon badged with the chosen grouping's icon.
    /// </summary>
    private readonly GridPicker _groupPicker = new() { Badged = "\uE71D" }; // all apps: a grid of squares
    private IReadOnlyList<Crew.Core.Jira.JiraIssue>? _found; // board search result (BoardFilter.NeedsSearch); null while loading
    private string? _foundJql; // the search _found answers
    private string? _foundError;
    private int _searchRun; // which search is current; an older one's result is dropped
    private bool _allowClose;

    public MainWindow()
    {
        Setup(this, "Crew", 1180, 780);
        KeepMinimumSize(this, 1180, 780); // the size it opens at is the smallest it goes
        AppWindow.Closing += (w, e) =>
        {
            if (_allowClose) return;
            e.Cancel = true;
            w.Hide();
        };
        _actions.NewTaskFor = _quick.Prefill;
        _quick.ShowCreated = key =>
        {
            if (_panel is { } open) return open.Key == key.ToUpperInvariant(); // opened while Jira was creating it: theirs stays
            ShowTaskPanel(key);
            return true;
        };
        _deadlines.Open = (key, preview) => ShowTaskPanel(key, preview);
        Content = Tabs(Layout());
        WheelPassThrough((UIElement)Content);
        if (Content is FrameworkElement root)
        {
            root.RequestedTheme = Theme.ElementTheme;
            TextFixes.Attach(root); // Alt+Enter in a text box: spelling fixes for the word at the caret
            TextAssistUi.Start(); // right-click on selected text: Correct, Improve, Summarize (code: Optimize, Validate, Explain)
        }
        ThemeCaptionButtons(this);
        _host.Polled += OnPolled;
        _host.Issues.Changed += OnIssuePatched;
        _host.BoardIssueChanged += OnBoardIssueChanged;
        StartBoardWatch();
        Closed += (_, _) =>
        {
            // A theme change makes a new window: this one must stop reacting to Crew's events (each kept copy redrew
            // its board, inbox, actions and clock on every update, and its clock kept ticking).
            _host.Polled -= OnPolled;
            _host.Issues.Changed -= OnIssuePatched;
            _host.BoardIssueChanged -= OnBoardIssueChanged;
            _boardWatch?.Stop();
            foreach (var unhook in _unhook) unhook();
            _unhook.Clear();
            _actions.Unhook();
            _deadlines.Unhook();
            _quick.Abandon(); // a widget's open bug report gets null, not a promise that never ends
            _inbox?.Unhook();
            _clockButton?.Unhook();
            DetachTerminals();
            DetachSql();
        };
        Render();
        _ = LoadWatchedAsync(); // the first poll ran before this window, and the next can be 15 minutes away
        StartWidgets();
        RestoreTerminals();
        _tabs.SelectedItem = _home; // pinned widget tabs went in before Home, and the selection slid onto the first
        // The pinned tabs come back once the window is up (issue pages start loading in the background).
        // Then the other tabs that were open (and those in the bottom panel).
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
        {
            await RestorePinsAsync();
            await RestoreTabsAsync();
        });
    }

    public void BringToFront()
    {
        // Only coming back from the tray needs a redraw (its "5m ago" times); polls keep a shown window current.
        // Rebuilding the whole board here made every "open this issue" (toasts, the new-issue link, the tray) slow.
        if (!AppWindow.IsVisible) Render();
        WindowHelpers.BringToFront(this);
    }

    private readonly TabView _tabs = new()
    {
        IsAddTabButtonVisible = true,
        CanReorderTabs = true,
        TabWidthMode = TabViewWidthMode.SizeToContent, // widths are Crew's own (SizeTabs): equal tabs, icon-only pinned ones
    };

    /// <summary>Tab title as an element: TabView auto-adds a hover hint for plain-string headers, which we don't want.</summary>
    private static TextBlock TabTitle(string text) => new() { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 220 };

    /// <summary>Tab pages sit on the solid page colour so the selected tab joins its page.</summary>
    private static UIElement Page(UIElement content) => new Grid
    {
        Background = Brush("CrewPageBackground"),
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch,
        Children = { content },
    };
    private TabViewItem _home = null!;
    /// <summary>Every tab but the pinned ones is this wide, as in browsers, until they no longer fit; then they shrink together to <see cref="TabMinWidth"/>.</summary>
    private const double TabWidth = 200, TabMinWidth = 110;

    /// <summary>
    /// All tabs the same width (Crew, issues, Inbox, widgets…), pinned tabs only their icon. Run when tabs come and
    /// go, are pinned, or the window resizes.
    /// </summary>
    private void SizeTabs()
    {
        var items = _tabs.TabItems.OfType<TabViewItem>().Where(t => t.Visibility == Visibility.Visible).ToList();
        var pinned = items.Where(IsPinnedTab).ToList();
        var others = items.Where(t => !IsPinnedTab(t)).ToList();
        var footer = (_tabs.TabStripFooter as FrameworkElement)?.MinWidth ?? TitleDragMin;
        var room = _tabs.ActualWidth - footer - 48 /* the + button */ - pinned.Sum(t => t.ActualWidth > 0 ? t.ActualWidth : 44);
        var width = others.Count == 0 || _tabs.ActualWidth <= 0 ? TabWidth : Math.Clamp(Math.Floor(room / others.Count), TabMinWidth, TabWidth);
        // TabView (SizeToContent) sets each tab's Width itself; MinWidth and MaxWidth it leaves alone, so they pin it.
        foreach (var t in others)
            if (t.MinWidth != width || t.MaxWidth != width) { t.MaxWidth = width; t.MinWidth = width; }
        foreach (var t in pinned)
        {
            t.MinWidth = 0;
            t.ClearValue(FrameworkElement.MaxWidthProperty);
        }
    }
    private Grid _homeHolder = null!;

    /// <summary>Explorer-style tabs in the title bar: the board is the fixed first tab; issues open as tabs.</summary>
    private UIElement Tabs(UIElement board)
    {
        _home = new TabViewItem
        {
            Header = TabTitle("Crew"),
            IsClosable = false,
            IconSource = new SymbolIconSource { Symbol = Symbol.Home },
            // A fixed holder: TabView shows a tab's content as it was when selected, so onboarding goes on top of the
            // board inside it instead of replacing the tab's content.
            Content = _homeHolder = new Grid { Children = { Page(board) } },
        };
        CoverHomeUntilReady();
        _tabs.Background = Brush("CrewStripBackground");
        _tabs.TabItems.Add(_home);
        _tabs.SelectedItem = _home;
        // No shortcut hints ("Ctrl+F4") on tabs: they can get stuck on screen. The shortcuts still work.
        _tabs.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        // Ctrl+P anywhere in the window (an editor's page says so itself): go to a repository and its branch.
        var switcher = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.P, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        switcher.Invoked += (_, e) => { e.Handled = true; OpenSwitcher(); };
        _tabs.KeyboardAccelerators.Add(switcher);
        MonacoDiffView.SwitcherKey += OpenSwitcher;
        _tabs.TabItemsChanged += (_, _) =>
        {
            foreach (var t in _tabs.TabItems.OfType<TabViewItem>())
            {
                t.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
                AddTabMenu(t);
            }
            SizeTabs();
        };
        _tabs.SizeChanged += (_, _) => SizeTabs();
        _home.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        _tabs.TabDragCompleted += (_, _) => KeepPinnedFirst();
        _tabs.TabCloseRequested += async (_, e) =>
        {
            if (_pinnedTabs.Contains(e.Tab)) return; // a pinned tab stays (unpin it first), as in browsers
            if (ReferenceEquals(e.Tab, _inboxTab) || ReferenceEquals(e.Tab, _settingsTab) || ReferenceEquals(e.Tab, _gitTab) || ReferenceEquals(e.Tab, _prTab)) return; // hidden tabs never close here
            if (await CloseWidgetTabAsync(e.Tab) && await CloseTerminalTabAsync(e.Tab) && CloseSqlTab(e.Tab)) _tabs.TabItems.Remove(e.Tab);
        };
        // + opens the default terminal, the ⌄ beside it lists them all (a new widget is in the widget launcher).
        _tabs.AddTabButtonClick += (_, _) => OpenTerminalProfile(Terminals.DefaultProfile(_host.Settings));
        // At start WinUI focuses the first stop it finds, the + button, with its keyboard ring: start on the Crew tab
        // instead, focused as a click would (no ring).
        void FirstFocus(object sender, RoutedEventArgs e)
        {
            _tabs.Loaded -= FirstFocus;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _home.Focus(FocusState.Pointer));
        }
        _tabs.Loaded += FirstFocus;
        _tabs.SelectionChanged += (_, e) => TrackMainSelection(e); // first: a docked tab picked goes to the bottom panel
        _tabs.SelectionChanged += (_, e) => WidgetSelectionChanged(e);

        // Empty space right of the tabs drags the window; keep clear of the caption buttons. The minimum width is the
        // three caption buttons, the widget launcher, the Inbox bell, Settings, widget mode and one button's worth of
        // room to drag.
        var drag = new Grid { Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), MinWidth = TitleDragMin };
        drag.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        drag.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        SetupTerminalMenu();
        drag.Children.Add(_terminalMenu); // right after +, at the start of the drag room
        // The widget launcher, the Inbox bell (with its unread badge), Settings and widget mode sit in the title bar,
        // left of minimize.
        _launcherButton.Click += (_, _) => OpenWidgetsPage(); // the widgets page; the sidebar's + keeps the launcher
        // The AI log, left of the widget launcher: this month's tokens on it, the log in a tab on a click.
        _aiButton = CaptionButton(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center,
            Children = { new FontIcon { Glyph = "\uE945", FontSize = 13, Foreground = Theme.B(Theme.Current.AccentText) }, _aiTokens },
        }, "AI log · tokens this month");
        _aiButton.Width = double.NaN;
        _aiButton.Padding = new Thickness(12, 0, 12, 0);
        _aiButton.Click += (_, _) => OpenAiLogTab();
        ShowAiTokens();
        if (AiLog.Current is { } aiLog) aiLog.Changed += _ => DispatcherQueue.TryEnqueue(ShowAiTokens);
        // On the 1st the count starts again, also when no AI call comes to say so.
        _aiTokensDay = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _aiTokensDay.Tick += (_, _) => { if (_aiTokensOf != AiLog.MonthOf(DateTimeOffset.Now)) ShowAiTokens(); };
        _aiTokensDay.Start();
        Closed += (_, _) => _aiTokensDay.Stop();
        _bellButton.Click += (_, _) => OpenInboxTab();
        _settingsButton.Click += (_, _) => OpenSettingsTab();
        _widgetButton.Click += (_, _) => App.EnterWidgetMode();
        // Widgets' own title-bar buttons (place "titlebar") come first, caption-sized like Settings; the drag room
        // stays the same however many there are.
        _titleWidgets = new WidgetButtonRow(ButtonPlaces.Titlebar, TitlebarPayload,
            WidgetButtonRow.Icon(b => CaptionButton(WidgetButtonRow.IconOf(b, 15), b.Label, _settingsButton.Height)), spacing: 0);
        _titleWidgets.Changed += SizeTitleDrag;
        // Git, just before the widget launcher: opens the Git page in place (a hidden tab, as Inbox and Settings).
        _gitButton.Click += (_, _) => OpenGitTab();
        Crew.Core.Api.CrewApi.ScrollTest = ScrollTest;
        // Building the Git page is most of a first click's wait: it's built ahead, a few seconds after the button shows.
        _gitButton.Loaded += (_, _) =>
        {
            if (_gitPage is not null || _gitWait is not null) return;
            _gitWait = DispatcherQueue.CreateTimer(); // kept in a field: a timer only a local held could be collected first
            _gitWait.Interval = TimeSpan.FromSeconds(6);
            _gitWait.IsRepeating = false;
            _gitWait.Tick += (_, _) => { if (_host.Settings.GitUi && _gitPage is null) GitPageReady(); };
            _gitWait.Start();
        };
        _titleButtons.Children.Add(_titleWidgets.Root);
        _titleButtons.Children.Add(_aiButton);
        _gitBadge = new TitleBadge(_gitButton, "Git");
        _titleButtons.Children.Add(_gitBadge.Root);
        // Pull Requests, beside Git: opens its tab (shown while a project folder is a git repo).
        _prButton.Click += (_, _) => OpenPullRequestsTab();
        _titleButtons.Children.Add(_prButton);
        _titleButtons.Children.Add(_launcherButton);
        AddTitlePanel(drag, SetupChats()); // Teams chats, before the Inbox bell
        AddTitlePanel(drag, SetupCalendar()); // Teams meetings, beside the chats
        _titleButtons.Children.Add(new Grid { Children = { _bellButton, _inboxBadge } });
        _titleButtons.Children.Add(_settingsButton);
        _titleButtons.Children.Add(_widgetButton);
        Grid.SetColumn(_titleButtons, 1);
        drag.Children.Add(_titleButtons);
        _titleButtons.LayoutUpdated += (_, _) => UpdateTitleBarButtons();
        // The caption buttons' size changes without a layout pass here: DPI or display change, maximize, restore.
        AppWindow.Changed += (_, e) => { if (e.DidSizeChange || e.DidPresenterChange) UpdateTitleBarButtons(); };
        _titleButtons.Loaded += (_, _) => _titleButtons.XamlRoot.Changed += (_, _) => UpdateTitleBarButtons();
        _tabs.TabStripFooter = drag;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(drag);
        // TabView rebuilds a tab's whole page each time it is selected (slow for the board and Settings). So the
        // pages live in one grid below the strip, built once, and switching tabs only shows one and hides the rest.
        _tabs.VerticalAlignment = VerticalAlignment.Top;
        _tabs.TabItemsChanged += (_, _) => SyncPages();
        _tabs.TabItemsChanged += (_, _) => SyncDock();
        _tabs.TabItemsChanged += (_, _) => SaveTabsSoon();
        _tabs.SelectionChanged += (_, _) => SaveTabsSoon();
        _tabs.SelectionChanged += (_, _) => SyncPages();
        _tabs.SelectionChanged += (_, _) => UpdateGuards();
        // Closing the open tab: TabView picks a neighbour, which after the last tab is a pinned one. Go Home instead.
        _tabs.SelectionChanged += (_, e) =>
        {
            if (e.RemovedItems.Count == 0) return;
            var closed = e.RemovedItems[0];
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_tabs.TabItems.Contains(closed) && IsPinnedTab(_tabs.SelectedItem)) _tabs.SelectedItem = _home;
            });
        };
        SyncPages();
        var root = new Grid { Background = Brush("CrewPageBackground") }; // short pages don't show the backdrop
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        // The pinned tabs' sidebar on the left, under its toggle at the strip's start (MainWindow.Sidebar).
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var (sidebar, corner) = Sidebar();
        Grid.SetRow((FrameworkElement)sidebar, 1);
        _tabs.TabItemsChanged += (_, _) => SyncSidebar();
        var content = DockLayout(_pages);
        Grid.SetRow(content, 1);
        Grid.SetColumn(content, 1);
        Grid.SetColumnSpan(_tabs, 2);
        Grid.SetRow((FrameworkElement)corner, 1);
        Grid.SetColumn((FrameworkElement)corner, 1);
        root.Children.Add(sidebar);
        root.Children.Add(_tabs);
        root.Children.Add(content);
        root.Children.Add(corner); // over the page's top-left
        // The widget launcher, over the tab strip and the page (right of the sidebar, which stays usable), while open.
        var launcher = (FrameworkElement)LauncherLayer();
        Grid.SetRowSpan(launcher, 2);
        Grid.SetColumn(launcher, 1);
        root.Children.Add(launcher);
        SyncSidebar();
        if (_dockFolded) FoldDock(true);
        return root;
    }

    private readonly Grid _pages = new();
    private readonly Dictionary<TabViewItem, UIElement> _tabPages = [];

    /// <summary>Issue tabs closed lately, by key: reopened as they were (scroll, typed comment) instead of rebuilt.</summary>
    private readonly Dictionary<string, (TabViewItem Item, UIElement Page, DateTimeOffset At)> _closedIssueTabs = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan ClosedTabsKeptFor = TimeSpan.FromHours(3);
    private readonly Dictionary<string, IssuePage> _issuePages = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Moves new tabs' pages into <see cref="_pages"/>, drops closed ones, and shows the selected tab's page.</summary>
    private void SyncPages()
    {
        if (_moving) return; // a tab being moved (pinned, unpinned) is back in a moment: its page stays
        var open = _tabs.TabItems.OfType<TabViewItem>().ToList();
        foreach (var item in open)
            if (item.Content is UIElement page)
            {
                item.Content = null;
                if (_tabPages.Remove(item, out var old) && Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(old) is Panel was) was.Children.Remove(old);
                _tabPages[item] = page;
                (_docked.ContainsKey(item) ? _dockPages : _pages).Children.Add(page);
            }
        // A saved widget's page stays (hidden) when its tab goes: it keeps running, and its tab can come back.
        foreach (var gone in _tabPages.Keys.Where(k => !open.Contains(k) && !_widgetPages.ContainsKey(k)).ToList())
        {
            if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(_tabPages[gone]) is Panel parent) parent.Children.Remove(_tabPages[gone]); // up top or in the bottom panel
            _diffPages.Remove(gone);
            // A closed issue tab is kept, page and all, so opening the issue again within a while is instant.
            if (gone.Tag is string key && !key.Contains(':')) _closedIssueTabs[key] = (gone, _tabPages[gone], DateTimeOffset.UtcNow);
            _tabPages.Remove(gone);
        }
        foreach (var stale in _closedIssueTabs.Where(e => DateTimeOffset.UtcNow - e.Value.At > ClosedTabsKeptFor).Select(e => e.Key).ToList())
        {
            _closedIssueTabs.Remove(stale);
            _issuePages.Remove(stale);
        }
        foreach (var (item, page) in _tabPages)
        {
            if (_docked.ContainsKey(item)) continue; // the bottom panel shows its own (ShowDockPage)
            var shown = ReferenceEquals(item, _tabs.SelectedItem);
            if (ReferenceEquals(item, _home)) KeepLaidOut(page, shown);
            else page.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        }
        ReleaseTabViewContent();
        TimeTabSwitch();
    }

    private ContentPresenter? _tabViewContent;

    /// <summary>
    /// TabView shows the selected tab's Content in its own presenter. Crew shows pages in <see cref="_pages"/> instead,
    /// but when TabView reads a tab's Content before <see cref="SyncPages"/> takes it (a closed issue tab opened again
    /// from an Activity row), its presenter keeps the page while the page also joins <see cref="_pages"/>; the next
    /// layout then fails ("The parameter is incorrect") and Crew closes. So the presenter is emptied of Crew's pages.
    /// </summary>
    private void ReleaseTabViewContent()
    {
        _tabViewContent ??= FindNamed<ContentPresenter>(_tabs, "TabContentPresenter");
        if (_tabViewContent is { Content: UIElement held } presenter && _tabPages.ContainsValue(held))
        {
            presenter.Content = null;
            Log.Write("tabs: TabView held a page Crew shows itself; let go of it");
        }
    }

    /// <summary>The first element named <paramref name="name"/> in <paramref name="root"/>'s visual tree (a template part).</summary>
    private static T? FindNamed<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T found && found.Name == name) return found;
            if (child is not ScrollViewer && FindNamed<T>(child, name) is { } deeper) return deeper; // not into the tab strip's items
        }
        return null;
    }

    /// <summary>
    /// The Crew page is rebuilt on every poll. Collapsed, it skipped layout, so coming back to it after a poll laid out
    /// the whole board and feed at once (the slow return). Hidden instead by drawing nothing and taking no input, it
    /// keeps its layout up to date in the background, so showing it again is only a redraw.
    /// </summary>
    private void KeepLaidOut(UIElement page, bool shown)
    {
        if (!_homeGuarded)
        {
            _homeGuarded = true;
            // Keyboard focus (Tab, arrows) never lands on it while it's hidden.
            page.GettingFocus += (_, e) => { if (!ReferenceEquals(_tabs.SelectedItem, _home)) e.TryCancel(); };
        }
        page.Visibility = Visibility.Visible;
        page.Opacity = shown ? 1 : 0;
        page.IsHitTestVisible = shown;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(page,
            shown ? Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Content : Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        if (shown) Canvas.SetZIndex(page, 1); else Canvas.SetZIndex(page, -1);
    }

    private bool _homeGuarded;
    private object? _timedTab;

    /// <summary>Logs how long each tab takes from being picked to its first frame on screen (crew.log), to find slow ones.</summary>
    private void TimeTabSwitch()
    {
        if (_tabs.SelectedItem is not TabViewItem item || ReferenceEquals(item, _timedTab)) return;
        _timedTab = item;
        var name = ReferenceEquals(item, _home) ? "Crew" : item.Tag as string ?? "tab";
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var frames = 0;
        void Tick(object? _, object __)
        {
            // Rendering comes before each frame: the second one means the first frame with the new tab was drawn.
            if (++frames < 2) return;
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= Tick;
            Log.Write($"tab {name}: shown in {watch.ElapsedMilliseconds} ms");
        }
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += Tick;
    }

    /// <summary>Home's side panel width, once its edge has been dragged.</summary>
    private static readonly SavedWidth HomeSide = new("home-side-width.txt");
    private const double TitleDragMin = 368 + 84; // + the AI log button (its icon and today's tokens)
    private Button _aiButton = null!;
    private readonly TextBlock _aiTokens = new() { FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private DateOnly _aiTokensOf;
    private DispatcherTimer _aiTokensDay = null!;
    private AiLogPage? _aiLog;
    private TabViewItem? _aiLogTab;

    /// <summary>This month's tokens on the AI log button (it starts again on the 1st).</summary>
    private void ShowAiTokens()
    {
        var now = DateTimeOffset.Now;
        _aiTokensOf = AiLog.MonthOf(now);
        var (tin, tout) = AiLog.Current?.MonthTokens(AiLog.DayOf(now)) ?? (0, 0);
        _aiTokens.Text = AiLog.Short(tin + tout);
    }

    /// <summary>The AI log in a tab: one page for the window's life, so reopening the tab keeps its rows.</summary>
    public void OpenAiLogTab()
    {
        if (AiLog.Current is not { } log) return;
        if (_aiLogTab is null || !_tabs.TabItems.Contains(_aiLogTab))
        {
            _aiLog ??= new AiLogPage(log);
            _aiLog.Follow(opened: true);
            if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(_aiLog.Root) is Panel old) old.Children.Remove(_aiLog.Root);
            _aiLogTab = new TabViewItem
            {
                Header = TabTitle("AI log"),
                IconSource = new FontIconSource { Glyph = "\uE945" },
                Content = Page(_aiLog.Root),
            };
            _tabs.TabItems.Add(_aiLogTab);
        }
        _tabs.SelectedItem = _aiLogTab;
    }
    private readonly Button _gitButton = CaptionButton(GitIcon(), "Git");
    /// <summary>The Git button's mark: how many Ask Claude threads are at work, or a dot while some wait for you.</summary>
    private TitleBadge? _gitBadge;
    private readonly Button _prButton = CaptionButton(BranchIcon(), "Pull Requests");
    private readonly Button _launcherButton = CaptionButton(new FontIcon { Glyph = "\uE71D", FontSize = 15 }, "Widgets");

    /// <summary>The title bar's drag room: the same however many widget buttons (and Git, Pull Requests) sit there.</summary>
    private void SizeTitleDrag()
    {
        if (_tabs.TabStripFooter is not FrameworkElement drag) return;
        drag.MinWidth = TitleDragMin + 46 * (_titleWidgets?.Root.Children.Count ?? 0) + (_gitButton.Visibility == Visibility.Visible ? 46 : 0)
            + (_prButton.Visibility == Visibility.Visible ? 46 : 0)
            + 46 * _titlePanels.Count(p => p.Root.Visibility == Visibility.Visible); // a hidden one keeps no room
        SizeTabs();
    }
    private readonly Button _bellButton = CaptionButton(new FontIcon { Glyph = "\uEA8F", FontSize = 15 }, "Inbox");
    private readonly Button _settingsButton = CaptionButton(new FontIcon { Glyph = "\uE713", FontSize = 15 }, "Settings");
    private readonly Button _widgetButton = CaptionButton(EnterCompactIcon, "Widget mode (keep on top)");
    private readonly StackPanel _titleButtons = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
    private WidgetButtonRow _titleWidgets = null!;
    private (Windows.Graphics.RectInt32, Windows.Graphics.RectInt32) _passthrough;

    /// <summary>
    /// Keeps the title-bar buttons (Settings, widget mode) clear of the caption buttons and clickable: the title bar
    /// is a drag region, so their area is registered as pass-through for pointer input.
    /// </summary>
    private void UpdateTitleBarButtons()
    {
        var row = _titleButtons;
        if (row.XamlRoot is null || row.ActualWidth == 0) return;
        var scale = row.XamlRoot.RasterizationScale;
        // Flush against minimize, and exactly as tall as the caption buttons. On some PCs Windows reports no inset
        // until later (it then sat on top of the close button): assume the standard three 46 px buttons meanwhile.
        var right = AppWindow.TitleBar.RightInset > 0 ? AppWindow.TitleBar.RightInset / scale : 3 * 46;
        var height = AppWindow.TitleBar.Height / scale;
        if (Math.Abs(row.Margin.Right - right) > 0.5 || (height > 0 && Math.Abs(_widgetButton.Height - height) > 0.5))
        {
            row.Margin = new Thickness(0, 0, right, 0);
            if (height > 0)
            {
                _aiButton.Height = _prButton.Height = _launcherButton.Height = _bellButton.Height = _settingsButton.Height = _widgetButton.Height = height;
                foreach (var p in _titlePanels) p.Button.Height = height;
                foreach (var w in _titleWidgets.Root.Children.OfType<Button>()) w.Height = height;
            }
            return; // layout runs again with the new size
        }
        // The buttons in the title bar take clicks; the rest of it drags the window.
        Windows.Graphics.RectInt32 Rect(FrameworkElement e)
        {
            var b = e.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, e.ActualWidth, e.ActualHeight));
            return new Windows.Graphics.RectInt32((int)(b.X * scale), (int)(b.Y * scale), (int)(b.Width * scale), (int)(b.Height * scale));
        }
        var rects = (Rect(row), Rect(_terminalMenu));
        if (rects.Equals(_passthrough)) return;
        _passthrough = rects;
        Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(AppWindow.Id)
            .SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough, [rects.Item1, rects.Item2]);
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

    /// <summary>
    /// Header: a filled Update button, the one filled button among the header's icons so it's seen at once, shown only
    /// while an update is ready (a newer commit or release that nothing blocks). The same icon and look as Settings'
    /// Update (a download, not Refresh's circling arrows); a toast says when it waits for terminals. A click runs it at once, as Settings → General's Update does.
    /// </summary>
    private FrameworkElement UpdateButton()
    {
        var button = CrewButton(Updates.Glyph, "Update", primary: true);
        button.VerticalAlignment = VerticalAlignment.Center;
        button.Margin = new Thickness(4, 0, 6, 0);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "Update Crew");
        button.Click += (_, _) =>
        {
            if (Updates.Run() is { } why) Toast(button, why, error: !Updates.WaitingForTerminals);
        };
        void Show() =>
            button.Visibility = Updates.Status is { Ready: true } && Updates.Error is null ? Visibility.Visible : Visibility.Collapsed;
        Show();
        Action show = () => App.RunOnUi(Show);
        Hook(() => Updates.Changed += show, () => Updates.Changed -= show);
        return button;
    }

    private void UpdateBadge()
    {
        var n = _host.Notifications().Count;
        _badge.Value = n;
        _badge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private TabViewItem? _reportsTab;
    private TabViewItem? _decisionGuideTab;
    private TabViewItem? _inboxTab;
    private InboxPage? _inbox;
    private ClockButton? _clockButton;

    /// <summary>Undoes this window's subscriptions to Crew-wide events when it closes.</summary>
    private readonly List<Action> _unhook = [];

    /// <summary>Subscribes now, and unsubscribes when the window closes.</summary>
    private void Hook(Action subscribe, Action unsubscribe)
    {
        subscribe();
        _unhook.Add(unsubscribe);
    }
    private readonly InfoBadge _inboxBadge = new()
    {
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, 4, 6, 0),
        IsHitTestVisible = false,
        Background = Theme.B(Theme.Current.Accent),
    };

    /// <summary>The bell's badge: notifications that arrived since the Inbox was last open (kept at 0 while it's showing).</summary>
    private void UpdateInboxBadge()
    {
        if (_inboxTab is not null && ReferenceEquals(_tabs.SelectedItem, _inboxTab)) _inbox?.MarkSeen();
        var seen = _host.State.InboxSeen();
        var n = _host.State.Toasts(100).Count(t => t.Id > seen);
        _inboxBadge.Value = n;
        _inboxBadge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// The Run popup: projects on the left, that project's saved commands on the right (Settings → Projects →
    /// Commands), and Run. An agent command opens the agent with it; a shell command runs in the project folder.
    /// </summary>
    private void OpenRunCommand(Button anchor)
    {
        var s = _host.Settings;
        var commands = s.ProjectCommands.Where(c => c.Runnable).ToList();
        var flyout = IssuePage.PickerFlyout(Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight);
        if (commands.Count == 0)
        {
            var go = CrewButton("\uE713", "Settings");
            go.Click += (_, _) => { flyout.Hide(); OpenSettingsTab(); };
            flyout.Content = new StackPanel
            {
                Spacing = 12,
                MaxWidth = 360,
                Children = { Text("No commands yet. Add them in Settings → Projects → Commands.", "BodyTextBlockStyle", Theme.B(Theme.Current.Text2)), go },
            };
            flyout.ShowAt(anchor);
            return;
        }
        static string Folder(string p) => System.IO.Path.GetFileName(p.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : p;
        // "Any project" commands show under every project; the project picked on the left is where they run.
        var anyCurrent = commands.Any(c => c.ForCurrentProject);
        var projects = commands.Where(c => !c.ForCurrentProject).Select(c => c.Project)
            .Concat(anyCurrent ? s.ProjectPaths : [])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        bool For(ProjectCommand c, string? project) => c.ForCurrentProject || string.Equals(c.Project, project, StringComparison.OrdinalIgnoreCase);
        var projectList = new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 320 };
        foreach (var p in projects)
        {
            var n = commands.Count(c => For(c, p));
            projectList.Items.Add(IssuePage.PickerItem(Folder(p), p, n == 1 ? "1 command" : $"{n} commands"));
        }
        var commandList = new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 320 };
        var status = Text("", "CaptionTextBlockStyle", Theme.B(Theme.Current.Critical));
        status.TextWrapping = TextWrapping.Wrap;
        var runButton = CrewButton("\uE768", "Run", primary: true);

        List<ProjectCommand> shown = [];
        void FillCommands()
        {
            commandList.Items.Clear();
            var project = (projectList.SelectedItem as ListViewItem)?.Tag as string;
            shown = commands.Where(c => For(c, project)).Select(c => c.ForCurrentProject && project is not null ? c.In(project) : c).ToList();
            for (var i = 0; i < shown.Count; i++)
            {
                var c = shown[i];
                commandList.Items.Add(IssuePage.PickerItem(string.IsNullOrWhiteSpace(c.Title) ? c.Command : c.Title, i.ToString(), CommandRunner.Label(c.Program) + (string.IsNullOrWhiteSpace(c.Command) ? "" : " · " + c.Command)));
            }
            if (commandList.Items.Count > 0) commandList.SelectedIndex = 0;
        }
        void Update() => runButton.IsEnabled = commandList.SelectedItem is not null;
        projectList.SelectionChanged += (_, _) => { FillCommands(); Update(); };
        commandList.SelectionChanged += (_, _) => Update();
        StackPanel main = null!; // the two panels, set below; the inputs step swaps it out and back
        void RunSelected()
        {
            if ((commandList.SelectedItem as ListViewItem)?.Tag is not string tag) return;
            var c = shown[int.Parse(tag)];
            var inputs = CommandInputs.Parse(c.Command);
            if (inputs.Count == 0) { status.Text = CommandRunner.Run(c, s) ?? ""; if (status.Text.Length == 0) flyout.Hide(); return; }
            AskInputs(c, inputs);
        }

        // The command has "{…}" inputs: ask for them in the same popup (the shared prompt), then run it with them filled in.
        void AskInputs(ProjectCommand c, IReadOnlyList<CommandInputs.Input> inputs) =>
            CommandPrompt.Show(flyout, string.IsNullOrWhiteSpace(c.Title) ? "Run" : c.Title, CommandRunner.Label(c.Program) + " · " + c.Command, inputs, s,
                values => CommandRunner.Run(new ProjectCommand { Program = c.Program, Project = c.Project, Title = c.Title, Command = CommandInputs.Fill(c.Command, values) }, s),
                back: () => flyout.Content = main);
        runButton.Click += (_, _) => RunSelected();
        commandList.DoubleTapped += (_, _) => RunSelected(); // a double-click runs it too
        projectList.SelectedIndex = 0;

        var panels = IssuePage.TwoPanels(IssuePage.PickerPanel("Project", projectList, 0), IssuePage.PickerPanel("Command", commandList, 1));
        main = new StackPanel
        {
            Spacing = 12,
            Width = 560,
            Children = { Text("Run a command", "SubtitleTextBlockStyle"), panels, IssuePage.PickerFooter(status, runButton) },
        };
        flyout.Content = main;
        flyout.ShowAt(anchor);
    }

    private TabViewItem? _discordTab;
    private DiscordPage? _discord;

    /// <summary>
    /// Opens Discord in a Crew tab at the channel (signed in once, then kept), or switches to it. Hidden tabs stay
    /// alive, so a voice call continues while you work in other tabs.
    /// </summary>
    public void OpenDiscordTab(Uri channel, bool select = true)
    {
        if (_discordTab is null || !_tabs.TabItems.Contains(_discordTab))
        {
            _discordUrl = channel;
            _discord = new DiscordPage(channel);
            _discordTab = new TabViewItem
            {
                Header = TabTitle("Discord"),
                IconSource = new FontIconSource { Glyph = "\uE7F6" },
                Content = Page(_discord.Root),
            };
            _tabs.TabItems.Add(_discordTab);
        }
        if (select) _tabs.SelectedItem = _discordTab;
    }

    /// <summary>Opens the Inbox tab (the Windows notifications Crew showed) or switches to it.</summary>
    public void OpenInboxTab(bool select = true)
    {
        if (_inboxTab is null || !_tabs.TabItems.Contains(_inboxTab))
        {
            // One page for the window's life: reopening the tab reuses it (redrawn only if something changed).
            var fresh = _inbox is null;
            _inbox ??= new InboxPage();
            if (!fresh)
            {
                if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(_inbox.Root) is Panel old) old.Children.Remove(_inbox.Root);
                _inbox.Reopened();
            }
            _inboxTab = new TabViewItem
            {
                Header = TabTitle("Inbox"),
                IsClosable = false, // hidden: Ctrl+F4 mustn't close it (the bell is how it shows)
                IconSource = new FontIconSource { Glyph = "\uEA8F" },
                Content = Page(_inbox.Root),
                Visibility = Visibility.Collapsed, // no tab: the bell shows it's open (UpdateGuards)
            };
            _tabs.TabItems.Add(_inboxTab);
        }
        else _inbox?.Reopened();
        if (!select) return;
        _tabs.SelectedItem = _inboxTab;
        _inbox?.MarkSeen();
        UpdateInboxBadge();
    }

    private TabViewItem? _prTab;
    private PullRequestsPage? _prPage;

    /// <summary>Opens the Pull Requests tab (every project repo's pull requests) or switches to it.</summary>
    private UIElement? _prHolder;

    public void OpenPullRequestsTab(bool select = true)
    {
        if (_prTab is null || !_tabs.TabItems.Contains(_prTab))
        {
            // One page for the window's life: reopening the tab shows the last list at once and fetches it again.
            // Its holder is kept too: once the tab closed, the visual tree no longer finds the page's old parent, and
            // adding the page to a new one threw ("already has a parent"), so the git button did nothing.
            var fresh = _prPage is null;
            _prPage ??= new PullRequestsPage();
            _prHolder ??= Page(_prPage.Root);
            if (!fresh) _prPage.Reopened();
            _prTab = new TabViewItem
            {
                Header = TabTitle("Pull Requests"),
                IsClosable = false, // hidden: its title-bar button shows it's open (UpdateGuards)
                // A font icon like every other tab: a PathIconSource hands its one geometry to each icon the tab
                // makes, and WinUI refuses a geometry used twice (the app crashed opening this tab).
                IconSource = new FontIconSource { Glyph = "\uE8AB" },
                Content = Opening(_prHolder),
                Visibility = Visibility.Collapsed, // no tab: Pull Requests opens in place from the title bar, as Git
            };
            _tabs.TabItems.Add(_prTab);
        }
        else _prPage?.Reopened();
        if (select) _tabs.SelectedItem = _prTab;
    }

    private TabViewItem? _gitTab;
    private GitPage? _gitPage;

    /// <summary>POST /api/test/scroll: the Git tab's Files scrolled in code (see <see cref="GitPage.ScrollTest"/>).</summary>
    private string ScrollTest(string? body)
    {
        var kind = body?.Contains("jump", StringComparison.Ordinal) == true ? "jump" : "wheel";
        var said = "no Git page";
        var done = new ManualResetEventSlim();
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                OpenGitTab();
                said = _gitPage?.ScrollTest(kind) ?? "no Git page";
            }
            finally { done.Set(); }
        });
        done.Wait(TimeSpan.FromSeconds(5));
        return said;
    }
    private UIElement? _gitHolder;

    /// <summary>Opens the Git tab (a git client for the project repos, with AI help) or switches to it.</summary>
    /// <summary>Ctrl+P: the Git tab in front, its palette open (a repository and its branch).</summary>
    public void OpenSwitcher()
    {
        if (!_host.Settings.GitUi) return;
        OpenGitTab();
        _gitPage?.OpenSwitcher();
    }

    public void ViewInFiles(string repo, string rel, string? branch, int line = 0)
    {
        OpenGitTab();
        if (_gitPage is { } git) _ = git.ViewInFilesAsync(repo, rel, branch, line);
    }

    /// <summary>Threads at work: their count on the Git button; none at work and some waiting for you: a dot that says so.</summary>
    private void ShowGitThreads(int working, int waiting)
    {
        if (_gitBadge is not { } badge) return;
        badge.SetMark(null);
        badge.SetBadge(working, "at work");
        if (working == 0 && waiting > 0) badge.SetMark($"{waiting} waiting");
    }

    /// <summary>The Git page built ahead (<see cref="GitPageReady"/>) and not shown yet: its first open reads nothing again.</summary>
    private bool _gitBuiltAhead;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _gitWait;

    /// <summary>The Git page, one for the window's life, built the first time it's wanted (or ahead, while idle).</summary>
    private GitPage GitPageReady()
    {
        if (_gitPage is not null) return _gitPage;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        _gitPage = new GitPage((repo, number) => { OpenPullRequestsTab(); _prPage?.ShowPr(repo, number); });
        _gitPage.ThreadsAtWork += ShowGitThreads;
        _gitHolder ??= Page(_gitPage.Root); // a kept holder (as the Pull Requests tab: re-parenting threw)
        _gitBuiltAhead = _gitTab is null;
        Log.Write($"timing: git page built in {watch.ElapsedMilliseconds} ms{(_gitBuiltAhead ? " (ahead)" : "")}");
        return _gitPage;
    }

    public void OpenGitTab(bool select = true)
    {
        if (!_host.Settings.GitUi) return;
        if (_gitTab is null || !_tabs.TabItems.Contains(_gitTab))
        {
            var fresh = _gitPage is null;
            var page = GitPageReady();
            if (!fresh && !_gitBuiltAhead) page.Reopened(); // built ahead: it has just read the repo
            _gitBuiltAhead = false;
            _gitTab = new TabViewItem
            {
                Header = TabTitle("Git"),
                IsClosable = false, // hidden: its title-bar button shows it's open (UpdateGuards)
                IconSource = new FontIconSource { Glyph = "\uE943" }, // a font icon: a PathIconSource crashed the PR tab
                Content = Opening(_gitHolder!), // GitPageReady made it
                Visibility = Visibility.Collapsed, // no tab: Git opens in place from the title bar
            };
            _tabs.TabItems.Add(_gitTab);
        }
        else _gitPage?.Reopened();
        if (select) _tabs.SelectedItem = _gitTab;
    }

    /// <summary>
    /// An issue's Start plan: the Git tab in front on the repo and branch, its Ask Claude planning read only. False when
    /// the Git tab can't show the repo (Git UI off in Settings, or not one of the project repos).
    /// </summary>
    public bool PlanInGit(string repo, string branch, string question, string title, string? issueKey = null)
    {
        if (!_host.Settings.GitUi || !_host.Settings.GitRepos().Contains(repo)) return false;
        OpenGitTab();
        _ = _gitPage!.PlanAsync(repo, branch, question, title, issueKey);
        return true;
    }

    /// <summary>An issue's Open thread: the Git tab in front with the issue's thread on screen. False when the Git tab can't show the repo.</summary>
    public bool OpenGitThread(string repo, string id)
    {
        if (!_host.Settings.GitUi || !_host.Settings.GitRepos().Contains(repo)) return false;
        OpenGitTab();
        _ = _gitPage!.OpenIssueThreadAsync(repo, id);
        return true;
    }

    /// <summary>Opens the Reports tab (monthly performance) or switches to it.</summary>
    public void OpenReportsTab(bool select = true)
    {
        if (_reportsTab is null || !_tabs.TabItems.Contains(_reportsTab))
        {
            _reportsTab = new TabViewItem
            {
                Header = TabTitle("Reports"),
                IconSource = new FontIconSource { Glyph = "\uE9D2" },
                Content = Opening(Page(new ReportsPage().Root)),
            };
            _tabs.TabItems.Add(_reportsTab);
        }
        if (select) _tabs.SelectedItem = _reportsTab;
    }

    private TabViewItem? _storeTab;

    /// <summary>Opens the widget store (every ready-made widget, to install) or switches to it.</summary>
    public void OpenWidgetStoreTab()
    {
        if (_storeTab is null || !_tabs.TabItems.Contains(_storeTab))
        {
            _storeTab = new TabViewItem
            {
                Header = TabTitle("Marketplace"),
                IconSource = new FontIconSource { Glyph = "\uE719" }, // shop
                Content = Opening(Page(new WidgetStorePage().Root)),
            };
            _tabs.TabItems.Add(_storeTab);
        }
        _tabs.SelectedItem = _storeTab;
    }

    /// <summary>Opens the decision model Install Guide or switches to it.</summary>
    public void OpenDecisionGuideTab()
    {
        if (_decisionGuideTab is null || !_tabs.TabItems.Contains(_decisionGuideTab))
        {
            _decisionGuideTab = new TabViewItem
            {
                Header = TabTitle("Jeff guide"),
                IconSource = new FontIconSource { Glyph = "\uE8FB" },
                Content = Opening(Page(DecisionGuidePage.Build())),
            };
            _tabs.TabItems.Add(_decisionGuideTab);
        }
        _tabs.SelectedItem = _decisionGuideTab;
    }

    private TabViewItem? _autoAssignTab;
    private readonly Grid _autoAssignHolder = new();

    /// <summary>The Auto assign tab (a toast's More): one tab, showing the latest run asked for.</summary>
    public void OpenAutoAssignTab(Crew.Core.Ai.AutoAssign.Run run) =>
        OpenAutoTab(ref _autoAssignTab, _autoAssignHolder, "Auto assign", AutoAssignPage.Build(run));

    private TabViewItem? _autoParentTab;
    private readonly Grid _autoParentHolder = new();

    /// <summary>Opens (or refreshes) the Auto epic tab: an auto epic toast's More.</summary>
    public void OpenAutoParentTab(Crew.Core.Ai.AutoParent.Run run) =>
        OpenAutoTab(ref _autoParentTab, _autoParentHolder, "Auto epic", AutoAssignPage.Build(run));

    private void OpenAutoTab(ref TabViewItem? tab, Grid holder, string title, UIElement page)
    {
        // A tab keeps the content it was opened with: the run goes into a fixed holder.
        holder.Children.Clear();
        holder.Children.Add(page);
        if (tab is null || !_tabs.TabItems.Contains(tab))
        {
            tab = new TabViewItem
            {
                Header = TabTitle(title),
                IconSource = new FontIconSource { Glyph = "\uE945" },
                Content = Opening(Page(holder)),
            };
            _tabs.TabItems.Add(tab);
        }
        _tabs.SelectedItem = tab;
    }

    private readonly Dictionary<string, TabViewItem> _changeTabs = [];

    /// <summary>A Self heal or Idea! tab, one per change: opened, or brought to the front.</summary>
    public void OpenChangeTab(string changeId)
    {
        if (!_changeTabs.TryGetValue(changeId, out var tab) || !_tabs.TabItems.Contains(tab))
        {
            if (AppChanges.Store.Get(changeId) is not { } change) return;
            var heal = change.Kind == Crew.Core.AppChanges.AppChangeKind.Heal;
            tab = new TabViewItem
            {
                Header = TabTitle(heal ? "Self heal" : "Idea!"),
                IconSource = new FontIconSource { Glyph = heal ? "\uE95E" : "\uE82F" },
                Content = Opening(Page(new AppChangePage(change).Root)),
                Tag = "change:" + changeId,
            };
            _changeTabs[changeId] = tab;
            // Next to the tab it came from (the widget builder's, which then closes), so it takes that tab's place; never
            // before Home (among the pinned tabs), where a change opened at start or from a toast would otherwise land.
            var at = Math.Max(_tabs.SelectedIndex, _tabs.TabItems.IndexOf(_home)) + 1;
            _tabs.TabItems.Insert(Math.Clamp(at, 0, _tabs.TabItems.Count), tab);
        }
        _tabs.SelectedItem = tab;
    }

    /// <summary>The change's tab is selected and Crew's window is in front.</summary>
    public bool ChangeShown(string changeId) =>
        _changeTabs.TryGetValue(changeId, out var tab) && ReferenceEquals(_tabs.SelectedItem, tab) && WidgetPage.Foreground.IsOurs();

    /// <summary>Opens the Notifications tab (model errors) or switches to it.</summary>
    public void OpenNotificationsTab(bool select = true)
    {
        if (_notificationsTab is null || !_tabs.TabItems.Contains(_notificationsTab))
        {
            _notificationsTab = new TabViewItem
            {
                Header = TabTitle("AI model problems"),
                IconSource = new SymbolIconSource { Symbol = Symbol.Important },
                Content = Page(new NotificationsPage().Root),
            };
            _tabs.TabItems.Add(_notificationsTab);
        }
        if (select) _tabs.SelectedItem = _notificationsTab;
    }

    /// <summary>Opens Settings in a tab (or switches to it). Save/Cancel close the tab.</summary>
    /// <summary>
    /// First run (or a setting Crew needs went missing): the onboarding steps fill the home tab until they're done,
    /// then the board comes back.
    /// </summary>
    /// <param name="done">Runs once the steps are closed (e.g. the notification or link Crew was started from).</param>
    /// <summary>
    /// Home at start: the page colour and the Crew animation (as widgets and Discord show while they load) until your
    /// name is known (Microsoft account, Settings) and the board has issues, at most 8 s. Not shown when Crew isn't
    /// set up yet (onboarding comes instead) or when both are already there.
    /// </summary>
    private void CoverHomeUntilReady()
    {
        var hasBoard = _host.IsConfigured && _host.State.LoadBoard().Count > 0;
        bool Ready() => !_host.IsConfigured
            || ((TeamsClock.Instance.MyName is not null || !TeamsClock.Configured) && (hasBoard || _host.Last is not null));
        if (Ready()) return;
        var animation = new BuildingAnimation("Crew");
        var cover = new Border { Padding = new Thickness(24), Background = Theme.B(Theme.Current.Page), Child = animation };
        _homeHolder.Children.Add(cover);
        animation.Start();
        var started = Environment.TickCount64;
        var done = false;
        Action check = null!;
        void Uncover(string why)
        {
            if (done) return;
            done = true;
            _host.Polled -= OnPoll;
            TeamsClock.Instance.Changed -= check;
            animation.Stop();
            _homeHolder.Children.Remove(cover);
            Log.Write($"timing: home ready in {(Environment.TickCount64 - started) / 1000.0:0.0} s ({why})");
        }
        void OnPoll(PollResult _) => check();
        check = () => App.RunOnUi(() => { if (Ready()) Uncover("loaded"); });
        _host.Polled += OnPoll;
        TeamsClock.Instance.Changed += check;
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(8);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => Uncover("8 s limit");
        timer.Start();
    }

    public void ShowOnboarding(IReadOnlyList<string> steps, Action? done = null)
    {
        var page = new SettingsPage(steps);
        var cover = new Grid { Background = Brush("CrewPageBackground"), Children = { page.Root } };
        page.CloseRequested += () =>
        {
            _homeHolder.Children.Remove(cover);
            _tabs.SelectedItem = _home;
            Render();
            var then = done;
            done = null; // once
            then?.Invoke();
        };
        _homeHolder.Children.Add(cover);
        _tabs.SelectedItem = _home;
    }

    private SettingsPage? _settingsPage;

    /// <summary>Opens Settings in a tab or switches to it; at <paramref name="section"/> (a section tab's label) if given.</summary>
    public void OpenSettingsTab(string? section = null)
    {
        if (_settingsTab is null || !_tabs.TabItems.Contains(_settingsTab))
        {
            // Show the tab at once with a skeleton; build the (large) form on the next UI turn.
            // TabView shows a tab's content as it was when selected, so swap the child of a fixed holder.
            var holder = new Grid { Background = Brush("CrewPageBackground"), Children = { SkeletonForm() } };
            var item = new TabViewItem
            {
                Header = TabTitle("Settings"),
                IsClosable = false, // hidden: Save or Cancel closes it, not Ctrl+F4
                IconSource = new SymbolIconSource { Symbol = Symbol.Setting },
                Content = holder,
                Visibility = Visibility.Collapsed, // no tab: the Settings button shows it's open (UpdateGuards)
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
                _settingsPage = page;
                if (section is not null) page.ShowSection(section);
                Log.Write($"timing: settings form built in {sw.ElapsedMilliseconds} ms");
            });
            return;
        }
        _tabs.SelectedItem = _settingsTab;
        if (section is not null) _settingsPage?.ShowSection(section);
    }

    // The right column: New issue / Actions / Activity, or a task's details when a board row is clicked.
    private readonly Grid _right = new();
    private UIElement[] _rightNormal = [];
    private (string Key, UIElement Root)? _panel;
    private DiffPanel? _homeDiff;

    /// <summary>
    /// Shows the task in the right column instead of New issue / Actions / Activity: description, add comment,
    /// comments, git and history. Its ✕ brings the column back; its open button opens the full tab.
    /// </summary>
    private void ShowTaskPanel(string issueKey, IssuePreview? preview = null)
    {
        var key = issueKey.ToUpperInvariant();
        if (_panel is { } open && open.Key == key) return;
        CloseTaskPanel();
        var page = new IssuePage(key, CloseTaskPanel, panel: true, openTab: () => { CloseTaskPanel(); OpenIssueTab(key); }, preview: preview, diffPanel: _homeDiff);
        var root = Opening(page.Root);
        Grid.SetRowSpan((FrameworkElement)root, 2);
        foreach (var e in _rightNormal) e.Visibility = Visibility.Collapsed;
        _right.Children.Add(root);
        _panel = (key, root);
        _panelPreview = preview;
        MarkOpen();
        RaiseFocusChanged();
    }

    /// <summary>Each board row's open mark, by issue key (kept with the row).</summary>
    private readonly Dictionary<string, Border> _openMarks = [];

    /// <summary>Shows the mark on the row whose issue is in the side panel, and hides the others.</summary>
    private void MarkOpen()
    {
        foreach (var (key, mark) in _openMarks)
        {
            var on = _panel?.Key == key ? Visibility.Visible : Visibility.Collapsed;
            if (mark.Visibility != on) mark.Visibility = on;
        }
        foreach (var (key, row) in _watchRows.Concat(_findRows))
            ((RowParts)row.Tag).Open.Visibility = _panel?.Key == key ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// A widget's bug report (crew.reportBug): Home with its New issue panel filled in and scrolled into view. Ends
    /// with the created issue, or null if the user drops it.
    /// </summary>
    public void ShowActions()
    {
        _tabs.SelectedItem = _home;
        CloseTaskPanel();
        // After the Home tab is back in the tree (TabView drops an unselected tab's content).
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _actions.Root.StartBringIntoView());
    }

    public Task<Crew.Core.Jira.CreatedIssue?> ReportBug(Crew.Core.Issues.IssueDraft draft, IReadOnlyList<Crew.Core.Jira.UploadFile> files, string from)
    {
        _tabs.SelectedItem = _home;
        CloseTaskPanel(); // the panel sits where the task's details are shown
        var created = _quick.ShowReport(draft, files, from);
        // After the Home tab is back in the tree (TabView drops an unselected tab's content).
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _quick.Root.StartBringIntoView());
        return created;
    }

    private void CloseTaskPanel()
    {
        _homeDiff?.Close(); // a diff belongs to the issue in the side panel
        if (_panel is not { } open) return;
        _right.Children.Remove(open.Root);
        _panel = null;
        _panelPreview = null;
        MarkOpen();
        foreach (var e in _rightNormal) e.Visibility = Visibility.Visible;
        RaiseFocusChanged();
    }

    /// <summary>Opens the issue in a tab, or switches to it if it is already open.</summary>
    /// <param name="select">False = open in the background (middle click); the AI analysis starts either way.</param>
    /// <param name="focusComment">A Jira comment id: the page scrolls to that comment and marks it (an Activity quote pill).</param>
    public void OpenIssueTab(string issueKey, bool select = true, string? focusComment = null)
    {
        var key = issueKey.ToUpperInvariant();
        var existing = _tabs.TabItems.OfType<TabViewItem>().FirstOrDefault(t => t.Tag as string == key);
        if (existing is null && _closedIssueTabs.Remove(key, out var closed) && DateTimeOffset.UtcNow - closed.At <= ClosedTabsKeptFor)
        {
            // Closed lately: the same tab and page come back (the page refreshes itself when the issue changes).
            existing = closed.Item;
            existing.Content = closed.Page;
            _tabs.TabItems.Add(existing);
            if (_issuePages.TryGetValue(key, out var kept)) kept.Refresh(); // shown as it was, then brought up to date
        }
        if (existing is null)
        {
            var page = new IssuePage(key, () => _tabs.SelectedItem = _home);
            _issuePages[key] = page;
            existing = new TabViewItem
            {
                Header = TabTitle(key),
                Tag = key,
                IconSource = new SymbolIconSource { Symbol = Symbol.Document },
                Content = Page(page.Root), // no slide-in: it stuttered while the issue filled in; the switch is instant
            };
            var item = existing;
            page.TitleChanged += summary =>
            {
                SetTabTitle(item, TabTitle(summary.Length > 26 ? $"{key} · {summary[..25].TrimEnd()}…" : $"{key} · {summary}"));
            };
            _tabs.TabItems.Add(existing);
        }
        if (select) _tabs.SelectedItem = existing;
        if (focusComment is not null && _issuePages.TryGetValue(key, out var shown)) shown.FocusComment(focusComment);
    }

    /// <summary>Opens the issue's Diff tab (files its branches change, side by side), or switches to it.</summary>
    public void OpenDiffTab(string issueKey, IReadOnlyList<Crew.Core.Git.GitBranch> branches, bool select = true)
    {
        var tag = "diff:" + issueKey.ToUpperInvariant();
        var existing = _tabs.TabItems.OfType<TabViewItem>().FirstOrDefault(t => t.Tag as string == tag);
        if (existing is null)
        {
            DiffPage diff;
            existing = new TabViewItem
            {
                Header = TabTitle($"{issueKey} · Diff"),
                Tag = tag,
                IconSource = new FontIconSource { Glyph = DiffPage.Glyph },
                Content = Opening(Page((diff = new DiffPage(issueKey, branches)).Root)),
            };
            _diffPages[existing] = diff; // current_tab reads what it shows
            _tabs.TabItems.Add(existing);
        }
        if (select) _tabs.SelectedItem = existing;
    }

    /// <summary>Opens the Diff tab comparing two branches of a repo, or switches to it.</summary>
    public void OpenCompareTab(string repoName, string branch, string baseBranch, bool select = true)
    {
        var tag = $"compare:{repoName}:{baseBranch}...{branch}";
        var existing = _tabs.TabItems.OfType<TabViewItem>().FirstOrDefault(t => string.Equals(t.Tag as string, tag, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            DiffPage diff;
            existing = new TabViewItem
            {
                Header = TabTitle($"{baseBranch} ← {branch} · Diff"),
                Tag = tag,
                IconSource = new FontIconSource { Glyph = DiffPage.Glyph },
                Content = Opening(Page((diff = new DiffPage(repoName, branch, baseBranch)).Root)),
            };
            _diffPages[existing] = diff; // current_tab reads what it shows
            _tabs.TabItems.Add(existing);
        }
        if (select) _tabs.SelectedItem = existing;
    }

    /// <summary>Opens a pull request's Diff tab (PR mode: merge-base to head), or switches to it.</summary>
    public void OpenPrDiffTab(Crew.Core.Git.PrDetails pr, bool select = true)
    {
        var tag = $"prdiff:{pr.Repo}#{pr.Pr.Number}";
        var existing = _tabs.TabItems.OfType<TabViewItem>().FirstOrDefault(t => string.Equals(t.Tag as string, tag, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            DiffPage diff;
            existing = new TabViewItem
            {
                Header = TabTitle($"#{pr.Pr.Number} · Diff"),
                Tag = tag,
                IconSource = new FontIconSource { Glyph = DiffPage.Glyph },
                Content = Opening(Page((diff = new DiffPage(pr)).Root)),
            };
            _diffPages[existing] = diff; // current_tab reads what it shows
            _tabs.TabItems.Add(existing);
        }
        if (select) _tabs.SelectedItem = existing;
    }

    /// <summary>Closes a pull request's Diff tab (it was merged from there), unless it's pinned.</summary>
    public void ClosePrDiffTab(string repo, int number)
    {
        var tag = $"prdiff:{repo}#{number}";
        var tab = _tabs.TabItems.OfType<TabViewItem>().FirstOrDefault(t => string.Equals(t.Tag as string, tag, StringComparison.OrdinalIgnoreCase));
        if (tab is not null && !_pinnedTabs.Contains(tab)) _tabs.TabItems.Remove(tab);
    }

    /// <summary>The Pull Requests tab, with this pull request's diff in its side panel.</summary>
    public void OpenPrInPanel(string repo, int number)
    {
        OpenPullRequestsTab();
        _prPage?.ShowPr(repo, number);
    }

    /// <summary>The Pull Requests tab, then something in its side panel (a diff of two branches or of an issue).</summary>
    public void OpenInPrPanel(Action<PullRequestsPage> show)
    {
        OpenPullRequestsTab();
        if (_prPage is { } page) show(page);
    }

    /// <summary>Fetches the Pull Requests list again, if its page was opened.</summary>
    public void RefreshPullRequests() => _prPage?.Refresh();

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

    /// <summary>Edits made in Crew, shown over the board's copies until Jira's copy has them (<see cref="BoardFilter.WithEdits"/>).</summary>
    private readonly Dictionary<string, BoardEdit> _edits = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The issues as the board last showed them, by key: what a change is compared with.</summary>
    private Dictionary<string, Crew.Core.Jira.JiraIssue> _drawnIssues = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Pinned issues' own copies, by key: read from Jira when they aren't on the board (another status or person).</summary>
    private readonly Dictionary<string, Crew.Core.Jira.JiraIssue> _pinnedHeld = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pinsAsked = new(StringComparer.OrdinalIgnoreCase); // read once each; the board check keeps them fresh

    /// <summary>
    /// One issue changed: an edit made in Crew (no update time), or Jira's copy read by the board's check or by an
    /// open issue. Its row takes the change in place; the rows are placed again (kept elements moved, none built) only
    /// when the change can move it: another status, person, epic or type, a new update time (the board sorts by it).
    /// </summary>
    private void OnIssuePatched(IssuePatch p) => App.RunOnUi(() =>
    {
        if (p.Updated is null && (HeldIssue(p.Key) ?? CopyOf(p.Key)) is { } held)
        {
            // Shown over every copy of the issue on Home (its row, Watching, the search results) until Jira's has it.
            var now = DateTimeOffset.UtcNow;
            foreach (var old in _edits.Where(e => now - e.Value.At >= BoardFilter.EditShownFor).Select(e => e.Key).ToList()) _edits.Remove(old);
            _edits[p.Key] = _edits.TryGetValue(p.Key, out var e) ? e with { Patch = e.Patch.Then(p), At = now } : new BoardEdit(p, held.Updated, now);
        }
        PatchCopies(p);
        if (_aiSearch is null) PatchBoard(p); // the AI's results are a snapshot of their own
        ShowCopies(p.Key);
    });

    /// <summary>The changed issue's own row on the board.</summary>
    private void PatchBoard(IssuePatch p)
    {
        if (_pinnedHeld.TryGetValue(p.Key, out var pin))
        {
            // A pinned issue keeps its own copy too: off the board, that copy is what the Pinned card shows.
            _pinnedHeld[p.Key] = p.ApplyTo(pin);
            if (ShownIssue(p.Key) is null) { PlaceBoardSoon(); return; }
        }
        var before = _drawnIssues.GetValueOrDefault(p.Key);
        if (p.Updated is not null)
        {
            if (_found is { } found && found.Any(i => i.Key.Equals(p.Key, StringComparison.OrdinalIgnoreCase)))
                _found = found.Select(i => i.Key.Equals(p.Key, StringComparison.OrdinalIgnoreCase) ? p.ApplyTo(i) : i).ToList();
            if (_edits.TryGetValue(p.Key, out var e) && p.Updated > e.Before) _edits.Remove(p.Key);
        }
        ShowChanged(p.Key, before, ShownIssue(p.Key));
    }

    /// <summary>The saved in-progress board gained or lost an issue: the rows are placed again (only a new one is built).</summary>
    private void OnBoardIssueChanged(string key) => App.RunOnUi(() =>
    {
        if (!BoardFilter.NeedsSearch(_host.Settings)) ShowChanged(key, _drawnIssues.GetValueOrDefault(key), ShownIssue(key));
    });

    /// <summary>The issue's copy as the board holds it (Jira's, before the edits made here).</summary>
    private Crew.Core.Jira.JiraIssue? HeldIssue(string key) =>
        (BoardFilter.NeedsSearch(_host.Settings) ? _found : _host.State.LoadBoard())?.FirstOrDefault(i => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    /// <summary>The issue as the board would show it now (edits made here included), or null when it isn't on it.</summary>
    private Crew.Core.Jira.JiraIssue? ShownIssue(string key) =>
        (BoardFilter.NeedsSearch(_host.Settings) ? SearchedIssues() : InProgressIssues())?.FirstOrDefault(i => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    /// <summary>One issue's change on the board: in place when it can't move the row, else the rows placed again.</summary>
    private void ShowChanged(string key, Crew.Core.Jira.JiraIssue? before, Crew.Core.Jira.JiraIssue? after)
    {
        if (before == after) return;
        if (before is null || after is null || NeedsPlacing(before, after)) { PlaceBoardSoon(); return; }
        _drawnIssues[key] = after;
        if (!_keptRows.TryGetValue(key, out var k) || k.View is not FrameworkElement { Tag: RowParts parts }) return;
        var row = BoardView.Rows([after], _host.Settings, DateTimeOffset.UtcNow, PeopleNames.Of)[0];
        UpdateRow(parts, row);
        _keptRows[key] = (row, k.View, k.Layer, k.Open);
    }

    /// <summary>
    /// Whether a change can move the issue's row (to another card, place or filter): anything but its title or
    /// priority, and the priority only when the board sorts or filters by it.
    /// </summary>
    private bool NeedsPlacing(Crew.Core.Jira.JiraIssue a, Crew.Core.Jira.JiraIssue b)
    {
        if (a with { Summary = b.Summary, Priority = b.Priority } != b) return true;
        return a.Priority != b.Priority && (Crew.Core.Board.BoardSort.Of(_host.Settings.BoardSort) == Crew.Core.Board.BoardSort.Priority
            || _host.Settings.BoardFilters.Priorities.Count > 0);
    }

    private bool _placeSoon;

    /// <summary>Places the rows again once, after the changes that came together (kept rows move; none is built).</summary>
    private void PlaceBoardSoon()
    {
        if (_placeSoon) return;
        _placeSoon = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _placeSoon = false;
            // Moving rows takes a row away for a moment, which closes a dropdown shown from it: wait until it closes.
            (_boardHold ??= new RedrawHold(Content)).Run(RenderBoard);
        });
    }

    private RedrawHold? _boardHold;

    private static readonly TimeSpan BoardWatchEvery = TimeSpan.FromSeconds(10);
    private DispatcherTimer? _boardWatch;
    private bool _checkingBoard;
    private BoardRefresh? _boardRefreshField;
    private BoardRefresh BoardRefresher => _boardRefreshField ??= new BoardRefresh(() => _host.Jira, TimeProvider.System);

    /// <summary>The board's check of Jira: every <see cref="BoardWatchEvery"/> while Home is in front, and at once on coming back to Home.</summary>
    private void StartBoardWatch()
    {
        _boardWatch = new DispatcherTimer { Interval = BoardWatchEvery };
        _boardWatch.Tick += (_, _) => _ = CheckBoardAsync();
        _boardWatch.Start();
        _tabs.SelectionChanged += (_, _) => { if (ReferenceEquals(_tabs.SelectedItem, _home)) _ = CheckBoardAsync(); };
    }

    /// <summary>
    /// While Home is in front: what changed in Jira since the last look (one small call), then only those issues, with
    /// the board's own query (a second call only then). Their rows change in place, and every open view of them takes
    /// Jira's copy from the hub. The board is searched whole only when that can't be told (never searched yet, or
    /// Home was away for an hour).
    /// </summary>
    private async Task CheckBoardAsync()
    {
        if (WindowHelpers.CrewInFront && ReferenceEquals(_tabs.SelectedItem, _home)) _ = LoadWatchedAsync();
        if (_checkingBoard || !_host.IsConfigured || !WindowHelpers.CrewInFront || !ReferenceEquals(_tabs.SelectedItem, _home) || _aiSearch is not null) return;
        var s = _host.Settings;
        var search = BoardFilter.NeedsSearch(s);
        string jql;
        if (search)
        {
            if (_found is null || _foundJql != BoardFilter.Jql(s)) return; // a whole search is on its way
            jql = _foundJql;
        }
        else
        {
            if (s.Team.Count == 0 || !s.InProgressStatuses.Any(x => !string.IsNullOrWhiteSpace(x))) return;
            jql = Crew.Core.Jira.Jql.Board(s.ProjectKeys, s.Team.Select(m => m.AccountId), s.InProgressStatuses);
        }
        _checkingBoard = true;
        try
        {
            var refresh = BoardRefresher;
            if (refresh.NeedsFullSearch)
            {
                if (search) { await SearchBoardAsync(keepOld: true); return; }
                refresh.Searched(_host.Last?.At ?? DateTimeOffset.UtcNow); // the poll keeps the in-progress board whole
            }
            var board = search ? _found! : _host.State.LoadBoard();
            var projects = s.ProjectKeys.ToList();
            var result = await Task.Run(() => refresh.CheckAsync(projects, jql, board, CancellationToken.None));
            if (result is not { Asked.Count: > 0 }) return;
            Log.Write($"board: {result.Asked.Count} changed in Jira ({string.Join(", ", result.Asked)}), read only those");
            if (_host.OpenIssues.Kept is not null) _ = CheckOpenIssuesAsync(); // the dialogs' lists of issues, ready before one opens
            if (search)
            {
                if (_foundJql != jql || _found is not { } found) return; // the filters changed meanwhile
                _found = BoardPatch.WithMany(found, result.Asked, result.Fresh);
            }
            else _host.State.SaveBoard(BoardPatch.WithMany(_host.State.LoadBoard(), result.Asked, result.Fresh));
            foreach (var key in result.Asked)
            {
                // Jira's copy goes to the hub: this board's row and every open view of the issue take it in place.
                if (result.Fresh.FirstOrDefault(i => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) is { } fresh) _host.Issues.Publish(IssuePatch.Of(fresh));
                else ShowChanged(key, _drawnIssues.GetValueOrDefault(key), ShownIssue(key)); // left the board
            }
            // Pinned and watched issues and search results off the board that changed: the board's query doesn't return
            // them, so they're read by key.
            var pins = result.Asked.Where(k => (BoardPins.Has(s.PinnedIssues, k) || IsCopied(k))
                && !result.Fresh.Any(i => i.Key.Equals(k, StringComparison.OrdinalIgnoreCase))).ToList();
            if (pins.Count > 0) await LoadPinsAsync(pins, publish: true);
        }
        catch (Exception ex) { Log.Write("board check: " + ex.Message); }
        finally { _checkingBoard = false; }
    }

    private async Task CheckOpenIssuesAsync()
    {
        try { await _host.OpenIssues.CheckAsync(); }
        catch (Exception ex) { Log.Write("open issues: " + ex.Message); }
    }

    private void OnPolled(PollResult result) => App.RunOnUi(() =>
    {
        _ = LoadWatchedAsync();
        // A searched board (any status filter but In Progress) is drawn once, when the search answers, not twice.
        var search = BoardFilter.NeedsSearch(_host.Settings);
        // Nothing on the board changed since it was drawn (the rows would come out the same): no board draw at all.
        if (!search && _aiSearch is null && _drawnBoard is { } drawn && drawn == BoardStamp(InProgressIssues()))
        {
            Render(board: false);
            return;
        }
        // A searched board isn't searched again with every poll: its own check asks Jira only what changed.
        Render(board: !search);
    });

    /// <summary>The board view picked in the dropdown: "" everyone, "me", "group:Name", or a member's account id. Saved.</summary>
    private void SetView(string view)
    {
        string[] people = view == Everyone ? [] : [view];
        if (view == BoardFilter.Several || HomeViews.Now(_host.Settings).People.SequenceEqual(people)) return;
        SaveBoardFilters(x => HomeViews.SetPeople(x, people));
    }

    private const string GroupTag = PeoplePicker.GroupTag;

    private readonly TextBox _search = new()
    {
        PlaceholderText = "Search all issues: key, words, status, type, priority, person",
    };
    private DispatcherTimer? _searchDelay;

    /// <summary>An AI search shown instead of the board: the question, the Jira search it became, and its result.</summary>
    private sealed record AiSearch(string Question, string? Jql = null, string? Explanation = null,
        IReadOnlyList<Crew.Core.Jira.JiraIssue>? Issues = null, string? Error = null, bool Busy = false);
    private AiSearch? _aiSearch;
    private int _aiSearchRun;

    /// <summary>Asks the AI to turn the box's text into a Jira search and shows what it finds.</summary>
    private async Task RunAiSearchAsync()
    {
        var question = _search.Text.Trim();
        if (question.Length == 0) return;
        var run = ++_aiSearchRun;
        _aiSearch = new AiSearch(question, Busy: true);
        RenderBoard();
        AiSearch result;
        try
        {
            var (jql, why, issues, error) = await _host.AiSearchAsync(question, CancellationToken.None);
            result = new AiSearch(question, jql, why, issues, error);
        }
        catch (Exception ex) { result = new AiSearch(question, Error: ex.Message); }
        if (run != _aiSearchRun || _aiSearch?.Question != question) return; // cleared or asked again meanwhile
        _aiSearch = result;
        RenderBoard();
    }

    /// <summary>The AI search's result: what it searched for, then the issues as one list (or why it failed).</summary>
    private void RenderAiSearch(AiSearch ai)
    {
        var about = new StackPanel { Spacing = 2 };
        about.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { new FontIcon { Glyph = "\uE945", FontSize = 14 }, Text(ai.Busy ? "Searching with AI…" : ai.Explanation is { Length: > 0 } e ? e : "AI search", "BodyStrongTextBlockStyle") },
        });
        if (ai.Jql is { } jql)
        {
            var q = Text(jql, "CaptionTextBlockStyle", Theme.B(Theme.Current.Text3));
            q.IsTextSelectionEnabled = true;
            q.TextWrapping = TextWrapping.Wrap;
            about.Children.Add(q);
        }
        var top = new List<UIElement> { about };
        if (ai.Busy) { top.Add(Card(SkeletonLines(4))); Sync(_members, top); return; }
        if (ai.Error is { } err)
        {
            var t = Text("AI search failed: " + err, "BodyTextBlockStyle", Theme.B(Theme.Current.Critical));
            t.TextWrapping = TextWrapping.Wrap;
            top.Add(Card(t));
            Sync(_members, top);
            return;
        }
        RenderList(top, ai.Issues!.Count >= Crew.Core.Board.JqlWriter.MaxResults ? $"First {ai.Issues.Count} results" : "Results", ai.Issues,
            highlight: SearchedWords(ai.Jql));
    }

    /// <summary>The search box: finds issues as you type, whatever the filters (every word must match). Esc clears it.</summary>
    private UIElement SearchBox()
    {
        _search.TextChanged += (_, _) =>
        {
            // Search once typing pauses, not on every key.
            _searchDelay ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            _searchDelay.Stop();
            _searchDelay.Tick -= OnSearchPause;
            _searchDelay.Tick += OnSearchPause;
            _searchDelay.Start();
        };
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Escape && _search.Text.Length > 0) { _search.Text = ""; e.Handled = true; }
            else if (e.Key == Windows.System.VirtualKey.Enter && _search.Text.Trim().Length > 0) { _ = RunAiSearchAsync(); e.Handled = true; }
        };
        // While typing: a quiet hint that Enter asks the AI (no button).
        var hint = Text("Enter · ask AI", "CaptionTextBlockStyle", Theme.B(Theme.Current.Text3));
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.IsHitTestVisible = false;
        hint.Visibility = Visibility.Collapsed;
        _search.TextChanged += (_, _) => hint.Visibility = _search.Text.Trim().Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        return SearchField(_search, hint);
    }

    private void OnSearchPause(object? sender, object e)
    {
        _searchDelay?.Stop();
        var text = _search.Text.Trim();
        if (_aiSearch is { } ai)
        {
            if (ai.Question == text) return;
            // Typing again leaves an AI search: the board comes back, behind the box's own results.
            _aiSearch = null;
            RenderBoard();
        }
        Find(text);
    }

    /// <summary>
    /// The board's views (Settings → Jira → Views), left of the filters: a tile sets them all. Custom once a filter
    /// differs from every view.
    /// </summary>
    private readonly GridPicker _views = new() { Placeholder = "Custom", PlaceholderGlyph = "\uE71C" };

    /// <summary>The shown view's other filters, under the toolbar; hidden when it has none.</summary>
    private readonly ViewFilterChips _viewChips = new();

    /// <summary>The view shown, as it was when last drawn: changed in Settings, the board follows it.</summary>
    private HomeView? _viewShown;

    internal static string SortGlyph(string sort) => sort switch
    {
        BoardSort.Priority => "\uE7C1",  // flag
        BoardSort.Status => "\uE8FD",    // list
        BoardSort.InStatus => "\uE916",  // stopwatch
        BoardSort.Newest => "\uE787",    // calendar
        _ => "\uE81C",                   // history: last update
    };

    private void ShowViews()
    {
        var s = _host.Settings;
        _viewShown = HomeViews.Shown(s);
        _views.Set(s.HomeViews.Select(v => (v.Id, v.Name, Glyphs.View(v.Icon))).ToList(), _viewShown?.Id ?? "");
        _viewChips.Set(s.BoardFilters);
    }

    /// <summary>Puts a view's filters on the board, and every picker on them.</summary>
    private void ShowView(HomeView view)
    {
        SaveBoardFilters(x => HomeViews.Show(x, view));
        RenderGroupPicker();
        RenderSortPicker();
    }

    /// <summary>Settings saved: the views as they are now, the board following the one it shows when that was changed.</summary>
    private void ViewsSaved()
    {
        var now = _host.Settings.HomeViews.FirstOrDefault(v => v.Id == _viewShown?.Id);
        if (now is not null && !HomeViews.Same(now, _viewShown!)) ShowView(now);
        else ShowViews();
    }

    private void RenderSortPicker() =>
        _sortPicker.Set(BoardSort.All.Select(a => (a.Tag, a.Label, SortGlyph(a.Tag))).ToList(), BoardSort.Of(_host.Settings.BoardSort));

    /// <summary>Applies a filter change to the live settings and the settings file, then redraws the board from the top.</summary>
    private void SaveBoardFilters(Action<CrewSettings> change)
    {
        change(_host.Settings);
        var s = _host.SettingsStore.Load();
        change(s);
        _host.SettingsStore.Save(s);
        RenderViewFilter(); // the people, status and view pickers, and the chips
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
        List<(string, string)> choices = [(Everyone, "Everyone"), (ViewMine, "Assigned to me"), (ViewUnassigned, "Unassigned")];
        if (s.BoardPeople.Count > 0)
        {
            // Several, from a view: one more choice that says who, until another is picked.
            choices.Add((BoardFilter.Several, HomeViews.PeopleLine(s.BoardPeople, PersonName)));
            current = BoardFilter.Several;
        }
        _view.Set(choices, s.Team, current);

        RenderStatusFilter();
        ShowViews();
    }

    private string? PersonName(string accountId) =>
        _host.Settings.Team.FirstOrDefault(m => m.AccountId == accountId) is { } m ? PeopleNames.Of(m) : null;

    private IReadOnlyList<Crew.Core.Jira.JiraStatus>? _statusList;
    private bool _statusLoading;

    /// <summary>The projects' real statuses (exact names, workflow order); the chosen one alone until they load.</summary>
    private void RenderStatusFilter()
    {
        var chosen = BoardFilter.Status(_host.Settings);
        var list = (_statusList ?? []).ToList();
        var isExact = chosen != BoardFilter.All && chosen != BoardFilter.Several && !chosen.StartsWith(BoardFilter.CustomTag, StringComparison.Ordinal);
        if (isExact && !list.Any(x => x.Name.Equals(chosen, StringComparison.OrdinalIgnoreCase))) list.Insert(0, new Crew.Core.Jira.JiraStatus(chosen, null));
        // All, then the projects' statuses in workflow order, then the custom filters from Settings → Jira.
        var tiles = new List<(string, string, string)> { (BoardFilter.All, "All", "\uE8FD") };
        // Several, from a view: one tile that names them, until another is picked.
        if (chosen == BoardFilter.Several && BoardFilter.StatusesShown(_host.Settings) is var several)
            tiles.Add((chosen, string.Join(", ", several), Glyphs.Status(several[0])));
        tiles.AddRange(list.Select(x => (x.Name, x.Name, Glyphs.Status(x.Name, x.Category))));
        tiles.AddRange(_host.Settings.CustomStatusFilters.Where(f => f.Statuses.Count > 0)
            .Select(f => (BoardFilter.CustomTag + f.Name, f.Name, "\uE71C")));
        _statusFilter.Set(tiles, chosen);
        if (_statusList is not null || _statusLoading || !_host.IsConfigured) return;
        _statusLoading = true;
        _ = Task.Run(async () =>
        {
            try
            {
                var loaded = await _host.StatusesAsync(CancellationToken.None);
                App.RunOnUi(() => { _statusList = loaded; RenderStatusFilter(); });
            }
            catch (Exception) { /* offline: the chosen status stays; tried again on the next render */ }
            finally { _statusLoading = false; }
        });
    }

    /// <summary>The Group by choices, with the board's grouping now (the default from Settings when none is picked).</summary>
    private void RenderGroupPicker() =>
        _groupPicker.Set(BoardGrouping.All.Select(g => (g.Tag, g.Label, GroupGlyph(g.Tag))).ToList(), BoardGrouping.Current(_host.Settings));

    private static string GroupGlyph(string grouping) => grouping switch
    {
        BoardGrouping.Epic => Glyphs.Type("Epic"),
        BoardGrouping.Status => Glyphs.Status("In Progress", "indeterminate"),
        BoardGrouping.None => "\uE8FD", // list
        _ => "\uE716",                  // people
    };

    private IReadOnlyList<string>? _typeList;
    private bool _typesLoading;
    private IReadOnlyList<Crew.Core.Jira.JiraIssue> _typesFrom = [];

    /// <summary>
    /// "All", then the projects' types, those on the board and the chosen ones. The projects' own because the board's
    /// search asks for the chosen type only: its issues can't name the others.
    /// </summary>
    private void RenderTypeFilter(IReadOnlyList<Crew.Core.Jira.JiraIssue> issues)
    {
        _typesFrom = issues;
        var shown = BoardFilter.TypesShown(_host.Settings);
        var tiles = BoardFilter.Types(issues, shown.Concat(_typeList ?? [])).Select(t => (t, t, Glyphs.Type(t))).Prepend(("", "All", Glyphs.Type(""))).ToList();
        if (shown.Count > 1) tiles.Insert(1, (BoardFilter.Several, string.Join(", ", shown), Glyphs.Type(shown[0]))); // several, from a view
        _typeFilter.Set(tiles, shown.Count > 1 ? BoardFilter.Several : shown.FirstOrDefault() ?? "");
        if (_typeList is not null || _typesLoading || !_host.IsConfigured) return;
        _typesLoading = true;
        _ = Task.Run(async () =>
        {
            try
            {
                var loaded = await _host.BoardTypesAsync(CancellationToken.None);
                App.RunOnUi(() => { _typeList = loaded; RenderTypeFilter(_typesFrom); });
            }
            catch (Exception) { /* offline: the types on the board; tried again on the next draw */ }
            finally { _typesLoading = false; }
        });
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
            var asked = DateTimeOffset.UtcNow;
            // Off the UI thread: reading 300 issues (descriptions included) froze the window for half a second a page.
            var list = await Task.Run(() => _host.Jira.SearchAsync(jql, CancellationToken.None, max: 300));
            if (run != _searchRun) return;
            BoardRefresher.Searched(asked); // from now on the board's check asks only what changed
            var same = keepOld && _foundError is null && _aiSearch is null && _drawnBoard is { } drawn;
            _found = list;
            _foundError = null;
            // The poll's search came back with what's drawn (the rows would come out the same): no draw.
            if (same && _drawnBoard == BoardStamp(SearchedIssues()!)) return;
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
        var modelIssues = IconButton("\uE7BA", "AI model problems");
        var run = IconButton("\uE756", "Run a project command");
        run.Click += (_, _) => OpenRunCommand(run);
        var discord = IconButton("\uE7F6", "Join Discord meet");
        discord.Click += (_, _) =>
        {
            if (Uri.TryCreate(_host.Settings.DiscordChannels.FirstOrDefault()?.Url, UriKind.Absolute, out var url))
                OpenDiscordTab(url);
        };
        modelIssues.Click += (_, _) => OpenNotificationsTab();
        var reports = IconButton("\uE9D2", "Reports");
        reports.Click += (_, _) => OpenReportsTab();
        // Pull requests (their button is in the title bar) come from the project folders that are git repos
        // (Settings → Projects).
        void ShowPrs()
        {
            _prButton.Visibility = _host.Settings.GitRepos().Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            SizeTitleDrag();
        }
        ShowPrs();
        Action showPrs = () => App.RunOnUi(ShowPrs);
        Hook(() => _host.SettingsReloaded += showPrs, () => _host.SettingsReloaded -= showPrs);
        // Git (its button is in the title bar): on by default (Settings → Git → Enable Git UI), for the project
        // folders that are git repos.
        void ShowGit()
        {
            var on = _host.Settings.GitUi && _host.Settings.GitRepos().Count > 0;
            _gitButton.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (_gitBadge is not null) _gitBadge.Root.Visibility = _gitButton.Visibility;
            SizeTitleDrag();
            if (!on && _gitTab is not null && _tabs.TabItems.Contains(_gitTab))
            {
                if (ReferenceEquals(_tabs.SelectedItem, _gitTab)) _tabs.SelectedItem = _home;
                _tabs.TabItems.Remove(_gitTab);
            }
        }
        ShowGit();
        Action showGit = () => App.RunOnUi(ShowGit);
        Hook(() => _host.SettingsReloaded += showGit, () => _host.SettingsReloaded -= showGit);
        // Reports exist only once the lead has written the report prompt (Settings \u2192 AI analysis); none by default.
        void ShowReports()
        {
            var ready = Crew.Core.Reports.MonthReports.Problem(_host.Settings.ReportPrompt) is null;
            reports.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
            if (!ready && _reportsTab is not null && _tabs.TabItems.Contains(_reportsTab)) _tabs.TabItems.Remove(_reportsTab);
        }
        ShowReports();
        Action showReports = () => App.RunOnUi(ShowReports);
        Hook(() => _host.SettingsReloaded += showReports, () => _host.SettingsReloaded -= showReports);
        var modelHolder = new Grid { Children = { modelIssues, _badge } };
        Action updateBadge = () => App.RunOnUi(UpdateBadge);
        Hook(() => _host.NotificationsChanged += updateBadge, () => _host.NotificationsChanged -= updateBadge);
        UpdateBadge();
        // Model problems: the warning only shows while there are some.
        void ShowModelIssues() => modelHolder.Visibility = _host.Notifications().Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Action showModelIssues = () => App.RunOnUi(ShowModelIssues);
        Hook(() => _host.NotificationsChanged += showModelIssues, () => _host.NotificationsChanged -= showModelIssues);
        ShowModelIssues();
        var badgeQueued = false; // a poll can keep many notifications: count once for all of them
        Action kept = () => App.RunOnUi(() =>
        {
            if (badgeQueued) return;
            badgeQueued = true;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => { badgeQueued = false; UpdateInboxBadge(); });
        });
        Hook(() => Services.Toasts.Kept += kept, () => Services.Toasts.Kept -= kept);
        try { InboxPage.Backfill(_host); } catch (Exception ex) { Log.Write("inbox backfill: " + ex.Message); }
        UpdateInboxBadge();
        _members.SizeChanged += (_, _) => LayoutGrid(force: false);
        _view.Changed += SetView;
        _statusFilter.Add = ("New filter", () => OpenSettingsTab("StatusFilters")); // Settings → Jira → Status filters, writing a new one
        _statusFilter.Changed += v =>
        {
            if (v == BoardFilter.Status(_host.Settings) || v == BoardFilter.Several) return;
            SaveBoardFilters(x => { x.BoardStatuses = []; x.BoardStatus = v; });
        };
        RenderSortPicker();
        _sortPicker.Changed += v =>
        {
            var sort = v == BoardSort.Updated ? null : v; // the default is kept as none
            if (sort != _host.Settings.BoardSort) SaveBoardFilters(x => x.BoardSort = sort);
        };
        _typeFilter.Changed += v =>
        {
            string[] types = v.Length == 0 ? [] : [v];
            if (v == BoardFilter.Several || BoardFilter.TypesShown(_host.Settings).SequenceEqual(types)) return;
            SaveBoardFilters(x => HomeViews.SetTypes(x, types));
        };
        RenderGroupPicker();
        _groupPicker.Changed += v =>
        {
            if (v != BoardGrouping.Current(_host.Settings)) SaveBoardFilters(x => x.BoardGroupBy = v);
        };
        _views.Changed += id =>
        {
            if (_host.Settings.HomeViews.FirstOrDefault(v => v.Id == id) is { } view) ShowView(view);
        };
        _views.Add = ("New view", () => OpenSettingsTab("NewView")); // Settings → Jira → Views: one that starts with the filters here
        _viewChips.Changed += filters => SaveBoardFilters(x => x.BoardFilters = filters);
        Action viewsSaved = () => App.RunOnUi(ViewsSaved);
        Hook(() => _host.SettingsReloaded += viewsSaved, () => _host.SettingsReloaded -= viewsSaved);
        _refresh.Click += async (_, _) => await RefreshHomeAsync();
        _filter.Changed += _ => { _activityShown = Crew.Core.Activity.ActivityFeed.PageSize; RenderFeed(read: false); };

        var header = new Grid { Padding = new Thickness(24, 16, 24, 8), ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // "Welcome" and your name: from your Microsoft account ("First Last", Settings → Microsoft account), else Jira's; else Crew.
        var title = Text("", "TitleTextBlockStyle");
        void ShowName()
        {
            var jira = _host.Settings.Me()?.DisplayName ?? _host.Settings.MyDisplayName;
            var who = TeamsClock.Instance.MyName ?? (jira is { Length: > 0 } && jira != "You" ? jira : null);
            var name = who is null ? "Crew" : "Welcome " + who; // "Welcome First Last"
            if (title.Text != name) title.Text = name;
        }
        ShowName();
        Action showName = () => App.RunOnUi(ShowName);
        Hook(() => _host.SettingsReloaded += showName, () => _host.SettingsReloaded -= showName);
        Hook(() => TeamsClock.Instance.Changed += showName, () => TeamsClock.Instance.Changed -= showName);
        var statusBox = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _status } };
        var clock = _clockButton = new ClockButton(); // Teams time clock, once set up in Settings → Microsoft account
        clock.Root.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { clock.Root, run, discord, reports, modelHolder, _refresh } }; // Settings is in the title bar
        Grid.SetColumn(statusBox, 1);
        Grid.SetColumn(buttons, 2);
        header.Children.Add(title);
        header.Children.Add(statusBox);
        header.Children.Add(buttons);
        buttons.Children.Insert(buttons.Children.IndexOf(_refresh), UpdateButton());

        var boardHeader = new Grid { ColumnSpacing = 8 };
        boardHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        boardHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // An icon in place of the "Jira Dashboard" title: the board needs no heading, and the filters get the room.
        var boardTitle = new FontIcon
        {
            Glyph = "\uE80A", // tiles: the board
            FontSize = 22,
            Foreground = Theme.B(Theme.Current.AccentText),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(boardTitle, "Jira Dashboard");
        var boardLeft = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, HorizontalAlignment = HorizontalAlignment.Left, Children = { boardTitle, _views.Root } };
        boardHeader.Children.Add(boardLeft);
        var filters = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _typeFilter.Root, _statusFilter.Root, _view.Root, _groupPicker.Root, _sortPicker.Root } };
        Grid.SetColumn(filters, 1);
        boardHeader.Children.Add(filters);
        // The title on one line; when it and the filters don't fit side by side, the filters go under it (squeezed
        // beside them, the title broke into a letter or two per line).
        boardHeader.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        boardHeader.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bool? stacked = null;
        void FitBoardHeader()
        {
            if (boardHeader.ActualWidth <= 0) return;
            var shown = filters.Children.OfType<FrameworkElement>().Where(c => c.Visibility == Visibility.Visible).ToList();
            var natural = shown.Sum(c => c.DesiredSize.Width) + filters.Spacing * Math.Max(0, shown.Count - 1);
            boardLeft.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            var stack = boardLeft.DesiredSize.Width + boardHeader.ColumnSpacing + natural > boardHeader.ActualWidth;
            if (stacked == stack) return;
            stacked = stack;
            Grid.SetRow(filters, stack ? 1 : 0);
            Grid.SetColumn(filters, stack ? 0 : 1);
            Grid.SetColumnSpan(filters, stack ? 2 : 1);
            filters.HorizontalAlignment = stack ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            boardHeader.RowSpacing = stack ? 10 : 0;
        }
        boardHeader.SizeChanged += (_, _) => FitBoardHeader();
        filters.SizeChanged += (_, _) => FitBoardHeader(); // a longer label (a person's name)
        boardLeft.SizeChanged += (_, _) => FitBoardHeader(); // another view's name
        // The space under each column is inside what scrolls: as padding it stayed below the scrolling area, so cards
        // were cut off above a blank band (plain to see over the bottom panel).
        var left = _boardScroll = new ScrollViewer
        {
            Content = new StackPanel { Spacing = 16, Margin = new Thickness(0, 0, 0, 24), Children = { boardHeader, _viewChips.Root, SearchBox(), _foundPanel, _members } },
            Padding = new Thickness(24, 8, 12, 0),
            // See-through but hit: a right-click on the board's empty space (beside a narrow list) opens its menu.
            Background = Theme.B(Theme.Current.Card, 0),
            ContextFlyout = PinMenu(null),
        };


        var feedHeader = ActivityPanel(); // the Activity panel (MainWindow.Activity.cs), also the Activity tab's target

        var rightStack = new StackPanel { Spacing = 16, Margin = new Thickness(0, 0, 0, 24), Children = { _quick.Root, _deadlines.Root, _actions.Root, feedHeader } };
        var rightScroll = new ScrollViewer { Padding = new Thickness(12, 8, 24, 0), Content = rightStack };
        var right = _right;
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var jump = SectionTabs(rightScroll, rightStack, [("\uE710", "New issue", () => (FrameworkElement)_quick.Root), ("\uE787", "Deadlines", () => (FrameworkElement)_deadlines.Root), ("\uE9D5", "Actions", () => (FrameworkElement)_actions.Root),("\uE81C", "Activity", () => feedHeader)], new Thickness(12, 8, 24, 0));
        Grid.SetRow(rightScroll, 1);
        right.Children.Add(jump);
        right.Children.Add(rightScroll);
        _rightNormal = [jump, rightScroll];

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        // 3:2 until its edge is dragged, then the share dragged: a bigger window keeps the proportion.
        var side = new ColumnDefinition { Width = ResizeGrip.Size(HomeSide, new GridLength(2, GridUnitType.Star)) };
        body.ColumnDefinitions.Add(side);
        Grid.SetColumn(right, 1);
        body.Children.Add(left);
        body.Children.Add(right);
        // The side panel's left edge drags it wider or narrower (the shared grip), always leaving the board room.
        var sideGrip = ResizeGrip.RightColumn(body, side, 1, HomeSide, 320, double.PositiveInfinity, 420, "Resize the side panel");
        sideGrip.Margin = new Thickness(-4, 0, 0, 0);
        // The side panel's Diff slides in over Home's right side (the same diff panel as the issue page and Pull Requests).
        _homeDiff = new DiffPanel(body, new Thickness(0));

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(body, 1);
        // The team's presence strip (Teams time clock, maximized) sits directly under the title.
        root.Children.Add(new StackPanel { Children = { header, clock.Strip } });
        root.Children.Add(body);
        return root;
    }

    private void Render(bool board = true)
    {
        using var _ = Crew.App.Services.UiWatch.Doing("home render");
        RenderStatus();
        RenderViewFilter();
        if (board) using (Crew.App.Services.UiWatch.Doing("home board")) RenderBoard();
        RenderFilter();
        using (Crew.App.Services.UiWatch.Doing("home feed")) RenderFeed();
    }

    private void RenderStatus()
    {
        var last = _host.Last;
        if (!_host.IsConfigured) { _status.Text = "Not connected to Jira — open Settings"; return; }
        if (last is null) { _status.Text = "Waiting for the first poll…"; return; }
        _status.Text = last.Ok ? $"Last poll {last.At.ToLocalTime():HH:mm:ss}" : $"Last poll failed at {last.At.ToLocalTime():HH:mm}: {last.Error}";
        _status.Foreground = Theme.B(last.Ok ? Theme.Current.Text2 : Theme.Current.Warning);
    }

    /// <summary>Board rows by issue key, rebuilt on every render.</summary>
    private readonly Dictionary<string, FrameworkElement> _taskViews = new(StringComparer.OrdinalIgnoreCase);

    private ScrollViewer _boardScroll = null!;

    /// <summary>Scrolls the board to the issue and flashes it; opens the issue tab if it isn't on the board.</summary>
    public void RevealTask(string issueKey)
    {
        CancelReveal();
        if (!_taskViews.TryGetValue(issueKey, out var view))
        {
            Log.Write($"reveal {issueKey}: not on the board, opening its tab");
            OpenIssueTab(issueKey);
            return;
        }
        _tabs.SelectedItem = _home;
        // Search results show in place of the board: clear the search to show it.
        if (_findText.Length > 0)
        {
            Log.Write($"reveal {issueKey}: behind the search results, clearing the search");
            _search.Text = "";
            Find("");
            _members.UpdateLayout();
        }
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
            CancelReveal();
            ScrollTo(view);
            Flash(issueKey, view);
        }
        view.LayoutUpdated += Ready;
        _revealWait = (view, Ready);
    }

    /// <summary>A reveal waiting for its row to be laid out (see <see cref="RevealTask"/>).</summary>
    private (FrameworkElement View, EventHandler<object> Ready)? _revealWait;

    /// <summary>Drops a reveal still waiting: a newer reveal or a board redraw replaces it.</summary>
    private void CancelReveal()
    {
        if (_revealWait is { } w) w.View.LayoutUpdated -= w.Ready;
        _revealWait = null;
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

    /// <summary>
    /// A board row for a card: the kept row when its data is the same (put in at once, it costs nothing), else a new
    /// one, built now while the board's first rows are drawn, or held by a row-height skeleton and built a batch at a
    /// time once the board shows (300 new rows at once froze the window). Returns what goes in the card.
    /// </summary>
    private UIElement AddRow(StackPanel panel, TaskRow t)
    {
        var keep = CanKeep(t);
        if (keep || _rowsBuilt < RowsAtOnce)
        {
            if (!keep) _rowsBuilt++;
            return KeptRow(t);
        }
        var hold = Bone(double.NaN, _rowHeight, 6);
        hold.HorizontalAlignment = HorizontalAlignment.Stretch;
        _pendingRows.Enqueue((panel, t, hold));
        return hold;
    }

    private double _rowHeight = 58; // a board row's height, measured from a kept row: what a skeleton row takes

    private bool CanKeep(TaskRow t) => !_rowsThisDraw.Contains(t.Key) && _keptRows.ContainsKey(t.Key);

    private const int RowsAtOnce = 40, RowsPerBatch = 30;
    private readonly Queue<(StackPanel Panel, TaskRow Row, UIElement Hold)> _pendingRows = new();
    private int _rowsBuilt;
    private int _rowsRun; // a newer draw drops the batches still queued

    /// <summary>Builds the held rows a batch at a time, at low priority so clicks and typing go first: each takes its skeleton's place.</summary>
    private void BuildPendingRows()
    {
        if (_pendingRows.Count == 0) return;
        var run = _rowsRun;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var total = _pendingRows.Count;
        void Batch()
        {
            if (run != _rowsRun) return;
            for (var n = 0; n < RowsPerBatch && _pendingRows.TryDequeue(out var r); n++)
            {
                var at = r.Panel.Children.IndexOf(r.Hold);
                if (at < 0) continue;
                var view = KeptRow(r.Row);
                if (_placedIn.TryGetValue(view, out var old) && old != r.Panel) old.Children.Remove(view);
                r.Panel.Children.RemoveAt(at);
                r.Panel.Children.Insert(at, view);
                _placedIn.Remove(r.Hold);
                _placedIn[view] = r.Panel;
            }
            if (_pendingRows.Count > 0) DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Batch);
            else
            {
                CarryFlash(); // its row may have been in a batch
                Log.Write($"timing: board rows, {total} new ones after the first {RowsAtOnce}, in {watch.ElapsedMilliseconds} ms");
            }
        }
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Batch);
    }

    /// <summary>
    /// Board rows kept by issue key: a draw reuses the row of an issue whose row would come out the same, and builds
    /// only new or changed ones (a move builds one row, not the whole board). <see cref="KeptRow"/>.
    /// </summary>
    private readonly Dictionary<string, (TaskRow Row, UIElement View, Border Layer, Border Open)> _keptRows = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _rowsThisDraw = new(StringComparer.OrdinalIgnoreCase);
    private int _rowsKept, _rowsMade;
    private string? _drawnBoard; // BoardStamp of the board last drawn; null for an AI search

    /// <summary>
    /// The panel Crew put each kept board element in (rows, cards). WinUI's Parent is null once that panel has left
    /// the window, yet the element is still its child and adding it elsewhere throws (0x800F1000): <see cref="Sync"/>
    /// takes it out of this one.
    /// </summary>
    private readonly Dictionary<UIElement, Panel> _placedIn = [];

    /// <summary>
    /// Makes the panel's children exactly <paramref name="want"/>, in order, touching only what differs: what is
    /// already in its place stays, a missing element is put in (taken out of the panel it was in), the rest goes.
    /// The board draws through this, so a move changes one row and two counts, not the whole board.
    /// </summary>
    private void Sync(Panel panel, IReadOnlyList<UIElement> want)
    {
        var wanted = new HashSet<UIElement>(want);
        for (var i = panel.Children.Count - 1; i >= 0; i--)
        {
            var c = panel.Children[i];
            if (wanted.Contains(c)) continue;
            panel.Children.RemoveAt(i);
            if (_placedIn.TryGetValue(c, out var p) && p == panel) _placedIn.Remove(c);
        }
        for (var i = 0; i < want.Count; i++)
        {
            var e = want[i];
            if (i < panel.Children.Count && ReferenceEquals(panel.Children[i], e)) continue;
            var at = panel.Children.IndexOf(e);
            if (at >= 0) panel.Children.RemoveAt(at);
            else if (_placedIn.TryGetValue(e, out var old) && old != panel) old.Children.Remove(e);
            if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(e) is Panel holder && holder != panel) holder.Children.Remove(e); // placed by other code
            panel.Children.Insert(i, e);
            _placedIn[e] = panel;
        }
    }

    private static void SetText(TextBlock t, string text) { if (t.Text != text) t.Text = text; }

    /// <summary>The issue's row: the kept one, its texts changed in place when its data changed; a new one only the first time.</summary>
    private UIElement KeptRow(TaskRow t)
    {
        var first = _rowsThisDraw.Add(t.Key); // an issue shown twice in one draw gets a second, unkept row
        if (first && _keptRows.TryGetValue(t.Key, out var k) && k.View is FrameworkElement { Tag: RowParts parts })
        {
            if (!SameRow(k.Row, t))
            {
                UpdateRow(parts, t);
                _keptRows[t.Key] = k = (t, k.View, k.Layer, k.Open);
            }
            _taskViews[t.Key] = (FrameworkElement)k.View;
            _flashLayers[t.Key] = k.Layer;
            _openMarks[t.Key] = k.Open;
            k.Open.Visibility = _panel?.Key == t.Key ? Visibility.Visible : Visibility.Collapsed;
            if (k.View is FrameworkElement { ActualHeight: > 20 and var h }) _rowHeight = h;
            _rowsKept++;
            return k.View;
        }
        var view = TaskView(t);
        if (first) _keptRows[t.Key] = (t, view, _flashLayers[t.Key], _openMarks[t.Key]);
        _rowsMade++;
        return view;
    }

    private static bool SameRow(TaskRow a, TaskRow b) => a with { InStatus = default } == b with { InStatus = default } && a.Meta() == b.Meta();

    /// <summary>A board card (a person, an epic group, a list), kept by id and filled again only where it differs.</summary>
    private sealed class BoardCard
    {
        public required Border Card { get; init; }
        public required StackPanel Panel { get; init; }
        public required Grid Head { get; init; }
        public required TextBlock Title { get; init; }
        public required TextBlock Count { get; init; }
        public UIElement? NoIssues { get; set; }      // "No issues match the filters"
        public UIElement[]? GiveTask { get; set; }    // "Nothing in progress" and its "Give … a task" (a person's card)
        public bool Drawn { get; set; }               // shown in the last draw: the others are let go
        public FontIcon? Fold { get; set; }           // a section's chevron (Section)
        public bool Opens { get; set; }               // a person's card: its header shows only their issues (OpensPerson)
    }

    /// <summary>
    /// A person's card header is a button: a click shows every issue of theirs, of every type and status, by status
    /// and last update first (type All, status All, that person, Group by status, Sort by updated). The name takes the
    /// accent on hover.
    /// </summary>
    private void OpensPerson(BoardCard c, string accountId)
    {
        HeadButton(c, "Show only this person's issues", () => ShowPersonBoard(accountId));
    }

    /// <summary>Makes a card's whole header a button: its title takes the accent on hover.</summary>
    private static void HeadButton(BoardCard c, string name, Action click)
    {
        c.Head.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent); // the gaps take the click too
        Hover(c.Head, () => c.Title.Foreground = Theme.B(Theme.Current.AccentText), () => c.Title.ClearValue(TextBlock.ForegroundProperty));
        c.Head.Tapped += (_, e) =>
        {
            e.Handled = true;
            c.Title.ClearValue(TextBlock.ForegroundProperty);
            click();
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(c.Head, name);
    }

    private void ShowPersonBoard(string accountId) =>
        ShowView(new HomeView { Id = "", People = [accountId], GroupBy = BoardGrouping.Status });

    private readonly Dictionary<string, BoardCard> _boardCards = [];

    private BoardCard KeptCard(string id)
    {
        if (!_boardCards.TryGetValue(id, out var card)) _boardCards[id] = card = NewCard();
        card.Drawn = true;
        return card;
    }

    private static BoardCard NewCard()
    {
        var panel = new StackPanel { Spacing = 6 };
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = Text("", "BodyStrongTextBlockStyle");
        title.Inlines.Clear();
        title.VerticalAlignment = VerticalAlignment.Center;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        head.Children.Add(title);
        var count = Text("", "CaptionTextBlockStyle", Theme.B(Theme.Current.Text3));
        count.Inlines.Clear();
        count.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(count, 1);
        head.Children.Add(count);
        return new BoardCard { Card = Card(panel), Panel = panel, Head = head, Title = title, Count = count };
    }

    private UIElement NoIssues(BoardCard c) =>
        c.NoIssues ??= Text("No issues match the filters", "BodyTextBlockStyle", Theme.B(Theme.Current.Text3));

    /// <summary>A person with nothing in progress: the note and "Give … a task", whose picker opens below it.</summary>
    private UIElement[] GiveTask(BoardCard c, Crew.Core.Settings.TeamMember member)
    {
        if (c.GiveTask is { } kept) return kept;
        var first = PeopleNames.Of(member).Split(' ', '.', '_')[0];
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
        return c.GiveTask = [Text("Nothing in progress", "BodyTextBlockStyle", Theme.B(Theme.Current.Text3)), give, picker];
    }

    /// <summary>A searched board's issues as shown: the search's results with the moves made here, those still matching.</summary>
    private IReadOnlyList<Crew.Core.Jira.JiraIssue>? SearchedIssues() =>
        _found is { } found ? BoardFilter.StillMatching(BoardFilter.WithEdits(found, _edits, DateTimeOffset.UtcNow), _host.Settings) : null;

    /// <summary>The in-progress board's issues as shown: the saved board with the moves made here applied.</summary>
    private IReadOnlyList<Crew.Core.Jira.JiraIssue> InProgressIssues()
    {
        var s = _host.Settings;
        var team = s.Team.Select(m => m.AccountId).ToHashSet();
        return BoardFilter.WithEdits(_host.State.LoadBoard(), _edits, DateTimeOffset.UtcNow)
            .Where(i => !_edits.ContainsKey(i.Key) || BoardPatch.OnInProgressBoard(i, team, s.InProgressStatuses)).ToList();
    }

    /// <summary>What the in-progress board would draw: its rows as text, and the filters and people they're drawn for.</summary>
    private string BoardStamp(IReadOnlyList<Crew.Core.Jira.JiraIssue> all)
    {
        var s = _host.Settings;
        var rows = BoardView.Rows(all, s, DateTimeOffset.UtcNow, PeopleNames.Of).Select(r => $"{r with { InStatus = default }}|{r.Meta()}");
        return string.Join("\n", rows.Prepend(System.Text.Json.JsonSerializer.Serialize(new
        {
            s.BoardMineOnly, s.BoardUnassigned, s.BoardMember, s.BoardGroup, s.BoardType, s.BoardLayout, s.BoardGroupBy, s.BoardSort,
            s.BoardTypes, s.BoardStatuses, s.BoardPeople, s.BoardFilters, Day = DateTime.Today, // a new day: other issues are overdue
            Status = BoardFilter.Status(s), Searched = BoardFilter.NeedsSearch(s),
            Team = s.Team.Select(m => m.AccountId + PeopleNames.Of(m)),
            Assignees = all.Select(i => i.Key + ":" + i.Assignee?.AccountId),
        })));
    }

    private void RenderBoard()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        // Rows not shown in the last two draws are let go, so the kept set doesn't grow with every issue ever shown.
        if (_keptRows.Count > 2 * _rowsThisDraw.Count + 100)
            foreach (var gone in _keptRows.Keys.Where(k => !_rowsThisDraw.Contains(k)).ToList())
            {
                _placedIn.Remove(_keptRows[gone].View);
                _keptRows.Remove(gone);
            }
        _rowsThisDraw.Clear();
        _rowsKept = _rowsMade = 0;
        _drawnBoard = null;
        DrawBoard();
        if (_rowsKept + _rowsMade > 0)
            Log.Write($"timing: board draw, {_rowsMade} rows built, {_rowsKept} kept, in {watch.ElapsedMilliseconds} ms");
    }

    /// <summary>
    /// Works out what the board shows and changes only what differs from what's on screen (<see cref="Sync"/>):
    /// cards and rows are kept by id, so a move changes one row and the counts, and nothing is emptied and refilled.
    /// </summary>
    private void DrawBoard()
    {
        _rowsRun++;
        _pendingRows.Clear();
        _rowsBuilt = 0;
        CancelReveal(); // its row may move
        _taskViews.Clear();
        _flashLayers.Clear();
        ShowFoundOrBoard();
        foreach (var c in _boardCards.Values) c.Drawn = false;
        try { DrawBoardParts(); }
        finally
        {
            // Cards not shown this time are let go (a person who left the team, an epic with no issues left).
            foreach (var gone in _boardCards.Where(c => !c.Value.Drawn).Select(c => c.Key).ToList())
            {
                _placedIn.Remove(_boardCards[gone].Card);
                _boardCards.Remove(gone);
            }
        }
    }

    private void DrawBoardParts()
    {
        if (_aiSearch is { } aiSearch) { RenderAiSearch(aiSearch); CarryFlash(); return; }
        var s = _host.Settings;
        if (!s.BoardMineOnly && !BoardFilter.Unassigned(s) && s.Team.Count == 0)
        {
            RenderTypeFilter([]);
            Sync(_members, [Card(Text("No team yet. Open Settings → Jira → Team → Load team."))]);
            return;
        }
        IReadOnlyList<Crew.Core.Jira.JiraIssue>? all;
        if (BoardFilter.NeedsSearch(s))
        {
            if (_foundJql != BoardFilter.Jql(s)) _ = SearchBoardAsync(keepOld: false); // filters changed: clears _found first
            // Moves made here show at once; then results that no longer match go (Jira's index can lag a move).
            all = SearchedIssues();
            if (all is not null && _foundError is null) _drawnBoard = BoardStamp(all);
        }
        else
        {
            // The in-progress snapshot: an issue just moved out of the in-progress statuses leaves it now, not at the next poll.
            all = InProgressIssues();
            _drawnBoard = BoardStamp(all);
        }
        if (all is not null) all = BoardFilter.Live(all); // a retired type's old issues ("Disable") aren't shown
        RenderTypeFilter(all ?? []);
        if (all is not null)
        {
            _drawnIssues = new(StringComparer.OrdinalIgnoreCase);
            foreach (var i in all) _drawnIssues.TryAdd(i.Key, i);
        }
        if (all is null)
        {
            Sync(_members, [_boardSkeleton ??= Card(SkeletonLines(4))]);
            return;
        }
        var top = new List<UIElement>();
        if (_foundError is not null && BoardFilter.NeedsSearch(s))
            top.Add(Text(_foundError, "CaptionTextBlockStyle", Theme.B(Theme.Current.Critical)));
        // Pinned issues: in a card at the top whatever the filters, and out of their usual cards while pinned.
        _ = LoadPinsAsync(BoardPins.Missing(s.PinnedIssues, all, _pinnedHeld));
        var (pinned, others) = BoardPins.Split(all, s.PinnedIssues, _pinnedHeld);
        all = others;
        if (pinned.Count > 0)
            top.Add(Section("pinned", "Pinned", pinned.Count, panel =>
                BoardView.Rows(pinned, s, DateTimeOffset.UtcNow, PeopleNames.Of).Select(t => AddRow(panel, t))));
        // Watched issues next, as rows of their own: they stay in their usual cards too.
        var watched = BoardWatches.Open(BoardFilter.WithEdits(_watched ?? [], _edits, DateTimeOffset.UtcNow));
        if (WatchingCard(watched) is { } watching) top.Add(watching);
        var typed = BoardFilter.ByView(all, s, DateTimeOffset.Now);
        var listView = s.BoardMineOnly || BoardFilter.Unassigned(s);
        var grouping = BoardGrouping.Current(s);
        if (grouping != BoardGrouping.Users && !listView)
        {
            // Without a card per person, only the shown people's issues (the chosen member, group or whole team).
            var ids = BoardFilter.Shown(s).Select(m => m.AccountId).ToHashSet();
            typed = typed.Where(i => i.Assignee is { } a && ids.Contains(a.AccountId)).ToList();
        }
        // For widgets: the pinned and watched ones show too. Search results in front of the board are told instead of it.
        _boardShows = pinned.Concat(watched).Concat(typed).DistinctBy(i => i.Key).ToList();
        if (_findText.Length == 0) BoardShown(_boardShows);
        if (grouping != BoardGrouping.Users)
        {
            var title = s.BoardMineOnly ? "Assigned to me" : BoardFilter.Unassigned(s) ? "Unassigned" : "All issues";
            RenderGroups(top, grouping switch
            {
                BoardGrouping.Epic => BoardGrouping.ByEpic(typed),
                BoardGrouping.Status => BoardGrouping.ByStatus(typed).Select(g => g with { Key = "status:" + g.Key }).ToList(),
                _ => [new BoardGrouping.Group("", title, typed)],
            });
            return;
        }
        if (listView)
        {
            RenderList(top, s.BoardMineOnly ? "Assigned to me" : "Unassigned", typed);
            return;
        }
        // The live snapshot of who is working; with a type or another filter on, no rows doesn't mean no work.
        var working = !BoardFilter.NeedsSearch(s) && BoardFilter.TypesShown(s).Count == 0 && s.BoardFilters.Set().Count == 0;
        var rows = BoardView.Build(typed, s, DateTimeOffset.UtcNow, PeopleNames.Of);
        if (BoardFilter.SomeOfTheTeam(s))
        {
            var shown = BoardFilter.Shown(s).Select(m => m.AccountId).ToHashSet();
            var only = rows.Where(r => shown.Contains(r.Member.AccountId)).ToList();
            if (only.Count > 0) rows = only;
        }
        var cards = new List<(UIElement Card, int Weight)>();
        foreach (var row in rows)
        {
            var c = KeptCard("person:" + row.Member.AccountId);
            if (!c.Opens) { c.Opens = true; OpensPerson(c, row.Member.AccountId); }
            SetText(c.Title, PeopleNames.Of(row.Member));
            SetText(c.Count, row.Tasks.Count.ToString(System.Globalization.CultureInfo.CurrentCulture));
            var want = new List<UIElement> { c.Head };
            if (row.Tasks.Count == 0) want.AddRange(working ? GiveTask(c, row.Member) : [NoIssues(c)]);
            foreach (var t in row.Tasks) want.Add(AddRow(c.Panel, t));
            Sync(c.Panel, want);
            cards.Add((c.Card, row.Tasks.Count + 2));
        }
        PlaceCards(top, cards);
        CarryFlash();
        BuildPendingRows();
    }

    private UIElement? _boardSkeleton;

    /// <summary>
    /// The board grouped by epic or status, or not at all (Group by): one card per group, every row kept.
    /// </summary>
    private void RenderGroups(List<UIElement> top, IReadOnlyList<BoardGrouping.Group> groups)
    {
        var now = DateTimeOffset.UtcNow;
        if (groups.Count == 0) top.Add(_noGroups ??= Card(Text("No issues match the filters", "BodyTextBlockStyle", Theme.B(Theme.Current.Text3))));
        var cards = new List<(UIElement Card, int Weight)>();
        foreach (var group in groups)
        {
            var c = KeptCard("group:" + group.Key + "|" + group.Title);
            SetText(c.Title, group.Title);
            if (group.Key.Length == 0 && group.Title == BoardGrouping.NoEpic) c.Title.Foreground = Theme.B(Theme.Current.Text3);
            SetText(c.Count, group.Issues.Count.ToString(System.Globalization.CultureInfo.CurrentCulture));
            var want = new List<UIElement> { c.Head };
            if (group.Issues.Count == 0) want.Add(NoIssues(c));
            foreach (var t in BoardView.Rows(group.Issues, _host.Settings, now, PeopleNames.Of)) want.Add(AddRow(c.Panel, t));
            Sync(c.Panel, want);
            cards.Add((c.Card, group.Issues.Count + 2));
        }
        PlaceCards(top, cards);
        CarryFlash();
        BuildPendingRows();
    }

    private UIElement? _noGroups;

    /// <summary>
    /// A board row's right-click menu, in three groups: Pin it to the top of the board and Watch it in Jira (or undo
    /// either); Group by, the grouping button's choices with the current one ticked; Switch view, the board between the list and the grid. Without a
    /// <paramref name="key"/>, the board's own menu (a right-click on its empty space): Group by and Switch view. Both end
    /// with Refresh, the header's Refresh now.
    /// </summary>
    private MenuFlyout PinMenu(string? key)
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            var s = _host.Settings;
            if (key is not null)
            {
                var pinned = BoardPins.Has(s.PinnedIssues, key);
                menu.Items.Add(MenuItem(pinned ? "Unpin" : "Pin", pinned ? "\uE77A" : "\uE718", () => TogglePin(key)));
                var watched = IsWatched(key);
                // An eye, crossed out to stop; off until it's read from Jira (it can't say which of the two yet).
                menu.Items.Add(MenuItem(watched ? "Unwatch" : "Watch", watched ? "\uED1A" : "\uE7B3", async () => await ToggleWatchAsync(key),
                    enabled: _watched is not null));
                menu.Items.Add(new MenuFlyoutSeparator());
            }
            menu.Items.Add(new MenuFlyoutItem { Text = "Group by", IsEnabled = false });
            var current = BoardGrouping.Current(s);
            foreach (var (tag, label) in BoardGrouping.All)
            {
                var group = new RadioMenuFlyoutItem { Text = label, GroupName = "board-grouping", IsChecked = tag == current, Icon = new FontIcon { Glyph = GroupGlyph(tag) } };
                group.Click += (_, _) => SetGrouping(tag);
                menu.Items.Add(group);
            }

            menu.Items.Add(new MenuFlyoutSeparator());
            var grid = string.Equals(s.BoardLayout, "grid", StringComparison.OrdinalIgnoreCase);
            menu.Items.Add(MenuItem("Switch view", grid ? "\uE8FD" : "\uF0E2", () =>
            {
                Log.Write($"board: view {(grid ? "list" : "grid")} from {(key is null ? "the board's" : "a row's")} menu");
                SaveBoardFilters(x => x.BoardLayout = grid ? "list" : "grid");
            }, grid ? "to list" : "to grid"));

            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(RefreshMenuItem(_refresh, () =>
            {
                Log.Write($"board: refresh from {(key is null ? "the board's" : "a row's")} menu");
                return RefreshHomeAsync();
            }));
        };
        return menu;
    }

    /// <summary>
    /// Home's Refresh, the header's button and the board's menu alike: Jira read now, with the lists kept from it
    /// (statuses, priorities, parent issues), the deadlines and the watched issues. One at a time: the button is off
    /// while it runs, and the menu's item with it.
    /// </summary>
    private async Task RefreshHomeAsync()
    {
        if (!_refresh.IsEnabled) return;
        _refresh.IsEnabled = false;
        _host.ForgetLists();
        _statusList = null;
        _typeList = null;
        _ = _deadlines.ReloadAsync();
        _ = LoadWatchedAsync(force: true);
        try
        {
            await App.RefreshNowAsync();
            if (BoardFilter.NeedsSearch(_host.Settings)) await SearchBoardAsync(keepOld: true);
        }
        finally { _refresh.IsEnabled = true; Render(); }
    }

    /// <summary>The row menu's Group by: as the grouping button does, and the button shows it.</summary>
    private void SetGrouping(string grouping)
    {
        if (grouping == BoardGrouping.Current(_host.Settings)) return;
        SaveBoardFilters(x => x.BoardGroupBy = grouping);
        RenderGroupPicker();
    }

    /// <summary>Pins the issue to the top of the board, or unpins it: saved at once, its kept row moves (none is built).</summary>
    private void TogglePin(string key)
    {
        if (CopyOf(key) is { } shown) _pinnedHeld[key] = shown;
        void Change(CrewSettings x) => x.PinnedIssues = BoardPins.Toggle(x.PinnedIssues, key);
        Change(_host.Settings);
        var onDisk = _host.SettingsStore.Load();
        Change(onDisk);
        _host.SettingsStore.Save(onDisk);
        if (!BoardPins.Has(_host.Settings.PinnedIssues, key))
        {
            _pinnedHeld.Remove(key);
            _pinsAsked.Remove(key);
        }
        Log.Write($"board: {(BoardPins.Has(_host.Settings.PinnedIssues, key) ? "pinned" : "unpinned")} {key}");
        PlaceBoardSoon();
    }

    /// <summary>
    /// Reads pinned issues the board doesn't hold (another status or person) by key, each once unless
    /// <paramref name="publish"/> (the board check saw them change: every open view of the issue takes Jira's copy).
    /// </summary>
    private async Task LoadPinsAsync(IReadOnlyList<string> keys, bool publish = false)
    {
        var ask = publish ? [.. keys] : keys.Where(_pinsAsked.Add).ToList();
        if (ask.Count == 0 || !_host.IsConfigured) return;
        var found = new List<Crew.Core.Jira.JiraIssue>();
        try { found.AddRange(await _host.Jira.SearchAsync(BoardPins.Jql(ask), CancellationToken.None)); }
        catch (Exception ex) when (ask.Count > 1)
        {
            // One key Jira no longer knows (an issue deleted or moved) fails the whole query: ask one at a time.
            Log.Write("board pins: " + ex.Message);
            foreach (var key in ask)
            {
                try { found.AddRange(await _host.Jira.SearchAsync(BoardPins.Jql([key]), CancellationToken.None)); }
                catch (Exception one) { Log.Write($"board pins: {key}: {one.Message}"); }
            }
        }
        catch (Exception ex) { Log.Write("board pins: " + ex.Message); return; }
        foreach (var i in found)
        {
            if (BoardPins.Has(_host.Settings.PinnedIssues, i.Key)) _pinnedHeld[i.Key] = i;
            if (publish) _host.Issues.Publish(IssuePatch.Of(i));
        }
        if (found.Count > 0) PlaceBoardSoon();
    }

    // Grid view: the cards in masonry columns (each card goes to the shortest column).
    private const double GridCardWidth = 440;
    private readonly List<StackPanel> _gridColumns = [];
    private List<(UIElement Card, int Weight)> _gridCards = [];
    private Grid? _grid;

    /// <summary>Puts the board's top (notes) and its cards in: a list, or columns when Settings → General → Board view is Grid.</summary>
    private void PlaceCards(List<UIElement> top, List<(UIElement Card, int Weight)> cards)
    {
        if (!string.Equals(_host.Settings.BoardLayout, "grid", StringComparison.OrdinalIgnoreCase))
        {
            _grid = null;
            _gridColumns.Clear();
            Sync(_members, [.. top, .. cards.Select(c => c.Card)]);
            return;
        }
        _gridCards = cards;
        _grid ??= new Grid { ColumnSpacing = 12 };
        Sync(_members, [.. top, _grid]);
        LayoutGrid(force: true);
    }

    /// <summary>Puts each card in its column (the shortest so far); the columns are made again only when how many fit changes.</summary>
    private void LayoutGrid(bool force)
    {
        if (_grid is null || (!force && _members.Visibility == Visibility.Collapsed)) return; // no width behind the search results
        var width = _members.ActualWidth > 0 ? _members.ActualWidth : 1200;
        var count = Math.Max(1, (int)((width + 12) / (GridCardWidth + 12)));
        if (!force && count == _gridColumns.Count) return;
        if (count != _gridColumns.Count)
        {
            // The old columns let go of their cards first: a card can be in one place only (inserting one still held
            // by a dropped column failed with "No installed components were detected").
            foreach (var old in _gridColumns)
            {
                foreach (var card in old.Children) _placedIn.Remove(card);
                old.Children.Clear();
            }
            _grid.ColumnDefinitions.Clear();
            _gridColumns.Clear();
            for (var i = 0; i < count; i++)
            {
                _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var column = new StackPanel { Spacing = 12 };
                Grid.SetColumn(column, i);
                _gridColumns.Add(column);
            }
            Sync(_grid, [.. _gridColumns]);
        }
        var heights = new int[count];
        var want = _gridColumns.Select(_ => new List<UIElement>()).ToList();
        foreach (var (card, weight) in _gridCards)
        {
            var shortest = Array.IndexOf(heights, heights.Min());
            want[shortest].Add(card);
            heights[shortest] += weight;
        }
        for (var i = 0; i < count; i++) Sync(_gridColumns[i], want[i]);
    }

    /// <summary>One card listing the issues, for views that aren't per person ("Assigned to me", "Unassigned").</summary>
    private void RenderList(List<UIElement> top, string title, IReadOnlyList<Crew.Core.Jira.JiraIssue> issues, IReadOnlyList<string>? highlight = null)
    {
        var c = KeptCard("list:" + title);
        SetText(c.Title, title);
        SetText(c.Count, issues.Count.ToString(System.Globalization.CultureInfo.CurrentCulture));
        var want = new List<UIElement> { c.Head };
        if (issues.Count == 0) want.Add(NoIssues(c));
        foreach (var t in BoardView.Rows(issues, _host.Settings, DateTimeOffset.UtcNow, PeopleNames.Of))
            want.Add(highlight is { Count: > 0 } ? TaskView(t, highlight) : AddRow(c.Panel, t));
        Sync(c.Panel, want);
        top.Add(c.Card);
        Sync(_members, top);
        CarryFlash();
        BuildPendingRows();
    }

    /// <summary>The words an AI search looked for in text: those in its JQL's <c>text ~ "…"</c> and <c>summary ~ "…"</c> clauses.</summary>
    private static IReadOnlyList<string> SearchedWords(string? jql)
    {
        if (string.IsNullOrEmpty(jql)) return [];
        return System.Text.RegularExpressions.Regex
            .Matches(jql, @"\b(?:text|summary)\s*~\s*""((?:[^""\\]|\\.)*)""", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            .SelectMany(m => System.Text.RegularExpressions.Regex.Split(m.Groups[1].Value, @"[^\p{L}\p{N}]+"))
            .Where(w => w.Length >= 2)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Marks every place the words occur in the text block (case ignored), like a find-in-page highlight.</summary>
    private static void HighlightWords(TextBlock block, IReadOnlyList<string> words)
    {
        var text = block.Text;
        var highlighter = new Microsoft.UI.Xaml.Documents.TextHighlighter
        {
            Background = Theme.Soft(Theme.Current.Warning),
            Foreground = Theme.B(Theme.Current.Warning),
        };
        foreach (var word in words)
            for (var at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(word, at + word.Length, StringComparison.OrdinalIgnoreCase))
                highlighter.Ranges.Add(new Microsoft.UI.Xaml.Documents.TextRange { StartIndex = at, Length = word.Length });
        if (highlighter.Ranges.Count > 0) block.TextHighlighters.Add(highlighter);
    }

    /// <param name="copy">A row besides the issue's own (<see cref="CopyRows"/>): reveals and flashes go to its own row.</param>
    private UIElement TaskView(TaskRow t, IReadOnlyList<string>? highlight = null, bool copy = false)
    {
        // Priority, key, then the summary cut to the room left (rows are narrower in the grid view).
        var line1 = new Grid { ColumnSpacing = 8 };
        line1.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line1.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var (glyph, brush) = PriorityGlyph(t.Priority);
        FontIcon? priority = null;
        if (glyph != null)
            line1.Children.Add(priority = new FontIcon { Glyph = glyph, FontSize = 12, Foreground = brush, VerticalAlignment = VerticalAlignment.Center });
        var keyText = new TextBlock { Text = t.Key, FontWeight = FontWeights.SemiBold };
        Grid.SetColumn(keyText, 1);
        line1.Children.Add(keyText);
        var summaryText = new TextBlock { Text = t.Summary, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 700, HorizontalAlignment = HorizontalAlignment.Left };
        if (highlight is { Count: > 0 }) HighlightWords(summaryText, highlight);
        Grid.SetColumn(summaryText, 2);
        line1.Children.Add(summaryText);

        var line2 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var meta = Text("", "CaptionTextBlockStyle", Theme.B(Theme.Current.Text2));
        ShowStatusLine(meta, t.MetaBefore, t.Status, t.MetaAfter());
        line2.Children.Add(meta);
        // Marks the row whose issue is open in the side panel (see MarkOpen).
        var open = new Border
        {
            Background = Theme.Soft(Theme.Current.Accent),
            BorderBrush = Theme.B(Theme.Current.Accent),
            BorderThickness = new Thickness(3, 0, 0, 0),
            CornerRadius = new CornerRadius(4),
            IsHitTestVisible = false,
            Visibility = _panel?.Key == t.Key ? Visibility.Visible : Visibility.Collapsed,
        };
        // The row's parts, so a change to the issue changes them in place (UpdateRow); the handlers read the issue now.
        // The Due column: the due date and how far off, on one line (red late, amber today), right of the row's text.
        var due = new TextBlock { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right, MinWidth = 64, Margin = new Thickness(12, 0, 6, 0) };
        ShowDue(due, t.Due);
        var parts = new RowParts { Row = t, Line1 = line1, Priority = priority, Summary = summaryText, Line2 = line2, Meta = meta, Highlight = highlight, Due = due, Open = open };
        if (t.Stale) line2.Children.Add(parts.Stale = StaleBadge());

        var link = new HyperlinkButton
        {
            Padding = new Thickness(6, 4, 6, 4),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Foreground = Theme.B(Theme.Current.Text1),
            Content = new StackPanel { Spacing = 2, Children = { line1, line2 } },
        };
        link.Click += (_, _) => ShowTaskPanel(parts.Row.Key, new IssuePreview(parts.Row.Summary, parts.Row.Type, parts.Row.Status, parts.Row.InStatus, parts.Row.Priority, Due: parts.Row.Due));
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
        var forward = IconButton("\uEB9D", "Move to the next status");
        forward.VerticalAlignment = VerticalAlignment.Center;
        forward.Click += async (_, _) => await ForwardAsync(parts.Row, forward);
        _host.WarmMoves(t.Key, t.Status);
        // Widgets' card buttons (place "card"): redrawn with the board, see CardButtonsChanged.
        var widgets = new WidgetButtonRow(ButtonPlaces.Card, () => CardPayload(parts.Row), live: false).Root;
        widgets.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(due, 1);
        Grid.SetColumn(widgets, 2);
        Grid.SetColumn(forward, 3);
        Grid.SetColumnSpan(layer, 4);
        Grid.SetColumnSpan(open, 4);
        var row = new Grid { Children = { open, layer, link, due, widgets, forward }, Tag = parts };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ContextFlyout = PinMenu(t.Key); // right-click (or Shift+F10): Pin, Watch, Group by, Switch view
        if (copy) return row;
        _openMarks[t.Key] = open;
        _taskViews[t.Key] = row;
        _flashLayers[t.Key] = layer;
        return row;
    }

    /// <summary>A board row's parts that a change to its issue touches, and the issue as the row shows it now.</summary>
    private sealed class RowParts
    {
        public required TaskRow Row { get; set; }
        public required Grid Line1 { get; init; }
        public FontIcon? Priority { get; set; }
        public required TextBlock Summary { get; init; }
        public required StackPanel Line2 { get; init; }
        public required TextBlock Meta { get; init; }
        public Border? Stale { get; set; }
        public IReadOnlyList<string>? Highlight { get; init; }
        public required TextBlock Due { get; init; }
        public required Border Open { get; init; }
    }

    /// <summary>The Due column's text and colour: "Dec 11 · in 2 days", red "Dec 4 · 5d late", amber "Today"; a dash with none.</summary>
    private static void ShowDue(TextBlock b, DateOnly? due)
    {
        if (due is not { } d)
        {
            SetText(b, "—");
            b.Foreground = Theme.B(Theme.Current.Text3);
            b.FontWeight = FontWeights.Normal;
            return;
        }
        var today = Deadline.Today(DateTimeOffset.Now);
        var tone = Deadline.Tone(d, today);
        SetText(b, Deadline.Board(d, today));
        b.Foreground = Theme.B(Theme.Due(tone));
        b.FontWeight = tone == DueTone.Later ? FontWeights.Normal : FontWeights.SemiBold;
    }

    private Border StaleBadge() => new()
    {
        Background = Theme.Soft(Theme.Current.Warning),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(6, 0, 6, 1),
        Child = Text("stale", "CaptionTextBlockStyle", Theme.B(Theme.Current.Warning)),
    };

    /// <summary>
    /// A row shows its issue's new data in place: the same element, only the parts that changed (priority icon, title,
    /// the status · time · people line, the stale mark). Nothing is built again.
    /// </summary>
    private void UpdateRow(RowParts p, TaskRow t)
    {
        if (p.Row == t) return;
        var (glyph, brush) = PriorityGlyph(t.Priority);
        if (glyph is null)
        {
            if (p.Priority is { } gone) { p.Line1.Children.Remove(gone); p.Priority = null; }
        }
        else if (p.Priority is { } icon)
        {
            if (icon.Glyph != glyph) icon.Glyph = glyph;
            icon.Foreground = brush;
        }
        else p.Line1.Children.Insert(0, p.Priority = new FontIcon { Glyph = glyph, FontSize = 12, Foreground = brush, VerticalAlignment = VerticalAlignment.Center });
        if (p.Row.Summary != t.Summary)
        {
            p.Summary.Text = t.Summary;
            if (p.Highlight is { Count: > 0 } words) HighlightWords(p.Summary, words);
        }
        ShowStatusLine(p.Meta, t.MetaBefore, t.Status, t.MetaAfter());
        if (p.Row.Due != t.Due) ShowDue(p.Due, t.Due);
        if (t.Stale && p.Stale is null) p.Line2.Children.Add(p.Stale = StaleBadge());
        else if (!t.Stale && p.Stale is { } badge) { p.Line2.Children.Remove(badge); p.Stale = null; }
        if (!t.Status.Equals(p.Row.Status, StringComparison.OrdinalIgnoreCase)) _host.WarmMoves(t.Key, t.Status);
        p.Row = t;
    }

    /// <summary>
    /// The row's ">>": every status the task can move to, as status tiles, the same as the issue's Status tile
    /// (MovePicker.MenuAsync: this user's order, else the next step first, then back, then the rest).
    /// Picking one moves it in Jira (the board refreshes). Nothing moves without that second click.
    /// </summary>
    private async Task ForwardAsync(TaskRow t, Button anchor)
    {
        void Say(string message) => new Flyout { Content = Text(message, "BodyTextBlockStyle") }.ShowAt(anchor);
        // Known moves (this issue, or its project, in this status) open the picker at once; they're re-read behind
        // it, and a move Jira no longer allows is retried with fresh ones when it's picked.
        var all = _host.KnownMoves(t.Key, t.Status);
        if (all is null)
        {
            anchor.IsEnabled = false;
            try { all = await _host.MovesAsync(t.Key, t.Status, CancellationToken.None); }
            catch (Exception ex) { anchor.IsEnabled = true; Say("Couldn't read the next statuses: " + ex.Message); return; }
            anchor.IsEnabled = true;
        }
        else _ = _host.MovesAsync(t.Key, t.Status, CancellationToken.None).ContinueWith(_ => { }, TaskScheduler.Default);
        var history = MovePicker.ReadsHistory(t.Key, t.Status);
        if (history) anchor.IsEnabled = false; // reading where it was before ("Back to")
        var menu = await MovePicker.MenuAsync(t.Key, t.Status, all);
        if (history) anchor.IsEnabled = true;
        if (MovePicker.Build(t.Key, t.Status, menu) is not { } pick) { Say(MovePicker.Nowhere(t.Key, t.Status)); return; }
        pick.Changed += async id =>
        {
            anchor.IsEnabled = false;
            try { await _host.TransitionAsync(t.Key, id, CancellationToken.None, all); } // by the move's ID: Jira's every move
            catch (Exception ex) { Say($"Couldn't move {t.Key}: {ex.Message}"); }
            finally { anchor.IsEnabled = true; }
        };
        pick.OpenAt(anchor);
    }

    private static (string? Glyph, Microsoft.UI.Xaml.Media.Brush? Brush) PriorityGlyph(string? p) => p?.ToLowerInvariant() switch
    {
        "highest" or "blocker" or "critical" => ("\uE74A", Theme.B(Theme.Current.Critical)), // up
        "high" or "major" => ("\uE74A", Theme.B(Theme.Current.Warning)),
        "low" or "minor" => ("\uE74B", Theme.B(Theme.Current.Info)), // down
        "lowest" or "trivial" => ("\uE74B", Theme.B(Theme.Current.Text3)),
        "medium" => ("\uE738", Theme.B(Theme.Current.Text2)), // dash
        _ => (null, null),
    };

    private void RenderFilter()
    {
        _filter.Set([(Everyone, "Everyone")], _host.Settings.Team, _filter.Selected);
    }
}

