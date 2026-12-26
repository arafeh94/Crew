using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A linked project's Files and Branches: one list, a folder per repository. The repository the page is on has the
/// page's own tree (or branch rows) in its folder, with everything they do; the others have a light one, and picking
/// something in it moves the page to that repository first. Without a linked project the lists are as they always were.
/// </summary>
internal sealed partial class GitPage
{
    // Files: the page's own tree, in the active repository's folder or alone.
    private readonly StackPanel _dirOwn = new();
    private readonly StackPanel _dirParts = new() { Spacing = 4, Visibility = Visibility.Collapsed };
    // Branches: the same.
    private readonly StackPanel _branchOwn = new();
    private readonly StackPanel _branchParts = new() { Spacing = 4, Visibility = Visibility.Collapsed };
    private Panel _dirHome = null!, _branchHome = null!;

    private readonly Dictionary<string, Part> _partOf = new(StringComparer.OrdinalIgnoreCase);
    private string _partsBuilt = "";
    private Button? _syncBranches;

    /// <summary>What each repository's folder lists, as last read: shown at once when the page moves to it. UI thread only.</summary>
    private static readonly Dictionary<string, RepoFolder> SideFolders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The repositories folded by hand, in each list.</summary>
    private static readonly HashSet<string> FoldedFiles = new(StringComparer.OrdinalIgnoreCase), FoldedBranches = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A repository's two folders (in Files and in Branches), built once and changed in place.</summary>
    private sealed class Part
    {
        public required string Repo { get; init; }
        public required PartHead Files { get; init; }
        public required PartHead Branches { get; init; }
        public Border FilesBody { get; } = new();
        public Border BranchesBody { get; } = new();
        public required FileTreeView<RepoFile> Tree { get; init; }
        public StackPanel Rows { get; } = new() { Spacing = 2 };
        public Dictionary<string, (Border Root, TextBlock Counts, Border Pill)> RowOf { get; } = new(StringComparer.Ordinal);
    }

    private sealed record PartHead(Border Root, FontIcon Chevron, TextBlock Branch, FrameworkElement BranchLine, TextBlock Changes, Microsoft.UI.Xaml.Shapes.Ellipse Dot, TextBlock Run);

