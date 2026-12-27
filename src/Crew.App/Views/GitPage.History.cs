using System.Diagnostics;
using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>The Git tab's middle: the picked branch, its commit graph, and the picked commit's files and diff.</summary>
internal sealed partial class GitPage
{
    private const double RowHeight = 30, LaneWidth = 14, LaneStart = 10;
    private const int FirstCommits = 40, MoreCommits = 150, KeptGraphs = 100;
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    private string? _selBranch;
    private LogCommit? _selCommit;
    private IReadOnlyList<CommitFile> _commitFiles = [];
    /// <summary>The picked commit's file whose diff is on screen (Ask Claude is told it).</summary>
    private string? _openFile;
    private int _commitLoad, _branchLoad;
    private CancellationTokenSource? _branchCts;

    /// <summary>
    /// A branch's graph as it was last shown (the last <see cref="KeptGraphs"/> branches looked at): which rows, in
    /// order. The rows themselves are in <see cref="_graphRows"/>, shared by every branch they appear in.
    /// </summary>
    private sealed class GraphView(string branch)
    {
        public string Branch { get; } = branch;
        public List<string> Rows { get; set; } = [];
        public Button? Older { get; set; }
        public int Limit { get; set; } = FirstCommits;
        public Dictionary<string, Border> Marks { get; set; } = [];
    }

    /// <summary>A commit's row in the graph and its selection mark.</summary>
    /// <param name="Dot">The commit's ring: filled when a remote has the commit, hollow while it's only on this PC (design O1).</param>
    private sealed record GraphCell(FrameworkElement Root, Border Mark, Ellipse Dot, string Lane, string Name);

    /// <summary>
    /// Every commit row built, keyed by what it draws (<see cref="RowKey"/>): a branch shown again, or one sharing
    /// history with a branch already seen, takes its rows from here and builds only new ones. At most
    /// <see cref="PooledRows"/> (the rows off screen go first).
    /// </summary>
    private readonly Dictionary<string, GraphCell> _graphRows = [];
    private const int PooledRows = 2500;

    /// <summary>The one panel the graph on screen is arranged in.</summary>
    private readonly StackPanel _graphPanel = new();

    private Dictionary<string, GraphView> _graphs = [];
    private LinkedList<string> _graphOrder = new();
    private GraphView? _graphView;
    private readonly Grid _graphHost = new();

    /// <summary>What the commit pane shows (repo, branch, checked-out branch, commit): the same again loads nothing.</summary>
    private string? _detailOf;

