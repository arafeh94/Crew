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
/// (base on the left, branch on the right, line numbers in the middle), like IntelliJ's diff. Long unchanged
/// stretches fold to a "N unchanged lines" row that opens on click. F7 / Shift+F7 jump between changes.
/// </summary>
public sealed class DiffPage
{
    /// <summary>The ± file icon (tab and button).</summary>
    public const string Glyph = "";

    /// <summary>Unchanged lines kept around each change when the rest is folded.</summary>
    private const int Context = 3;

    /// <summary>Rows drawn for one file at most (a huge new file would make the tab crawl).</summary>
    private const int MaxDrawn = 4000;

    private readonly AppHost _host = AppHost.Instance;
    private readonly string _key;
    private readonly IReadOnlyList<GitBranch> _branches;
    private readonly StackPanel _fileList = new() { Spacing = 2 };
    private readonly TextBlock _summary = Text("", "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
    private readonly Grid _view = new();
    private readonly List<DiffFile> _files = [];
    private readonly Dictionary<DiffFile, Border> _fileRows = [];
    private DiffFile? _current;
    private CancellationTokenSource? _loading;

    // The open file's diff: its scroller, its rows' panel, and where each change starts (for F7).
    private ScrollViewer? _scroll;
    private StackPanel? _rows;
    /// <summary>Whole file: every line drawn, no folds (kept while moving between files).</summary>
    private static bool _wholeFile;
    /// <summary>Each row's two sides cut into coloured pieces (PyCharm colours, see <see cref="Syntax"/>).</summary>
    private Dictionary<DiffRow, (List<(string Text, string? Color)>? Old, List<(string Text, string? Color)>? New)> _pieces = new(ReferenceEqualityComparer.Instance);
    private readonly List<FrameworkElement> _changes = [];
    private int _change = -1;
    private TextBlock? _position;
    /// <summary>The compared branches (repo, branch → base) and their files, for Review with Claude.</summary>
    private IReadOnlyList<DiffRange> _ranges = [];
    private IReadOnlyList<(DiffRange Range, IReadOnlyList<DiffFile> Files)> _diffs = [];
    /// <summary>Each file's rows, read once (opening a file, and the review, which needs them all).</summary>
    private readonly Dictionary<DiffFile, IReadOnlyList<DiffRow>> _rowCache = [];
    /// <summary>Claude's last review per issue, kept while Crew runs (closing and reopening the tab keeps it).</summary>
    private static readonly Dictionary<string, (DiffReviewResult Result, DateTimeOffset At)> Reviews = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The open file's comments by line of the branch's version.</summary>
    private Dictionary<int, List<ReviewComment>> _marks = [];
    private readonly Border _verdict = new() { Visibility = Visibility.Collapsed };
    private const string ReviewIdle = "REVIEW WITH CLAUDE";
    private readonly Button _review;
    private readonly LiquidMorphText _reviewLabel = new(ReviewIdle, Theme.B(Theme.Current.OnAccent).Color);

    public UIElement Root { get; }

    public DiffPage(string issueKey, IReadOnlyList<GitBranch> branches)
    {
        _key = issueKey.ToUpperInvariant();
        _branches = branches;

        var refresh = IconButton("", "Compare again");
        refresh.Click += async (_, _) => await LoadAsync();
        var header = new Grid { Padding = new Thickness(24, 16, 24, 8), ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new StackPanel { Spacing = 4, Children = { Text($"{_key} · Diff", "TitleTextBlockStyle"), _summary } });
        Grid.SetColumn(refresh, 1);
        refresh.VerticalAlignment = VerticalAlignment.Top;
        header.Children.Add(refresh);

        var files = SoftScroll(new ScrollViewer { Content = _fileList }, 0, 0, 0, 8);
        _review = ReviewButton();
        var column = new Grid { RowSpacing = 10 };
        column.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        column.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        column.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_verdict, 1);
        Grid.SetRow(files, 2);
        column.Children.Add(_review);
        column.Children.Add(_verdict);
        column.Children.Add(files);
        var left = Card(column);
        left.Padding = new Thickness(8);
        left.Margin = new Thickness(24, 8, 8, 24);

        var right = new Border
        {
            Background = Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(8, 8, 24, 24),
            Child = _view,
        };

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(right, 1);
        body.Children.Add(left);
        body.Children.Add(right);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(body, 1);
        root.Children.Add(header);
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
        root.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;

        Root = root;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        _loading?.Cancel();
        var cts = _loading = new CancellationTokenSource();
        _fileList.Children.Clear();
        _fileList.Children.Add(SkeletonLines(8));
        ShowMessage(null);
        _summary.Text = "Comparing the branches with their base…";
        IReadOnlyList<(DiffRange Range, IReadOnlyList<DiffFile> Files)> diffs;
        try { diffs = await _host.DiffAsync(_branches, cts.Token); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { _fileList.Children.Clear(); _summary.Text = "Couldn't compare: " + ex.Message; return; }
        if (cts.IsCancellationRequested) return;

        _diffs = diffs;
        _rowCache.Clear();
        _ranges = diffs.Where(d => d.Files.Count > 0).Select(d => d.Range).ToList();
        _review.IsEnabled = _ranges.Count > 0;
        RenderFiles();
        ShowVerdict();
        var added = _files.Where(f => !f.Binary).Sum(f => f.Added);
        var removed = _files.Where(f => !f.Binary).Sum(f => f.Removed);
        _summary.Text = diffs.Count == 0
            ? $"No branch for {_key} found in your repos."
            : $"{_files.Count} file{(_files.Count == 1 ? "" : "s")} changed · +{added} −{removed} · " +
              string.Join(", ", diffs.Select(d => $"{d.Range.Branch} → {d.Range.BaseName}"));
        if (_files.Count == 0)
        {
            _fileList.Children.Add(Text("No changes against the base branch (merged already, or nothing pushed yet).", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
            ShowMessage("Nothing to compare.");
            return;
        }
        var keep = _current is { } c ? _files.FirstOrDefault(f => f.Range.RepoPath == c.Range.RepoPath && f.Path == c.Path) : null;
        await OpenAsync(keep ?? _files[0]);
    }

    /// <summary>
    /// Review with Claude: the change as this tab shows it goes to the AI models from Settings → AI analysis
    /// (through Relay, one ask, read-only), and Claude's comments come back pinned to lines of the branch's files:
    /// a card under each line, a count by each file, and the verdict above the files.
    /// </summary>
    private Button ReviewButton()
    {
        var b = CrewButton("", ReviewIdle, primary: true);
        var icon = (FrameworkElement)ClaudeIcon();
        icon.Width = icon.Height = 14;
        b.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Children = { icon, _reviewLabel } };
        b.HorizontalAlignment = HorizontalAlignment.Stretch;
        b.HorizontalContentAlignment = HorizontalAlignment.Center;
        b.Padding = new Thickness(14, 10, 16, 10);
        b.IsEnabled = false; // until the branches are compared
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, "Review with Claude");
        b.Click += async (_, _) => await ReviewAsync();
        return b;
    }

    private async Task<IReadOnlyList<DiffRow>> RowsAsync(DiffFile f)
    {
        if (_rowCache.TryGetValue(f, out var rows)) return rows;
        rows = await Task.Run(() => _host.Diff.RowsAsync(f, CancellationToken.None));
        return _rowCache[f] = rows;
    }

    private async Task ReviewAsync()
    {
        if (_files.Count == 0) return;
        _review.IsEnabled = false; // never two reviews from a double click
        try
        {
            _reviewLabel.Text = "READING THE CHANGES";
            var files = new List<(DiffFile, IReadOnlyList<DiffRow>)>();
            foreach (var f in _files.Where(f => !f.Binary).ToList())
            {
                try { files.Add((f, await RowsAsync(f))); }
                catch (Exception ex) { Log.Write($"diff {_key}: review: {f.Path}: {ex.Message}"); }
            }
            string? task = null;
            try { task = Crew.Core.Issues.ClaudeTask.Prompt(await _host.Jira.GetIssueAsync(_key, CancellationToken.None), _host.Settings.IssueUrl(_key), ask: "Review the code change below against this task."); }
            catch (Exception ex) { Log.Write($"diff {_key}: review: task: {ex.Message}"); } // review the code alone
            _reviewLabel.Text = "CLAUDE IS REVIEWING";
            var prompt = DiffReview.Prompt(_key, task, files);
            var (result, error) = await Task.Run(() => DiffReview.RunAsync(_host.Relay, prompt, files, _host.Settings, CancellationToken.None, _host.Health));
            if (result is null) { Toast(_review, "Claude couldn't review: " + error, error: true); return; }
            Reviews[_key] = (result, DateTimeOffset.Now);
            RenderFiles();
            ShowVerdict();
            var n = result.Comments.Count;
            Toast(_review, n == 0 ? "Claude found nothing to comment on" : $"Claude left {n} comment{(n == 1 ? "" : "s")} on {result.Comments.Select(c => (c.Repo, c.Path)).Distinct().Count()} file{(result.Comments.Select(c => (c.Repo, c.Path)).Distinct().Count() == 1 ? "" : "s")}");
            // Show them: the open file if Claude commented on it, else the first file it did.
            var open = _current is { } cur && CommentsOn(cur).Any() ? cur
                : _files.FirstOrDefault(f => CommentsOn(f).Any()) ?? _current;
            if (open is not null) await OpenAsync(open);
        }
        catch (Exception ex)
        {
            Log.Write($"diff {_key}: review: {ex.Message}");
            Toast(_review, "Claude couldn't review: " + ex.Message, error: true);
        }
        finally
        {
            _reviewLabel.Text = ReviewIdle;
            _review.IsEnabled = _ranges.Count > 0;
        }
    }

    private IEnumerable<ReviewComment> CommentsOn(DiffFile f) =>
        Reviews.TryGetValue(_key, out var r) ? r.Result.Comments.Where(c => c.Repo == f.Range.Repo && c.Path == f.Path) : [];

    /// <summary>The files on the left (again after a review, for the comment counts), keeping the open one marked.</summary>
    private void RenderFiles()
    {
        _files.Clear();
        _fileRows.Clear();
        _fileList.Children.Clear();
        foreach (var (range, files) in _diffs) RenderGroup(range, files);
        if (_current is { } c && _files.FirstOrDefault(f => f.Range.RepoPath == c.Range.RepoPath && f.Path == c.Path) is { } same)
        {
            _current = same;
            if (_fileRows.TryGetValue(same, out var row)) row.Background = Brush("CardBackgroundFillColorSecondaryBrush");
        }
    }

    /// <summary>Claude's verdict above the files: who, when, how many comments, and the summary.</summary>
    private void ShowVerdict()
    {
        if (!Reviews.TryGetValue(_key, out var r)) { _verdict.Visibility = Visibility.Collapsed; return; }
        var p = Theme.Current;
        var n = r.Result.Comments.Count;
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        head.Children.Add(Avatar(20));
        head.Children.Add(new TextBlock { Text = "Claude", FontWeight = FontWeights.SemiBold, FontSize = 13, Foreground = Theme.B(p.Text1), VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(new TextBlock { Text = When(r.At), FontSize = 12, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center });
        var count = new TextBlock
        {
            Text = n == 0 ? "No comments" : $"{n} comment{(n == 1 ? "" : "s")}",
            FontSize = 12, Foreground = Theme.B(p.Text2), Margin = new Thickness(0, 6, 0, 0),
        };
        var summary = new TextBlock
        {
            Text = r.Result.Summary.Length > 0 ? r.Result.Summary : "Reviewed.",
            FontSize = 13, LineHeight = 19, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
            Foreground = Theme.B(p.Text1), Margin = new Thickness(0, 6, 0, 0),
        };
        _verdict.Background = Theme.B(p.Card2);
        _verdict.BorderBrush = Theme.B(p.Border);
        _verdict.BorderThickness = new Thickness(1);
        _verdict.CornerRadius = new CornerRadius(8);
        _verdict.Padding = new Thickness(12, 10, 12, 12);
        _verdict.Child = new StackPanel { Children = { head, summary, count } };
        _verdict.Visibility = Visibility.Visible;
    }

    private static Border Avatar(double size)
    {
        var icon = (FrameworkElement)ClaudeIcon();
        icon.Width = icon.Height = size * 0.58;
        if (icon is IconElement ie) ie.Foreground = Theme.B(Theme.Current.OnAccent);
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 2),
            Background = Theme.B(Theme.Current.Accent), VerticalAlignment = VerticalAlignment.Center,
            Child = icon,
        };
    }

    private static string When(DateTimeOffset at) =>
        (at.Date == DateTime.Today ? "Today " : at.ToString("MMM d") + " ") + at.ToString("h:mm tt");

    private static (string Label, string Color) Severity(string s) => s switch
    {
        "bug" => ("Bug", Theme.Current.Critical),
        "risk" => ("Risk", Theme.Current.Warning),
        "question" => ("Question", Theme.Current.Text2),
        _ => ("Suggestion", Theme.Current.Info),
    };

    /// <summary>One of Claude's comments, under its line on the branch's side, as in IntelliJ's review threads.</summary>
    private FrameworkElement CommentCard(ReviewComment c)
    {
        var p = Theme.Current;
        var at = Reviews.TryGetValue(_key, out var r) ? r.At : DateTimeOffset.Now;
        var (label, color) = Severity(c.Severity);
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        head.Children.Add(new TextBlock { Text = "Claude", FontWeight = FontWeights.SemiBold, FontSize = 13.5, Foreground = Theme.B(p.Text1), VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(new TextBlock { Text = When(at), FontSize = 12.5, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(new Border
        {
            Background = Theme.Soft(color), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 2), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = label, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(color) },
        });
        // `code` in the text reads as code.
        var body = new TextBlock
        {
            FontSize = 13.5, LineHeight = 20, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
            Foreground = Theme.B(p.Text1), Margin = new Thickness(0, 6, 0, 0),
        };
        var parts = c.Text.Split('`');
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0) continue;
            var run = new Microsoft.UI.Xaml.Documents.Run { Text = parts[i] };
            if (i % 2 == 1) { run.FontFamily = Mono; run.Foreground = Theme.B(p.AccentText); }
            body.Inlines.Add(run);
        }
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var avatar = Avatar(26);
        avatar.VerticalAlignment = VerticalAlignment.Top;
        var text = new StackPanel { Children = { head, body } };
        Grid.SetColumn(text, 1);
        grid.Children.Add(avatar);
        grid.Children.Add(text);
        var card = new Border
        {
            Background = Theme.B(p.Page), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10, 16, 12), Margin = new Thickness(10, 6, 16, 10),
            Child = grid,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card, $"Claude, {label}, line {c.Line}: {c.Text}");
        var row = RowGrid();
        Grid.SetColumn(card, 2);
        Grid.SetColumnSpan(card, 2);
        row.Children.Add(card);
        return row;
    }