    private void ShowParts()
    {
        if (_link is not { } link)
        {
            if (_partsBuilt.Length == 0) return;
            _partsBuilt = "";
            _dirParts.Visibility = _branchParts.Visibility = Visibility.Collapsed;
            Home(_dirOwn, _dirHome);
            Home(_branchOwn, _branchHome);
            _dirParts.Children.Clear();
            _branchParts.Children.Clear();
            _partOf.Clear();
            _dirFilter.PlaceholderText = "Filter files";
            ShowOwnRows();
            return;
        }
        var key = link.Id + "|" + string.Join("|", link.Repos);
        if (key != _partsBuilt)
        {
            Home(_dirOwn, _dirHome);
            Home(_branchOwn, _branchHome);
            _partsBuilt = key;
            _partOf.Clear();
            _dirParts.Children.Clear();
            _branchParts.Children.Clear();
            _syncBranches = SyncBranches();
            _branchParts.Children.Add(_syncBranches);
            foreach (var repo in link.Repos)
            {
                var part = _partOf[repo] = BuildPart(repo);
                _dirParts.Children.Add(part.Files.Root);
                _dirParts.Children.Add(part.FilesBody);
                _branchParts.Children.Add(part.Branches.Root);
                _branchParts.Children.Add(part.BranchesBody);
            }
            _dirParts.Visibility = _branchParts.Visibility = Visibility.Visible;
            _dirFilter.PlaceholderText = $"Filter all {link.Repos.Count} repos";
            ShowOwnRows();
        }
        if (!_partOf.ContainsKey(_repo)) return; // moving to the project: shown once its repository is the page's
        foreach (var part in _partOf.Values)
        {
            var s = _parts.GetValueOrDefault(part.Repo);
            var branch = s is null ? "" : s.Current.Length > 0 ? s.Current : "no branch";
            var (dot, run) = RunLook(part.Repo);
            var changes = part.Repo == _repo && _changes.Count > 0 ? _changes.Count : s?.Changes ?? 0;
            part.Files.Branch.Text = branch;
            part.Files.Changes.Text = changes > 0 ? "\u2022 " + changes : "";
            part.Files.Dot.Visibility = dot is null ? Visibility.Collapsed : Visibility.Visible;
            if (dot is not null) part.Files.Dot.Fill = Theme.B(dot);
            part.Files.Run.Text = run;
            ShowPartFiles(part);
            ShowPartBranches(part);
        }
        _syncBranches!.Visibility = LinkedGit.Describe(Parts(), Letters).Same ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Where the page's own lists are now. Kept here: an element's Parent is null until the page is on screen.</summary>
    private readonly Dictionary<FrameworkElement, object> _homeOf = [];

    /// <summary>Moves the page's own list to where it shows now.</summary>
    private void Home(FrameworkElement own, object to)
    {
        var from = _homeOf.GetValueOrDefault(own) ?? (own == _dirOwn ? _dirHome : _branchHome);
        if (ReferenceEquals(from, to)) return;
        if (from is Panel p) p.Children.Remove(own);
        else if (from is Border b) b.Child = null;
        _homeOf[own] = to;
        if (to is Panel panel) panel.Children.Add(own);
        else if (to is Border border) border.Child = own;
    }

    /// <summary>A repository the page isn't on: its light list in its folder. The page's own leaves only by moving on (<see cref="Home"/>).</summary>
    private void Light(Border body, FrameworkElement list, FrameworkElement own)
    {
        if (ReferenceEquals(_homeOf.GetValueOrDefault(own), body))
            Home(own, own == _dirOwn ? _partOf[_repo].FilesBody : _partOf[_repo].BranchesBody);
        if (!ReferenceEquals(body.Child, list)) body.Child = list;
    }

    private Part BuildPart(string repo)
    {
        FileTreeView<RepoFile> tree = null!;
        tree = new FileTreeView<RepoFile>(f => new FileLook(f.Path, f.Status, 0, 0), f => _ = InPartAsync(repo, () => ClickFile(f))) { TintNames = true };
        tree.Folded += (path, closed) =>
        {
            if (_dirFilter.Text.Trim().Length > 0 || _changedOnly) return;
            var open = LeftAt.For(repo).Open;
            if (closed) open.Remove(path);
            else if (!open.Contains(path)) open.Add(path);
            PlaceChanged();
            // What git ignores is read when it's opened, by the page's own tree.
            if (!closed && SideFolders.GetValueOrDefault(repo)?.IgnoredFolders.Contains(path) == true) _ = OpenRepoLoggedAsync(repo);
        };
        tree.RowRightTapped = (_, path, _, at) => _ = InPartAsync(repo, () =>
        {
            Pick([path]);
            _anchor = path;
            _root.DispatcherQueue.TryEnqueue(() => { if (repo == _repo) ShowMenu(_dirTree.ElementOf(path) ?? _dirScroll, at, path); });
        });
        var part = new Part { Repo = repo, Tree = tree, Files = BuildPartHead(repo, files: true), Branches = BuildPartHead(repo, files: false) };
        return part;
    }

    /// <summary>Moves the page to the repository, then does what was picked there. Its files are on hand, so nothing waits for git.</summary>
    private async Task InPartAsync(string repo, Action then)
    {
        var opening = repo == _repo ? Task.CompletedTask : OpenRepoLoggedAsync(repo);
        if (repo == _repo) then();
        await opening;
    }

    private PartHead BuildPartHead(string repo, bool files)
    {
        var p = P;
        var folded = files ? FoldedFiles : FoldedBranches;
        var chevron = new FontIcon { FontSize = 10, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center, Glyph = "\uE70D" };
        var name = new TextBlock { Text = Name(repo), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis };
        var icon = BranchIcon();
        icon.Width = icon.Height = 14; // drawn at its own size, made smaller by the box around it: a smaller icon is cut
        icon.Foreground = Theme.B(p.Text3);
        var small = new Viewbox { Width = 11, Height = 11, Child = icon, VerticalAlignment = VerticalAlignment.Center };
        var branch = new TextBlock { FontSize = 11.5, Foreground = Theme.B(p.Text3), TextTrimming = TextTrimming.CharacterEllipsis };
        var line = new Grid { ColumnSpacing = 5, Visibility = files ? Visibility.Visible : Visibility.Collapsed };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(branch, 1);
        line.Children.Add(small);
        line.Children.Add(branch);
        // The run's state is on the branch's line, so the repository's name keeps the width.
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var state = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        Grid.SetColumn(state, 2);
        line.Children.Add(state);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, line } };
        var changes = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(ChangedFileRow.StatusColor("M")), VerticalAlignment = VerticalAlignment.Center };
        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        var run = new TextBlock { FontSize = 11.5, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
        var end = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (files)
        {
            state.Children.Add(dot);
            state.Children.Add(run);
            end.Children.Add(changes);
        }
        var grid = new Grid { ColumnSpacing = 9, Padding = files ? new Thickness(10, 6, 12, 6) : new Thickness(10, 4, 4, 4), MinHeight = 36 };
        foreach (var w in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        void Put(FrameworkElement e, int at)
        {
            Grid.SetColumn(e, at);
            grid.Children.Add(e);
        }
        Put(chevron, 0);
        Put(BranchDropdown.Chip(MarkOf(repo)), 1);
        Put(words, 2);
        Put(end, 3);
        // Pressable paints the card's own background as it's hovered, so the folder's tone is a layer under it.
        var card = new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(p.Card, 0), Child = grid };
        var press = Pressable(card, () =>
        {
            if (!folded.Remove(repo)) folded.Add(repo);
            ShowParts();
        });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(press, Name(repo));
        var menu = new MenuFlyout();
        menu.Opening += (_, _) => PartMenu(menu, repo);
        press.ContextFlyout = menu;
        if (!files)
        {
            var add = ToolButton("\uE710", "New branch in " + Name(repo));
            add.Click += async (_, _) =>
            {
                if (repo != _repo) await OpenRepoLoggedAsync(repo);
                if (repo == _repo && _current.Length > 0) NewBranchBox(_current).ShowAt(add);
            };
            end.Children.Add(add);
        }
        var root = new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(p.Card2), Child = press };
        return new PartHead(root, chevron, branch, line, changes, dot, run);
    }

    // ---- Files ----------------------------------------------------------------------------------------------------

    private void ShowPartFiles(Part part)
    {
        var filter = _dirFilter.Text.Trim();
        var filtering = filter.Length > 0 || _changedOnly;
        var open = filtering || !FoldedFiles.Contains(part.Repo);
        part.Files.Chevron.Glyph = open ? "\uE70D" : "\uE76C";
        part.FilesBody.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (part.Repo == _repo)
        {
            Home(_dirOwn, part.FilesBody);
            return;
        }
        Light(part.FilesBody, part.Tree.Root, _dirOwn);
        if (!open || !SideFolders.TryGetValue(part.Repo, out var folder)) return;
        var place = LeftAt.Find(part.Repo);
        var opened = place?.Open.ToHashSet(StringComparer.Ordinal) ?? [];
        var hidden = place?.Hidden ?? [];
        bool Hidden(string path) => !_showHidden && hidden.Any(h => RepoFileOps.Within(path, h));
        IEnumerable<RepoFile> files = folder.Files;
        IEnumerable<string> folders = folder.Folders;
        if (_changedOnly) files = files.Where(f => f.Status.Length > 0);
        else if (!_hideIgnored) (files, folders) = (files.Concat(folder.IgnoredFiles), folders.Concat(folder.IgnoredFolders));
        if (filter.Length > 0) files = files.Where(f => f.Path.Contains(filter, StringComparison.OrdinalIgnoreCase));
        part.Tree.Show(files.Where(f => !Hidden(f.Path)).ToList(), filtering ? _ => false : path => !opened.Contains(path),
            filtering ? null : folders.Where(f => !Hidden(f)).Distinct(StringComparer.Ordinal).ToList());
    }

    /// <summary>The filter or a toggle changed: the other repositories' trees follow the page's own.</summary>
    private void ShowOtherFiles()
    {
        if (!_partOf.ContainsKey(_repo)) return;
        foreach (var part in _partOf.Values) if (part.Repo != _repo) ShowPartFiles(part);
    }

    /// <summary>Reads what the other repositories' folders hold.</summary>
    private async Task ReadOtherFilesAsync()
    {
        if (_link is not { } link) return;
        await Task.WhenAll(link.Repos.Where(r => r != _repo).ToList().Select(async repo =>
        {
            try
            {
                var folder = await Task.Run(() => _git.FolderAsync(repo, CancellationToken.None));
                if (SideFolders.TryGetValue(repo, out var was) && was.Files.SequenceEqual(folder.Files) && was.Folders.SequenceEqual(folder.Folders)
                    && was.IgnoredFiles.SequenceEqual(folder.IgnoredFiles) && was.IgnoredFolders.SequenceEqual(folder.IgnoredFolders)) return;
                SideFolders[repo] = folder;
                if (repo != _repo && _partOf.ContainsKey(_repo) && _partOf.TryGetValue(repo, out var part)) ShowPartFiles(part);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write($"git linked: files of {Name(repo)}: {First(ex.Message)}"); }
        }));
    }

    // ---- Branches -------------------------------------------------------------------------------------------------

    private void ShowPartBranches(Part part)
    {
        var words = _filter.Text.Trim();
        var open = words.Length > 0 || !FoldedBranches.Contains(part.Repo);
        part.Branches.Chevron.Glyph = open ? "\uE70D" : "\uE76C";
        part.BranchesBody.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (part.Repo == _repo)
        {
            Home(_branchOwn, part.BranchesBody);
            return;
        }
        Light(part.BranchesBody, part.Rows, _branchOwn);
        if (_parts.GetValueOrDefault(part.Repo) is not { } s) return;
        var pins = BranchPins.Of(_host.Settings, part.Repo).ToHashSet();
        var order = s.Branches.OrderByDescending(b => pins.Contains(b.Name)).ToList();
        foreach (var b in order)
        {
            if (!part.RowOf.TryGetValue(b.Name, out var row)) part.RowOf[b.Name] = row = BuildOtherRow(part.Repo, b.Name);
            row.Counts.Text = CountsOf(b);
            row.Counts.Foreground = Theme.B(b.Behind > 0 ? P.AccentText : P.Text3);
            row.Pill.Visibility = b.Current ? Visibility.Visible : Visibility.Collapsed;
            row.Root.Visibility = words.Length == 0 || b.Name.Contains(words, StringComparison.OrdinalIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
        }
        foreach (var gone in part.RowOf.Keys.Except(order.Select(b => b.Name)).ToList()) part.RowOf.Remove(gone);
        Place(part.Rows, order.Select(b => (UIElement)part.RowOf[b.Name].Root).ToList());
    }

    private static string CountsOf(LocalBranch b) => b.Upstream is null ? "local" : b.UpstreamGone ? "gone"
        : string.Join("  ", new[] { b.Ahead > 0 ? $"\u2191{b.Ahead}" : "", b.Behind > 0 ? $"\u2193{b.Behind}" : "" }.Where(x => x.Length > 0));

    /// <summary>A branch of a repository the page isn't on: its commits show when it's clicked, as the page's own.</summary>
    private (Border Root, TextBlock Counts, Border Pill) BuildOtherRow(string repo, string name)
    {
        var icon = BranchIcon();
        icon.Width = icon.Height = 14;
        icon.Foreground = Theme.B(P.Text2);
        icon.VerticalAlignment = VerticalAlignment.Center;
        var pill = Pill("current", P.AccentText);
        var counts = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        var line = new Grid { ColumnSpacing = 6, HorizontalAlignment = HorizontalAlignment.Left };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(pill, 1);
        line.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
        line.Children.Add(pill);
        var grid = new Grid { ColumnSpacing = 10, Padding = new Thickness(12, 8, 10, 8) };
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        Grid.SetColumn(line, 1);
        Grid.SetColumn(counts, 2);
        grid.Children.Add(icon);
        grid.Children.Add(line);
        grid.Children.Add(counts);
        async Task Go(Action then)
        {
            if (repo != _repo) await OpenRepoLoggedAsync(repo);
            if (repo == _repo && _branchRows.ContainsKey(name)) then();
        }
        var root = Pressable(new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(P.Card, 0), Child = grid }, () => _ = Go(() => ClickBranch(name)));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(root, $"Branch {name} in {Name(repo)}");
        root.RightTapped += (_, e) =>
        {
            e.Handled = true;
            _ = Go(() => _branchRows[name].Root.ContextFlyout?.ShowAt(_branchRows[name].Root));
        };
        return (root, counts, pill);
    }

    /// <summary>In a linked project the page's own branch rows are one line, as the other repositories' are.</summary>
    private void ShowOwnRows()
    {
        foreach (var row in _branchRows.Values) OwnRow(row);
    }

    private void OwnRow(BranchRow row)
    {
        row.Meta.Visibility = _link is null ? Visibility.Visible : Visibility.Collapsed;
        if (row.Shown is { } b) row.Counts.Text = _link is null ? b.Upstream is null ? "local" : b.UpstreamGone ? "gone" : $"\u2191{b.Ahead}  \u2193{b.Behind}" : CountsOf(b);
    }

    /// <summary>Over the branches while the repositories are on different ones: Sync, with each branch they could all go to.</summary>
    private Button SyncBranches()
    {
        var sync = CrewButton("\uE895", "Sync branches");
        sync.HorizontalAlignment = HorizontalAlignment.Stretch;
        sync.Margin = new Thickness(4, 0, 4, 4);
        sync.Visibility = Visibility.Collapsed;
        sync.Click += (_, _) =>
        {
            var menu = new MenuFlyout();
            foreach (var g in Parts().Where(s => s.Current.Length > 0).GroupBy(s => s.Current).OrderByDescending(g => g.Count()))
                menu.Items.Add(MenuItem($"All to {g.Key}", BranchIcon(), () => _ = SwitchLinkAsync(g.Key, create: true)));
            menu.ShowAt(sync);
        };
        return sync;
    }
}
