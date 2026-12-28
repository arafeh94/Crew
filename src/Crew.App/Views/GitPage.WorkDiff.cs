using Crew.App.Services;
using Crew.Core.Ai;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The uncommitted changes, as PyCharm's commit window shows them: the left bar's Changes button (or the Commit panel's
/// Diff) opens a panel at the bottom of Files with the changed files as folders (the shared <see cref="FileTreeView{T}"/>; its top edge drags, the height
/// is kept, ✕ closes it), and a file picked there shows its diff against the last commit over the middle
/// (<see cref="MonacoDiffView"/>, built the first time; ✕ or Esc closes it, as does anything else taking the middle).
/// Both follow the changes while open: a file edited, committed or new. Rows pick several with Ctrl and Shift; a
/// right-click has the changes' menu (GitPage.ChangesMenu: Rollback …), Ctrl+Alt+Z rolls back the picked ones, and the
/// header's ⋯ (or a right-click on it) has Rollback all and Undo rollback. In a linked project each repository has a
/// section with its files: the one the page is on has the page's own tree, the others a light one, and picking a file
/// there moves the page to that repository first (as in Files, GitPage.LinkedLists).
/// </summary>
internal sealed partial class GitPage
{
    private static readonly SavedWidth ChangesHeight = new("git-changes-height.txt");

    // The panel, at the bottom of Files.
    private readonly Grid _workPanel = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _workCount = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly RowDefinition _workRow = new() { Height = new GridLength(0) };
    private ResizeGrip _workGrip = null!;
    private FileTreeView<WorkChange> _workTree = null!;
    /// <summary>The header (title, count, ⋯, ✕): Rollback all asks in it, in place.</summary>
    private readonly Border _workHead = new();
    private readonly ScrollViewer _workList = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalAnchorRatio = double.NaN, IsTabStop = true, UseSystemFocusVisuals = false };
    /// <summary>The rows picked (files and folders, by path), where a Shift+click range starts, and each row's element.</summary>
    private readonly List<string> _workSel = [];
    private string? _workAnchor;

    // The diff, over the middle.
    private readonly Grid _workView = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _workTitle = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _workSides = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _workNote = new() { FontSize = 13, Margin = new Thickness(16), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly Grid _workDiffHost = new();
    private MonacoDiffView? _workDiff;
    private WorkChange? _workPicked;
    private (string Old, string New)? _workShown;
    private int _workRead;

    private bool WorkPanelOpen => _workPanel.Visibility == Visibility.Visible;
    private bool WorkDiffOpen => _workView.Visibility == Visibility.Visible;

    /// <summary>The panel under the Files tree (<paramref name="body"/>: the tree's grid, the tree in its first row).</summary>
    private void WorkPanelIn(Grid body)
    {
        var p = P;
        _workCount.Foreground = Theme.B(p.Text3);
        var title = new TextBlock { Text = "Changes", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), VerticalAlignment = VerticalAlignment.Center };
        var close = ToolButton("\uE711", "Close changes", 10);
        close.Click += (_, _) => CloseWorkPanel();
        var more = ToolButton("\uE712", "More", 12);
        var moreMenu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        moreMenu.Opening += (_, _) => FillWorkMenu(moreMenu);
        more.Flyout = moreMenu;
        var head = new Grid { ColumnSpacing = 8, Padding = new Thickness(12, 8, 8, 4) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_workCount, 1);
        Grid.SetColumn(more, 2);
        Grid.SetColumn(close, 3);
        head.Children.Add(title);
        head.Children.Add(_workCount);
        head.Children.Add(more);
        head.Children.Add(close);
        _workHead.Child = head;
        _workHead.Background = Theme.B(p.Card, 0); // takes right-clicks over its empty part too
        _workHead.RightTapped += (_, e) =>
        {
            if (_workHead.Child != head) return; // asking Rollback all
            e.Handled = true;
            var menu = new MenuFlyout();
            FillWorkMenu(menu);
            menu.ShowAt(_workHead, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = e.GetPosition(_workHead) });
        };

        _workTree = new FileTreeView<WorkChange>(c => new FileLook(c.Path, c.Untracked ? "A" : c.Status, 0, 0), ClickWorkFile)
        {
            FolderClick = ClickWorkFolder,
            // The right-click is the list's, once for all rows (hooked on each row, it slowed building them).
            RowRightTapped = (row, path, _, at) =>
            {
                if (!_workSel.Contains(path)) { WorkPick([path]); _workAnchor = path; }
                ShowChangeMenu(row, at, [.. _workSel], IsWorkFolder);
            },
        };
        _workHome.Child = _workTree.Root;
        _workIn = _workHome;
        _workList.Content = new StackPanel { Padding = new Thickness(8, 0, 8, 8), Children = { _workHome, _workParts } };
        _workList.PreviewKeyDown += (_, e) =>
        {
            // Ctrl+Alt+Z: PyCharm's Rollback, for the picked rows (asked at the last one).
            if (e.Key != VirtualKey.Z || !Down(VirtualKey.Control) || !Down(VirtualKey.Menu) || _workSel.Count == 0) return;
            e.Handled = true;
            _ = RollbackAsync([.. _workSel], _workTree.ElementOf(_workSel[^1]) ?? (FrameworkElement)_workList);
        };
        _workPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _workPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_workList, 1);
        _workPanel.Children.Add(_workHead);
        _workPanel.Children.Add(_workList);
        _workPanel.BorderBrush = Theme.B(p.Border);
        _workPanel.BorderThickness = new Thickness(0, 1, 0, 0);

        var treeRow = new RowDefinition { Height = new GridLength(1, GridUnitType.Star) };
        body.RowDefinitions.Add(treeRow);
        body.RowDefinitions.Add(_workRow);
        Grid.SetRow(_workPanel, 1);
        body.Children.Add(_workPanel);
        _workGrip = ResizeGrip.BottomRow(body, _workRow, 1, treeRow, ChangesHeight, 90, 120, "Resize changes");
        _workGrip.Visibility = Visibility.Collapsed;
    }

    /// <summary>The header's ⋯ and right-click: Rollback all (asked in the header), and Undo rollback while there's one to undo.</summary>
    private void FillWorkMenu(MenuFlyout menu)
    {
        menu.Items.Clear();
        menu.Items.Add(Danger(MenuItem(_link is null ? "Rollback all" : "Rollback all in " + Name(_repo), "\uE777", () => _ = RollbackAllAsync(), enabled: _changes.Count > 0)));
        if (LastRollback() is { } last)
            menu.Items.Add(MenuItem(last.Files.Count == 1 ? "Undo rollback" : $"Undo rollback ({last.Files.Count} files)", "\uE7A7", () => _ = UndoRollbackAsync(last)));
    }

    /// <summary>A row as it's built: its right-click menu acts on the picked rows (this one picked first if it wasn't).</summary>
    private bool IsWorkFolder(string path) => _workTree.FolderPaths().Contains(path);

    /// <summary>A file clicked: Ctrl adds it to the picked ones (or takes it out), Shift picks the range; else its diff shows.</summary>
    private void ClickWorkFile(WorkChange c)
    {
        _workList.Focus(FocusState.Pointer);
        if (Down(VirtualKey.Control)) { WorkToggle(c.Path); return; }
        if (Down(VirtualKey.Shift)) { WorkRange(c.Path); return; }
        _workAnchor = c.Path;
        _ = ShowWorkFileAsync(c);
    }

    /// <summary>A folder clicked: Ctrl or Shift pick it (true: not folded); a plain click folds it as usual.</summary>
    private bool ClickWorkFolder(string path)
    {
        _workList.Focus(FocusState.Pointer);
        if (Down(VirtualKey.Control)) { WorkToggle(path); return true; }
        if (Down(VirtualKey.Shift)) { WorkRange(path); return true; }
        return false;
    }

    private void WorkPick(IEnumerable<string> paths)
    {
        _workSel.Clear();
        _workSel.AddRange(paths);
        _workTree.Select(_workSel);
    }

    private void WorkToggle(string path)
    {
        if (!_workSel.Remove(path)) _workSel.Add(path);
        _workAnchor = path;
        _workTree.Select(_workSel);
    }

    private void WorkRange(string path)
    {
        var order = _workTree.Order.Select(o => o.Path).ToList();
        var from = _workAnchor is { } a ? order.IndexOf(a) : -1;
        var to = order.IndexOf(path);
        if (from < 0 || to < 0) { WorkPick([path]); _workAnchor = path; return; }
        WorkPick(order.GetRange(Math.Min(from, to), Math.Abs(to - from) + 1));
    }

    /// <summary>The diff's place over the middle (built once, hidden until a changed file is picked).</summary>
    private void WorkViewIn(Grid middle)
    {
        var p = P;
        _workView.Background = Theme.B(p.Page);
        _workTitle.Foreground = Theme.B(p.Text1);
        _workSides.Foreground = Theme.B(p.Text3);
        _workNote.Foreground = Theme.B(p.Text3);
        var close = ToolButton("\uE711", "Close (Esc)", 11);
        close.Click += (_, _) => CloseWorkDiff();
        var head = new Grid { ColumnSpacing = 10, Padding = new Thickness(20, 10, 12, 8) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_workSides, 1);
        Grid.SetColumn(close, 2);
        head.Children.Add(_workTitle);
        head.Children.Add(_workSides);
        head.Children.Add(close);

        _workDiffHost.Children.Add(_workNote);
        var diffHost = new Grid { Margin = new Thickness(12, 0, 12, 12), CornerRadius = new CornerRadius(8), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(1), Children = { _workDiffHost } };
        _workView.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _workView.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(diffHost, 1);
        _workView.Children.Add(head);
        _workView.Children.Add(diffHost);
        _workView.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Escape) return;
            e.Handled = true;
            CloseWorkDiff();
        };
        Grid.SetRowSpan(_workView, 3);
        middle.Children.Add(_workView);
    }

    /// <summary>The Commit panel's Diff: Files shows, with the changes panel under its tree and the first file's diff.</summary>
    private void OpenWorkView()
    {
        _commitFlyout.Hide();
        if (_changes.Count == 0) { Toast(_root, "No changes to show"); return; }
        ShowWorkPanel();
    }

    /// <summary>How many files have uncommitted changes, in every repository of a linked project; and whether the panel with them is on the page now.</summary>
    internal int ChangedFiles => _link is null ? _changes.Count : _link.Repos.Sum(r => ChangesOf(r).Count);
    internal bool ChangesShown => WorkPanelOpen && FilesShown && _leftPanel.Visibility == Visibility.Visible && _leftRoot.Visibility == Visibility.Visible;
    /// <summary>One of the two may be another now.</summary>
    internal event Action? ChangesMoved;

    private IReadOnlyList<WorkChange> ChangesOf(string repo) => repo == _repo ? _changes : _parts.GetValueOrDefault(repo)?.Files ?? [];

    /// <summary>The left bar's button: the panel opens, or closes when it is on screen.</summary>
    internal void ShowChanges(bool on)
    {
        if (!on) CloseWorkPanel();
        else if (_repo.Length > 0) ShowWorkPanel();
    }

    private void ShowWorkPanel()
    {
        if (_aiWide) WidenAssistant(false);
        if (_prShown is not null) ClosePrView();
        if (_leftPanel.Visibility != Visibility.Visible) FoldBranches(false);
        if (_tabs.Selected != FilesTab)
        {
            _tabs.Select(FilesTab);
            ShowLeft();
            PlaceChanged();
        }
        _workPanel.Visibility = _workGrip.Visibility = Visibility.Visible;
        _workRow.Height = ResizeGrip.Size(ChangesHeight, new GridLength(240));
        ShowWorkChanges();
        if (!ShowWorkFirst()) _ = ReadFirstAsync();
        ChangesMoved?.Invoke();

        // The page just opened: its changes aren't read yet.
        async Task ReadFirstAsync()
        {
            await ReadChangesAsync();
            if (WorkPanelOpen && !WorkDiffOpen) ShowWorkFirst();
        }
    }

    /// <summary>The diff picked last, or the first one; false when there are no changes.</summary>
    private bool ShowWorkFirst()
    {
        if (_changes.Count == 0) return false;
        _ = ShowWorkFileAsync(_workPicked is { } was ? _changes.FirstOrDefault(c => c.Path == was.Path) ?? _changes[0] : _changes[0]);
        return true;
    }

    /// <summary>The page is on another repository: in a linked project the panel stays, with that one's files as the page's own.</summary>
    private void MoveWorkPanel()
    {
        if (_link is null || !WorkPanelOpen) { CloseWorkPanel(); return; }
        CloseWorkDiff();
        (_workPicked, _workAnchor) = (null, null);
        _workSel.Clear();
        ShowWorkChanges();
    }

    /// <summary>The panel's ✕ (and another project): the panel and its diff close.</summary>
    private void CloseWorkPanel()
    {
        CloseWorkDiff();
        if (!WorkPanelOpen) return;
        _workPanel.Visibility = _workGrip.Visibility = Visibility.Collapsed;
        _workRow.Height = new GridLength(0);
        _workPicked = null;
        ChangesMoved?.Invoke();
    }

    /// <summary>The middle goes back to what it showed (the panel stays, its pick cleared).</summary>
    private void CloseWorkDiff()
    {
        if (!WorkDiffOpen) return;
        _workView.Visibility = Visibility.Collapsed;
        _workShown = null;
        _workRead++;
        WorkPick([]);
    }

    /// <summary>The changes were read again (or the panel opened): the tree takes them, and the diff on screen too.</summary>
    private void ShowWorkChanges()
    {
        if (!WorkPanelOpen) return;
        _workCount.Text = ChangedFiles switch { 0 => "No changes", 1 => "1 file", var n => $"{n} files" };
        ShowWorkParts();
        _workTree.Show(_changes);
        // The picks still there stay picked (Show clears them): a file rolled back or committed leaves them.
        _workSel.RemoveAll(s => !_changes.Any(c => RepoFileOps.Within(c.Path, s)));
        _workTree.Select(_workSel);
        if (_changes.Count == 0) { CloseWorkDiff(); return; } // all committed: the panel says so by its count
        if (WorkDiffOpen && _workPicked is { } was)
        {
            if (_changes.FirstOrDefault(c => c.Path == was.Path) is { } now) _ = ShowWorkFileAsync(now, pick: false);
            else CloseWorkDiff(); // committed, rolled back or undone
        }
    }

    // ---- A linked project's repositories -------------------------------------------------------------------------------

    private static readonly HashSet<string> FoldedChanges = new(StringComparer.OrdinalIgnoreCase);
    private readonly Border _workHome = new();
    private readonly StackPanel _workParts = new() { Visibility = Visibility.Collapsed };
    private readonly Dictionary<string, WorkPart> _workPartOf = new(StringComparer.OrdinalIgnoreCase);
    private string _workPartsBuilt = "";
    /// <summary>Where the page's own tree is now: alone, or in its repository's section.</summary>
    private Border _workIn = null!;

    /// <summary>A repository's section: its line (built once, changed in place) and its files.</summary>
    private sealed class WorkPart
    {
        public required string Repo { get; init; }
        public required FileTreeView<WorkChange> Tree { get; init; }
        public FontIcon Fold { get; } = new() { FontSize = 10, Width = 12, VerticalAlignment = VerticalAlignment.Center };
        public TextBlock Count { get; } = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        public Border Body { get; } = new() { Margin = new Thickness(18, 0, 0, 4) };
    }

    private void ShowWorkParts()
    {
        var key = _link is { } l ? l.Id + "|" + string.Join("|", l.Repos) : "";
        if (key != _workPartsBuilt)
        {
            WorkTreeTo(_workHome);
            _workPartsBuilt = key;
            _workPartOf.Clear();
            _workParts.Children.Clear();
            foreach (var repo in _link?.Repos ?? [])
            {
                var part = _workPartOf[repo] = BuildWorkPart(repo, out var line);
                _workParts.Children.Add(line);
                _workParts.Children.Add(part.Body);
            }
            _workParts.Visibility = _link is null ? Visibility.Collapsed : Visibility.Visible;
        }
        if (!_workPartOf.TryGetValue(_repo, out var own)) { WorkTreeTo(_workHome); return; }
        WorkTreeTo(own.Body);
        foreach (var part in _workPartOf.Values)
        {
            var files = ChangesOf(part.Repo);
            var open = files.Count > 0 && !FoldedChanges.Contains(part.Repo);
            part.Count.Text = files.Count == 0 ? "No changes" : files.Count.ToString();
            part.Fold.Glyph = open ? "\uE70D" : "\uE76C";
            part.Fold.Opacity = files.Count == 0 ? 0 : 1; // nothing to open
            part.Body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            if (part == own) continue;
            part.Tree.Show(files);
            if (part.Body.Child is null) part.Body.Child = part.Tree.Root;
        }
    }

    private void WorkTreeTo(Border to)
    {
        if (_workIn == to) return;
        _workIn.Child = null;
        to.Child = null; // its light tree
        to.Child = _workTree.Root;
        _workIn = to;
    }

    private WorkPart BuildWorkPart(string repo, out Border line)
    {
        var p = P;
        // By its path: the page's changes are read again on the way there.
        void Go(string path, Action<WorkChange> then) => _ = InPartAsync(repo, () => { if (_changes.FirstOrDefault(c => c.Path == path) is { } c) then(c); });
        FileTreeView<WorkChange> tree = null!;
        tree = new FileTreeView<WorkChange>(c => new FileLook(c.Path, c.Untracked ? "A" : c.Status, 0, 0), c => Go(c.Path, ClickWorkFile))
        {
            RowRightTapped = (_, path, _, at) => _ = InPartAsync(repo, () =>
            {
                WorkPick([path]);
                _workAnchor = path;
                _root.DispatcherQueue.TryEnqueue(() => { if (repo == _repo) ShowChangeMenu(_workTree.ElementOf(path) ?? _workList, at, [path], IsWorkFolder); });
            }),
        };
        var part = new WorkPart { Repo = repo, Tree = tree };
        part.Fold.Foreground = part.Count.Foreground = Theme.B(p.Text3);
        var grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(6, 6, 8, 6) };
        foreach (var w in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        var name = new TextBlock { Text = Name(repo), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var at = 0;
        foreach (var e in new FrameworkElement[] { part.Fold, BranchDropdown.Chip(MarkOf(repo)), name, part.Count })
        {
            Grid.SetColumn(e, at++);
            grid.Children.Add(e);
        }
        var row = line = Pressable(new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(p.Card, 0), Child = grid }, () =>
        {
            if (!FoldedChanges.Remove(repo)) FoldedChanges.Add(repo);
            ShowWorkParts();
        });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, "Changes in " + Name(repo));
        row.RightTapped += (_, e) =>
        {
            e.Handled = true;
            var where = e.GetPosition(row);
            _ = InPartAsync(repo, () =>
            {
                var menu = new MenuFlyout();
                FillWorkMenu(menu);
                menu.ShowAt(row, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = where });
            });
        };
        return part;
    }

    /// <summary>
    /// A changed file's diff: the last commit's (its old name's, when renamed) beside the folder's. <paramref name="pick"/>:
    /// it becomes the one picked row (a click); false keeps the picks as they are (the changes read again).
    /// </summary>
    private async Task ShowWorkFileAsync(WorkChange c, bool pick = true)
    {
        var repo = _repo;
        var read = ++_workRead;
        if (_workPicked?.Path != c.Path) _workShown = null;
        _workPicked = c;
        if (pick) WorkPick([c.Path]);
        _workTitle.Text = RepoFileOps.NameOf(c.Path);
        _workSides.Text = (c.From is { } from && from != c.Path ? from + " → " : "") + RepoFileOps.Parent(c.Path) + "   ·   last commit ↔ working copy";
        Hint(_workSides, c.Path);
        _workView.Visibility = Visibility.Visible;
        try
        {
            var (old, now) = await Task.Run(async () =>
            {
                var before = c.Untracked || c.Status == "A" ? null : await _git.AtHeadAsync(repo, c.From ?? c.Path, CancellationToken.None);
                var after = c.Status == "D" ? new FileText("", null, null, false, 0) : RepoFiles.Read(RepoFileOps.Full(repo, c.Path));
                return (before, after);
            });
            if (read != _workRead || repo != _repo || !WorkDiffOpen) return;
            if (c.Status != "D" && now.Text is null)
            {
                ShowWorkNote(now.Note ?? "This file can't be compared.");
                return;
            }
            var sides = (old ?? "", now.Text ?? "");
            if (_workShown == sides) return; // the same as on screen: left as it is (its scroll too)
            _workShown = sides;
            var diff = WorkDiff();
            _workNote.Visibility = Visibility.Collapsed;
            diff.Root.Visibility = Visibility.Visible;
            diff.Place = left => Task.FromResult<CodePlace?>(left ? new CodePlace(repo, "HEAD", "the last commit", _ => false) : new CodePlace(repo, "", "the folder", _ => false));
            diff.Show(c.Path, "Last commit", "Working copy", sides.Item1, sides.Item2, false, []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or GitException)
        {
            if (read == _workRead) ShowWorkNote("Couldn't read the changes: " + First(ex.Message));
        }
    }

    /// <summary>A file an agent of Ask AI changed, over the middle: as it was when it began, beside what it made of it.</summary>
    private async Task ShowAgentFileAsync(string repo, string who, AgentChanges changes, AgentFile file)
    {
        if (_aiWide) WidenAssistant(false);
        if (_prShown is not null) ClosePrView();
        var read = ++_workRead;
        (_workPicked, _workShown) = (null, null);
        WorkPick([]);
        _workTitle.Text = RepoFileOps.NameOf(file.Path);
        _workSides.Text = $"{who}'s changes" + (file.Added is > 0 ? $"   +{file.Added}" : "") + (file.Removed is > 0 ? $"   \u2212{file.Removed}" : "");
        Hint(_workSides, file.Path);
        _workView.Visibility = Visibility.Visible;
        if (file.Added is null) { ShowWorkNote("This file can't be compared."); return; }
        async Task<string> Side(string tree) => await new ProcessGitRunner().RunAsync(changes.Root, ["show", $"{tree}:{file.Path}"], CancellationToken.None);
        try
        {
            var (old, now) = await Task.Run(async () => (file.Status == "A" ? "" : await Side(changes.Before), file.Status == "D" ? "" : await Side(changes.After)));
            if (read != _workRead || !WorkDiffOpen) return;
            var diff = WorkDiff();
            _workNote.Visibility = Visibility.Collapsed;
            diff.Root.Visibility = Visibility.Visible;
            diff.Place = _ => Task.FromResult<CodePlace?>(new CodePlace(repo, "", "the folder", _ => false));
            diff.Show(file.Path, "Before", who, old, now, false, []);
        }
        catch (Exception ex) when (ex is IOException or GitException)
        {
            Log.Error("agent's file", ex);
            if (read == _workRead) ShowWorkNote("This change isn't kept any more.");
        }
    }

    private void ShowWorkNote(string text)
    {
        _workShown = null;
        _workNote.Text = text;
        _workNote.Visibility = Visibility.Visible;
        if (_workDiff is not null) _workDiff.Root.Visibility = Visibility.Collapsed;
    }

    /// <summary>The view's diff, built the first time it shows (a browser of its own). Ctrl+click opens a file in a tab.</summary>
    private MonacoDiffView WorkDiff()
    {
        if (_workDiff is not null) return _workDiff;
        _workDiff = new MonacoDiffView();
        _workDiff.OpenFile += (path, line) =>
        {
            CloseWorkDiff();
            ShowCode(path, line, 1);
        };
        _workDiff.Key += key => { if (key == "newFile") NewFileByKey(); }; // Ctrl+N in the diff: Files' new file
        _workDiffHost.Children.Insert(0, _workDiff.Root);
        return _workDiff;
    }
}
