using System.Diagnostics;
using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Git tab: a GUI git client for the configured repos. Across the top the repository, the branch and Pull; on
/// the left Branches (with Pull all branches at the bottom: it skips a branch that would conflict) and Stashes;
/// in the middle the picked branch, its commit graph and the picked commit's files and diff; on the right
/// the assistant (<see cref="GitAssist"/>), which knows what's on screen. Every action is the user's click, and one
/// that would conflict is undone and said (<see cref="GitWorkbench"/>). Rows are built once per branch, stash or
/// commit and changed in place.
/// </summary>
internal sealed partial class GitPage
{
    private static string? _lastRepo; // the repo shown last, while Crew runs

    // Sizes the user dragged, kept between runs (LocalState), and whether Ask Claude and the branches are folded.
    private static readonly SavedWidth LeftWidth = new("git-left-width.txt"), AiWidth = new("git-assistant-width.txt"),
        GraphHeight = new("git-graph-height.txt"), FilesWidth = new("git-files-width.txt"), AiFolded = new("git-assistant-folded.txt"),
        LeftFolded = new("git-branches-folded.txt");

    private readonly AppHost _host = AppHost.Instance;
    private readonly GitWorkbench _git = new(new ProcessGitRunner());
    private readonly GitBranches _branchOps = new(new ProcessGitRunner());
    private readonly PullRequests _prs = new(new ProcessGitRunner("gh"));
    private readonly Action<string, int> _openPr;
    private readonly Grid _root = new();

    private string _repo = "";

    /// <summary>The repository open here, by name, and its branch.</summary>
    public (string Repo, string Branch) Where => (_repo.Length > 0 ? Name(_repo) : "", _current);

    private string _current = "";
    private bool _dirty;
    /// <summary>The branches as shown: the pinned ones first (<see cref="BranchPins"/>), then git's order (<see cref="_branchesRead"/>).</summary>
    private IReadOnlyList<LocalBranch> _branches = [];
    private IReadOnlyList<LocalBranch> _branchesRead = [];
    /// <summary>The branches picked in the list (Ctrl+click adds one, Shift+click a range); always holds the selected one.</summary>
    private HashSet<string> _picked = [];
    private IReadOnlyList<RemoteBranch> _remotes = [];
    private IReadOnlyList<StashEntry> _stashes = [];
    private IReadOnlyList<BranchPull>? _lastPullAll;
    private string? _defaultBranch;
    private IReadOnlyList<string> _recent = [];
    private bool _busy, _fetched;

    // Top bar
    private readonly SearchPicker _repoPicker = new("\uE8B7", "Repositories") { GroupInLabel = false, MoreGlyph = "\uE710", MoreCloses = true, FixedWidth = 510, Surface = Theme.Current.Page };
    private readonly BranchDropdown _branchDrop = new();
    private TextBlock _repoValue = null!, _branchValue = null!, _pullValue = null!;

    // The four repositories and branches used most: the first group of their dropdowns (and Ctrl+P's order).
    private IReadOnlyList<string> _branchUses = [];
    private static readonly QuickSwitch.UseLog RepoUses = new(Path.Combine(Crew.App.Services.Paths.LocalState, "repo-uses.txt"));
    private Border _pullCell = null!, _pullFill = null!;
    private TextBlock _pullCaption = null!;
    private TextBlock _branchCaption = null!;
    private Border _branchCell = null!;
    private Border _branchFill = null!;
    private bool _canPull, _pulling, _switching;
    private double _pullFraction;
    private readonly Button _stash = CrewButton("\uE8F1", "Stash");
    /// <summary>Beside Stash: the stashes, in a flyout (design 24); its label counts them.</summary>
    private readonly Button _stashMenu = CrewButton("\uE8FD", "Stashes");
    private readonly Flyout _stashFlyout = IssuePage.PickerFlyout(FlyoutPlacementMode.BottomEdgeAlignedRight);
    private readonly TextBlock _stashEmpty = new() { Text = "No stashes. Stash puts your uncommitted changes aside.", FontSize = 13, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };

