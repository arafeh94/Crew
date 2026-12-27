using Crew.App.Services;
using Crew.Core.Ai;
using Crew.Core.Settings;
using Crew.Core.Widgets;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Shapes;
using static Crew.App.Views.SettingsKit;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Settings as two panes: a sidebar (search, then the tabs in groups) and one tab at a time on the right, with a footer
/// that counts unsaved changes and holds Reset, Cancel, Apply and Save. Every setting keeps its field, its checks and
/// how it is saved (SaveAsync); this file only lays them out.
/// </summary>
public sealed partial class SettingsPage
{
    private static readonly SavedWidth SectionsWidth = new("settings-sections-width.txt");

    private sealed class Tab
    {
        public required string Key { get; init; }
        public required string Group { get; init; }
        public required string Label { get; init; }
        public required string Description { get; init; }
        public required FrameworkElement Page { get; init; }
        public Button Nav { get; set; } = null!;
        public Border Inner { get; set; } = null!;
        public Ellipse Dot { get; set; } = null!;
        public Ellipse Unsaved { get; set; } = null!;
        public TextBlock Meta { get; set; } = null!;
        public TextBlock GroupHead { get; set; } = null!;
    }

    private readonly List<Tab> _tabList = [];
    private readonly List<SettingRow> _rows = [];
    private Tab? _current;
    /// <summary>The tab last open, shown again when Settings opens.</summary>
    private static string _lastTab = "jira";
    private string _buildTab = "", _buildSection = "";
    private readonly List<Action> _afterLoad = [];

