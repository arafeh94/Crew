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
    private const int MaxCommits = 150;
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    private string? _selBranch;
    private LogCommit? _selCommit;
    private string? _historyBranch;
    private IReadOnlyList<CommitFile> _commitFiles = [];
    private string? _graphKey;
    private int _commitLoad;

    private readonly TextBlock _branchTitle = new() { FontSize = 18, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _branchSub = new() { FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _createPr = CrewButton("", "Create PR", primary: true);
    private readonly Button _switchTo = CrewButton("", "Switch");
    private readonly Button _mergeInto = CrewButton("", "Merge");
    private readonly StackPanel _graph = new();
    private readonly ScrollViewer _graphScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Dictionary<string, (Border Root, Border Mark)> _commitRows = [];
    private readonly TextBlock _commitSha = new() { FontFamily = Mono, FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _commitTitle = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _commitMeta = new() { FontSize = 12 };
    private readonly Button _cherry = CrewButton("", "Cherry-pick");
    private readonly Button _revert = CrewButton("", "Revert");
    private readonly Button _explain = CrewButton("\uE945", "Explain");
    private readonly StackPanel _files = new() { Spacing = 2 };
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
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0), Children = { _createPr, _switchTo, _mergeInto } };
        var head = new StackPanel { Spacing = 4, Padding = new Thickness(20, 14, 20, 10), Children = { titleRow, _branchSub, actions } };
        _createPr.Click += (_, _) => { if (_selBranch is { } b) CreatePr(_createPr, b); };
        _switchTo.Click += async (_, _) => { if (_selBranch is { } b) await SwitchAsync(b); };
        _mergeInto.Click += async (_, _) => { if (_selBranch is { } b) await MergeAsync(b); };

        _graphScroll.Content = new StackPanel { Padding = new Thickness(12, 0, 12, 8), Children = { _middleSkeleton, _middleEmpty, _graph } };
        _middleSkeleton.Margin = new Thickness(8, 8, 8, 0);

        // The commit: its line, then its files beside the diff of the picked one.
        var detailHead = new Grid { ColumnSpacing = 10, Padding = new Thickness(20, 12, 16, 8) };
        detailHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        detailHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        detailHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var commitButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _cherry, _revert, _explain } };
        Grid.SetColumn(_commitTitle, 1);
        Grid.SetColumn(commitButtons, 2);
        detailHead.Children.Add(_commitSha);
        detailHead.Children.Add(_commitTitle);
        detailHead.Children.Add(commitButtons);
        _commitMeta.Margin = new Thickness(20, 0, 20, 8);
        var filesScroll = new ScrollViewer { Content = new StackPanel { Padding = new Thickness(12, 0, 8, 8), Children = { _files } }, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var diffHost = new Grid { Margin = new Thickness(0, 0, 12, 12), CornerRadius = new CornerRadius(8), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(1), Children = { _diff.Root, _diffNote } };
        var detailBody = new Grid();
        detailBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        detailBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(diffHost, 1);
        detailBody.Children.Add(filesScroll);
        detailBody.Children.Add(diffHost);
        _detail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _detail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _detail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _detail.BorderBrush = Theme.B(p.Border);
        _detail.BorderThickness = new Thickness(0, 1, 0, 0);
        Grid.SetRow(_commitMeta, 1);
        Grid.SetRow(detailBody, 2);
        _detail.Children.Add(detailHead);
        _detail.Children.Add(_commitMeta);
        _detail.Children.Add(detailBody);
        _cherry.Click += async (_, _) => await CherryPickAsync();
        _revert.Click += async (_, _) => await RevertAsync();
        _explain.Click += (_, _) => { if (_selCommit is { } c) Ask($"Explain commit {c.Short} \"{c.Subject}\": what it changes and why, and anything risky."); };

        var col = new Grid();
        col.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        col.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 140 });
        col.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.3, GridUnitType.Star) });
        Grid.SetRow(_graphScroll, 1);
        Grid.SetRow(_detail, 2);
        col.Children.Add(head);
        col.Children.Add(_graphScroll);
        col.Children.Add(_detail);
        return col;
    }

    private void ClearMiddle()
    {
        _graph.Children.Clear();
        _commitRows.Clear();
        _graphKey = null;
        _detail.Visibility = Visibility.Collapsed;
        _branchTitle.Text = "";
        _branchSub.Text = "";
        _middleSkeleton.Visibility = Visibility.Visible;
        _middleEmpty.Visibility = Visibility.Collapsed;
    }

    private void SelectBranch(string? name)
    {
        if (name is null) return;
        var changed = name != _selBranch;
        _selBranch = name;
        MarkSelectedBranch();
        if (changed) _selCommit = null;
        _ = ShowBranchAsync(keepCommit: !changed);
    }

    /// <summary>The picked branch's header and graph: rebuilt only when its commits changed.</summary>
    private async Task ShowBranchAsync(bool keepCommit)
    {
        if (_selBranch is not { } name || _repo.Length == 0) return;
        var b = _branches.FirstOrDefault(x => x.Name == name);
        var now = DateTimeOffset.Now;
        _branchTitle.Text = name;
        _branchSub.Text = b is null ? "" : (b.Upstream is null ? "Not on the remote yet" : b.UpstreamGone ? $"{b.Upstream} is gone from the remote"
            : b.Ahead == 0 && b.Behind == 0 ? $"Up to date with {b.Upstream}" : $"{b.Ahead} ahead of {b.Upstream}, {b.Behind} behind")
            + $" · last commit {Ago(b.At, now)} ago" + (b.Current ? " · checked out" : "");
        _switchTo.Visibility = b is { Current: false } && b.Worktree.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _mergeInto.Visibility = b is { Current: false } && _current.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Relabel(_mergeInto, "", $"Merge into {_current}");
        _createPr.Visibility = MainBranch() is { } main && name != main ? Visibility.Visible : Visibility.Collapsed;
        try
        {
            var repo = _repo;
            var commits = await _git.LogAsync(repo, ["refs/heads/" + name], MaxCommits, CancellationToken.None);
            if (repo != _repo || name != _selBranch) return;
            var key = name + "|" + string.Join(",", commits.Select(c => c.Hash));
            if (key != _graphKey) DrawGraph(commits, key);
            _middleSkeleton.Visibility = Visibility.Collapsed;
            _middleEmpty.Visibility = commits.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _middleEmpty.Text = "No commits on this branch yet.";
            var keep = keepCommit && _selCommit is { } sc && commits.Any(c => c.Hash == sc.Hash) ? _selCommit : commits.FirstOrDefault();
            if (keep is not null && keep.Hash != _selCommit?.Hash) await SelectCommitAsync(keep);
            else if (keep is not null) MarkCommit();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("git log", ex);
            Toast(_root, $"Couldn't read {name}'s history: {First(ex.Message)}", error: true);
        }
    }

    /// <summary>The graph: one row per commit, its lanes drawn in its own canvas, so rows stack into one picture.</summary>
    private void DrawGraph(IReadOnlyList<LogCommit> commits, string key)
    {
        var started = Stopwatch.StartNew();
        _graphKey = key;
        _graph.Children.Clear();
        _commitRows.Clear();
        var rows = CommitGraph.Lay(commits);
        var lanes = rows.Count == 0 ? 1 : rows.Max(r => r.Lanes);
        var width = LaneStart * 2 + (lanes - 1) * LaneWidth;
        var now = DateTimeOffset.Now;
        foreach (var r in rows) _graph.Children.Add(CommitRow(r, width, now));
        if (started.ElapsedMilliseconds > 30) Log.Write($"timing: git graph {rows.Count} rows in {started.ElapsedMilliseconds} ms");
    }

    private static string LaneColor(int color)
    {
        var p = Theme.Current;
        string[] all = [p.AccentText, p.InfoText, p.SuccessText, p.ReviewText, p.WarningText, p.CriticalText];
        return all[color % all.Length];
    }

    private Border CommitRow(GraphRow r, double graphWidth, DateTimeOffset now)
    {
        var p = P;
        var canvas = new Canvas { Width = graphWidth, Height = RowHeight, IsHitTestVisible = false };
        static double X(int lane) => LaneStart + lane * LaneWidth;
        static double Y(GraphY y) => y switch { GraphY.Top => 0, GraphY.Middle => RowHeight / 2, _ => RowHeight };
        foreach (var l in r.Lines)
        {
            var brush = Theme.B(LaneColor(l.Color));
            if (l.FromLane == l.ToLane)
                canvas.Children.Add(new Line { X1 = X(l.FromLane), Y1 = Y(l.FromY), X2 = X(l.ToLane), Y2 = Y(l.ToY), Stroke = brush, StrokeThickness = 2 });
            else
            {
                var (from, to) = (new Point(X(l.FromLane), Y(l.FromY)), new Point(X(l.ToLane), Y(l.ToY)));
                var mid = (from.Y + to.Y) / 2;
                var figure = new PathFigure { StartPoint = from, IsClosed = false, IsFilled = false };
                figure.Segments.Add(new BezierSegment { Point1 = new Point(from.X, mid), Point2 = new Point(to.X, mid), Point3 = to });
                var geometry = new PathGeometry();
                geometry.Figures.Add(figure);
                canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = geometry, Stroke = brush, StrokeThickness = 2 });
            }
        }
        var dot = new Ellipse { Width = 10, Height = 10, Fill = Theme.B(r.Commit.Parents.Count > 1 ? LaneColor(r.Color) : p.Page), Stroke = Theme.B(LaneColor(r.Color)), StrokeThickness = 2 };
        Canvas.SetLeft(dot, X(r.Lane) - 5);
        Canvas.SetTop(dot, RowHeight / 2 - 5);
        canvas.Children.Add(dot);

        var c = r.Commit;
        var sha = new TextBlock { Text = c.Short, FontFamily = Mono, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.AccentText), VerticalAlignment = VerticalAlignment.Center };
        var subject = new TextBlock { Text = c.Subject, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var who = new TextBlock { Text = $"{c.Author} · {Ago(c.At, now)}", FontSize = 11.5, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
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
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(root, $"Commit {c.Short} {c.Subject}");
        _commitRows[c.Hash] = (root, mark);
        return root;
    }

    private void MarkCommit()
    {
        foreach (var (hash, row) in _commitRows)
            row.Mark.Visibility = hash == _selCommit?.Hash ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Shows a commit: its line, its files, and the first file's diff.</summary>
    private async Task SelectCommitAsync(LogCommit c)
    {
        _selCommit = c;
        _commitDiffForAi = null;
        MarkCommit();
        MarkHistory();
        var load = ++_commitLoad;
        var now = DateTimeOffset.Now;
        _detail.Visibility = Visibility.Visible;
        _commitSha.Text = c.Short;
        _commitTitle.Text = c.Subject;
        _commitMeta.Text = $"{c.Author} · {Ago(c.At, now)} ago · " + (c.Parents.Count switch
        {
            0 => "the first commit",
            1 => "parent " + c.Parents[0][..Math.Min(7, c.Parents[0].Length)],
            _ => "merge of " + string.Join(" and ", c.Parents.Select(x => x[..Math.Min(7, x.Length)])),
        });
        // Revert only on the checked-out branch; cherry-pick brings it from another one.
        var onCurrent = _selBranch == _current;
        _revert.Visibility = onCurrent ? Visibility.Visible : Visibility.Collapsed;
        _cherry.Visibility = !onCurrent && _current.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Relabel(_cherry, "", "Cherry-pick");
        _files.Children.Clear();
        try
        {
            var files = await _git.FilesAsync(_repo, c.Hash, CancellationToken.None);
            if (load != _commitLoad) return;
            _commitFiles = files;
            foreach (var f in files) _files.Children.Add(FileRow(c, f));
            if (files.Count > 0) await ShowFileAsync(c, files[0]);
            else ShowDiffNote("This commit changes no files.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("git commit", ex);
            ShowDiffNote("Couldn't read this commit: " + First(ex.Message));
        }
    }

    private Border FileRow(LogCommit c, CommitFile f)
    {
        var p = P;
        var statusHex = f.Status switch { "A" => p.SuccessText, "D" => p.CriticalText, "R" => p.InfoText, _ => p.WarningText };
        var name = System.IO.Path.GetFileName(f.Path);
        var grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(8, 5, 8, 5) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var status = new TextBlock { Text = f.Status, FontWeight = FontWeights.Bold, FontSize = 12, Foreground = Theme.B(statusHex), VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { Text = name, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(label, f.Path);
        var counts = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.B(p.SuccessText), Text = $"+{f.Added} −{f.Removed}" };
        Grid.SetColumn(label, 1);
        Grid.SetColumn(counts, 2);
        grid.Children.Add(status);
        grid.Children.Add(label);
        grid.Children.Add(counts);
        var card = new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(p.Card, 0), Child = grid };
        return Pressable(card, () => _ = ShowFileAsync(c, f));
    }

    private async Task ShowFileAsync(LogCommit c, CommitFile f)
    {
        var load = _commitLoad;
        try
        {
            var unified = await _git.FileDiffAsync(_repo, c.Hash, f.Path, f.OldPath, CancellationToken.None);
            if (load != _commitLoad) return;
            var rows = GitDiffService.Rows(unified);
            if (rows.Count == 0) { ShowDiffNote(f.Status == "R" ? "Renamed, content unchanged." : "No text changes (a binary file?)."); return; }
            var (oldText, newText) = GitDiffService.Sides(rows);
            _diffNote.Visibility = Visibility.Collapsed;
            _diff.Root.Visibility = Visibility.Visible;
            var parent = c.Parents.Count > 0 ? c.Parents[0][..Math.Min(7, c.Parents[0].Length)] : "empty";
            _diff.Show(f.Path, parent, c.Short, oldText, newText, false, 12.5, []);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("git file diff", ex);
            ShowDiffNote("Couldn't read the diff: " + First(ex.Message));
        }
    }

    private void ShowDiffNote(string text)
    {
        _diffNote.Text = text;
        _diffNote.Visibility = Visibility.Visible;
        _diff.Root.Visibility = Visibility.Collapsed;
    }

    private async Task CherryPickAsync()
    {
        if (_selCommit is not { } c) return;
        if (!await ConfirmAsync(_root.XamlRoot, $"Cherry-pick {c.Short} onto {_current}?", $"\"{c.Subject}\" becomes a new commit on {_current}. If it would conflict, nothing changes.", "Cherry-pick", "Cancel")) return;
        await RunAsync($"Cherry-picked {c.Short} onto {_current}", ct => _git.CherryPickAsync(_repo, c, ct),
            $"Cherry-picking {c.Short} \"{c.Subject}\" onto {_current} conflicts. Which files clash, and how do I resolve it?");
    }

    private async Task RevertAsync()
    {
        if (_selCommit is not { } c) return;
        if (!await ConfirmAsync(_root.XamlRoot, $"Revert {c.Short}?", $"A new commit on {_current} undoes \"{c.Subject}\". If it would conflict, nothing changes.", "Revert", "Cancel")) return;
        await RunAsync($"Reverted {c.Short}", ct => _git.RevertAsync(_repo, c, ct),
            $"Reverting {c.Short} \"{c.Subject}\" conflicts. What would I have to resolve?");
    }

    // ---- History (left tab): the checked-out branch's commits --------------------------------------------------

    private async Task LoadHistoryAsync()
    {
        if (_repo.Length == 0 || _current.Length == 0) return;
        try
        {
            var repo = _repo;
            var commits = await _git.LogAsync(repo, ["HEAD"], 100, CancellationToken.None);
            if (repo != _repo) return;
            _historyBranch = _current;
            var now = DateTimeOffset.Now;
            foreach (var gone in _historyRows.Keys.Except(commits.Select(c => c.Hash)).ToList())
            {
                _historyList.Children.Remove(_historyRows[gone]);
                _historyRows.Remove(gone);
            }
            for (var i = 0; i < commits.Count; i++)
            {
                var c = commits[i];
                if (!_historyRows.TryGetValue(c.Hash, out var row)) _historyRows[c.Hash] = row = HistoryRow(c, now);
                if (_historyList.Children.IndexOf(row) != i)
                {
                    _historyList.Children.Remove(row);
                    _historyList.Children.Insert(i, row);
                }
            }
            MarkHistory();
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Error("git history", ex); }
    }

    private Border HistoryRow(LogCommit c, DateTimeOffset now)
    {
        var p = P;
        var mark = new Border { Background = Theme.Soft(p.Accent), CornerRadius = new CornerRadius(6), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        var text = new StackPanel
        {
            Spacing = 2,
            Padding = new Thickness(12, 7, 10, 7),
            Children =
            {
                new TextBlock { Text = c.Subject, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock
                {
                    FontSize = 11.5,
                    Inlines =
                    {
                        new Microsoft.UI.Xaml.Documents.Run { Text = c.Short + "  ", FontFamily = Mono, Foreground = Theme.B(p.AccentText) },
                        new Microsoft.UI.Xaml.Documents.Run { Text = $"{c.Author} · {Ago(c.At, now)}", Foreground = Theme.B(p.Text2) },
                    },
                },
            },
        };
        var card = new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(p.Card, 0), Child = new Grid { Children = { mark, text } }, Tag = mark };
        return Pressable(card, () =>
        {
            if (_selBranch != _current) { _selBranch = _current; MarkSelectedBranch(); _selCommit = c; _ = ShowBranchAsync(keepCommit: true); }
            else _ = SelectCommitAsync(c);
        });
    }

    private void MarkHistory()
    {
        foreach (var (hash, row) in _historyRows)
            ((Border)row.Tag).Visibility = hash == _selCommit?.Hash ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- Create PR ----------------------------------------------------------------------------------------------

    /// <summary>The repo's main branch: the first of Settings' base branches here, else main / master.</summary>
    private string? MainBranch()
    {
        var names = _branches.Select(b => b.Name).ToHashSet();
        return _host.Settings.BaseBranches.Concat(["main", "master", "develop", "dev"]).FirstOrDefault(names.Contains);
    }

    /// <summary>Create PR: into which branch, the title and description (AI can write them), draft or not.</summary>
    private void CreatePr(FrameworkElement anchor, string branch)
    {
        var p = P;
        var b = _branches.FirstOrDefault(x => x.Name == branch);
        var into = new ComboBox { MinWidth = 220 };
        foreach (var name in _branches.Select(x => x.Name).Where(n => n != branch)) into.Items.Add(name);
        into.SelectedItem = MainBranch() is { } main && main != branch ? main : into.Items.FirstOrDefault();
        var title = new TextBox { Header = "Title", Text = b?.Subject ?? branch, Width = 420 };
        var body = new TextBox { Header = "Description", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 150, Width = 420 };
        var draft = new CheckBox { Content = "Draft" };
        var write = CrewButton("\uE945", "Write with AI");
        var create = CrewButton("", "Create PR", primary: true);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { create, write, draft } };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new TextBlock { Text = branch, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Text = "into", Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center }, into } };
        var flyout = new Flyout { Content = new StackPanel { Spacing = 12, Children = { new TextBlock { Text = "Create pull request", FontSize = 16, FontWeight = FontWeights.SemiBold }, head, title, body, buttons } } };
        write.Click += async (_, _) =>
        {
            if (into.SelectedItem is not string target) return;
            write.IsEnabled = false;
            try
            {
                var log = await _git.LogAsync(_repo, [$"refs/heads/{target}..refs/heads/{branch}"], 30, CancellationToken.None);
                var question = $"Write a pull request from {branch} into {target}. Its commits: " + string.Join("; ", log.Select(c => c.Subject)) +
                    ". First line: the title (under 70 characters, no prefix). Then a blank line and the description: what changed and why, as short bullet points. Only the pull request text.";
                var (answer, error) = await Task.Run(() => GitAssist.AskAsync(_host.Relay, State(), [], question, _host.Settings, CancellationToken.None, _host.Health));
                if (answer is null) { Toast(_root, "AI couldn't write it: " + error, error: true); return; }
                var lines = answer.Trim().Split('\n');
                title.Text = lines[0].Trim().TrimStart('#', ' ');
                body.Text = string.Join("\n", lines.Skip(1)).Trim();
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { Toast(_root, "AI couldn't write it: " + First(ex.Message), error: true); }
            finally { write.IsEnabled = true; }
        };
        create.Click += async (_, _) =>
        {
            if (into.SelectedItem is not string target || title.Text.Trim().Length == 0) return;
            flyout.Hide();
            var number = 0;
            await RunAsync("", async ct =>
            {
                if (b is null || b.Upstream is null || b.UpstreamGone || b.Ahead > 0) await _git.PushBranchAsync(_repo, branch, ct);
                number = await _prs.CreateAsync(_repo, branch, target, title.Text, body.Text, draft.IsChecked == true, ct);
                var repo = _repo;
                if (number > 0) Toast(_root, $"Opened pull request #{number}: {title.Text.Trim()}", action: ("Open", () => _openPr(repo, number)));
                else Toast(_root, "Opened the pull request");
            });
        };
        flyout.ShowAt(anchor);
    }
}
