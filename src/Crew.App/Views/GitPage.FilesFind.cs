using System.Diagnostics;
using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Git tab's Files search, as PyCharm's: a popup over the page (Ctrl+Shift+F in an open file or the tree, a double
/// Shift anywhere on the tab, the toolbar's magnifier, a folder's Search in folder) with one box for the repo's
/// classes, functions, variables, files and text,
/// each in its own tab or together under All; Bookmarks (Ctrl+F11) lists the lines F11 marked. ↑ ↓ pick a result and
/// its file shows below at that line, read-only; Enter or a double-click opens it in a tab there; Tab moves to the next
/// tab; Esc or a click outside closes it. Text is git grep's as you type (Aa matches case, ab whole words, .* a regular
/// expression), at most <see cref="RepoSearch.MaxHits"/> lines; classes and functions come from one git grep of the
/// definition lines (<see cref="RepoSymbols"/>), kept for half a minute, and match as PyCharm's do (STR finds
/// SttTokenResponse). In a linked project it looks in every repository, and each result says whose it is; Search in
/// folder keeps to that folder's repository.
/// </summary>
internal sealed partial class GitPage
{
    private enum FindKind { All, Classes, Functions, Variables, Files, Text, Bookmarks }

    private static readonly BookmarkStore Bookmarks = new(Path.Combine(Paths.LocalState, "bookmarks.json"));

    /// <summary>A result (or, under All, a group's head): what it is, where it is, and the words it shows.</summary>
    private sealed record FindRow(FindKind Kind, string Path, int Line = 0, int Col = 1, int Len = 0, string Text = "", string Name = "", bool Head = false, string Repo = "");

    private readonly Grid _findLayer = new() { Visibility = Visibility.Collapsed };
    private readonly Border _findCard = new();
    private readonly TextBox _find = new() { PlaceholderText = "Search everything" };
    private Segments _findTabs = null!;
    private FindKind _findKind = FindKind.All;
    private readonly List<FrameworkElement> _findSwitches = [];
    private readonly Grid _findScope = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _findScopeText = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _findSummary = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ItemsRepeater _findList = new() { Layout = new StackLayout { Spacing = 1 } };
    private readonly ScrollViewer _findScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly StackPanel _findSkeleton = new() { Spacing = 12, Margin = new Thickness(8, 8, 8, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock _findEmpty = new() { FontSize = 13, Margin = new Thickness(10, 12, 10, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly StackPanel _previewHead = new() { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(2, 10, 2, 6) };
    private readonly TextBlock _previewName = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _previewPath = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _previewNote = new() { FontSize = 13, Margin = new Thickness(14), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly MonacoDiffView _preview = new();
    private string? _previewKey;
    private int _previewRead;
    private SearchOptions _findOptions = new();
    private string? _findIn;
    private CancellationTokenSource? _findRun;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _findSoon;
    private IReadOnlyList<FindRow> _found = [];
    private int _pick = -1;
    /// <summary>The tint of each result row on screen (rows are built only where they show), by row.</summary>
    private readonly Dictionary<FindRow, Grid> _foundMarks = new(ReferenceEqualityComparer.Instance);
    /// <summary>Each repo's classes and functions, as last read (and when): read again after half a minute.</summary>
    private readonly Dictionary<string, (Task<IReadOnlyList<RepoSymbol>> Load, DateTime At)> _symbols = new(StringComparer.OrdinalIgnoreCase);

    private bool FindOpen => _findLayer.Visibility == Visibility.Visible;

    /// <summary>The popup's layer over the page's columns (below the top bar), built once.</summary>
    private void FindLayerIn(Grid body)
    {
        var p = P;
        _findTabs = new Segments([("", "All"), ("", "Classes"), ("", "Functions"), ("", "Variables"), ("", "Files"), ("", "Text"), ("", "Bookmarks")], new Thickness(0));
        _findTabs.Picked += i => { SetFindKind((FindKind)i); FocusFind(); };
        _findSummary.Foreground = Theme.B(p.Text3);
        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_findSummary, 1);
        head.Children.Add(_findTabs.Root);
        head.Children.Add(_findSummary);

        _findSwitches.Add(Toggle("Aa", "Match case", o => o with { MatchCase = !o.MatchCase }, o => o.MatchCase));
        _findSwitches.Add(Toggle("ab", "Whole word", o => o with { WholeWord = !o.WholeWord }, o => o.WholeWord, underline: true));
        _findSwitches.Add(Toggle(".*", "Regex", o => o with { Regex = !o.Regex }, o => o.Regex));
        var box = SearchField(_find, [.. _findSwitches]);
        box.Margin = new Thickness(0, 10, 0, 0);
        _find.TextChanged += (_, _) => FindSoon();
        _find.PreviewKeyDown += FindKey;

        _findScopeText.Foreground = Theme.B(p.Text2);
        var drop = IconButton(new FontIcon { Glyph = "\uE711", FontSize = 10 }, "Whole repository");
        drop.Width = drop.Height = 22;
        drop.CornerRadius = new CornerRadius(11);
        drop.Click += (_, _) => { _findIn = null; ShowScope(); SetFindKind(_findKind); FocusFind(); };
        _findScope.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _findScope.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _findScope.Padding = new Thickness(4, 0, 0, 0);
        Grid.SetColumn(drop, 1);
        _findScope.Children.Add(_findScopeText);
        _findScope.Children.Add(drop);

        _findEmpty.Foreground = Theme.B(p.Text3);
        for (var i = 0; i < 6; i++) _findSkeleton.Children.Add(SkeletonLines(1));
        _findList.ItemTemplate = new RowFactory(FoundRow, release: true);
        _findScroll.Content = new StackPanel { Padding = new Thickness(0, 4, 4, 4), Children = { _findSkeleton, _findEmpty, _findList } };
        var results = new Border { Margin = new Thickness(0, 10, 0, 0), Child = _findScroll };

        _previewName.Foreground = Theme.B(p.Text1);
        _previewPath.Foreground = Theme.B(p.Text3);
        _previewNote.Foreground = Theme.B(p.Text3);
        _previewHead.Children.Add(_previewName);
        _previewHead.Children.Add(_previewPath);
        var preview = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            Background = Theme.B(p.Card),
            Child = new Grid { Children = { _preview.Root, _previewNote } },
        };

        var grid = new Grid();
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, new GridLength(1.2, GridUnitType.Star) })
            grid.RowDefinitions.Add(new RowDefinition { Height = h });
        UIElement[] parts = [head, box, _findScope, results, _previewHead, preview];
        for (var i = 0; i < parts.Length; i++) { Grid.SetRow((FrameworkElement)parts[i], i); grid.Children.Add(parts[i]); }

        _findCard.Child = grid;
        _findCard.Padding = new Thickness(12);
        _findCard.CornerRadius = new CornerRadius(10);
        _findCard.BorderThickness = new Thickness(1);
        _findCard.BorderBrush = Theme.B(p.Border);
        _findCard.Background = Theme.B(p.Card);
        _findCard.HorizontalAlignment = HorizontalAlignment.Center;
        _findCard.VerticalAlignment = VerticalAlignment.Top;
        _findCard.Margin = new Thickness(0, 14, 0, 14);
        AutomationProperties.SetName(_findCard, "Search");

        // A click beside the popup closes it (the layer is see-through but takes the click).
        _findLayer.Background = Theme.B(p.Page, 0);
        _findLayer.Children.Add(_findCard);
        _findLayer.PointerPressed += (_, e) => { if (ReferenceEquals(e.OriginalSource, _findLayer)) { e.Handled = true; CloseFind(); } };
        _findLayer.PreviewKeyDown += (_, e) => { if (e.Key == VirtualKey.Escape) { e.Handled = true; CloseFind(); } };
        _findLayer.SizeChanged += (_, e) =>
        {
            _findCard.Width = Math.Max(320, Math.Min(920, e.NewSize.Width - 48));
            _findCard.Height = Math.Max(300, Math.Min(780, e.NewSize.Height - 28));
        };
        Grid.SetColumnSpan(_findLayer, 3);
        body.Children.Add(_findLayer);
    }

    /// <summary>A switch inside the search box (Aa, ab, .*): tinted while on.</summary>
    private FrameworkElement Toggle(string text, string name, Func<SearchOptions, SearchOptions> flip, Func<SearchOptions, bool> on, bool underline = false)
    {
        var label = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, FontFamily = SettingsKit.Mono, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (underline) label.TextDecorations = Windows.UI.Text.TextDecorations.Underline;
        var mark = new Border { CornerRadius = new CornerRadius(4), IsHitTestVisible = false };
        void Show()
        {
            var lit = on(_findOptions);
            mark.Background = lit ? Theme.Soft(P.Accent) : null;
            mark.BorderBrush = lit ? Theme.B(P.Accent) : null;
            mark.BorderThickness = new Thickness(lit ? 1 : 0);
            label.Foreground = Theme.B(lit ? P.AccentText : P.Text2);
        }
        Show();
        var chip = Pressable(new Border { Width = 26, Height = 22, CornerRadius = new CornerRadius(4), Background = Theme.B(P.Card, 0), Child = new Grid { Children = { mark, label } } }, () =>
        {
            _findOptions = flip(_findOptions);
            Show();
            _ = FindAsync();
            FocusFind();
        });
        chip.Margin = new Thickness(1, 0, 1, 0);
        chip.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(chip, name);
        return chip;
    }

    /// <summary>
    /// Opens the search: with <paramref name="text"/> in the box (the selected text), under <paramref name="scope"/> (a
    /// folder; none: the whole repo), on the tab <paramref name="kind"/> (none: the last one, or All after Bookmarks).
    /// </summary>
    /// <param name="here">In a linked project: only the repository the page is on.</param>
    private void OpenFind(string? text = null, string? scope = null, FindKind? kind = null, bool here = false)
    {
        if (_repo.Length == 0) return;
        _findIn = scope is { Length: > 0 } ? scope : here && _link is not null ? "" : null;
        SetFindKind(kind ?? (_findKind == FindKind.Bookmarks ? FindKind.All : _findKind), search: false);
        if (!string.IsNullOrEmpty(text)) _find.Text = text;
        ShowScope();
        _findLayer.Visibility = Visibility.Visible;
        FocusFind();
        _ = FindAsync();
    }

    /// <summary>
    /// A double Shift (two taps of Shift alone, close together) opens the search on All, as PyCharm's Search Everywhere:
    /// on the page's own controls here; in an open file the editor's page says so ("searchEverywhere").
    /// </summary>
    private void DoubleShift(UIElement on)
    {
        var alone = false;
        long tapped = 0;
        static bool IsShift(VirtualKey k) => k is VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift;
        on.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (!IsShift(e.Key)) { (alone, tapped) = (false, 0); return; }
            if (!e.KeyStatus.WasKeyDown) alone = true;
        }), handledEventsToo: true);
        on.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler((_, e) =>
        {
            if (!IsShift(e.Key) || !alone) return;
            alone = false;
            var now = Environment.TickCount64;
            if (now - tapped < DoubleShiftMs) { tapped = 0; SearchEverywhere(); }
            else tapped = now;
        }), handledEventsToo: true);
        on.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => (alone, tapped) = (false, 0)), handledEventsToo: true);
    }

    /// <summary>The longest gap between the two taps of a double Shift (as in PyCharm).</summary>
    private const int DoubleShiftMs = 400;

    /// <summary>Ctrl+Shift+F, wherever the keyboard is: the search, or its box again when it's open.</summary>
    public void Find()
    {
        if (FindOpen) FocusFind();
        else OpenFind();
    }

    private void SearchEverywhere()
    {
        if (!FindOpen) OpenFind(kind: FindKind.All);
    }

    /// <summary>Closes the search; <paramref name="back"/>: the open file (or the tree) has the keys again.</summary>
    private void CloseFind(bool back = true)
    {
        if (!FindOpen) return;
        _findLayer.Visibility = Visibility.Collapsed;
        _findRun?.Cancel();
        _findSoon?.Stop();
        _previewRead++;
        if (_previewKey is { } key) { _preview.CloseDoc(key); _previewKey = null; }
        if (!back) return;
        if (_fileView.Visibility == Visibility.Visible && _activeTab is not null) _fileCode.Root.Focus(FocusState.Programmatic);
        else FocusTree();
    }

    private void SetFindKind(FindKind kind, bool search = true)
    {
        _findKind = kind;
        _findTabs.Select((int)kind);
        _find.PlaceholderText = kind switch
        {
            FindKind.Classes => "Class name",
            FindKind.Functions => "Function name",
            FindKind.Variables => "Variable name",
            FindKind.Files => "File name",
            FindKind.Text => "Text",
            FindKind.Bookmarks => "Filter bookmarks",
            _ => _link is { } link && _findIn is null ? $"Search all {link.Repos.Count} repos" : "Search everything",
        };
        var text = kind is FindKind.All or FindKind.Text ? Visibility.Visible : Visibility.Collapsed;
        foreach (var s in _findSwitches) s.Visibility = text;
        if (search) _ = FindAsync();
    }

    private void FindKey(object sender, KeyRoutedEventArgs e)
    {
        var handled = true;
        switch (e.Key)
        {
            case VirtualKey.Escape: CloseFind(); break;
            case VirtualKey.Enter:
                if (_pick >= 0) OpenFound(_found[_pick]);
                else _ = FindAsync();
                break;
            case VirtualKey.Down: MovePick(+1); break;
            case VirtualKey.Up: MovePick(-1); break;
            case VirtualKey.PageDown: MovePick(+10); break;
            case VirtualKey.PageUp: MovePick(-10); break;
            case VirtualKey.Tab:
                var count = Enum.GetValues<FindKind>().Length;
                SetFindKind((FindKind)(((int)_findKind + (Down(VirtualKey.Shift) ? count - 1 : 1)) % count));
                break;
            default: handled = false; break;
        }
        e.Handled = handled;
    }

    private void FocusFind()
    {
        _find.Focus(FocusState.Programmatic);
        _find.SelectAll();
    }

    private void ShowScope()
    {
        _findScope.Visibility = _findIn is not null ? Visibility.Visible : Visibility.Collapsed;
        _findScopeText.Text = "In " + (_link is not null ? _findIn is { Length: > 0 } ? Name(_repo) + "/" : Name(_repo) : "") + _findIn;
    }

    /// <summary>Another repo: its results and names aren't these.</summary>
    private void ResetFind()
    {
        CloseFind(back: false);
        _findRun?.Cancel();
        _found = [];
        _pick = -1;
        _foundMarks.Clear();
        _findList.ItemsSource = null;
        _findSummary.Text = "";
        _findIn = null;
        _symbols.Clear();
    }

    /// <summary>Searches a moment after typing stops.</summary>
    private void FindSoon()
    {
        if (_findSoon is null)
        {
            _findSoon = _root.DispatcherQueue.CreateTimer();
            _findSoon.Interval = TimeSpan.FromMilliseconds(250);
            _findSoon.IsRepeating = false;
            _findSoon.Tick += (_, _) => _ = FindAsync();
        }
        _findSoon.Stop();
        _findSoon.Start();
    }

    /// <summary>The repo's classes and functions: read once, then kept for half a minute (Ctrl+Space asks often).</summary>
    private Task<IReadOnlyList<RepoSymbol>> SymbolsAsync(string repo)
    {
        if (_symbols.TryGetValue(repo, out var s) && DateTime.UtcNow - s.At < TimeSpan.FromSeconds(30) && (s.Load.IsCompletedSuccessfully || !s.Load.IsCompleted)) return s.Load;
        var load = Task.Run(async () =>
        {
            var watch = Stopwatch.StartNew();
            try
            {
                var list = await _git.SymbolsAsync(repo, CancellationToken.None);
                Log.Write($"timing: git symbols of {Name(repo)}: {list.Count} in {watch.ElapsedMilliseconds} ms");
                return list;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Write($"git: {Name(repo)} symbols: {First(ex.Message)}");
                return (IReadOnlyList<RepoSymbol>)[];
            }
        });
        _symbols[repo] = (load, DateTime.UtcNow);
        return load;
    }

    /// <summary>The paths of a repository's files: the page's own as listed, a linked project's others as last read.</summary>
    private async Task<IReadOnlyList<string>> FilePathsAsync(string repo, CancellationToken ct)
    {
        if (repo == _dirRepo && _dirFiles.Count > 0) return AllDirFiles().Select(f => f.Path).ToList();
        if (!SideFolders.TryGetValue(repo, out var folder)) folder = await Task.Run(() => _git.FolderAsync(repo, ct), ct);
        return folder.Files.Concat(folder.IgnoredFiles).Select(f => f.Path).ToList();
    }

    /// <summary>Text in each repository, side by side. One that can't be searched is left out, unless none can.</summary>
    private async Task<List<(string Repo, SearchResult Found)>> SearchTextAsync(IReadOnlyList<string> repos, string query, SearchOptions options, string? folder, Dictionary<string, string[]> hidden, CancellationToken ct)
    {
        Exception? why = null;
        var all = await Task.WhenAll(repos.Select(async repo =>
        {
            try { return (Repo: repo, Found: (SearchResult?)await Task.Run(() => _git.SearchAsync(repo, query, options, folder, ct, hidden[repo]), ct)); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Write($"git find in {Name(repo)}: {First(ex.Message)}");
                why = ex;
                return (Repo: repo, Found: null);
            }
        }));
        if (why is not null && all.All(a => a.Found is null)) throw why;
        return all.Where(a => a.Found is not null).Select(a => (a.Repo, a.Found!)).ToList();
    }

    private async Task FindAsync()
    {
        _findSoon?.Stop();
        _findRun?.Cancel();
        if (!FindOpen || _repo.Length == 0) return;
        var run = _findRun = new CancellationTokenSource();
        var (repo, query, kind, options, folder) = (_repo, _find.Text, _findKind, _findOptions, _findIn);
        // A linked project: all its repositories, unless it's a folder of one.
        IReadOnlyList<string> repos = _link is { } link && folder is null ? [.. link.Repos] : [repo];
        if (folder is "") folder = null; // one repository, all of it
        try
        {
            if (kind == FindKind.Bookmarks)
            {
                var marks = await Task.Run(() => repos.SelectMany(r => BookmarkRows(r, query, folder)).ToList(), run.Token);
                if (run.IsCancellationRequested || repo != _repo) return;
                ShowFound(marks, marks.Count == 0 ? "" : $"{marks.Count} bookmark{(marks.Count == 1 ? "" : "s")}",
                    marks.Count == 0 ? (query.Trim().Length > 0 ? "No bookmark matches." : "No bookmarks yet. F11 marks a line.") : "");
                return;
            }
            var q = query.Trim();
            if (q.Length == 0) { ShowFound([], "", ""); return; }
            if (_found.Count == 0) { _findSkeleton.Visibility = Visibility.Visible; _findEmpty.Visibility = Visibility.Collapsed; }
            var watch = Stopwatch.StartNew();
            var all = kind == FindKind.All;
            // Hidden folders and files (Hide, Project settings → Files) aren't searched, unless Show hidden is on.
            var hidden = repos.ToDictionary(r => r, r => _showHidden ? [] : HiddenOf(r).Where(h => h.Length > 0).ToArray());
            bool In(string of, string path) => (folder is null || RepoFileOps.Within(path, folder)) && !hidden[of].Any(h => RepoFileOps.Within(path, h));
            var text = kind is FindKind.All or FindKind.Text ? SearchTextAsync(repos, query, options, folder, hidden, run.Token) : null;
            // Whose each symbol is: by the object, as two repositories can hold the same one.
            var symbols = new Dictionary<RepoSymbol, string>(ReferenceEqualityComparer.Instance);
            if (kind is FindKind.All or FindKind.Classes or FindKind.Functions or FindKind.Variables)
            {
                var read = await Task.WhenAll(repos.Select(SymbolsAsync));
                for (var i = 0; i < repos.Count; i++) foreach (var s in read[i]) if (In(repos[i], s.Path)) symbols[s] = repos[i];
            }
            if (run.IsCancellationRequested || repo != _repo) return;
            var take = all ? 6 : 300;
            var rows = new List<FindRow>();
            void Group(FindKind k, string title, string count, IReadOnlyList<FindRow> items)
            {
                if (items.Count == 0) return;
                if (all) rows.Add(new FindRow(k, "", Text: title, Name: count, Head: true));
                rows.AddRange(items);
            }
            var named = 0;
            if (kind is FindKind.All or FindKind.Classes or FindKind.Functions or FindKind.Variables)
            {
                foreach (var (k, symbol, title) in new[] { (FindKind.Classes, SymbolKind.Class, "Classes"), (FindKind.Functions, SymbolKind.Function, "Functions"), (FindKind.Variables, SymbolKind.Variable, "Variables") })
                {
                    if (kind != FindKind.All && kind != k) continue;
                    var found = RepoSymbols.Find(symbols.Keys, q, symbol, take);
                    named += found.Count;
                    Group(k, title, "", found.Select(s => new FindRow(k, s.Path, s.Line, s.Column, s.Name.Length, s.Text, s.Name, Repo: symbols[s])).ToList());
                }
            }
            if (kind is FindKind.All or FindKind.Files)
            {
                // Ranked together, a path once; then a row for each repository that has it.
                var has = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                var lists = await Task.WhenAll(repos.Select(r => FilePathsAsync(r, run.Token)));
                if (run.IsCancellationRequested || repo != _repo) return;
                for (var i = 0; i < repos.Count; i++)
                    foreach (var f in lists[i])
                    {
                        if (!In(repos[i], f)) continue;
                        if (!has.TryGetValue(f, out var of)) has[f] = of = [];
                        of.Add(repos[i]);
                    }
                var files = RepoSymbols.Files(has.Keys, q, take).SelectMany(f => has[f].Select(r => new FindRow(FindKind.Files, f, Name: RepoFileOps.NameOf(f), Repo: r))).Take(take).ToList();
                named += files.Count;
                Group(FindKind.Files, "Files", "", files);
            }
            var summary = kind switch
            {
                FindKind.Classes => Count(named, "class", "classes"),
                FindKind.Functions => Count(named, "function", "functions"),
                FindKind.Variables => Count(named, "variable", "variables"),
                FindKind.Files => Count(named, "file", "files"),
                _ => "",
            };
            if (text is not null)
            {
                var results = await text;
                if (run.IsCancellationRequested || repo != _repo) return;
                var more = results.Any(r => r.Found.More);
                var lines = results.SelectMany(r => r.Found.Hits.Select(h => (r.Repo, Hit: h))).Select(x =>
                {
                    var h = x.Hit;
                    var marks = RepoSearch.Marks(h.Text, query, options);
                    // git counts columns in bytes; the marks are in characters, so they place the match when they found it.
                    var (col, len) = marks.Count > 0 ? (marks[0].Start + 1, marks[0].Length) : (Math.Max(1, h.Column), 0);
                    return new FindRow(FindKind.Text, h.Path, h.Line, col, len, h.Text, Repo: x.Repo);
                }).ToList();
                var inFiles = lines.Select(l => (l.Repo, l.Path)).Distinct().Count();
                var matches = $"{lines.Count}{(more ? "+" : "")} match{(lines.Count == 1 ? "" : "es")} in {inFiles} file{(inFiles == 1 ? "" : "s")}";
                Group(FindKind.Text, "Text", matches, lines);
                summary = lines.Count > 0 ? matches + (more ? $" · the first {RepoSearch.MaxHits}{(repos.Count > 1 ? " of each repo" : "")}" : "") : all && named > 0 ? Count(named, "name", "names") : "";
            }
            if (run.IsCancellationRequested || repo != _repo) return;
            ShowFound(rows, summary, rows.Count == 0 ? "Nothing found." : "");
            Log.Write($"timing: git find in {(repos.Count > 1 ? repos.Count + " repos" : Name(repo))}: {rows.Count} rows in {watch.ElapsedMilliseconds} ms");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (run.IsCancellationRequested) return;
            ShowFound([], "", "");
            Toast(_root, options.Regex ? "Not a regular expression git takes: " + First(ex.Message) : "Couldn't search: " + First(ex.Message), error: true);
        }
    }

    private static string Count(int n, string one, string many) => n == 0 ? "" : $"{n} {(n == 1 ? one : many)}";

    /// <summary>The repo's bookmarks with their lines' text, those matching <paramref name="query"/> (file or text).</summary>
    private static List<FindRow> BookmarkRows(string repo, string query, string? folder)
    {
        var q = query.Trim();
        var rows = new List<FindRow>();
        foreach (var file in Bookmarks.List(repo).GroupBy(b => b.Path))
        {
            if (folder is not null && !RepoFileOps.Within(file.Key, folder)) continue;
            string[] lines;
            try { lines = File.ReadAllLines(RepoFileOps.Full(repo, file.Key)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; } // gone from the folder
            foreach (var b in file)
            {
                var text = b.Line <= lines.Length ? lines[b.Line - 1] : "";
                if (q.Length > 0 && !file.Key.Contains(q, StringComparison.OrdinalIgnoreCase) && !text.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
                rows.Add(new FindRow(FindKind.Bookmarks, file.Key, b.Line, 1, 0, text, Repo: repo));
            }
        }
        return rows;
    }

    /// <summary>New results: the list shows them (only the rows on screen are built), the first one picked and previewed.</summary>
    private void ShowFound(IReadOnlyList<FindRow> rows, string summary, string empty)
    {
        _findSkeleton.Visibility = Visibility.Collapsed;
        _found = rows;
        _pick = -1;
        _foundMarks.Clear();
        _findList.ItemsSource = rows;
        _findSummary.Text = summary;
        _findEmpty.Text = empty;
        _findEmpty.Visibility = empty.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _findScroll.ChangeView(null, 0, null, disableAnimation: true);
        var first = rows.ToList().FindIndex(r => !r.Head);
        if (first >= 0) Pick(first, scroll: false);
        else ClearPreview();
    }

    /// <summary>Moves the pick by <paramref name="by"/> results (a group's head is skipped).</summary>
    private void MovePick(int by)
    {
        if (_found.Count == 0) return;
        var step = Math.Sign(by);
        var at = _pick < 0 ? (step > 0 ? -1 : _found.Count) : _pick;
        var next = _pick;
        for (var moved = 0; moved < Math.Abs(by);)
        {
            at += step;
            if (at < 0 || at >= _found.Count) break;
            if (_found[at].Head) continue;
            next = at;
            moved++;
        }
        if (next >= 0) Pick(next);
    }

    /// <summary>Picks a result: its tint moves there (the two rows change in place) and its file shows below.</summary>
    private void Pick(int index, bool scroll = true)
    {
        if (index == _pick) return;
        if (_pick >= 0 && _pick < _found.Count && _foundMarks.TryGetValue(_found[_pick], out var was)) was.Visibility = Visibility.Collapsed;
        _pick = index;
        var r = _found[index];
        if (_foundMarks.TryGetValue(r, out var now)) now.Visibility = Visibility.Visible;
        if (scroll && _findList.GetOrCreateElement(index) is { } el)
            el.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0.5 });
        Preview(r);
    }

    /// <summary>The picked result's file, read-only, at its line with the match selected.</summary>
    private async void Preview(FindRow r)
    {
        var read = ++_previewRead;
        _previewName.Text = RepoFileOps.NameOf(r.Path);
        _previewPath.Text = WhereOf(r, folder: true);
        _previewHead.Visibility = Visibility.Visible;
        FileText file;
        try { file = await Task.Run(() => RepoFiles.Read(RepoFileOps.Full(r.Repo, r.Path))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { file = new FileText(null, "Couldn't read this file: " + First(ex.Message), null, false, 0); }
        if (read != _previewRead || !FindOpen) return;
        if (file.Text is null)
        {
            _previewNote.Text = file.Note ?? "Nothing here shows this file.";
            _previewNote.Visibility = Visibility.Visible;
            _preview.Root.Visibility = Visibility.Collapsed;
            return;
        }
        _previewNote.Visibility = Visibility.Collapsed;
        _preview.Root.Visibility = Visibility.Visible;
        var key = "find:" + r.Repo + "|" + r.Path;
        var (line, col, len) = r.Kind == FindKind.Files ? (1, 1, 0) : (Math.Max(1, r.Line), Math.Max(1, r.Col), r.Len);
        _preview.OpenDoc(key, file.Text, readOnly: true, "code", null, null, new { line, col, len, focus = false });
        if (_previewKey is { } before && before != key) _preview.CloseDoc(before);
        _previewKey = key;
    }

    private void ClearPreview()
    {
        _previewRead++;
        _previewHead.Visibility = Visibility.Collapsed;
        _previewNote.Visibility = Visibility.Collapsed;
        if (_previewKey is { } key) { _preview.CloseDoc(key); _previewKey = null; }
        _preview.Root.Visibility = Visibility.Collapsed;
    }

    /// <summary>Opens a result in a tab at its line (a file: at its top), and the popup closes.</summary>
    private void OpenFound(FindRow r)
    {
        if (r.Head) return;
        CloseFind(back: false);
        _ = InPartAsync(r.Repo, () =>
        {
            if (r.Kind == FindKind.Files) _ = OpenTabAsync(r.Path, focus: true);
            else _ = OpenTabAsync(r.Path, focus: true, (Math.Max(1, r.Line), Math.Max(1, r.Col), r.Len));
        });
    }

    /// <summary>Where a result is: its path (or its folder's), in a linked project after its repository's name.</summary>
    private string WhereOf(FindRow r, bool folder)
    {
        var path = folder ? RepoFileOps.Parent(r.Path) : r.Path;
        return _link is null ? path : path.Length == 0 ? Name(r.Repo) : Name(r.Repo) + "/" + path;
    }

    /// <summary>
    /// A result's row: an icon (C for a class, f for a function, the file's own for a file or a line), the name or the
    /// line with what matched in bold, then where it is and its line number, dim.
    /// </summary>
    private UIElement FoundRow(object item)
    {
        var p = P;
        if (item is not FindRow r) return new Border();
        if (r.Head)
        {
            var head = new TextBlock { FontSize = 11.5, Margin = new Thickness(8, 10, 8, 3) };
            head.Inlines.Add(new Run { Text = r.Text, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text2) });
            if (r.Name.Length > 0) head.Inlines.Add(new Run { Text = "   " + r.Name, Foreground = Theme.B(p.Text3) });
            return head;
        }
        var grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(8, 4, 10, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Auto) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        FrameworkElement icon = r.Kind switch
        {
            FindKind.Classes => Letter("C", p.InfoText),
            FindKind.Functions => Letter("f", p.ReviewText),
            FindKind.Variables => Letter("v", p.WarningText),
            FindKind.Bookmarks => new FontIcon { Glyph = "\uE8A4", FontSize = 13, Foreground = Theme.B(p.AccentText), VerticalAlignment = VerticalAlignment.Center },
            _ => FileIcons.Icon(r.Path),
        };
        var main = new TextBlock { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.B(p.Text1) };
        if (r.Kind is FindKind.Text or FindKind.Bookmarks) LineText(main, r);
        else Marked(main, r.Name, _find.Text.Trim());
        var where = new TextBlock
        {
            Text = WhereOf(r, folder: r.Kind == FindKind.Files),
            FontSize = 11.5,
            Foreground = Theme.B(p.Text3),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 340,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var number = new TextBlock
        {
            Text = r.Kind == FindKind.Files ? "" : r.Line.ToString(),
            FontSize = 11.5,
            FontFamily = SettingsKit.Mono,
            Foreground = Theme.B(p.Text3),
            MinWidth = r.Kind == FindKind.Files ? 0 : 26,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(main, 1);
        Grid.SetColumn(where, 2);
        Grid.SetColumn(number, 3);
        grid.Children.Add(icon);
        grid.Children.Add(main);
        grid.Children.Add(where);
        grid.Children.Add(number);

        var picked = _pick >= 0 && _pick < _found.Count && ReferenceEquals(_found[_pick], r);
        var mark = PickedMark(); // the picked result, marked as the Git tab's other lists mark theirs
        if (picked) mark.Visibility = Visibility.Visible;
        _foundMarks[r] = mark;
        var row = Pressable(new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(p.Card, 0), Child = new Grid { Children = { mark, grid } } }, () =>
        {
            var at = IndexOf(r);
            if (at >= 0) Pick(at, scroll: false);
            FocusFind();
        });
        row.DoubleTapped += (_, e) => { e.Handled = true; OpenFound(r); };
        AutomationProperties.SetName(row, r.Kind switch
        {
            FindKind.Files => WhereOf(r, folder: false),
            FindKind.Classes or FindKind.Functions or FindKind.Variables => $"{r.Name}, {WhereOf(r, folder: false)} line {r.Line}",
            _ => $"{WhereOf(r, folder: false)} line {r.Line}",
        });
        return row;
    }

    private int IndexOf(FindRow r)
    {
        for (var i = 0; i < _found.Count; i++) if (ReferenceEquals(_found[i], r)) return i;
        return -1;
    }

    /// <summary>A class's C or a function's f: the file badges' look, round.</summary>
    private static Border Letter(string letter, string color) => FileIcons.Badge(letter, color, 14, round: true);

    /// <summary>A name with the typed text in bold where it appears in it.</summary>
    private static void Marked(TextBlock block, string name, string query)
    {
        var at = query.Length > 0 ? name.IndexOf(query, StringComparison.OrdinalIgnoreCase) : -1;
        if (at < 0) { block.Inlines.Add(new Run { Text = name }); return; }
        if (at > 0) block.Inlines.Add(new Run { Text = name[..at] });
        block.Inlines.Add(new Run { Text = name.Substring(at, query.Length), FontWeight = FontWeights.Bold, Foreground = Theme.B(P.AccentText) });
        if (at + query.Length < name.Length) block.Inlines.Add(new Run { Text = name[(at + query.Length)..] });
    }

    /// <summary>A line of code (a text result or a bookmark), mono, cut around its match with the matches in bold.</summary>
    private void LineText(TextBlock block, FindRow r)
    {
        block.FontFamily = SettingsKit.Mono;
        block.FontSize = 12.5;
        block.Foreground = Theme.B(P.Text2);
        var marks = r.Kind == FindKind.Text ? RepoSearch.Marks(r.Text, _find.Text, _findOptions) : [];
        var first = marks.Count > 0 ? marks[0].Start : Math.Max(0, r.Col - 1);
        var (shown, shift) = RepoSearch.Excerpt(r.Text, r.Kind == FindKind.Text ? first : r.Text.Length - r.Text.TrimStart().Length);
        var at = 0;
        foreach (var (start, length) in marks)
        {
            var s = start - shift;
            if (s < at || s >= shown.Length) continue;
            if (s > at) block.Inlines.Add(new Run { Text = shown[at..s] });
            var end = Math.Min(shown.Length, s + length);
            block.Inlines.Add(new Run { Text = shown[s..end], Foreground = Theme.B(P.AccentText), FontWeight = FontWeights.Bold });
            at = end;
        }
        if (at < shown.Length) block.Inlines.Add(new Run { Text = shown[at..] });
    }
}
