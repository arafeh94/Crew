using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The top bar's Commit and Push. Commit's block says how many files have changes (in the changed colour, as the
/// branch's name while something waits to be committed); a click opens the changes, new and deleted files too, each
/// ticked to go in, with a summary and a description: Commit, or Commit &amp; push; a file's right-click has the changes'
/// menu (GitPage.ChangesMenu: Rollback …). The block beside it pulls, or pushes
/// (Push origin when the branch has commits origin doesn't, Publish branch when origin hasn't got it yet), as
/// GitHub Desktop's does. Only a click commits or pushes.
/// </summary>
internal sealed partial class GitPage
{
    private enum SyncKind { None, Pull, Push, Publish }

    private SyncKind _sync;
    private bool _pushing;
    private FontIcon _pullIcon = null!;

    private IReadOnlyList<WorkChange> _changes = [];
    /// <summary>The changed files unticked: left out of the commit (by path).</summary>
    private readonly HashSet<string> _commitOff = new(StringComparer.Ordinal);
    /// <summary>Each changed file's row and tick, built the first time it shows and kept (by the change itself).</summary>
    private readonly Dictionary<WorkChange, (UIElement Row, CheckBox Tick)> _commitRows = [];
    private int _changesRead;
    private Border _commitCell = null!;
    private TextBlock _commitValue = null!;
    /// <summary>The shared panel flyout: WinUI's own caps the width at ~456 and scrolls sideways, which cut the boxes off.</summary>
    private readonly Flyout _commitFlyout = new() { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft, FlyoutPresenterStyle = BranchDropdown.Presenter(640, new Thickness(20, 16, 20, 16)) };
    private readonly TextBlock _commitHead = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _commitCount = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _commitAll = new() { MinWidth = 0, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
    private readonly ItemsRepeater _commitList = new() { Layout = new StackLayout { Spacing = 1 } };
    private readonly TextBlock _commitEmpty = new() { Text = "No changes to commit.", FontSize = 13, Margin = new Thickness(4, 6, 4, 6), Visibility = Visibility.Collapsed };
    private readonly TextBox _commitSummary = new() { PlaceholderText = "Summary" };
    /// <summary>
    /// The summary Crew wrote (<see cref="CommitSummary.Default"/>, the ticked files): while the box still holds it, it
    /// follows the ticks; once something else is typed it's left alone. "" when the box was emptied by Crew.
    /// </summary>
    private string _commitAuto = "";
    private readonly TextBox _commitBody = new() { PlaceholderText = "Description", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 76 };
    private readonly Button _commitButton = CrewButton("\uE73E", "Commit", primary: true);
    private readonly Button _commitPush = CrewButton("\uE898", "Commit & push");
    private readonly Button _commitDiff = CrewButton("\uE8A0", "Diff");

    /// <summary>The Commit block and its panel, built once (the top bar's fourth block).</summary>
    private Border CommitCell()
    {
        var p = P;
        (_commitCell, _, _commitValue, _, _) = TopCell("\uE73E", "Commit", chevron: true, OpenCommit, minWidth: 210);
        Hint(_commitCell, "Commit your changes");
        _commitValue.Text = "No changes";

        _commitHead.Foreground = Theme.B(p.Text1);
        _commitCount.Foreground = Theme.B(p.Text3);
        _commitEmpty.Foreground = Theme.B(p.Text3);
        _commitAll.Click += (_, _) =>
        {
            if (_commitOff.Count == 0) _commitOff.UnionWith(_changes.Select(c => c.Path));
            else _commitOff.Clear();
            foreach (var (c, kept) in _commitRows) kept.Tick.IsChecked = !_commitOff.Contains(c.Path); // in place
            ShowCommitState();
        };
        Hint(_commitAll, "Tick all or none");
        var head = new Grid { ColumnSpacing = 10 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_commitHead, 1);
        Grid.SetColumn(_commitCount, 2);
        head.Children.Add(_commitAll);
        head.Children.Add(_commitHead);
        head.Children.Add(_commitCount);

        _commitList.ItemTemplate = new KeptRowFactory(o => CommitRow((WorkChange)o));
        var list = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4),
            Child = new ScrollViewer
            {
                MaxHeight = 300,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = new StackPanel { Children = { _commitEmpty, _commitList } },
            },
        };

        _commitSummary.TextChanged += (_, _) => ShowCommitState();
        _commitSummary.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            if (Down(VirtualKey.Control)) _ = CommitAsync(push: false);
            else _commitBody.Focus(FocusState.Keyboard); // Enter goes on to the description
        };
        _commitBody.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter || !Down(VirtualKey.Control)) return;
            e.Handled = true;
            _ = CommitAsync(push: false);
        };
        _commitButton.Click += (_, _) => _ = CommitAsync(push: false);
        _commitPush.Click += (_, _) => _ = CommitAsync(push: true);
        Hint(_commitButton, "Commit the ticked files (Ctrl+Enter)");
        Hint(_commitPush, "Commit, then push to origin");
        _commitDiff.Click += (_, _) => OpenWorkView();
        Hint(_commitDiff, "See the changes, file by file");
        var buttons = new Grid { ColumnSpacing = 8 };
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_commitPush, 1);
        Grid.SetColumn(_commitDiff, 2);
        _commitDiff.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Children.Add(_commitButton);
        buttons.Children.Add(_commitPush);
        buttons.Children.Add(_commitDiff);

        _commitFlyout.Content = new StackPanel
        {
            Width = 480,
            Spacing = 10,
            Children = { head, list, _commitSummary, _commitBody, buttons },
        };
        _commitFlyout.Opened += (_, _) =>
        {
            _commitSummary.Focus(FocusState.Programmatic);
            if (_commitSummary.Text == _commitAuto) _commitSummary.SelectAll(); // typing replaces the default
        };
        ShowCommit();
        return _commitCell;
    }

    /// <summary>A changed file's row: its tick, then the shared changed-file row (a click on it flips the tick too). Built once.</summary>
    private UIElement CommitRow(WorkChange c)
    {
        if (_commitRows.TryGetValue(c, out var kept))
        {
            kept.Tick.IsChecked = !_commitOff.Contains(c.Path);
            return kept.Row;
        }
        var tick = new CheckBox { IsChecked = !_commitOff.Contains(c.Path), MinWidth = 0, Padding = new Thickness(0), Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        tick.Click += (_, _) => Tick(c.Path, tick.IsChecked == true);
        var name = c.From is { } from ? $"{from} → {c.Path}" : c.Path;
        var row = new ChangedFileRow(new FileLook(c.Path, c.Status, 0, 0), name, 0, false, () =>
        {
            tick.IsChecked = tick.IsChecked != true;
            Tick(c.Path, tick.IsChecked == true);
        }, tintName: true);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tick, c.Path);
        var grid = new Grid { ColumnSpacing = 2 };
        // The changes' menu (Rollback …), for this file: the panel stays open, and closes for what opens elsewhere.
        grid.RightTapped += (_, e) =>
        {
            e.Handled = true;
            ShowChangeMenu(grid, e.GetPosition(grid), [c.Path], _ => false, leaving: _commitFlyout.Hide);
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(row.Root, 1);
        grid.Children.Add(tick);
        grid.Children.Add(row.Root);
        _commitRows[c] = (grid, tick);
        return grid;
    }

    private void Tick(string path, bool on)
    {
        if (on) _commitOff.Remove(path);
        else _commitOff.Add(path);
        ShowCommitState();
    }

    private void OpenCommit()
    {
        if (_repo.Length == 0) return;
        if (_link is not null) { _ = OpenLinkedCommitAsync(); return; }
        _ = ReadChangesAsync();
        ShowCommitState();
        _commitFlyout.ShowAt(_commitCell);
    }

    /// <summary>Reads the uncommitted changes again (off the UI thread); the block and the open panel change only if they did.</summary>
    private async Task ReadChangesAsync()
    {
        var repo = _repo;
        if (repo.Length == 0) return;
        var read = ++_changesRead;
        try
        {
            var changes = await Task.Run(() => _git.ChangesAsync(repo, CancellationToken.None));
            if (read != _changesRead || repo != _repo) return;
            if (!changes.SequenceEqual(_changes))
            {
                _changes = changes;
                _commitOff.IntersectWith(changes.Select(c => c.Path));
                foreach (var gone in _commitRows.Keys.Except(changes).ToList()) _commitRows.Remove(gone); // only the rows of files that changed are built again
                _commitList.ItemsSource = changes;
            }
            ShowCommit();
            ShowWorkChanges(); // the changes view, when open: a file edited again shows its new diff
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Write($"git: {Name(repo)} changes: {First(ex.Message)}");
        }
    }

    /// <summary>Another repo: its changes aren't these.</summary>
    private void ResetCommit()
    {
        _changesRead++;
        // In a linked project the repository's changes are known already: they show at once, as its files do.
        _changes = _link is null ? [] : _parts.GetValueOrDefault(_repo)?.Files ?? [];
        _commitOff.Clear();
        _commitRows.Clear();
        _commitList.ItemsSource = _changes.Count > 0 ? _changes : null;
        _commitAuto = "";
        _commitSummary.Text = "";
        _commitBody.Text = "";
        MoveWorkPanel();
        if (_commitCell is not null) ShowCommit();
    }

    /// <summary>The block (how many files changed, in the changed colour) and the branch's name, which takes that colour while something waits.</summary>
    private void ShowCommit()
    {
        var n = _changes.Count;
        var changed = ChangedFileRow.StatusColor("M");
        _commitValue.Text = n == 0 ? "No changes" : $"{n} changed file{(n == 1 ? "" : "s")}";
        _commitValue.Foreground = Theme.B(n > 0 ? changed : P.Text3);
        _commitCell.Opacity = n > 0 ? 1 : 0.55;
        if (!_switching) _branchValue.Foreground = Theme.B(n > 0 ? changed : P.Text1);
        Hint(_branchCell, n > 0 ? $"Switch branch · {n} uncommitted change{(n == 1 ? "" : "s")}" : "Switch branch");
        ShowCommitState();
        PartChanged();
        ShowLinkTop();
        ChangesMoved?.Invoke();
    }

    /// <summary>The panel's head, its tick-all box and its buttons, for what's ticked and typed now.</summary>
    private void ShowCommitState()
    {
        var total = _changes.Count;
        var ticked = _changes.Count(c => !_commitOff.Contains(c.Path));
        _commitHead.Text = _current.Length > 0 ? $"Commit to {_current}" : "Commit";
        _commitCount.Text = total == 0 ? "" : ticked == total ? $"{total} file{(total == 1 ? "" : "s")}" : $"{ticked} of {total} files";
        _commitAll.IsChecked = ticked == total && total > 0 ? true : ticked == 0 ? false : null;
        _commitAll.IsEnabled = total > 0;
        _commitEmpty.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_commitSummary.Text == _commitAuto)
        {
            var wrote = CommitSummary.Default([.. _changes.Where(c => !_commitOff.Contains(c.Path))]);
            if (wrote != _commitAuto)
            {
                _commitAuto = wrote; // first: the box's TextChanged comes back here and finds it Crew's
                _commitSummary.Text = wrote;
            }
        }
        var can = ticked > 0 && _commitSummary.Text.Trim().Length > 0 && !_busy;
        _commitButton.IsEnabled = can;
        _commitPush.IsEnabled = can && _current.Length > 0;
    }

    /// <summary>Commits the ticked files with the summary and description; with <paramref name="push"/>, pushes after.</summary>
    private async Task CommitAsync(bool push)
    {
        var summary = _commitSummary.Text.Trim();
        var picked = _changes.Where(c => !_commitOff.Contains(c.Path)).ToList();
        if (summary.Length == 0 || picked.Count == 0 || _busy || _repo.Length == 0) return;
        var body = _commitBody.Text.Trim();
        var message = body.Length > 0 ? summary + "\n\n" + body : summary;
        var (repo, branch) = (_repo, _current);
        _commitFlyout.Hide();
        await RunAsync("", async ct =>
        {
            var hash = await Task.Run(() => _git.CommitAsync(repo, message, picked, ct));
            Log.Write($"git: {Name(repo)} committed {hash} ({picked.Count} files) on {branch}");
            _commitAuto = "";
            _commitSummary.Text = "";
            _commitBody.Text = "";
            _commitOff.Clear();
            if (!push)
            {
                Toast(_root, $"Committed {hash} to {branch}", action: ("Push", () => _ = PushOriginAsync()));
                return;
            }
            await Task.Run(() => _git.PushAsync(repo, ct));
            Toast(_root, $"Committed {hash} and pushed {branch}");
        });
        _ = ReadChangesAsync();
    }

    /// <summary>The pull block's state: Pull origin, Push origin (commits to push), Publish branch (not on origin yet).</summary>
    private void ShowSync(LocalBranch? cur)
    {
        _sync = cur is null ? SyncKind.None
            : cur.Upstream is null || cur.UpstreamGone ? SyncKind.Publish
            : cur.Behind == 0 && cur.Ahead > 0 ? SyncKind.Push
            : SyncKind.Pull;
        _canPull = cur?.Upstream is not null && !cur.UpstreamGone;
        _pullCell.Opacity = _sync == SyncKind.None ? 0.55 : 1;
        Hint(_pullCell, _sync switch
        {
            SyncKind.Push => "Push your commits to origin",
            SyncKind.Publish => "Put this branch on origin",
            SyncKind.Pull => "Pull the new commits from origin",
            _ => "",
        });
        if (_pulling || _pushing) return; // they say their step
        _pullCaption.Text = (_sync switch { SyncKind.Push => "Push origin", SyncKind.Publish => "Publish branch", _ => "Pull origin" }).ToUpperInvariant();
        _pullIcon.Glyph = _sync is SyncKind.Push or SyncKind.Publish ? "\uE898" : "\uE896";
        _pullValue.Text = _sync switch
        {
            SyncKind.None => "No branch",
            SyncKind.Publish => cur!.UpstreamGone ? "Gone from origin" : "Not on origin yet",
            SyncKind.Push => $"↑{cur!.Ahead} to push to {cur.Upstream}",
            _ when cur!.Behind > 0 => $"↓{cur.Behind} new on {cur.Upstream}" + (cur.Ahead > 0 ? $"  ↑{cur.Ahead}" : ""),
            _ => "Up to date",
        };
        _pullValue.Foreground = Theme.B(_sync is SyncKind.Push or SyncKind.Publish || cur?.Behind > 0 ? P.AccentText : _sync == SyncKind.None ? P.Text3 : P.Text1);
    }

    /// <summary>The pull block clicked: pulls, pushes or publishes, as it says.</summary>
    private Task SyncAsync() => _link is not null ? SyncLinkAsync() : _sync switch
    {
        SyncKind.Push or SyncKind.Publish => PushOriginAsync(),
        SyncKind.Pull when _canPull => PullAsync(),
        _ => Task.CompletedTask,
    };

    /// <summary>Pushes the branch (setting its upstream the first time); the block says so while it runs.</summary>
    private async Task PushOriginAsync()
    {
        if (_busy || _repo.Length == 0 || _current.Length == 0) return;
        _pushing = true;
        _pullCaption.Text = "PUSHING ORIGIN";
        _pullValue.Text = "Pushing…";
        _pullValue.Foreground = Theme.B(P.AccentText);
        try { await PushAsync(); }
        finally
        {
            _pushing = false;
            ShowTop();
        }
    }
}