    private readonly TextBlock _branchTitle = new() { FontSize = 18, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _branchSub = new() { FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _createPr = CrewButton("", "Create PR", primary: true);
    private readonly Button _switchTo = CrewButton("", "Switch");
    private readonly Button _switchAll = CrewButton("", "Switch all"); // a linked project: every repository that has the branch
    private readonly Button _mergeInto = CrewButton("", "Merge");
    private readonly ScrollViewer _graphScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock _commitSha = new() { FontFamily = Mono, FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _commitTitle = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _commitMeta = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _cherry = CrewButton("", "Cherry-pick");
    private readonly Button _revert = CrewButton("", "Revert");
    private readonly Button _explain = CrewButton(ClaudeIcon(), "Explain");
    private readonly Button _wholeDiff = WholeButton(DiffPage.WholeFile);
    /// <summary>Every file back to how it was at the picked commit (not on the newest: they are that already).</summary>
    private readonly Button _restore = CrewButton("\uE777", "Restore");

    /// <summary>The newest commit of the branch on screen, and the name my commits carry in this repo.</summary>
    private string? _tip;
    private (string Repo, string Name) _me;

    /// <summary>A commit Claude made for me: its dot is filled and it goes by Claude's name. A teammate's keeps theirs.</summary>
    private bool Claudes(LogCommit c) => c.ByClaude && c.Author == _me.Name;
    private string Who(LogCommit c) => Claudes(c) ? "Claude" : c.Author;
    /// <summary>The commit's files, as folders that fold.</summary>
    private FileTreeView<CommitFile> _files = null!;
    private readonly MonacoDiffView _diff = new();
    private readonly TextBlock _diffNote = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16), Visibility = Visibility.Collapsed };
    private readonly Grid _detail = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel _middleSkeleton = SkeletonLines(6, 14);
    private readonly TextBlock _middleEmpty = new() { FontSize = 13, Margin = new Thickness(20), Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };

    private Grid MiddleColumn()
    {
        var p = P;
        _branchSub.Foreground = Theme.B(p.Text2);
        _commitSha.Foreground = Theme.B(p.AccentText);
        _commitMeta.Foreground = Theme.B(p.Text2);
        _diffNote.Foreground = Theme.B(p.Text3);
        _middleEmpty.Foreground = Theme.B(p.Text3);
        var icon = BranchIcon();
        icon.VerticalAlignment = VerticalAlignment.Center;
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { icon, _branchTitle } };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0), Children = { _createPr, _switchAll, _switchTo, _mergeInto } };
        var head = new StackPanel { Spacing = 4, Padding = new Thickness(20, 14, 20, 10), Children = { titleRow, _branchSub, actions } };
        _createPr.Click += (_, _) => { if (_selBranch is { } b) CreateOrViewPr(b); };
        _switchTo.Click += async (_, _) => { if (_selBranch is { } b) await SwitchAsync(b); };
        _switchAll.Click += (_, _) => { if (_selBranch is { } b) _ = SwitchLinkAsync(b); };
        _mergeInto.Click += async (_, _) => { if (_selBranch is { } b) await MergeAsync(b, _mergeInto); };

        _graphScroll.Content = new StackPanel { Padding = new Thickness(12, 0, 12, 8), Children = { _middleSkeleton, _middleEmpty, _graphHost } };
        _middleSkeleton.Margin = new Thickness(8, 8, 8, 0);

        // The commit: its sha and title across the whole width, then who and when beside its actions, then its
        // files beside the diff of the picked one.
        var detailHead = new Grid { ColumnSpacing = 10, Padding = new Thickness(20, 12, 16, 4) };
        detailHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        detailHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_commitTitle, 1);
        detailHead.Children.Add(_commitSha);
        detailHead.Children.Add(_commitTitle);
        var commitButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _wholeDiff, _explain, _cherry, _revert, _restore } };
        var metaRow = new Grid { ColumnSpacing = 10, Padding = new Thickness(20, 0, 16, 8) };
        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(commitButtons, 1);
        metaRow.Children.Add(_commitMeta);
        metaRow.Children.Add(commitButtons);
        _diff.OpenFile += OpenInDiff;
        WireReview();
        WireCompare();
        WireAskFrom();
        WireResolve();
        _files = new FileTreeView<CommitFile>(ChangedFile, f => { if (_selCommit is { } c) _ = ShowFileAsync(c, f); })
        {
            // Right-click a file: View in Files (the branch on screen's, else the one checked out), Copy path.
            RowRightTapped = (row, path, folder, at) =>
            {
                if (!folder) ShowChangedFileMenu(row, at, path, () => _ = ViewInFilesAsync(_repo, path, _selBranch ?? _current));
            },
        };
        var filesScroll = new ScrollViewer { Content = new StackPanel { Padding = new Thickness(12, 0, 8, 8), Children = { _files.Root } }, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalAnchorRatio = double.NaN };
        var diffHost = new Grid { Margin = new Thickness(0, 0, 12, 12), CornerRadius = new CornerRadius(8), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(1), Children = { _diff.Root, _diffNote } };
        var detailBody = new Grid();
        var filesCol = new ColumnDefinition { Width = ResizeGrip.ColumnWidth(FilesWidth, 230, 130, 520) };
        detailBody.ColumnDefinitions.Add(filesCol);
        detailBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(diffHost, 1);
        detailBody.Children.Add(filesScroll);
        detailBody.Children.Add(diffHost);
        ResizeGrip.LeftColumn(detailBody, () => filesCol, FilesWidth, 130, 520, 240, "Resize files");
        _detail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _detail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _detail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _detail.BorderBrush = Theme.B(p.Border);
        _detail.BorderThickness = new Thickness(0, 1, 0, 0);
        Grid.SetRow(metaRow, 1);
        Grid.SetRow(detailBody, 2);
        _detail.Children.Add(detailHead);
        _detail.Children.Add(metaRow);
        _detail.Children.Add(detailBody);
        _cherry.Click += async (_, _) => await CherryPickAsync();
        _revert.Click += async (_, _) => await RevertAsync();
        _restore.Click += async (_, _) => await RestoreAsync();
        // Every line of the file shown, or only the changes (the Diff tab's setting too): in place, nothing read again.
        _wholeDiff.Visibility = Visibility.Collapsed;
        _wholeDiff.Click += (_, _) =>
        {
            DiffPage.WholeFile = !DiffPage.WholeFile;
            ShowWhole(_wholeDiff, DiffPage.WholeFile);
            _diff.SetWhole(DiffPage.WholeFile);
        };
        _explain.Click += (_, _) => { if (_selCommit is { } c) { ChatToPage(); Ask(GitAssist.ExplainPrompt(c), whole: true); } };

        var col = new Grid();
        // The graph over the commit, 1 : 1.3 until the line between is dragged (then its share, at any window size).
        var graphRow = new RowDefinition { Height = ResizeGrip.Size(GraphHeight, new GridLength(1, GridUnitType.Star)), MinHeight = 100 };
        var detailRow = new RowDefinition { Height = new GridLength(1.3, GridUnitType.Star) };
        col.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        col.RowDefinitions.Add(graphRow);
        col.RowDefinitions.Add(detailRow);
        Grid.SetRow(_graphScroll, 1);
        Grid.SetRow(_detail, 2);
        col.Children.Add(head);
        col.Children.Add(_graphScroll);
        col.Children.Add(_detail);
        ResizeGrip.TopRow(col, graphRow, 1, detailRow, GraphHeight, 100, 160, "Resize commit graph");
        AllViewIn(col); // every commit of a linked project, in the branch's place
        PrViewIn(col);
        FileViewIn(col); // in the PR view's place: one of them shows at a time
        WorkViewIn(col); // the uncommitted changes (the Commit panel's Diff), over both while open
        return col;
    }

    /// <summary>A repo not seen yet: skeletons in the middle (its graphs, if any, are the repo's memory, not cleared here).</summary>
    private void ClearMiddle()
    {
        _branchCts?.Cancel();
        _graphHost.Children.Clear();
        _graphView = null;
        _detailOf = null;
        _detail.Visibility = Visibility.Collapsed;
        _branchTitle.Text = "";
        _branchSub.Text = "";
        _middleSkeleton.Visibility = Visibility.Visible;
        _middleEmpty.Visibility = Visibility.Collapsed;
    }

    private void SelectBranch(string? name)
    {
        if (name is null) return;
        CloseAll();
        var changed = name != _selBranch;
        _selBranch = name;
        _picked.Clear(); // a plain pick: this branch alone
        MarkSelectedBranch();
        if (changed) _selCommit = null;
        ShowAskWhere();
        _ = ShowBranchAsync(keepCommit: !changed, wait: changed);
    }

    /// <summary>
    /// The picked branch's header (at once) and graph: a kept graph shows at once, and is drawn again only when its
    /// commits changed. With <paramref name="wait"/> (a click), git is asked only once the clicks stop, so a fast run
    /// of clicks loads only the branch they end on.
    /// </summary>
    private async Task ShowBranchAsync(bool keepCommit, bool wait = false)
    {
        if (_selBranch is not { } name || _repo.Length == 0) return;
        var b = _branches.FirstOrDefault(x => x.Name == name);
        var now = DateTimeOffset.Now;
        _branchTitle.Text = name;
        _branchSub.Text = b is null ? "" : (b.Upstream is null ? "Not on the remote yet" : b.UpstreamGone ? $"{b.Upstream} is gone from the remote"
            : b.Ahead == 0 && b.Behind == 0 ? $"Up to date with {b.Upstream}" : $"{b.Ahead} ahead of {b.Upstream}, {b.Behind} behind")
            + $" · last commit {Ago(b.At, now)} ago" + (b.Current ? " · checked out" : "");
        _switchTo.Visibility = b is { Current: false } && b.Worktree.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _switchAll.Visibility = _link is null ? Visibility.Collapsed : _switchTo.Visibility;
        _mergeInto.Visibility = b is { Current: false } && _current.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Relabel(_mergeInto, "", $"Merge into {_current}");
        _createPr.Visibility = MainBranch() is { } main && name != main ? Visibility.Visible : Visibility.Collapsed;
        ShowPrButton(name);
        var load = ++_branchLoad;
        _branchCts?.Cancel();
        var cts = _branchCts = new CancellationTokenSource();
        // From memory first: the graph as it was last shown, at once. Git is asked after, and only what changed moves.
        var kept = _graphs.GetValueOrDefault(name);
        if (kept is { Rows.Count: > 0 } && kept.Rows.All(_graphRows.ContainsKey)) ShowGraph(kept);
        else
        {
            _graphHost.Children.Clear();
            _graphView = null;
            _middleSkeleton.Visibility = Visibility.Visible;
            _middleEmpty.Visibility = Visibility.Collapsed;
        }
        try
        {
            if (wait) await Task.Delay(140, cts.Token);
            var repo = _repo;
            var view = kept ?? new GraphView(name);
            var (commits, me, localOnly) = await Task.Run(async () => (await _git.LogAsync(repo, ["refs/heads/" + name], view.Limit, cts.Token),
                _me.Repo == repo ? _me.Name : await _git.UserAsync(repo, cts.Token), await LocalOnlyAsync(repo, name, view.Limit, cts.Token)));
            if (load != _branchLoad || repo != _repo) return;
            _me = (repo, me);
            _tip = commits.FirstOrDefault()?.Hash;
            if (!await DrawGraphAsync(view, commits, load)) return;
            PaintPushed(view, localOnly);
            ShowGraph(view);
            _middleSkeleton.Visibility = Visibility.Collapsed;
            _middleEmpty.Visibility = commits.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _middleEmpty.Text = "No commits on this branch yet.";
            var keep = keepCommit && _selCommit is { } sc && commits.Any(c => c.Hash == sc.Hash) ? _selCommit : commits.FirstOrDefault();
            if (keep is null) { }
            else if (_detailOf == DetailOf(keep)) { _selCommit = keep; MarkCommit(); ShowRestore(); } // already on screen
            else await SelectCommitAsync(keep);
        }
        catch (OperationCanceledException) { } // another branch was clicked
        catch (Exception ex)
        {
            Log.Error("git log", ex);
            Toast(_root, $"Couldn't read {name}'s history: {First(ex.Message)}", error: true);
        }
    }

    /// <summary>The branch's commits only on this PC; none when git can't say (the rings then all read as pushed).</summary>
    private async Task<IReadOnlySet<string>> LocalOnlyAsync(string repo, string branch, int max, CancellationToken ct)
    {
        try { return await _git.LocalOnlyAsync(repo, branch, max, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write($"git: not pushed of {branch}: {First(ex.Message)}"); return new HashSet<string>(); }
    }

    /// <summary>Each row's ring: filled when a remote has the commit, hollow while it's only on this PC. In place.</summary>
    private void PaintPushed(GraphView view, IReadOnlySet<string> localOnly)
    {
        foreach (var key in view.Rows)
        {
            if (!_graphRows.TryGetValue(key, out var cell)) continue;
            var local = localOnly.Contains(key[..key.IndexOf('|')]);
            cell.Dot.Fill = Theme.B(local ? P.Page : cell.Lane);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cell.Root, local ? cell.Name + ", not pushed" : cell.Name);
        }
    }

    private string DetailOf(LogCommit c) => $"{_repo}|{_selBranch}|{_current}|{c.Hash}";

    /// <summary>
    /// Puts a branch's graph on screen from the kept rows: only rows out of place move (two branches sharing history
    /// share rows), nothing is built.
    /// </summary>
    private void ShowGraph(GraphView view)
    {
        using var _ui = Crew.App.Services.UiWatch.Doing("git graph show");
        var moved = _graphView?.Branch != view.Branch;
        _graphView = view;
        List<UIElement> order = [.. view.Rows.Select(k => (UIElement)_graphRows[k].Root)];
        if (view.Older is { } older) order.Add(older);
        Place(_graphPanel, order);
        if (_graphHost.Children.Count != 1 || _graphHost.Children[0] != _graphPanel)
        {
            _graphHost.Children.Clear();
            _graphHost.Children.Add(_graphPanel);
        }
        _middleSkeleton.Visibility = Visibility.Collapsed;
        MarkCommit(); // a row shared with another branch may still carry that branch's mark
        if (moved) _graphScroll.ChangeView(null, 0, null, disableAnimation: true);
    }

    /// <summary>
    /// What a commit's row draws: the commit, its lanes and lines, the graph's width and its age as shown. Two rows
    /// with the same key look the same, so one is kept for both.
    /// </summary>
    private string RowKey(GraphRow r, double width, DateTimeOffset now) =>
        $"{r.Commit.Hash}|{Who(r.Commit)}|{r.Lane}|{r.Color}|{width}|{Ago(r.Commit.At, now)}|"
        + string.Join(";", r.Lines.Select(l => $"{l.FromLane},{(int)l.FromY},{l.ToLane},{(int)l.ToY},{l.Color}"));

    /// <summary>
    /// Lays out a branch's graph and builds only the rows not kept yet (a new commit, a lane that moved), in small
    /// batches so a click between them is handled at once. The branch's row list is then what <see cref="ShowGraph"/>
    /// arranges. False when another branch was picked meanwhile.
    /// </summary>
    private async Task<bool> DrawGraphAsync(GraphView view, IReadOnlyList<LogCommit> commits, int load)
    {
        var started = Stopwatch.StartNew();
        var rows = CommitGraph.Lay(commits);
        var lanes = rows.Count == 0 ? 1 : rows.Max(r => r.Lanes);
        var width = LaneStart * 2 + (lanes - 1) * LaneWidth;
        var now = DateTimeOffset.Now;
        var keys = rows.Select(r => RowKey(r, width, now)).ToList();
        var built = 0;
        for (var i = 0; i < rows.Count; i++)
        {
            if (_graphRows.ContainsKey(keys[i])) continue;
            _graphRows[keys[i]] = CommitRow(rows[i], width, now);
            if (++built % 12 != 0) continue;
            await Task.Delay(1);
            if (load != _branchLoad) return false;
        }
        if (commits.Count >= view.Limit)
        {
            if (view.Older is null)
            {
                var older = view.Older = CrewButton("", "Show older", text: true);
                older.Margin = new Thickness(4, 6, 0, 4);
                older.Click += (_, _) =>
                {
                    view.Limit += MoreCommits;
                    older.IsEnabled = false;
                    _ = ShowBranchAsync(keepCommit: true);
                };
            }
            view.Older.IsEnabled = true;
        }
        else view.Older = null;
        view.Rows = keys;
        view.Marks = rows.Select((r, i) => (r.Commit.Hash, _graphRows[keys[i]].Mark)).ToDictionary(x => x.Hash, x => x.Mark);
        _graphs[view.Branch] = view;
        _graphOrder.Remove(view.Branch);
        _graphOrder.AddFirst(view.Branch);
        while (_graphOrder.Count > KeptGraphs)
        {
            _graphs.Remove(_graphOrder.Last!.Value);
            _graphOrder.RemoveLast();
        }
        if (_graphRows.Count > PooledRows) // the rows off screen go; a branch that used them builds them again
        {
            var shown = keys.ToHashSet();
            foreach (var gone in _graphRows.Keys.Where(k => !shown.Contains(k)).ToList()) _graphRows.Remove(gone);
        }
        if (built > 0) Log.Write($"timing: git graph {view.Branch} {built} of {rows.Count} rows built in {started.ElapsedMilliseconds} ms");
        return true;
    }

    private static string LaneColor(int color)
    {
        var p = Theme.Current;
        string[] all = [p.AccentText, p.InfoText, p.SuccessText, p.ReviewText, p.WarningText, p.CriticalText];
        return all[color % all.Length];
    }

    /// <summary>A graph's line: straight in its lane, curved into another.</summary>
    private static Shape GraphStroke(Point from, Point to, Brush brush)
    {
        if (from.X == to.X) return new Line { X1 = from.X, Y1 = from.Y, X2 = to.X, Y2 = to.Y, Stroke = brush, StrokeThickness = 2 };
        var mid = (from.Y + to.Y) / 2;
        var figure = new PathFigure { StartPoint = from, IsClosed = false, IsFilled = false };
        figure.Segments.Add(new BezierSegment { Point1 = new Point(from.X, mid), Point2 = new Point(to.X, mid), Point3 = to });
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return new Microsoft.UI.Xaml.Shapes.Path { Data = geometry, Stroke = brush, StrokeThickness = 2 };
    }

    private GraphCell CommitRow(GraphRow r, double graphWidth, DateTimeOffset now)
    {
        var p = P;
        var canvas = new Canvas { Width = graphWidth, Height = RowHeight, IsHitTestVisible = false };
        static double X(int lane) => LaneStart + lane * LaneWidth;
        static double Y(GraphY y) => y switch { GraphY.Top => 0, GraphY.Middle => RowHeight / 2, _ => RowHeight };
        foreach (var l in r.Lines)
        {
            canvas.Children.Add(GraphStroke(new Point(X(l.FromLane), Y(l.FromY)), new Point(X(l.ToLane), Y(l.ToY)), Theme.B(LaneColor(l.Color))));
        }
        // Filled: on origin; hollow: only on this PC (PaintPushed sets it once that's read).
        var dot = new Ellipse { Width = 10, Height = 10, Fill = Theme.B(LaneColor(r.Color)), Stroke = Theme.B(LaneColor(r.Color)), StrokeThickness = 2 };
        Canvas.SetLeft(dot, X(r.Lane) - 5);
        Canvas.SetTop(dot, RowHeight / 2 - 5);
        canvas.Children.Add(dot);

        var c = r.Commit;
        var sha = new TextBlock { Text = c.Short, FontFamily = Mono, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.AccentText), VerticalAlignment = VerticalAlignment.Center };
        var subject = new TextBlock { Text = c.Subject, FontSize = 13, FontWeight = Claudes(c) ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var who = new TextBlock { Text = $"{Who(c)} · {Ago(c.At, now)}", FontSize = 11.5, Foreground = Theme.B(Claudes(c) ? p.AccentText : p.Text3), VerticalAlignment = VerticalAlignment.Center };
        var grid = new Grid { ColumnSpacing = 10, Height = RowHeight, Padding = new Thickness(0, 0, 10, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(graphWidth) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(sha, 1);
        Grid.SetColumn(subject, 2);
        Grid.SetColumn(who, 3);
        grid.Children.Add(canvas);
        grid.Children.Add(sha);
        grid.Children.Add(subject);
        grid.Children.Add(who);
        var mark = new Border { Background = Theme.Soft(p.Accent), CornerRadius = new CornerRadius(6), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        var card = new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(p.Card, 0), Child = new Grid { Children = { mark, grid } } };
        var root = Pressable(card, () => _ = SelectCommitAsync(c));
        root.RightTapped += (_, e) => { e.Handled = true; CommitMenu(root, e.GetPosition(root), c); };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(root, $"Commit {c.Short} {c.Subject}");
        return new GraphCell(root, mark, dot, LaneColor(r.Color), $"Commit {c.Short} {c.Subject}");
    }

    private void MarkCommit()
    {
        if (_graphView is null) return;
        foreach (var (hash, mark) in _graphView.Marks)
            mark.Visibility = hash == _selCommit?.Hash ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Shows a commit: its line, its files, and the first file's diff.</summary>
    private async Task SelectCommitAsync(LogCommit c)
    {
        _selCommit = c;
        _detailOf = DetailOf(c);
        _openFile = null;
        MarkCommit();
        ShowAskContext();
        var load = ++_commitLoad;
        var now = DateTimeOffset.Now;
        _detail.Visibility = Visibility.Visible;
        _commitSha.Text = c.Short;
        _commitTitle.Text = c.Subject;
        var age = Ago(c.At, now);
        _commitMeta.Text = $"{Who(c)} · {(age == "now" ? age : age + " ago")} · " + (c.Parents.Count switch
        {
            0 => "the first commit",
            1 => "parent " + c.Parents[0][..Math.Min(7, c.Parents[0].Length)],
            _ => "merge of " + string.Join(" and ", c.Parents.Select(x => x[..Math.Min(7, x.Length)])),
        });
        // Revert only on the checked-out branch; cherry-pick brings it from another one.
        var onCurrent = _selBranch == _current;
        _revert.Visibility = onCurrent ? Visibility.Visible : Visibility.Collapsed;
        _cherry.Visibility = !onCurrent && _current.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowRestore();
        Relabel(_cherry, "", "Cherry-pick");
        _files.Show([]);
        try
        {
            var repo = _repo;
            var files = await Task.Run(() => _git.FilesAsync(repo, c.Hash, CancellationToken.None));
            if (load != _commitLoad) return;
            _commitFiles = files;
            _files.Show(files);
            // A diff loads only on a click: drawing a big commit's first file at once held the page up.
            ShowDiffNote(files.Count > 0 ? "Click a file to view its diff." : "This commit changes no files.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("git commit", ex);
            ShowDiffNote("Couldn't read this commit: " + First(ex.Message));
        }
    }

    internal static FileLook ChangedFile(CommitFile f) => new(f.Path, f.Status, f.Added, f.Removed);

    private async Task ShowFileAsync(LogCommit c, CommitFile f)
    {
        var load = _commitLoad;
        _files.Pick(f);
        _openFile = f.Path;
        ShowAskContext();
        try
        {
            var repo = _repo;
            var unified = await Task.Run(() => _git.FileDiffAsync(repo, c.Hash, f.Path, f.OldPath, CancellationToken.None));
            if (load != _commitLoad) return;
            var rows = GitDiffService.Rows(unified);
            if (rows.Count == 0) { ShowDiffNote(f.Status == "R" ? "Renamed, content unchanged." : "No text changes (a binary file?)."); return; }
            var (oldText, newText) = GitDiffService.Sides(rows);
            _diffNote.Visibility = Visibility.Collapsed;
            _diff.Root.Visibility = Visibility.Visible;
            _wholeDiff.Visibility = Visibility.Visible;
            ShowWhole(_wholeDiff, DiffPage.WholeFile); // the Diff tab may have changed it
            var parent = c.Parents.Count > 0 ? c.Parents[0][..Math.Min(7, c.Parents[0].Length)] : "empty";
            var files = _commitFiles;
            bool InCommit(string path) => files.Any(x => x.Path == path);
            _diff.Place = left => Task.FromResult(!left ? new CodePlace(repo, c.Hash, c.Short, InCommit)
                : c.Parents.Count > 0 ? new CodePlace(repo, c.Parents[0], parent, InCommit) : null);
            _openInDiff = path => files.FirstOrDefault(x => x.Path == path) is { } other ? ShowFileAsync(c, other) : Task.CompletedTask;
            _shownDiff = (c, f, oldText, newText);
            // A comment on a line waits in Ask Claude's thread; a change Claude made is a review, Keep · Drop per hunk.
            _diff.Show(f.Path, parent, c.Short, oldText, newText, DiffPage.WholeFile, CommentDrafts(c.Hash, f.Path), commentable: true, toThread: true,
                review: ReviewCard(c.Hash) is null ? null : ReviewOf(c.Hash, f.Path));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("git file diff", ex);
            ShowDiffNote("Couldn't read the diff: " + First(ex.Message));
        }
    }

    /// <summary>Opens another file of the diff on screen by its path.</summary>
    private Func<string, Task>? _openInDiff;

    /// <summary>Ctrl+click led to another file of the diff: that file opens, the cursor on the line.</summary>
    private async void OpenInDiff(string path, int line)
    {
        if (_openInDiff is not { } open) return;
        await open(path);
        if (_diff.Root.Visibility == Visibility.Visible) _diff.Reveal(line, left: false);
    }

    private void ShowDiffNote(string text)
    {
        _shownDiff = null;
        _diffNote.Text = text;
        _diffNote.Visibility = Visibility.Visible;
        _diff.Root.Visibility = Visibility.Collapsed;
        _wholeDiff.Visibility = Visibility.Collapsed;
    }

    private async Task CherryPickAsync()
    {
        if (_selCommit is not { } c) return;
        if (!await ConfirmAsync(_root.XamlRoot, $"Cherry-pick {c.Short} onto {_current}?", $"\"{c.Subject}\" becomes a new commit on {_current}. If it would conflict, nothing changes.", "Cherry-pick", "Cancel")) return;
        await RunAsync($"Cherry-picked {c.Short} onto {_current}", ct => _git.CherryPickAsync(_repo, c, ct),
            $"Cherry-picking {c.Short} \"{c.Subject}\" onto {_current} conflicts. Which files clash, and how do I resolve it?",
            new ResolveOp(ResolveOp.CherryPick, _current, c.Hash, $"Cherry-picking {c.Short} onto {_current}", c.Parents.Count > 1));
    }

    private async Task RevertAsync()
    {
        if (_selCommit is not { } c) return;
        if (!await ConfirmAsync(_root.XamlRoot, $"Revert {c.Short}?", $"A new commit on {_current} undoes \"{c.Subject}\". If it would conflict, nothing changes.", "Revert", "Cancel")) return;
        await RunAsync($"Reverted {c.Short}", ct => _git.RevertAsync(_repo, c, ct),
            $"Reverting {c.Short} \"{c.Subject}\" conflicts. What would I have to resolve?",
            new ResolveOp(ResolveOp.Revert, _current, c.Hash, $"Reverting {c.Short} on {_current}", c.Parents.Count > 1));
    }

    private void ShowRestore() =>
        _restore.Visibility = _selCommit is { } c && _tip is not null && c.Hash != _tip ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Restore: the branch's files as they were at the picked commit, as a new commit.</summary>
    private async Task RestoreAsync()
    {
        if (_selCommit is not { } c || _selBranch is not { } branch) return;
        if (!await ConfirmAsync(_root.XamlRoot, $"Restore {c.Short}?", $"A new commit on {branch} brings every file back to how it was at \"{c.Subject}\". The later commits stay in the history.", "Restore", "Cancel")) return;
        await RunAsync($"Restored {c.Short} on {branch}", ct => _git.RestoreAsync(_repo, branch, c, ct));
    }

    // ---- Create PR ----------------------------------------------------------------------------------------------

    /// <summary>The repo's main branch: the first of Settings' base branches here, else main / master.</summary>
    private string? MainBranch()
    {
        var names = _branches.Select(b => b.Name).ToHashSet();
        return _host.Settings.BaseBranches.Concat(["main", "master", "develop", "dev"]).FirstOrDefault(names.Contains);
    }

    /// <summary>
    /// A pull request being written, by repo and branch: what's in the box (kept when it closes, filled in when it opens
    /// again) and Claude's writing, which carries on with the box closed and lands here.
    /// </summary>
    private sealed class PrDraft
    {
        public string? Into { get; set; }
        public string? Title { get; set; }
        public string? Body { get; set; }
        public bool Draft { get; set; }
        public bool Writing { get; set; }

        /// <summary>The open box shows what Claude wrote (or stops waiting for it); null while the box is closed.</summary>
        public Action? Done { get; set; }
    }

    private readonly Dictionary<(string Repo, string Branch), PrDraft> _prDrafts = [];

    /// <summary>Create PR: into which branch, the title and description (AI can write them), draft or not.</summary>
    private void CreatePr(FrameworkElement anchor, string branch)
    {
        if (PartsWith(branch).Count > 1) { CreateLinkedPrs(anchor, branch); return; } // one in each repository that has it
        var p = P;
        var repo = _repo;
        var key = (repo, branch);
        var d = _prDrafts.GetValueOrDefault(key) ?? new PrDraft();
        var b = _branches.FirstOrDefault(x => x.Name == branch);
        var into = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var name in _branches.Select(x => x.Name).Where(n => n != branch)) into.Items.Add(name);
        into.SelectedItem = d.Into is { } kept && into.Items.Contains(kept) ? kept : MainBranch() is { } main && main != branch ? main : into.Items.FirstOrDefault();
        // A branch an issue's thread works on: the key leads the title (how Jira links it), the issue's link ends the description.
        var issue = IssueOfBranch(repo, branch);
        var title = new TextBox { Header = "Title", Text = d.Title ?? (issue is { } i ? IssueFlow.PrTitle(i.Key, i.Topic) : b?.Subject ?? branch) };
        var body = new TextBox { Header = "Description", Text = d.Body ?? (issue is { } j ? $"Jira: {_host.Settings.IssueUrl(j.Key)}" : ""), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 150 };
        var draft = new CheckBox { Content = "Draft", IsChecked = d.Draft };
        var write = CrewButton(ClaudeIcon(), "Write with Claude");
        var create = CrewButton("", "Create PR", primary: true);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { create, write, draft } };
        // One width for the whole box (a flyout is at most 456 wide): a long branch name, on either side, is cut short
        // (…) instead of widening the row, which pushed the box past its edge with a scroll bar under it.
        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 200 });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var from = new TextBlock { Text = branch, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var word = new TextBlock { Text = "into", Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(word, 1);
        Grid.SetColumn(into, 2);
        head.Children.Add(from);
        head.Children.Add(word);
        head.Children.Add(into);
        var flyout = new Flyout { FlyoutPresenterStyle = BranchDropdown.Presenter(480, new Thickness(20, 16, 20, 16)), Content = new StackPanel { Width = 420, Spacing = 12, Children = { new TextBlock { Text = "Create pull request", FontSize = 16, FontWeight = FontWeights.SemiBold }, head, title, body, buttons } } };

        // What's in the box goes into the draft when it closes; Claude's writing keeps going and lands in the draft.
        void Keep() => (d.Into, d.Title, d.Body, d.Draft) = (into.SelectedItem as string, title.Text, body.Text, draft.IsChecked == true);
        void Show()
        {
            write.IsEnabled = !d.Writing;
            if (d.Writing) return;
            title.Text = d.Title ?? title.Text;
            body.Text = d.Body ?? body.Text;
        }
        _prDrafts[key] = d;
        d.Done = Show;
        write.IsEnabled = !d.Writing;
        flyout.Closed += (_, _) =>
        {
            Keep();
            d.Done = null;
        };
        write.Click += (_, _) =>
        {
            if (into.SelectedItem is not string target || d.Writing) return;
            Keep();
            _ = WritePrAsync(anchor, repo, branch, target, d);
            write.IsEnabled = false;
        };
        create.Click += async (_, _) =>
        {
            if (into.SelectedItem is not string target || title.Text.Trim().Length == 0) return;
            flyout.Hide();
            var number = 0;
            await RunAsync("", async ct =>
            {
                if (b is null || b.Upstream is null || b.UpstreamGone || b.Ahead > 0) await _git.PushBranchAsync(repo, branch, ct);
                number = await _prs.CreateAsync(repo, branch, target, title.Text, body.Text, draft.IsChecked == true, ct);
                if (!d.Writing) _prDrafts.Remove(key); // done with it (a write still running lands nowhere now)
                if (number > 0) LinkPr(repo, branch, number); // an issue's thread on the branch has its PR
                if (number > 0) Toast(_root, $"Opened pull request #{number}: {title.Text.Trim()}", action: ("Open", () => _openPr(repo, number)));
                else Toast(_root, "Opened the pull request");
                _ = LoadPrsAsync("open", force: true); // its branch gets its line, its list its row
            });
        };
        flyout.ShowAt(anchor);
    }

    /// <summary>
    /// Claude writes the pull request's title and description into the draft. With the box open they show at once;
    /// closed, a toast says they're ready and opens the box with them. For a linked project, one text for <paramref name="all"/>.
    /// </summary>
    private async Task WritePrAsync(FrameworkElement anchor, string repo, string branch, string target, PrDraft d, IReadOnlyList<string>? all = null, string? link = null)
    {
        d.Writing = true;
        string? failed = null;
        try
        {
            string commits;
            if (all is null) commits = string.Join("; ", (await _git.LogAsync(repo, [$"refs/heads/{target}..refs/heads/{branch}"], 30, CancellationToken.None)).Select(c => c.Subject));
            else commits = string.Join(". ", await Task.WhenAll(all.Select(r => Task.Run(async () => $"In {Name(r)}: "
                + (await _linkedPrs.RangeAsync(r, branch, target, CancellationToken.None) is { } range ? string.Join("; ", (await _git.LogAsync(r, [range], 30, CancellationToken.None)).Select(c => c.Subject)) : "none")))));
            var question = $"Write a pull request from {branch} into {target}{(all is { Count: > 1 } ? ", one text for the same work in several repositories" : "")}. Its commits: " + commits +
                ". First line: the title (under 70 characters, no prefix). Then a blank line and the description: what changed and why, as short bullet points. Only the pull request text.";
            var state = State();
            var (answer, _, error) = await Task.Run(() => GitAssist.AskAsync(_host.Relay, state, [], question, _host.Settings, CancellationToken.None, _host.Health, repo, limit: Crew.Core.Ai.RelayClient.CallTimeout, readsGit: p => Crew.Core.Ai.RelayAgents.ReadOnlyRunsGit(p)));
            if (answer is null) failed = error ?? "no answer";
            else
            {
                var lines = answer.Text.Trim().Split('\n');
                d.Title = lines[0].Trim().TrimStart('#', ' ');
                d.Body = string.Join("\n", lines.Skip(1)).Trim();
                if ((all ?? [repo]).Select(r => IssueOfBranch(r, branch)).FirstOrDefault(i => i is not null) is { } issue)
                {
                    d.Title = IssueFlow.PrTitle(issue.Key, d.Title);
                    d.Body = $"{d.Body}\n\nJira: {_host.Settings.IssueUrl(issue.Key)}".Trim();
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { failed = First(ex.Message); }
        finally { d.Writing = false; }
        if (failed is not null) Toast(_root, $"Claude couldn't write the pull request for {branch}: {failed}", error: true);
        if (d.Done is { } open) { open(); return; }
        if (failed is not null || !_prDrafts.ContainsKey((link ?? repo, branch))) return;
        // The box was closed meanwhile: what Claude wrote waits in the draft.
        Toast(_root, $"Claude wrote the pull request for {branch}", action: ("Open", () =>
        {
            if (link is not null ? _link?.Tag != link : _repo != repo) { Toast(_root, $"It's in {(link is null ? Name(repo) : Links().FirstOrDefault(l => l.Tag == link)?.Name)}: open that, then Create PR on {branch}."); return; }
            CreatePr(anchor.XamlRoot is not null ? anchor : _root, branch);
        }));
    }
}
