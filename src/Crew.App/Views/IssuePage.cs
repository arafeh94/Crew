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
public record IssuePreview(string Summary, string? Type, string Status, TimeSpan InStatus, string? Priority, string? Assignee = null);

/// <summary>
/// One issue, shown in a tab of the main window: the facts (description, comments, history) and manual actions on
/// the left, with AI summary + health + suggested actions (from the supported list) in a side panel on the right.
/// </summary>
public sealed class IssuePage
{
    private readonly AppHost _host = AppHost.Instance;
    private readonly string _key;
    private readonly TextBlock _title = Text("", "SubtitleTextBlockStyle");
    /// <summary>Under the title: status, assignee and priority as chips (status and assignee jump to the Assign card).</summary>
    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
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
        _composer ??= ActionControls.Build(new ActionSpec(SupportedActions.Comment, "Post comment", null, "", null, null), _key, null, Done, null, primary: false, bare: true);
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
    private readonly StackPanel _facts = new() { Spacing = 16 };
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
    public IssuePage(string key, Action back, bool panel = false, Action? openTab = null, IssuePreview? preview = null)
    {
        _key = key.ToUpperInvariant();
        _back = back;
        _panel = panel;
        _openTab = openTab;
        _preview = preview;
        Root = panel ? PanelLayout() : Layout();
        if (preview is { } p)
        {
            _title.Text = p.Summary;
            RenderChips(p.Type, p.Status, p.Assignee, p.Priority);
        }
        // Skeleton for the facts until the issue is read.
        foreach (var lines in new[] { 5, 4, 3 })
            _facts.Children.Add(Card(new StackPanel { Spacing = 12, Children = { Bone(120, 20, 5), SkeletonLines(lines) } }));
        // Filled right after it shows, not during the click that opened it: drawing a remembered issue (comments,
        // people, git) inside the click held the tab switch for a second or two.
        Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()
            .TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _ = LoadAsync(analyze: !panel));

