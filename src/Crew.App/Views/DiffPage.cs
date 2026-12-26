using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Diff tab: the files an issue's branches change (left, by repo and folder) and the picked file side by side
/// (base on the left, branch on the right) in Monaco's diff editor (<see cref="MonacoDiffView"/>), with the review
/// threads under their lines. Long unchanged stretches fold to "N hidden lines" bars that open on click; Whole file
/// shows every line. F7 / Shift+F7 jump between changes.
/// </summary>
public sealed partial class DiffPage
{
    /// <summary>The ± file icon (tab and button).</summary>
    public const string Glyph = "\uE9F5";

    private readonly AppHost _host = AppHost.Instance;
    private readonly string _key;
    private readonly IReadOnlyList<GitBranch> _branches;
    /// <summary>Compare mode: the one base the branch is compared with (else each branch's nearest base branch).</summary>
    private readonly string? _compareBase;
    private readonly StackPanel _fileList = new() { Spacing = 2 };
    private readonly TextBlock _summary = Text("", "BodyTextBlockStyle", Theme.B(Theme.Current.Text2));
    private readonly Grid _view = new();
    private readonly List<DiffFile> _files = [];
    private readonly Dictionary<DiffFile, ChangedFileRow> _fileRows = [];
    private DiffFile? _current;
    private CancellationTokenSource? _loading;

    // The open file's view: the toolbar above, then Monaco (or a message: loading, binary, no line changes).
    private readonly MonacoDiffView _monaco = new();

    private readonly Grid _lines = new();
    private readonly Border _message = new() { Visibility = Visibility.Collapsed };
    private FrameworkElement? _toolbar;
    /// <summary>The file Monaco shows (null: a message instead).</summary>
    private DiffFile? _shownFile;
    /// <summary>Monaco's changes: the one shown (−1: none yet) and how many (it works out the diff itself).</summary>
    private (int At, int Count) _shownChange = (-1, 0);
    /// <summary>Whole file: every line shown, no folds (kept while moving between files).</summary>
    private static bool _wholeFile;

    /// <summary>Diffs show every line (not only the changes and a few around them): the Diff tab's and a commit's, one setting.</summary>
    internal static bool WholeFile { get => _wholeFile; set => _wholeFile = value; }
    private TextBlock? _position;
    /// <summary>The compared branches (repo, branch → base) and their files, for Review with Claude.</summary>
    private IReadOnlyList<DiffRange> _ranges = [];
    private IReadOnlyList<(DiffRange Range, IReadOnlyList<DiffFile> Files)> _diffs = [];
    /// <summary>Each file's rows, read once (opening a file, and the review, which needs them all).</summary>
    private readonly Dictionary<DiffFile, Task<IReadOnlyList<DiffRow>>> _rowCache = [];
    private readonly Border _verdict = new() { Visibility = Visibility.Collapsed };

    public UIElement Root { get; }

    /// <summary>PR mode: the one pull request compared (from the Pull Requests page, read again on Refresh); null for an issue's branches.</summary>
    private PrDetails? _pr;

    /// <summary>The pull request it shows; null for branches.</summary>
    internal PrDetails? Pr => _pr;

    /// <summary>An issue's branches, each against its base.</summary>
    public DiffPage(string issueKey, IReadOnlyList<GitBranch> branches) : this(issueKey.ToUpperInvariant(), branches, (PrDetails?)null, null) { }

    /// <summary>PR mode: one pull request, from where it left its base (the merge-base) to its head, as GitHub shows it.</summary>
    public DiffPage(PrDetails pr) : this($"{RepoNameOf(pr.Repo)}#{pr.Pr.Number}", [], pr, null) { }

    /// <summary>PR mode in the Pull Requests page's side panel: compact, with Open in tab and close in place of the back link.</summary>
    public DiffPage(PrDetails pr, Action openInTab, Action close) : this($"{RepoNameOf(pr.Repo)}#{pr.Pr.Number}", [], pr, (openInTab, close)) { }

    /// <summary>A pull request on a page that can give it all its room: ⤢ is full screen there (<paramref name="fullScreen"/>).</summary>
    public DiffPage(PrDetails pr, Action close, Action<bool> fullScreen) : this($"{RepoNameOf(pr.Repo)}#{pr.Pr.Number}", [], pr, (() => { }, close), fullScreen: fullScreen) { }

    /// <summary>Two branches of one repo, no pull request needed: <paramref name="branch"/> against where it left
    /// <paramref name="baseBranch"/> (as a pull request between them would show it).</summary>
    public DiffPage(string repoName, string branch, string baseBranch)
        : this($"{repoName}: {baseBranch} ← {branch}", [new GitBranch(repoName, branch, default)], null, null, baseBranch) { }

    /// <summary>Two branches in the Pull Requests page's side panel (Crew's open_diff tool): Open in tab and close.</summary>
    public DiffPage(string repoName, string branch, string baseBranch, Action openInTab, Action close)
        : this($"{repoName}: {baseBranch} ← {branch}", [new GitBranch(repoName, branch, default)], null, (openInTab, close), baseBranch) { }

    /// <summary>An issue's branches in the Pull Requests page's side panel (Crew's open_diff tool): Open in tab and close.</summary>
    public DiffPage(string issueKey, IReadOnlyList<GitBranch> branches, Action openInTab, Action close)
        : this(issueKey.ToUpperInvariant(), branches, null, (openInTab, close)) { }

    // Over a terminal (a diff its agent asked for): the side panel's look, with Open in tab and close, at the tab's size.