    // Left
    private readonly Segments _tabs = new([("", "Branches"), ("", "PRs"), ("", "Files")], new Thickness(0));
    private readonly TextBox _filter = new() { PlaceholderText = "Filter branches" };
    private Grid _filterBox = null!; // the filter with its icon (Parent is null until the page is on screen)
    private readonly StackPanel _branchList = new() { Spacing = 2 };
    private readonly StackPanel _stashList = new() { Spacing = 2 };
    private readonly ScrollViewer _leftScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Button _pullAll = CrewButton("\uE896", "Pull all branches");
    private readonly StackPanel _branchFoot = new() { Spacing = 8 };
    private readonly TextBlock _leftEmpty = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 16, 12, 0), Visibility = Visibility.Collapsed };
    // Each repo's rows stay in memory (GitPage.Memory.cs): coming back to a repo shows them at once.
    private Dictionary<string, BranchRow> _branchRows = [];
    private Dictionary<string, Border> _stashRows = [];

    public UIElement Root => _root;

    private static Crew.App.Services.Palette P => Theme.Current;

    /// <param name="openPr">Shows a pull request in the Pull Requests tab (the repo folder, its number).</param>
    public GitPage(Action<string, int> openPr)
    {
        _openPr = openPr;
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var top = TopBar();
        var body = new Grid();
        body.ColumnDefinitions.Add(_leftColumn);
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(_aiColumn);
        var left = _leftRoot = LeftColumn();
        var middle = _middle = MiddleColumn();
        var right = _aiHolder = AssistantColumn();
        Grid.SetColumn(middle, 1);
        Grid.SetColumn(right, 2);
        body.Children.Add(left);
        body.Children.Add(middle);
        body.Children.Add(right);
        FindLayerIn(body); // the Files search popup (Ctrl+Shift+F), over the three columns
        DoubleShift(_root); // …and a double Shift anywhere on the tab
        _root.PreviewKeyDown += NewFileKey; // Ctrl+N anywhere on the tab while Files shows: a new file
        // Every panel resizes: drag the line between two (the sizes are kept).
        _leftGrip = ResizeGrip.LeftColumn(body, () => _leftColumn, LeftWidth, 220, 600, 420, "Resize branches");
        _aiGrip = ResizeGrip.RightColumn(body, _aiColumn, 2, AiWidth, 280, 760, 440, "Resize Ask Claude");
        FoldAssistant(AiFolded.Value == 1);
        FoldBranches(LeftFolded.Value == 1);
        Grid.SetRow(body, 1);
        _root.Children.Add(top);
        _root.Children.Add(body);

        _repoPicker.Changed += tag => _ = OpenTagAsync(tag);
        _repoPicker.Opening += () => _repoPicker.Set(RepoChoices(links: true), _link?.Tag ?? _repo); // each repository's branch as it is now
        _repoPicker.More = ("Add project", App.AddProject); // under the repos: Settings → Projects, picking a folder
        _branchDrop.Opening += FillBranches;
        _branchDrop.Opening += () => _ = ReadPartsAsync(); // a branch changed outside Crew: the open list follows
        _branchDrop.ScopeChanged += FillBranches;
        _branchDrop.Picked += PickBranch;
        _branchDrop.New += NewBranch;
        _branchDrop.UseInAll += name => _ = SwitchLinkAsync(name, create: true); // made in the ones without it
        _branchDrop.Menu = BranchListMenu;
        _branchDrop.NameOf = t => GitAgent.TypedBranch(t, whole: true);
        _stash.Click += async (_, _) => await (_link is { } link ? StashLinkAsync(link.Repos) : StashAsync());
        _stashMenu.Flyout = _stashFlyout;
        _pullAll.Click += async (_, _) => await PullAllAsync();

        Repos();
        // The repo shown last (this run, or the last one: GitPlace), else the first.
        _link = Links().FirstOrDefault(l => l.Id == (_lastRepo is null ? LeftAt.Link : _lastLink)); // dropped by the open below when the repo isn't in it
        _lastLink = _link?.Id;
        if (_link is { } open) _ = FetchPartsAsync(open);
        _ = OpenRepoLoggedAsync((_lastRepo ?? LeftAt.Repo) is { } last && _host.Settings.GitRepos().Contains(last) ? last : _host.Settings.GitRepos().FirstOrDefault() ?? "");
    }

    /// <summary>The tab shown again: the repos may have changed in Settings, and the repo on disk may have moved on.</summary>
    public void Reopened()
    {
        Repos();
        RefreshLink();
        if (!_host.Settings.GitRepos().Contains(_repo)) _ = OpenRepoLoggedAsync(_host.Settings.GitRepos().FirstOrDefault() ?? "");
        else _ = RefreshAsync();
    }

    private static string Name(string path) => Path.GetFileName(path.TrimEnd('\\', '/'));

    /// <summary>A folder under the user's own as ~\… (the repository list's second line: no "C:\Users\name" on every row).</summary>
    private static string Home(string folder)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');
        return home.Length > 0 && folder.StartsWith(home, StringComparison.OrdinalIgnoreCase) ? "~" + folder[home.Length..] : folder;
    }

    private void Repos()
    {
        _repoPicker.Set(RepoChoices(links: true), _link?.Tag ?? _repo);
        _repoValue.Text = _link?.Name ?? (_repo.Length > 0 ? Name(_repo) : "No repository");
        ShowShortcuts();
    }

    /// <summary>
    /// The repositories as the dropdowns list them: each in its project colour with its initials, its name over the
    /// branch it has checked out (read from its files, so at once) and where it is; the four opened most first, under
    /// their own heading only when others follow.
    /// </summary>
    private List<SearchPicker.Choice> RepoChoices(IEnumerable<string>? leaveOut = null, bool links = false)
    {
        var linked = !links ? [] : Links().Where(l => leaveOut?.Contains(l.Tag) != true)
            .Select(l => new SearchPicker.Choice(l.Tag, l.Name, "Linked projects", Note: string.Join(", ", l.Repos.Select(Letters)), Tint: Theme.Project(l.Name), Initials: QuickSwitch.Initials(l.Name))).ToList();
        var repos = _host.Settings.GitRepos().Except(leaveOut ?? [], StringComparer.OrdinalIgnoreCase).ToList();
        var most = QuickSwitch.Grid(QuickSwitch.Rank(RepoUses.Read()), _repo, repos.Contains, repos);
        var grouped = repos.Count > most.Count || linked.Count > 0;
        SearchPicker.Choice Row(string r, string group)
        {
            var where = Home(System.IO.Path.GetDirectoryName(r.TrimEnd('\\', '/')) ?? "");
            var branch = r == _repo && _current.Length > 0 ? _current : QuickSwitch.HeadBranch(r);
            // One line each, as the branch list; the folder only when two have the same name.
            var twice = repos.Count(x => Name(x) == Name(r)) > 1;
            return new(r, Name(r), grouped ? group : null, Note: branch, Sub: twice ? where : null,
                Tint: Theme.Project(Name(r)), Initials: QuickSwitch.Initials(Name(r)));
        }
        return [.. linked, .. most.Select(r => Row(r, repos.Count > most.Count ? "Most used" : "Repositories")), .. repos.Where(r => !most.Contains(r)).Select(r => Row(r, "Others"))];
    }

    // ---- Top bar ------------------------------------------------------------------------------------------------

    private Grid TopBar()
    {
        var bar = new Grid { ColumnSpacing = 0, Padding = new Thickness(0, 0, 16, 0), BorderBrush = Theme.B(P.Border), BorderThickness = new Thickness(0, 0, 0, 1) };
        Border? repoCell = null, branchCell = null;
        (repoCell, _repoCaption, _repoValue, _, _repoIcon) = TopCell("\uE8B7", "Current repository", chevron: true, () => _repoPicker.OpenAt(repoCell!));
        (branchCell, _branchCaption, _branchValue, _branchFill, _) = TopCell("\uE8AB", "Current branch", chevron: true, () => _branchDrop.OpenAt(branchCell!));
        (_pullCell, _pullCaption, _pullValue, _pullFill, _pullIcon) = TopCell("\uE896", "Pull origin", chevron: false, () => _ = SyncAsync());
        Hint(repoCell, "Switch repository");
        ProjectMenuOn(repoCell); // right-click: its Project settings
        _branchCell = branchCell;
        // A picker's popup takes the pointer, so its block never hears it leave: unlit when the popup closes.
        _repoPicker.Closed += () => repoCell!.Background = Theme.B(P.Card, 0);
        _branchDrop.Closed += () => branchCell!.Background = Theme.B(P.Card, 0);
        var cells = new FrameworkElement[] { ShortcutsRow(), repoCell, branchCell, _pullCell, CommitCell() }; // the shortcuts open the bar
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { _stash, _stashMenu } };
        FollowRuns(actions);
        // A narrow window: Stash and Stashes keep their icons, then the blocks give up their spare width, so the
        // rest stays in view.
        void Fit()
        {
            var icons = bar.ActualWidth < 1720;
            foreach (var b in new[] { _stash, _stashMenu })
                if (b.Content is StackPanel look)
                    foreach (var t in look.Children.OfType<TextBlock>()) t.Visibility = icons ? Visibility.Collapsed : Visibility.Visible;
            // What the shortcuts and the buttons leave, shared out: the branch gets the most, its text is the longest.
            var left = bar.ActualWidth - bar.Padding.Right - cells[0].ActualWidth - actions.DesiredSize.Width - 12;
            foreach (var (c, share, min) in new[] { (repoCell!, 0.22, 250.0), (branchCell!, 0.34, 250), (_pullCell, 0.2, 250), (_commitCell, 0.24, 210) })
            {
                var most = Math.Clamp(Math.Floor(left * share), 90, 340);
                (c.MinWidth, c.MaxWidth) = (Math.Min(min, most), most);
            }
        }
        Hint(_stash, "Stash");
        Hint(_stashMenu, "Stashes");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_stash, "Stash"); // also while only their icons show
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_stashMenu, "Stashes");
        bar.SizeChanged += (_, _) => Fit();
        actions.SizeChanged += (_, _) => Fit();
        for (var i = 0; i < cells.Length; i++)
        {
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(cells[i], i);
            bar.Children.Add(cells[i]);
        }
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(actions, cells.Length + 1);
        bar.Children.Add(actions);
        return bar;
    }

    /// <summary>
    /// A block of the top bar (repository, branch, pull): the whole block is the button. Its icon on a tinted tile,
    /// the caption over the value, and a chevron when it opens a list; it lights on hover. Its fill (hidden) shows
    /// progress across the whole block.
    /// </summary>
    private static (Border Root, TextBlock Caption, TextBlock Value, Border Fill, FontIcon Icon) TopCell(string glyph, string caption, bool chevron, Action click,
        double minWidth = 250)
    {
        var p = P;
        var tile = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(9),
            Background = Theme.Soft(p.Accent),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var icon = new FontIcon { Glyph = glyph, FontSize = 15, Foreground = Theme.B(p.AccentText) };
        tile.Child = icon;
        var value = new TextBlock { FontSize = 14.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Theme.B(p.Text1) };
        var captionText = DescriptionView.Caps(caption, p.Text3);
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { captionText, value } };
        var grid = new Grid { ColumnSpacing = 12, Margin = new Thickness(16, 10, 18, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(text, 1);
        grid.Children.Add(tile);
        grid.Children.Add(text);
        if (chevron)
        {
            var down = new FontIcon { Glyph = "\uE70D", FontSize = 11, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(down, 2);
            grid.Children.Add(down);
        }
        var fill = new Border
        {
            Background = Theme.Soft(p.Accent),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            RenderTransformOrigin = new Windows.Foundation.Point(0, 0.5),
            RenderTransform = new Microsoft.UI.Xaml.Media.ScaleTransform { ScaleX = 0 },
        };
        var card = new Border
        {
            MinWidth = minWidth,
            MaxWidth = 340,
            Background = Theme.B(p.Card, 0),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new Grid { Children = { fill, grid } },
        };
        var root = Pressable(card, click);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(root, caption);
        return (root, captionText, value, fill, icon);
    }

    /// <summary>While pulling, the Pull block fills from the left (as GitHub Desktop's does) and says git's step.</summary>
    private void ShowPulling(bool on)
    {
        _pulling = on;
        _pullFraction = 0;
        _pullCaption.Text = (on ? "Pulling origin" : "Pull origin").ToUpperInvariant();
        _pullFill.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        ((Microsoft.UI.Xaml.Media.ScaleTransform)_pullFill.RenderTransform).ScaleX = 0;
        if (!on)
        {
            ShowTop();
            return;
        }
        _pullValue.Foreground = Theme.B(P.Text1);
        ShowPull(new GitProgress("Starting…", 0.04));
    }

    /// <summary>One step of the pull: its words, and the fill moved on (never back).</summary>
    private void ShowPull(GitProgress step)
    {
        if (!_pulling || step.Fraction < _pullFraction) return;
        _pullFraction = step.Fraction;
        _pullValue.Text = step.Text;
        Grow(_pullFill, step.Fraction, 220);
    }

    /// <summary>A top-bar block's fill grows to <paramref name="to"/> (0–1) over <paramref name="ms"/>, easing out.</summary>
    private static Microsoft.UI.Xaml.Media.Animation.Storyboard Grow(Border fill, double to, int ms)
    {
        var grow = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            To = to,
            Duration = TimeSpan.FromMilliseconds(ms),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.QuadraticEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut },
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(grow, fill.RenderTransform);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(grow, "ScaleX");
        var story = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        story.Children.Add(grow);
        story.Begin();
        return story;
    }

    /// <summary>
    /// Switching: the branch block fills as git works (git says nothing on a switch, so the fill eases towards the end
    /// on its own and finishes when the switch and the read after it are done), "Switching branch" over the target.
    /// </summary>
    private void ShowSwitching(string? to)
    {
        _switching = to is not null;
        _branchCaption.Text = (to is null ? "Current branch" : "Switching branch").ToUpperInvariant();
        var scale = (Microsoft.UI.Xaml.Media.ScaleTransform)_branchFill.RenderTransform;
        if (to is null)
        {
            var done = Grow(_branchFill, 1, 160);
            done.Completed += (_, _) => { if (!_switching) { _branchFill.Visibility = Visibility.Collapsed; scale.ScaleX = 0; } };
            ShowTop();
            return;
        }
        _branchValue.Text = to;
        scale.ScaleX = 0.06;
        _branchFill.Visibility = Visibility.Visible;
        Grow(_branchFill, 0.85, 2600);
    }

    // ---- Left column --------------------------------------------------------------------------------------------

    // The branches and stashes fold to a strip on the left edge (kept between runs), as Ask Claude does on the right.
    private readonly ColumnDefinition _leftColumn = new();
    private Grid _leftPanel = null!;
    private FrameworkElement _leftRoot = null!;
    private Border _leftStrip = null!;
    private ResizeGrip? _leftGrip;

    /// <summary>Folds the branch panel to its strip (the middle takes the room) or opens it at its kept width.</summary>
    private void FoldBranches(bool fold)
    {
        _leftPanel.Visibility = fold ? Visibility.Collapsed : Visibility.Visible;
        _leftStrip.Visibility = fold ? Visibility.Visible : Visibility.Collapsed;
        if (_leftGrip is not null) _leftGrip.Visibility = _leftPanel.Visibility;
        _leftColumn.Width = fold ? GridLength.Auto : ResizeGrip.ColumnWidth(LeftWidth, 320, 220, 600);
    }

    private Grid LeftColumn()
    {
        var col = new Grid { BorderBrush = Theme.B(P.Border), BorderThickness = new Thickness(0, 0, 1, 0) };
        col.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        col.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        col.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        col.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        // The tabs, and at their end the arrow that folds the panel.
        var tabsRow = new Grid { ColumnSpacing = 4, Margin = new Thickness(12, 12, 8, 8) };
        tabsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tabsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var fold = FoldButton(toLeft: true, "Fold branches", () => { FoldBranches(true); LeftFolded.Save(1); });
        Grid.SetColumn(fold, 1);
        tabsRow.Children.Add(_tabs.Root);
        tabsRow.Children.Add(fold);
        var filter = _filterBox = SearchField(_filter);
        filter.Margin = new Thickness(12, 0, 12, 8);
        _leftEmpty.Foreground = Theme.B(P.Text3);
        _branchOwn.Children.Add(_branchList);
        _branchOwn.Children.Add(_leftEmpty);
        _leftScroll.Content = _branchHome = new StackPanel { Padding = new Thickness(8, 0, 8, 12), Children = { _branchParts, _branchOwn } };
        _stashEmpty.Foreground = Theme.B(P.Text3);
        _stashFlyout.Content = new StackPanel
        {
            Width = 420,
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = "Stashes", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(P.Text1), Margin = new Thickness(0, 0, 0, 2) },
                _stashEmpty,
                new ScrollViewer { MaxHeight = 460, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _stashList },
            },
        };
        _pullAll.HorizontalAlignment = HorizontalAlignment.Left;
        _branchFoot.Padding = new Thickness(16, 12, 16, 14);
        _branchFoot.BorderBrush = Theme.B(P.Border);
        _branchFoot.BorderThickness = new Thickness(0, 1, 0, 0);
        // Pull all, and at the row's end a (!) whose hint says what it does.
        var pullRow = new Grid();
        pullRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pullRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var hint = HintIcon("Brings every local branch up to date with origin. A branch that would conflict is skipped and left as it was.");
        Grid.SetColumn(hint, 1);
        pullRow.Children.Add(_pullAll);
        pullRow.Children.Add(hint);
        _branchFoot.Children.Add(pullRow);
        Grid.SetRow(filter, 1);
        Grid.SetRow(_leftScroll, 2);
        Grid.SetRow(_branchFoot, 3);
        col.Children.Add(tabsRow);
        col.Children.Add(filter);
        col.Children.Add(_leftScroll);
        col.Children.Add(_branchFoot);
        PrColumn(col);
        DirColumn(col);
        _tabs.Picked += _ => { ShowLeft(); PlaceChanged(); };
        _filter.TextChanged += (_, _) =>
        {
            ArrangeBranches();
            ShowParts(); // a linked project's other repositories are filtered too
        };
        if (LeftAt.Left is > 0 and <= FilesTab) _tabs.Select(LeftAt.Left); // the left tab as it was left
        ShowLeft();
        _leftPanel = col;
        var mark = BranchIcon();
        mark.Width = mark.Height = 16;
        mark.Foreground = Theme.B(P.AccentText);
        _leftStrip = FoldedStrip("\uEA5B", mark, "Open branches", new Thickness(12, 12, 0, 12), () => { FoldBranches(false); LeftFolded.Save(0); });
        return new Grid { Children = { col, _leftStrip } };
    }

    /// <summary>The picked left tab (Branches, PRs, Files): its kept list shows, the others hide (nothing is rebuilt).</summary>
    private void ShowLeft()
    {
        var (branches, prs, files) = (_tabs.Selected == 0, _tabs.Selected == 1, _tabs.Selected == FilesTab);
        static Visibility Shown(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
        _leftScroll.Visibility = _branchFoot.Visibility = _filterBox.Visibility = Shown(branches);
        _prHead.Visibility = _prScroll.Visibility = Shown(prs);
        _dirHead.Visibility = _dirBody.Visibility = Shown(files);
        // Another tab is the way back from a pull request to the graph: the PR view has no close of its own beside it.
        if (!prs && _prShown is not null) ClosePrView();
        CloseWorkDiff();
        ShowFileCover(files); // the open files belong to Files: hidden (kept) while another tab shows
        WatchWhile(files);
        if (prs)
        {
            ArrangePrs();
            _ = LoadPrsAsync();
        }
        if (files) _ = LoadDirAsync();
    }

    private void Empty(string text)
    {
        _leftEmpty.Text = text;
        _leftEmpty.Visibility = Visibility.Visible;
    }

    private sealed class BranchRow
    {
        public required Border Root { get; init; }
        public required Grid Mark { get; init; }
        public required IconElement Icon { get; init; }
        public required TextBlock Name { get; init; }
        public required Border Current { get; init; }
        public required TextBlock Meta { get; init; }
        /// <summary>"#921 into dev" and its status, when the branch has an open pull request (design 26).</summary>
        public required StackPanel PrLine { get; init; }
        public required TextBlock Counts { get; init; }
        /// <summary>Where a delete is for this branch (design S5): shown in the counts' place while set.</summary>
        public required Border Chip { get; init; }
        public LocalBranch? Shown { get; set; }
    }

    /// <summary>A branch's place in a delete, on its row's chip (design S5).</summary>
    private enum RowState { None, Deleting, Deleted, Kept }

    /// <summary>Shows the rows' chips: Deleting, then Deleted (a tick), or Kept (git refused); None gives the counts back.</summary>
    private void ShowRowState(IEnumerable<string> names, RowState state)
    {
        var (text, hex, glyph) = state switch
        {
            RowState.Deleting => ("Deleting", P.AccentText, ""),
            RowState.Deleted => ("Deleted", P.SuccessText, ""),
            RowState.Kept => ("Kept", P.CriticalText, ""),
            _ => ("", P.Text3, ""),
        };
        foreach (var name in names)
        {
            if (!_branchRows.TryGetValue(name, out var row)) continue;
            row.Counts.Visibility = state == RowState.None ? Visibility.Visible : Visibility.Collapsed;
            row.Chip.Visibility = state == RowState.None ? Visibility.Collapsed : Visibility.Visible;
            if (state == RowState.None) continue;
            row.Chip.Background = Theme.Soft(hex);
            var line = (StackPanel)row.Chip.Child;
            var icon = (FontIcon)line.Children[0];
            icon.Glyph = glyph;
            icon.Foreground = Theme.B(hex);
            icon.Visibility = glyph.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            var label = (TextBlock)line.Children[1];
            label.Text = text;
            label.Foreground = Theme.B(hex);
        }
    }

    private BranchRow BuildBranchRow(string name)
    {
        var icon = BranchIcon();
        icon.Width = icon.Height = 14;
        var row = new BranchRow
        {
            Mark = PickedMark(), // a layer of its own: Pressable owns the row's background
            Icon = icon,
            Name = new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis },
            Current = Pill("current", P.AccentText),
            Meta = new TextBlock { FontSize = 11.5, Foreground = Theme.B(P.Text2), TextTrimming = TextTrimming.CharacterEllipsis },
            PrLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Margin = new Thickness(0, 3, 0, 0), Visibility = Visibility.Collapsed },
            Counts = new TextBlock { FontSize = 11.5, Foreground = Theme.B(P.Text3), VerticalAlignment = VerticalAlignment.Center },
            // The delete's chip (S5), as a Pill with an icon: built once, hidden until a delete.
            Chip = new Border
            {
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(7, 1, 8, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                    Children =
                    {
                        new FontIcon { FontSize = 10, VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { FontSize = 10.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            },
            Root = null!,
        };
        // The name gives way (…) so "current" stays whole beside it: a left-aligned grid's star column takes only what's
        // left after the pill (a horizontal StackPanel gave the name all the width it wanted and cut the pill off).
        var nameLine = new Grid { ColumnSpacing = 6, HorizontalAlignment = HorizontalAlignment.Left };
        nameLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        nameLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(row.Current, 1);
        nameLine.Children.Add(row.Name);
        nameLine.Children.Add(row.Current);
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { nameLine, row.Meta, row.PrLine } };
        var grid = new Grid { ColumnSpacing = 10, Padding = new Thickness(12, 8, 10, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 2, 0, 0);
        Grid.SetColumn(text, 1);
        Grid.SetColumn(row.Counts, 2);
        Grid.SetColumn(row.Chip, 2);
        grid.Children.Add(icon);
        grid.Children.Add(text);
        grid.Children.Add(row.Counts);
        grid.Children.Add(row.Chip);
        var card = new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(P.Card, 0), Child = new Grid { Children = { row.Mark, grid } } };
        var built = new BranchRow { Root = Pressable(card, () => ClickBranch(name)), Mark = row.Mark, Icon = icon, Name = row.Name, Current = row.Current, Meta = row.Meta, PrLine = row.PrLine, Counts = row.Counts, Chip = row.Chip };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(built.Root, "Branch " + name);
        // A double-click switches to it.
        built.Root.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            if (name != _current) _ = SwitchAsync(name);
        };
        // A name holding a Jira key ("INSTRUCT-988-…"): the name opens the issue's card, as a pull request's title does.
        if (PullRequests.IssueKeyIn(name) is { } issue)
        {
            row.Name.PointerEntered += (_, _) => row.Name.TextDecorations = Windows.UI.Text.TextDecorations.Underline;
            row.Name.PointerExited += (_, _) => row.Name.TextDecorations = Windows.UI.Text.TextDecorations.None;
            row.Name.Tapped += (_, e) =>
            {
                e.Handled = true;
                IssueDialog.Show(row.Name, issue);
            };
            row.Name.DoubleTapped += (_, e) => e.Handled = true; // not a switch
        }
        row.PrLine.Tapped += (_, e) =>
        {
            e.Handled = true;
            if (OpenPrOf(name) is { } pr) ShowPrOfBranch(pr);
        };
        ShowRowPr(built, name);
        var menu = new MenuFlyout();
        menu.Opening += (_, _) => BranchMenu(menu, name);
        built.Root.ContextFlyout = menu;
        return built;
    }

    /// <summary>
    /// A branch's right-click menu (design M1): Pin, then what can be done with it from here, then Update and Delete.
    /// On one of several picked branches, the menu for all of them instead (M2): Pin, Update, Delete.
    /// </summary>
    private void BranchMenu(MenuFlyout menu, string name)
    {
        menu.Items.Clear();
        MenuFlyoutItem Item(string text, string glyph, Func<Task> run) => MenuItem(text, glyph, async () => await run());
        var names = _picked.Count > 1 && _picked.Contains(name) ? _branches.Select(b => b.Name).Where(_picked.Contains).ToList() : [name];
        var many = names.Count > 1;
        string Count(int n) => many ? $" {n} branch{(n == 1 ? "" : "es")}" : "";

        var pins = BranchPins.Of(_host.Settings, _repo);
        var unpin = names.All(pins.Contains);
        menu.Items.Add(Item((unpin ? "Unpin" : "Pin") + Count(names.Count), unpin ? "\uE77A" : "\uE718", () => { PinBranches(names, !unpin); return Task.CompletedTask; }));
        if (!many)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            if (name != _current)
            {
                menu.Items.Add(Item("Switch to " + MenuName(name), "\uE8AB", () => SwitchAsync(name)));
                if (_current.Length > 0) menu.Items.Add(Item($"Merge into {MenuName(_current)}", "\uE8C8", () => MergeAsync(name, _branchRows.TryGetValue(name, out var r) ? r.Root : (FrameworkElement)_root)));
            }
            // Compare with: this branch's changes against another (as a pull request between them would show), in a tab.
            var against = new[] { _selBranch, _current }.Concat(pins).OfType<string>()
                .Where(o => o.Length > 0 && o != name && _branches.Any(x => x.Name == o)).Distinct(StringComparer.Ordinal).ToList();
            if (against.Count > 0)
            {
                var compare = new MenuFlyoutSubItem { Text = "Compare with", Icon = new FontIcon { Glyph = "\uE8A0" } };
                foreach (var other in against) compare.Items.Add(MenuItem(MenuName(other), () => App.OpenCompare(Name(_repo), name, other)));
                menu.Items.Add(compare);
            }
            menu.Items.Add(Item("Create pull request", "\uE710", () => { CreatePr(_branchRows.TryGetValue(name, out var r) ? r.Root : _root, name); return Task.CompletedTask; }));
            menu.Items.Add(Item("New branch\u2026", "\uE710", () => { NewBranchFlyout(name).ShowAt(_branchRows.TryGetValue(name, out var r) ? r.Root : _root); return Task.CompletedTask; }));
            // Push to origin (design 27): any branch, checked out or not; one with no upstream gets one. Greyed with nothing to push.
            var b = _branches.FirstOrDefault(x => x.Name == name);
            var push = Item("Push to origin" + (b is { Ahead: > 0 } ? $"  \u2191{b.Ahead}" : ""), "\uE898", () => RunAsync($"Pushed {name} to origin", ct => _git.PushBranchAsync(_repo, name, ct)));
            push.IsEnabled = b is not null && (b.Upstream is null || b.UpstreamGone || b.Ahead > 0);
            menu.Items.Add(push);
        }
        var chosen = _branches.Where(b => names.Contains(b.Name)).ToList();
        var update = chosen.Where(Updatable).Select(b => b.Name).ToList();
        var delete = chosen.Where(Deletable).Select(b => b.Name).ToList();
        if (update.Count + delete.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        if (update.Count > 0) menu.Items.Add(Item("Update" + Count(update.Count), "\uE896", () => UpdateBranchesAsync(update)));
        if (delete.Count > 0)
        {
            menu.Items.Add(Danger(Item(many ? "Delete" + Count(delete.Count) : _link is null ? "Delete branch" : "Delete in " + Name(_repo), "\uE74D", () => DeleteBranchesAsync(delete))));
        }
        if (!many && DeletableIn(name) is { Count: > 1 } everywhere)
            menu.Items.Add(Danger(Item($"Delete in {(everywhere.Count == _link!.Repos.Count ? "all " : "")}{everywhere.Count} repos", "\uE74D", () => DeleteEverywhereAsync(name))));
    }

    /// <summary>A branch name in a menu item, cut with "\u2026" so the menu keeps its width (design M1: at most 300).</summary>
    private static string MenuName(string name) => name.Length <= 20 ? name : name[..19] + "\u2026";

    /// <summary>Update pulls it from origin: it tracks a remote branch that's still there.</summary>
    private static bool Updatable(LocalBranch b) => b.Upstream is not null && !b.UpstreamGone;

    /// <summary>Not the branch checked out here or in another worktree: git can't delete it while it's in use.</summary>
    private bool Deletable(LocalBranch b) => b.Name != _current && b.Worktree.Length == 0;

    /// <summary>
    /// A click on a branch row: picks it alone and shows it. With Ctrl it joins (or leaves) the picked ones; with
    /// Shift the shown rows from the selected one to it are picked. The details keep showing the selected branch.
    /// </summary>
    private void ClickBranch(string name)
    {
        using var _ui = Crew.App.Services.UiWatch.Doing("git branch click");
        ClosePrView();
        CloseWorkDiff(); // the middle shows the branch again
        CloseAll();
        static bool Down(Windows.System.VirtualKey k) =>
            Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        var ctrl = Down(Windows.System.VirtualKey.Control);
        if (Down(Windows.System.VirtualKey.Shift) && _selBranch is { } anchor && anchor != name)
        {
            var shown = _branches.Select(b => b.Name).Where(n => _branchRows.TryGetValue(n, out var r) && r.Root.Visibility == Visibility.Visible).ToList();
            int from = shown.IndexOf(anchor), to = shown.IndexOf(name);
            if (from >= 0 && to >= 0)
            {
                if (!ctrl) _picked.Clear();
                foreach (var n in shown.Skip(Math.Min(from, to)).Take(Math.Abs(from - to) + 1)) _picked.Add(n);
                MarkSelectedBranch();
                return;
            }
        }
        if (ctrl)
        {
            if (!_picked.Add(name))
            {
                if (_picked.Count == 1) return; // the last picked one stays
                _picked.Remove(name);
                if (name == _selBranch)
                {
                    // The selected one left: another picked one shows instead.
                    _selBranch = _branches.Select(b => b.Name).First(_picked.Contains);
                    _selCommit = null;
                    ShowAskWhere();
                    _ = ShowBranchAsync(keepCommit: false, wait: true);
                }
            }
            MarkSelectedBranch();
            return;
        }
        SelectBranch(name);
    }

    /// <summary>Pins or unpins the branches: the pinned ones move to the top of the list, the others back to git's order.</summary>
    private void PinBranches(IReadOnlyList<string> names, bool pin)
    {
        if (_repo.Length == 0) return;
        _host.SaveBranchPins(_repo, names, pin);
        Log.Write($"git: {(pin ? "pinned" : "unpinned")} {string.Join(", ", names)} in {Name(_repo)}");
        _branches = BranchPins.Order(_branchesRead, BranchPins.Of(_host.Settings, _repo));
        ArrangeBranches();
    }

    private static Border Pill(string text, string hex) => new()
    {
        Background = Theme.Soft(hex),
        CornerRadius = new CornerRadius(9),
        Padding = new Thickness(7, 1, 7, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(hex) },
    };

    /// <summary>The kept branch rows updated in place, new ones built, gone ones dropped, then the filter applied.</summary>
    private void ShowBranches()
    {
        using var _ui = Crew.App.Services.UiWatch.Doing("git branch list");
        var started = Stopwatch.StartNew();
        var now = DateTimeOffset.Now;
        foreach (var b in _branches)
        {
            if (!_branchRows.TryGetValue(b.Name, out var row)) _branchRows[b.Name] = row = BuildBranchRow(b.Name);
            if (row.Shown == b) continue;
            row.Shown = b;
            row.Current.Visibility = b.Current ? Visibility.Visible : Visibility.Collapsed;
            row.Icon.Foreground = Theme.B(b.Current ? P.AccentText : P.Text2);
            var where = !b.Current && b.Worktree.Length > 0 ? " · open in another worktree" : "";
            row.Meta.Text = $"{b.Subject} · {Ago(b.At, now)}{where}";
            row.Counts.Text = b.Upstream is null ? "local" : b.UpstreamGone ? "gone" : $"↑{b.Ahead}  ↓{b.Behind}";
            row.Counts.Foreground = Theme.B(b.Behind > 0 ? P.AccentText : P.Text3);
        }
        ShowOwnRows();
        foreach (var gone in _branchRows.Keys.Except(_branches.Select(b => b.Name)).ToList())
        {
            Unplace(_branchRows[gone].Root);
            _branchRows.Remove(gone);
        }
        _picked.RemoveWhere(n => !_branchRows.ContainsKey(n));
        ArrangeBranches();
        MarkSelectedBranch();
        if (started.ElapsedMilliseconds > 30) Log.Write($"timing: git branches {_branches.Count} rows in {started.ElapsedMilliseconds} ms");
    }

    /// <summary>The pinned branches' rows, inside <see cref="_pinBox"/>.</summary>
    private readonly StackPanel _pinnedList = new() { Spacing = 2, Padding = new Thickness(4) };

    /// <summary>
    /// Design M3: "PINNED", then the pinned branches in a dashed box (as the Jira chat's), first in the branch list.
    /// Built once; hidden while no pinned branch shows.
    /// </summary>
    private StackPanel? _pinBoxPanel;

    private StackPanel PinBox()
    {
        if (_pinBoxPanel is { } built) return built;
        var dashes = new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            RadiusX = 10, RadiusY = 10,
            Stroke = Theme.B(P.Accent, 153), // 60%, as the Jira chat's dashed box
            StrokeThickness = 1,
            StrokeDashArray = [4, 3],
            IsHitTestVisible = false,
        };
        return _pinBoxPanel = new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(0, 4, 0, 8),
            Visibility = Visibility.Collapsed,
            Children =
            {
                new TextBlock { Text = "PINNED", FontSize = 11, FontWeight = FontWeights.SemiBold, CharacterSpacing = 60, Foreground = Theme.B(P.Text3), Margin = new Thickness(12, 0, 0, 0) },
                new Grid { Children = { dashes, _pinnedList } },
            },
        };
    }

    private void ArrangeBranches()
    {
        var words = _filter.Text.Trim();
        var pins = BranchPins.Of(_host.Settings, _repo).ToHashSet();
        var box = PinBox();
        Place(_pinnedList, _branches.Where(b => pins.Contains(b.Name)).Select(b => (UIElement)_branchRows[b.Name].Root).ToList());
        Place(_branchList, [box, .. _branches.Where(b => !pins.Contains(b.Name)).Select(b => (UIElement)_branchRows[b.Name].Root)]);
        foreach (var b in _branches)
            _branchRows[b.Name].Root.Visibility = words.Length == 0 || b.Name.Contains(words, StringComparison.OrdinalIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
        box.Visibility = _pinnedList.Children.Any(r => r.Visibility == Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Puts the panel's children in this order, moving only the ones out of place (a switch moves two: clearing and
    /// adding 117 rows again froze the page for a fifth of a second). A row in the other list (pinned, unpinned) moves over.
    /// </summary>
    private static void Place(Panel panel, IReadOnlyList<UIElement> order)
    {
        var kids = panel.Children;
        for (var i = 0; i < order.Count; i++)
        {
            if (i < kids.Count && ReferenceEquals(kids[i], order[i])) continue;
            var at = kids.IndexOf(order[i]);
            if (at >= 0) kids.RemoveAt(at);
            else if (order[i] is FrameworkElement { Parent: Panel other }) other.Children.Remove(order[i]);
            kids.Insert(i, order[i]);
        }
        while (kids.Count > order.Count) kids.RemoveAt(kids.Count - 1);
    }

    /// <summary>Takes a branch row off the list it's in (the pinned box or the rest).</summary>
    private static void Unplace(UIElement row)
    {
        if (row is FrameworkElement { Parent: Panel panel }) panel.Children.Remove(row);
    }

    /// <summary>Marks the picked rows. A selected branch that isn't among them (a switch, a new branch) is picked alone.</summary>
    private void MarkSelectedBranch()
    {
        using var _ui = Crew.App.Services.UiWatch.Doing("git mark branch");
        if (_selBranch is { } sel && !_picked.Contains(sel))
        {
            _picked.Clear();
            _picked.Add(sel);
        }
        foreach (var (name, row) in _branchRows)
        {
            var on = _picked.Contains(name) && !AllOpen;
            row.Mark.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // ---- Stashes ------------------------------------------------------------------------------------------------

    private void ShowStashes()
    {
        using var _ui = Crew.App.Services.UiWatch.Doing("git stash list");
        var now = DateTimeOffset.Now;
        // A linked project: every repository's, each under its name.
        var shown = _link is not { } link ? _stashes.Select(s => (Repo: _repo, Stash: (StashEntry?)s)).ToList()
            : link.Repos.Select(r => (Repo: r, All: r == _repo ? _stashes : _parts.GetValueOrDefault(r)?.Stashes ?? [])).Where(x => x.All.Count > 0)
                .SelectMany(x => x.All.Select(s => (x.Repo, Stash: (StashEntry?)s)).Prepend((x.Repo, Stash: (StashEntry?)null))).ToList();
        var count = shown.Count(x => x.Stash is not null);
        var keys = shown.Select(x => x.Repo + "|" + (x.Stash is { } s ? StashKey(s) : "")).ToList();
        foreach (var gone in _stashRows.Keys.Except(keys).ToList())
        {
            _stashList.Children.Remove(_stashRows[gone]);
            _stashRows.Remove(gone);
        }
        for (var i = 0; i < shown.Count; i++)
        {
            var (repo, s) = shown[i];
            var key = keys[i];
            if (!_stashRows.TryGetValue(key, out var row))
                _stashRows[key] = row = s is not null ? BuildStashRow(repo, s, now)
                    : new Border { Padding = new Thickness(10, 8, 10, 2), Child = DescriptionView.Caps(Name(repo), P.Text3) };
            if (s is not null) row.Tag = s.Ref; // refs move up as stashes above are dropped
            if (_stashList.Children.IndexOf(row) != i)
            {
                _stashList.Children.Remove(row);
                _stashList.Children.Insert(i, row);
            }
        }
        Relabel(_stashMenu, "\uE8FD", count > 0 ? $"Stashes ({count})" : "Stashes");
        _stashEmpty.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string StashKey(StashEntry s) => s.Message + "|" + s.At.ToUnixTimeSeconds();

    /// <summary>
    /// A stash's row: its title (what it holds, without git's "On dev:") over the branch and when, then Apply, Pop and a
    /// bin. The row lights on hover; the full message is its hint.
    /// </summary>
    private Border BuildStashRow(string repo, StashEntry s, DateTimeOffset now)
    {
        var p = P;
        var (branch, title) = s.Face();
        var card = new Border { CornerRadius = new CornerRadius(8), Background = Theme.B(p.Card2, 0), Padding = new Thickness(10, 8, 6, 8) };
        string Ref() => (string)card.Tag;
        Button Small(Button b)
        {
            b.MinHeight = 0;
            b.Height = 28;
            b.Padding = new Thickness(10, 0, 10, 0);
            b.VerticalAlignment = VerticalAlignment.Center;
            return b;
        }
        var apply = Small(CrewButton("", "Apply", text: true));
        var pop = Small(CrewButton("", "Pop"));
        var drop = ToolButton("\uE74D", "Drop");
        drop.VerticalAlignment = VerticalAlignment.Center;
        Hint(apply, "Put the changes back, keep the stash");
        Hint(pop, "Put the changes back and drop the stash");
        Hint(drop, "Drop the stash");
        apply.Click += async (_, _) => await RunAsync($"Applied {title}", ct => _git.ApplyStashAsync(repo, Ref(), ct));
        pop.Click += async (_, _) => await RunAsync($"Popped {title}", ct => _git.PopStashAsync(repo, Ref(), ct));
        drop.Click += async (_, _) =>
        {
            // Asked in the row itself, the popup staying open (its changes are gone for good once dropped).
            if (!await InlineConfirm.InPlaceAsync(card, "Drop this stash?", "Drop")) return;
            await RunAsync($"Dropped {title}", ct => _git.DropStashAsync(repo, Ref(), ct));
        };

        var icon = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(7),
            Background = Theme.Soft(p.Accent),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon { Glyph = "\uE8F1", FontSize = 13, Foreground = Theme.B(p.AccentText) },
        };
        var name = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
        var sub = new TextBlock { Text = branch.Length > 0 ? $"{branch} · {Ago(s.At, now)}" : Ago(s.At, now), FontSize = 11.5, Foreground = Theme.B(p.Text3), TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { name, sub } };
        Hint(text, s.Message);
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { apply, pop, drop } };
        Grid.SetColumn(text, 1);
        Grid.SetColumn(buttons, 2);
        row.Children.Add(icon);
        row.Children.Add(text);
        row.Children.Add(buttons);
        card.Child = row;
        Hover(card, () => card.Background = Theme.B(p.Card2), () => card.Background = Theme.B(p.Card2, 0));
        return card;
    }

    // ---- Loading ------------------------------------------------------------------------------------------------

    /// <summary>Opening a repo nobody awaits: a failure goes to the log and a toast, not nowhere.</summary>
    private async Task OpenRepoLoggedAsync(string path)
    {
        try { await OpenRepoAsync(path); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("git open " + Name(path), ex);
            Toast(_root, $"Couldn't open {Name(path)}: {First(ex.Message)}", error: true);
        }
    }

    private async Task OpenRepoAsync(string path)
    {
        var started = Stopwatch.StartNew();
        Remember();
        _repo = path;
        LinkFor(path);
        ShowRun();
        _lastRepo = path;
        if (path.Length > 0) _ = Task.Run(() => RepoUses.Add(path)); // the repository list learns what's opened most
        PlaceChanged();
        _fetched = false;
        _lastPullAll = null;
        var known = Recall(path);
        Repos();
        ShowParts();
        ShowRun();
        ShowRepoCaption();
        // Ask Claude's threads: a fault there mustn't keep the repo from showing.
        try { ResetAssistant(); }
        catch (Exception ex) { Log.Error("git assistant " + Name(path), ex); }
        ResetPrs(path);
        ResetDir(path);
        ResetCommit();
        if (path.Length == 0)
        {
            ClearMiddle();
            Empty("No git repositories yet: add your project folders in Settings → Projects.");
            return;
        }
        if (_tabs.Selected == FilesTab) _ = LoadDirAsync(); // Files on screen: its list now, not after git's read
        if (known)
        {
            // Shown before git answers, as it was left; the read below changes only what moved.
            _branchCts?.Cancel();
            _detailOf = null;
            _detail.Visibility = Visibility.Collapsed;
            ShowTop();
            ShowBranches();
            ShowStashes();
            _ = ShowBranchAsync(keepCommit: true);
            Log.Write($"timing: git {Name(path)} from memory in {started.ElapsedMilliseconds} ms");
        }
        else ClearMiddle();
        await RefreshAsync();
    }

    private Task? _refresh;
    private bool _refreshAgain;

    /// <summary>
    /// Reads the repo again (branches, stashes, what's checked out) and shows what changed. One read at a time: asked
    /// during one (another repo picked, an action done), it reads once more after it, and the caller waits for that.
    /// </summary>
    private Task RefreshAsync()
    {
        if (_repo.Length == 0) return Task.CompletedTask;
        if (_refresh is { IsCompleted: false } running)
        {
            _refreshAgain = true;
            return running;
        }
        return _refresh = RefreshLoopAsync();
    }

    private async Task RefreshLoopAsync()
    {
        do
        {
            _refreshAgain = false;
            await ReadRepoAsync();
            await ReadPartsAsync(); // a linked project's other repositories
        }
        while (_refreshAgain);
    }

    private async Task ReadRepoAsync()
    {
        if (_repo.Length == 0) return;
        var repo = _repo;
        var known = ""; // not read: then whatever the fetch finds is new
        try
        {
            var started = Stopwatch.StartNew();
            // Off the UI thread and side by side: they only read, and each git start would block the page a moment.
            var ct = CancellationToken.None;
            var stateRead = _fetched ? null : Task.Run(() => _host.Git.RemoteStateAsync(repo, ct)); // what the fetch below is compared with
            var branchesRead = Task.Run(() => _git.BranchesAsync(repo, ct));
            var stashesRead = Task.Run(() => _git.StashesAsync(repo, ct));
            var currentRead = Task.Run(() => _git.CurrentAsync(repo, ct));
            var dirtyRead = Task.Run(() => _git.DirtyAsync(repo, ct));
            var defaultRead = Task.Run(() => _git.DefaultBranchAsync(repo, ct));
            var recentRead = Task.Run(() => _git.RecentAsync(repo, 8, ct));
            var usesRead = Task.Run(() => _git.BranchUsesAsync(repo, ct));
            var remotesRead = Task.Run(() => _git.RemoteBranchesAsync(repo, ct));
            await Task.WhenAll(branchesRead, stashesRead, currentRead, dirtyRead, defaultRead, recentRead, remotesRead, usesRead);
            var (branches, stashes, current, dirty, defaultBranch, recent) =
                (branchesRead.Result, stashesRead.Result, currentRead.Result, dirtyRead.Result, defaultRead.Result, recentRead.Result);
            if (repo != _repo) return;
            var followed = _current.Length > 0 && _selBranch == _current && current.Length > 0 && current != _current; // checked out elsewhere: shown too
            (_branchesRead, _stashes, _current, _dirty, _defaultBranch, _recent) = (branches, stashes, current, dirty, defaultBranch, recent);
            _branchUses = usesRead.Result;
            _branches = BranchPins.Order(branches, BranchPins.Of(_host.Settings, repo));
            _remotes = remotesRead.Result;
            if (stateRead is not null) known = await stateRead;
            Log.Write($"git: {Name(repo)} read in {started.ElapsedMilliseconds} ms ({branches.Count} branches, {stashes.Count} stashes)");
            ShowTop();
            _ = ReadChangesAsync(); // the Commit block's count
            ShowBranches();
            ShowStashes();
            if (followed || _selBranch is null || _branches.All(b => b.Name != _selBranch)) SelectBranch(_current.Length > 0 ? _current : _branches.FirstOrDefault()?.Name);
            else await ShowBranchAsync(keepCommit: true);
            ShowAskContext(); // the chips, and an empty thread's starters, from what was just read
            if (_tabs.Selected == FilesTab) _ = LoadDirAsync(); // a commit or checkout changes the folder
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("git refresh", ex);
            Toast(_root, $"Couldn't read {Name(repo)}: {First(ex.Message)}", error: true);
        }
        if (!_fetched && repo == _repo) _ = FetchAsync(repo, known); // not awaited: the read after it waits for this one
    }

    /// <summary>Opening a repo again this soon after its last fetch asks GitHub nothing.</summary>
    private static readonly TimeSpan FetchedLately = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Once per repo opened: fetch, so ahead/behind and Pull's count are current (fetch changes no branch). The repo is
    /// read again only when the fetch brought something.
    /// </summary>
    private async Task FetchAsync(string repo, string known)
    {
        _fetched = true;
        var news = false;
        try { news = await Task.Run(() => _host.Git.FetchIfOlderAsync(repo, FetchedLately, known, CancellationToken.None)); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write($"git: fetch {Name(repo)} failed: {First(ex.Message)}"); return; }
        Log.Write($"git: fetch {Name(repo)}: {(news ? "new work, reading it again" : "nothing new")}");
        if (news && repo == _repo) await RefreshAsync();
    }

    /// <summary>The four branches used most: pinned first, then the ones switched to most (the reflog); the current one among them.</summary>
    private IReadOnlyList<string> MostUsedBranches()
    {
        var local = _branches.Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
        var ranked = BranchPins.Of(_host.Settings, _repo).Concat(QuickSwitch.Rank(_branchUses)).ToList();
        return QuickSwitch.Grid(ranked, _current, local.Contains, new[] { _defaultBranch ?? "" }.Concat(_recent));
    }

    private void ShowTop()
    {
        using var _ui = Crew.App.Services.UiWatch.Doing("git top bar");
        FillBranches();
        var cur = _branches.FirstOrDefault(b => b.Current);
        if (!_switching) _branchValue.Text = _current.Length > 0 ? _current : "Detached HEAD"; // while switching it names the target
        ShowSync(cur); // Pull origin, Push origin or Publish branch; while pulling it says the pull's step
        ShowCommit(); // the branch's name in the changed colour while changes wait
        var behind = (_link is null ? _branches : Parts().SelectMany(s => s.Branches)).Count(b => b.Behind > 0 && !b.UpstreamGone);
        ShowLinkTop(); // a linked project's blocks speak for all its repositories
        _tabs.SetLabel(0, "Branches");
        Relabel(_pullAll, "\uE896", behind > 0 ? $"Pull all branches ({behind})" : "Pull all branches");
    }

    // ---- Actions ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Runs an action (one at a time), then reads the repo again. A conflict toast offers Resolve with Claude when the
    /// operation can start again in a worktree (<paramref name="resolve"/>), else to ask the assistant; other failures
    /// say git's own words.
    /// </summary>
    private async Task RunAsync(string done, Func<CancellationToken, Task> action, string? askOnConflict = null, ResolveOp? resolve = null)
    {
        if (_busy || _repo.Length == 0) return;
        _busy = true;
        try
        {
            await action(CancellationToken.None);
            if (done.Length > 0) Toast(_root, done);
        }
        catch (GitConflictException ex)
        {
            var question = askOnConflict ?? ex.Message + " Why, and what should I do?";
            if (resolve is not null) Toast(_root, ex.Message, error: true, ("Resolve", () => _ = ResolveAsync(resolve)));
            else Toast(_root, ex.Message, error: true, ("Ask Claude", () => Ask(question)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("git action", ex);
            Toast(_root, First(ex.Message), error: true);
        }
        finally { _busy = false; }
        await RefreshAsync();
    }

    private async Task PullAsync()
    {
        if (_busy || !_canPull || _repo.Length == 0) return;
        ShowPulling(true);
        var progress = new Progress<GitProgress>(ShowPull); // made here: its reports come back on the UI thread
        await RunAsync("", async ct =>
        {
            var n = await _git.PullAsync(_repo, ct, progress);
            ShowPull(new GitProgress("Done", 1));
            Toast(_root, n == 0 ? $"{_current} is already up to date" : $"Pulled {n} commit{(n == 1 ? "" : "s")} into {_current}");
        }, $"Pulling {_current} conflicts. Which files clash, and how do I resolve it?", new ResolveOp(ResolveOp.Pull, _current, "", $"Pulling into {_current}"));
        ShowPulling(false);
    }

    private Task PushAsync() => RunAsync($"Pushed {_current}", ct => _git.PushAsync(_repo, ct));

    private Task StashAsync() => RunAsync("", async ct =>
    {
        if (!await _git.DirtyAsync(_repo, ct) && (await new ProcessGitRunner().RunAsync(_repo, ["status", "--porcelain"], ct)).Trim().Length == 0)
        {
            Toast(_root, "Nothing to stash: no uncommitted changes");
            return;
        }
        var changes = await _git.ChangesAsync(_repo, ct);
        await _git.StashAsync(_repo, StashEntry.MessageFor(changes.Select(c => c.Path).ToList()), ct);
        Toast(_root, $"Stashed {changes.Count} file{(changes.Count == 1 ? "" : "s")} from {_current}", action: ("Show", ShowStashMenu));
    });

    /// <summary>
    /// Switches to a branch. When uncommitted changes are in the way, asks what to do with them: bring them along
    /// (offered only when they won't clash, checked without changing anything), stash them, or cancel.
    /// </summary>
    private async Task SwitchAsync(string name)
    {
        if (_busy || _repo.Length == 0 || name == _current) return;
        var repo = _repo;
        var from = _current;
        // Git runs off the UI thread (starting a process blocks it a moment, a switch touches many files), and the
        // branch block fills meanwhile; it stops for the dialog when changes are in the way.
        ShowSwitching(name);
        try
        {
            bool dirty, canBring = false;
            try
            {
                dirty = await Task.Run(() => _git.DirtyAsync(repo, CancellationToken.None));
                if (dirty) canBring = await Task.Run(() => _git.CanBringChangesAsync(repo, name, CancellationToken.None));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Toast(_root, $"Couldn't switch to {name}: {First(ex.Message)}", error: true);
                return;
            }
            if (!dirty)
            {
                await RunAsync("", async ct =>
                {
                    if (await Task.Run(() => _branchOps.SwitchAsync(repo, name, ct)) is { } problem)
                        Toast(_root, $"Couldn't switch to {name}: {problem}", error: true);
                    else
                    {
                        Toast(_root, "Switched to " + name);
                        ShowCheckedOut(name);
                    }
                });
                return;
            }
            ShowSwitching(null);
            var choice = await ChangesInTheWayAsync(from, name, canBring);
            if (choice == ContentDialogResult.None) return; // Cancel: the block shows the branch still checked out
            ShowSwitching(name);
            if (choice == ContentDialogResult.Primary)
                await RunAsync($"Switched to {name} with your changes", async ct =>
                {
                    await Task.Run(() => _git.SwitchBringingAsync(repo, name, ct));
                    ShowCheckedOut(name);
                });
            else
                await RunAsync("", async ct =>
                {
                    await Task.Run(() => _git.StashAndSwitchAsync(repo, from, name, ct));
                    ShowCheckedOut(name);
                    Toast(_root, $"Switched to {name} · your changes on {from} are in Stashes", action: ("Show", ShowStashMenu));
                });
        }
        finally { if (_switching) ShowSwitching(null); }
    }

    /// <summary>Uncommitted changes in the way of a switch: Bring changes (when they won't clash), Stash changes, or Cancel.</summary>
    private async Task<ContentDialogResult> ChangesInTheWayAsync(string from, string to, bool canBring)
    {
        var p = P;
        TextBlock Line(string head, string text) => new()
        {
            TextWrapping = TextWrapping.Wrap,
            Inlines =
            {
                new Microsoft.UI.Xaml.Documents.Run { Text = head + "   ", FontWeight = FontWeights.SemiBold },
                new Microsoft.UI.Xaml.Documents.Run { Text = text, Foreground = Theme.B(p.Text2) },
            },
        };
        var body = new StackPanel { Spacing = 12, MaxWidth = 460 };
        body.Children.Add(new TextBlock { Text = $"You have uncommitted changes on {from}. What should happen to them?", TextWrapping = TextWrapping.Wrap });
        body.Children.Add(canBring
            ? Line("Bring changes", $"They come along to {to}. They don't clash with it.")
            : Line("Can't bring them", $"They clash with {to}'s own changes, so they can't come along."));
        body.Children.Add(Line("Stash changes", $"Put aside in Stashes as \"Changes left on {from}\"; {to} opens clean. Apply them from Stashes when you're back."));
        var dialog = new ContentDialog
        {
            XamlRoot = _root.XamlRoot,
            RequestedTheme = Theme.ElementTheme,
            Title = $"Switch to {to}?",
            Content = body,
            PrimaryButtonText = canBring ? "Bring changes" : "",
            SecondaryButtonText = "Stash changes",
            CloseButtonText = "Cancel",
            DefaultButton = canBring ? ContentDialogButton.Primary : ContentDialogButton.Secondary,
        };
        return await dialog.ShowAsync();
    }

    /// <summary>Merges a branch into the one checked out, asked first at the row or button it was started from.</summary>
    private async Task MergeAsync(string branch, FrameworkElement at)
    {
        if (!await InlineConfirm.AtAsync(at, $"Merge {branch} into {_current}?", "Merge", $"{branch}'s commits join {_current} (a merge commit when they went both ways). If it would conflict, nothing changes.", glyph: "\uE8C8", danger: false)) return;
        await RunAsync($"Merged {branch} into {_current}", ct => _git.MergeAsync(_repo, branch, ct), $"Merging {branch} into {_current} conflicts. Which files clash, and how do I resolve it?",
            new ResolveOp(ResolveOp.Merge, _current, branch, $"Merging {branch} into {_current}"));
    }

    private async Task PullAllAsync()
    {
        if (_busy || _repo.Length == 0) return;
        if (_link is { } link) { await PullAllLinkAsync(link); return; }
        _busy = true;
        _pullAll.IsEnabled = false;
        try
        {
            var results = await _git.PullAllAsync(_repo, CancellationToken.None);
            _lastPullAll = results;
            var pulled = results.Where(r => r.Outcome == PullOutcome.Pulled).ToList();
            var skipped = results.Where(r => r.Outcome == PullOutcome.Skipped).ToList();
            var text = pulled.Count == 0 && skipped.Count == 0 ? "Every branch is up to date"
                : $"Pulled {pulled.Count} branch{(pulled.Count == 1 ? "" : "es")}" + (skipped.Count == 0 ? "" : " · skipped " + string.Join(", ", skipped.Select(s => $"{s.Branch} ({s.Reason})")));
            Log.Write($"git: pull all {Name(_repo)}: " + string.Join(", ", results.Select(r => $"{r.Branch} {r.Outcome}{(r.Reason is { } why ? " " + why : "")}")));
            if (skipped.Count > 0) Toast(_root, text, action: ("Ask Claude", () => Ask($"Pull all skipped {string.Join(", ", skipped.Select(s => s.Branch))}. Why, and what should I do?")));
            else Toast(_root, text);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("git pull all", ex);
            Toast(_root, "Pull all failed: " + First(ex.Message), error: true);
        }
        finally
        {
            _busy = false;
            _pullAll.IsEnabled = true;
        }
        await RefreshAsync();
    }

    /// <summary>New branch: a name, from the branch checked out; creating it switches to it.</summary>
    /// <summary>The New branch box, starting from <paramref name="from"/> (the branch right-clicked).</summary>
    private Flyout NewBranchFlyout(string from) => NewBranchBox(from).Flyout;

    /// <summary>The New branch box; <paramref name="made"/> hears the branch once it's created (and checked out).</summary>
    private NameBox NewBranchBox(string from, Action<string>? made = null)
    {
        // Git takes no spaces: a space turns into "-" as it's typed, and what git refuses goes.
        var box = new NameBox("New branch", "feature/my-change", "Create", typed: t => Crew.Core.Git.GitAgent.TypedBranch(t))
        {
            Note = $"From {from}; switches to it, your uncommitted changes come along.",
        };
        box.Done = async typed =>
        {
            var n = Crew.Core.Git.GitAgent.TypedBranch(typed, whole: true);
            if (n.Length == 0) return;
            await RunAsync("Created and switched to " + n, async ct =>
            {
                await _git.CreateBranchAsync(_repo, n, from, ct);
                _selBranch = n;
                made?.Invoke(n);
            });
        };
        return box;
    }

    internal static string Ago(DateTimeOffset at, DateTimeOffset now)
    {
        if (at == DateTimeOffset.MinValue) return "";
        var d = now - at;
        return d.TotalMinutes < 1 ? "now" : d.TotalHours < 1 ? $"{(int)d.TotalMinutes}m" : d.TotalDays < 1 ? $"{(int)d.TotalHours}h" : d.TotalDays < 60 ? $"{(int)d.TotalDays}d" : at.ToLocalTime().ToString("MMM d");
    }

    private static string First(string message) => message.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? message;
}