    /// <summary>One branch's files: the repo (in its colour) with "branch → base", then folders with their files.</summary>
    private void RenderGroup(DiffRange range, IReadOnlyList<DiffFile> files)
    {
        var head = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, _fileList.Children.Count == 0 ? 2 : 14, 6, 4) };
        head.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = range.Repo, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(Theme.Project(range.Repo)) });
        head.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $"  {files.Count} file{(files.Count == 1 ? "" : "s")}", Foreground = Brush("TextFillColorTertiaryBrush"), FontSize = 12 });
        _fileList.Children.Add(head);
        var branch = Text($"{range.Branch} → {range.BaseName}", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
        branch.Margin = new Thickness(6, 0, 6, 6);
        branch.TextTrimming = TextTrimming.CharacterEllipsis;
        _fileList.Children.Add(branch);

        // Folders as a tree, as in PyCharm's changes view: each level indented under its parent, and a chain of
        // folders with nothing else in them on one line ("app/modules"), so every line stays short.
        var root = new Folder("");
        foreach (var f in files)
        {
            var node = root;
            foreach (var part in f.Folder.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!node.Folders.TryGetValue(part, out var child)) node.Folders[part] = child = new Folder(part);
                node = child;
            }
            node.Files.Add(f);
        }
        AddFolder(root, _fileList, 0);
    }

    private sealed class Folder(string name)
    {
        public string Name = name;
        public readonly SortedDictionary<string, Folder> Folders = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<DiffFile> Files = [];
    }

    private const double Indent = 16;

    /// <summary>A folder's subfolders (each with a row that folds it on click), then its files.</summary>
    private void AddFolder(Folder folder, Panel into, int depth)
    {
        foreach (var sub in folder.Folders.Values)
        {
            var node = sub;
            var name = node.Name;
            while (node.Files.Count == 0 && node.Folders.Count == 1)
            {
                node = node.Folders.Values.First();
                name += "/" + node.Name;
            }
            var inside = new StackPanel { Spacing = 2 };
            var chevron = new FontIcon { Glyph = "", FontSize = 10, Foreground = Brush("TextFillColorTertiaryBrush"), VerticalAlignment = VerticalAlignment.Center };
            var label = new TextBlock { Text = name, FontSize = 12.5, Foreground = Brush("TextFillColorSecondaryBrush"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var head = new Border
            {
                Padding = new Thickness(6 + depth * Indent, 5, 8, 3),
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children = { chevron, new FontIcon { Glyph = "", FontSize = 12, Foreground = Brush("TextFillColorTertiaryBrush"), VerticalAlignment = VerticalAlignment.Center }, label },
                },
            };
            head.Tapped += (_, _) =>
            {
                var open = inside.Visibility == Visibility.Collapsed;
                inside.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                chevron.Glyph = open ? "" : "";
            };
            into.Children.Add(head);
            into.Children.Add(inside);
            AddFolder(node, inside, depth + 1);
        }
        foreach (var f in folder.Files.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            _files.Add(f); // in the order shown, for previous / next file
            var row = FileRow(f, 6 + depth * Indent + (depth > 0 ? 4 : 0));
            _fileRows[f] = row;
            into.Children.Add(row);
        }
    }

    /// <summary>A file in the list: status letter, name, +added −removed; click opens it.</summary>
    private Border FileRow(DiffFile f, double left)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var status = new TextBlock { Text = f.Status.ToString(), FontWeight = FontWeights.Bold, FontSize = 12, Width = 12, Foreground = StatusBrush(f.Status), VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { Text = f.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        if (f.Status == 'D') name.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
        var counts = Counts(f, 11.5);
        if (CommentsOn(f).Count() is > 0 and var said)
            counts.Children.Insert(0, new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 3, VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new FontIcon { Glyph = "\uE90A", FontSize = 11, Foreground = Theme.B(Theme.Current.Info) },
                    new TextBlock { Text = said.ToString(), FontSize = 11.5, Foreground = Theme.B(Theme.Current.Info) },
                },
            });
        Grid.SetColumn(name, 1);
        Grid.SetColumn(counts, 2);
        grid.Children.Add(status);
        grid.Children.Add(name);
        grid.Children.Add(counts);
        var row = new Border
        {
            Padding = new Thickness(left, 5, 8, 5),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Child = grid,
        };
        row.Tapped += async (_, _) => await OpenAsync(f);
        return row;
    }

    private static StackPanel Counts(DiffFile f, double size)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        if (f.Binary) { p.Children.Add(new TextBlock { Text = "binary", FontSize = size, Foreground = Brush("TextFillColorTertiaryBrush") }); return p; }
        if (f.Added > 0) p.Children.Add(new TextBlock { Text = "+" + f.Added, FontSize = size, Foreground = Theme.B(Theme.Current.Success) });
        if (f.Removed > 0) p.Children.Add(new TextBlock { Text = "−" + f.Removed, FontSize = size, Foreground = Theme.B(Theme.Current.Critical) });
        return p;
    }

    private static Brush StatusBrush(char status) => Theme.B(status switch
    {
        'A' => Theme.Current.Success,
        'D' => Theme.Current.Critical,
        'R' => Theme.Current.Review,
        _ => Theme.Current.Info,
    });

    private void StepFile(int by)
    {
        if (_current is null || _files.Count == 0) return;
        var i = Math.Clamp(_files.IndexOf(_current) + by, 0, _files.Count - 1);
        if (_files[i] != _current) _ = OpenAsync(_files[i]);
    }

    private void ShowMessage(string? message)
    {
        _view.Children.Clear();
        if (message is null) { _view.Children.Add(new Border { Padding = new Thickness(16), Child = SkeletonLines(14) }); return; }
        var t = Text(message, "BodyTextBlockStyle", "TextFillColorTertiaryBrush");
        t.HorizontalAlignment = HorizontalAlignment.Center;
        t.VerticalAlignment = VerticalAlignment.Center;
        _view.Children.Add(t);
    }

    /// <summary>Shows the file side by side.</summary>
    private async Task OpenAsync(DiffFile f)
    {
        _current = f;
        foreach (var (file, row) in _fileRows)
            row.Background = file == f ? Brush("CardBackgroundFillColorSecondaryBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        if (_fileRows.TryGetValue(f, out var picked)) picked.StartBringIntoView();
        ShowMessage(null);

        IReadOnlyList<DiffRow> rows = [];
        string? problem = null;
        if (f.Binary) problem = "Binary file: no line view.";
        else
        {
            try { rows = await RowsAsync(f); }
            catch (Exception ex) { problem = "Couldn't read the diff: " + ex.Message; }
        }
        if (_current != f) return; // another file was picked meanwhile

        _view.Children.Clear();
        _view.RowDefinitions.Clear();
        _view.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _view.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _view.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var bar = Toolbar(f, rows);
        _view.Children.Add(bar);
        var sides = SidesHeader(f);
        Grid.SetRow(sides, 1);
        _view.Children.Add(sides);

        if (problem is not null || rows.Count == 0)
        {
            var t = Text(problem ?? (f.Status == 'R' ? "Renamed, content unchanged." : "No line changes."), "BodyTextBlockStyle", "TextFillColorTertiaryBrush");
            t.Margin = new Thickness(16);
            Grid.SetRow(t, 2);
            _view.Children.Add(t);
            return;
        }
        _rows = new StackPanel();
        // Colour each side top to bottom, so a docstring or block comment carries on over its lines.
        var lang = Syntax.For(f.Path);
        string? openOld = null, openNew = null;
        _pieces = new(ReferenceEqualityComparer.Instance);
        foreach (var r in rows)
            _pieces[r] = (r.Old is null ? null : Syntax.Pieces(r.Old.Replace("	", "    "), lang, ref openOld),
                          r.New is null ? null : Syntax.Pieces(r.New.Replace("	", "    "), lang, ref openNew));
        _changes.Clear();
        _change = -1;
        _marks = CommentsOn(f).GroupBy(c => c.Line).ToDictionary(g => g.Key, g => g.ToList());
        DrawRows(rows);
        _scroll = new ScrollViewer { Content = _rows, Padding = new Thickness(0, 0, 0, 12) };
        Grid.SetRow(_scroll, 2);
        _view.Children.Add(_scroll);
        UpdatePosition();
        if (_changes.Count > 0) _scroll.Loaded += (_, _) => JumpChange(+1); // open at the first change
    }

    /// <summary>Top bar: path, status, counts, then differences with ↑ ↓, and files with ← n/N →.</summary>
    private Grid Toolbar(DiffFile f, IReadOnlyList<DiffRow> rows)
    {
        var bar = new Grid { Padding = new Thickness(14, 10, 10, 10), ColumnSpacing = 10, Background = Brush("CardBackgroundFillColorSecondaryBrush") };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var path = new TextBlock { FontFamily = Mono, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        if (f.OldPath is { } old) path.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = old + "  →  ", Foreground = Brush("TextFillColorTertiaryBrush") });
        path.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = f.Path });
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { StatusChip(f.Status), path, Counts(f, 12.5) } };
        bar.Children.Add(left);

        var differences = GitDiffService.Differences(rows);
        _position = new TextBlock { FontSize = 12.5, Foreground = Brush("TextFillColorSecondaryBrush"), VerticalAlignment = VerticalAlignment.Center };
        var up = IconButton("", "Previous change (Shift+F7)");
        var down = IconButton("", "Next change (F7)");
        up.Click += (_, _) => JumpChange(-1);
        down.Click += (_, _) => JumpChange(+1);
        up.IsEnabled = down.IsEnabled = differences > 0;
        var index = _files.IndexOf(f);
        var prev = IconButton("", "Previous file (Alt+Left)");
        var next = IconButton("", "Next file (Alt+Right)");
        prev.IsEnabled = index > 0;
        next.IsEnabled = index < _files.Count - 1;
        prev.Click += (_, _) => StepFile(-1);
        next.Click += (_, _) => StepFile(+1);
        var fileCount = new TextBlock { Text = $"{index + 1}/{_files.Count} files", FontSize = 12.5, Foreground = Brush("TextFillColorSecondaryBrush"), VerticalAlignment = VerticalAlignment.Center };
        var divider = new Border { Width = 1, Height = 18, Background = Brush("CardStrokeColorDefaultBrush"), Margin = new Thickness(4, 0, 4, 0) };
        // Whole file / changes only: draws every line, or folds unchanged stretches again.
        var whole = CrewButton(_wholeFile ? "" : "", _wholeFile ? "Changes only" : "Whole file", text: true);
        whole.Click += async (_, _) => { _wholeFile = !_wholeFile; await OpenAsync(f); };
        var divider0 = new Border { Width = 1, Height = 18, Background = Brush("CardStrokeColorDefaultBrush"), Margin = new Thickness(4, 0, 4, 0) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { whole, divider0, _position, up, down, divider, prev, fileCount, next } };
        Grid.SetColumn(right, 1);
        bar.Children.Add(right);
        return bar;
    }

    private static Border StatusChip(char status)
    {
        var (label, hex) = status switch
        {
            'A' => ("Added", Theme.Current.Success),
            'D' => ("Deleted", Theme.Current.Critical),
            'R' => ("Renamed", Theme.Current.Review),
            _ => ("Modified", Theme.Current.Info),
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

    /// <summary>"dev" over the left side, the branch over the right.</summary>
    private Grid SidesHeader(DiffFile f)
    {
        var g = RowGrid();
        g.Padding = new Thickness(0, 6, 0, 6);
        g.BorderBrush = Brush("CardStrokeColorDefaultBrush");
        g.BorderThickness = new Thickness(0, 0, 0, 1);
        TextBlock Side(string text, int col)
        {
            var t = new TextBlock { Text = text, FontSize = 12, FontFamily = Mono, Foreground = Brush("TextFillColorSecondaryBrush"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 0, 10, 0) };
            Grid.SetColumn(t, col);
            return t;
        }
        g.Children.Add(Side(f.Range.BaseName, 1));
        g.Children.Add(Side(f.Range.Branch, 3));
        return g;
    }

    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    /// <summary>Columns: old number | old text | new number | new text.</summary>
    private static Grid RowGrid()
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        return g;
    }

    /// <summary>
    /// Draws the rows, folding long unchanged stretches (kept: <see cref="Context"/> lines by each change, and by
    /// each line Claude commented on, so no comment hides in a fold).
    /// </summary>
    private void DrawRows(IReadOnlyList<DiffRow> rows)
    {
        var drawn = 0;
        var i = 0;
        while (i < rows.Count && drawn < MaxDrawn)
        {
            if (rows[i].Kind != DiffKind.Same)
            {
                _changes.Add(AddLine(rows[i], _rows!.Children.Count));
                drawn++;
                for (i++; i < rows.Count && rows[i].Kind != DiffKind.Same; i++, drawn++) AddLine(rows[i], _rows.Children.Count);
                continue;
            }
            var end = i;
            while (end < rows.Count && rows[end].Kind == DiffKind.Same) end++;
            // [i, end) unchanged: keep Context after the previous change and before the next one, and around comments.
            var len = end - i;
            var keep = new bool[len];
            var keepHead = i == 0 ? 0 : Context;
            var keepTail = end == rows.Count ? 0 : Context;
            for (var k = 0; k < len; k++)
            {
                if (_wholeFile || k < keepHead || k >= len - keepTail) keep[k] = true;
                if (rows[i + k].NewNo is { } no && _marks.ContainsKey(no))
                    for (var m = Math.Max(0, k - Context); m <= Math.Min(len - 1, k + Context); m++) keep[m] = true;
            }
            for (var k = 0; k < len;)
            {
                if (keep[k]) { AddLine(rows[i + k], _rows!.Children.Count); k++; drawn++; continue; }
                var h = k;
                while (h < len && !keep[h]) h++;
                if (h - k <= 2) { for (; k < h; k++, drawn++) AddLine(rows[i + k], _rows!.Children.Count); }
                else { _rows!.Children.Add(Fold(rows.Skip(i + k).Take(h - k).ToList())); k = h; }
            }
            i = end;
        }
        if (i < rows.Count)
        {
            var more = Text($"{rows.Count - i} more lines not shown.", "CaptionTextBlockStyle", "TextFillColorTertiaryBrush");
            more.Margin = new Thickness(62, 8, 0, 0);
            _rows!.Children.Add(more);
        }
    }

    /// <summary>Puts a line at <paramref name="at"/> in the rows, with Claude's comments on it under it; returns the line.</summary>
    private FrameworkElement AddLine(DiffRow r, int at)
    {
        FrameworkElement line = Line(r);
        if (r.NewNo is { } no && _marks.TryGetValue(no, out var said))
        {
            // The commented line is framed, as IntelliJ marks a line with a thread.
            line = new Border { BorderBrush = Theme.B(Theme.Current.Info), BorderThickness = new Thickness(0, 1, 0, 1), Child = line };
            _rows!.Children.Insert(at, line);
            foreach (var c in said) _rows.Children.Insert(++at, CommentCard(c));
            return line;
        }
        _rows!.Children.Insert(at, line);
        return line;
    }

    /// <summary>"⋯ 120 unchanged lines": click to show them in place.</summary>
    private Border Fold(IReadOnlyList<DiffRow> hidden)
    {
        var fold = new Border
        {
            Background = Brush("CardBackgroundFillColorSecondaryBrush"),
            Padding = new Thickness(0, 4, 0, 5),
            Margin = new Thickness(0, 2, 0, 2),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new FontIcon { Glyph = "", FontSize = 11, Foreground = Brush("TextFillColorSecondaryBrush") },
                    new TextBlock { Text = $"{hidden.Count} unchanged lines", FontSize = 12, Foreground = Brush("TextFillColorSecondaryBrush") },
                },
            },
        };
        fold.Tapped += (_, _) =>
        {
            var at = _rows!.Children.IndexOf(fold);
            if (at < 0) return;
            _rows.Children.RemoveAt(at);
            foreach (var r in hidden) { var before = _rows.Children.Count; AddLine(r, at); at += _rows.Children.Count - before; }
        };
        return fold;
    }

    /// <summary>One side-by-side line: removed/changed old text on red, added/changed new text on green.</summary>
    private Grid Line(DiffRow r)
    {
        var g = RowGrid();
        var leftTint = r.Kind is DiffKind.Removed or DiffKind.Changed ? Theme.Soft(Theme.Current.Critical) : null;
        var rightTint = r.Kind is DiffKind.Added or DiffKind.Changed ? Theme.Soft(Theme.Current.Success) : null;
        var empty = Theme.B(Theme.Current.Text3, 0x14); // the side with no line: a faint fill, as in IntelliJ
        var pieces = _pieces.TryGetValue(r, out var p) ? p : default;
        void Side(int? no, string? text, List<(string Text, string? Color)>? colored, int col, Brush? tint)
        {
            var number = new TextBlock
            {
                Text = no?.ToString() ?? "",
                FontFamily = Mono,
                FontSize = 12,
                Foreground = Brush("TextFillColorTertiaryBrush"),
                TextAlignment = TextAlignment.Right,
                Padding = new Thickness(0, 1, 10, 1),
            };
            var numberCell = new Border { Background = tint ?? (no is null ? empty : null), Child = number };
            var content = new TextBlock
            {
                Text = (text ?? "").Replace("\t", "    "),
                FontFamily = Mono,
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                Padding = new Thickness(10, 1, 10, 1),
                Foreground = Theme.B(Syntax.Plain),
            };
            if (colored is not null)
            {
                content.Text = "";
                content.Inlines.Clear();
                foreach (var (piece, color) in colored)
                {
                    // Plain pieces take the line's colour: a Run given a null Foreground draws nothing at all.
                    var run = new Microsoft.UI.Xaml.Documents.Run { Text = piece };
                    if (color is not null) run.Foreground = Theme.B(color);
                    content.Inlines.Add(run);
                }
            }
            var cell = new Border { Background = tint ?? (no is null ? empty : null), Child = content };
            Grid.SetColumn(numberCell, col);
            Grid.SetColumn(cell, col + 1);
            g.Children.Add(numberCell);
            g.Children.Add(cell);
        }
        Side(r.OldNo, r.Old, pieces.Old, 0, leftTint);
        Side(r.NewNo, r.New, pieces.New, 2, rightTint);
        // The divider between the sides.
        var divider = new Border { Width = 1, HorizontalAlignment = HorizontalAlignment.Left, Background = Brush("CardStrokeColorDefaultBrush") };
        Grid.SetColumn(divider, 2);
        g.Children.Add(divider);
        return g;
    }

    /// <summary>Scrolls to the next (+1) or previous (−1) change and says which one it is.</summary>
    private void JumpChange(int by)
    {
        if (_scroll is null || _rows is null || _changes.Count == 0) return;
        _change = Math.Clamp(_change + by, 0, _changes.Count - 1);
        var target = _changes[_change];
        var y = target.TransformToVisual(_rows).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
        _scroll.ChangeView(null, Math.Max(0, y - 80), null);
        UpdatePosition();
    }

    private void UpdatePosition()
    {
        if (_position is null) return;
        var n = _changes.Count;
        _position.Text = n == 0 ? "No differences" : _change < 0 ? $"{n} difference{(n == 1 ? "" : "s")}" : $"{_change + 1} of {n} differences";
        _position.Margin = new Thickness(0, 0, 6, 0);
    }
}
