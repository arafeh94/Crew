using System.Collections.ObjectModel;
using System.Globalization;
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
public sealed partial class DiffPage
{
    private sealed record Pieces(List<(string Text, string? Color)>? Old, List<(string Text, string? Color)>? New);

    /// <summary>The ± file icon (tab and button).</summary>
    public const string Glyph = "\uE9F5";

    /// <summary>Unchanged lines kept around each change when the rest is folded.</summary>
    private const int Context = 3;

    /// <summary>Lines listed for one file at most (only those on screen are built, so this is just a guard).</summary>
    private const int MaxDrawn = 20000;

    /// <summary>Characters drawn of one line at most; the rest is left out with a "…" note.</summary>
    private const int MaxLineChars = 4000;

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
    /// <summary>The open file's lines, folds and review threads, built only where they are on screen.</summary>
    private ObservableCollection<object>? _items;
    private ItemsRepeater? _repeater;
    /// <summary>Whole file: every line drawn, no folds (kept while moving between files).</summary>
    private static bool _wholeFile;
    /// <summary>Each row's two sides cut into coloured pieces (PyCharm colours, see <see cref="Syntax"/>).</summary>
    private Dictionary<DiffRow, Pieces> _pieces = new(ReferenceEqualityComparer.Instance);
    /// <summary>Each file's coloured pieces, worked out once (off the UI thread).</summary>
    private readonly Dictionary<DiffFile, Task<Dictionary<DiffRow, Pieces>>> _pieceCache = [];
    /// <summary>The first line of each change, for F7.</summary>
    private readonly List<DiffRow> _changes = [];
    private int _change = -1;
    private TextBlock? _position;
    /// <summary>The compared branches (repo, branch → base) and their files, for Review with Claude.</summary>
    private IReadOnlyList<DiffRange> _ranges = [];
    private IReadOnlyList<(DiffRange Range, IReadOnlyList<DiffFile> Files)> _diffs = [];
    /// <summary>Each file's rows, read once (opening a file, and the review, which needs them all).</summary>
    private readonly Dictionary<DiffFile, Task<IReadOnlyList<DiffRow>>> _rowCache = [];
    /// <summary>The open file's review threads by line: of the base's version (Left, a deleted line) or the branch's.</summary>
    private Dictionary<(bool Left, int Line), List<ReviewThread>> _marks = [];

    private static Dictionary<(bool Left, int Line), List<ReviewThread>> Marks(IEnumerable<ReviewThread> threads) =>
        threads.GroupBy(t => (t.Left, t.Line)).ToDictionary(g => g.Key, g => g.ToList());

    /// <summary>The review threads on a row: on its old line (GitHub's left side) and on its new line.</summary>
    private List<ReviewThread>? MarksOn(DiffRow r)
    {
        List<ReviewThread>? said = null;
        if (r.OldNo is { } old && _marks.TryGetValue((true, old), out var left)) said = left;
        if (r.NewNo is { } now && _marks.TryGetValue((false, now), out var right)) said = said is null ? right : [.. said, .. right];
        return said;
    }
    private readonly Border _verdict = new() { Visibility = Visibility.Collapsed };

    public UIElement Root { get; }

    /// <summary>PR mode: the one pull request compared (from the Pull Requests page, read again on Refresh); null for an issue's branches.</summary>
    private PrDetails? _pr;

    /// <summary>An issue's branches, each against its base.</summary>
    public DiffPage(string issueKey, IReadOnlyList<GitBranch> branches) : this(issueKey.ToUpperInvariant(), branches, null, null) { }

    /// <summary>PR mode: one pull request, from where it left its base (the merge-base) to its head, as GitHub shows it.</summary>
    public DiffPage(PrDetails pr) : this($"{RepoNameOf(pr.Repo)}#{pr.Pr.Number}", [], pr, null) { }

    /// <summary>PR mode in the Pull Requests page's side panel: compact, with Open in tab and close in place of the back link.</summary>
    public DiffPage(PrDetails pr, Action openInTab, Action close) : this($"{RepoNameOf(pr.Repo)}#{pr.Pr.Number}", [], pr, (openInTab, close)) { }

