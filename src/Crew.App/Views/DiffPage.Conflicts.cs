using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// PR mode, a pull request GitHub won't merge for conflicts: which files conflict with the base branch, worked out
/// locally (git merge-tree, read only). They head the file list and the header's chip lists them; one opens on its
/// conflicts, the base branch's lines beside the pull request's (everything else is the same on both sides), and above
/// each conflict the lines when the branch left the base branch, so it shows which side did what.
/// </summary>
public sealed partial class DiffPage
{
    private IReadOnlyList<ConflictFile> _conflicts = [];
    private bool _conflictsLoaded;
    private ConflictFile? _shownConflict;
    private readonly Dictionary<ConflictFile, Border> _conflictRows = [];

    /// <summary>The header's "Conflicts with dev": its text, once the files are known ("4 conflicts with dev").</summary>
    private TextBlock? _conflictText;

    private sealed record ConflictHead(int Files, int Spots, string Base);
    private sealed record ConflictItem(ConflictFile File);

    private static bool Conflicting(PrDetails pr) => pr.Mergeable == "CONFLICTING";

    /// <summary>Reads the conflicts in the background after the files show (a few git calls; the repo isn't changed).</summary>
    private async Task LoadConflictsAsync(PrDetails pr, DiffRange range, CancellationToken ct)
    {
        _conflicts = [];
        _conflictsLoaded = false;
        if (!Conflicting(pr)) return;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            _conflicts = await Task.Run(() => _host.Diff.ConflictsAsync(pr.Repo, $"refs/remotes/origin/{pr.Pr.Base}", range.Ref, ct), ct);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { Log.Write($"diff {_key}: conflicts: {ex.Message}"); }
        if (ct.IsCancellationRequested) return;
        _conflictsLoaded = true;
        Log.Write($"timing: conflicts of #{pr.Pr.Number}: {_conflicts.Count} file(s) in {watch.ElapsedMilliseconds} ms");
        ShowConflictCount();
        if (_conflicts.Count > 0) ShowFileItems();
    }

    private string ConflictBase => _pr?.Pr.Base ?? "the base";

    private void ShowConflictCount()
    {
        if (_conflictText is null || !_conflictsLoaded || _conflicts.Count == 0) return;
        _conflictText.Text = $"{_conflicts.Count} conflict{(_conflicts.Count == 1 ? "" : "s")} with {ConflictBase}";
    }

    /// <summary>The conflicts group, above the changed files.</summary>
    private void AddConflictItems(List<object> items)
    {
        if (_conflicts.Count == 0) return;
        items.Add(new ConflictHead(_conflicts.Count, _conflicts.Sum(c => c.Spots), ConflictBase));
        foreach (var c in _conflicts) items.Add(new ConflictItem(c));
    }

    private static UIElement ConflictHeadRow(ConflictHead h)
    {
        var p = Theme.Current;
        var grid = new Grid { Margin = new Thickness(6, 4, 8, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock { Text = $"CONFLICTS WITH {h.Base.ToUpperInvariant()}", FontSize = 11, FontWeight = FontWeights.Bold, CharacterSpacing = 60, Foreground = Theme.B(Theme.TextOn(p.Critical)) };
        var count = new TextBlock { Text = $"{h.Files} file{(h.Files == 1 ? "" : "s")}", FontSize = 11, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(count, 1);
        grid.Children.Add(title);
        grid.Children.Add(count);
        return grid;
    }

    /// <summary>A conflicting file: warning, name over its folder, and how many places conflict; a click opens it.</summary>
    private Border ConflictRow(ConflictFile c)
    {
        var p = Theme.Current;
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new FontIcon { Glyph = "\uE7BA", FontSize = 12, Foreground = Theme.B(Theme.TextOn(p.Critical)), VerticalAlignment = VerticalAlignment.Center };
        var names = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = c.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = c.Folder, FontSize = 11, Foreground = Theme.B(p.Text3), TextTrimming = TextTrimming.CharacterEllipsis },
            },
        };
        var spots = new Border
        {
            Background = Theme.Soft(p.Critical),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(7, 1, 7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = c.Spots > 0 ? c.Spots.ToString() : "!", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(Theme.TextOn(p.Critical)) },
        };
        Grid.SetColumn(names, 1);
        Grid.SetColumn(spots, 2);
        grid.Children.Add(icon);
        grid.Children.Add(names);
        grid.Children.Add(spots);
        var row = new Border
        {
            Padding = new Thickness(6, 5, 8, 5),
            CornerRadius = new CornerRadius(6),
            Background = c == _shownConflict ? Theme.Soft(p.Accent) : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Child = grid,
        };
        row.Tapped += (_, _) => OpenConflict(c);
        _conflictRows[c] = row;
        return row;
    }