    // The pane on the right and its header.
    private readonly Grid _pageHolder = new();
    private readonly ScrollViewer _content = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Disabled };
    private readonly TextBlock _crumb = new() { FontSize = 12.5 };
    private readonly TextBlock _title = new() { FontSize = 26, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _description = new() { FontSize = 13.5, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _search = new() { PlaceholderText = "Search settings" };
    private readonly TextBlock _unsavedText = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _unsaved = new() { Orientation = Orientation.Horizontal, Spacing = 8, Visibility = Visibility.Collapsed };

    // Unsaved changes: each setting's value as text now and when last saved, and how to put it back.
    private sealed record Tracked(string Tab, Func<string> Get, Func<Action> Keep);
    private readonly List<Tracked> _tracked = [];
    private string[] _baseline = [];
    private Action[] _restore = [];
    private bool _snapshotted;
    private bool _jiraOk;

    // Rows the checks and the deep links point at.
    private SettingRow _siteRow = null!, _projectsRow = null!, _filtersRow = null!, _startupRow = null!, _apiRow = null!;
    private SettingRow? _chatRelayRow;
    private FrameworkElement _people = null!;
    private readonly PullRequestsPage.WrapRow _filterChips = new() { Spacing = 6, LineSpacing = 6 };
    private readonly Grid _groupChips = new();
    private readonly TextBox _peopleFilter = new() { PlaceholderText = "Filter people", Width = 220 };
    private string _groupFilter = "";
    private string _groupsShown = "\0";
    private string _widgetsMeta = "";

    private UIElement Layout()
    {
        var p = Theme.Current;
        var tabs = new (string Key, string Group, string Label, string Description, Func<FrameworkElement> Build)[]
        {
            ("microsoft", "Account", "Microsoft", "Your work Microsoft account, for the Teams Shifts time clock, chats and calendar in the top bar.", MicrosoftTab),
            ("jira", "Account", "Jira", "Jira connection, board options and the people Crew watches.", JiraTab),
            ("phone", "Account", "Phone", "Crew on your Android phone. Optional: Crew works fully without it.", PhoneTab),
            ("relay", "Agentic", "Relay", "Crew's AI runs through Relay: its key, and the models it tries in order.", RelayTab),
            ("models", "Agentic", "Models", "The Relay model each of Crew's AI jobs uses. A job with none picked uses Relay's default.", ModelsTab),
            ("jeff", "Agentic", "Jeff", "The decision model: it hears everything Crew does and acts where a rule says.", JeffTab),
            ("brief", "Reporting", "Daily brief", "A short summary of the team's day, sent every day at a set time.", BriefTab),
            ("report", "Reporting", "Performance report", "How the monthly report scores each member.", ReportTab),
            ("notifications", "Workspace", "Notifications", "Rules read top to bottom; every match applies unless one says Stop here. Right-click a notification to start a rule from it.", NotificationsTab),
            ("widgets", "Workspace", "Widgets", "Small apps in pinned tabs: the agent that builds them, and ready-made ones.", WidgetsTab),
            ("projects", "Workspace", "Projects", "Where your code is, the branches new work starts from, and saved commands.", ProjectsTab),
            ("git", "Workspace", "Git", "The Git tab, and what its actions do.", GitTab),
            ("terminals", "Workspace", "Terminals", "The terminals the tab bar's + offers.", TerminalsTab),
            ("general", "Workspace", "General", "Version, appearance, startup and the local API.", GeneralTab),
        };
        foreach (var t in tabs)
        {
            _buildTab = t.Key;
            _buildSection = "";
            _tabList.Add(new Tab { Key = t.Key, Group = t.Group, Label = t.Label, Description = t.Description, Page = t.Build() });
        }

        // ---- Sidebar: search, then the tabs under their group names.
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_search, "Search settings");
        var hint = new Border
        {
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 0, 5, 1),
            Margin = new Thickness(0, 0, 3, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Child = new TextBlock { Text = "Ctrl F", FontSize = 11, Foreground = Theme.B(p.Text2) },
        };
        _search.TextChanged += (_, _) => hint.Visibility = _search.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible; // Clear takes its place
        _search.TextChanged += (_, _) => ApplySearch();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Escape) { _search.Text = ""; e.Handled = true; }
            else if (e.Key == Windows.System.VirtualKey.Enter) { JumpToFirstMatch(); e.Handled = true; }
        };
        var searchBox = SearchField(_search, hint);
        searchBox.Margin = new Thickness(12, 14, 12, 8);

        var nav = new StackPanel { Spacing = 2, Padding = new Thickness(12, 0, 12, 16) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLandmarkType(nav, Microsoft.UI.Xaml.Automation.Peers.AutomationLandmarkType.Navigation);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(nav, "Settings tabs");
        string? group = null;
        TextBlock head = null!;
        foreach (var t in _tabList)
        {
            if (t.Group != group)
            {
                group = t.Group;
                head = SectionLabel(group);
                head.Margin = new Thickness(10, nav.Children.Count == 0 ? 6 : 14, 0, 4);
                head.FontSize = 11;
                nav.Children.Add(head);
            }
            t.GroupHead = head;
            nav.Children.Add(NavItem(t));
        }
        nav.KeyDown += (_, e) =>
        {
            if (e.Key is not (Windows.System.VirtualKey.Up or Windows.System.VirtualKey.Down)) return;
            var shown = _tabList.Where(x => x.Nav.Visibility == Visibility.Visible).ToList();
            var at = shown.FindIndex(x => x.Nav.FocusState != FocusState.Unfocused);
            if (at < 0) return;
            var next = Math.Clamp(at + (e.Key == Windows.System.VirtualKey.Up ? -1 : 1), 0, shown.Count - 1);
            shown[next].Nav.Focus(FocusState.Keyboard);
            e.Handled = true;
        };
        var navScroll = new ScrollViewer { Content = nav, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var sidebar = new Grid { Background = Theme.B(p.Card), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(0, 0, 1, 0) };
        sidebar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sidebar.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        sidebar.Children.Add(searchBox);
        Grid.SetRow(navScroll, 1);
        sidebar.Children.Add(navScroll);

        // ---- The open tab: breadcrumb, title, one line, then its page.
        _crumb.Foreground = Theme.B(p.Text2);
        _title.Foreground = Theme.B(p.Text1);
        _description.Foreground = Theme.B(p.Text2);
        var column = new StackPanel
        {
            MaxWidth = 940,
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(36, 22, 36, 40),
            Children = { _crumb, _title, _description, _pageHolder },
        };
        _title.Margin = new Thickness(0, 6, 0, 2);
        _pageHolder.Margin = new Thickness(0, 10, 0, 0);
        _content.Content = column;
        // A set width (940, or the window when narrower), not the widest content's: typing a long line in a box
        // or opening another tab doesn't resize the page.
        _content.SizeChanged += (_, e) => column.Width = Math.Min(column.MaxWidth, e.NewSize.Width);
        // N (not while typing) on Notifications: a new rule, as its New rule button.
        _content.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.N || _current?.Key != "notifications" || _rulesEditor is null || _content.XamlRoot is not { } xr) return;
            if (Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(xr) is TextBox or PasswordBox or AutoSuggestBox or RichEditBox or ComboBox) return;
            foreach (var mod in new[] { Windows.System.VirtualKey.Control, Windows.System.VirtualKey.Menu, Windows.System.VirtualKey.Shift })
                if (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(mod).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
            e.Handled = true;
            _rulesEditor.NewRule();
        };

        // ---- Footer: changes save by themselves (a moment after the last one); Close saves what's left and closes.
        var close = CrewButton("\uE711", "Close");
        close.Click += async (_, _) => { await AutoSaveAsync(); CloseRequested?.Invoke(); };
        _unsavedText.Foreground = Theme.B(p.Text3);
        _unsavedText.Text = "Changes save automatically";
        _unsaved.Visibility = Visibility.Visible;
        _unsaved.Children.Add(new FontIcon { Glyph = "\uE73E", FontSize = 12, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center });
        _unsaved.Children.Add(_unsavedText);
        _saveResult.VerticalAlignment = VerticalAlignment.Center;
        var footer = new Grid { ColumnSpacing = 10, Padding = new Thickness(24, 10, 24, 12), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(0, 1, 0, 0), Background = Theme.B(p.Page) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { _unsaved, _saveResult } });
        Grid.SetColumn(close, 1);
        footer.Children.Add(close);

        // ---- Two panes side by side; on a narrow window the sidebar sits above the tab.
        var body = new Grid();
        body.Children.Add(sidebar);
        body.Children.Add(_content);
        // Side by side, the sections' column drags at its right edge (ResizeGrip.LeftColumn, as every list beside its
        // content); stacked, there's no column to drag.
        ColumnDefinition? sections = null;
        var grip = ResizeGrip.LeftColumn(body, () => sections, SectionsWidth, 200, 460, 520, "Resize the sections");
        void Arrange(bool narrow)
        {
            body.ColumnDefinitions.Clear();
            body.RowDefinitions.Clear();
            sections = null;
            grip.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            if (narrow)
            {
                body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(_content, 0);
                Grid.SetRow(_content, 1);
                sidebar.MaxHeight = 230;
                sidebar.BorderThickness = new Thickness(0, 0, 0, 1);
            }
            else
            {
                sections = new ColumnDefinition { Width = ResizeGrip.ColumnWidth(SectionsWidth, 270, 200, 460) };
                body.ColumnDefinitions.Add(sections);
                body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(_content, 1);
                Grid.SetRow(_content, 0);
                sidebar.MaxHeight = double.PositiveInfinity;
                sidebar.BorderThickness = new Thickness(0, 0, 1, 0);
            }
        }
        var narrowNow = false;
        Arrange(false);
        body.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 840;
            if (narrow == narrowNow) return;
            narrowNow = narrow;
            Arrange(narrow);
        };

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(body);
        Grid.SetRow(footer, 1);
        root.Children.Add(footer);

        // Ctrl+S saves now (changes also save by themselves), Ctrl+F searches.
        root.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        var ctrlS = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.S, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        ctrlS.Invoked += async (_, e) => { e.Handled = true; await AutoSaveAsync(); };
        var ctrlF = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.F, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        ctrlF.Invoked += (_, e) => { e.Handled = true; _search.Focus(FocusState.Keyboard); _search.SelectAll(); };
        root.KeyboardAccelerators.Add(ctrlS);
        root.KeyboardAccelerators.Add(ctrlF);

        // The counts, dots and checks follow what's typed, twice a second while Settings is on screen.
        var tick = root.DispatcherQueue.CreateTimer();
        tick.Interval = TimeSpan.FromMilliseconds(500);
        tick.Tick += (_, _) => Refresh();
        root.Loaded += (_, _) => { Refresh(); tick.Start(); };
        root.Unloaded += async (_, _) => { tick.Stop(); await AutoSaveAsync(); }; // leaving Settings keeps what was changed

        Select(_tabList.FirstOrDefault(t => t.Key == _lastTab) ?? _tabList[0]);
        return root;
    }

    // ---------------------------------------------------------------- sidebar

    private Button NavItem(Tab t)
    {
        var p = Theme.Current;
        t.Dot = new Ellipse { Width = 6, Height = 6, Fill = Theme.B(p.Success), Opacity = 0, VerticalAlignment = VerticalAlignment.Center };
        t.Unsaved = new Ellipse { Width = 6, Height = 6, Fill = Theme.B(p.Accent), Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 1, 0, 0) };
        t.Meta = new TextBlock { FontSize = 12, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { Text = t.Label, FontSize = 14, Foreground = Theme.B(p.Text1), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(t.Dot);
        var name = new StackPanel { Orientation = Orientation.Horizontal, Children = { label, t.Unsaved } };
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);
        Grid.SetColumn(t.Meta, 2);
        grid.Children.Add(t.Meta);
        t.Inner = new Border { Padding = new Thickness(10, 7, 10, 7), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Child = grid };
        var b = new Button
        {
            Content = t.Inner,
            Padding = new Thickness(0),
            MinHeight = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(6),
        };
        Style(b, ButtonKind.Text);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, t.Label);
        b.Click += (_, _) => Select(t);
        t.Nav = b;
        return b;
    }

    private void Select(Tab t)
    {
        var p = Theme.Current;
        _current = t;
        _lastTab = t.Key;
        foreach (var x in _tabList)
        {
            var on = ReferenceEquals(x, t);
            x.Inner.Background = on ? Theme.Soft(p.Accent) : Theme.B(p.Page, 0);
            x.Inner.BorderBrush = on ? Theme.B(p.Accent, 0x80) : Theme.B(p.Page, 0);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(x.Nav, on ? "Current page" : "");
        }
        _crumb.Text = $"Settings  ›  {t.Group}  ›  {t.Label}";
        _title.Text = t.Label;
        _description.Text = t.Description;
        if (!_pageHolder.Children.Contains(t.Page))
        {
            _pageHolder.Children.Clear();
            _pageHolder.Children.Add(t.Page);
        }
        _content.ChangeView(null, 0, null, disableAnimation: true);
    }

    /// <summary>Opens a tab by an old section name or a tab key, scrolled to the part asked for.</summary>
    private FrameworkElement? _decisionRow;

    /// <summary>
    /// Settings → Jeff → Decision model: Jeff, always; the row asks only for its API key (Test lists its models,
    /// Guide opens how to get a key). Without a key Jeff isn't set up and nothing is decided.
    /// </summary>
    private UIElement JeffRow()
    {
        var test = CrewButton("\uE73E", "Test");
        test.Click += async (_, _) => await LoadJeffAsync();
        var guide = CrewButton("\uE897", "Guide");
        guide.Click += (_, _) => App.OpenDecisionGuide();
        var stored = _host.Secrets.Get(SecretNames.Jeff) is { Length: > 0 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_jeffKey, "Jeff API key");
        Track(() => _jeffKey.Password, v => _jeffKey.Password = v);
        return _decisionRow = SRow("Decision model: Jeff",
            stored ? "Hears everything Crew does; acts where a decision rule says · key stored, leave empty to keep"
                   : "Paste your Jeff API key (from jeffhub.ai) to turn decisions on",
            _jeffKey, test, guide).Root;
    }

    private void Jump(string label)
    {
        var (key, target) = label.ToLowerInvariant() switch
        {
            "microsoft" or "teams" => ("microsoft", (FrameworkElement?)null),
            "team" or "people" => ("jira", _people),
            "statusfilters" => ("jira", _filtersRow.Root),
            "views" => ("jira", _viewsTitle),
            "newview" => ("jira", null), // NewView brings its own row into view
            "rules" or "notifications" => ("notifications", null),
            "ai" or "relay" => ("relay", null),
            "vision" or "conflict" or "review" or "report" or "git ai" => ("models", null),
            "decision" => ("jeff", _decisionRow), // Auto assign with no decision model: straight to choosing one
            "projects" or "repositories" => ("projects", null),
            "claudetasks" => ("projects", _claudeTasks), // New issue's @claude with the switch off: straight to it
            "general" or "alerts" => ("general", null),
            var k => (k, null),
        };
        if (_tabList.FirstOrDefault(t => t.Key == key) is not { } tab) return;
        Select(tab);
        if (target is not null) BringIntoView(target);
    }

    private void BringIntoView(FrameworkElement target)
    {
        void Go() => target.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            target.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.1, AnimationDesired = false }));
        if (target.IsLoaded) { Go(); return; }
        void Once(object s, RoutedEventArgs e) { target.Loaded -= Once; Go(); }
        target.Loaded += Once;
    }

    // ---------------------------------------------------------------- search

    private void ApplySearch()
    {
        var q = _search.Text.Trim();
        foreach (var r in _rows) r.Highlight(q.Length > 0 && r.Matches(q));
        foreach (var t in _tabList)
        {
            var hits = q.Length == 0 ? 0 : _rows.Count(r => r.Tab == t.Key && r.Matches(q));
            var named = q.Length > 0 && (t.Label.Contains(q, StringComparison.CurrentCultureIgnoreCase) || t.Group.Contains(q, StringComparison.CurrentCultureIgnoreCase));
            t.Nav.Visibility = q.Length == 0 || hits > 0 || named ? Visibility.Visible : Visibility.Collapsed;
        }
        foreach (var head in _tabList.Select(t => t.GroupHead).Distinct())
            head.Visibility = _tabList.Any(t => t.GroupHead == head && t.Nav.Visibility == Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed;
        RefreshMeta();
        // The open tab has nothing for it: show the first one that does.
        if (q.Length > 0 && _current is { } cur && cur.Nav.Visibility != Visibility.Visible
            && _tabList.FirstOrDefault(t => t.Nav.Visibility == Visibility.Visible) is { } first)
            Select(first);
    }

    private void JumpToFirstMatch()
    {
        var q = _search.Text.Trim();
        if (q.Length == 0) return;
        var hit = _rows.Where(r => r.Matches(q)).OrderBy(r => r.Tab == _current?.Key ? 0 : 1).ThenBy(r => _tabList.FindIndex(t => t.Key == r.Tab)).FirstOrDefault();
        if (hit is null) return;
        if (_current?.Key != hit.Tab) Select(_tabList.First(t => t.Key == hit.Tab));
        BringIntoView(hit.Root);
    }

    // ---------------------------------------------------------------- rows

    /// <summary>A setting row on the tab being built, under the current section label (found by search).</summary>
    private SettingRow SRow(string label, string? help, params UIElement[] controls)
    {
        var r = new SettingRow(label, help, controls) { Tab = _buildTab, Section = _buildSection };
        _rows.Add(r);
        return r;
    }

    private TextBlock Label(string section)
    {
        _buildSection = section;
        return SectionLabel(section);
    }

    private static StackPanel Page(params UIElement[] children)
    {
        var p = new StackPanel();
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    private static StackPanel Buttons(params UIElement[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 10, 0, 0) };
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    private void Track(Func<string> get, Func<Action> keep) => _tracked.Add(new Tracked(_buildTab, get, keep));

    /// <summary>A simple value: kept as it was and put back the same way.</summary>
    private void Track<T>(Func<T> get, Action<T> set) =>
        Track(() => FormattableString.Invariant($"{get()}"), () => { var was = get(); return () => set(was); });

    // ---------------------------------------------------------------- tabs

    private FrameworkElement MicrosoftTab()
    {
        var p = Theme.Current;
        var connect = CrewButton("\uE77B", "Connect", primary: true);
        var disconnect = CrewButton("\uE711", "Disconnect");
        var pill = Ok("Connected");
        var account = SRow("Not connected", "Windows keeps the sign-in; Crew never sees your password.", pill, disconnect, connect);
        account.Under(Result(_teamsResult));

        // OneDrive storage: the user's private Crew folder (Files.ReadWrite.AppFolder), allowed once with Allow.
        const string storageHelp = "A private Crew folder in your OneDrive for your settings, notes and files. Only you can see it.";
        var allow = CrewButton("", "Allow");
        var allowed = Ok("Allowed");
        var storage = SRow("OneDrive storage", storageHelp, allowed, allow);
        var storageFor = "";   // the account last checked, so a redraw doesn't ask OneDrive again
        async Task StorageAsync(bool ask)
        {
            var who = _teamsAccount;
            storageFor = who;
            allowed.Visibility = Visibility.Collapsed;
            allow.Visibility = Visibility.Visible;
            storage.Help.Text = who.Length > 0 ? storageHelp : storageHelp + " Connect your Microsoft account first.";
            allow.IsEnabled = false;
            if (who.Length == 0) return;
            var (folder, error) = await Services.TeamsClock.Instance.StorageCheckAsync(ask, CancellationToken.None, who);
            if (who != _teamsAccount) return;   // the account changed meanwhile: its own check shows
            allow.IsEnabled = true;
            var ok = folder is not null;
            allowed.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
            allow.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
            if (ok) storage.Help.Text = $"{storageHelp} Your folder: OneDrive › {folder!.Replace("/", " › ")}";
            if (ask) Toast(storage.Root, ok ? "OneDrive storage allowed" : error ?? "OneDrive storage wasn't allowed", error: !ok);
        }
        allow.Click += async (_, _) => await StorageAsync(ask: true);

        void Show()
        {
            var on = _teamsAccount.Length > 0;
            account.Label.Text = on ? _teamsAccount : "Not connected";
            pill.Visibility = disconnect.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            connect.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            if (_teamsAccount != storageFor || !on) _ = StorageAsync(ask: false);
        }
        connect.Click += async (_, _) => { await TeamsConnectAsync(); Show(); };
        disconnect.Click += async (_, _) =>
        {
            await Services.TeamsClock.Instance.SignOutAsync();
            _teamsAccount = ""; _teamsList = []; _teamsTeam.Set([], "");
            _teamsResult.Text = "Disconnected. Save to turn the clock off.";
            Show();
        };
        _afterLoad.Add(() => { _teamsResult.Text = ""; Show(); });
        Track(() => _teamsAccount, () => () => { });
        Track(() => _teamsTeam.Selected, () =>
        {
            var was = _teamsTeam.Selected;
            return () => _teamsTeam.Set(_teamsList.Select(t => new SearchPicker.Choice(t.Id, t.Name)).ToList(), was);
        });
        var shifts = SRow("Time card team", "Its Shifts schedule holds your time card for clocking in and out from the top bar.", _teamsTeam.Root).Root;
        var chat = TeamsChatSection();
        var page = Page(
            Label("Account"), Group(account.Root),
            Label("Storage"), Group(storage.Root),
            Label("Teams Shifts"), Group(shifts),
            Label("Teams chat"), chat.Group,
            Label("Chat notifications"), ChatNotifySection(),
            Label("Calendar"), CalendarSection());
        page.Loaded += (_, _) => chat.Watch(true);
        page.Unloaded += (_, _) => chat.Watch(false);
        return page;
    }

    /// <summary>
    /// Settings → Microsoft → Teams chat → Delivery, how Crew hears about new messages: Relay, the default (a Crew chat
    /// relay, the built-in one while the address is empty: Graph's notifications as they happen; Test checks it answers
    /// and takes the user's sign-in), Checking (Crew asks Teams every minute; Microsoft's rules discourage it) or Off
    /// (chats are read when opened). The relay's state shows as a pill: Connected, Down, or the quiet "Relay not ready"
    /// beside the choice while the relay waits for a sign-in the organisation hasn't set up yet.
    /// </summary>
    private (Border Group, Action<bool> Watch) TeamsChatSection()
    {
        var p = Theme.Current;
        var up = Ok("Connected");
        var down = Pill("Down", p.Warning, p.WarningText);
        var notReady = Pill("Relay not ready", p.Text3, p.Text2);
        var test = CrewButton("\uE703", "Test");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_chatRelayUrl, "Chat relay address");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(test, "Test the chat relay");
        var relay = _chatRelayRow = SRow("Chat relay", "Messages arrive as they're sent. Leave the address empty for Crew's built-in relay.", up, down, _chatRelayUrl, test);
        var checking = SRow("Checking", "Crew asks Teams every minute, the open chat every 15 s. Microsoft's rules for Teams discourage it: for when there's no relay.");
        var off = SRow("Off", "Crew reads your chats when you open them.");
        var modes = new StackPanel { Children = { relay.Root, checking.Root, off.Root } };

        void ShowDelivery()
        {
            relay.Root.Visibility = _chatDelivery == ChatDelivery.Relay ? Visibility.Visible : Visibility.Collapsed;
            checking.Root.Visibility = _chatDelivery == ChatDelivery.Checking ? Visibility.Visible : Visibility.Collapsed;
            off.Root.Visibility = _chatDelivery == ChatDelivery.Off ? Visibility.Visible : Visibility.Collapsed;
            ShowState();
        }
        void ShowState()
        {
            var chat = TeamsChat.Instance;
            var isRelay = _chatDelivery == ChatDelivery.Relay;
            up.Visibility = chat.RelayState == Crew.Core.Teams.ChatSignalState.Up ? Visibility.Visible : Visibility.Collapsed;
            down.Visibility = chat.RelayState == Crew.Core.Teams.ChatSignalState.Down ? Visibility.Visible : Visibility.Collapsed;
            notReady.Visibility = isRelay && chat.RelayState == Crew.Core.Teams.ChatSignalState.NotReady ? Visibility.Visible : Visibility.Collapsed;
            Hint(down, chat.RelayProblem ?? "The chat relay can't be reached");
            Hint(notReady, chat.RelayProblem ?? "Waiting for your organisation's setup");
        }
        var (delivery, select) = Segmented([(ChatDelivery.Relay, "Relay"), (ChatDelivery.Checking, "Checking"), (ChatDelivery.Off, "Off")], _chatDelivery,
            key => { _chatDelivery = key; ShowDelivery(); });
        var deliveryRow = SRow("Delivery", "How Crew hears about new Teams messages", notReady, delivery);

        test.Click += async (_, _) =>
        {
            test.IsEnabled = false;
            try
            {
                var (ok, message) = await TeamsChat.Instance.TestRelayAsync(_chatRelayUrl.Text);
                Toast(test, message, error: !ok);
            }
            finally { test.IsEnabled = true; }
        };
        _chatRelayUrl.LostFocus += (_, _) => Check();
        _afterLoad.Add(() => { select(_chatDelivery); ShowDelivery(); });
        Track(() => _chatDelivery, v => { _chatDelivery = v; select(v); ShowDelivery(); });
        Track(() => _chatRelayUrl.Text, v => _chatRelayUrl.Text = v);

        // The pill follows the relay while the tab is on screen (its events come on a background thread).
        void Changed() => relay.Root.DispatcherQueue?.TryEnqueue(ShowState);
        void Watch(bool on)
        {
            TeamsChat.Instance.Changed -= Changed;
            if (on)
            {
                TeamsChat.Instance.Changed += Changed;
                ShowState();
            }
        }
        return (Group(deliveryRow.Root, modes), Watch);
    }

    /// <summary>Atlassian's page for API tokens: Create API token there (not the one "with scopes").</summary>
    private const string JiraTokenPage = "https://id.atlassian.com/manage-profile/security/api-tokens";

    /// <summary>Opens Atlassian's API token page: beside the token box in Settings → Jira and in onboarding.</summary>
    private static Button CreateTokenButton()
    {
        var b = CrewButton("\uE8A7", "Create token");
        b.Click += async (_, _) => await OpenInBrowserAsync(new Uri(JiraTokenPage));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, "Create a Jira API token on id.atlassian.com");
        return b;
    }

    /// <summary>
    /// Settings → Jira → Team store: the team's key-value store. Its address and a key from its admin (saved here with
    /// Save; Share hands both to the team through the first Jira project at once), or Create key: a new key Crew shares
    /// through Jira and shows, for the store's admin to register. Teammates' Crews read the shared key with their own
    /// Jira login (AppHost.SyncKvKeyAsync).
    /// </summary>
    private UIElement TeamStoreGroup()
    {
        var p = Theme.Current;
        _kvUrl.Header = null;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_kvUrl, "Team store address");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_kvKey, "Team store key");
        var test = CrewButton("\uE703", "Test");
        test.Click += async (_, _) => await TestKvAsync(test);
        var server = SRow("Server", "Empty uses the address your team shares, else Crew's own", _kvUrl, test);

        var share = CrewButton("\uE72D", "Share");
        Hint(share, "Share through Jira");
        var (typed, shared) = (_host.Secrets.Get(SecretNames.Kv) is { Length: > 0 }, _host.Secrets.Get(SecretNames.KvShared) is { Length: > 0 });
        if (typed || shared) _kvKey.PlaceholderText = typed ? "Stored" : "From Jira";
        var key = SRow("Access key", typed ? "Stored on this PC: leave empty to keep. Share gives it to your team through Jira."
            : shared ? "Your team's key, from Jira. Paste another to use it instead."
            : "Paste the key the store's admin gave you. Share gives it to your team through Jira.", _kvKey, share);
        share.Click += async (_, _) =>
        {
            var k = _kvKey.Password.Trim();
            if (k.Length == 0) { Toast(_kvKey, "Paste the store's key first.", error: true); return; }
            await KvShareAsync(share, _kvKey, () => _host.ShareKvKeyAsync(k, _kvUrl.Text), r => $"Shared with everyone on {r.Project}.");
        };

        // Create key: the new key and the admin's command, shown under the row once made.
        var made = new TextBox { IsReadOnly = true, FontFamily = SettingsKit.Mono, Width = 420 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(made, "New store key");
        var copyKey = ToolButton("\uE8C8", "Copy key");
        copyKey.Click += (_, _) => { CopyText(made.Text); Toast(copyKey, "Key copied"); };
        var command = new TextBlock { Text = Crew.Core.Kv.KvKeyShare.AdminCommand, FontFamily = SettingsKit.Mono, Foreground = Theme.B(p.AccentText), VerticalAlignment = VerticalAlignment.Center };
        var copyCommand = ToolButton("\uE8C8", "Copy command");
        copyCommand.Click += (_, _) => { CopyText(command.Text); Toast(copyCommand, "Command copied"); };
        var shown = new StackPanel
        {
            Spacing = 6,
            Visibility = Visibility.Collapsed,
            Children =
            {
                new TextBlock { Text = "Give this key to the store's admin. They run the command below on its server, then paste the key:", TextWrapping = TextWrapping.Wrap, Foreground = Theme.B(p.Text2), FontSize = 12.5 },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { made, copyKey } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { command, copyCommand } },
            },
        };
        var create = CrewButton("\uE710", "Create key");
        create.Click += async (_, _) =>
        {
            if (_host.Secrets.Get(SecretNames.KvShared) is { Length: > 0 }
                && !await InlineConfirm.AtAsync(create, "Replace the team's key?", "Replace",
                    "Everyone moves to the new key, which works only once the store's admin registers it.", glyph: "\uE72C"))
                return;
            await KvShareAsync(create, create, () => _host.CreateKvKeyAsync(_kvUrl.Text), r =>
            {
                made.Text = r.Key!;
                shown.Visibility = Visibility.Visible;
                return $"New key shared on {r.Project}: give it to the store's admin.";
            });
        };
        var newKey = SRow("No key yet", "Crew makes one, shares it through Jira, and shows it for the store's admin to register", create).Under(shown);

        Track(() => _kvUrl.Text, v => _kvUrl.Text = v);
        Track(() => _kvKey.Password, v => _kvKey.Password = v);
        return Group(server.Root, key.Root, newKey.Root);
    }

    /// <summary>Runs a share (Share, Create key) and says how it went in a toast at <paramref name="anchor"/>.</summary>
    private async Task KvShareAsync(Button button, FrameworkElement anchor, Func<Task<Crew.Core.Kv.KvShareResult>> run, Func<Crew.Core.Kv.KvShareResult, string> ok)
    {
        button.IsEnabled = false;
        try
        {
            var r = await run();
            string text;
            var error = true;
            switch (r.Outcome)
            {
                case Crew.Core.Kv.KvShareOutcome.Ok:
                    text = ok(r);
                    error = false;
                    _kvKey.Password = "";
                    break;
                case Crew.Core.Kv.KvShareOutcome.Public: text = $"{r.Project} can be read without signing in: the key wasn't shared."; break;
                case Crew.Core.Kv.KvShareOutcome.NotAdmin: text = $"Sharing needs admin rights on {r.Project}."; break;
                case Crew.Core.Kv.KvShareOutcome.BadKey: text = "That isn't a store key (okv_ and 43 characters)."; break;
                case Crew.Core.Kv.KvShareOutcome.None: text = "Add a Jira project and Save first."; break;
                default: text = "Couldn't share: " + r.Detail; break;
            }
            Toast(anchor, text, error: error);
        }
        catch (Exception ex)
        {
            Log.Write("kv share: " + ex.Message);
            Toast(anchor, "Couldn't share: " + ex.Message, error: true);
        }
        finally { button.IsEnabled = true; }
    }

    /// <summary>Test: the store at the address on the page (else the one in use) with the key on the page (else the one in use).</summary>
    private async Task TestKvAsync(Button test)
    {
        var inUse = _host.KvInUse;
        var url = string.IsNullOrWhiteSpace(_kvUrl.Text) ? inUse.Url : _kvUrl.Text.Trim().TrimEnd('/');
        if (!(Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps)) { Toast(test, "The address must start with https://", error: true); return; }
        var key = string.IsNullOrWhiteSpace(_kvKey.Password) ? inUse.Key : _kvKey.Password.Trim();
        var kv = _host.KvClientFor(key, url);
        test.IsEnabled = false;
        try
        {
            if (!kv.Configured)
            {
                Toast(test, await kv.HealthyAsync() ? "The store answers. Add a key to use it." : "The store doesn't answer.", error: true);
                return;
            }
            await kv.ListAsync(limit: 1);
            Toast(test, "Connected to the team store.");
        }
        catch (Crew.Core.Kv.KvException ex)
        {
            Toast(test, ex.Status switch
            {
                401 => "The store doesn't know this key yet: ask its admin to register it.",
                403 => "This key has no access to Crew's space.",
                _ => "The store said: " + ex.Message,
            }, error: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Toast(test, "Couldn't reach the store: " + ex.Message, error: true);
        }
        finally { test.IsEnabled = true; }
    }

    private FrameworkElement JiraTab()
    {
        _baseUrl.Header = _email.Header = _token.Header = null;
        _baseUrl.Width = _email.Width = 340;
        _token.Width = 230;
        var test = CrewButton("\uE703", "Test");
        test.Click += async (_, _) => _jiraOk = await TestJiraAsync();
        var open = CreateTokenButton();
        var stored = _host.Secrets.Get(SecretNames.Jira) != null;
        var keys = new ChipList(_projects, "Add key", upper: true, width: 260);
        _siteRow = SRow("Jira site", null, _baseUrl);
        _projectsRow = SRow("Projects", "Issues from these keys appear on the board", keys.Root, test).Under(Result(_jiraResult));
        var connection = Group(
            _siteRow.Root,
            SRow("Email", null, _email).Root,
            SRow("API token", stored ? "Stored — leave empty to keep. Create token makes a new one: set its expiry to the latest date (a year), or Crew stops reading Jira when it runs out." : "Create token opens your Atlassian account: set its expiry to the latest date (a year), then paste it here.", _token, open).Root,
            _projectsRow.Root);
        _afterLoad.Add(() => { if (stored) _token.PlaceholderText = "••••••••"; });

        _staleDays.Header = null;
        _staleDays.Width = 130;
        var filtersBlock = StatusFiltersBlock(); // the chips (Add filter last), the AI box and the editors
        _filtersRow = SRow("Status filters", "Each adds a tile to the board's status filter. Click one to change it.").Under(filtersBlock);
        var views = ViewsSection();
        var board = Group(
            SRow("Mark issues stale after", "Days past the due date", _staleDays).Root, _filtersRow.Root);

        // People: load, filter by name or group, then the table.
        var load = CrewButton("\uE716", "Load team");
        load.Click += async (_, _) => await LoadTeamAsync();
        _peopleFilter.TextChanged += (_, _) => FilterPeople();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_peopleFilter, "Filter people");
        var toolbar = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 12, 0, 8) };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.Children.Add(load);
        Grid.SetColumn(_peopleFilter, 1);
        toolbar.Children.Add(_peopleFilter);
        _groupChips.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(_groupChips, 2);
        toolbar.Children.Add(_groupChips);
        var head = TeamGrid(ColumnHead("Watch"), new Border(), ColumnHead("Short name"), new Border(), ColumnHead("Group"));
        head.Padding = new Thickness(18, 10, 18, 8);
        var table = GroupCard(new StackPanel { Children = { head, _teamRows } });
        _teamRows.Spacing = 0;
        _buildSection = "People & groups";
        var peopleTitle = SectionTitle("People & groups", "Tick the Jira users to watch. Short names are used in toasts; groups filter the board.");
        _people = peopleTitle;
        _rows.Add(new SettingRow("People", "Load team, watch, short names, groups") { Tab = _buildTab, Section = "People & groups" });

        Track(() => _baseUrl.Text, v => _baseUrl.Text = v);
        Track(() => _email.Text, v => _email.Text = v);
        Track(() => _token.Password, v => _token.Password = v);
        Track(() => _projects.Text, v => _projects.Text = v);
        Track(() => _staleDays.Value, v => _staleDays.Value = v);
        Track(() => System.Text.Json.JsonSerializer.Serialize(FiltersNow()), () =>
        {
            var was = FiltersNow();
            return () => { ClearFilters(); foreach (var f in was) AddFilterRow(f); };
        });
        Track(() => System.Text.Json.JsonSerializer.Serialize(TeamNow()), () =>
        {
            var was = _team.Select(t => (t.AccountId, t.JiraName, Name: t.Name.Text, On: t.Check.IsChecked == true, Group: GroupOf(t.Group))).ToList();
            return () =>
            {
                _team.Clear();
                _teamRows.Children.Clear();
                foreach (var m in was) AddTeamRow(m.AccountId, m.JiraName, m.Name, m.On, m.Group);
                FilterPeople();
            };
        });

        // Check Jira every: a slider that stops on friendly steps (as Difficulty does), saved as seconds; another
        // value (an older setting) shows as itself until a step is picked.
        var poll = new StopsPicker("\uE72C", "Check Jira every",
            [new(30, "30s", "30 seconds"), new(60, "1m", "1 minute"), new(120, "2m", "2 minutes"), new(300, "5m", "5 minutes"),
             new(600, "10m", "10 minutes"), new(900, "15m", "15 minutes"), new(1800, "30m", "30 minutes"), new(3600, "1h", "1 hour")],
            s => $"Every {s} seconds");
        poll.Changed += s => _poll.Value = s;
        _afterLoad.Add(() => poll.Set(double.IsNaN(_poll.Value) ? 60 : (int)_poll.Value));
        var checking = Group(
            SRow("Check Jira every", "Minimum 30 seconds", poll.Root).Root,
            SRow("Alert me about my own changes", "Show toasts for edits you made yourself", Switch(_ownChanges, "Alert me about my own changes")).Root);
        Track(() => _poll.Value, v => { _poll.Value = v; poll.Set(double.IsNaN(v) ? 60 : (int)v); });
        Track(() => _ownChanges.IsOn, v => _ownChanges.IsOn = v);

        // Claude tasks live with the coding agent (Projects): here a way to it, not a second switch. The button follows
        // the switch: Enable while it's off, Open once it's on.
        var claudeGo = CrewButton("\uE72A", _claudeTasks.IsOn ? "Open" : "Enable");
        claudeGo.Click += (_, _) => Jump("claudetasks");
        _claudeTasks.Toggled += (_, _) => Relabel(claudeGo, "\uE72A", _claudeTasks.IsOn ? "Open" : "Enable");
        _afterLoad.Add(() => Relabel(claudeGo, "\uE72A", _claudeTasks.IsOn ? "Open" : "Enable"));
        var claude = Group(SRow("Claude tasks",
            "@claude in New issue writes a Jira task for your own watcher, assigned to you. Set up in Projects → Coding agent.",
            claudeGo).Root);

        return Page(
            SectionTitle("Jira configuration", "The site, sign-in and projects Crew reads."),
            Label("Connection"), connection,
            Label("Team store"), TeamStoreGroup(),
            views[0], views[1],
            Label("Board"), board,
            Label("Checking"), checking,
            Label("Claude"), claude,
            peopleTitle, toolbar, Result(_teamResult), table,
            StatusMenuSection());
    }

    private static TextBlock ColumnHead(string text)
    {
        var t = SectionLabel(text);
        t.Margin = new Thickness(0);
        t.FontSize = 11;
        return t;
    }

    /// <summary>The people as they'd be saved: the ticked ones.</summary>
    private List<TeamMember> TeamNow() =>
        _team.Where(t => t.Check.IsChecked == true)
            .Select(t => new TeamMember(t.AccountId, string.IsNullOrWhiteSpace(t.Name.Text) ? t.JiraName : t.Name.Text.Trim(), GroupOf(t.Group)))
            .ToList();

    /// <summary>Shows the people whose name has the filter's words, in the picked group.</summary>
    private void FilterPeople()
    {
        var q = _peopleFilter.Text.Trim();
        foreach (var t in _team)
        {
            var named = q.Length == 0 || t.Name.Text.Contains(q, StringComparison.CurrentCultureIgnoreCase) || t.JiraName.Contains(q, StringComparison.CurrentCultureIgnoreCase);
            var grouped = _groupFilter.Length == 0 || string.Equals(GroupOf(t.Group), _groupFilter, StringComparison.CurrentCultureIgnoreCase);
            t.Root.Visibility = named && grouped ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>All + each group in use, as a segmented choice; rebuilt only when the groups change.</summary>
    private void RefreshGroupChips()
    {
        var groups = _team.Select(t => GroupOf(t.Group)).OfType<string>().Distinct(StringComparer.CurrentCultureIgnoreCase)
            .Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        var key = string.Join("\n", groups);
        if (key == _groupsShown) return;
        _groupsShown = key;
        _groupChips.Children.Clear();
        if (groups.Count == 0) { _groupFilter = ""; FilterPeople(); return; }
        if (_groupFilter.Length > 0 && !groups.Contains(_groupFilter, StringComparer.CurrentCultureIgnoreCase)) _groupFilter = "";
        var options = new List<(string, string)> { ("", "All") };
        options.AddRange(groups.Select(g => (g, g)));
        _groupChips.Children.Add(Segmented(options, _groupFilter, g => { _groupFilter = g; FilterPeople(); }).Root);
        FilterPeople();
    }

    private FrameworkElement RelayTab()
    {
        _relayKey.Header = null;
        _relayKey.Width = 260;
        var test = CrewButton("\uE73E", "Test");
        test.Click += async (_, _) => await TestAiAsync();
        var stored = _host.Secrets.Get(SecretNames.Relay) != null;
        var key = SRow("Relay key", stored ? "From: relay key add crew · stored, leave empty to keep" : "From: relay key add crew", _relayKey, test).Under(Result(_aiResult));
        _afterLoad.Add(() => { if (stored) _relayKey.PlaceholderText = "••••••••"; });
        var fallback = SRow("After the list, fall back to Auto", "Free models, then laptop Ollama", Switch(_fallback, "Fall back to Auto"));
        _chainRows.Spacing = 0;
        var models = GroupCard(new StackPanel { Children = { _chainRows, Divided(fallback.Root) } });
        _buildSection = "Models";
        _rows.Add(new SettingRow("Models", "Add model, the order models are tried in") { Tab = _buildTab, Section = "Models" });
        var reload = CrewButton("\uE72C", "Reload");
        reload.Click += async (_, _) => await LoadModelsAsync();
        var clear = CrewButton("\uE74D", "Clear answers");
        clear.Click += (_, _) =>
        {
            AppHost.Instance.ClearAiCache();
            Toast(clear, "Saved AI answers cleared. The next request asks the AI again.");
        };
        Track(() => _relayKey.Password, v => _relayKey.Password = v);
        Track(() => string.Join("|", _chain.Select(m => m.Id)), () => { var was = _chain.ToList(); return () => { _chain = was.ToList(); RenderChain(); }; });
        Track(() => _fallback.IsOn, v => _fallback.IsOn = v);
        Track(() => _suggestions.IsOn, v => _suggestions.IsOn = v);
        _buildSection = "Suggestions";
        var suggestions = SRow("AI suggested actions", "On an issue, under its description", Switch(_suggestions, "AI suggested actions"));
        return Page(
            Label("Relay"), Group(key.Root),
            Label("Models · tried in order"), models,
            Buttons(_model.Root, reload, clear),
            Label("Suggestions"), Group(suggestions.Root));
    }

    /// <summary>A model per job (Git, Vision, Conflict, Review, Reporting AI); none picked = Relay's default.</summary>
    private FrameworkElement ModelsTab()
    {
        var rows = new List<UIElement>();
        foreach (var (job, title, help) in Jobs)
        {
            Track(() => _jobPicks.GetValueOrDefault(job)?.Id ?? "",
                () => { var was = _jobPicks.GetValueOrDefault(job); return () => { _jobPicks[job] = was; FillModelPickers(); }; });
            var row = SRow(title, help, _jobPickers[job].Root);
            _jobRows[job] = row;
            rows.Add(row.Root);
        }
        var note = Note("Relay default: the models in Settings → Relay, tried in order. A job's own model goes first; if it fails, Relay's order follows.");
        note.Margin = new Thickness(2, 8, 0, 0);
        Track(() => _aiLogDays.Selected, FillAiLogDays);
        return Page(Label("Model for each job"), Group([.. rows]), note,
            Label("AI log"), Group(SRow("Keep the AI log for", "On this PC. Older days are deleted when Crew starts; their token counts stay", _aiLogDays.Root).Root));
    }

    /// <summary>How many days of calls the AI log keeps.</summary>
    private readonly SearchPicker _aiLogDays = new("\uE787", "") { NoSearch = true, Ticks = true, FixedWidth = 200 };

    private void FillAiLogDays(string selected)
    {
        var amounts = new SortedSet<int> { 7, 14, 30, 60, 90, int.Parse(selected, System.Globalization.CultureInfo.InvariantCulture) }; // one set by hand in the settings too
        _aiLogDays.Set([.. amounts.Select(n => new SearchPicker.Choice(n.ToString(System.Globalization.CultureInfo.InvariantCulture), $"{n} days", Note: n == AiLog.DefaultKeepDays ? "Default" : null))], selected);
    }

    /// <summary>Jeff, the decision model: its key, auto assign's group, the context and the decision rules.</summary>
    private FrameworkElement JeffTab()
    {
        Track(() => _decisionProvider, () => { var was = _decisionProvider; return () => { _decisionProvider = was; FillModelPickers(); ShowDecisionSetup(); }; });
        TrackDecisionSetup();
        FillAutoGroups(_s.AutoAssignGroup ?? "");
        _autoGroup.Opening += () => FillAutoGroups(_autoGroup.Selected); // the groups as the team is now, edits included
        Track(() => _autoGroup.Selected, v => FillAutoGroups(v));
        return Page(Label("Decision model"), Group(
            JeffRow(),
            SRow("Auto assign picks from", "Jeff weighs this group's 12 most recently active people; with none chosen, the whole team's", _autoGroup.Root).Root),
            DecisionSetupPanel());
    }

    /// <summary>Auto assign's group picker: Everyone, then each team group with its size; <paramref name="selected"/> chosen.</summary>
    private void FillAutoGroups(string selected)
    {
        var team = TeamNow();
        var choices = new List<SearchPicker.Choice> { new("", "Everyone", null, $"{team.Count} people") };
        foreach (var g in TeamGroups.Names(team))
            choices.Add(new(g, g, null, TeamGroups.Members(team, g).Count is var n && n == 1 ? "1 person" : $"{n} people"));
        // The saved group stays a choice while the team isn't read yet (or it was renamed), so it's never dropped.
        if (selected.Length > 0 && choices.All(c => !c.Tag.Equals(selected, StringComparison.OrdinalIgnoreCase)))
            choices.Add(new(selected, selected, null, "no one in it now: everyone is used"));
        _autoGroup.Set(choices, choices.FirstOrDefault(c => c.Tag.Equals(selected, StringComparison.OrdinalIgnoreCase))?.Tag ?? "");
    }

    private FrameworkElement BriefTab()
    {
        _dailyAt.Header = null;
        Track(() => _daily.IsOn, v => _daily.IsOn = v);
        Track(() => _dailyAt.Time.ToString(), () => { var was = _dailyAt.Time; return () => _dailyAt.Time = was; });
        return Page(Label("Daily team brief"), Group(SRow("Send a daily brief", "Runs every day at the time on the right", _dailyAt, Switch(_daily, "Send a daily brief")).Root));
    }

    private FrameworkElement ReportTab()
    {
        var p = Theme.Current;
        _reportPrompt.Header = null;
        _reportPrompt.FontFamily = Mono;
        _reportPrompt.FontSize = 13;
        _reportPrompt.MinHeight = 220;
        _reportPrompt.MaxHeight = 340;
        ScrollViewer.SetVerticalScrollBarVisibility(_reportPrompt, ScrollBarVisibility.Auto);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_reportPrompt, "Report prompt");
        // A chip per variable: a click puts it where the cursor is.
        var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var (name, what) in ReportPlaceholders)
        {
            var text = "{" + name + "}";
            var chip = new Button { Content = new TextBlock { Text = text, FontFamily = Mono, FontSize = 12.5 }, Padding = new Thickness(8, 2, 8, 3), MinHeight = 0, CornerRadius = new CornerRadius(4) };
            Paint(chip, Theme.Soft(p.Accent), Theme.B(p.Accent, 0x40), Theme.B(p.Accent, 0x55), Theme.B(p.AccentText), Theme.B(p.AccentText), Theme.B(p.Accent, 0x55), Theme.B(p.Accent));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip, $"Insert {text}: {what}");
            chip.Click += (_, _) =>
            {
                var at = Math.Clamp(_reportPrompt.SelectionStart, 0, _reportPrompt.Text.Length);
                _reportPrompt.Text = _reportPrompt.Text.Remove(at, Math.Min(_reportPrompt.SelectionLength, _reportPrompt.Text.Length - at)).Insert(at, text);
                _reportPrompt.Focus(FocusState.Programmatic);
                _reportPrompt.SelectionStart = at + text.Length;
            };
            chips.Children.Add(chip);
        }
        var row = SRow("Report prompt", "Scores each member's finished tasks against their hours for the month. Insert a variable with its chip, or type {.");
        var editor = new StackPanel { Spacing = 8, Padding = new Thickness(18, 0, 18, 16), Children = { chips, _reportPrompt } };
        Track(() => _reportPrompt.Text, v => _reportPrompt.Text = v);
        return Page(Label("Member performance report"), GroupCard(new StackPanel { Children = { row.Root, editor } }));
    }

    private FrameworkElement NotificationsTab()
    {
        _rulesEditor = new RulesEditor(_host, titled: false);
        _rulesEditor.SetAiBar(RulesAiBox());
        var head = new Grid();
        head.Children.Add(Label("Rules"));
        var add = _rulesEditor.NewRuleButton;
        add.HorizontalAlignment = HorizontalAlignment.Right;
        head.Children.Add(add);
        _rows.Add(new SettingRow("Notification rules", "New rule, Write rules, inbox, sort, mute") { Tab = _buildTab, Section = "Rules" });
        return Page(head, _rulesEditor.Root);
    }

    private FrameworkElement WidgetsTab()
    {
        var items = Gallery.List(System.IO.Path.Combine(AppContext.BaseDirectory, "WidgetGallery"));
        var store = WidgetHost.Instance.Store;
        void Count() => _widgetsMeta = items.Count == 0 ? "" : $"{items.Count(i => store.Installed(i) is not null)} / {items.Count}";
        Count();
        Track(() => _widgetBuilderPick, () => { var was = _widgetBuilderPick; return () => { _widgetBuilderPick = was; FillModelPickers(); }; });
        var gallery = GalleryCards.Build(installed: _ => Count(), heading: "Gallery"); // a heading of its own
        _rows.Add(new SettingRow("Your widgets", "Pack, Unpack, share, zip") { Tab = _buildTab, Section = "Your widgets" });
        return Page(
            Label("Widget builder"), Group(SRow("Builder agent", "The agent that builds widgets from the widget launcher", _widgetBuilder.Root).Root),
            Label("Your widgets"),
            Help("Pack saves a widget's files, encrypted, as a .crewwidget to share or keep (not what it saved, such as keys); with a password, only someone who has it can unpack it. Unpack installs one as a new widget."),
            new Border { Height = 10 },
            WidgetPacks.List(),
            new Border { Height = 22 },
            gallery,
            new Border { Height = 8 },
            Help("Install adds a widget as a pinned tab; then it's yours: change it by asking. ✓ Installed shows Reinstall and Remove."));
    }

    private FrameworkElement ProjectsTab()
    {
        var add = CrewButton("\uE8B7", "Add folder");
        add.Click += async (_, _) => await AddProjectAsync();
        var check = CrewButton("\uE73E", "Check");
        check.Click += async (_, _) => await CheckGitAsync();
        _colorRows.Spacing = 0;
        _buildSection = "Project folders";
        _rows.Add(new SettingRow("Project folders", "Add folder, colour, git repo, Open with Claude") { Tab = _buildTab, Section = "Project folders" });
        var folders = Page(Label("Project folders"), GroupCard(_colorRows), Buttons(add, check), Result(_gitResult));
        // The folders are a list now: a change to it (Add, ✕) updates what reads it.
        _projectPaths.RegisterPropertyChangedCallback(TextBox.TextProperty, (_, _) => ProjectsChanged());

        _baseBranches.Header = null;
        var branches = new ChipList(_baseBranches, "Add branch", joiner: "→", width: 300);
        var row = SRow("Base branches for new work", "Create git branch uses the first that exists", branches.Root, DetectBranchesButton()).Under(Result(_branchResult));
        FillEditors();
        var openRow = SRow("Open after branch creation", "Once the branch is created and switched to, opens the project in this app",
            _openAfterApp, Switch(_openAfterBranch, "Open after branch creation"));
        _openAfterApp.IsEnabled = _openAfterBranch.IsOn;
        _openAfterBranch.Toggled += (_, _) => _openAfterApp.IsEnabled = _openAfterBranch.IsOn;
        Track(() => _openAfterBranch.IsOn, v => _openAfterBranch.IsOn = v);
        Track(() => _openAfterApp.SelectedIndex, v => _openAfterApp.SelectedIndex = v);
        _agentProvider.Header = null;
        _agentRunner.Header = null;
        _agentProvider.MinWidth = 200;
        _agentRunner.MinWidth = 0;
        _agentRunner.Width = 220;
        var agent = Group(
            SRow("Agent", "What Open with Claude starts, in a terminal or its own app", _agentProvider).Root,
            SRow("Runner", "What you type to start it, when that isn't just its name: a program, a PowerShell profile command or a launcher (e.g. claude-work)", _agentRunner).Root,
            SRow("Claude tasks", "@claude in New issue writes a task for your own Jira watcher: assigned to you, titled \"@claude …\", with the projects and branches the AI picks", Switch(_claudeTasks, "Claude tasks")).Root);
        _buildSection = "Commands";
        _rows.Add(new SettingRow("Commands", "Run button, merge method, program, project") { Tab = _buildTab, Section = "Commands" });
        var commands = GroupCard(new StackPanel { Padding = new Thickness(18, 14, 18, 14), Children = { _commandRows } });

        Track(() => _projectPaths.Text, v => _projectPaths.Text = v);
        Track(() => System.Text.Json.JsonSerializer.Serialize(_colors.OrderBy(c => c.Key)), () =>
        {
            var was = new Dictionary<string, string>(_colors, StringComparer.OrdinalIgnoreCase);
            return () => { _colors = new(was, StringComparer.OrdinalIgnoreCase); RenderColors(); };
        });
        Track(() => _baseBranches.Text, v => _baseBranches.Text = v);
        Track(() => _agentProvider.SelectedIndex, v => _agentProvider.SelectedIndex = v);
        Track(() => _agentRunner.Text, v => _agentRunner.Text = v);
        Track(() => _claudeTasks.IsOn, v => _claudeTasks.IsOn = v);
        Track(() => System.Text.Json.JsonSerializer.Serialize(CommandsNow()), () =>
        {
            var was = CommandsNow();
            return () =>
            {
                _commands.Clear();
                _commandRows.Children.Clear();
                foreach (var c in was) AddCommandRow(c);
            };
        });

        return Page(
            folders,
            Label("Branches"), Group(row.Root, openRow.Root),
            Label("Coding agent"), agent,
            Label("Commands"),
            Help("Saved commands per project, run from the Run button on the home page. With an agent, the command is its first message; with Terminal or PowerShell it runs in the project folder. Either way it opens in a Terminal tab, which stays when it ends. Turn on Merge (the merge icon) to also offer a command on the merge button of that project's pull requests; it can use {pr}, {title}, {head}, {base}, {repo}, {url} and {issue}."),
            new Border { Height = 10 },
            commands, Buttons(AddCommandButton()));
    }

    /// <summary>The folders changed: the commands' and terminals' folder lists and the folder rows follow.</summary>
    private void ProjectsChanged()
    {
        foreach (var c in _commands) FillProjects(c.Project, c.Project.SelectedItem is ComboBoxItem { Tag: string sel } ? sel : null);
        foreach (var t in _terminalProfiles) FillProjects(t.Folder, t.Folder.SelectedItem is ComboBoxItem { Tag: string sel } ? sel : null, UserFolder);
        RenderColors();
    }

    private FrameworkElement TerminalsTab()
    {
        _buildSection = "Terminals in the tab bar";
        _rows.Add(new SettingRow("Terminals", "Name, command, folder, Crew tools, default, add terminal") { Tab = _buildTab, Section = _buildSection });
        Track(() => System.Text.Json.JsonSerializer.Serialize(TerminalsNow()), () =>
        {
            var was = TerminalsNow();
            return () =>
            {
                _terminalProfiles.Clear();
                _terminalList.Items.Clear();
                foreach (var t in was) AddTerminalRow(t);
            };
        });
        return Page(
            Label("Terminals in the tab bar"),
            GroupCard(new StackPanel { Padding = new Thickness(12, 10, 12, 10), Children = { _terminalHead, _terminalList } }),
            Buttons(AddTerminalButton()),
            new Border { Height = 10 },
            Help("+ opens the default terminal, the arrow beside it lists them all; drag rows to change that order. A command is a program and its arguments (pwsh -NoLogo, cmd, wsl, claude); a PowerShell profile command works too. Inputs like {branch} are asked when the tab opens. Crew tools gives a Claude Code terminal Crew's own tools (open issues and diffs in Crew, Jira, pull requests)."));
    }

    /// <summary>Settings → Git: the Git button on or off, and what deleting a branch does with its copy on origin.</summary>
    private FrameworkElement GitTab()
    {
        Track(() => _gitUi.IsOn, v => _gitUi.IsOn = v);
        Track(() => _gitDelete.Selected, v => _gitDelete.Select(v));
        _gitDelete.Root.Margin = new Thickness(0, 4, 0, 0);
        return Page(
            Label("Git tab"), Group(SRow("Enable Git UI", "The Git button in the title bar: branches, pull, stash, cherry-pick, pull requests, with AI help",
                Switch(_gitUi, "Enable Git UI")).Root),
            Label("Branches"), Group(SRow("When I delete a branch",
                "Whether its copy on origin goes too. The delete dialog's Don't ask again sets this; commits on no other branch always ask.")
                .Under(_gitDelete.Root).Root));
    }

    private FrameworkElement GeneralTab()
    {
        var p = Theme.Current;
        // The first-run steps again, filled with what's set now (unsaved changes on this page are dropped).
        var setup = CrewButton("\uE895", "Run setup");
        setup.Click += (_, _) => { CloseRequested?.Invoke(); App.RunSetup(); };
        var about = AboutRow(setup);

        _theme.Header = null;
        _boardLayout.Header = null;
        var (boardView, selectBoard) = Segmented([("list", "List"), ("grid", "Grid")], "list", key =>
        {
            foreach (var item in _boardLayout.Items.OfType<ComboBoxItem>())
                if ((string)item.Tag == key) _boardLayout.SelectedItem = item;
        });
        _afterLoad.Add(() => selectBoard((_boardLayout.SelectedItem as ComboBoxItem)?.Tag as string ?? "list"));
        var appearance = Group(
            SRow("Theme", "Colours used across the app and the Glance tile", _theme).Root,
            SRow("Board view", "How each person's tickets are laid out", boardView).Root);

        _startupRow = SRow("Start with Windows", "Opens Crew when you sign in to Windows", Switch(_startup, "Start with Windows"));

        _widgetCorner.Header = null;
        _widgetOpacity.Header = null;
        _widgetOpacity.Width = 200;
        _widgetOpacity.MaxWidth = 200;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_widgetOpacity, "Glance tile opacity");
        var percent = new TextBlock { Width = 44, TextAlignment = TextAlignment.Right, Foreground = Theme.B(p.Text1) };
        _widgetOpacity.ValueChanged += (_, e) => percent.Text = $"{e.NewValue:0}%";
        _afterLoad.Add(() => percent.Text = $"{_widgetOpacity.Value:0}%");
        var glance = Group(
            SRow("Position", "Custom keeps the spot you dragged it to", _widgetCorner).Root,
            SRow("Opacity", null, _widgetOpacity, percent).Root);

        _apiPort.Header = null;
        _apiPort.Width = 110;
        _apiPort.SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_apiPort, "Local API port");
        _apiRow = SRow("Local API for other programs", "", _apiPort, Switch(_apiOn, "Local API"));
        ShowApiStatus();
        var extension = CrewButton("\uE896", "Install extension");
        extension.Click += (_, _) => InstallExtension();
        var extRow = SRow("Crew links browser extension", "Opens Jira links in Crew and adds a Crew button to Jira (Edge, Chrome). Needs the Local API.", extension)
            .Under(_extensionResult).Under(_extensionPath);
        _extensionResult.FontSize = 12.5;
        _extensionResult.Foreground = Theme.B(p.Text2);
        _extensionPathText.FontFamily = SettingsKit.Mono;
        _extensionPathText.Foreground = Theme.B(p.AccentText);
        var copyPath = ToolButton("\uE8C8", "Copy folder path");
        copyPath.VerticalAlignment = VerticalAlignment.Center;
        copyPath.Click += (_, _) =>
        {
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(_extensionPathText.Text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            Toast(copyPath, "Folder path copied");
        };
        _extensionPath.Children.Add(_extensionPathText);
        Grid.SetColumn(copyPath, 1);
        _extensionPath.Children.Add(copyPath);
        void ApiSwitch() => extension.IsEnabled = _apiOn.IsOn;
        _apiOn.Toggled += (_, _) => ApiSwitch();
        _afterLoad.Add(ApiSwitch);

        Track(() => _theme.SelectedIndex, v => _theme.SelectedIndex = v);
        Track(() => _boardLayout.SelectedIndex, v => { _boardLayout.SelectedIndex = v; selectBoard((_boardLayout.SelectedItem as ComboBoxItem)?.Tag as string ?? "list"); });
        Track(() => _startup.IsOn, v => _startup.IsOn = v);
        Track(() => _widgetCorner.SelectedIndex, v => _widgetCorner.SelectedIndex = v);
        Track(() => _widgetOpacity.Value, v => _widgetOpacity.Value = v);
        Track(() => _apiOn.IsOn, v => _apiOn.IsOn = v);
        Track(() => _apiPort.Value, v => _apiPort.Value = v);

        return Page(
            Label("About"), Group(about.Root, _startupRow.Root),
            Label("Backup"), Group(ExportRow().Root),
            Label("Appearance"), appearance,
            Label("Glance tile"), glance,
            Label("Local API"), Group(_apiRow.Root, extRow.Root));
    }

    /// <summary>"127.0.0.1 only, no key · ● Running on :4792 · README", the status in green while it runs.</summary>
    private string _apiShown = "";
    private void ShowApiStatus()
    {
        var status = LocalApi.Status;
        if (status == _apiShown) return;
        _apiShown = status;
        var p = Theme.Current;
        var help = _apiRow.Help;
        help.Visibility = Visibility.Visible;
        help.Inlines.Clear();
        help.Inlines.Add(new Run { Text = "127.0.0.1 only, no key · " });
        var running = status.StartsWith("Running", StringComparison.Ordinal);
        var port = running && Uri.TryCreate(status["Running on ".Length..], UriKind.Absolute, out var u) ? ":" + u.Port : "";
        help.Inlines.Add(new Run { Text = running ? "● Running on " + port : status, Foreground = Theme.B(running ? p.SuccessText : p.Text2) });
        help.Inlines.Add(new Run { Text = " · " });
        var link = new Hyperlink { NavigateUri = new Uri("https://github.com/arafeh94/Crew#local-api"), Foreground = Theme.B(p.AccentText) };
        link.Inlines.Add(new Run { Text = "README" });
        help.Inlines.Add(link);
    }

    // ---------------------------------------------------------------- unsaved changes, checks, footer

    private static readonly TimeSpan AutoSaveAfter = TimeSpan.FromMilliseconds(1200);
    private string _pendingChanges = "";
    private DateTimeOffset _pendingSince;
    private bool _autoSaving;

    /// <summary>
    /// Saves what changed, quietly (Settings has no Save button): only when the checks pass — a marked setting is
    /// left until it's fixed — and one save at a time. Failures say so in a toast.
    /// </summary>
    private async Task AutoSaveAsync()
    {
        if (_autoSaving || !_snapshotted || !Changed().Any()) return;
        if (!Check()) return; // the marked rows say what to fix; saved once they're right
        _autoSaving = true;
        try
        {
            if (await SaveAsync(close: false)) Snapshot();
        }
        finally { _autoSaving = false; }
    }

    /// <summary>Takes what's on the page now as the saved state.</summary>
    private void Snapshot()
    {
        _baseline = _tracked.Select(t => t.Get()).ToArray();
        _restore = _tracked.Select(t => t.Keep()).ToArray();
        _snapshotted = true;
    }

    private IEnumerable<int> Changed() =>
        !_snapshotted ? [] : Enumerable.Range(0, _tracked.Count).Where(i => _tracked[i].Get() != _baseline[i]);

    private void Refresh()
    {
        if (_current is null) return;
        var changed = Changed().ToList();
        foreach (var t in _tabList) t.Unsaved.Visibility = Visibility.Collapsed;
        // Auto save: once the changed values have stayed the same for a moment (not mid-typing), save them.
        var pending = string.Join("\u0001", changed.Select(i => i + "=" + _tracked[i].Get()));
        if (pending != _pendingChanges) { _pendingChanges = pending; _pendingSince = DateTimeOffset.UtcNow; }
        else if (changed.Count > 0 && DateTimeOffset.UtcNow - _pendingSince >= AutoSaveAfter) _ = AutoSaveAsync();
        if (_rows.Any(r => r.HasError)) Check();
        RefreshGroupChips();
        ShowApiStatus();
        RefreshMeta();
    }

    /// <summary>Each tab's note on the right of the sidebar and its green dot (or the match count while searching).</summary>
    private void RefreshMeta()
    {
        var q = _search.Text.Trim();
        foreach (var t in _tabList)
        {
            string meta;
            bool good;
            switch (t.Key)
            {
                case "microsoft": meta = _teamsAccount.Length > 0 ? "Connected" : ""; good = _teamsAccount.Length > 0; break;
                case "jira": meta = ""; good = _jiraOk || _host.IsConfigured; break;
                case "relay":
                    meta = _chain.Count == 1 ? "1 model" : $"{_chain.Count} models";
                    var first = _chain.Count > 0 ? AppHost.Instance.State.GetModelState(_chain[0].Id) : null;
                    good = _chain.Count > 0 && !string.IsNullOrEmpty(EnteredRelayKey())
                        && first is not { Disabled: true } && !(first is { Until: { } until } && until > DateTimeOffset.UtcNow);
                    break;
                case "brief": meta = _daily.IsOn ? $"{_dailyAt.Time:hh\\:mm}" : ""; good = _daily.IsOn; break;
                case "notifications": var n = _rulesEditor?.Rules().Count ?? 0; meta = n == 1 ? "1 rule" : $"{n} rules"; good = false; break;
                case "widgets": meta = _widgetsMeta; good = false; break;
                case "projects": meta = ProjectLines().Count.ToString(); good = false; break;
                case "terminals": meta = _terminalProfiles.Count.ToString(); good = false; break;
                default: meta = ""; good = false; break;
            }
            var bad = _rows.Any(r => r.Tab == t.Key && r.HasError);
            if (q.Length > 0)
            {
                var hits = _rows.Count(r => r.Tab == t.Key && r.Matches(q));
                meta = hits > 0 ? hits.ToString() : "";
            }
            if (t.Meta.Text != meta) t.Meta.Text = meta;
            t.Dot.Fill = Theme.B(bad ? Theme.Current.Critical : Theme.Current.Success);
            t.Dot.Opacity = bad || good ? 1 : 0;
        }
    }

    /// <summary>The checks that block saving, shown under their rows; true when all pass.</summary>
    private bool Check()
    {
        _siteRow.SetError(Uri.TryCreate(_baseUrl.Text.Trim(), UriKind.Absolute, out _) ? null : "The Jira site must be a URL, e.g. https://company.atlassian.net.");
        _projectsRow.SetError(SplitList(_projects.Text).Count > 0 ? null : "Add at least one project key.");
        var relayUrl = _chatRelayUrl.Text.Trim();
        _chatRelayRow?.SetError(_chatDelivery == ChatDelivery.Relay && relayUrl.Length > 0 ? Crew.Core.Teams.ChatRelaySignal.UrlError(relayUrl) : null);
        RefreshMeta();
        return !_rows.Any(r => r.HasError);
    }
}