    private DiffPage(string key, IReadOnlyList<GitBranch> branches, PrDetails? pr, (Action OpenInTab, Action Close)? inPanel)
    {
        _key = key;
        _branches = branches;
        _pr = pr;
        _inPanel = inPanel;

        var refresh = IconButton("\uE72C", "Compare again");
        refresh.Click += async (_, _) => await LoadAsync();
        var header = new Grid { Padding = new Thickness(24, 16, 24, 8), ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new StackPanel { Spacing = 4, Children = { Title(), _summary } });
        Grid.SetColumn(refresh, 1);
        refresh.VerticalAlignment = VerticalAlignment.Top;
        header.Children.Add(refresh);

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
            Background = Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Margin = inPanel is null ? new Thickness(8, 8, 24, 24) : new Thickness(6, 6, 16, 16),
            Child = _view,
        };

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(inPanel is null ? 320 : 240) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(right, 1);
        body.Children.Add(left);
        body.Children.Add(right);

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
            Key(k, Windows.System.VirtualKeyModifiers.Control, () => ZoomBy(+1));
        foreach (var k in new[] { (Windows.System.VirtualKey)189, Windows.System.VirtualKey.Subtract })
            Key(k, Windows.System.VirtualKeyModifiers.Control, () => ZoomBy(-1));
        root.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;

