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

/// <summary>
/// All commits, at the top of a linked project's Branches: every branch of every repository in one history, each
/// repository's graph in its own colour. A commit opens in its branch.
/// </summary>
internal sealed partial class GitPage
{
    private const int AllFirst = 100, AllMore = 200;

    private readonly Grid _allView = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _allSub = new() { FontSize = 12.5 };
    private readonly Border _allRepos = new();
    private readonly TextBox _allFilter = new() { PlaceholderText = "Filter by message, branch, person" };
    private readonly StackPanel _allList = new();
    private readonly StackPanel _allSkeleton = SkeletonLines(12, 14);
    private readonly TextBlock _allEmpty = new() { FontSize = 13, Margin = new Thickness(8, 12, 0, 0), Visibility = Visibility.Collapsed };
    private readonly ScrollViewer _allScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private Button _allOlder = null!;
    private Border? _allRow, _allMark;

    private bool AllOpen => _allView.Visibility == Visibility.Visible;
    private IReadOnlyList<RepoHistory> _allRead = [];
    /// <summary>The rows built, by what each draws: reading again builds only the new ones.</summary>
    private Dictionary<string, FrameworkElement> _allRows = [];
    private string _allLink = "", _allSegments = "";
    /// <summary>The one repository shown, or null for all.</summary>
    private string? _allOne;
    private int _allLimit = AllFirst, _allLoad;
    /// <summary>Little room (the chat is open beside it): a commit takes two lines, and a repository's segment only its letters.</summary>
    private bool _allNarrow;
    private const double AllWide = 820;
    private double AllHeight => _allNarrow ? 46 : RowHeight;

