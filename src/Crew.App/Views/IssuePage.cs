using Crew.App.Services;
using Crew.Core.Board;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.Widgets;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>What a board row already knows about an issue: shown in its page's header before Jira answers.</summary>
public record IssuePreview(string Summary, string? Type, string Status, TimeSpan InStatus, string? Priority, string? Assignee = null, DateOnly? Due = null);

/// <summary>
/// One issue, shown in a tab of the main window: the facts (description, comments, history) and manual actions on
/// the left, with AI summary + health + suggested actions (from the supported list) in a side panel on the right.
/// </summary>
public sealed partial class IssuePage
{
    private readonly AppHost _host = AppHost.Instance;
    private readonly string _key;
    private readonly TextBlock _title = Text("", "SubtitleTextBlockStyle");
    private readonly FontIcon _typeIcon = new() { FontSize = 14, Glyph = Glyphs.Type("task") };
    private readonly StackPanel _ai = new() { Spacing = 10 };
    private readonly StackPanel _suggested = new() { Spacing = 14 };
    private UIElement? _composer;

    /// <summary>
    /// The comment box, made once per page and moved into each redraw of the Comments card, so what is being typed
    /// (and attached) survives a refresh.
    /// </summary>
    private void AddComposer(Panel into)
    {
        _composer ??= ActionControls.Build(new ActionSpec(SupportedActions.Comment, "Post comment", null, "", null, null), _key, null, Done, null, primary: false, bare: true,
            edit: _commentEdit);
        // Out of the previous card first: an element can only be in one place (WinUI's Parent isn't reliable for
        // a card that has already left the page, so the card is remembered here).
        _composerHost?.Children.Remove(_composer);
        into.Children.Add(_composer);
        _composerHost = into;
    }

    private Panel? _composerHost;