        Root = _zoom = new ZoomPanel(root, _inPanel is null ? 1.0 : PanelZoom);
        _ = LoadAsync();
    }

    /// <summary>"KEY · Diff", the key in the accent colour: a click opens the issue in a popup under it.</summary>
    private FrameworkElement Title()
    {
        var p = Theme.Current;
        var key = Text(_key, "TitleTextBlockStyle");
        var link = new Button { Content = key, Padding = new Thickness(0), MinHeight = 0, MinWidth = 0, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(4) };
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Paint(link, clear, clear, clear, Theme.B(p.AccentText), Theme.B(p.AccentText), clear, clear);
        link.PointerEntered += (_, _) => key.TextDecorations = Windows.UI.Text.TextDecorations.Underline;
        link.PointerExited += (_, _) => key.TextDecorations = Windows.UI.Text.TextDecorations.None;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(link, "Open " + _key);
        link.Click += (_, _) => IssueDialog.Show(link, _key);
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { link, Text(" · Diff", "TitleTextBlockStyle") } };
    }

    // The side panel draws the whole page a step and a half bigger (about 2 points more text); the tab at 100%.
    private const double PanelZoom = 1.15;
    private readonly ZoomPanel _zoom;

    // Code text size: A− / A+ in the toolbar (or Ctrl − / Ctrl +) size the code and its line numbers only, not the
    // rest of the page. One size for every diff, kept in LocalState.
    private const double ZoomStep = 0.1, ZoomMin = 0.8, ZoomMax = 1.8;
    private static string ZoomPath => Path.Combine(Paths.LocalState, "diff-text.txt");
    private static double? _textScale;
    private Button? _smaller, _larger;

    private static double ZoomNow
    {
        get
        {
            if (_textScale is { } known) return known;
            var z = 1.0;
            try
            {
                if (File.Exists(ZoomPath) && double.TryParse(File.ReadAllText(ZoomPath).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var saved))
                    z = Math.Clamp(saved, ZoomMin, ZoomMax);
            }
            catch (IOException) { }
            _textScale = z;
            return z;
        }
    }

    /// <summary>A code size at the chosen text size.</summary>
    private static double Sized(double points) => Math.Round(points * ZoomNow * 2) / 2;

    private void ZoomBy(int steps)
    {
        var z = Math.Round(Math.Clamp(ZoomNow + steps * ZoomStep, ZoomMin, ZoomMax), 2);
        if (Math.Abs(z - ZoomNow) < 0.001) return;
        _textScale = z;
        ZoomButtons();
        // Draw the lines on screen again at the new size; thread cards (and replies being typed) are kept.
        if (_repeater is { } r) { var items = r.ItemsSource; r.ItemsSource = null; r.ItemsSource = items; }
        try { File.WriteAllText(ZoomPath, z.ToString(CultureInfo.InvariantCulture)); }
        catch (IOException ex) { Log.Write("diff text size: " + ex.Message); }
    }

    private void ZoomButtons()
    {
        if (_smaller is not null) _smaller.IsEnabled = ZoomNow > ZoomMin + 0.001;
        if (_larger is not null) _larger.IsEnabled = ZoomNow < ZoomMax - 0.001;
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
        try { diffs = _pr is { } prMode ? await PrDiffAsync(prMode, cts.Token) : await _host.DiffAsync(_branches, cts.Token); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { _fileList.Children.Clear(); _summary.Text = "Couldn't compare: " + ex.Message; CompareFailed(ex); return; }
        if (cts.IsCancellationRequested) return;

        _diffs = diffs;
        _rowCache.Clear();
        _pieceCache.Clear();
        _ranges = diffs.Where(d => d.Files.Count > 0).Select(d => d.Range).ToList();
        _review.IsEnabled = _ranges.Count > 0;
        RenderFiles();
        ShowVerdict();
        UpdateFooter();
        _prsLoaded = LoadReviewAsync(); // the pull requests' threads, from GitHub
        var added = _files.Where(f => !f.Binary).Sum(f => f.Added);
        var removed = _files.Where(f => !f.Binary).Sum(f => f.Removed);
        _summary.Text = diffs.Count == 0
            ? $"No branch for {_key} found in your repos."
            : $"{_files.Count} file{(_files.Count == 1 ? "" : "s")} changed · +{added} −{removed} · " +
              string.Join(", ", diffs.Select(d => $"{d.Range.Branch} → {d.Range.BaseName}"));
        ShowPrFiles();
        if (_files.Count == 0)
        {
            _fileList.Children.Add(Text("No changes against the base branch (merged already, or nothing pushed yet).", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
            ShowMessage("Nothing to compare.");
            return;
        }
        var keep = _current is { } c ? _files.FirstOrDefault(f => f.Range.RepoPath == c.Range.RepoPath && f.Path == c.Path) : null;
        await OpenAsync(keep ?? _files[0]);
        _ = WarmAsync(cts.Token);
    }

    /// <summary>
    /// Reads every file's diff and colours it in the background, one at a time, so switching files later is instant
    /// (git and the colouring are what made a first open stall).
    /// </summary>
    private async Task WarmAsync(CancellationToken ct)
    {
        foreach (var f in _files.Where(f => !f.Binary).ToList())
        {
            if (ct.IsCancellationRequested) return;
            try { await PiecesAsync(f, await RowsAsync(f)); }
            catch (Exception) { } // shown when the file is opened
        }
    }

    /// <summary>A file's rows, read from git once (also while another open or the warm-up is reading it).</summary>
    private Task<IReadOnlyList<DiffRow>> RowsAsync(DiffFile f)
    {
        if (_rowCache.TryGetValue(f, out var cached) && !cached.IsFaulted && !cached.IsCanceled) return cached;
        return _rowCache[f] = Task.Run(() => _host.Diff.RowsAsync(f, CancellationToken.None));
    }

    /// <summary>
    /// Each row's two sides cut into coloured pieces, top to bottom so a docstring or block comment carries on over
    /// its lines; worked out once per file, off the UI thread.
    /// </summary>
    private Task<Dictionary<DiffRow, Pieces>> PiecesAsync(DiffFile f, IReadOnlyList<DiffRow> rows)
    {
        if (_pieceCache.TryGetValue(f, out var cached) && !cached.IsFaulted) return cached;
        return _pieceCache[f] = Task.Run(() =>
        {
            var lang = Syntax.For(f.Path);
            string? openOld = null, openNew = null;
            var pieces = new Dictionary<DiffRow, Pieces>(ReferenceEqualityComparer.Instance);
            foreach (var r in rows)
                pieces[r] = new(r.Old is null ? null : Syntax.Pieces(r.Old.Replace("\t", "    "), lang, ref openOld),
                                r.New is null ? null : Syntax.Pieces(r.New.Replace("\t", "    "), lang, ref openNew));
            return pieces;
        });
    }

    /// <summary>One branch's files: the repo (in its colour) with "branch → base", then folders with their files.</summary>
    private void RenderGroup(DiffRange range, IReadOnlyList<DiffFile> files)
    {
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
        _groups.Add((range, files.Count, root));
        Walk(root, 0, null, _files); // in the order shown, for previous / next file
    }

    /// <summary>
    /// The file list's rows (each branch's head, folders, files), built only where they are on screen: a pull request
    /// with thousands of files would freeze the page if every row were built at once.
    /// </summary>
    private readonly ItemsRepeater _fileRepeater = new() { Layout = new StackLayout { Spacing = 2 } };
    /// <summary>Each compared branch's files as a folder tree.</summary>
    private readonly List<(DiffRange Range, int Count, Folder Root)> _groups = [];

    private sealed record GroupItem(DiffRange Range, int Count, bool First);
    private sealed record FolderItem(Folder Node, string Name, int Depth);
    private sealed record FileItem(DiffFile File, double Left);

    /// <summary>The list's rows as they are now (a folded folder's insides left out), in place of the ones shown.</summary>
    private void ShowFileItems()
    {
        var items = new List<object>();
        foreach (var (range, count, root) in _groups)
        {
            items.Add(new GroupItem(range, count, items.Count == 0));
            Walk(root, 0, items, null);
        }
        _fileRepeater.ItemTemplate ??= new RowFactory(FileListElement, release: true);
        _fileRepeater.ItemsSource = items;
        if (!_fileList.Children.Contains(_fileRepeater)) _fileList.Children.Insert(0, _fileRepeater);
    }

    private UIElement FileListElement(object item) => item switch
    {
        GroupItem g => GroupHead(g),
        FolderItem d => FolderRow(d),
        FileItem f => FileRow(f.File, f.Left),
        _ => new Border(),
    };

    /// <summary>A branch's head in the list: the repo (in its colour) and its file count, then "branch → base".</summary>
    private StackPanel GroupHead(GroupItem g)
    {
        var head = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, g.First ? 2 : 14, 6, 4) };
        head.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = g.Range.Repo, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(Theme.Project(g.Range.Repo)) });
        head.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $"  {g.Count} file{(g.Count == 1 ? "" : "s")}", Foreground = Brush("TextFillColorTertiaryBrush"), FontSize = 12 });
        var branch = Text($"{_pr?.Pr.Head ?? g.Range.Branch} → {g.Range.BaseName}", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
        branch.Margin = new Thickness(6, 0, 6, 6);
        branch.TextTrimming = TextTrimming.CharacterEllipsis;
        return new StackPanel { Spacing = 2, Children = { head, branch } };
    }

    private sealed class Folder(string name)
    {
        public string Name = name;
        public readonly SortedDictionary<string, Folder> Folders = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<DiffFile> Files = [];
        /// <summary>Folded in the list (its row's click).</summary>
        public bool Closed;
    }

    private const double Indent = 16;

    /// <summary>
    /// A folder's subfolders (each with a row that folds it on click), then its files: as rows into
    /// <paramref name="shown"/> (a folded folder's insides left out), and every file into <paramref name="all"/>.
    /// </summary>
    private static void Walk(Folder folder, int depth, List<object>? shown, List<DiffFile>? all)
    {
        if (shown is null && all is null) return;
        foreach (var sub in folder.Folders.Values)
        {
            var node = sub;
            var name = node.Name;
            while (node.Files.Count == 0 && node.Folders.Count == 1)
            {
                node = node.Folders.Values.First();
                name += "/" + node.Name;
            }
            shown?.Add(new FolderItem(node, name, depth));
            Walk(node, depth + 1, node.Closed ? null : shown, all);
        }
        foreach (var f in folder.Files.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            all?.Add(f);
            shown?.Add(new FileItem(f, 6 + depth * Indent + (depth > 0 ? 4 : 0)));
        }
    }

    /// <summary>A folder in the list: a click folds it (or opens it again).</summary>
    private Border FolderRow(FolderItem d)
    {
        var chevron = new FontIcon { Glyph = d.Node.Closed ? "\uE76C" : "\uE70D", FontSize = 10, Foreground = Brush("TextFillColorTertiaryBrush"), VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { Text = d.Name, FontSize = 12.5, Foreground = Brush("TextFillColorSecondaryBrush"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var head = new Border
        {
            Padding = new Thickness(6 + d.Depth * Indent, 5, 8, 3),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { chevron, new FontIcon { Glyph = "\uE8B7", FontSize = 12, Foreground = Brush("TextFillColorTertiaryBrush"), VerticalAlignment = VerticalAlignment.Center }, label },
            },
        };
        head.Tapped += (_, _) =>
        {
            d.Node.Closed = !d.Node.Closed;
            ShowFileItems(); // the list again, one swap
        };
        return head;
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
        var badge = new Border { VerticalAlignment = VerticalAlignment.Center };
        _badges[f] = badge;
        counts.Children.Insert(0, badge);
        UpdateBadge(f);
        Grid.SetColumn(name, 1);
        Grid.SetColumn(counts, 2);
        grid.Children.Add(status);
        grid.Children.Add(name);
        grid.Children.Add(counts);
        var row = new Border
        {
            Padding = new Thickness(left, 5, 8, 5),
            CornerRadius = new CornerRadius(6),
            Background = f == _current ? Brush("CardBackgroundFillColorSecondaryBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Child = grid,
        };
        row.Tapped += async (_, _) => await OpenAsync(f);
        _fileRows[f] = row;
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
        // Only rows on screen exist: make the file's, then scroll it into view (not in a folded folder).
        if (_fileRepeater.IsLoaded && _fileRepeater.ItemsSource is List<object> listed
            && listed.FindIndex(x => x is FileItem fi && fi.File == f) is >= 0 and var at)
        {
            // Already drawn (the usual case, a click in the list or Whole file): no extra layout pass needed.
            if (_fileRepeater.TryGetElement(at) is { } drawn) drawn.StartBringIntoView();
            else
            {
                var picked = _fileRepeater.GetOrCreateElement(at);
                picked.UpdateLayout();
                picked.StartBringIntoView();
            }
        }
        ShowMessage(null);

        IReadOnlyList<DiffRow> rows = [];
        Dictionary<DiffRow, Pieces>? pieces = null;
        string? problem = null;
        if (f.Binary) problem = "Binary file: no line view.";
        else
        {
            try
            {
                rows = await RowsAsync(f);
                pieces = await PiecesAsync(f, rows);
            }
            catch (Exception ex) { problem = "Couldn't read the diff: " + ex.Message; }
        }
        if (_current != f) return; // another file was picked meanwhile
        if (pieces is not null) _pieces = pieces;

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
            // No lines: forget the previous file's, so F7 has nothing to move through.
            _changes.Clear();
            _change = -1;
            _items = null;
            _repeater = null;
            _scroll = null;
            var t = Text(problem ?? (f.Status == 'R' ? "Renamed, content unchanged." : "No line changes."), "BodyTextBlockStyle", "TextFillColorTertiaryBrush");
            t.Margin = new Thickness(16);
            Grid.SetRow(t, 2);
            _view.Children.Add(t);
            return;
        }
        _change = -1;
        _marks = Marks(ThreadsOn(f));
        _items = new ObservableCollection<object>(Items(rows));
        _cards.Clear();
        Log.Write($"diff: open {f.Path} ({rows.Count} rows, {_items.Count} items, {_changes.Count} changes, whole file {_wholeFile})");
        _repeater = new ItemsRepeater { ItemsSource = _items, ItemTemplate = new RowFactory(Build, release: true) };
        // No scroll anchoring: lines off screen have an estimated height, and rows differ (a changed line facing seven
        // wrapped ones). Each new estimate moved the anchored scroll position, which brought other lines on screen and a
        // new estimate, until WinUI gave up with "Layout cycle detected" and closed the window (the whole file).
        _scroll = new ScrollViewer { Content = _repeater, Padding = new Thickness(0, 0, 0, 12), VerticalAnchorRatio = double.NaN };
        Grid.SetRow(_scroll, 2);
        _view.Children.Add(_scroll);
        UpdatePosition();
        // Open at the first change, once the first layout is done (not from inside it).
        if (_changes.Count > 0)
            _scroll.Loaded += (_, _) => Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().TryEnqueue(
                Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => JumpChange(+1));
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
        var fileCount = new TextBlock { Text = $"{index + 1}/{_files.Count} files", FontSize = 12.5, Foreground = Brush("TextFillColorSecondaryBrush"), VerticalAlignment = VerticalAlignment.Center };
        var divider = new Border { Width = 1, Height = 18, Background = Brush("CardStrokeColorDefaultBrush"), Margin = new Thickness(4, 0, 4, 0) };
        // Whole file / changes only: draws every line, or folds unchanged stretches again.
        var whole = CrewButton(_wholeFile ? "\uE73F" : "\uE740", _wholeFile ? "Changes only" : "Whole file", text: true);
        whole.Click += async (_, _) => { _wholeFile = !_wholeFile; await OpenAsync(f); };
        var divider0 = new Border { Width = 1, Height = 18, Background = Brush("CardStrokeColorDefaultBrush"), Margin = new Thickness(4, 0, 4, 0) };
        _smaller = IconButton("\uE8E7", "Smaller text (Ctrl -)");
        _larger = IconButton("\uE8E8", "Larger text (Ctrl +)");
        _smaller.Click += (_, _) => ZoomBy(-1);
        _larger.Click += (_, _) => ZoomBy(+1);
        ZoomButtons();
        var dividerZ = new Border { Width = 1, Height = 18, Background = Brush("CardStrokeColorDefaultBrush"), Margin = new Thickness(4, 0, 4, 0) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _smaller, _larger, dividerZ, whole, divider0, _position, up, down, divider, prev, fileCount, next } };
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
        g.Children.Add(Side(SideName(f, left: true), 1));
        g.Children.Add(Side(SideName(f, left: false), 3));
        return g;
    }

    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    /// <summary>Columns: old number | old text | new number | new text.</summary>
    private static Grid RowGrid()
    {
        var g = new Grid();
        var numbers = Math.Round(52 * ZoomNow); // line numbers keep fitting as the text grows
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(numbers) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(numbers) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        return g;
    }

    /// <summary>"N more lines not shown" at the end of a huge file.</summary>
    private sealed record MoreItem(int Count);

    /// <summary>"The rest of the file isn't shown": git's diff was cut at <see cref="GitDiffService.MaxRows"/> lines.</summary>
    private sealed record CutItem;

    /// <summary>"⋯ 120 unchanged lines", which opens in place on click.</summary>
    private sealed class FoldItem(IReadOnlyList<DiffRow> rows)
    {
        public IReadOnlyList<DiffRow> Rows { get; } = rows;
    }

    /// <summary>
    /// The file's items in order: lines, folds for long unchanged stretches (kept: <see cref="Context"/> lines by each
    /// change, and by each line with a review thread, so no comment hides in a fold), and each thread under its line.
    /// Notes the first line of each change for F7.
    /// </summary>
    private List<object> Items(IReadOnlyList<DiffRow> rows)
    {
        var items = new List<object>();
        _changes.Clear();
        var i = 0;
        while (i < rows.Count && items.Count < MaxDrawn)
        {
            if (rows[i].Kind != DiffKind.Same)
            {
                _changes.Add(rows[i]);
                for (; i < rows.Count && rows[i].Kind != DiffKind.Same; i++) AddRow(items, rows[i]);
                continue;
            }
            var end = i;
            while (end < rows.Count && rows[end].Kind == DiffKind.Same) end++;
            // [i, end) unchanged: keep Context after the previous change and before the next one, and around threads.
            var len = end - i;
            var keep = new bool[len];
            var keepHead = i == 0 ? 0 : Context;
            var keepTail = end == rows.Count ? 0 : Context;
            for (var k = 0; k < len; k++)
            {
                if (_wholeFile || k < keepHead || k >= len - keepTail) keep[k] = true;
                if (MarksOn(rows[i + k]) is not null)
                    for (var m = Math.Max(0, k - Context); m <= Math.Min(len - 1, k + Context); m++) keep[m] = true;
            }
            for (var k = 0; k < len;)
            {
                if (keep[k]) { AddRow(items, rows[i + k]); k++; continue; }
                var h = k;
                while (h < len && !keep[h]) h++;
                if (h - k <= 2) { for (; k < h; k++) AddRow(items, rows[i + k]); }
                else { items.Add(new FoldItem(rows.Skip(i + k).Take(h - k).ToList())); k = h; }
            }
            i = end;
        }
        if (i < rows.Count) items.Add(new MoreItem(rows.Count - i));
        if (rows is DiffRows { Truncated: true }) items.Add(new CutItem());
        return items;
    }

    /// <summary>A line, and the review threads on it after it.</summary>
    private void AddRow(IList<object> into, DiffRow r, int? at = null)
    {
        var i = at ?? into.Count;
        into.Insert(i++, r);
        if (MarksOn(r) is { } said)
            foreach (var t in said) into.Insert(i++, t);
    }

    /// <summary>Thread cards kept while the file is open, so a reply being typed survives scrolling away and back.</summary>
    private readonly Dictionary<ReviewThread, UIElement> _cards = new(ReferenceEqualityComparer.Instance);

    /// <summary>Builds an item's element when it scrolls into view.</summary>
    private UIElement Build(object item) => item switch
    {
        DiffRow r => LineElement(r),
        ReviewThread t => _cards.TryGetValue(t, out var card) ? card : _cards[t] = ThreadCard(t),
        FoldItem fold => Fold(fold),
        MoreItem more => new TextBlock
        {
            Text = $"{more.Count} more lines not shown.", FontSize = Sized(12), Margin = new Thickness(62, 8, 0, 0),
            Foreground = Brush("TextFillColorTertiaryBrush"),
        },
        CutItem => new TextBlock
        {
            Text = $"File cut at {GitDiffService.MaxRows:N0} lines: the rest isn't shown.", FontSize = Sized(12), Margin = new Thickness(62, 8, 0, 0),
            Foreground = Brush("TextFillColorTertiaryBrush"),
        },
        _ => new Border(),
    };

    /// <summary>A line; one with a review thread is framed, as IntelliJ marks a line with a thread.</summary>
    private FrameworkElement LineElement(DiffRow r)
    {
        FrameworkElement line = Line(r);
        if (MarksOn(r) is not { } said) return line;
        var open = said.Any(x => !x.Resolved);
        return new Border { BorderBrush = Theme.B(open ? Theme.Current.Info : Theme.Current.Border), BorderThickness = new Thickness(0, 1, 0, 1), Child = line };
    }

    /// <summary>"⋯ 120 unchanged lines": click to show them in place.</summary>
    private Border Fold(FoldItem item)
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
                    new FontIcon { Glyph = "\uE70D", FontSize = 11, Foreground = Brush("TextFillColorSecondaryBrush") },
                    new TextBlock { Text = $"{item.Rows.Count} unchanged lines", FontSize = Sized(12), Foreground = Brush("TextFillColorSecondaryBrush") },
                },
            },
        };
        fold.Tapped += (_, _) =>
        {
            if (_items is null || _repeater is null) return;
            var at = _items.IndexOf(item);
            if (at < 0) return;
            // One new list in place of thousands of inserts (each one a change the list redraws for).
            var expanded = new List<object>(_items.Count + item.Rows.Count);
            for (var k = 0; k < at; k++) expanded.Add(_items[k]);
            foreach (var r in item.Rows) AddRow(expanded, r);
            for (var k = at + 1; k < _items.Count; k++) expanded.Add(_items[k]);
            _items = new ObservableCollection<object>(expanded);
            _repeater.ItemsSource = _items;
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
        var pieces = _pieces.TryGetValue(r, out var p) ? p : new Pieces(null, null);
        void Side(int? no, string? text, List<(string Text, string? Color)>? colored, int col, Brush? tint)
        {
            var number = new TextBlock
            {
                Text = no?.ToString() ?? "",
                FontFamily = Mono,
                FontSize = Sized(12),
                Foreground = Brush("TextFillColorTertiaryBrush"),
                TextAlignment = TextAlignment.Right,
                Padding = new Thickness(0, 1, 10, 1),
            };
            var numberCell = new Border { Background = tint ?? (no is null ? empty : null), Child = number };
            // A huge line (minified code) is cut: laying out megabytes of wrapped text freezes the page.
            var shown = (text ?? "").Replace("\t", "    ");
            var cut = shown.Length > MaxLineChars ? shown.Length - MaxLineChars : 0;
            if (cut > 0) { shown = shown[..MaxLineChars]; colored = null; }
            var content = new TextBlock
            {
                Text = shown,
                FontFamily = Mono,
                FontSize = Sized(12.5),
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
            if (cut > 0)
            {
                content.Text = "";
                content.Inlines.Clear();
                content.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = shown });
                content.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $" … {cut:N0} more characters", Foreground = Theme.B(Theme.Current.Text3) });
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
        if (_scroll is null || _repeater is null || _items is null || _changes.Count == 0) return;
        _change = Math.Clamp(_change + by, 0, _changes.Count - 1);
        UpdatePosition();
        var at = _items.IndexOf(_changes[_change]);
        if (at >= 0) ScrollToItem(_scroll, _repeater, at, tries: 4);
    }

    /// <summary>
    /// Scrolls the list's item at <paramref name="at"/> into view, a little below the top. Only lines near the screen
    /// exist; the place of the others is an estimate. Making a far line and bringing it into view in one go (the
    /// whole file, a change thousands of wrapped lines down) made WinUI give up with "Layout cycle detected" and close
    /// the window. So a far line is reached in steps: scroll to where it should be, let the list draw the lines there,
    /// then bring the real one into view.
    /// </summary>
    private void ScrollToItem(ScrollViewer scroll, ItemsRepeater repeater, int at, int tries)
    {
        if (scroll != _scroll || repeater != _repeater || _items is not { } items || at >= items.Count) return; // another file
        var options = new BringIntoViewOptions { VerticalAlignmentRatio = 0.15, AnimationDesired = false };
        if (repeater.TryGetElement(at) is { } drawn) { drawn.StartBringIntoView(options); return; }
        var estimate = Math.Clamp(repeater.ActualHeight * at / items.Count - scroll.ViewportHeight * 0.15, 0, scroll.ScrollableHeight);        if (tries == 0 || Math.Abs(estimate - scroll.VerticalOffset) < 1)
        {
            // At its estimated place already: the line is close, so make it here.
            var target = repeater.GetOrCreateElement(at);
            target.UpdateLayout();
            target.StartBringIntoView(options);
            return;
        }
        void Moved(object? sender, ScrollViewerViewChangedEventArgs e)
        {
            if (e.IsIntermediate) return;
            scroll.ViewChanged -= Moved;
            Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().TryEnqueue(
                Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => ScrollToItem(scroll, repeater, at, tries - 1));
        }
        scroll.ViewChanged += Moved;
        scroll.ChangeView(null, estimate, null, disableAnimation: true);
    }

    private void UpdatePosition()
    {
        if (_position is null) return;
        var n = _changes.Count;
        _position.Text = n == 0 ? "No differences" : _change < 0 ? $"{n} difference{(n == 1 ? "" : "s")}" : $"{_change + 1} of {n} differences";
        _position.Margin = new Thickness(0, 0, 6, 0);
    }
}