        // Changed from anywhere in Crew (the board's >> move, an assign, a comment): a move shows its new status at
        // once; then the issue is read again and the cards are redrawn only if something in them changed.
        void OnChanged(string changed, string? status)
        {
            if (changed != _key) return;
            App.RunOnUi(() =>
            {
                if (status is not null && _ctx is { } c && c.Issue.Status != status)
                {
                    _ctx = c with { Issue = c.Issue with { Status = status, StatusCategoryChanged = DateTimeOffset.UtcNow } };
                    RenderMeta(_ctx.Issue);
                }
                _ = LoadAsync(analyze: false);
            });
        }
        if (Root is FrameworkElement fe)
        {
            fe.Loaded += (_, _) => { _host.IssueChanged -= OnChanged; _host.IssueChanged += OnChanged; };
            fe.Unloaded += (_, _) => _host.IssueChanged -= OnChanged;
        }
    }

    /// <summary>The side panel's sections, for its tabs (null until drawn).</summary>
    private FrameworkElement? _secDetails, _secPeople, _secComments, _secGit, _secHistory;

    /// <summary>The side panel: key with open-in-tab and close, title, status line, tabs, then the issue's facts.</summary>
    /// <summary>
    /// "Plan with Claude", full width: the branch dialog (an existing branch is kept), then the coding agent from
    /// Settings in plan mode. On the issue tab and in the home page's side panel alike. Clicked before the issue has
    /// loaded, its label fades into a spinner and the dialog opens by itself once the issue is here.
    /// </summary>
    private const string PlanIdle = "PLAN WITH CLAUDE";

    /// <summary>The Plan buttons on screen (the tab's and the side panel's): their label and their spinning icon.</summary>
    private readonly List<(Button Button, LiquidMorphText Label, Action<bool> Spin)> _planButtons = [];
    private bool _planning;

    private Button PlanButton()
    {
        var plan = CrewButton("", "Plan with Claude", primary: true);
        var icon = ClaudeIcon();
        var iconFe = (FrameworkElement)icon;
        iconFe.Width = 14;
        iconFe.Height = 14;
        var rotate = new RotateTransform();
        iconFe.RenderTransform = rotate;
        iconFe.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);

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

        // The icon turns once every 1.6 s while busy, then eases back upright.
        var spinClock = new System.Diagnostics.Stopwatch();
        var turn = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = 0, To = 360, Duration = TimeSpan.FromMilliseconds(1600),
            RepeatBehavior = Microsoft.UI.Xaml.Media.Animation.RepeatBehavior.Forever,
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(turn, rotate);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(turn, "Angle");
        var spin = new Microsoft.UI.Xaml.Media.Animation.Storyboard { Children = { turn } };
        void Spin(bool on)
        {
            if (!new Windows.UI.ViewManagement.UISettings().AnimationsEnabled) return;
            if (on) { spinClock.Restart(); spin.Begin(); return; }
            if (!spinClock.IsRunning) return;
            var angle = spinClock.Elapsed.TotalMilliseconds % 1600 / 1600 * 360;
            spinClock.Reset();
            spin.Stop();
            var back = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
            {
                From = angle, To = 360, Duration = TimeSpan.FromMilliseconds(250 + (360 - angle) / 360 * 350),
                EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut },
            };
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(back, rotate);
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(back, "Angle");
            var settle = new Microsoft.UI.Xaml.Media.Animation.Storyboard { Children = { back } };
            settle.Completed += (_, _) => { settle.Stop(); rotate.Angle = 0; };
            settle.Begin();
        }

        var entry = (plan, label, (Action<bool>)Spin);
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
            OpenBranchPicker(plan, plan: true);
        };
        return plan;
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

    /// <summary>Plan with Claude's last part: the task and attachments gathered and the agent started, the button busy meanwhile.</summary>
    private void StartPlan(string project) =>
        _ = PlanBusyAsync([$"PREPARING {_key}", $"OPENING {ClaudeLauncher.Label(_host.Settings.AgentProvider).ToUpperInvariant()}"], () => StartClaudeAsync(project));

    private UIElement PanelLayout()
    {
        var open = IconButton("\uE8A7", "Open in a tab");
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
        var plan = PlanButton();
        plan.Margin = new Thickness(0, 8, 0, 2);
        var header = new StackPanel { Spacing = 4, Padding = new Thickness(12, 8, 24, 4), Children = { keyRow, TitleRow(), _chips, plan } };
        var viewer = new ScrollViewer { Content = _facts };
        var scroll = SoftScroll(viewer, 12, 8, 24, 24);
        // Same segmented tabs as the board's right column: jump to a section, follow the scroll.
        var tabs = SectionTabs(viewer, _facts,
        [
            ("", "", () => _facts), // up arrow: back to the top
            ("", "Assign", () => _secPeople),
            ("", "Comments", () => _secComments),
            ("", "Git", () => _secGit),
            ("", "History", () => _secHistory),
        ], new Thickness(12, 4, 24, 0));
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

    /// <summary>Copies a crew:// link to this issue and says so in a quick toast.</summary>
    /// <summary>
    /// Share: a menu with the issue's Jira link (clickable anywhere) and its Crew link (opens straight in Crew). Each is
    /// copied as a Markdown link, [url](url), and as an HTML link, so chat and mail apps paste it clickable.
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
                data.SetText($"[{link}]({link})");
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

    private UIElement Layout()
    {
        var open = IconButton("\uE8A7", "Open in Jira");
        open.Click += async (_, _) => await WindowHelpers.OpenLinkAsync(new Uri(_host.Settings.IssueUrl(_key)));
        var claude = IconButton(ClaudeIcon(), "Open with Claude");
        claude.Click += async (_, _) => await OpenWithClaudeAsync(claude);
        var branch = IconButton(BranchIcon(), "Create git branch");
        branch.Click += (_, _) => OpenBranchPicker(branch);
        var plan = PlanButton();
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
        var titles = new StackPanel { Spacing = 4, Children = { keyRow, TitleRow(), _chips } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Top, Children = { WidgetRow().Root, branch, claude, reanalyze, ShareButton(), open } };
        Grid.SetColumn(buttons, 1);
        header.Children.Add(titles);
        header.Children.Add(buttons);

        // The AI summary and suggested actions: a narrower side panel on the right.
        var right = SoftScroll(new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 16,
                Children =
                {
                    plan,
                    Card(new StackPanel { Spacing = 10, Children = { Text("AI summary", "SubtitleTextBlockStyle"), _ai } }),
                    Card(new StackPanel { Spacing = 10, Children = { Text("Suggested actions", "SubtitleTextBlockStyle"), _suggested } }),
                },
            },
        }, 12, 8, 24, 24);
        // The issue itself on the left (main column), with the same section tabs as the side panel: jump to a
        // section, follow the scroll.
        var factsViewer = new ScrollViewer { Content = _facts };
        var factsTabs = SectionTabs(factsViewer, _facts,
        [
            ("", "", () => _facts), // up arrow: back to the top
            ("", "Assign", () => _secPeople),
            ("", "Comments", () => _secComments),
            ("", "Git", () => _secGit),
            ("", "History", () => _secHistory),
        ], new Thickness(24, 8, 12, 0));
        var factsScroll = SoftScroll(factsViewer, 24, 8, 12, 24);
        var left = new Grid();
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(factsScroll, 1);
        left.Children.Add(factsTabs);
        left.Children.Add(factsScroll);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(380) });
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
            var item = new MenuFlyoutItem { Text = duplicate ? path : FolderName(path), Icon = new FontIcon { Glyph = "" } };
            item.Click += (_, _) => StartClaude(path);
            menu.Items.Add(item);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        var add = new MenuFlyoutItem { Text = "Add project folder", Icon = new FontIcon { Glyph = "" } };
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
    /// remote), the new branch's name under them, then OK. Creates it locally and on the remote, notes it on Jira,
    /// and remembers it so "Open with Claude" opens in that project on that branch.
    /// With <paramref name="plan"/> ("Plan with Claude"): a branch that already exists is used as it is, not created,
    /// then the coding agent from Settings opens in that project in plan mode with the planning prompt.
    /// </summary>
    private void OpenBranchPicker(FrameworkElement anchor, bool plan = false)
    {
        if (_ctx is null) { WindowHelpers.Toast(_title, "The issue is still loading. Try again in a moment."); return; }
        var flyout = PickerFlyout(Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight);
        var paths = _host.Settings.ProjectPaths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (paths.Count == 0)
        {
            var add = CrewButton("", "Add project");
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
        var ok = CrewButton("", "OK", primary: true);
        ok.IsEnabled = false;
        string? remote = null;
        var loads = 0;

        static ListViewItem Item(string text, string tag, string? note = null) => PickerItem(text, tag, note);
        void Refresh() => ok.IsEnabled = remote is not null && projects.SelectedItem is ListViewItem && bases.SelectedItem is ListViewItem && name.Text.Trim().Length > 0;

        async Task LoadBasesAsync(string project)
        {
            var load = ++loads;
            var previous = (bases.SelectedItem as ListViewItem)?.Tag as string ?? Branch()?.Base;
            bases.Items.Clear();
            remote = null;
            // Skeleton rows, one per base branch, while the remote is fetched.
            var widths = new[] { 46.0, 34, 58, 40, 52 };
            for (var i = 0; i < Math.Max(1, _host.Settings.BaseBranches.Count); i++)
                bases.Items.Add(new ListViewItem { IsEnabled = false, MinHeight = 0, Padding = new Thickness(12, 9, 12, 9), Content = Bone(widths[i % widths.Length], 14, 4) });
            status.Text = "";
            Refresh();
            try
            {
                var (r, list) = await Task.Run(() => Branches.BasesAsync(project, _host.Settings.BaseBranches, CancellationToken.None));
                if (load != loads) return; // another project was picked meanwhile
                remote = r;
                bases.Items.Clear();
                foreach (var (b, exists) in list)
                {
                    var item = Item(b, b, exists ? null : $"not on {r ?? "the remote"}");
                    item.IsEnabled = exists;
                    bases.Items.Add(item);
                }
                var enabled = bases.Items.OfType<ListViewItem>().Where(i => i.IsEnabled).ToList();
                bases.SelectedItem = enabled.FirstOrDefault(i => (string)i.Tag == previous) ?? enabled.FirstOrDefault();
                status.Text = r is null ? "This project has no git remote."
                    : enabled.Count == 0 ? $"None of these branches is on {r}. Change the list in Settings → Projects."
                    : "";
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
            var exists = false;
            try
            {
                exists = plan && await Task.Run(() => Branches.ExistsAsync(project, remote, branchName, CancellationToken.None));
                status.Text = exists ? $"{branchName} already exists: opening Claude on it…" : $"Creating {branchName} from {remote}/{from} and pushing it…";
                if (!exists) await Task.Run(() => Branches.CreateAsync(project, remote, branchName, from, CancellationToken.None));
            }
            catch (Exception ex)
            {
                status.Text = "Couldn't create the branch: " + ex.Message;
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
                if (plan) StartPlan(project); else StartClaude(project);
                return;
            }
            string jira;
            try
            {
                await _host.PostCommentAsync(_key, $"Branch created: {branchName} (from {from}, in {FolderName(project)}).", CancellationToken.None, null);
                jira = "noted on Jira";
            }
            catch (Exception ex) { jira = "the Jira comment failed: " + ex.Message; }
            flyout.Hide();
            if (plan) { StartPlan(project); return; }
            Done($"Branch {branchName} created from {from} in {FolderName(project)} and pushed; {jira}.");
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
        var allowed = paths.ToDictionary(p => p, p => Task.Run(() => Prs.AllowedAsync(p, CancellationToken.None)), StringComparer.OrdinalIgnoreCase);

        // Merge | ▾ : the arrow picks merge, squash or rebase; the pick is the button's action and is remembered.
        var method = Crew.Core.Git.PullRequests.Methods.Any(m => m.Id == _host.Settings.MergeMethod) ? _host.Settings.MergeMethod : "merge";
        string Label(string id) => Crew.Core.Git.PullRequests.Methods.First(m => m.Id == id).Label;
        var merge = CrewButton("\uE73E", Label(method), primary: true);
        merge.IsEnabled = false;
        merge.CornerRadius = new CornerRadius(4, 0, 0, 4);
        var arrow = CrewButton("\uE70D", "", primary: true);
        arrow.CornerRadius = new CornerRadius(0, 4, 4, 0);
        arrow.Padding = new Thickness(8, 6, 8, 6);
        arrow.Margin = new Thickness(1, 0, 0, 0);
        arrow.IsEnabled = false; // enabled with Merge, so both halves look the same
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(arrow, "Merge method");
        var methods = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        arrow.Flyout = methods;
        void SetLabel()
        {
            var look = (StackPanel)merge.Content;
            look.Children.OfType<TextBlock>().First().Text = Label(method).ToUpperInvariant();
        }
        methods.Opening += async (_, _) =>
        {
            methods.Items.Clear();
            IReadOnlySet<string>? ok = null;
            if ((projects.SelectedItem as ListViewItem)?.Tag is string project)
                try { ok = await allowed[project]; } catch (Exception) { }
            foreach (var (id, label) in Crew.Core.Git.PullRequests.Methods)
            {
                var item = new RadioMenuFlyoutItem { Text = label, GroupName = "merge-method", IsChecked = id == method, IsEnabled = ok is null || ok.Contains(id) };
                item.Click += (_, _) =>
                {
                    method = id;
                    SetLabel();
                    void Remember(CrewSettings s) => s.MergeMethod = id;
                    Remember(_host.Settings);
                    var onDisk = _host.SettingsStore.Load();
                    Remember(onDisk);
                    _host.SettingsStore.Save(onDisk);
                };
                methods.Items.Add(item);
            }
        };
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
        var mergeButton = new StackPanel { Orientation = Orientation.Horizontal, Children = { review, merge, arrow } };
        var shown = 0;

        void Refresh() => merge.IsEnabled = arrow.IsEnabled = review.IsEnabled = projects.SelectedItem is ListViewItem && (prs.SelectedItem as ListViewItem)?.Tag is string;
        SetLabel();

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

        merge.Click += async (_, _) =>
        {
            if ((projects.SelectedItem as ListViewItem)?.Tag is not string project || (prs.SelectedItem as ListViewItem)?.Tag is not string n) return;
            var pr = (await lists[project]).First(x => x.Number.ToString() == n);
            merge.IsEnabled = arrow.IsEnabled = review.IsEnabled = projects.IsEnabled = prs.IsEnabled = false;
            var mergeLook = merge.Content;
            merge.Content = Bone(70, 14, 4); // GitHub is merging
            status.Text = $"Merging #{pr.Number} into {pr.Base}…";
            var how = method;
            try { await Task.Run(() => Prs.MergeAsync(project, pr.Number, how, CancellationToken.None)); }
            catch (Exception ex)
            {
                status.Text = $"Couldn't merge #{pr.Number}: " + ex.Message;
                merge.Content = mergeLook;
                arrow.IsEnabled = projects.IsEnabled = prs.IsEnabled = true;
                Refresh();
                return;
            }
            string jira;
            try
            {
                await _host.PostCommentAsync(_key, $"Merged pull request #{pr.Number} ({pr.Head} → {pr.Base}, in {FolderName(project)}): {pr.Url}", CancellationToken.None, null);
                jira = "noted on Jira";
            }
            catch (Exception ex) { jira = "the Jira comment failed: " + ex.Message; }
            // Fetch the merge now, so the Git card reloaded by Done shows it (not 15 minutes later).
            status.Text = "Merged. Updating the Git card…";
            try { await Task.Run(() => _host.Git.FetchNowAsync(project, CancellationToken.None)); }
            catch (Exception ex) { Log.Write("git: fetch after merge failed: " + ex.Message); }
            flyout.Hide();
            Done($"Pull request #{pr.Number} merged into {pr.Base} ({Label(how).ToLowerInvariant()}); {jira}.");
        };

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

    /// <param name="force">Ask the AI even if the issue is unchanged since the saved answer ("Ask AI again").</param>
    private async Task LoadAsync(bool analyze, bool force = false)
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
                issueFirst: shown is null ? i => RenderFacts(new IssueContext(i, [], []), partial: true) : null);
        }
        catch (Exception ex)
        {
            if (_ctx is null) _ctxReady.TrySetResult(); // a Plan click waiting stops waiting
            var message = Text(ex is JiraException je ? je.Message : "Couldn't load the issue: " + ex.Message, "BodyTextBlockStyle", "SystemFillColorCriticalBrush");
            message.TextWrapping = TextWrapping.Wrap;
            if (_panel) { if (_ctx is null) { _facts.Children.Clear(); _facts.Children.Add(Card(message)); } }
            else { _ai.Children.Clear(); _ai.Children.Add(message); }
            return;
        }
        _ctx = fresh;
        _ctxReady.TrySetResult();
        if (Stamp(fresh) != shown)
        {
            RenderFacts(fresh);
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
            _suggested.Children.Add(Text("Use the actions below.", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));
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
            Child = new TextBlock { Text = text, FontSize = 11.5, FontWeight = FontWeights.SemiBold, CharacterSpacing = 40, Foreground = Theme.B(hex) },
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
                ToolTipService.SetToolTip(_title, text);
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
        if (_insight is { Unavailable: null } ins) RenderSuggested(ins); // the done suggestion shows its status
        _ = LoadAsync(analyze: false); // refresh facts and the manual pickers
    }


    /// <summary>
    /// Images pasted in Jira's editor carry no file name ("[image]"), so they are matched by order: the
    /// description, then comments oldest first, take the issue's image attachments in upload order, skipping
    /// attachments that a named image already refers to. Keys: the description string, or the comment.
    /// </summary>
    private static Dictionary<object, List<Crew.Core.Jira.JiraAttachment>> UnnamedImages(Crew.Core.Jira.IssueDetail i) =>
        Unnamed(i, Crew.Core.Jira.Adf.ImageTokens, image: true);

    /// <summary>The same for attached files that aren't pictures ("[file]" cards), from the non-image attachments.</summary>
    private static Dictionary<object, List<Crew.Core.Jira.JiraAttachment>> UnnamedFiles(Crew.Core.Jira.IssueDetail i) =>
        Unnamed(i, Crew.Core.Jira.Adf.FileTokens, image: false);

    private static Dictionary<object, List<Crew.Core.Jira.JiraAttachment>> Unnamed(Crew.Core.Jira.IssueDetail i, System.Text.RegularExpressions.Regex tokens, bool image)
    {
        var result = new Dictionary<object, List<Crew.Core.Jira.JiraAttachment>>();
        var texts = new List<(object Key, string Text)> { (i.Description, i.Description) };
        texts.AddRange(i.Comments.OrderBy(c => c.Created).Select(c => ((object)c, c.Text)));
        var named = texts.SelectMany(t => tokens.Matches(t.Text).Select(m => m.Groups["name"].Value.Trim()))
            .Where(n => n.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pool = new Queue<Crew.Core.Jira.JiraAttachment>((i.Attachments ?? [])
            .Where(a => Images.IsImage(a.FileName) == image && !named.Contains(a.FileName))
            .OrderBy(a => long.TryParse(a.Id, out var n) ? n : long.MaxValue));
        foreach (var (key, text) in texts)
        {
            var count = tokens.Matches(text).Count(m => m.Groups["name"].Value.Trim().Length == 0);
            var list = new List<Crew.Core.Jira.JiraAttachment>();
            while (count-- > 0 && pool.Count > 0) list.Add(pool.Dequeue());
            result[key] = list;
        }
        return result;
    }

    /// <summary>Jira text rendered (see <see cref="RichText.Render"/>); attachment errors show as toasts.</summary>
    private StackPanel FormattedText(string text, IReadOnlyList<Crew.Core.Jira.JiraAttachment> attachments, IReadOnlyList<Crew.Core.Jira.JiraAttachment> unnamed,
        IReadOnlyList<Crew.Core.Jira.JiraAttachment>? unnamedFiles = null) =>
        RichText.Render(text, attachments, unnamed, Failed, unnamedFiles, _key);

    /// <summary>History as a table: When | Who | Field | From → To.</summary>
    private static UIElement HistoryTable(IReadOnlyList<(Crew.Core.Jira.ChangeHistory h, Crew.Core.Jira.ChangeItem x)> items, DateTimeOffset now)
    {
        var g = new Grid { ColumnSpacing = 16, RowSpacing = 0 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });

        void Add(UIElement e, int row, int col)
        {
            Grid.SetRow((FrameworkElement)e, row);
            Grid.SetColumn((FrameworkElement)e, col);
            g.Children.Add(e);
        }
        TextBlock Cell(string t, string? brush = null, bool bold = false) => new()
        {
            Text = t,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = Brush(brush ?? "TextFillColorPrimaryBrush"),
            Margin = new Thickness(0, 6, 0, 6),
        };

        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        string[] heads = ["When", "Who", "Field", "Change"];
        for (var c = 0; c < heads.Length; c++) Add(Cell(heads[c], "TextFillColorTertiaryBrush"), 0, c);

        for (var i = 0; i < items.Count; i++)
        {
            var (h, x) = items[i];
            var row = i + 1;
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            // Row divider
            var line = new Border { Height = 1, Background = Brush("CrewDivider"), VerticalAlignment = VerticalAlignment.Top };
            Grid.SetColumnSpan(line, 4);
            Add(line, row, 0);
            Add(Cell(BoardView.Ago(h.Created, now), "TextFillColorSecondaryBrush"), row, 0);
            Add(Cell(h.Author is { } who ? Names.Short(who.DisplayName) : "Jira"), row, 1);
            Add(Cell(char.ToUpperInvariant(x.Field[0]) + x.Field[1..], "TextFillColorSecondaryBrush"), row, 2);
            var change = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            var person = x.Field.Equals("assignee", StringComparison.OrdinalIgnoreCase);
            string Value(string? v) => v is null ? "none" : person ? Names.Short(v) : v;
            change.Children.Add(Cell(Value(x.FromText), "TextFillColorSecondaryBrush"));
            change.Children.Add(new FontIcon { Glyph = "\uE72A", FontSize = 11, Foreground = Brush("TextFillColorTertiaryBrush") });
            change.Children.Add(Cell(Value(x.ToText), null, bold: true));
            Add(change, row, 3);
        }
        return g;
    }

    /// <summary>
    /// The Git card. Top right: Diff (the files the branches change, with their count; opens the Diff tab) when
    /// there is a branch, and Merge for the pull request while a branch is unmerged or the issue is in review.
    /// </summary>
    private UIElement GitCard(Crew.Core.Git.GitFacts g, IssueDetail i)
    {
        var view = GitView(g);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        if (g.Branches.Count > 0) buttons.Children.Add(DiffButton(g.Branches));
        // Merge while a branch isn't merged yet (whatever the status), or in review (the pull request may be from a
        // branch Crew can't see locally). The picker finds the issue's open pull request itself.
        if (g.Branches.Any(b => !b.Merged) || i.Status.Contains("review", StringComparison.OrdinalIgnoreCase))
        {
            var merge = CrewButton("\uE73E", "Merge");
            merge.Click += (_, _) => OpenMergePicker(merge);
            buttons.Children.Add(merge);
        }
        return buttons.Children.Count == 0 ? Card(view) : Card(new Grid { Children = { view, buttons } });
    }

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
        diff.Click += (_, _) => App.OpenDiff(_key, branches);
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

    /// <summary>What the repos say: a one-line verdict, then branches and the latest commits naming the issue.</summary>
    private static UIElement GitView(Crew.Core.Git.GitFacts g)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(Text("Git", "SubtitleTextBlockStyle"));
        if (!g.Any)
        {
            panel.Children.Add(Text($"No branch or commit mentions {g.IssueKey}.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
            foreach (var e in g.Errors) panel.Children.Add(Text(e, "CaptionTextBlockStyle", "SystemFillColorCautionBrush"));
            return panel;
        }
        var now = DateTimeOffset.UtcNow;
        foreach (var b in g.Branches.OrderByDescending(b => b.LastCommit))
        {
            var line = new TextBlock { TextWrapping = TextWrapping.Wrap, Style = Style("BodyTextBlockStyle") };
            line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = b.Name, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas") });
            line.Inlines.Add(new Microsoft.UI.Xaml.Documents.LineBreak()); // the project starts the second line
            line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = b.Repo, Foreground = Theme.B(Theme.Project(b.Repo)), FontWeight = FontWeights.SemiBold });
            line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $" · {b.State}{(b.TagList.Count > 0 ? " · tagged " + string.Join(", ", b.TagList.Count > 3 ? b.TagList.Take(3).Append($"+{b.TagList.Count - 3}") : b.TagList) : "")} · last commit {Crew.Core.Board.BoardView.Ago(b.LastCommit, now)}", Foreground = Brush("TextFillColorSecondaryBrush") });
            panel.Children.Add(line);
        }
        foreach (var c in g.Commits.OrderByDescending(c => c.At).Take(5))
        {
            var line = new TextBlock { TextWrapping = TextWrapping.Wrap, Style = Style("CaptionTextBlockStyle"), Foreground = Brush("TextFillColorSecondaryBrush") };
            line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = c.Hash[..Math.Min(8, c.Hash.Length)] + "  ", FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas") });
            // Which repo the commit is in, in its project colour (the list mixes repos).
            line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = c.Repo + "  ", Foreground = Theme.B(Theme.Project(c.Repo)), FontWeight = FontWeights.SemiBold });
            line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $"{c.Subject} · {Names.Short(c.Author)} · {Crew.Core.Board.BoardView.Ago(c.At, now)}{(c.Merged ? " · in " + string.Join(", ", c.Targets) : "")}" });
            panel.Children.Add(line);
        }
        return panel;
    }

    /// <summary>The description being edited (kept across reloads of the facts), with the images pasted into it.</summary>
    private (string Text, List<UploadFile> Images)? _editing;

    /// <summary>Description card: the formatted text with an Edit button, or the editor while editing.</summary>
    private Border DescriptionCard(IssueDetail i, IReadOnlyList<JiraAttachment> unnamed)
    {
        var body = new StackPanel { Spacing = 8 };
        var card = Card(body);
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(Text("Description", "SubtitleTextBlockStyle"));
        body.Children.Add(header);

        if (_editing is not { } editing)
        {
            var edit = IconButton("", "Edit description");
            Grid.SetColumn(edit, 1);
            header.Children.Add(edit);
            // Images pasted in Jira have no name; the editor names them so they stay where they are when saved.
            var n = 0;
            var text = Crew.Core.Jira.Adf.ImageTokens.Replace(i.Description, m =>
                m.Groups["name"].Value.Trim().Length > 0 || n >= unnamed.Count ? m.Value : Crew.Core.Jira.Adf.ImageToken(unnamed[n++].FileName));
            var files = UnnamedFiles(i).TryGetValue(i.Description, out var df0) ? df0 : [];
            var nf = 0;
            text = Crew.Core.Jira.Adf.FileTokens.Replace(text, m =>
                m.Groups["name"].Value.Trim().Length > 0 || nf >= files.Count ? m.Value : Crew.Core.Jira.Adf.FileToken(files[nf++].FileName));
            edit.Click += (_, _) =>
            {
                // TextBox lines end in "\r"; "\n" (or "\r\n") from Jira would show doubled or broken lines.
                _editing = (text.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\n', '\r'), []);
                ReplaceCard(card, DescriptionCard(i, unnamed));
            };
            body.Children.Add(i.Description.Length == 0
                ? Text("No description.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush")
                : FormattedText(i.Description, i.Attachments ?? [], unnamed, UnnamedFiles(i).TryGetValue(i.Description, out var df) ? df : []));
            return card;
        }

        var box = new TextBox
        {
            PlaceholderText = "Describe the work. Paste or drop screenshots to add them.",
            AcceptsReturn = true, // before Text: a single-line TextBox keeps only the first line of what it's given
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 140,
            MaxHeight = 480,
            Padding = new Thickness(10, 7, 10, 7),
        };
        box.Text = editing.Text;
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        ActionControls.Calm(box);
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
                var (pasted, plain) = await Images.ReadPasteAsync(Windows.ApplicationModel.DataTransfer.Clipboard.GetContent());
                if (pasted.Count > 0) { InsertImages(pasted); return; }
                if (string.IsNullOrEmpty(plain)) return;
                PasteText(box, plain, InsertImages); // a long paste can become an attached file
            }
            catch (Exception ex) { ShowError("Couldn't paste: " + ex.Message); }
        };
        ActionControls.AcceptImageDrops(card, InsertImages, ShowError);

        var save = CrewButton("", "Save", primary: true);
        var cancel = CrewButton("", "Cancel", text: true);
        cancel.Click += (_, _) =>
        {
            _editing = null;
            ReplaceCard(card, DescriptionCard(i, unnamed));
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
                await LoadAsync(analyze: false);
            }
            catch (Exception ex)
            {
                ShowError("Couldn't save: " + (ex is HttpRequestException ? "can't reach Jira. " : "") + ex.Message);
                save.IsEnabled = cancel.IsEnabled = box.IsEnabled = true;
            }
        };
        body.Children.Add(box);
        body.Children.Add(LinksUnder(box));
        body.Children.Add(Text("**bold**, `code`, - lists, 1. lists and ```code blocks``` become Jira formatting. Headings and tables are saved as plain text.",
            "CaptionTextBlockStyle", "TextFillColorTertiaryBrush"));
        body.Children.Add(error);
        // AI: improve what's typed, or write a description from the title and comments when the box is empty.
        var ai = CrewButton("", "Improve", text: true);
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

    private void ReplaceCard(Border old, Border replacement)
    {
        var at = _facts.Children.IndexOf(old);
        if (at < 0) return;
        _facts.Children[at] = replacement;
    }

    /// <summary>
    /// Assignee and reporter, under the description. The assignee is the shared people picker: picking someone
    /// (or Unassigned) reassigns the issue in Jira right away.
    /// </summary>
    /// <summary>
    /// Status, assignee, phase people and reporter, each changed right on pick (no separate button). The one
    /// place in the issue for status and assignee.
    /// </summary>
    private UIElement PeopleCard(IssueDetail i, IReadOnlyList<Crew.Core.Jira.Transition> moves)
    {
        var team = _host.Settings.Team;
        var fixedChoices = new List<(string Tag, string Label)> { ("", "Unassigned") };
        if (i.Assignee is { } a && team.All(m => m.AccountId != a.AccountId)) fixedChoices.Add((a.AccountId, a.DisplayName)); // not on the team: still shown
        var assign = _assignPicker = new PeoplePicker(pickGroups: false);
        assign.Set(fixedChoices, team, i.Assignee?.AccountId ?? "");
        var error = Text("", "CaptionTextBlockStyle", "SystemFillColorCriticalBrush");
        error.TextWrapping = TextWrapping.Wrap;
        error.Visibility = Visibility.Collapsed;
        assign.Changed += async id =>
        {
            error.Visibility = Visibility.Collapsed;
            try
            {
                if (id.Length == 0)
                {
                    await _host.UnassignAsync(_key, CancellationToken.None);
                    Done($"{_key} unassigned.");
                }
                else if (team.FirstOrDefault(m => m.AccountId == id) is { } member)
                {
                    await _host.AssignAsync(_key, member, CancellationToken.None);
                    Done($"{_key} assigned to {member.DisplayName}.");
                }
            }
            catch (Exception ex)
            {
                error.Text = "Couldn't change the assignee: " + ex.Message;
                error.Visibility = Visibility.Visible;
                Failed(error.Text);
            }
        };

        // Status: the current one, then the moves Jira allows (tiles name where each move leads).
        var status = _statusPicker = new GridPicker();
        bool Shared(Crew.Core.Jira.Transition t) => moves.Count(x => x.ToStatus.Equals(t.ToStatus, StringComparison.OrdinalIgnoreCase)) > 1;
        var statusChoices = moves.Where(t => !t.ToStatus.Equals(i.Status, StringComparison.OrdinalIgnoreCase))
            .Select(t => (t.Name, Shared(t) ? t.Name : t.ToStatus, Glyphs.Status(t.ToStatus, t.ToCategory))).ToList();
        statusChoices.Insert(0, ("", i.Status, Glyphs.Status(i.Status, i.StatusCategory)));
        status.Set(statusChoices, "");
        status.Changed += async name =>
        {
            if (name.Length == 0) return; // the current status
            error.Visibility = Visibility.Collapsed;
            try
            {
                var t = await _host.TransitionAsync(_key, name, CancellationToken.None, moves);
                Done($"{_key} moved to {t.ToStatus}.");
            }
            catch (Exception ex)
            {
                error.Text = "Couldn't change the status: " + ex.Message;
                error.Visibility = Visibility.Visible;
                Failed(error.Text);
            }
        };

        var grid = new Grid { ColumnSpacing = 16, RowSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void Add(string label, UIElement value, int row)
        {
            var l = Text(label, "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
            l.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(l, row);
            if (value is FrameworkElement fe) { fe.HorizontalAlignment = HorizontalAlignment.Left; fe.VerticalAlignment = VerticalAlignment.Center; }
            Grid.SetRow((FrameworkElement)value, row);
            Grid.SetColumn((FrameworkElement)value, 1);
            grid.Children.Add(l);
            grid.Children.Add(value);
        }
        var plus = IconButton("", "Add a phase assignee");
        var assignRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { assign.Root, plus } };
        Add("Status", status.Root, 0);
        Add("Assignee", assignRow, 1);
        Add("Reporter", Text(i.Reporter?.DisplayName ?? "Unknown", "BodyTextBlockStyle"), 2);

        // Phase people (Jira custom user fields such as QA): a row per filled field under the assignee.
        var phaseRows = new List<UIElement>();
        void ShowError(string text) { error.Text = text; error.Visibility = Visibility.Visible; }
        async Task SaveAsync(PeopleField field, IReadOnlyList<string> ids, string done)
        {
            error.Visibility = Visibility.Collapsed;
            try
            {
                await _host.SetPeopleFieldAsync(_key, field, ids, CancellationToken.None);
                _peopleFields = null;
                Done(done);
                await RenderPhases();
            }
            catch (Exception ex) { ShowError($"Couldn't change {field.Name}: " + ex.Message); }
        }
        async Task RenderPhases()
        {
            IReadOnlyList<PeopleField> fields;
            try { fields = await (_peopleFields ??= _host.PeopleFieldsAsync(_key, CancellationToken.None)); }
            catch (Exception ex) { _peopleFields = null; ShowError("Couldn't read the phase fields: " + ex.Message); return; }
            foreach (var r in phaseRows) grid.Children.Remove(r);
            phaseRows.Clear();
            while (grid.RowDefinitions.Count > 2) grid.RowDefinitions.RemoveAt(grid.RowDefinitions.Count - 1);
            var row = 2;
            foreach (var f in fields.Where(f => f.People.Count > 0))
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var chips = new StackPanel { Spacing = 4 };
                foreach (var person in f.People)
                {
                    var remove = new Button { Content = new FontIcon { Glyph = "", FontSize = 10 }, Padding = new Thickness(6), MinWidth = 0, MinHeight = 0, Background = Brush("SubtleFillColorTransparentBrush"), BorderThickness = new Thickness(0) };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(remove, $"Remove {person.DisplayName} from {f.Name}");
                    var field = f;
                    remove.Click += async (_, _) => await SaveAsync(field, field.People.Where(p => p.AccountId != person.AccountId).Select(p => p.AccountId).ToList(), $"{person.DisplayName} removed from {field.Name}.");
                    chips.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { Text(person.DisplayName, "BodyTextBlockStyle"), remove } });
                }
                var label = Text(f.Name, "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
                label.VerticalAlignment = VerticalAlignment.Top;
                label.Margin = new Thickness(0, 4, 0, 0);
                Grid.SetRow(label, row);
                Grid.SetRow(chips, row);
                Grid.SetColumn(chips, 1);
                grid.Children.Add(label);
                grid.Children.Add(chips);
                phaseRows.Add(label);
                phaseRows.Add(chips);
                row++;
            }
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            foreach (var r in grid.Children.OfType<FrameworkElement>().Where(e => !phaseRows.Contains(e) && Grid.GetRow(e) > 1)) Grid.SetRow(r, row); // reporter last
        }

        // "+": pick a phase (a people field), then a team member.
        plus.Click += async (_, _) =>
        {
            IReadOnlyList<PeopleField> fields;
            try { fields = await (_peopleFields ??= _host.PeopleFieldsAsync(_key, CancellationToken.None)); }
            catch (Exception ex) { _peopleFields = null; ShowError("Couldn't read the phase fields: " + ex.Message); return; }
            var flyout = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft };
            if (fields.Count == 0)
            {
                var none = Text("This issue has no phase fields (people fields like QA) you can edit.", "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
                none.MaxWidth = 280;
                none.TextWrapping = TextWrapping.Wrap;
                flyout.Content = none;
                flyout.ShowAt(plus);
                return;
            }
            // Two quick picks, no form: the phase (skipped when there's only one), then the person, who is added at once.
            var person = new PeoplePicker(pickGroups: false) { Placeholder = "Person" };
            PeopleField? chosen = null;
            person.Changed += async id =>
            {
                if (chosen is not { } field || team.FirstOrDefault(m => m.AccountId == id) is not { } member) return;
                if (field.People.Any(p => p.AccountId == member.AccountId)) return;
                var ids = field.Multi ? field.People.Select(p => p.AccountId).Append(member.AccountId).ToList() : [member.AccountId];
                await SaveAsync(field, ids, $"{member.DisplayName} added to {field.Name}.");
            };
            void PickPerson(PeopleField field)
            {
                chosen = field;
                person.Set([], team.Where(m => field.People.All(p => p.AccountId != m.AccountId)).ToList(), "");
                person.OpenAt(plus);
            }
            if (fields.Count == 1) { PickPerson(fields[0]); return; }
            var phase = new GridPicker(columns: 2) { Placeholder = "Phase" };
            phase.Set(fields.Select(f => (f.Id, f.Name, Glyphs.Status(f.Name))).ToList(), "");
            // The phase list closes as it's picked; the person list opens once it has gone.
            phase.Changed += id => plus.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => PickPerson(fields.First(f => f.Id == id)));
            phase.OpenAt(plus);
        };

        _ = RenderPhases();
        return Card(new StackPanel { Spacing = 8, Children = { grid, error } });
    }

    private Task<IReadOnlyList<PeopleField>>? _peopleFields;

    /// <summary>The line under the title: type · status for how long · priority · assignee · updated.</summary>
    private void RenderMeta(IssueDetail i) => RenderChips(i.Type, i.Status, i.Assignee?.DisplayName, i.Priority);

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

    private GridPicker? _statusPicker;
    private PeoplePicker? _assignPicker;

    /// <summary>
    /// Status, assignee and priority under the title, drawn like the app's picker buttons. Status and assignee
    /// open the same pickers as the Assign card (one choice, one picker) and change the issue right there.
    /// </summary>
    private void RenderChips(string? type, string status, string? assignee, string? priority)
    {
        _typeIcon.Glyph = Glyphs.Type(type ?? "task");
        _chips.Children.Clear();
        WirePriority();
        _currentPriority = priority;
        // The same picker button as the board's filters and the Assign card, sized to its content.
        var statusChip = PickerButton(new FontIcon { Glyph = Glyphs.Status(status), FontSize = 13 }, new TextBlock { Text = status });
        statusChip.Click += (_, _) => { if (_statusPicker is { } p) p.OpenAt(statusChip); };
        _chips.Children.Add(statusChip);

        var personChip = PickerButton(Avatar(assignee), new TextBlock { Text = assignee ?? "Unassigned" });
        personChip.Click += (_, _) => { if (_assignPicker is { } p) p.OpenAt(personChip); };
        _chips.Children.Add(personChip);

        // Priority: the same tile picker as status, with Jira's priorities.
        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8, Fill = Theme.B(Theme.Priority(priority)) };
        var prChip = PickerButton(dot, new TextBlock { Text = priority is { Length: > 0 } ? priority : "No priority" });
        prChip.Click += async (_, _) =>
        {
            try
            {
                var all = await _host.PrioritiesAsync(CancellationToken.None);
                _priorityPicker.Set(all.Select(n => (n, n, PriorityGlyph(n))).ToList(), all.FirstOrDefault(n => n.Equals(priority, StringComparison.OrdinalIgnoreCase)) ?? "");
                _priorityPicker.OpenAt(prChip);
            }
            catch (Exception ex) { Failed("Couldn't read the priorities: " + ex.Message); }
        };
        _chips.Children.Add(prChip);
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

    private static string PriorityGlyph(string name) => name.ToLowerInvariant() switch
    {
        "highest" or "blocker" or "critical" => "", // up arrow
        "high" => "",                               // chevron up
        "low" => "",                                // chevron down
        "lowest" or "trivial" => "",                // down arrow
        _ => "",                                    // dash: medium
    };

    /// <param name="partial">Only the issue itself is known yet: Git and History show as skeletons until they arrive.</param>
    private void RenderFacts(IssueContext ctx, bool partial = false)
    {
        var i = ctx.Issue;
        var gitLoading = partial && _host.Settings.GitRepos().Count > 0;
        static UIElement Loading() => Card(new StackPanel { Spacing = 12, Children = { Bone(90, 20, 5), SkeletonLines(3) } });
        var now = DateTimeOffset.UtcNow;
        _title.Text = i.Summary;
        // The one hover hint the lead asked for: long titles are cut with "…", so hovering shows the whole title.
        ToolTipService.SetToolTip(_title, i.Summary);
        TitleChanged?.Invoke(i.Summary);

        _facts.Children.Clear();
        _secDetails = _secPeople = _secComments = _secGit = _secHistory = null;
        var unnamed = UnnamedImages(i);
        var unnamedFiles = UnnamedFiles(i);
        _facts.Children.Add(_secDetails = DescriptionCard(i, unnamed.TryGetValue(i.Description, out var d0) ? d0 : []));
        _facts.Children.Add(_secPeople = (FrameworkElement)PeopleCard(i, ctx.Transitions));
        RenderMeta(i); // after the Assign card: the header chips open its pickers
        if (!_panel && ctx.Git is { } git) _facts.Children.Add(_secGit = (FrameworkElement)GitCard(git, i));
        else if (!_panel && gitLoading) _facts.Children.Add(_secGit = (FrameworkElement)Loading());

        var comments = new StackPanel { Spacing = 12 };
        // The heading, with a button that jumps down to the comment box (it sits under the discussion) and focuses it.
        var (commentsHead, write) = CardHeader(i.CommentTotal > i.Comments.Count ? $"Comments (latest {i.Comments.Count} of {i.CommentTotal})" : "Comments", "", "Write a comment",
            WidgetRow(ButtonPlaces.Comments).Root);
        write.Click += (_, _) => FocusComposer();
        comments.Children.Add(commentsHead);
        if (i.Comments.Count == 0) comments.Children.Add(Text("No comments yet.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
        // Like a chat: the latest 15, oldest first, so the newest sits right above the box.
        foreach (var c in i.Comments.OrderByDescending(c => c.Created).Take(15).Reverse())
        {
            var body = FormattedText(c.Text, i.Attachments ?? [], unnamed.TryGetValue(c, out var u) ? u : [], unnamedFiles.TryGetValue(c, out var uf) ? uf : []);
            comments.Children.Add(new StackPanel
            {
                Spacing = 2,
                Children = { Text($"{c.Author?.DisplayName ?? "Someone"} · {BoardView.Ago(c.Created, now)}", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"), body },
            });
        }
        AddComposer(comments); // write under the discussion, in the same card
        _facts.Children.Add(_secComments = Card(comments));
        if (_panel && ctx.Git is { } panelGit) _facts.Children.Add(_secGit = (FrameworkElement)GitCard(panelGit, i)); // the side panel: after the discussion
        else if (_panel && gitLoading) _facts.Children.Add(_secGit = (FrameworkElement)Loading());

        if (partial) { _facts.Children.Add(Loading()); return; } // history still loading

        var history = new StackPanel { Spacing = 6 };
        history.Children.Add(Text("History", "SubtitleTextBlockStyle"));
        var items = ctx.History
            .SelectMany(h => h.Items.Where(x => x.Field.ToLowerInvariant() is "status" or "assignee" or "priority" or "resolution").Select(x => (h, x)))
            .OrderByDescending(p => p.h.Created).Take(25).ToList();
        if (items.Count == 0) history.Children.Add(Text("No status or assignee changes.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
        else history.Children.Add(HistoryTable(items.Select(p => (p.h, p.x)).ToList(), now));
        _facts.Children.Add(_secHistory = Card(history));
    }
}