    /// <summary>A card's title with one icon button on the right, laid out like the Description card's (same size).</summary>
    /// <param name="before">Put left of the button (widgets' buttons for the card).</param>
    private static (Grid Header, Button Button) CardHeader(string title, string glyph, string name, UIElement? before = null)
    {
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(Text(title, "SubtitleTextBlockStyle"));
        var button = IconButton(glyph, name);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { button } };
        if (before is not null) buttons.Children.Insert(0, before);
        Grid.SetColumn(buttons, 1);
        header.Children.Add(buttons);
        return (header, button);
    }

    /// <summary>Scrolls the comment box into view and puts the cursor in it.</summary>
    private void FocusComposer()
    {
        if (_composer is null || FindTextBox(_composer) is not { } box) return;
        box.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true, VerticalAlignmentRatio = 0.5 });
        box.Focus(FocusState.Programmatic);
        box.Select(box.Text.Length, 0);
    }

    private static TextBox? FindTextBox(DependencyObject root)
    {
        if (root is TextBox t) return t;
        for (var n = 0; n < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root); n++)
            if (FindTextBox(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, n)) is { } found) return found;
        return null;
    }
    private IssueContext? _ctx;
    /// <summary>Done once the issue is here (cached or fresh): what Plan with Claude waits for.</summary>
    private readonly TaskCompletionSource _ctxReady = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly Action _back;

    private readonly bool _panel;
    private readonly IssuePreview? _preview;
    private readonly Action? _openTab;

    /// <param name="panel">
    /// The main window's side panel: a compact header and one column (description, add comment, comments, git,
    /// history), without the AI summary or actions. <paramref name="back"/> closes it; <paramref name="openTab"/>
    /// opens the full issue tab.
    /// </param>
    /// <param name="preview">What the board row already shows, so the header is filled before Jira answers.</param>
    /// <param name="diffPanel">The side panel's host page's diff panel (Home's): Diff opens there, not in a tab.</param>
    internal IssuePage(string key, Action back, bool panel = false, Action? openTab = null, IssuePreview? preview = null, DiffPanel? diffPanel = null)
    {
        _diffPanel = diffPanel;
        _key = key.ToUpperInvariant();
        _commentEdit.Changed += TintEditedComment;
        _back = back;
        _panel = panel;
        _openTab = openTab;
        _preview = preview;
        Root = panel ? PanelLayout() : Layout();
        if (preview is { } p)
        {
            _title.Text = p.Summary;
            _typeIcon.Glyph = Glyphs.Type(p.Type ?? "task");
        }
        _view.Children.Add(Skeleton()); // until the issue is read
        // Filled right after it shows, not during the click that opened it: drawing a remembered issue (comments,
        // people, git) inside the click held the tab switch for a second or two.
        Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()
            .TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _ = LoadAsync(analyze: !panel));

        // Changed anywhere in Crew (this page, the board, another tab) or read from Jira elsewhere: the hub hands the
        // shared fields (title, status, people, priority, epic) and the tiles change in place (Patched). A change
        // those can't carry (a new sub-task) reads the issue again.
        void OnPatched(IssuePatch p) { if (p.Key == _key) App.RunOnUi(() => Patched(p)); }
        void OnReread(string changed) { if (changed == _key) App.RunOnUi(() => _ = LoadAsync(analyze: false)); }
        // Only while on screen (a tab that isn't the one in front is unloaded; Home's panel only while Home is shown)
        // and Crew is in front: every WatchEvery, one small "changed?" call; the issue is read only when it changed.
        // Coming back on screen looks at once.
        var watch = new DispatcherTimer { Interval = WatchEvery };
        watch.Tick += (_, _) => _ = WatchAsync();
        if (Root is FrameworkElement fe)
        {
            fe.Loaded += (_, _) =>
            {
                _host.Issues.Changed -= OnPatched;
                _host.Issues.Changed += OnPatched;
                _host.IssueReread -= OnReread;
                _host.IssueReread += OnReread;
                watch.Start();
                if (_ctx is not null) _ = WatchAsync();
            };
            fe.Unloaded += (_, _) => { _host.Issues.Changed -= OnPatched; _host.IssueReread -= OnReread; watch.Stop(); };
        }
    }

    /// <summary>
    /// Start plan (in the Plan card): the Git tab on the issue's branch, its Ask Claude planning read only (see
    /// <see cref="PlanIssue"/>). With no branch for the issue yet, the branch dialog makes one first (or takes one that
    /// exists). On the issue tab and in the home page's side panel alike. Clicked before the issue has loaded, its label
    /// fades into a spinner and it carries on by itself once the issue is here.
    /// </summary>
    private const string PlanIdle = "START PLAN";

    /// <summary>The Plan buttons on screen (the tab's and the side panel's): their label and their spinning icon.</summary>
    private readonly List<(Button Button, LiquidMorphText Label, Action<bool> Spin)> _planButtons = [];
    private bool _planning;

    private Button PlanButton()
    {
        var plan = CrewButton("", "Plan with Claude", primary: true);
        var (icon, Spin) = SpinningClaudeIcon(); // turns while busy, then eases back upright

        var label = new LiquidMorphText(PlanIdle, Theme.B(Theme.Current.OnAccent).Color);
        plan.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { icon, label },
        };
        plan.HorizontalContentAlignment = HorizontalAlignment.Center;
        plan.HorizontalAlignment = HorizontalAlignment.Stretch;
        plan.Padding = new Thickness(14, 10, 16, 10);
        // The blur never shows outside the button's rounded shape.
        plan.SizeChanged += (_, _) => plan.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, plan.ActualWidth, plan.ActualHeight) };

        var entry = (plan, label, Spin);
        plan.Loaded += (_, _) => { if (!_planButtons.Contains(entry)) _planButtons.Add(entry); };
        plan.Unloaded += (_, _) => _planButtons.Remove(entry);

        plan.Click += async (_, _) =>
        {
            if (_planning) return; // a double click never starts twice; the button keeps its look meanwhile
            if (_ctx is null)
            {
                await PlanBusyAsync([$"READING {_key}", "LOADING DETAILS"], () => _ctxReady.Task);
                if (plan.XamlRoot is null) return; // closed meanwhile
                if (_ctx is null) { WindowHelpers.Toast(plan, "Couldn't load the issue, so there's nothing to plan yet."); return; }
            }
            PlanIssue(plan);
        };
        return plan;
    }

    /// <summary>
    /// Start plan's click: the issue's branch (the one Crew made for it, else the newest unmerged one the Git card found)
    /// straight in the Git tab; no branch yet (or the Git tab off), the branch dialog first, as before.
    /// </summary>
    private void PlanIssue(FrameworkElement anchor)
    {
        var git = _ctx?.Git ?? _drawn?.Git ?? _host.KnownGit(_key);
        if (_host.Settings.GitUi && Crew.Core.Git.IssueWork.Where(Branch(), git, _host.Settings.GitRepos()) is { } at)
        {
            StartPlan(at.Repo, at.Branch);
            return;
        }
        OpenBranchPicker(anchor, plan: true);
    }

    /// <summary>
    /// The Plan buttons show <paramref name="steps"/> in turn (melting from one to the next, each held about a second)
    /// with the icon spinning while <paramref name="work"/> runs, then melt back to "Plan with Claude" whatever happens.
    /// </summary>
    private async Task PlanBusyAsync(IReadOnlyList<string> steps, Func<Task> work)
    {
        _planning = true;
        var live = _planButtons.ToList();
        using var stop = new CancellationTokenSource();
        foreach (var b in live)
        {
            b.Spin(true);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b.Button, "Planning with Claude"); // not every word change
        }
        async Task Cycle()
        {
            try
            {
                for (var k = 0; ; k++)
                {
                    foreach (var b in live) b.Label.Text = steps[k % steps.Count];
                    await Task.Delay(steps.Count == 1 ? Timeout.Infinite : 2000, stop.Token); // 900 ms melt + 1100 ms hold
                }
            }
            catch (OperationCanceledException) { }
        }
        var cycling = Cycle();
        try { await work(); }
        finally
        {
            stop.Cancel();
            await cycling;
            foreach (var b in live) b.Label.Text = PlanIdle;
            _planning = false;
            _ = Restore();
        }

        async Task Restore()
        {
            await Task.WhenAll(live.Select(b => b.Label.WhenSettled()));
            foreach (var b in live)
            {
                b.Spin(false);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b.Button, PlanIdle);
            }
        }
    }

    /// <summary>
    /// Plan with Claude's last part, the button busy meanwhile: the task and its attachments gathered, then the Git tab on
    /// the project and branch, where Ask Claude plans it read only (the plan is its answer). Where the Git tab can't show
    /// the project (Git UI off in Settings → Git, or not a git repo), the coding agent in a terminal as before, and a
    /// toast says why.
    /// </summary>
    private void StartPlan(string project, string branch)
    {
        var s = _host.Settings;
        if (s.GitUi && s.GitRepos().FirstOrDefault(r => string.Equals(r, project, StringComparison.OrdinalIgnoreCase)) is { } repo)
        {
            _ = PlanBusyAsync([$"PREPARING {_key}", "OPENING GIT"], () => PlanInGitAsync(repo, branch));
            return;
        }
        WindowHelpers.Toast(_title, s.GitUi ? $"{FolderName(project)} isn't in the Git tab, so Claude plans in a terminal." : "The Git tab is off (Settings → Git), so Claude plans in a terminal.");
        _ = PlanBusyAsync([$"PREPARING {_key}", $"OPENING {ClaudeLauncher.Label(s.AgentProvider).ToUpperInvariant()}"], () => StartClaudeAsync(project));
    }

    /// <summary>The planning prompt (the terminal's own: the task, then its guidance) asked in the Git tab's Ask Claude.</summary>
    private async Task PlanInGitAsync(string repo, string branch)
    {
        if (_ctx is null) return;
        var issue = _ctx.Issue;
        var local = await DownloadForClaudeAsync(issue);
        var question = ClaudeTask.PlanQuestion(issue, _host.Settings.IssueUrl(_key), local, _host.Settings.ApiEnabled ? _host.Settings.ApiPort : null);
        // Turned off in Settings while the attachments came: nothing opens, and the toast says so.
        if (!App.PlanInGit(repo, branch, question, ClaudeTask.PlanTitle(issue)))
        {
            Failed($"The Git tab can't show {FolderName(repo)} now: check Settings → Git and Projects.");
            return;
        }
        if (_panel) _back(); // a tab opened from the side panel closes it, as Diff does
    }

    /// <summary>
    /// The side panel: the key with Share, open full page and close; the title; the tabs; then the shown tab's
    /// content, one column.
    /// </summary>
    private UIElement PanelLayout()
    {
        var open = IconButton("\uE8A7", "Open full page");
        open.Click += (_, _) => _openTab?.Invoke();
        var close = IconButton("\uE711", "Close");
        close.Click += (_, _) => _back();
        var keyRow = new Grid();
        keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { WidgetRow().Root, ShareButton(), open, close } };
        Grid.SetColumn(buttons, 1);
        keyRow.Children.Add(KeyLabel());
        keyRow.Children.Add(buttons);
        _title.TextWrapping = TextWrapping.Wrap;
        var header = new StackPanel { Spacing = 4, Padding = new Thickness(12, 8, 24, 4), Children = { keyRow, TitleRow(), DueLine() } };
        var viewer = _viewer = new ScrollViewer { Content = _view };
        var tabs = Tabs(viewer, new Thickness(12, 6, 24, 0)).Root;
        var scroll = SoftScroll(viewer, 12, 10, 24, 24);
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(tabs, 1);
        Grid.SetRow(scroll, 2);
        root.Children.Add(header);
        root.Children.Add(tabs);
        root.Children.Add(scroll);
        return root;
    }

    public string Key => _key;

    /// <summary>Reads the issue again and redraws what changed (a tab reopened after a while).</summary>
    public void Refresh() => _ = LoadAsync(analyze: false);
    public UIElement Root { get; }

    /// <summary>Raised when the issue's summary is known (for the tab header).</summary>
    public event Action<string>? TitleChanged;

    /// <summary>
    /// Widgets' buttons for this issue: place "issue" first in the header's button row, "comments" in the Comments
    /// card's header. Both send the issue and which view it is in.
    /// </summary>
    private WidgetButtonRow WidgetRow(string place = ButtonPlaces.Issue) => new(place, () => new IssueClick(
        _ctx is { } c ? WidgetHost.Issue(c.Issue.Key, c.Issue.Summary, c.Issue.Status, c.Issue.Assignee?.DisplayName, c.Issue.Priority, c.Issue.Type) : WidgetHost.IssueOf(_key, _preview),
        _panel ? "panel" : "tab"), spacing: place == ButtonPlaces.Issue && !_panel ? 8 : 4);

    /// <summary>
    /// Share: a menu with the issue's Jira link (clickable anywhere) and its Crew link (opens straight in Crew). Each is
    /// copied as the bare address (chat apps link it; Discord shows a Markdown [url](url) as raw text) and as an HTML
    /// link for apps that paste formatted text.
    /// </summary>
    private Button ShareButton()
    {
        var share = IconButton("\uE72D", "Share");
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        void Item(string glyph, string label, Func<string> url, string copied)
        {
            var item = new MenuFlyoutItem { Text = label, Icon = new FontIcon { Glyph = glyph } };
            item.Click += (_, _) =>
            {
                var link = url();
                var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
                data.SetText(link);
                var safe = System.Net.WebUtility.HtmlEncode(link);
                data.SetHtmlFormat(Windows.ApplicationModel.DataTransfer.HtmlFormatHelper.CreateHtmlFormat($"<a href=\"{safe}\">{safe}</a>"));
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
                WindowHelpers.Toast(share, copied);
            };
            menu.Items.Add(item);
        }
        Item("\uE774", "Copy Jira link", () => _host.Settings.IssueUrl(_key), "Jira link copied");
        Item("\uE71B", "Copy Crew link", () => Crew.Core.Issues.IssueLinks.Crew(_key), "Crew link copied");
        share.Flyout = menu;
        return share;
    }

    /// <summary>
    /// The full page (a tab): back, the key and title with the issue's buttons on the right, the tabs, then the shown
    /// tab's content (Overview in two columns).
    /// </summary>
    private UIElement Layout()
    {
        var open = IconButton("\uE8A7", "Open in Jira");
        open.Click += async (_, _) => await WindowHelpers.OpenInBrowserAsync(new Uri(_host.Settings.IssueUrl(_key)));
        var claude = IconButton(ClaudeIcon(), "Open with Claude");
        claude.Click += async (_, _) => await OpenWithClaudeAsync(claude);
        var branch = IconButton(BranchIcon(), "Create git branch");
        branch.Click += (_, _) => OpenBranchPicker(branch);
        var reanalyze = IconButton("\uE895", "Ask AI again");
        reanalyze.Click += async (_, _) => { _forceExtended = true; await LoadAsync(analyze: true, force: true); };

        var header = new Grid { Padding = new Thickness(24, 16, 24, 8), ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var back = IconButton("\uE72B", "Back to the board");
        back.VerticalAlignment = VerticalAlignment.Center;
        back.Click += (_, _) => _back();
        var keyRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { back, KeyLabel() } };
        _title.TextWrapping = TextWrapping.Wrap;
        var titles = new StackPanel { Spacing = 4, Children = { keyRow, TitleRow(), DueLine() } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Top, Children = { WidgetRow().Root, branch, claude, reanalyze, ShareButton(), open } };
        Grid.SetColumn(buttons, 1);
        header.Children.Add(titles);
        header.Children.Add(buttons);

        // No tabs on the full page: Overview has room for everything (the side panel keeps them).
        var viewer = _viewer = new ScrollViewer { Content = _view };
        var scroll = SoftScroll(viewer, 24, 12, 24, 24);
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(scroll, 1);
        root.Children.Add(header);
        root.Children.Add(scroll);
        _diffPanel = new DiffPanel(root, new Thickness(0)); // Diff opens over the page's right side
        return root;
    }

    /// <summary>The diff side panel: the full page's own, or the host page's (Home) for the side panel; null opens a tab.</summary>
    private DiffPanel? _diffPanel;

    /// <summary>The issue's branches in the diff side panel (a tab when there's no room for one).</summary>
    private void ShowDiff(IReadOnlyList<Crew.Core.Git.GitBranch> branches)
    {
        if (_diffPanel is not { } panel)
        {
            // Opening a tab from a popup or side panel closes it first, as Open in tab does: from the Diff tab's title
            // popup, Diff switched to the tab already showing and left the popup over the diff.
            if (_panel) _back();
            App.OpenDiff(_key, branches);
            return;
        }
        panel.Show("diff:" + _key, close => new DiffPage(_key, branches, openInTab: () => { panel.Close(); App.OpenDiff(_key, branches); }, close));
    }

    /// <summary>
    /// Starts Claude Code on this task in a project folder (Settings → Projects): straight away with one folder,
    /// from a menu with several, or after picking a folder (which is saved) with none.
    /// </summary>
    private async Task OpenWithClaudeAsync(Button anchor)
    {
        if (_ctx is null) { WindowHelpers.Toast(_title, "The issue is still loading. Try again in a moment."); return; }
        var paths = _host.Settings.ProjectPaths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (paths.Count == 0)
        {
            if (await AddProjectAsync() is { } added) StartClaude(added);
            return;
        }
        if (paths.Count == 1) { StartClaude(paths[0]); return; }
        // A branch was created for this issue: Claude opens in that project.
        if (Branch() is { } b && paths.Contains(b.Project, StringComparer.OrdinalIgnoreCase)) { StartClaude(b.Project); return; }

        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        menu.Items.Add(new MenuFlyoutItem { Text = "Open Claude in…", IsEnabled = false });
        foreach (var path in paths)
        {
            var duplicate = paths.Count(p => FolderName(p).Equals(FolderName(path), StringComparison.OrdinalIgnoreCase)) > 1;
            var item = new MenuFlyoutItem { Text = duplicate ? path : FolderName(path), Icon = new FontIcon { Glyph = "\uE8B7" } };
            item.Click += (_, _) => StartClaude(path);
            menu.Items.Add(item);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        var add = new MenuFlyoutItem { Text = "Add project folder", Icon = new FontIcon { Glyph = "\uE710" } };
        add.Click += async (_, _) => { if (await AddProjectAsync() is { } added) StartClaude(added); };
        menu.Items.Add(add);
        menu.ShowAt(anchor);
    }

    private static readonly Crew.Core.Git.GitBranches Branches = new(new Crew.Core.Git.ProcessGitRunner());

    /// <summary>The work branch created from Crew for this issue, if any.</summary>
    private IssueBranch? Branch() => _host.Settings.IssueBranches.TryGetValue(_key, out var b) ? b : null;

    /// <summary>The flyout of the two-panel git pickers (create branch, merge).</summary>
    internal static Flyout PickerFlyout(Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode placement) => new()
    {
        Placement = placement,
        // The default presenter caps the width (~456) and scrolls sideways: let the panel set its own width.
        FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
        {
            BasedOn = WindowHelpers.FlyoutBase(),
            Setters =
            {
                new Setter(FrameworkElement.MaxWidthProperty, 640),
                new Setter(Control.PaddingProperty, new Thickness(20, 16, 20, 16)),
                new Setter(ScrollViewer.HorizontalScrollModeProperty, ScrollMode.Disabled),
                new Setter(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled),
            },
        },
    };

    internal static ListViewItem PickerItem(string text, string tag, string? note = null)
    {
        var row = new StackPanel { Spacing = 1, Children = { new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis } } };
        if (note is not null)
        {
            // One line: a long note (a command, a commit) is cut with "…" instead of growing the row.
            var n = Text(note, "CaptionTextBlockStyle", "TextFillColorTertiaryBrush");
            n.TextWrapping = TextWrapping.NoWrap;
            n.TextTrimming = TextTrimming.CharacterEllipsis;
            n.MaxLines = 1;
            row.Children.Add(n);
        }
        return new ListViewItem { Content = row, Tag = tag, Padding = new Thickness(12, 6, 12, 6), MinHeight = 0 };
    }

    internal static Grid PickerPanel(string title, UIElement list, int column)
    {
        var g = new Grid { RowSpacing = 6 };
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var box = new Border
        {
            Child = list,
            BorderBrush = Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(0, 2, 0, 2),
            VerticalAlignment = VerticalAlignment.Top,
        };
        Grid.SetRow(box, 1);
        g.Children.Add(Text(title, "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"));
        g.Children.Add(box);
        Grid.SetColumn(g, column);
        return g;
    }

    internal static Grid TwoPanels(UIElement left, UIElement right)
    {
        var panels = new Grid { ColumnSpacing = 12 };
        panels.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        panels.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        panels.Children.Add(left);
        panels.Children.Add(right);
        return panels;
    }

    internal static Grid PickerFooter(UIElement status, FrameworkElement ok)
    {
        var footer = new Grid { ColumnSpacing = 12 };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(ok, 1);
        ok.VerticalAlignment = VerticalAlignment.Top;
        footer.Children.Add(status);
        footer.Children.Add(ok);
        return footer;
    }

    /// <summary>
    /// "Create git branch": the project on the left, the base branch on the right (the Settings list, those on the
    /// remote), the new branch's name under them, then OK. Creates it locally and on the remote, switches the project
    /// to it (not when it has uncommitted changes: the toast says so), notes it on Jira, and remembers it so "Open with
    /// Claude" opens in that project on that branch.
    /// With <paramref name="plan"/> ("Plan with Claude"): a branch that already exists is used as it is, not created,
    /// then Ask Claude plans the task in the Git tab on that project and branch, read only (<see cref="StartPlan"/>).
    /// </summary>
    private void OpenBranchPicker(FrameworkElement anchor, bool plan = false)
    {
        if (_ctx is null) { WindowHelpers.Toast(_title, "The issue is still loading. Try again in a moment."); return; }
        var flyout = PickerFlyout(Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight);
        var paths = _host.Settings.ProjectPaths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (paths.Count == 0)
        {
            var add = CrewButton("\uE8B7", "Add project");
            add.Click += async (_, _) => { flyout.Hide(); if (await AddProjectAsync() is not null) OpenBranchPicker(anchor, plan); };
            flyout.Content = new StackPanel { Spacing = 12, MaxWidth = 320, Children = { Text("Add a project folder first: the branch is created in it.", "BodyTextBlockStyle"), add } };
            flyout.ShowAt(anchor);
            return;
        }

        var projects = new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 180 };
        var bases = new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 180 };
        // Planning again: the branch made for this issue before is the one Claude works on.
        var name = new TextBox { Header = plan ? "Branch" : "New branch", Text = plan && Branch() is { } had ? had.Branch : Crew.Core.Git.GitBranches.Name(_key, _ctx.Issue.Summary, _ctx.Issue.Type) };
        var status = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
        status.TextWrapping = TextWrapping.Wrap;
        var ok = CrewButton("\uE73E", "OK", primary: true);
        ok.IsEnabled = false;
        string? remote = null;
        var loads = 0;
        // Each project's fetch, started when its bases first show: the list doesn't wait for it, OK does (then no
        // second fetch of the base). A fetch of a big remote takes seconds.
        var fetches = new Dictionary<string, Task<bool>>(StringComparer.OrdinalIgnoreCase);
        var creating = false; // OK pressed: the list stays as it is

        static ListViewItem Item(string text, string tag, string? note = null) => PickerItem(text, tag, note);
        static ListViewItem BaseItem(string b, bool exists, string? r)
        {
            var item = Item(b, b, exists ? null : $"not on {r ?? "the remote"}");
            item.IsEnabled = exists;
            return item;
        }
        void Refresh() => ok.IsEnabled = remote is not null && projects.SelectedItem is ListViewItem && bases.SelectedItem is ListViewItem && name.Text.Trim().Length > 0;
        void SelectAndSay(string? r, string? want)
        {
            var enabled = bases.Items.OfType<ListViewItem>().Where(i => i.IsEnabled).ToList();
            if (bases.SelectedItem is not ListViewItem { IsEnabled: true })
                bases.SelectedItem = enabled.FirstOrDefault(i => (string)i.Tag == want) ?? enabled.FirstOrDefault();
            status.Text = r is null ? "This project has no git remote."
                : enabled.Count == 0 ? $"None of these branches is on {r}. Change the list in Settings → Projects."
                : "";
        }

        async Task LoadBasesAsync(string project)
        {
            var load = ++loads;
            var previous = (bases.SelectedItem as ListViewItem)?.Tag as string ?? Branch()?.Base;
            bases.Items.Clear();
            remote = null;
            // Skeleton rows, one per base branch, while the branches here are read (a moment: no network).
            var widths = new[] { 46.0, 34, 58, 40, 52 };
            for (var i = 0; i < Math.Max(1, _host.Settings.BaseBranches.Count); i++)
                bases.Items.Add(new ListViewItem { IsEnabled = false, MinHeight = 0, Padding = new Thickness(12, 9, 12, 9), Content = Bone(widths[i % widths.Length], 14, 4) });
            status.Text = "";
            Refresh();
            try
            {
                var wanted = _host.Settings.BaseBranches;
                var (r, list) = await Task.Run(() => Branches.BasesAsync(project, wanted, CancellationToken.None, fetch: false));
                if (load != loads) return; // another project was picked meanwhile
                remote = r;
                bases.Items.Clear();
                foreach (var (b, exists) in list) bases.Items.Add(BaseItem(b, exists, r));
                SelectAndSay(r, previous);
                Refresh();
                if (r is null) return;

                // The remote is fetched behind the list; only a base that came or went there changes, in place.
                if (!fetches.TryGetValue(project, out var fetching))
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    fetches[project] = fetching = Task.Run(async () =>
                    {
                        var done = await Branches.FetchAsync(project, r, CancellationToken.None);
                        Log.Write($"timing: branch picker fetch of {FolderName(project)} {clock.ElapsedMilliseconds} ms{(done ? "" : " (failed: as last fetched)")}");
                        return done;
                    });
                }
                if (!await fetching || load != loads) return;
                var (_, now) = await Task.Run(() => Branches.BasesAsync(project, wanted, CancellationToken.None, fetch: false));
                if (load != loads || creating) return;
                for (var i = 0; i < now.Count && i < bases.Items.Count; i++)
                {
                    if (bases.Items[i] is not ListViewItem row || row.IsEnabled == now[i].Exists) continue;
                    var was = ReferenceEquals(bases.SelectedItem, row);
                    bases.Items[i] = BaseItem(now[i].Name, now[i].Exists, r);
                    if (was && now[i].Exists) bases.SelectedItem = bases.Items[i];
                }
                SelectAndSay(r, previous);
            }
            catch (Exception ex)
            {
                if (load != loads) return;
                bases.Items.Clear();
                status.Text = "Not a git project: " + ex.Message;
            }
            Refresh();
        }

        foreach (var p in paths)
        {
            var duplicate = paths.Count(x => FolderName(x).Equals(FolderName(p), StringComparison.OrdinalIgnoreCase)) > 1;
            projects.Items.Add(Item(FolderName(p), p, duplicate ? p : null));
        }
        projects.SelectionChanged += async (_, _) => { if ((projects.SelectedItem as ListViewItem)?.Tag is string p) await LoadBasesAsync(p); };
        bases.SelectionChanged += (_, _) => Refresh();
        name.TextChanged += (_, _) => Refresh();

        ok.Click += async (_, _) =>
        {
            if ((projects.SelectedItem as ListViewItem)?.Tag is not string project || (bases.SelectedItem as ListViewItem)?.Tag is not string from || remote is null) return;
            var branchName = name.Text.Trim();
            ok.IsEnabled = projects.IsEnabled = bases.IsEnabled = name.IsEnabled = false;
            creating = true;
            var exists = false;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                // The fetch started with the list (waited for here if it's still running) brought the base up to date.
                var fetched = fetches.TryGetValue(project, out var fetching) && await fetching;
                exists = plan && await Task.Run(() => Branches.ExistsAsync(project, remote, branchName, CancellationToken.None));
                status.Text = exists ? $"{branchName} already exists: opening Claude on it…" : $"Creating {branchName} from {remote}/{from}…";
                // Made here only (a moment): the push and the Jira note follow behind, once the picker has closed.
                if (!exists) await Task.Run(() => Branches.CreateLocalAsync(project, remote, branchName, from, CancellationToken.None, fetchBase: !fetched));
            }
            catch (Exception ex)
            {
                status.Text = "Couldn't create the branch: " + ex.Message;
                creating = false;
                projects.IsEnabled = bases.IsEnabled = name.IsEnabled = true;
                Refresh();
                return;
            }
            var created = exists && Branch() is { } known && known.Branch == branchName && string.Equals(known.Project, project, StringComparison.OrdinalIgnoreCase)
                ? known : new IssueBranch(project, branchName, from);
            void Remember(CrewSettings s) => s.IssueBranches[_key] = created;
            Remember(_host.Settings);
            var onDisk = _host.SettingsStore.Load();
            Remember(onDisk);
            _host.SettingsStore.Save(onDisk);

            if (exists)
            {
                flyout.Hide();
                if (plan) StartPlan(project, branchName); else StartClaude(project);
                return;
            }
            // The user's OK: switch the project's working copy to the new branch, unless that would move their work.
            var switched = "";
            if (!plan)
            {
                try
                {
                    var why = await Task.Run(() => Branches.SwitchAsync(project, branchName, CancellationToken.None));
                    switched = why is null ? ", switched to it" : $". Not switched to it: {why}";
                    if (why is not null) Log.Write($"branch: created {branchName} in {project}, not switched: {why}");
                }
                catch (Exception ex) { switched = ". Not switched to it: " + ex.Message; }
            }
            Log.Write($"timing: branch {branchName} made{(plan ? "" : " and switched to")} in {clock.ElapsedMilliseconds} ms; pushing behind");
            flyout.Hide();
            _ = PushNewBranchAsync(project, remote, branchName, from, switched);
            Refreshed(); // the Git card shows the branch now, without waiting for the push
            if (plan) { StartPlan(project, branchName); return; }
            // Settings → Projects → Open after branch creation: the project in the chosen editor, on its new branch.
            if (_host.Settings.OpenAfterBranch)
            {
                try { EditorLauncher.Open(_host.Settings.OpenAfterBranchApp, project); }
                catch (Exception ex) when (ex is FileNotFoundException or System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    Log.Write($"branch: open {project} in {_host.Settings.OpenAfterBranchApp}: {ex.Message}");
                    WindowHelpers.Toast(_title, "Couldn't open the project: " + ex.Message, error: true);
                }
            }
        };

        var panels = TwoPanels(PickerPanel("Project", projects, 0), PickerPanel("From branch", bases, 1));
        var footer = PickerFooter(status, ok);

        flyout.Content = new StackPanel
        {
            Width = 420,
            Spacing = 14,
            Children = { Text(plan ? "Plan with Claude" : "Create git branch", "BodyStrongTextBlockStyle"), panels, name, footer },
        };
        flyout.Opened += (_, _) =>
        {
            var last = Branch()?.Project;
            projects.SelectedItem = projects.Items.OfType<ListViewItem>().FirstOrDefault(i => string.Equals((string)i.Tag, last, StringComparison.OrdinalIgnoreCase))
                ?? projects.Items[0];
        };
        flyout.ShowAt(anchor);
    }

    private static readonly Crew.Core.Git.PullRequests Prs = new(new Crew.Core.Git.ProcessGitRunner("gh"));

    /// <summary>
    /// Merge: Project | open pull requests side by side. The project and pull request are picked for you when
    /// the issue's branch (the one Crew created, or one naming the key, as Jira's Development field links them)
    /// has an open pull request. Merging uses GitHub's CLI with a method the repo allows.
    /// </summary>
    private void OpenMergePicker(Button anchor)
    {
        var flyout = PickerFlyout(Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight);
        var paths = _host.Settings.GitRepos().ToList();
        if (paths.Count == 0)
        {
            flyout.Content = Text("Add your project folders in Settings → Projects first.", "BodyTextBlockStyle");
            flyout.ShowAt(anchor);
            return;
        }
        var projects = new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 220 };
        var prs = new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 220 };
        var status = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
        status.TextWrapping = TextWrapping.Wrap;
        var ours = Branch();
        var lists = paths.ToDictionary(p => p, p => Task.Run(() => Prs.OpenAsync(p, CancellationToken.None)), StringComparer.OrdinalIgnoreCase);

        // The shared merge button, for the pull request picked on the right.
        async Task<IReadOnlyList<Crew.Core.Git.PrDetails>> SelectedAsync()
        {
            if ((projects.SelectedItem as ListViewItem)?.Tag is not string project || (prs.SelectedItem as ListViewItem)?.Tag is not string n) return [];
            return await Task.Run(() => Prs.DetailsAsync(project, int.Parse(n), CancellationToken.None)) is { } d ? [d] : [];
        }
        async void Merged(IReadOnlyList<Crew.Core.Git.PrDetails> done)
        {
            foreach (var d in done)
            {
                string jira;
                try
                {
                    await _host.PostCommentAsync(_key, $"Merged pull request #{d.Pr.Number} ({d.Pr.Head} → {d.Pr.Base}, in {FolderName(d.Repo)}): {d.Pr.Url}", CancellationToken.None, null);
                    jira = "noted on Jira";
                }
                catch (Exception ex) { jira = "the Jira comment failed: " + ex.Message; }
                // Fetch the merge now, so the Git card reloaded by Done shows it (not 15 minutes later).
                try { await Task.Run(() => _host.Git.FetchNowAsync(d.Repo, CancellationToken.None)); }
                catch (Exception ex) { Log.Write("git: fetch after merge failed: " + ex.Message); }
                flyout.Hide();
                Done($"Pull request #{d.Pr.Number} merged into {d.Pr.Base}; {jira}.");
            }
        }
        var merge = new MergeButton(() => (projects.SelectedItem as ListViewItem)?.Tag is string p ? [p] : [], SelectedAsync, Merged,
            closed: done => { flyout.Hide(); Done($"Pull request {string.Join(", ", done.Select(d => "#" + d.Pr.Number))} closed."); },
            started: flyout.Hide); // Claude Merge, Open with Claude: their tab took over
        merge.IsEnabled = false;
        // AI review: Claude (Settings → Projects → agent) in the project, on the pull request's branch, with the task.
        var review = CrewButton("\uE99A", "AI review");
        review.IsEnabled = false;
        review.Margin = new Thickness(0, 0, 8, 0);
        review.Click += async (_, _) =>
        {
            if ((projects.SelectedItem as ListViewItem)?.Tag is not string project || (prs.SelectedItem as ListViewItem)?.Tag is not string n || _ctx is null) return;
            var pr = (await lists[project]).First(x => x.Number.ToString() == n);
            review.IsEnabled = false;
            var issue = _ctx.Issue;
            var local = await DownloadForClaudeAsync(issue);
            var error = ClaudeLauncher.Open(_host.Settings.AgentProvider, _host.Settings.AgentRunner, project, $"{_key} review #{pr.Number}",
                ClaudeTask.ReviewSystemPrompt(_key, pr.Number, pr.Head, pr.Base, _host.Settings.ApiEnabled ? _host.Settings.ApiPort : null,
                    issue.Assignee is { } who && Handles.For(_host.Settings.Team).FirstOrDefault(h => h.Value.AccountId == who.AccountId).Key is { } handle ? "@" + handle : null),
                ClaudeTask.ReviewPrompt(issue, _host.Settings.IssueUrl(_key), local, pr.Number, pr.Head, pr.Base, pr.Url),
                local.Count > 0 ? [Images.AttachmentsRoot] : null, plan: false);
            Refresh();
            if (error is not null) { status.Text = error; return; }
            flyout.Hide();
            Done($"Claude is reviewing #{pr.Number} in {FolderName(project)}.");
        };
        var mergeButton = new StackPanel { Orientation = Orientation.Horizontal, Children = { review, merge.Root } };
        var shown = 0;

        void Refresh()
        {
            merge.IsEnabled = review.IsEnabled = projects.SelectedItem is ListViewItem && (prs.SelectedItem as ListViewItem)?.Tag is string;
            merge.Refresh(); // the picked project's methods only
        }

        // Skeleton rows (title and branch line) while GitHub answers.
        void Skeleton()
        {
            prs.Items.Clear();
            foreach (var w in new[] { 190.0, 140, 170 })
                prs.Items.Add(new ListViewItem
                {
                    IsEnabled = false,
                    MinHeight = 0,
                    Padding = new Thickness(12, 8, 12, 8),
                    Content = new StackPanel { Spacing = 5, Children = { Bone(w, 14, 4), Bone(w * 0.7, 10, 3) } },
                });
        }

        async Task ShowPrsAsync(string project)
        {
            var load = ++shown;
            Skeleton();
            status.Text = "";
            Refresh();
            IReadOnlyList<Crew.Core.Git.PullRequest> list;
            try { list = await lists[project]; }
            catch (Exception ex)
            {
                if (load != shown) return;
                prs.Items.Clear();
                status.Text = ex.Message.Contains("gh", StringComparison.OrdinalIgnoreCase) || ex is System.ComponentModel.Win32Exception
                    ? "Merging needs GitHub's CLI: install it (winget install GitHub.cli) and run gh auth login."
                    : "Couldn't read the pull requests: " + ex.Message;
                return;
            }
            if (load != shown) return;
            prs.Items.Clear();
            foreach (var pr in list)
                prs.Items.Add(PickerItem($"#{pr.Number}  {pr.Title}", pr.Number.ToString(),
                    $"{pr.Head} → {pr.Base} · {pr.Author}{(pr.Draft ? " · draft" : "")}"));
            if (list.Count == 0) status.Text = "No open pull requests in this project.";
            var match = Crew.Core.Git.PullRequests.ForIssue(list, _key, ours?.Project.Equals(project, StringComparison.OrdinalIgnoreCase) == true ? ours.Branch : null);
            prs.SelectedItem = match is null ? null : prs.Items.OfType<ListViewItem>().FirstOrDefault(i => (string)i.Tag == match.Number.ToString());
            Refresh();
        }

        foreach (var p in paths)
        {
            var duplicate = paths.Count(x => FolderName(x).Equals(FolderName(p), StringComparison.OrdinalIgnoreCase)) > 1;
            projects.Items.Add(PickerItem(FolderName(p), p, duplicate ? p : null));
        }
        projects.SelectionChanged += async (_, _) => { if ((projects.SelectedItem as ListViewItem)?.Tag is string p) await ShowPrsAsync(p); };
        prs.SelectionChanged += (_, _) => Refresh();

        flyout.Content = new StackPanel
        {
            Width = 560,
            Spacing = 14,
            Children = { Text("Merge pull request", "BodyStrongTextBlockStyle"), TwoPanels(PickerPanel("Project", projects, 0), PickerPanel("Pull requests", prs, 1)), PickerFooter(status, mergeButton) },
        };
        Skeleton(); // shown at once, also while finding which project has the issue's pull request
        flyout.Opened += async (_, _) =>
        {
            // The project: the one Crew made the issue's branch in, else the one with the issue's pull request.
            var pick = ours is not null && paths.Contains(ours.Project, StringComparer.OrdinalIgnoreCase) ? ours.Project : null;
            if (pick is null)
                foreach (var p in paths)
                {
                    try { if (Crew.Core.Git.PullRequests.ForIssue(await lists[p], _key) is not null) { pick = p; break; } }
                    catch (Exception) { }
                }
            projects.SelectedItem = projects.Items.OfType<ListViewItem>().FirstOrDefault(i => string.Equals((string)i.Tag, pick ?? paths[0], StringComparison.OrdinalIgnoreCase));
        };
        flyout.ShowAt(anchor);
    }

    private static string FolderName(string path) =>
        System.IO.Path.GetFileName(path.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : path;

    /// <summary>Picks a project folder and saves it to Settings → Projects. Null if cancelled.</summary>
    private async Task<string?> AddProjectAsync()
    {
        var picker = new Windows.Storage.Pickers.FolderPicker { CommitButtonText = "Open Claude here" };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
        if (await picker.PickSingleFolderAsync() is not { } folder) return null;
        void Add(CrewSettings s)
        {
            if (!s.ProjectPaths.Contains(folder.Path, StringComparer.OrdinalIgnoreCase)) s.ProjectPaths.Add(folder.Path);
        }
        Add(_host.Settings);
        var onDisk = _host.SettingsStore.Load();
        Add(onDisk);
        _host.SettingsStore.Save(onDisk);
        return folder.Path;
    }

    private async void StartClaude(string folder) => await StartClaudeAsync(folder);

    private async Task StartClaudeAsync(string folder)
    {
        if (_ctx is null) return;
        var issue = _ctx.Issue;
        var local = await DownloadForClaudeAsync(issue);
        var error = ClaudeLauncher.Open(_host.Settings.AgentProvider, _host.Settings.AgentRunner, folder, _key,
            ClaudeTask.SystemPrompt(_key, _host.Settings.ApiEnabled ? _host.Settings.ApiPort : null), ClaudeTask.Prompt(issue, _host.Settings.IssueUrl(_key), local,
                Branch() is { } b && string.Equals(b.Project, folder, StringComparison.OrdinalIgnoreCase) ? b : null),
            local.Count > 0 ? [Images.AttachmentsRoot] : null);
        // Opened or not: a toast, not a line left under the title.
        if (error is not null) Failed(error);
        else
        {
            var agent = _host.Settings.AgentProvider;
            WindowHelpers.Toast(_title, $"{ClaudeLauncher.Label(agent)} {(ClaudeLauncher.IsCli(agent) ? "opened" : "opening")} on {_key} in {FolderName(folder)}"
                + (local.Count > 0 ? $" with {local.Count} attachment{(local.Count == 1 ? "" : "s")}" : ""));
        }
    }

    /// <summary>
    /// Downloads the issue's attachments (up to 20 MB each) so Claude can open them: file name → local path.
    /// One that fails stays listed as "only in Jira".
    /// </summary>
    private async Task<Dictionary<string, string>> DownloadForClaudeAsync(IssueDetail issue)
    {
        var files = (issue.Attachments ?? []).Where(a => a.Size <= 20_000_000).DistinctBy(a => a.FileName).ToList();
        var local = new Dictionary<string, string>();
        if (files.Count == 0) return local;
WindowHelpers.Toast(_title, $"Getting {files.Count} attachment{(files.Count == 1 ? "" : "s")} for Claude…");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var results = await Task.WhenAll(files.Select(async a =>
        {
            try { return (a.FileName, Path: await Images.DownloadAsync(a, timeout.Token)); }
            catch (Exception) { return (a.FileName, Path: (string?)null); }
        }));
        foreach (var (name, path) in results)
            if (path is not null) local[name] = path;
        return local;
    }

    /// <summary>
    /// The hub's change for this issue: an edit made in Crew (here, on the board, in another tab), or Jira's copy read
    /// elsewhere. The tiles it touches change in place (<see cref="ShowInPlace"/>). A move made in Crew also adds the
    /// history step and the next moves (<see cref="MovedHere"/>); a status Jira changed (someone else moved it) reads
    /// the issue again, its history and moves with it.
    /// </summary>
    private void Patched(IssuePatch p)
    {
        if (_ctx is not { } c) return; // still loading: the read on its way has it
        if (p.Updated is { } u && u < c.Issue.Updated) return; // an older copy than the one shown
        var moved = p.Status is { } status && !status.Equals(c.Issue.Status, StringComparison.OrdinalIgnoreCase);
        if (moved && p.Updated is null) { MovedHere(c, p); return; }
        if (moved) { _ = LoadAsync(analyze: false); return; }
        // Jira's copy from elsewhere carries the shared fields only: the page keeps its own update time, so its next
        // check still reads what only it shows (a comment, the text) if that changed too.
        var issue = p.ApplyTo(c.Issue) with { Updated = c.Issue.Updated };
        if (issue == c.Issue) return;
        _ctx = c with { Issue = issue };
        ShowInPlace(c, _ctx);
    }

    /// <summary>
    /// A move made in Crew, shown without reading the issue again: Crew knows the new status, who moved it (you) and
    /// when, so the status, "since now · from …" and the history take it in place. The next moves come from Crew's
    /// moves per status (read when the menu opens if Crew hasn't met that status yet). Jira's automations that act a
    /// moment later (the reviewer or QA assigned) reach the page with the next 5 s check, in place.
    /// </summary>
    private void MovedHere(IssueContext c, IssuePatch p)
    {
        var status = p.Status!;
        var now = DateTimeOffset.UtcNow;
        var s = _host.Settings;
        var me = new JiraUser(s.MyAccountId ?? "", s.MyDisplayName ?? "You");
        var category = p.StatusCategory ?? c.Transitions.FirstOrDefault(t => t.ToStatus.Equals(status, StringComparison.OrdinalIgnoreCase))?.ToCategory ?? c.Issue.StatusCategory;
        var step = new ChangeHistory("crew-" + now.ToUnixTimeMilliseconds(), me, now, [new ChangeItem("status", null, c.Issue.Status, null, status)]);
        _ctx = c with
        {
            Issue = p.ApplyTo(c.Issue) with { StatusCategory = category, StatusCategoryChanged = p.StatusChanged ?? now },
            History = [.. c.History, step],
            Transitions = _host.KnownMoves(_key, status) ?? [],
        };
        Log.Write($"issue {_key}: moved to {status} here, shown in place without reading Jira");
        ShowInPlace(c, _ctx);
    }

    /// <summary>
    /// The issue changed in Jira and its status is still the one shown: the issue alone, read again (1 call). Its
    /// shared fields go to the hub (the board's row and other views of it take them) and change here in place; only
    /// a change to what this page alone shows (the text, comments, files) draws the cards again. False when someone
    /// moved it meanwhile: then it is read whole.
    /// </summary>
    private async Task<bool> LightAsync(IssueContext shown)
    {
        var fresh = await _host.Jira.GetIssueAsync(_key, CancellationToken.None);
        if (!fresh.Status.Equals(shown.Issue.Status, StringComparison.OrdinalIgnoreCase)) return false;
        if (_ctx is not { } before) return true;
        _ctx = before with { Issue = fresh };
        _host.Issues.Publish(IssuePatch.Of(fresh)); // this page has it already: its own Patched finds nothing to do
        if (Own(fresh) == Own(before.Issue))
        {
            Log.Write($"issue {_key}: changed in Jira, read the issue alone, shown in place");
            ShowInPlace(before, _ctx);
            return true;
        }
        Log.Write($"issue {_key}: changed in Jira (text, comments or files), read the issue alone");
        Redraw(_ctx);
        return true;
    }

    /// <summary>What only this page shows of the issue (the shared fields change in place, see <see cref="ShowInPlace"/>).</summary>
    private static string Own(IssueDetail i) =>
        $"{IsSubtask(i.Type)}|{i.Reporter?.AccountId}|{i.Description.Length}|{i.Description.GetHashCode()}|{i.Comments.Count}|{i.CommentTotal}|{i.Attachments?.Count}";

    private static readonly TimeSpan WatchEvery = TimeSpan.FromSeconds(5);
    private bool _watching;

    /// <summary>One small look at Jira for a change made elsewhere (a comment, an edit, a move, an automation); a read only if there is one.</summary>
    private async Task WatchAsync()
    {
        if (_watching || !CrewInFront || _ctx is not { } shown || !_host.IsConfigured) return;
        _watching = true;
        try
        {
            if (await _host.Jira.UpdatedAsync(_key, CancellationToken.None) is { } updated && updated != shown.Issue.Updated)
            {
                if (await LightAsync(shown)) return;
                Log.Write($"issue {_key}: moved in Jira, reading it again");
                await LoadAsync(analyze: false);
            }
        }
        catch (Exception ex) { Log.Write($"issue {_key}: watch: {ex.Message}"); }
        finally { _watching = false; }
    }

    /// <param name="force">Ask the AI even if the issue is unchanged since the saved answer ("Ask AI again").</param>
    /// <param name="redraw">Draw the issue again even if it looks unchanged (after a save, so the editor closes).</param>
    private async Task LoadAsync(bool analyze, bool force = false, bool redraw = false)
    {
        if (analyze) ShowAiBusy("Reading the issue…");
        // Seen in the last few minutes: show that at once; the fresh copy below replaces it only if something changed.
        if (_ctx is null && _host.CachedIssue(_key) is { } cached)
        {
            _ctx = cached;
            _ctxReady.TrySetResult();
            RenderFacts(cached);
        }
        var shown = _ctx is null ? null : Stamp(_ctx);
        IssueContext fresh;
        try
        {
            // The issue's own text first (description, people, comments); history, moves and git fill in after.
            fresh = await _host.LoadIssueAsync(_key, CancellationToken.None,
                issueFirst: shown is null ? i => RenderFacts(new IssueContext(i, [], []) { Git = _host.KnownGit(_key) }, partial: true) : null,
                gitFirst: shown is null ? ShowGitFirst : null);
        }
        catch (Exception ex)
        {
            if (_ctx is null) _ctxReady.TrySetResult(); // a Plan click waiting stops waiting
            Log.Write($"issue {_key}: couldn't load: {ex}");
            var message = Text(ex is JiraException je ? je.Message : "Couldn't load the issue: " + ex.Message, "BodyTextBlockStyle", "SystemFillColorCriticalBrush");
            message.TextWrapping = TextWrapping.Wrap;
            if (_ctx is null) { _view.Children.Clear(); _view.Children.Add(Card(message)); }
            else if (!_panel) { _ai.Children.Clear(); _ai.Children.Add(message); }
            return;
        }
        _ctx = fresh;
        _ctxReady.TrySetResult();
        _host.Issues.Publish(IssuePatch.Of(fresh.Issue)); // the board's row and other views of it take Jira's copy
        _ = LoadSubtasksAsync();
        // The status the cards show changed (moved here, on the board or in Jira): redraw at once, whatever else.
        var moved = _drawnStatus is not null && !fresh.Issue.Status.Equals(_drawnStatus, StringComparison.OrdinalIgnoreCase);
        if (redraw || moved || Stamp(fresh) != shown)
        {
            // A dropdown open (the people, a picker, the status menu): a redraw would take its tile away and close it
            // after every pick. The redraw waits until it closes.
            Redraw(fresh);
        }
        if (!analyze) return;

        ShowAiBusy("Asking the AI…");
        try { RenderInsight(await _host.AnalyzeIssueAsync(_ctx, CancellationToken.None, force)); }
        catch (Exception ex) { RenderInsight(new IssueInsight(null, "ok", [], null, "AI unavailable: " + ex.Message)); }
    }

    /// <summary>What a redraw would change: the issue's update time, comments, history, moves and git.</summary>
    private static string Stamp(IssueContext c) =>
        $"{c.Issue.Updated:O}|{c.Issue.Comments.Count}|{c.Issue.CommentTotal}|{c.History.Count}|{c.Transitions.Count}|" +
        $"{c.Git?.Branches.Count}|{c.Git?.Commits.Count}|{c.Issue.Assignee?.AccountId}|{c.Issue.Status}";

    private void ShowAiBusy(string text)
    {
        _ai.Children.Clear();
        _suggested.Children.Clear();
        _ai.Children.Add(Bone(70, 18, 4));
        _ai.Children.Add(SkeletonLines(3));
        _suggested.Children.Add(SkeletonCards(2));
    }

    private IssueInsight? _insight; // the suggestions shown, redrawn with their status after an action runs

    private void RenderInsight(IssueInsight ins)
    {
        _insight = ins;
        _ai.Children.Clear();
        _suggested.Children.Clear();
        if (ins.Unavailable is { } u)
        {
            _ai.Children.Add(Text(u, "BodyTextBlockStyle", "SystemFillColorCautionBrush"));
            if (ins.Actions.Count > 0) RenderSuggested(ins); // Crew's own rules still suggest (merged into dev: In Review)
            else _suggested.Children.Add(Text("Use the actions below.", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));
            return;
        }
        _ai.Children.Add(HealthPill(ins.Health));
        _ai.Children.Add(Highlighted(ins.Summary ?? "No summary."));
        _ai.Children.Add(MoreDetail());
        var when = ins.At is { } at ? at.ToLocalTime().ToString("ddd HH:mm") : "";
        _ai.Children.Add(Text(ins.Cached
            ? $"Saved answer from {when} ({ins.DraftedBy}): the issue hasn't changed since. Use ⇄ (top right) to ask again."
            : $"Written by {ins.DraftedBy} from the description, history and comments · AI-written, check before acting", "CaptionTextBlockStyle", "TextFillColorTertiaryBrush"));

        RenderSuggested(ins);
    }

    /// <summary>The suggestions; one already carried out since the AI wrote it shows its status ("✓ Replied") instead of controls.</summary>
    private void RenderSuggested(IssueInsight ins)
    {
        _suggested.Children.Clear();
        if (ins.Actions.Count == 0)
            _suggested.Children.Add(Text("Nothing to do right now.", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));
        var since = ins.At ?? DateTimeOffset.UtcNow.AddDays(-Crew.Core.State.ActionTaken.ShowForDays);
        var taken = _host.State.Actions(_key, since).ToList();
        var first = true;
        foreach (var a in ins.Actions)
        {
            var spec = new ActionSpec(a.Type, a.Label, a.Reason, a.Comment, a.Transition?.Name, a.Assignee);
            if (ActionControls.TakenFor(spec, taken, _ctx?.Transitions) is { } t)
            {
                taken.Remove(t); // one action marks one suggestion
                _suggested.Children.Add(ActionControls.BuildTaken(spec, t));
                continue;
            }
            _suggested.Children.Add(ActionControls.Build(spec, _key, null, Done, null, primary: first));
            first = false;
        }
    }

    private bool _forceExtended;

    /// <summary>"More detail": the longer AI write-up in sections, loaded on demand and cached.</summary>
    private UIElement MoreDetail()
    {
        var holder = new StackPanel { Spacing = 10 };
        var link = new HyperlinkButton { Padding = new Thickness(0) };
        void SetLink(bool open) => link.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { new FontIcon { Glyph = open ? "\uE70E" : "\uE70D", FontSize = 11 }, new TextBlock { Text = open ? "Less" : "More detail" } },
        };
        SetLink(false);
        var body = new StackPanel { Spacing = 12, Visibility = Visibility.Collapsed };
        var loaded = false;
        link.Click += async (_, _) =>
        {
            var open = body.Visibility == Visibility.Collapsed;
            body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            SetLink(open);
            if (!open || loaded || _ctx is null) return;
            body.Children.Clear();
            foreach (var n in new[] { 2, 2, 3 }) body.Children.Add(new StackPanel { Spacing = 6, Children = { Bone(90, 11), SkeletonLines(n) } });
            try
            {
                var x = await _host.ExplainIssueAsync(_ctx, CancellationToken.None, _forceExtended);
                _forceExtended = false;
                RenderExtended(body, x);
                loaded = x.Unavailable is null;
            }
            catch (Exception ex)
            {
                body.Children.Clear();
                body.Children.Add(Text("More detail unavailable: " + ex.Message, "BodyTextBlockStyle", "SystemFillColorCautionBrush"));
            }
        };
        holder.Children.Add(link);
        holder.Children.Add(body);
        return holder;
    }

    private static void RenderExtended(StackPanel body, ExtendedInsight x)
    {
        body.Children.Clear();
        if (x.Unavailable is { } u)
        {
            body.Children.Add(Text(u, "BodyTextBlockStyle", "SystemFillColorCautionBrush"));
            return;
        }
        static UIElement Label(string t) => new TextBlock { Text = t.ToUpperInvariant(), FontSize = 10.5, FontWeight = FontWeights.SemiBold, CharacterSpacing = 80, Foreground = Brush("TextFillColorTertiaryBrush") };
        void Section(string title, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            body.Children.Add(new StackPanel { Spacing = 3, Children = { Label(title), Highlighted(text) } });
        }
        void List(string title, IReadOnlyList<string> items)
        {
            if (items.Count == 0) return;
            var p = new StackPanel { Spacing = 3 };
            p.Children.Add(Label(title));
            foreach (var i in items) p.Children.Add(Highlighted("•  " + i));
            body.Children.Add(p);
        }
        Section("About", x.About);
        Section("Where it stands", x.State);
        Section("History", x.History);
        List("Open questions", x.OpenQuestions);
        List("Next steps", x.NextSteps);
        List("Signals", x.Signals ?? []);
        var when = x.At is { } at ? at.ToLocalTime().ToString("ddd HH:mm") : "";
        body.Children.Add(Text(x.Cached ? $"Saved answer from {when} ({x.DraftedBy}); the issue hasn't changed since." : $"Written by {x.DraftedBy}", "CaptionTextBlockStyle", "TextFillColorTertiaryBrush"));
    }

    private static Border HealthPill(string health)
    {
        var hex = Theme.Health(health);
        var text = health switch { "critical" => "CRITICAL", "at-risk" => "AT RISK", _ => "OK" };
        return new Border
        {
            Background = Theme.Soft(hex),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 2, 8, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock { Text = text, FontSize = 11.5, FontWeight = FontWeights.SemiBold, CharacterSpacing = 40, Foreground = Theme.B(Theme.TextOn(hex)) },
        };
    }

    /// <summary>A round icon button smaller than <see cref="WindowHelpers.IconButton(string, string)"/>, for inline edits.</summary>
    private static Button SmallIconButton(string glyph, string name, double size, double glyphSize)
    {
        var b = IconButton(new FontIcon { Glyph = glyph, FontSize = glyphSize }, name);
        b.Width = b.Height = size;
        b.CornerRadius = new CornerRadius(size / 2);
        return b;
    }

    private Button? _rename;

    /// <summary>Rename, in the key row beside Copy and the same size: built once, shared by KeyLabel and TitleRow.</summary>
    private Button RenameButton()
    {
        if (_rename is not null) return _rename;
        _rename = SmallIconButton("\uE70F", "Rename", 28, 13);
        _rename.VerticalAlignment = VerticalAlignment.Center;
        return _rename;
    }

    /// <summary>
    /// The title. The pencil in the key row (<see cref="RenameButton"/>) turns it into a text box: Enter or ✓ saves the
    /// new title to Jira, Esc or ✕ puts it back.
    /// </summary>
    private UIElement TitleRow()
    {
        // The pencil lives in the key row, beside Copy (KeyLabel): the title itself stays clean.
        var edit = RenameButton();
        var box = new TextBox
        {
            MaxLength = 255, // Jira's limit on a summary
            TextWrapping = TextWrapping.Wrap,
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Visibility = Visibility.Collapsed,
        };
        var save = SmallIconButton("\uE73E", "Save title", 30, 14);
        var cancel = SmallIconButton("\uE711", "Cancel", 30, 14);
        var editing = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center, Children = { save, cancel } };
        // The title (or, while renaming, the text box) takes the width; Save and Cancel sit after the box.
        var row = new Grid { ColumnSpacing = 4 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(editing, 1);
        row.Children.Add(_title);
        row.Children.Add(box);
        row.Children.Add(editing);

        void Editing(bool on)
        {
            _title.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            box.Visibility = editing.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }
        edit.Click += (_, _) =>
        {
            box.Text = _title.Text;
            Editing(true);
            box.Focus(FocusState.Programmatic);
            box.SelectAll();
        };
        cancel.Click += (_, _) => Editing(false);
        async void Save()
        {
            var text = box.Text.Trim();
            if (text.Length == 0 || text == _title.Text) { Editing(false); return; }
            box.IsEnabled = save.IsEnabled = cancel.IsEnabled = false;
            try
            {
                await _host.SetSummaryAsync(_key, text, CancellationToken.None);
                _title.Text = text;
                Hint(_title, text);
                TitleChanged?.Invoke(text);
                Editing(false);
                Done($"{_key} renamed.");
            }
            catch (Exception ex) { Failed("Couldn't rename the task: " + ex.Message); }
            finally { box.IsEnabled = save.IsEnabled = cancel.IsEnabled = true; }
        }
        save.Click += (_, _) => Save();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; Save(); }
            else if (e.Key == Windows.System.VirtualKey.Escape) { e.Handled = true; Editing(false); }
        };
        return row;
    }

    /// <summary>A failed change (the header chips may have started it): an error toast.</summary>
    private void Failed(string message) => WindowHelpers.Toast(_title, message, error: true);

    /// <summary>A change that went through: a toast, then the page refreshes.</summary>
    private void Done(string message)
    {
        WindowHelpers.Toast(_title, message);
        Refreshed();
    }

    /// <summary>Something changed (a branch made, a status moved): the facts and the manual pickers are read again.</summary>
    private void Refreshed()
    {
        if (_insight is { Unavailable: null } ins) RenderSuggested(ins); // the done suggestion shows its status
        _ = LoadAsync(analyze: false);
    }

    /// <summary>
    /// A new branch's push, then its note on Jira, behind the closed picker: one toast once both are done. A push that
    /// fails leaves the branch here (it may be checked out already) and says so, with Retry.
    /// </summary>
    private async Task PushNewBranchAsync(string project, string remote, string branchName, string from, string switched)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try { await Task.Run(() => Branches.PushAsync(project, remote, branchName, CancellationToken.None)); }
        catch (Exception ex)
        {
            Log.Write($"branch: push of {branchName} in {project} failed after {clock.ElapsedMilliseconds} ms: {ex.Message}");
            WindowHelpers.Toast(_title, $"Branch {branchName} was created{switched}, but not pushed: {ex.Message.Trim()}", error: true,
                action: ("Retry", () => _ = PushNewBranchAsync(project, remote, branchName, from, switched)));
            return;
        }
        string jira;
        try
        {
            await _host.PostCommentAsync(_key, $"Branch created: {branchName} (from {from}, in {FolderName(project)}).", CancellationToken.None, null);
            jira = "noted on Jira";
        }
        catch (Exception ex) { jira = "the Jira comment failed: " + ex.Message; }
        Log.Write($"timing: branch {branchName} pushed and noted in {clock.ElapsedMilliseconds} ms");
        Done($"Branch {branchName} created from {from} in {FolderName(project)} and pushed{switched}; {jira}.");
    }


    /// <summary>Jira text rendered (see <see cref="RichText.Render"/>); attachment errors show as toasts.</summary>
    private StackPanel FormattedText(string text, IReadOnlyList<Crew.Core.Jira.JiraAttachment> attachments, IReadOnlyList<Crew.Core.Jira.JiraAttachment> unnamed,
        IReadOnlyList<Crew.Core.Jira.JiraAttachment>? unnamedFiles = null, RichText.Cursor? cursor = null, bool highlight = false, RichText.References? refs = null) =>
        RichText.Render(text, attachments, unnamed, Failed, unnamedFiles, _key, cursor, highlight, refs);

    /// <summary>"Diff  8": the count of changed files arrives a moment later (git runs in the background).</summary>
    private Button DiffButton(IReadOnlyList<Crew.Core.Git.GitBranch> branches)
    {
        var diff = CrewButton(DiffPage.Glyph, "Diff");
        var count = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Brush("TextFillColorSecondaryBrush") };
        var chip = new Border
        {
            Background = Brush("CrewChipBackground"),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(7, 0, 7, 1),
            MinWidth = 20,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Child = count,
        };
        ((StackPanel)diff.Content).Children.Add(chip);
        diff.Click += (_, _) => ShowDiff(branches);
        diff.Loaded += async (_, _) =>
        {
            if (chip.Visibility == Visibility.Visible) return;
            try
            {
                var diffs = await _host.DiffAsync(branches, CancellationToken.None);
                count.Text = diffs.Sum(d => d.Files.Count).ToString();
                chip.Visibility = Visibility.Visible;
            }
            catch (Exception ex) { Log.Write("diff count: " + ex.Message); }
        };
        return diff;
    }

    /// <summary>The description being edited (kept across reloads of the facts), with the images pasted into it.</summary>
    private (string Text, List<UploadFile> Images)? _editing;

    /// <summary>
    /// Description card: the formatted text with an Edit button, or the editor while editing. Attachments that no
    /// text shows (added through Jira's attachment panel) sit under the text, as cards like the pasted ones.
    /// </summary>
    private Border DescriptionCard(IssueDetail i, AttachmentPlacement placed)
    {
        var unnamed = placed.UnnamedImages.TryGetValue(i.Description, out var ui) ? ui : [];
        var unnamedFiles = placed.UnnamedFiles.TryGetValue(i.Description, out var uf) ? uf : [];
        var body = new StackPanel { Spacing = 10 };
        var card = Card(body);
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var blocks = DescriptionBlocks.Parse(i.Description);
        var crewBlocks = DescriptionBlocks.CrewBlockCount(blocks);
        var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, MinHeight = 28, Children = { DescriptionView.Caps("Description", Theme.Current.Text2) } };
        if (crewBlocks > 0) heading.Children.Add(CountBadge(crewBlocks == 1 ? "1 Crew block" : $"{crewBlocks} Crew blocks"));
        header.Children.Add(heading);
        body.Children.Add(header);

        if (_editing is not { } editing)
        {
            var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(tools, 1);
            header.Children.Add(tools);
            var edit = IconButton("\uE70F", "Edit description");
            // Images pasted in Jira have no name; the editor names them so they stay where they are when saved.
            var n = 0;
            var text = Crew.Core.Jira.Adf.ImageTokens.Replace(i.Description, m =>
                m.Groups["name"].Value.Trim().Length > 0 || n >= unnamed.Count ? m.Value : Crew.Core.Jira.Adf.ImageToken(unnamed[n++].FileName));
            var nf = 0;
            text = Crew.Core.Jira.Adf.FileTokens.Replace(text, m =>
                m.Groups["name"].Value.Trim().Length > 0 || nf >= unnamedFiles.Count ? m.Value : Crew.Core.Jira.Adf.FileToken(unnamedFiles[nf++].FileName));
            var current = text; // with the checklist boxes clicked since it was drawn
            edit.Click += (_, _) =>
            {
                // TextBox lines end in "\r"; "\n" (or "\r\n") from Jira would show doubled or broken lines.
                _editing = (current.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\n', '\r'), []);
                ReplaceCard(card, DescriptionCard(i, placed));
            };
            // The text shows a small reference where each picture or file is; the cards are all together under it,
            // with the ones attached through Jira's panel.
            var refs = new RichText.References(Failed, _key);
            if (i.Description.Length > 0)
            {
                // Crew blocks as cards, the rest as Jira text (its important items in colour); the pieces between
                // blocks take the unnamed pictures in turn.
                var cursor = new RichText.Cursor();
                // Jira text: the description as Jira holds it (Crew blocks as their plain lines), to read or copy.
                var raw = new TextBlock
                {
                    Text = i.Description,
                    FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                    FontSize = 12.5,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                    Foreground = Theme.B(Theme.Current.Text2),
                    Visibility = Visibility.Collapsed,
                };
                // A checklist box clicked: that one line changes and the description is saved as the editor would save
                // it (pictures named). Saves run one after another, each with every tick so far, so quick clicks keep all.
                var saving = Task.CompletedTask;
                async Task<bool> Check(int line, bool done)
                {
                    if (DescriptionBlocks.SetCheck(current, line, done) is not { } next) return false;
                    current = next;
                    raw.Text = next;
                    var names = (i.Attachments ?? []).Select(a => a.FileName).ToList();
                    var before = saving;
                    async Task Save()
                    {
                        try { await before; } catch (Exception) { /* that click reported its own failure */ }
                        await _host.SaveDescriptionAsync(_key, next, names, [], CancellationToken.None);
                    }
                    var mine = Save();
                    saving = mine;
                    try { await mine; return true; }
                    catch (Exception ex)
                    {
                        Failed("Couldn't save the checklist: " + (ex is HttpRequestException ? "can't reach Jira. " : "") + ex.Message);
                        _ = LoadAsync(analyze: false, redraw: true); // show what Jira holds now
                        return false;
                    }
                }
                var drawn = DescriptionView.Build(blocks, new DescriptionView.Context(
                    s => FormattedText(s, i.Attachments ?? [], unnamed, unnamedFiles, cursor, highlight: true, refs: refs), App.OpenIssue, LinkPill, Check));
                var shown = Clamp(drawn, _panel ? 420 : 640);
                var jira = CrewButton("\uE943", "Jira text", text: true);
                jira.Click += (_, _) =>
                {
                    var toRaw = raw.Visibility == Visibility.Collapsed;
                    raw.Visibility = toRaw ? Visibility.Visible : Visibility.Collapsed;
                    shown.Visibility = toRaw ? Visibility.Collapsed : Visibility.Visible;
                    ((TextBlock)((StackPanel)jira.Content).Children[1]).Text = toRaw ? "CREW VIEW" : "JIRA TEXT";
                };
                tools.Children.Add(jira);
                body.Children.Add(shown);
                body.Children.Add(raw);
            }
            foreach (var a in placed.Loose) refs.Add(a);
            if (i.Description.Length == 0 && refs.Files.Count == 0) body.Children.Add(Text("No description.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
            if (refs.Row() is { } row) body.Children.Add(row);
            tools.Children.Add(edit);
            return card;
        }

        var box = new TextBox
        {
            PlaceholderText = "Describe the work. Paste, drop or attach screenshots and files to add them.",
            AcceptsReturn = true, // before Text: a single-line TextBox keeps only the first line of what it's given
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 140,
            MaxHeight = 480,
            Padding = new Thickness(10, 7, 10, 7),
        };
        box.Text = editing.Text;
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        ActionControls.Calm(box);
        // @ suggests people, channels and branches, as in a comment; saving turns @handles into Jira mentions.
        MentionPopup.Attach(box, () => _host.Settings.Team, () => _host.Settings.DiscordChannels, () => _host.Settings.BaseBranches);
        box.TextChanged += (_, _) => _editing = (box.Text, editing.Images);
        var error = Text("", "CaptionTextBlockStyle", "SystemFillColorCriticalBrush");
        error.Visibility = Visibility.Collapsed;
        void ShowError(string s) { error.Text = s; error.Visibility = s.Length == 0 ? Visibility.Collapsed : Visibility.Visible; }

        // A pasted or dropped image goes in at the caret as "[image: name]" (other files as "[file: name]"), uploaded on save.
        void InsertImages(IReadOnlyList<UploadFile> files)
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            var tokens = new List<string>();
            foreach (var f in files)
            {
                var named = f with { FileName = CommentService.UploadName(f.FileName, stamp, editing.Images.Count) };
                editing.Images.Add(named);
                tokens.Add(CommentService.IsImage(named.FileName) ? Crew.Core.Jira.Adf.ImageToken(named.FileName) : Crew.Core.Jira.Adf.FileToken(named.FileName));
            }
            var insert = string.Join("\n", tokens);
            var at = box.SelectionStart;
            box.SelectedText = insert;
            box.SelectionStart = at + insert.Length;
            box.SelectionLength = 0;
        }
        box.Paste += async (_, e) =>
        {
            e.Handled = true;
            try
            {
                var (pasted, plain) = await Images.ReadPasteAsync(Windows.ApplicationModel.DataTransfer.Clipboard.GetContent(), anyFile: true);
                if (pasted.Count > 0) { InsertImages(pasted); return; }
                if (string.IsNullOrEmpty(plain)) return;
                PasteText(box, plain, InsertImages); // a long paste can become an attached file
            }
            catch (Exception ex) { ShowError("Couldn't paste: " + ex.Message); }
        };
        ActionControls.AcceptImageDrops(card, InsertImages, ShowError, anyFile: true);
        // Attach: pick files, in at the caret like a paste. Where the Edit button was, while editing.
        var attach = IconButton("\uE723", "Attach files");
        Grid.SetColumn(attach, 1);
        header.Children.Add(attach);
        attach.Click += async (_, _) =>
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
            picker.FileTypeFilter.Add("*");
            try
            {
                var picked = await picker.PickMultipleFilesAsync();
                if (picked.Count > 0) InsertImages(await Images.FromItemsAsync(picked, anyFile: true));
                box.Focus(FocusState.Programmatic);
            }
            catch (Exception ex) { ShowError("Couldn't attach: " + ex.Message); }
        };

        var save = CrewButton("\uE74E", "Save", primary: true);
        var cancel = CrewButton("\uE711", "Cancel", text: true);
        cancel.Click += (_, _) =>
        {
            _editing = null;
            ReplaceCard(card, DescriptionCard(i, placed));
        };
        save.Click += async (_, _) =>
        {
            save.IsEnabled = cancel.IsEnabled = box.IsEnabled = false;
            ShowError("");
            try
            {
                var names = (i.Attachments ?? []).Select(a => a.FileName).ToList();
                await _host.SaveDescriptionAsync(_key, box.Text, names, editing.Images, CancellationToken.None);
                _editing = null;
                WindowHelpers.Toast(_title, "Description saved");
                await LoadAsync(analyze: false, redraw: true);
            }
            catch (Exception ex)
            {
                ShowError("Couldn't save: " + (ex is HttpRequestException ? "can't reach Jira. " : "") + ex.Message);
                save.IsEnabled = cancel.IsEnabled = box.IsEnabled = true;
            }
        };
        body.Children.Add(box);
        body.Children.Add(LinksUnder(box));
        body.Children.Add(Text("**bold**, `code`, - lists, 1. lists and ```code blocks``` become Jira formatting. Headings and tables are saved as plain text; :::crew blocks show as cards in Crew.",
            "CaptionTextBlockStyle", "TextFillColorTertiaryBrush"));
        body.Children.Add(error);
        // AI: improve what's typed, or write a description from the title and comments when the box is empty.
        var ai = CrewButton("\uE945", "Improve", text: true);
        void SetAiLabel() => ((TextBlock)((StackPanel)ai.Content).Children[1]).Text = box.Text.Trim().Length == 0 ? "WRITE" : "IMPROVE";
        ai.Click += async (_, _) =>
        {
            save.IsEnabled = cancel.IsEnabled = ai.IsEnabled = box.IsEnabled = false;
            ShowError("");
            var content = ai.Content;
            ai.Content = Bone(90, 16, 4); // skeleton while the AI writes
            try
            {
                var r = await _host.WriteDescriptionAsync(_key, box.Text, CancellationToken.None);
                if (r.Text is { } written)
                {
                    box.Text = Handles.Tag(written, _host.Settings.Team).Replace("\r\n", "\n").Replace('\n', '\r');
                    box.SelectionStart = box.Text.Length;
                }
                else ShowError("AI couldn't write it: " + r.Error);
            }
            catch (Exception ex) { ShowError("AI couldn't write it: " + ex.Message); }
            finally
            {
                ai.Content = content;
                SetAiLabel();
                save.IsEnabled = cancel.IsEnabled = ai.IsEnabled = box.IsEnabled = true;
            }
        };
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { save, ai, cancel } });
        box.Loaded += (_, _) => { box.Focus(FocusState.Programmatic); box.SelectionStart = box.Text.Length; };
        return card;
    }

    /// <summary>The description card swapped for its editor (or back), in place.</summary>
    private void ReplaceCard(Border old, Border replacement)
    {
        if (_descSlot is { } slot && slot.Child == old) slot.Child = replacement;
    }

    /// <summary>The type icon, the key in a code font and a small copy button (copies the key).</summary>
    private UIElement KeyLabel()
    {
        _typeIcon.Foreground = Theme.B(Theme.Current.Info);
        _typeIcon.VerticalAlignment = VerticalAlignment.Center;
        var key = new TextBlock
        {
            Text = _key,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"),
            FontSize = 14,
            Foreground = Brush("TextFillColorSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var copy = IconButton(new FontIcon { Glyph = "\uE8C8", FontSize = 13 }, "Copy key");
        copy.Width = copy.Height = 28;
        copy.CornerRadius = new CornerRadius(14);
        copy.VerticalAlignment = VerticalAlignment.Center;
        copy.Click += (_, _) =>
        {
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(_key);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            WindowHelpers.Toast(copy, "Key copied");
        };
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { _typeIcon, key,
            // Copy and Rename: a pair of small actions on the key, close together.
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0, VerticalAlignment = VerticalAlignment.Center, Children = { copy, RenameButton() } } } };
    }

    private readonly ParentPicker _parentPicker = new();
    private bool _parentWired;
    private string _currentParent = "";

    private void WireParent()
    {
        if (_parentWired) return;
        _parentWired = true;
        _parentPicker.Changed += async key =>
        {
            if (key.Equals(_currentParent, StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                await _host.SetParentAsync(_key, key.Length > 0 ? key : null, CancellationToken.None);
                _currentParent = key;
                Done(key.Length > 0 ? $"{_key} now belongs to {key}." : $"{_key} has no epic now.");
            }
            catch (Exception ex) { Failed("Couldn't change the epic: " + ex.Message); }
        };
    }

    private readonly GridPicker _priorityPicker = new();
    private bool _priorityWired;
    private string? _currentPriority;

    private void WirePriority()
    {
        if (_priorityWired) return;
        _priorityWired = true;
        _priorityPicker.Changed += async name =>
        {
            if (name.Length == 0 || name.Equals(_currentPriority, StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                await _host.SetPriorityAsync(_key, name, CancellationToken.None);
                Done($"{_key} priority set to {name}.");
            }
            catch (Exception ex) { Failed("Couldn't change the priority: " + ex.Message); }
        };
    }

    private readonly GridPicker _typePicker = new();
    private bool _typeWired;

    private void WireType()
    {
        if (_typeWired) return;
        _typeWired = true;
        _typePicker.Changed += async name =>
        {
            if (name.Length == 0 || name.Equals(_ctx?.Issue.Type, StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                await _host.SetTypeAsync(_key, name, CancellationToken.None);
                Done($"{_key} is now: {name}.");
            }
            catch (Exception ex) { Failed("Couldn't change the type: " + ex.Message); }
        };
    }

    /// <summary>A sub-task lives under its parent: Jira doesn't turn it into another type with an edit (nor the other way).</summary>
    private static bool IsSubtask(string? type) => (type ?? "").Contains("sub", StringComparison.OrdinalIgnoreCase);

    internal static string PriorityGlyph(string name) => name.ToLowerInvariant() switch
    {
        "highest" or "blocker" or "critical" => "\uE74A", // up arrow
        "high" => "\uE70E",                               // chevron up
        "low" => "\uE70D",                                // chevron down
        "lowest" or "trivial" => "\uE74B",                // down arrow
        _ => "\uE738",                                    // dash: medium
    };
}