    /// <summary>Shows a conflicting file: the base branch's lines on the left, the pull request's on the right.</summary>
    private void OpenConflict(ConflictFile c)
    {
        using var _ = UiWatch.Doing($"diff conflict {c.Name}");
        _current = null;
        _shownFile = null;
        _shownConflict = c;
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var row in _fileRows.Values) row.Selected = false;
        foreach (var (file, row) in _conflictRows) row.Background = file == c ? Brush("CardBackgroundFillColorSecondaryBrush") : clear;
        SetToolbar(ConflictToolbar(c));
        _shownChange = (-1, c.Spots);
        UpdatePosition();
        if (c.Spots == 0)
        {
            ShowMessage($"{c.Name} conflicts without lines to show: deleted on one side, renamed on both, or a binary file.");
            return;
        }
        var head = _pr?.Pr.Head ?? "this branch";
        _monaco.Show(c.Path, $"{ConflictBase} · now", $"{head} · this pull request", c.Ours, c.Theirs, false, [], conflict: ConflictView(c));
        HideMessage();
    }

    /// <summary>
    /// What the diff page shows above each conflict: the lines when the branch left the base branch, and what each side
    /// did to them (its new lines, the ones it took out). Null when git gave no ancestor's lines.
    /// </summary>
    private object? ConflictView(ConflictFile c)
    {
        var changes = c.Changes();
        if (changes.Count == 0) return null;
        static object Side(ConflictSide s) => new { line = s.Line, added = s.Added, removed = s.Removed };
        return new
        {
            baseName = ConflictBase,
            leftName = ConflictBase,
            rightName = "this pull request",
            ancestor = c.Ancestor,
            spots = changes.Select(x => new { before = x.Spot.Before, left = Side(x.Ours), right = Side(x.Theirs) }).ToList(),
        };
    }

    /// <summary>The conflict's bar: its path and a Conflict chip, ↑ ↓ through its conflicts, and what to do about them.</summary>
    private Grid ConflictToolbar(ConflictFile c)
    {
        var p = Theme.Current;
        var bar = new Grid { Padding = new Thickness(14, 10, 10, 10), ColumnSpacing = 10, RowSpacing = 4, Background = Brush("CardBackgroundFillColorSecondaryBrush") };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var chip = new Border
        {
            Background = Theme.Soft(p.Critical),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 1, 7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = "Conflict", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(Theme.TextOn(p.Critical)) },
        };
        var path = new TextBlock { Text = c.Path, FontFamily = Mono, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        bar.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { chip, path } });
        _position = new TextBlock { FontSize = 12.5, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center };
        var up = IconButton("\uE70E", "Previous conflict (Shift+F7)");
        var down = IconButton("\uE70D", "Next conflict (F7)");
        up.Click += (_, _) => JumpChange(-1);
        down.Click += (_, _) => JumpChange(+1);
        up.IsEnabled = down.IsEnabled = c.Spots > 0;
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _position, up, down } };
        Grid.SetColumn(right, 1);
        bar.Children.Add(right);
        var note = new TextBlock
        {
            Text = $"Both sides changed these lines since the branch left {ConflictBase}. Above each conflict: the lines as they were then, and what each side did to them. Resolve them in the branch (its author, or Open with Claude under Merge's arrow), then GitHub can merge.",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Theme.B(p.Text2),
        };
        Grid.SetRow(note, 1);
        Grid.SetColumnSpan(note, 2);
        bar.Children.Add(note);
        return bar;
    }

    /// <summary>The header's conflicts chip: a click lists the conflicting files; a pick opens one.</summary>
    private FrameworkElement ConflictChip(string glyph, string text, string color)
    {
        _conflictText = new TextBlock { Text = text, FontSize = 12.5, Foreground = Theme.B(color), VerticalAlignment = VerticalAlignment.Center };
        ShowConflictCount();
        var look = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { new FontIcon { Glyph = glyph, FontSize = 13, Foreground = Theme.B(color), VerticalAlignment = VerticalAlignment.Center }, _conflictText },
        };
        var button = Style(new Button { Content = look, Padding = new Thickness(6, 1, 8, 2), MinHeight = 0 }, ButtonKind.Text);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "Show the conflicts");
        button.Click += (_, _) => ShowConflictMenu(button);
        return button;
    }

    private async void ShowConflictMenu(FrameworkElement at)
    {
        if (!_conflictsLoaded) { Toast(_view, "Still finding the conflicts…"); return; }
        if (_conflicts.Count == 0) { Toast(_view, $"No conflicting files found here: GitHub may still be updating. Refresh to check again."); return; }
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft };
        // Auto resolve first (Resume while its branch exists), then the files.
        if (AutoJob() is { } job)
        {
            var settings = _host.Settings;
            var (resume, cli) = await Task.Run(async () => (await HasBranchAsync(job.Repo, job.Branch), Crew.Core.Ai.RelayAgents.First(settings.ChainFor(Crew.Core.Ai.AiJob.Conflict))));
            menu.Items.Add(AutoResolveItem(at, job, resume, cli));
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        foreach (var c in _conflicts)
        {
            var item = new MenuFlyoutItem
            {
                Text = c.Spots > 1 ? $"{c.Name}  ·  {c.Spots} places" : c.Name,
                Icon = new FontIcon { Glyph = "\uE7BA", Foreground = Theme.B(Theme.TextOn(Theme.Current.Critical)) },
            };
            item.Click += (_, _) => OpenConflict(c);
            menu.Items.Add(item);
        }
        menu.ShowAt(at);
    }
}