    public static DiffPage OverTerminal(string issueKey, IReadOnlyList<GitBranch> branches, Action openInTab, Action close) =>
        new(issueKey.ToUpperInvariant(), branches, null, (openInTab, close), layer: true);

    public static DiffPage OverTerminal(PrDetails pr, Action openInTab, Action close) =>
        new($"{RepoNameOf(pr.Repo)}#{pr.Pr.Number}", [], pr, (openInTab, close), layer: true);

    public static DiffPage OverTerminal(string repoName, string branch, string baseBranch, Action openInTab, Action close) =>
        new($"{repoName}: {baseBranch} ← {branch}", [new GitBranch(repoName, branch, default)], null, (openInTab, close), baseBranch, layer: true);

    private DiffPage(string key, IReadOnlyList<GitBranch> branches, PrDetails? pr, (Action OpenInTab, Action Close)? inPanel, string? compareBase = null, bool layer = false,
        Action<bool>? fullScreen = null)
    {
        _fullScreen = fullScreen;
        _key = key;
        _branches = branches;
        _compareBase = compareBase;
        _pr = pr;
        _inPanel = inPanel;

        var refresh = IconButton("\uE72C", "Compare again");
        refresh.Click += async (_, _) => await LoadAsync();
        var header = new Grid { Padding = inPanel is null ? new Thickness(24, 16, 24, 8) : new Thickness(16, 8, 12, 4), ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new StackPanel { Spacing = 4, Children = { Title(), _summary } });
        var headerTools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Top, Children = { refresh } };
        PanelButtons(headerTools);
        Grid.SetColumn(headerTools, 1);
        header.Children.Add(headerTools);

        // No scroll anchoring, as in the line list: rows of different heights, built only on screen (see OpenAsync).
        var files = SoftScroll(new ScrollViewer { Content = _fileList, VerticalAnchorRatio = double.NaN }, 0, 0, 0, 8);
        _review = ReviewButton();
        var column = new Grid { RowSpacing = 10 };
        column.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        column.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        column.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        column.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var footer = ReviewFooter();
        Grid.SetRow(_verdict, 1);
        Grid.SetRow(files, 2);
        Grid.SetRow(footer, 3);
        column.Children.Add(_review);
        column.Children.Add(_verdict);
        column.Children.Add(files);
        column.Children.Add(footer);
        var left = Card(column);
        left.Padding = new Thickness(8);
        left.Margin = inPanel is null ? new Thickness(24, 8, 8, 24) : new Thickness(16, 6, 6, 16);

        var right = new Border
        {
            Background = Theme.B(Theme.Current.Card),
            BorderBrush = Theme.B(Theme.Current.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Margin = inPanel is null ? new Thickness(8, 8, 24, 24) : new Thickness(6, 6, 16, 16),
            Child = _view,
        };

        var body = new Grid();
        // The file list's column (one width kept for the tab, one for the panel): its edge drags (the shared grip of every
        // list beside its content), and a double-click fits the longest name.
        var saved = inPanel is null ? ListWidth : PanelListWidth;
        var listColumn = new ColumnDefinition { Width = ResizeGrip.ColumnWidth(saved, inPanel is null ? 320 : 240, ListMin, ListMax) };
        body.ColumnDefinitions.Add(listColumn);
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(right, 1);
        body.Children.Add(left);
        body.Children.Add(right);
        var grip = ResizeGrip.LeftColumn(body, () => listColumn, saved, ListMin, ListMax, 360, "Resize the file list",
            fit: () => FitListWidth(inPanel is null ? 32 : 22));
        grip.Margin = inPanel is null ? new Thickness(0, 8, -4, 24) : new Thickness(0, 6, -4, 16); // in the gap between the two cards

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(body, 1);
        root.Children.Add(pr is null ? header : PrHeaderHolder(pr));
        root.Children.Add(body);

        // IntelliJ's keys: F7 / Shift+F7 next / previous change; Alt+Right / Alt+Left next / previous file.
        void Key(Windows.System.VirtualKey key, Windows.System.VirtualKeyModifiers mods, Action run)
        {
            var a = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = key, Modifiers = mods };
            a.Invoked += (_, e) => { run(); e.Handled = true; };
            root.KeyboardAccelerators.Add(a);
        }
        Key(Windows.System.VirtualKey.F7, Windows.System.VirtualKeyModifiers.None, () => JumpChange(+1));
        Key(Windows.System.VirtualKey.F7, Windows.System.VirtualKeyModifiers.Shift, () => JumpChange(-1));
        Key(Windows.System.VirtualKey.Right, Windows.System.VirtualKeyModifiers.Menu, () => StepFile(+1));
        Key(Windows.System.VirtualKey.Left, Windows.System.VirtualKeyModifiers.Menu, () => StepFile(-1));
        // Ctrl + / Ctrl − (main keys or keypad) size the text, as in a browser.
        foreach (var k in new[] { (Windows.System.VirtualKey)187, Windows.System.VirtualKey.Add })
            Key(k, Windows.System.VirtualKeyModifiers.Control, () => DiffText.By(+1));
        foreach (var k in new[] { (Windows.System.VirtualKey)189, Windows.System.VirtualKey.Subtract })
            Key(k, Windows.System.VirtualKeyModifiers.Control, () => DiffText.By(-1));
        root.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;