    private void AllViewIn(Grid middle)
    {
        var p = P;
        _allView.Background = Theme.B(p.Page);
        _allSub.Foreground = Theme.B(p.Text2);
        _allEmpty.Foreground = Theme.B(p.Text3);
        var tools = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 8, 0, 0) };
        tools.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tools.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 290 });
        _allRepos.HorizontalAlignment = HorizontalAlignment.Left;
        var search = SearchField(_allFilter);
        Grid.SetColumn(search, 1);
        tools.Children.Add(_allRepos);
        tools.Children.Add(search);
        var head = new StackPanel { Spacing = 4, Padding = new Thickness(20, 14, 20, 10), Children = { new TextBlock { Text = "All commits", FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1) }, _allSub, tools } };
        _allOlder = CrewButton("", "Show older", text: true);
        _allOlder.Margin = new Thickness(4, 6, 0, 4);
        _allOlder.Click += (_, _) =>
        {
            _allLimit += AllMore;
            _allOlder.IsEnabled = false;
            _ = ReadAllAsync();
        };
        _allSkeleton.Margin = new Thickness(8, 8, 8, 0);
        _allScroll.Content = new StackPanel { Padding = new Thickness(12, 0, 12, 12), Children = { _allSkeleton, _allEmpty, _allList } };
        _allView.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _allView.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_allScroll, 1);
        _allView.Children.Add(head);
        _allView.Children.Add(_allScroll);
        _allFilter.TextChanged += (_, _) => _ = DrawAllAsync();
        _allView.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width < AllWide == _allNarrow) return;
            _allNarrow = !_allNarrow;
            if (_link is { } link) ShowAllHead(link);
            _ = DrawAllAsync();
        };
        Grid.SetRowSpan(_allView, 3);
        middle.Children.Add(_allView);
    }

    /// <summary>The row over the repositories' branches that opens it.</summary>
    private Border AllCommitsRow()
    {
        var p = P;
        _allMark = new Border { Background = Theme.Soft(p.Accent), CornerRadius = new CornerRadius(6), IsHitTestVisible = false, Child = new Border { Width = 3, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 6, 0, 6), HorizontalAlignment = HorizontalAlignment.Left, Background = Theme.B(p.Accent) } };
        var line = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10, Padding = new Thickness(12, 8, 10, 8),
            Children =
            {
                new FontIcon { Glyph = "\uE81C", FontSize = 14, Foreground = Theme.B(p.Text2) },
                new TextBlock { Text = "All commits", FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center },
            },
        };
        _allRow = Pressable(new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(p.Card, 0), Margin = new Thickness(0, 0, 0, 2), Child = new Grid { Children = { _allMark, line } } }, OpenAll);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_allRow, "All commits");
        _allMark.Visibility = AllOpen ? Visibility.Visible : Visibility.Collapsed;
        return _allRow;
    }

    private void OpenAll()
    {
        if (_link is null) return;
        ClosePrView();
        CloseWorkDiff();
        _allView.Visibility = Visibility.Visible;
        MarkAll();
        _ = ReadAllAsync();
    }

    /// <summary>The middle shows a branch again (one was picked, or the linked project closed).</summary>
    private void CloseAll()
    {
        if (!AllOpen) return;
        _allLoad++;
        _allView.Visibility = Visibility.Collapsed;
        MarkAll();
    }

    /// <summary>The row's mark; while it's on, no branch carries one.</summary>
    private void MarkAll()
    {
        if (_allMark is not null) _allMark.Visibility = AllOpen ? Visibility.Visible : Visibility.Collapsed;
        MarkSelectedBranch();
    }

    /// <summary>The linked project was read again, or another was opened: the history follows.</summary>
    private void FollowAll()
    {
        if (!AllOpen) return;
        if (_link is null) CloseAll();
        else _ = ReadAllAsync();
    }

    private async Task ReadAllAsync()
    {
        if (_link is not { } link) return;
        var load = ++_allLoad;
        if (_allLink != link.Id)
        {
            (_allLink, _allOne, _allLimit, _allRead) = (link.Id, null, AllFirst, []);
            _allRows = [];
            _allList.Children.Clear();
            _allFilter.Text = "";
        }
        ShowAllHead(link);
        _allSkeleton.Visibility = _allList.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var git = new ProcessGitRunner();
        var limit = _allLimit;
        var failed = new List<string>();
        var read = await Task.WhenAll(link.Repos.Select(repo => Task.Run(async () =>
        {
            try { return await AllCommits.ReadAsync(git, repo, limit, CancellationToken.None); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Write($"git linked: history of {Name(repo)}: {First(ex.Message)}");
                lock (failed) failed.Add(Name(repo));
                return null;
            }
        })));
        if (load != _allLoad) return;
        _allRead = read.OfType<RepoHistory>().ToList();
        if (failed.Count > 0) Toast(_root, $"Couldn't read the commits of {string.Join(", ", failed)}", error: true);
        await DrawAllAsync();
    }

    private void ShowAllHead(LinkedProject link)
    {
        var key = $"{link.Id}|{_allNarrow}|{string.Join("|", link.Repos)}";
        if (key == _allSegments) return;
        _allSegments = key;
        _allSub.Text = $"Every branch of all {link.Repos.Count} repos, newest first";
        var bar = new Segments([("", "All"), .. link.Repos.Select(r => ("", Name(r)))], new Thickness(0), iconsOnly: _allNarrow, marks: [_allNarrow ? new TextBlock { Text = "All", FontSize = 13 } : null, .. link.Repos.Select(r => (FrameworkElement?)BranchDropdown.Chip(MarkOf(r)))]);
        bar.Select(_allOne is null ? 0 : link.Repos.IndexOf(_allOne) + 1);
        bar.Picked += i =>
        {
            _allOne = i == 0 ? null : link.Repos[i - 1];
            _ = DrawAllAsync();
        };
        _allRepos.Child = bar.Root;
    }

    /// <summary>Arranges the rows for what's picked and typed; only rows not built yet are built, a few at a time.</summary>
    private async Task DrawAllAsync()
    {
        if (_allRead.Count == 0) return;
        var load = ++_allLoad;
        var shown = _allRead.Where(r => _allOne is null || r.Repo == _allOne).ToList();
        var words = _allFilter.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var (rows, lanes) = await Task.Run(() => AllCommits.Lay(shown, SharedNames(), _allLimit, lanesEach: shown.Count == 1 ? 8 : _allNarrow ? 3 : 5));
        if (load != _allLoad) return;
        var narrow = _allNarrow;
        string WhoOf(AllRow r) => r.Commit.ByClaude && r.Commit.Author == shown[r.Part].User ? "Crew AI" : r.Commit.Author;
        var more = rows.Count >= _allLimit;
        if (words.Length > 0)
            rows = rows.Where(r => words.All(w => $"{r.Commit.Subject} {r.Branch} {WhoOf(r)} {r.Commit.Short} {Name(shown[r.Part].Repo)}".Contains(w, StringComparison.CurrentCultureIgnoreCase))).ToList();
        var width = LaneStart * 2 + (lanes - 1) * LaneWidth;
        var today = DateTime.Today;
        var now = DateTimeOffset.Now;
        var kept = new Dictionary<string, FrameworkElement>();
        var order = new List<UIElement>();
        var built = 0;
        async Task<bool> Put(string key, Func<FrameworkElement> build)
        {
            if (!_allRows.TryGetValue(key, out var row))
            {
                row = build();
                if (++built % 12 == 0)
                {
                    await Task.Delay(1);
                    if (load != _allLoad) return false;
                }
            }
            kept[key] = row;
            order.Add(row);
            return true;
        }
        DateTime? day = null;
        foreach (var r in rows)
        {
            // A line between commits that aren't neighbours any more would say something wrong: a filtered list has dots only.
            var bare = words.Length > 0;
            var on = r.Commit.At.LocalDateTime.Date;
            if (day is null || on < day)
            {
                day = on;
                var name = on >= today ? "Today" : on == today.AddDays(-1) ? "Yesterday" : on > today.AddDays(-7) ? on.ToString("dddd") : on.ToString(on.Year == today.Year ? "d MMMM" : "d MMMM yyyy");
                var open = bare ? [] : r.Before;
                if (!await Put($"day|{name}|{width}|{Lanes(open, shown)}", () => AllDay(name, open, shown, width))) return;
            }
            var at = on >= today ? Ago(r.Commit.At, now) : r.Commit.At.LocalDateTime.ToString("HH:mm");
            var lines = bare ? "" : string.Join(";", r.Lines.Select(l => $"{l.FromLane},{(int)l.FromY},{l.ToLane},{(int)l.ToY}")) + "/" + Lanes(r.Others, shown);
            var key = $"{narrow}|{shown[r.Part].Repo}|{r.Commit.Hash}|{r.Branch}|{r.Pushed}|{r.Lane}|{width}|{at}|{lines}";
            if (!await Put(key, () => AllLine(r, shown, WhoOf(r), at, width, bare))) return;
        }
        if (more)
        {
            _allOlder.IsEnabled = true;
            order.Add(_allOlder);
        }
        _allRows = kept;
        Place(_allList, order);
        _allSkeleton.Visibility = Visibility.Collapsed;
        _allEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _allEmpty.Text = words.Length > 0 ? "No commit fits the filter." : "No commits yet.";
    }

    private static string Lanes(IReadOnlyList<OpenLane> lanes, IReadOnlyList<RepoHistory> repos) => string.Join(",", lanes.Select(l => $"{l.Lane}:{repos[l.Part].Repo}"));

    private static string RepoTint(string repo) => Theme.TextOn(MarkOf(repo).Tint);

    private static void Through(Canvas canvas, IReadOnlyList<OpenLane> lanes, IReadOnlyList<RepoHistory> repos)
    {
        foreach (var l in lanes)
            canvas.Children.Add(new Line { X1 = LaneStart + l.Lane * LaneWidth, X2 = LaneStart + l.Lane * LaneWidth, Y1 = 0, Y2 = canvas.Height, Stroke = Theme.B(RepoTint(repos[l.Part].Repo)), StrokeThickness = 2 });
    }

    /// <summary>A day's heading, the open lanes carried on beside it.</summary>
    private static Grid AllDay(string name, IReadOnlyList<OpenLane> open, IReadOnlyList<RepoHistory> repos, double width)
    {
        var canvas = new Canvas { Width = width, Height = 34, HorizontalAlignment = HorizontalAlignment.Left };
        Through(canvas, open, repos);
        return new Grid { Children = { canvas, new TextBlock { Text = name, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(P.Text3), Margin = new Thickness(width + 10, 0, 0, 6), VerticalAlignment = VerticalAlignment.Bottom } } };
    }

    private Border AllLine(AllRow r, IReadOnlyList<RepoHistory> repos, string who, string at, double width, bool bare)
    {
        var p = P;
        var repo = repos[r.Part].Repo;
        var tint = Theme.B(RepoTint(repo));
        var (height, narrow) = (AllHeight, _allNarrow);
        var canvas = new Canvas { Width = width, Height = height, IsHitTestVisible = false };
        static double X(int lane) => LaneStart + lane * LaneWidth;
        double Y(GraphY y) => y switch { GraphY.Top => 0, GraphY.Middle => height / 2, _ => height };
        if (!bare)
        {
            Through(canvas, r.Others, repos);
            foreach (var l in r.Lines) canvas.Children.Add(GraphStroke(new Point(X(l.FromLane), Y(l.FromY)), new Point(X(l.ToLane), Y(l.ToY)), tint));
        }
        var dot = new Ellipse { Width = 10, Height = 10, Fill = r.Pushed ? tint : Theme.B(p.Page), Stroke = tint, StrokeThickness = 2 };
        Canvas.SetLeft(dot, X(r.Lane) - 5);
        Canvas.SetTop(dot, height / 2 - 5);
        canvas.Children.Add(dot);

        TextBlock Text(string text, double size, string hex, bool bold = false) => new()
        {
            Text = text, FontSize = size, Foreground = Theme.B(hex), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        };
        var claude = who == "Crew AI";
        var sha = Text(r.Commit.Short, 12, p.AccentText, bold: true);
        sha.FontFamily = Mono;
        var icon = BranchIcon();
        icon.Foreground = tint;
        var small = new Viewbox { Width = 11, Height = 11, Child = icon, VerticalAlignment = VerticalAlignment.Center };
        var branch = Text(r.Branch, 11.5, p.Text2);
        branch.MaxWidth = 170;
        var pill = new Border
        {
            Background = Theme.B(p.Card), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(7, 1, 7, 2), VerticalAlignment = VerticalAlignment.Center,
            Visibility = r.Branch.Length > 0 ? Visibility.Visible : Visibility.Collapsed, Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { small, branch } },
        };
        var time = Text(at, 11.5, p.Text3);
        time.HorizontalAlignment = HorizontalAlignment.Right;
        var grid = new Grid { ColumnSpacing = 10, Height = height, Padding = new Thickness(0, 0, 10, 0) };
        var column = 0;
        void Put(FrameworkElement e, GridLength w)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            Grid.SetColumn(e, column++);
            grid.Children.Add(e);
        }
        Put(canvas, new GridLength(width));
        Put(BranchDropdown.Chip(MarkOf(repo)), new GridLength(28));
        var subject = Text(r.Commit.Subject, 13, p.Text1, bold: claude);
        if (narrow)
        {
            var under = Text($"{r.Commit.Short} \u00B7 {who} \u00B7 {r.Branch}", 11.5, p.Text3);
            Put(new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { subject, under } }, new GridLength(1, GridUnitType.Star));
        }
        else
        {
            Put(sha, new GridLength(58));
            Put(subject, new GridLength(1, GridUnitType.Star));
            Put(pill, GridLength.Auto);
            Put(Text(who, 11.5, claude ? p.AccentText : p.Text3), new GridLength(82));
        }
        Put(time, new GridLength(38));
        var root = Pressable(new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(p.Card, 0), Child = grid }, () => _ = OpenCommitAsync(repo, r.Commit, r.Branch));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(root, $"Commit {r.Commit.Short} {r.Commit.Subject} in {Name(repo)}{(r.Pushed ? "" : ", not pushed")}");
        return root;
    }

    /// <summary>A commit of the list: its repository's branch with the commit picked. On a branch only origin has, the commit alone.</summary>
    private async Task OpenCommitAsync(string repo, LogCommit c, string branch)
    {
        if (repo != _repo) await OpenRepoLoggedAsync(repo);
        if (repo != _repo) return;
        CloseAll();
        if (_branches.Any(b => b.Name == branch)) _selBranch = branch;
        _selCommit = c;
        _picked.Clear();
        MarkSelectedBranch();
        ShowAskWhere();
        await ShowBranchAsync(keepCommit: true);
        if (repo == _repo && _selCommit?.Hash != c.Hash) await SelectCommitAsync(c); // further back than the graph goes, or not in it
    }
}
