using System.Diagnostics;
using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Windows.System;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Git tab's Files: Search in files (its toolbar's magnifier, Ctrl+Shift+F, or a folder's Search in folder). The
/// box takes the filter's place and the results the tree's: grouped by file, each line with its number and the match
/// marked; a click opens the file at the match. Aa matches case, ab whole words, .* a regular expression. It searches
/// as you type (git grep, through tracked and new files) and stops at <see cref="RepoSearch.MaxHits"/>.
/// </summary>
internal sealed partial class GitPage
{
    private bool _finding;
    private readonly TextBox _find = new() { PlaceholderText = "Search", Padding = new Thickness(0, 6, 8, 6) };
    private FrameworkElement _findBox = null!;
    private readonly Grid _findScope = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _findScopeText = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly ItemsRepeater _findList = new() { Layout = new StackLayout { Spacing = 1 } };
    private readonly ScrollViewer _findScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed };
    private readonly TextBlock _findSummary = new() { FontSize = 12, Margin = new Thickness(12, 2, 12, 6), TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _findSkeleton = new() { Spacing = 14, Margin = new Thickness(12, 8, 12, 0), Visibility = Visibility.Collapsed };
    private SearchOptions _findOptions = new();
    private string? _findIn;
    private CancellationTokenSource? _findRun;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _findSoon;
    private IReadOnlyList<SearchHit> _hits = [];
    private readonly HashSet<string> _foldedHits = new(StringComparer.Ordinal);

    /// <summary>A file's head in the results (folds its lines), or one line of it.</summary>
    private sealed record HitFile(string Path, int Count, bool Folded);
    private sealed record HitLine(SearchHit Hit);

    private void FindHead(StackPanel head)
    {
        var p = P;
        _findBox = SearchField(_find, Toggle("Aa", "Match case", o => o with { MatchCase = !o.MatchCase }, o => o.MatchCase),
            Toggle("ab", "Whole word", o => o with { WholeWord = !o.WholeWord }, o => o.WholeWord, underline: true),
            Toggle(".*", "Regex", o => o with { Regex = !o.Regex }, o => o.Regex));
        _findBox.Visibility = Visibility.Collapsed;
        _find.TextChanged += (_, _) => FindSoon();
        _find.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter) { e.Handled = true; _ = FindAsync(); }
            else if (e.Key == VirtualKey.Escape) { e.Handled = true; SetFinding(false); }
            else if (e.Key == VirtualKey.Down && _hits.Count > 0) { e.Handled = true; _ = OpenHitAsync(_hits[0], focus: false); }
        };
        _findScopeText.Foreground = Theme.B(p.Text2);
        var drop = IconButton(new FontIcon { Glyph = "\uE711", FontSize = 10 }, "Whole folder");
        drop.Width = drop.Height = 22;
        drop.CornerRadius = new CornerRadius(11);
        drop.Click += (_, _) => { _findIn = null; ShowScope(); _ = FindAsync(); };
        _findScope.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _findScope.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _findScope.Padding = new Thickness(4, 0, 0, 0);
        Grid.SetColumn(drop, 1);
        _findScope.Children.Add(_findScopeText);
        _findScope.Children.Add(drop);
        head.Children.Add(_findBox);
        head.Children.Add(_findScope);
    }

    private void FindBody(Grid body)
    {
        _findSummary.Foreground = Theme.B(P.Text3);
        for (var i = 0; i < 6; i++) _findSkeleton.Children.Add(SkeletonLines(2));
        _findList.ItemTemplate = new RowFactory(HitRow, release: true);
        _findScroll.Content = new StackPanel { Padding = new Thickness(8, 0, 8, 12), Children = { _findSummary, _findSkeleton, _findList } };
        body.Children.Add(_findScroll);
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
        });
        chip.Margin = new Thickness(1, 0, 1, 0);
        chip.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(chip, name);
        return chip;
    }

    /// <summary>Search in files on (the filter and tree give way) or off; <paramref name="scope"/> searches one folder.</summary>
    private void SetFinding(bool on, string? scope = null)
    {
        if (on && scope is not null) _findIn = scope.Length == 0 ? null : scope;
        if (_finding == on)
        {
            if (on) { ShowScope(); FocusFind(); if (scope is not null) _ = FindAsync(); }
            return;
        }
        _finding = on;
        var find = on ? Visibility.Visible : Visibility.Collapsed;
        var tree = on ? Visibility.Collapsed : Visibility.Visible;
        _findBox.Visibility = _findScroll.Visibility = find;
        _dirFilterBox.Visibility = _dirScroll.Visibility = tree;
        ShowScope();
        if (_findToggle.Content is FontIcon icon) icon.Foreground = Theme.B(on ? P.AccentText : P.Text2);
        if (on)
        {
            FocusFind();
            if (_find.Text.Trim().Length > 0) _ = FindAsync();
        }
        else
        {
            _findRun?.Cancel();
            FocusTree();
        }
    }

    private void FocusFind()
    {
        _find.Focus(FocusState.Programmatic);
        _find.SelectAll();
    }

    private void ShowScope()
    {
        _findScope.Visibility = _finding && _findIn is not null ? Visibility.Visible : Visibility.Collapsed;
        _findScopeText.Text = "In " + _findIn;
    }

    /// <summary>Another repo: its results aren't these.</summary>
    private void ResetFind()
    {
        _findRun?.Cancel();
        _hits = [];
        _findIn = null;
        _foldedHits.Clear();
        _findList.ItemsSource = null;
        _findSummary.Text = "";
        if (_finding) SetFinding(false);
    }

    /// <summary>Searches a moment after typing stops.</summary>
    private void FindSoon()
    {
        if (_findSoon is null)
        {
            _findSoon = _root.DispatcherQueue.CreateTimer();
            _findSoon.Interval = TimeSpan.FromMilliseconds(300);
            _findSoon.IsRepeating = false;
            _findSoon.Tick += (_, _) => _ = FindAsync();
        }
        _findSoon.Stop();
        _findSoon.Start();
    }

    private async Task FindAsync()
    {
        _findSoon?.Stop();
        _findRun?.Cancel();
        var query = _find.Text;
        if (query.Trim().Length == 0 || _repo.Length == 0)
        {
            _hits = [];
            _findList.ItemsSource = null;
            _findSummary.Text = "";
            _findSkeleton.Visibility = Visibility.Collapsed;
            return;
        }
        var run = _findRun = new CancellationTokenSource();
        var (repo, options, folder) = (_repo, _findOptions, _findIn);
        if (_hits.Count == 0) _findSkeleton.Visibility = Visibility.Visible;
        try
        {
            var watch = Stopwatch.StartNew();
            var result = await Task.Run(() => _git.SearchAsync(repo, query, options, folder, run.Token), run.Token);
            if (run.IsCancellationRequested || repo != _repo) return;
            _findSkeleton.Visibility = Visibility.Collapsed;
            _hits = result.Hits;
            var files = _hits.Select(h => h.Path).Distinct().Count();
            _findSummary.Text = _hits.Count == 0 ? "No results."
                : $"{_hits.Count}{(result.More ? "+" : "")} result{(_hits.Count == 1 ? "" : "s")} in {files} file{(files == 1 ? "" : "s")}"
                  + (result.More ? $" · the first {RepoSearch.MaxHits}" : "");
            ShowHits();
            Log.Write($"timing: git search in {Name(repo)}: {_hits.Count} hits in {watch.ElapsedMilliseconds} ms");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (run.IsCancellationRequested) return;
            _findSkeleton.Visibility = Visibility.Collapsed;
            _hits = [];
            _findList.ItemsSource = null;
            _findSummary.Text = "";
            Toast(_root, options.Regex ? "Not a regular expression git takes: " + First(ex.Message) : "Couldn't search: " + First(ex.Message), error: true);
        }
    }

    /// <summary>The results as rows: each file's head, then its lines unless folded (only the rows on screen are built).</summary>
    private void ShowHits()
    {
        var rows = new List<object>();
        foreach (var group in _hits.GroupBy(h => h.Path))
        {
            var folded = _foldedHits.Contains(group.Key);
            rows.Add(new HitFile(group.Key, group.Count(), folded));
            if (!folded) rows.AddRange(group.Select(h => new HitLine(h)));
        }
        _findList.ItemsSource = rows;
    }

    private UIElement HitRow(object item)
    {
        var p = P;
        if (item is HitFile f)
        {
            var line = new Grid { ColumnSpacing = 6, Padding = new Thickness(6, 5, 8, 5) };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var chevron = new FontIcon { Glyph = f.Folded ? "\uE76C" : "\uE70D", FontSize = 10, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
            var icon = new FontIcon { Glyph = FileGlyph(f.Path), FontSize = 13, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center };
            var words = new TextBlock { FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            words.Inlines.Add(new Run { Text = RepoFileOps.NameOf(f.Path), Foreground = Theme.B(p.Text1), FontWeight = FontWeights.SemiBold });
            if (RepoFileOps.Parent(f.Path) is { Length: > 0 } dir) words.Inlines.Add(new Run { Text = "  " + dir, Foreground = Theme.B(p.Text3), FontSize = 11.5 });
            var count = new Border
            {
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(7, 1, 7, 1),
                Background = Theme.Soft(p.Text3),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = f.Count.ToString(), FontSize = 11, Foreground = Theme.B(p.Text2) },
            };
            Grid.SetColumn(icon, 1);
            Grid.SetColumn(words, 2);
            Grid.SetColumn(count, 3);
            line.Children.Add(chevron);
            line.Children.Add(icon);
            line.Children.Add(words);
            line.Children.Add(count);
            var row = Pressable(new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(p.Card, 0), Child = line }, () =>
            {
                if (!_foldedHits.Remove(f.Path)) _foldedHits.Add(f.Path);
                ShowHits();
            });
            AutomationProperties.SetName(row, f.Path);
            row.RightTapped += (_, e) =>
            {
                e.Handled = true;
                var menu = new MenuFlyout();
                menu.Items.Add(MenuItem("Open", "\uE8E5", () => _ = OpenTabAsync(f.Path, focus: true)));
                menu.Items.Add(MenuItem("Locate", "\uE81D", () => Locate(f.Path, focus: true)));
                menu.Items.Add(MenuItem("Copy path", "\uE71B", () => CopyText(FullOf(f.Path))));
                menu.Items.Add(new MenuFlyoutSeparator());
                menu.Items.Add(MenuItem("Fold all", "\uE73F", () => { _foldedHits.UnionWith(_hits.Select(h => h.Path)); ShowHits(); }));
                menu.Items.Add(MenuItem("Open all", "\uE740", () => { _foldedHits.Clear(); ShowHits(); }));
                menu.ShowAt(row, e.GetPosition(row));
            };
            return row;
        }
        if (item is not HitLine { Hit: var h }) return new Border();
        var text = new TextBlock { FontSize = 12.5, FontFamily = SettingsKit.Mono, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.B(p.Text2) };
        var marks = RepoSearch.Marks(h.Text, _find.Text, _findOptions);
        var first = marks.Count > 0 ? marks[0].Start : Math.Max(0, h.Column - 1);
        var (shown, shift) = RepoSearch.Excerpt(h.Text, first);
        var at = 0;
        foreach (var (start, length) in marks)
        {
            var s = start - shift;
            if (s < at || s >= shown.Length) continue;
            if (s > at) text.Inlines.Add(new Run { Text = shown[at..s] });
            var end = Math.Min(shown.Length, s + length);
            text.Inlines.Add(new Run { Text = shown[s..end], Foreground = Theme.B(p.AccentText), FontWeight = FontWeights.Bold });
            at = end;
        }
        if (at < shown.Length) text.Inlines.Add(new Run { Text = shown[at..] });
        var number = new TextBlock { Text = h.Line.ToString(), FontSize = 11.5, FontFamily = SettingsKit.Mono, Foreground = Theme.B(p.Text3), MinWidth = 30, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var grid = new Grid { ColumnSpacing = 10, Padding = new Thickness(22, 4, 8, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(text, 1);
        grid.Children.Add(number);
        grid.Children.Add(text);
        var hitRow = Pressable(new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(p.Card, 0), Child = grid }, () => _ = OpenHitAsync(h, focus: true));
        AutomationProperties.SetName(hitRow, $"{h.Path} line {h.Line}");
        return hitRow;
    }

    private async Task OpenHitAsync(SearchHit h, bool focus)
    {
        var marks = RepoSearch.Marks(h.Text, _find.Text, _findOptions);
        // git counts columns in bytes; the marks are in characters, so they place the match when they found it.
        var (col, len) = marks.Count > 0 ? (marks[0].Start + 1, marks[0].Length) : (Math.Max(1, h.Column), 0);
        await OpenTabAsync(h.Path, focus, (h.Line, col, len));
    }
}