        // The file's view: its toolbar (row 0, per file), then Monaco with a message over it while there's none.
        _view.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _view.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_lines, 1);
        _lines.Children.Add(_monaco.Root);
        _lines.Children.Add(_message);
        _view.Children.Add(_lines);
        _monaco.Resized += ZoomButtons;
        _monaco.Position += (at, count) => { _shownChange = (at, count); UpdatePosition(); };
        _monaco.Reply += ReplyFromView;
        _monaco.Edit += EditFromView;
        _monaco.Resolve += ResolveFromView;
        _monaco.Mention += MentionFromView;
        _monaco.Discuss += DiscussFromView;
        _monaco.Comment += CommentFromView;
        _monaco.Place = PlaceAsync;
        _monaco.OpenFile += OpenDefinitionFile;
        // The keys Crew handles while the diff has the focus (its accelerators above don't get them then).
        _monaco.Key += key =>
        {
            switch (key)
            {
                case "nextFile": StepFile(+1); break;
                case "prevFile": StepFile(-1); break;
            }
        };
        _monaco.Broken += reason => ShowMessage($"Couldn't start the diff view: {reason}. The Microsoft Edge WebView2 Runtime may be missing.");

        Root = _zoom = new ZoomPanel(root, _inPanel is null || layer ? 1.0 : PanelZoom);
        _zoom.Loaded += (_, _) => { MergeDialog.Reviewed -= PrReviewed; MergeDialog.Reviewed += PrReviewed; };
        _zoom.Unloaded += (_, _) => { if (!_zoom.IsLoaded) MergeDialog.Reviewed -= PrReviewed; };
        _ = LoadAsync();
    }

    /// <summary>"KEY · Diff", the key in the accent colour: a click opens the issue in a popup under it.</summary>
    private FrameworkElement Title()
    {
        var p = Theme.Current;
        var key = Text(_key, "TitleTextBlockStyle");
        if (_inPanel is not null) key.FontSize = 17; // the side panel is narrower
        var link = new Button { Content = key, Padding = new Thickness(0), MinHeight = 0, MinWidth = 0, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(4) };
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Paint(link, clear, clear, clear, Theme.B(p.AccentText), Theme.B(p.AccentText), clear, clear);
        link.PointerEntered += (_, _) => key.TextDecorations = Windows.UI.Text.TextDecorations.Underline;
        link.PointerExited += (_, _) => key.TextDecorations = Windows.UI.Text.TextDecorations.None;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(link, "Open " + _key);
        link.Click += (_, _) => IssueDialog.Show(link, _key);
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { link, Text(" · Diff", "TitleTextBlockStyle") } };
    }

    /// <summary>In the side panel or over a terminal: Open in tab, then close (the header's last buttons).</summary>
    private void PanelButtons(Panel tools)
    {
        if (_inPanel is not { } panel) return;
        var close = IconButton("\uE711", "Close");
        close.Click += (_, _) => panel.Close();
        if (_fullScreen is { } full)
        {
            // The Git tab: Branches (or a branch) closes the view, so × only shows in full screen, where they're hidden.
            close.Visibility = _fullOn ? Visibility.Visible : Visibility.Collapsed;
            var icon = new FontIcon { Glyph = _fullOn ? "\uE73F" : "\uE740", FontSize = 14 };
            var whole = IconButton(icon, _fullOn ? "Exit full screen" : "Full screen");
            whole.Click += (_, _) =>
            {
                _fullOn = !_fullOn;
                icon.Glyph = _fullOn ? "\uE73F" : "\uE740";
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(whole, _fullOn ? "Exit full screen" : "Full screen");
                close.Visibility = _fullOn ? Visibility.Visible : Visibility.Collapsed;
                full(_fullOn);
            };
            tools.Children.Add(whole);
            tools.Children.Add(close);
            return;
        }
        // Elsewhere (Home's side panel, over a terminal) it opens the diff in a tab of its own.
        var tab = IconButton("\uE8A7", "Open in tab");
        tab.Click += (_, _) => panel.OpenInTab();
        tools.Children.Add(tab);
        tools.Children.Add(close);
    }

    /// <summary>
    /// What the diff shows, for an agent asking about the open tab (current_tab): each compared branch's changed
    /// lines, as Review with Claude reads them, up to <paramref name="max"/> characters (Cut when it stopped early).
    /// </summary>
    public async Task<(string Text, bool Cut, object Details)> ContentAsync(int max)
    {
        var details = _diffs.Select(d => new { repo = d.Range.Repo, branch = d.Range.Branch, @base = d.Range.BaseName, files = d.Files.Count }).ToList();
        if (_diffs.Count == 0) return ("The diff is still loading, or there is nothing to compare.", false, details);
        var b = new System.Text.StringBuilder();
        foreach (var (range, files) in _diffs)
        {
            b.AppendLine($"## {range.Repo}: {range.BaseName} ← {range.Branch}");
            foreach (var f in files)
            {
                if (b.Length >= max) return (b.ToString(0, max), true, details);
                if (f.Binary) { b.AppendLine($"### {f.Path} · binary"); continue; }
                try { b.Append(DiffReview.File(f, await RowsAsync(f))); }
                catch (Exception ex) { b.AppendLine($"### {f.Path} · couldn't read it: {ex.Message}"); }
            }
        }
        return b.Length > max ? (b.ToString(0, max), true, details) : (b.ToString(), false, details);
    }

    // The side panel draws the whole page a step and a half bigger (about 2 points more text); the tab at 100%.
    private const double PanelZoom = 1.15;
    private readonly ZoomPanel _zoom;

    private Button? _smaller, _larger, _wrap; // the code size and wrapping (DiffText), one for every diff

    private void ZoomButtons()
    {
        if (_smaller is not null) _smaller.IsEnabled = DiffText.CanShrink;
        if (_larger is not null) _larger.IsEnabled = DiffText.CanGrow;
        if (_wrap is not null) ShowWrap(_wrap, DiffText.Wrap);
    }

    private async Task LoadAsync()
    {
        _loading?.Cancel();
        var cts = _loading = new CancellationTokenSource();
        _fileList.Children.Clear();
        _fileList.Children.Add(SkeletonLines(8));
        ShowMessage(null);
        _summary.Text = "Comparing the branches with their base…";
        if (_pr is { } pr) { await LoadPrAsync(pr, cts.Token); return; }
        IReadOnlyList<(DiffRange Range, IReadOnlyList<DiffFile> Files)> diffs;
        try { diffs = await _host.DiffAsync(_branches, cts.Token, _compareBase); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { _fileList.Children.Clear(); _summary.Text = "Couldn't compare: " + ex.Message; return; }
        if (cts.IsCancellationRequested) return;
        ShowDiffs(diffs);
        _prsLoaded = LoadReviewAsync(); // the pull requests' threads, from GitHub
        await OpenFirstAsync(cts.Token);
    }

    /// <summary>The compared branches' files in the list, and the header's counts.</summary>
    private void ShowDiffs(IReadOnlyList<(DiffRange Range, IReadOnlyList<DiffFile> Files)> diffs)
    {
        _diffs = diffs;
        _rowCache.Clear();
        _ranges = diffs.Where(d => d.Files.Count > 0).Select(d => d.Range).ToList();
        _review.IsEnabled = _ranges.Count > 0;
        using (Crew.App.Services.UiWatch.Doing($"diff file list ({diffs.Sum(d => d.Files.Count)} files)")) RenderFiles();
        ShowVerdict();
        UpdateFooter();
        var added = _files.Where(f => !f.Binary).Sum(f => f.Added);
        var removed = _files.Where(f => !f.Binary).Sum(f => f.Removed);
        _summary.Text = diffs.Count == 0
            ? $"No branch for {_key} found in your repos."
            : $"{_files.Count} file{(_files.Count == 1 ? "" : "s")} changed · +{added} −{removed} · " +
              string.Join(", ", diffs.Select(d => $"{d.Range.Branch} → {d.Range.BaseName}"));
        ShowPrFiles();
    }

    /// <summary>Opens the file that was open before, else the first, then reads the others' diffs.</summary>
    private async Task OpenFirstAsync(CancellationToken ct)
    {
        if (_files.Count == 0)
        {
            _fileList.Children.Add(Text("No changes against the base branch (merged already, or nothing pushed yet).", "BodyTextBlockStyle", Theme.B(Theme.Current.Text3)));
            ShowMessage("Nothing to compare.");
            return;
        }
        var keep = _current is { } c ? _files.FirstOrDefault(f => f.Range.RepoPath == c.Range.RepoPath && f.Path == c.Path) : null;
        await OpenAsync(keep ?? _files[0]);
        _ = WarmAsync(ct);
    }

    /// <summary>
    /// Reads every file's diff in the background, one at a time, so switching files later is instant (git is what
    /// made a first open stall).
    /// </summary>
    private async Task WarmAsync(CancellationToken ct)
    {
        foreach (var f in _files.Where(f => !f.Binary).ToList())
        {
            if (ct.IsCancellationRequested) return;
            try { await RowsAsync(f); }
            catch (Exception) { } // shown when the file is opened
        }
    }

    /// <summary>A file's rows, read from git once (also while another open or the warm-up is reading it).</summary>
    private Task<IReadOnlyList<DiffRow>> RowsAsync(DiffFile f)
    {
        if (_rowCache.TryGetValue(f, out var cached) && !cached.IsFaulted && !cached.IsCanceled) return cached;
        return _rowCache[f] = Task.Run(() => _host.Diff.RowsAsync(f, CancellationToken.None));
    }

    /// <summary>One branch's files: the repo (in its colour) with "branch → base", then folders with their files.</summary>
    private void RenderGroup(DiffRange range, IReadOnlyList<DiffFile> files)
    {
        var tree = new FileTree<DiffFile>(files, f => f.Path);
        _groups.Add((range, files.Count, tree));
        _files.AddRange(tree.Files()); // in the order shown, for previous / next file
    }

    /// <summary>
    /// The file list's rows (each branch's head, folders, files), built only where they are on screen: a pull request
    /// with thousands of files would freeze the page if every row were built at once.
    /// </summary>
    private readonly ItemsRepeater _fileRepeater = new() { Layout = new StackLayout { Spacing = 0 } };
    /// <summary>Each compared branch's files as a folder tree.</summary>
    private readonly List<(DiffRange Range, int Count, FileTree<DiffFile> Tree)> _groups = [];

    private sealed record GroupItem(DiffRange Range, int Count, bool First);

    /// <summary>The list's rows as they are now (a folded folder's insides left out), in place of the ones shown.</summary>
    private void ShowFileItems()
    {
        var items = new List<object>();
        AddConflictItems(items); // a pull request's conflicts with its base, above the files
        foreach (var (range, count, tree) in _groups)
        {
            items.Add(new GroupItem(range, count, !items.Any(i => i is GroupItem)));
            items.AddRange(tree.Rows());
        }
        _fileRepeater.ItemTemplate ??= new RowFactory(FileListElement, release: true);
        _fileRepeater.ItemsSource = items;
        if (!_fileList.Children.Contains(_fileRepeater)) _fileList.Children.Insert(0, _fileRepeater);
    }

    private UIElement FileListElement(object item) => item switch
    {
        GroupItem g => GroupHead(g),
        FileTree<DiffFile>.FolderRow d => ChangedFileRow.Folder(d.Name, d.Depth, d.Node.Closed, () =>
        {
            d.Node.Closed = !d.Node.Closed;
            ShowFileItems(); // the list again, one swap
        }),
        FileTree<DiffFile>.FileRow f => FileRow(f),
        ConflictHead h => ConflictHeadRow(h),
        ConflictItem c => ConflictRow(c.File),
        _ => new Border(),
    };

    /// <summary>A branch's head in the list: the repo (in its colour) and its file count, then the branch and where it goes (<see cref="MergeDialog.BranchPill"/>).</summary>
    private StackPanel GroupHead(GroupItem g)
    {
        var head = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, g.First ? 2 : 14, 6, 4) };
        head.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = g.Range.Repo, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(Theme.Project(g.Range.Repo)) });
        head.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $"  {g.Count} file{(g.Count == 1 ? "" : "s")}", Foreground = Theme.B(Theme.Current.Text3), FontSize = 12 });
        var name = Text(_pr?.Pr.Head ?? g.Range.Branch, "CaptionTextBlockStyle", Theme.B(Theme.Current.Text2));
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.TextWrapping = TextWrapping.NoWrap; // the caption style wraps: squeezed to nothing, it stood a letter a line
        name.VerticalAlignment = VerticalAlignment.Center;
        // The branch's name gives way (ending in "…"); where it goes always shows whole.
        var branch = new PullRequestsPage.ShrinkRow { Shrink = 0, Spacing = 6, Margin = new Thickness(6, 0, 6, 6), Children = { name, MergeDialog.BranchPill(g.Range.BaseName) } };
        return new StackPanel { Spacing = 2, Children = { head, branch } };
    }

    /// <summary>A file in the list; a click opens it.</summary>
    private Border FileRow(FileTree<DiffFile>.FileRow r)
    {
        var f = r.File;
        var row = _fileRows[f] = new ChangedFileRow(new FileLook(f.Path, f.Status.ToString(), f.Added, f.Removed), r.Name, r.Depth, f == _current, () => _ = OpenAsync(f));
        _badges[f] = row.Badge;
        UpdateBadge(f);
        // Right-click: View in Files (the pull request's branch when it's checked out, else the one that is), Copy path.
        row.Root.RightTapped += (_, e) =>
        {
            e.Handled = true;
            GitPage.ShowChangedFileMenu(row.Root, e.GetPosition(row.Root), f.Path, () => App.ViewInFiles(f.Range.RepoPath, f.Path, f.Range.Branch));
        };
        return row.Root;
    }

    private const double ListMin = 220, ListMax = 520;
    private static readonly SavedWidth ListWidth = new("diff-files-width.txt");
    private static readonly SavedWidth PanelListWidth = new("diff-files-panel-width.txt");

    /// <summary>The file list's width that shows the longest name and its counts whole (<paramref name="margins"/>: the card's outside).</summary>
    private double FitListWidth(double margins)
    {
        var any = new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity);
        var widest = 0.0;
        if (_fileRepeater.ItemsSource is List<object> shown)
            foreach (var item in shown.OfType<FileTree<DiffFile>.FileRow>())
            {
                var name = new TextBlock { Text = item.File.Name, FontSize = 13 };
                name.Measure(any);
                var counts = ChangedFileRow.Counts(item.File.Added, item.File.Removed, 11.5);
                counts.Measure(any);
                // indent + status letter + gaps + name + counts + comment badge + the row's right padding
                widest = Math.Max(widest, ChangedFileRow.Left(item.Depth) + 12 + 6 + FileIcons.Width + name.DesiredSize.Width + counts.DesiredSize.Width + 36 + 8);
            }
        return widest + 16 + 12 + margins; // the card's padding, the scroll bar, the card's margins
    }

    private void StepFile(int by)
    {
        if (_current is null || _files.Count == 0) return;
        var i = Math.Clamp(_files.IndexOf(_current) + by, 0, _files.Count - 1);
        if (_files[i] != _current) _ = OpenAsync(_files[i]);
    }

    /// <summary>A message in place of the file (null: a skeleton while it loads; that also clears the toolbar).</summary>
    private void ShowMessage(string? message)
    {
        if (message is null) SetToolbar(null);
        _monaco.Root.Visibility = Visibility.Collapsed;
        _message.Visibility = Visibility.Visible;
        if (message is null) { _message.Child = new Border { Padding = new Thickness(16), Child = SkeletonLines(14) }; return; }
        var t = Text(message, "BodyTextBlockStyle", Theme.B(Theme.Current.Text3));
        t.HorizontalAlignment = HorizontalAlignment.Center;
        t.VerticalAlignment = VerticalAlignment.Center;
        t.Margin = new Thickness(16);
        _message.Child = t;
    }

    private void HideMessage()
    {
        _message.Visibility = Visibility.Collapsed;
        _message.Child = null;
        _monaco.Root.Visibility = Visibility.Visible;
    }

    private void SetToolbar(FrameworkElement? bar)
    {
        if (_toolbar is not null) _view.Children.Remove(_toolbar);
        _toolbar = bar;
        if (bar is null) return;
        Grid.SetRow(bar, 0);
        _view.Children.Add(bar);
    }

    /// <summary>Shows the file side by side.</summary>
    private async Task OpenAsync(DiffFile f)
    {
        _current = f;
        _shownConflict = null;
        foreach (var row in _conflictRows.Values) row.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var (file, row) in _fileRows)
            row.Selected = file == f;
        // Only rows on screen exist: make the file's, then scroll it into view (not in a folded folder).
        if (_fileRepeater.IsLoaded && _fileRepeater.ItemsSource is List<object> listed
            && listed.FindIndex(x => x is FileTree<DiffFile>.FileRow fi && fi.File == f) is >= 0 and var at)
        {
            // Already drawn (the usual case, a click in the list): no extra layout pass needed.
            if (_fileRepeater.TryGetElement(at) is { } drawn) drawn.StartBringIntoView();
            else
            {
                var picked = _fileRepeater.GetOrCreateElement(at);
                picked.UpdateLayout();
                picked.StartBringIntoView();
            }
        }

        var read = f.Binary ? null : RowsAsync(f);
        if (read is { IsCompleted: false }) ShowMessage(null); // git is still reading it (usually it's read already)
        IReadOnlyList<DiffRow> rows = [];
        string? problem = null;
        if (read is null) problem = "Binary file: no line view.";
        else
        {
            try { rows = await read; }
            catch (Exception ex) { problem = "Couldn't read the diff: " + ex.Message; }
        }
        if (_current != f) return; // another file was picked meanwhile

        SetToolbar(Toolbar(f, rows));
        _shownChange = (-1, GitDiffService.Differences(rows));
        UpdatePosition();
        if (problem is not null || rows.Count == 0)
        {
            _shownFile = null;
            ShowMessage(problem ?? (f.Status == 'R' ? "Renamed, content unchanged." : "No line changes."));
            return;
        }
        using var _ = Crew.App.Services.UiWatch.Doing($"diff show {f.Name} ({rows.Count} rows)");
        var (oldText, newText) = GitDiffService.Sides(rows);
        _shownFile = f;
        _monaco.Show(f.Path, SideName(f, left: true), SideName(f, left: false), oldText, newText, _wholeFile, WebThreads(f), Commentable(f));
        HideMessage();
        if (rows is DiffRows { Truncated: true }) Toast(_view, $"{f.Name} is cut at {GitDiffService.MaxRows:N0} lines: the rest isn't shown.");
        Log.Write($"diff: open {f.Path} ({rows.Count} rows, whole file {_wholeFile})");
    }

    /// <summary>Top bar: path, status, counts, then differences with ↑ ↓, and files with ← n/N →.</summary>
    private Grid Toolbar(DiffFile f, IReadOnlyList<DiffRow> rows)
    {
        var bar = new Grid { Padding = new Thickness(14, 10, 10, 10), ColumnSpacing = 10, Background = Theme.B(Theme.Current.Card2) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var path = new TextBlock { FontFamily = Mono, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        if (f.OldPath is { } old) path.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = old + "  →  ", Foreground = Theme.B(Theme.Current.Text3) });
        path.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = f.Path });
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { StatusChip(f.Status), path, ChangedFileRow.Counts(f.Added, f.Removed, 12.5) } };
        bar.Children.Add(left);

        var differences = GitDiffService.Differences(rows);
        _position = new TextBlock { FontSize = 12.5, Foreground = Theme.B(Theme.Current.Text2), VerticalAlignment = VerticalAlignment.Center };
        var up = IconButton("\uE70E", "Previous change (Shift+F7)");
        var down = IconButton("\uE70D", "Next change (F7)");
        up.Click += (_, _) => JumpChange(-1);
        down.Click += (_, _) => JumpChange(+1);
        up.IsEnabled = down.IsEnabled = differences > 0;
        var index = _files.IndexOf(f);
        var prev = IconButton("\uE72B", "Previous file (Alt+Left)");
        var next = IconButton("\uE72A", "Next file (Alt+Right)");
        prev.IsEnabled = index > 0;
        next.IsEnabled = index < _files.Count - 1;
        prev.Click += (_, _) => StepFile(-1);
        next.Click += (_, _) => StepFile(+1);
        var fileCount = new TextBlock { Text = $"{index + 1}/{_files.Count} files", FontSize = 12.5, Foreground = Theme.B(Theme.Current.Text2), VerticalAlignment = VerticalAlignment.Center };
        var divider = new Border { Width = 1, Height = 18, Background = Theme.B(Theme.Current.Border), Margin = new Thickness(4, 0, 4, 0) };
        // Whole file / changes only: draws every line, or folds unchanged stretches again.
        var whole = WholeButton(_wholeFile);
        whole.Click += (_, _) =>
        {
            _wholeFile = !_wholeFile;
            _monaco.SetWhole(_wholeFile); // in place: the file isn't read or sent again
            SetToolbar(Toolbar(f, rows)); // the button's label and icon
            UpdatePosition();
        };
        var divider0 = new Border { Width = 1, Height = 18, Background = Theme.B(Theme.Current.Border), Margin = new Thickness(4, 0, 4, 0) };
        _smaller = IconButton("\uE8E7", "Smaller text (Ctrl -)");
        _larger = IconButton("\uE8E8", "Larger text (Ctrl +)");
        _smaller.Click += (_, _) => DiffText.By(-1);
        _larger.Click += (_, _) => DiffText.By(+1);
        // Long lines scroll sideways by default (a line reads against its other side); this wraps them, in every diff.
        _wrap = IconButton("\uE751", "Wrap lines");
        _wrap.Click += (_, _) => DiffText.ToggleWrap();
        ZoomButtons();
        var dividerZ = new Border { Width = 1, Height = 18, Background = Theme.B(Theme.Current.Border), Margin = new Thickness(4, 0, 4, 0) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { CommentNav(), _smaller, _larger, _wrap, dividerZ, whole, divider0, _position, up, down, divider, prev, fileCount, next } };
        Grid.SetColumn(right, 1);
        bar.Children.Add(right);
        return bar;
    }

    private static Border StatusChip(char status)
    {
        var (label, hex) = status switch
        {
            'A' => ("Added", ChangedFileRow.StatusColor("A")),
            'D' => ("Deleted", ChangedFileRow.StatusColor("D")),
            'R' => ("Renamed", ChangedFileRow.StatusColor("R")),
            _ => ("Modified", ChangedFileRow.StatusColor("M")),
        };
        return new Border
        {
            Background = Theme.Soft(hex),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 1, 7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = label, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(hex) },
        };
    }

    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    /// <summary>The code's text size in the diff (12.5 at 100%, sized with A− / A+).</summary>

    /// <summary>The open file's threads as the diff view shows them, by the key the page names each one with.</summary>
    private readonly Dictionary<string, ReviewThread> _shownThreads = [];

    /// <summary>
    /// The file's review threads for the diff view: each under its line on its side (GitHub's left = the base's
    /// version), with a key the page names it by and a signature that changes when the card should be drawn again.
    /// </summary>
    private IReadOnlyList<object> WebThreads(DiffFile f)
    {
        _shownThreads.Clear();
        var pending = Repo(f.Range.RepoPath).Pending;
        var list = new List<object>();
        foreach (var t in ThreadsOn(f))
        {
            if (t.Notes.Count == 0) continue;
            // GitHub's id; a Crew-only thread (no id) by where it is and what it says.
            var key = t.Local ? $"crew:{(t.Left ? 'L' : 'R')}{t.Line}:{t.Notes[0].Text.GetHashCode():x}" : t.Id;
            if (!_shownThreads.TryAdd(key, t)) continue;
            var waiting = pending.Contains(t);
            var last = t.Notes[^1];
            var thinking = _thinking.GetValueOrDefault(key);
            list.Add(new
            {
                key,
                left = t.Left,
                line = t.Line,
                resolved = t.Resolved,
                resolvedBy = t.ResolvedBy,
                pending = waiting,
                local = t.Local,
                thinking,
                // Every note's text: an edit of any of them draws the card again.
                sig = $"{t.Resolved}|{t.ResolvedBy}|{waiting}|{t.Left}{t.Line}|{t.Notes.Count}|{last.Author}|{string.Join('\u001f', t.Notes.Select(n => n.Text)).GetHashCode():x}|{thinking}",
                notes = t.Notes.Select(n =>
                {
                    // Claude's review comments: the explanation, and what to do (or the question) shown apart.
                    var (text, advice) = n.Claude && n.Severity is { } sev && DiffReview.Severities.Contains(sev) ? PrComments.Advice(n.Text, sev) : (n.Text, null);
                    return new
                    {
                        author = n.Author,
                        mine = n.Editable,
                        claude = n.Claude,
                        when = When(n.At),
                        color = Theme.Project(n.Author),
                        text,
                        advice,
                        adviceLabel = n.Severity == "question" ? "Question" : "Recommendation",
                        severity = n.Claude ? new { label = Severity(n.Severity).Label, color = Severity(n.Severity).Color } : null,
                    };
                }).ToList(),
            });
        }
        UpdateCommentNav();
        return list;
    }

    // ---- Comments in the file: ↑ ↓ between them (only when it has some) --------------------------------------------------

    private StackPanel? _commentNav;
    private TextBlock? _commentPos;
    private int _commentAt = -1;
    private string? _commentFile;

    /// <summary>The file's comment threads in reading order (by line, the base's side first).</summary>
    private List<ReviewThread> CommentsHere() => _shownThreads.Values.Distinct().OrderBy(t => t.Line).ThenBy(t => t.Left ? 0 : 1).ToList();

    private StackPanel CommentNav()
    {
        _commentPos = new TextBlock { FontSize = 12.5, Foreground = Theme.B(Theme.Current.Text2), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0) };
        var up = IconButton("\uE70E", "Previous comment");
        var down = IconButton("\uE70D", "Next comment");
        up.Click += (_, _) => JumpComment(-1);
        down.Click += (_, _) => JumpComment(+1);
        var icon = new FontIcon { Glyph = "\uE8BD", FontSize = 13, Foreground = Theme.B(Theme.Current.Info), VerticalAlignment = VerticalAlignment.Center };
        var divider = new Border { Width = 1, Height = 18, Background = Theme.B(Theme.Current.Border), Margin = new Thickness(4, 0, 4, 0) };
        _commentNav = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { icon, _commentPos, up, down, divider } };
        UpdateCommentNav();
        return _commentNav;
    }

    /// <summary>Shown with "N comments" (or "2 of 5" once stepped through), hidden when the file has none.</summary>
    private void UpdateCommentNav()
    {
        if (_commentNav is null || _commentPos is null) return;
        if (_commentFile != _current?.Path) { _commentFile = _current?.Path; _commentAt = -1; }
        var count = CommentsHere().Count;
        _commentNav.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_commentAt >= count) _commentAt = -1;
        _commentPos.Text = _commentAt >= 0 ? $"{_commentAt + 1} of {count}" : count == 1 ? "1 comment" : $"{count} comments";
    }

    private void JumpComment(int by)
    {
        var list = CommentsHere();
        if (list.Count == 0) return;
        _commentAt = _commentAt < 0 ? (by > 0 ? 0 : list.Count - 1) : (_commentAt + by + list.Count) % list.Count;
        var t = list[_commentAt];
        _monaco.Reveal(t.Line, t.Left);
        UpdateCommentNav();
    }

    /// <summary>Reply typed in a thread card: on the pull request (or in Crew); the card is drawn again with it.</summary>
    private async void ReplyFromView(string key, string text)
    {
        if (_current is not { } f || !_shownThreads.TryGetValue(key, out var t) || !await ReplyAsync(f.Range.RepoPath, t, text))
            _monaco.Failed(key);
    }

    /// <summary>A comment of your own edited in its card (the thread's key, which comment, the new text): saved, then the card is drawn again.</summary>
    private async void EditFromView(string key, int index, string text)
    {
        if (_current is not { } f || !_shownThreads.TryGetValue(key, out var t) || index < 0 || index >= t.Notes.Count || !t.Notes[index].Editable
            || !await EditAsync(f.Range.RepoPath, t, index, text))
            _monaco.Failed(key);
    }

    /// <summary>A pull request's diff takes comments of your own (a branch compared without one doesn't).</summary>
    private bool Commentable(DiffFile f) => Repo(f.Range.RepoPath).Pr is not null;

    /// <summary>
    /// A comment of your own on lines (design C2): posted on the pull request, on the base's side or the branch's;
    /// its box closes and the threads are read again, so it shows as a thread (C3).
    /// </summary>
    private async void CommentFromView(string key, bool left, int start, int line, string text)
    {
        if (_current is not { } f || Repo(f.Range.RepoPath).Pr is not { } pr) { _monaco.Failed(key); return; }
        var repoPath = f.Range.RepoPath;
        var path = left && f.OldPath is { Length: > 0 } old ? old : f.Path;
        try
        {
            await Task.Run(() => Gh.CommentAsync(repoPath, pr.Number, path, left, start, line, text, CancellationToken.None));
            _monaco.Posted(key);
            await ReloadAsync(repoPath);
            AfterThreadChange();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Write($"diff {_key}: comment: {ex.Message}");
            Toast(_review, "Couldn't post the comment: " + ex.Message.Split('\n')[0], error: true);
            _monaco.Failed(key);
        }
    }

    private async void ResolveFromView(string key)
    {
        if (_current is { } f && _shownThreads.TryGetValue(key, out var t) && await ResolveAsync(f.Range.RepoPath, t)) Toast(_view, "Comment resolved");
        else _monaco.Failed(key);
    }

    /// <summary>@ in a reply: the thread's people first, then the repo's on GitHub.</summary>
    private void MentionFromView(string key, string partial, int req)
    {
        if (_current is not { } f) return;
        IEnumerable<string> inThread = _shownThreads.TryGetValue(key, out var t)
            ? t.Notes.Where(n => !n.Claude && n.Author != "You").Select(n => n.Author)
            : [];
        _monaco.Mentions(key, req, PrComments.Suggest(partial, inThread, PeopleOf(f.Range.RepoPath)).Select(s => s.Handle).ToList());
    }

    private static readonly CodeLookup Lookup = new(new ProcessGitRunner());
    /// <summary>The commit each side shows, by range and side (looked up once per tab).</summary>
    private readonly Dictionary<(DiffRange, bool), Task<string>> _commits = [];

    private Task<string> CommitAsync(DiffRange range, bool left)
    {
        if (!_commits.TryGetValue((range, left), out var t) || t.IsFaulted)
            _commits[(range, left)] = t = Task.Run(() => Lookup.CommitAsync(range, left, CancellationToken.None));
        return t;
    }

    /// <summary>The code a side of the open file's diff shows: the branch's head, or where it left the base.</summary>
    private async Task<CodePlace?> PlaceAsync(bool left)
    {
        if (_current is not { } f) return null;
        var range = f.Range;
        var commit = await CommitAsync(range, left);
        var shortSha = commit.Length > 8 ? commit[..8] : commit;
        return new CodePlace(range.RepoPath, commit, left ? $"{range.BaseName} · merge-base {shortSha}" : $"{range.Branch} · {shortSha}",
            path => _files.Any(x => x.Range == range && x.Path == path));
    }

    /// <summary>Ctrl+click on a definition in another file of this diff: that file opens, the cursor on the definition.</summary>
    private async void OpenDefinitionFile(string path, int line)
    {
        if (_current is not { } f || _files.FirstOrDefault(x => x.Range == f.Range && x.Path == path) is not { } target) return;
        if (target != f) await OpenAsync(target);
        if (_current == target && _shownFile == target) _monaco.Reveal(line, left: false);
    }

    /// <summary>Scrolls to the next (+1) or previous (−1) change; the page says which one it is.</summary>
    private void JumpChange(int by) => _monaco.Jump(by);

    private void UpdatePosition()
    {
        if (_position is null) return;
        var (at, n) = _shownChange;
        if (_shownConflict is not null)
        {
            _position.Text = n == 0 ? "" : at < 0 ? $"{n} conflict{(n == 1 ? "" : "s")}" : $"conflict {at + 1} of {n}";
            _position.Margin = new Thickness(0, 0, 6, 0);
            return;
        }
        _position.Text = n == 0 ? "No differences" : at < 0 ? $"{n} difference{(n == 1 ? "" : "s")}" : $"{at + 1} of {n} differences";
        _position.Margin = new Thickness(0, 0, 6, 0);
    }
}
