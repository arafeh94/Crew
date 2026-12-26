using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Ctrl+P: one palette in the middle of the Git tab to go to a repository and its branch. Repositories on the left
/// (used most first), the highlighted one's branches on the right (pinned, then used most); typing filters both. Enter
/// or a click on a branch opens that repository on that branch. Shown at once, no animation; rows are built once per
/// repository or branch and only re-arranged by the filter.
/// </summary>
internal sealed partial class GitPage
{
    private const double SwitcherWidth = 760, SwitcherHeight = 460;
    private Popup? _switcher;
    private TextBox _switchSearch = null!;
    private ListView _switchRepos = null!, _switchBranches = null!;
    private TextBlock _switchBranchesTitle = null!;
    private readonly Dictionary<string, ListViewItem> _switchRepoRows = [];
    private readonly Dictionary<string, ListViewItem> _switchBranchRows = [];
    private readonly Dictionary<string, IReadOnlyList<LocalBranch>> _switchBranchLists = [];
    private string _switchRepo = "";
    private int _switchLoad;

    /// <summary>Opens the palette (Ctrl+P), the open repository highlighted and the search box focused.</summary>
    public void OpenSwitcher()
    {
        if (_root.XamlRoot is null || !_root.IsLoaded)
        {
            // The Git tab was just brought in front (Ctrl+P from another tab): open once it's on screen.
            void Shown(object sender, RoutedEventArgs e) { _root.Loaded -= Shown; OpenSwitcher(); }
            _root.Loaded += Shown;
            return;
        }
        _switcher ??= BuildSwitcher();
        if (_switcher.IsOpen) { _switchSearch.Focus(FocusState.Programmatic); return; }
        _switchBranchLists.Clear(); // read again: branches may have changed since
        _switchBranchRows.Clear(); // "current" and the last commits as they are now
        if (_repo.Length > 0) _switchBranchLists[_repo] = _branches;
        _switchSearch.Text = "";
        _switchRepo = _link?.Tag ?? _repo;
        FillSwitchRepos();
        _ = ShowSwitchBranchesAsync(_switchRepo);
        var size = _root.XamlRoot.Size;
        _switcher.HorizontalOffset = Math.Max(12, (size.Width - SwitcherWidth) / 2);
        _switcher.VerticalOffset = Math.Max(12, Math.Min(110, (size.Height - SwitcherHeight) / 3));
        _switcher.XamlRoot = _root.XamlRoot;
        _switcher.IsOpen = true;
        _switchSearch.Focus(FocusState.Programmatic);
    }

    private Popup BuildSwitcher()
    {
        var p = Theme.Current;
        _switchSearch = new TextBox { PlaceholderText = "Go to a repository or branch" };
        _switchRepos = SwitchList();
        _switchBranches = SwitchList();
        _switchBranchesTitle = DescriptionView.Caps("Branches", p.Text3);
        var reposTitle = DescriptionView.Caps("Repositories", p.Text3);
        var columns = new Grid { ColumnSpacing = 0, Height = SwitcherHeight - 76 };
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var left = new Grid { Padding = new Thickness(0, 0, 8, 0), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(0, 0, 1, 0) };
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        reposTitle.Margin = new Thickness(12, 4, 0, 6);
        Grid.SetRow(_switchRepos, 1);
        left.Children.Add(reposTitle);
        left.Children.Add(_switchRepos);
        var right = new Grid { Padding = new Thickness(8, 0, 0, 0) };
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _switchBranchesTitle.Margin = new Thickness(12, 4, 0, 6);
        Grid.SetRow(_switchBranches, 1);
        Grid.SetColumn(right, 1);
        right.Children.Add(_switchBranchesTitle);
        right.Children.Add(_switchBranches);
        columns.Children.Add(left);
        columns.Children.Add(right);
        var card = new Border
        {
            Width = SwitcherWidth,
            Height = SwitcherHeight,
            Padding = new Thickness(10),
            CornerRadius = new CornerRadius(12),
            Background = Theme.B(p.Page),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            Shadow = new Microsoft.UI.Xaml.Media.ThemeShadow(),
            Translation = new System.Numerics.Vector3(0, 0, 32),
            Child = new StackPanel { Spacing = 10, Children = { SearchField(_switchSearch), columns } },
        };
        var popup = new Popup { Child = card, IsLightDismissEnabled = true, ShouldConstrainToRootBounds = true };
        _switchSearch.TextChanged += (_, _) => { FillSwitchRepos(); FillSwitchBranches(); };
        _switchSearch.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Down) { FocusFirst(_switchBranches.Items.Count > 0 && _switchSearch.Text.Length > 0 ? _switchBranches : _switchRepos); e.Handled = true; }
            else if (e.Key == VirtualKey.Enter)
            {
                // Typed: the first branch that matches, else the first repository.
                if (_switchSearch.Text.Trim().Length > 0 && FirstTag(_switchBranches) is { } b) Go(_switchRepo, b);
                else if (FirstTag(_switchRepos) is { } r) Go(r, null);
                e.Handled = true;
            }
        };
        card.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape) { popup.IsOpen = false; e.Handled = true; }
        };
        _switchRepos.SelectionChanged += (_, _) =>
        {
            if (_switchRepos.SelectedItem is ListViewItem { Tag: string repo } && repo != _switchRepo) _ = ShowSwitchBranchesAsync(repo);
        };
        _switchRepos.ItemClick += (_, e) => { if (RowOf(_switchRepos, e.ClickedItem) is { Tag: string repo }) { if (repo == _switchRepo) Go(repo, null); else _ = ShowSwitchBranchesAsync(repo); } };
        _switchBranches.ItemClick += (_, e) => { if (RowOf(_switchBranches, e.ClickedItem) is { Tag: string b }) Go(_switchRepo, b); };
        _switchRepos.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Right) { FocusFirst(_switchBranches); e.Handled = true; }
            else if (e.Key == VirtualKey.Enter && _switchRepos.SelectedItem is ListViewItem { Tag: string r }) { Go(r, null); e.Handled = true; }
        };
        _switchBranches.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Left) { (_switchRepos.ContainerFromItem(_switchRepos.SelectedItem) as Control ?? _switchRepos).Focus(FocusState.Keyboard); e.Handled = true; }
            else if (e.Key == VirtualKey.Enter && _switchBranches.SelectedItem is ListViewItem { Tag: string b }) { Go(_switchRepo, b); e.Handled = true; }
        };
        return popup;
    }

    private static ListView SwitchList()
    {
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = true };
        list.ItemContainerTransitions = new Microsoft.UI.Xaml.Media.Animation.TransitionCollection(); // no slide-in: there at once
        return list;
    }

    private static ListViewItem? RowOf(ListView list, object clicked) =>
        clicked as ListViewItem ?? list.Items.OfType<ListViewItem>().FirstOrDefault(i => ReferenceEquals(i.Content, clicked));

    private static string? FirstTag(ListView list) => list.Items.OfType<ListViewItem>().Select(i => i.Tag as string).FirstOrDefault(t => t is not null);

    private static void FocusFirst(ListView list)
    {
        if (list.Items.Count == 0) return;
        if (list.SelectedIndex < 0) list.SelectedIndex = 0;
        (list.ContainerFromIndex(list.SelectedIndex) as Control ?? list).Focus(FocusState.Keyboard);
    }

    private bool Matches(string name) =>
        _switchSearch.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>The repositories, used most first, those matching what's typed; the highlighted one picked.</summary>
    private void FillSwitchRepos()
    {
        var repos = Links().Select(l => l.Tag).Concat(_host.Settings.GitRepos()).ToList(); // linked projects first
        var order = Links().Select(l => l.Tag).Concat(QuickSwitch.Rank(RepoUses.Read()).Where(repos.Contains)).Concat(repos).Distinct().ToList();
        _switchRepos.Items.Clear();
        foreach (var r in order)
        {
            // A repository matches by its own name, or when its branch list (if read) has a match: "dev" keeps both.
            var shown = Matches(TagName(r)) || (_switchBranchLists.TryGetValue(r, out var bs) && bs.Any(b => Matches(b.Name)));
            if (!shown) continue;
            if (!_switchRepoRows.TryGetValue(r, out var row))
                row = _switchRepoRows[r] = LinkOf(r) is { } link ? SwitchRow(r, link.Name, string.Join(", ", link.Repos.Select(Name)), folder: true, "\uE71B")
                    : SwitchRow(r, Name(r), Home(Path.GetDirectoryName(r.TrimEnd('\\', '/')) ?? ""), folder: true);
            Press(row, () => Go(r, null));
            _switchRepos.Items.Add(row);
        }
        if (_switchRepoRows.TryGetValue(_switchRepo, out var on) && _switchRepos.Items.Contains(on)) _switchRepos.SelectedItem = on;
    }

    /// <summary>A repository's branches, read once while the palette is open (the open one's are on hand).</summary>
    private async Task ShowSwitchBranchesAsync(string repo)
    {
        _switchRepo = repo;
        _switchBranchesTitle.Text = ("Branches in " + TagName(repo)).ToUpperInvariant();
        var load = ++_switchLoad;
        if (!_switchBranchLists.ContainsKey(repo))
        {
            _switchBranches.Items.Clear();
            for (var i = 0; i < 4; i++)
                _switchBranches.Items.Add(new ListViewItem { IsEnabled = false, Content = new StackPanel { Spacing = 6, Margin = new Thickness(0, 6, 0, 6), Children = { Bone(160, 12), Bone(100, 10) } } });
            IReadOnlyList<LocalBranch> read;
            try { read = LinkOf(repo) is not { } link ? await Task.Run(() => _git.BranchesAsync(repo, CancellationToken.None))
                // A linked project: each name once, current when every repository is on it.
                : (await Task.WhenAll(link.Repos.Select(r => Task.Run(() => _git.BranchesAsync(r, CancellationToken.None))))).SelectMany(b => b).GroupBy(b => b.Name)
                    .Select(g => g.MaxBy(b => b.At)! with { Current = g.Count(b => b.Current) == link.Repos.Count }).OrderByDescending(b => b.Current).ThenByDescending(b => b.At).ToList(); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Write($"git switcher: branches of {Name(repo)}: {ex.Message}");
                read = [];
            }
            if (load != _switchLoad) return;
            _switchBranchLists[repo] = read;
        }
        FillSwitchBranches();
    }

    /// <summary>The highlighted repository's branches: pinned, then used most (the open one's), then the rest, as typed.</summary>
    private void FillSwitchBranches()
    {
        _switchBranches.Items.Clear();
        if (!_switchBranchLists.TryGetValue(_switchRepo, out var branches)) return;
        var names = branches.Select(b => b.Name).ToList();
        var linked = LinkOf(_switchRepo) is not null;
        var first = linked ? SharedNames() : BranchPins.Of(_host.Settings, _switchRepo).Concat(_switchRepo == _repo ? QuickSwitch.Rank(_branchUses) : []);
        var order = first.Where(names.Contains).Concat(names).Distinct().ToList();
        var now = DateTimeOffset.Now;
        foreach (var n in order.Where(Matches))
        {
            var key = _switchRepo + "|" + n;
            if (!_switchBranchRows.TryGetValue(key, out var row))
            {
                var b = branches.First(x => x.Name == n);
                var ago = Ago(b.At, now);
                var current = linked ? b.Current : _switchRepo == _repo && n == _current;
                row = _switchBranchRows[key] = SwitchRow(n, n, (current ? "current · " : "") + (ago.Length == 0 ? "" : ago == "now" ? "last commit just now" : $"last commit {ago} ago"), folder: false);
            }
            _switchBranches.Items.Add(row);
        }
        if (_switchBranches.Items.Count == 0)
            _switchBranches.Items.Add(new ListViewItem { IsEnabled = false, Content = Text("No branch matches.", "BodyTextBlockStyle", Theme.B(Theme.Current.Text3)) });
    }

    /// <summary>A repository's name, or a linked project's.</summary>
    private string TagName(string tag) => LinkOf(tag)?.Name ?? Name(tag);

    private static ListViewItem SwitchRow(string tag, string name, string sub, bool folder, string glyph = "\uE8B7")
    {
        var p = Theme.Current;
        var icon = folder ? (IconElement)new FontIcon { Glyph = glyph, FontSize = 14 } : BranchIcon();
        icon.Width = icon.Height = 14;
        icon.Foreground = Theme.B(p.Text2);
        icon.VerticalAlignment = VerticalAlignment.Center;
        var words = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = name, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis });
        if (sub.Length > 0) words.Children.Add(new TextBlock { Text = sub, FontSize = 11, Foreground = Theme.B(p.Text3), TextTrimming = TextTrimming.CharacterEllipsis });
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(words, 1);
        grid.Children.Add(icon);
        grid.Children.Add(words);
        return new ListViewItem { Tag = tag, Content = grid, MinHeight = 0, Padding = new Thickness(12, 5, 12, 5), HorizontalContentAlignment = HorizontalAlignment.Stretch };
    }

    /// <summary>Closes the palette and goes there: the repository opened (if another), then the branch switched to.</summary>
    private async void Go(string repo, string? branch)
    {
        if (_switcher is { } s) s.IsOpen = false;
        try
        {
            if (LinkOf(repo) is { } link)
            {
                await OpenLinkAsync(link);
                if (branch is not null && _link?.Id == link.Id) await SwitchLinkAsync(branch);
                return;
            }
            if (repo != _repo) await OpenRepoLoggedAsync(repo);
            if (repo != _repo || branch is null || branch == _current) return;
            await SwitchAsync(branch);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("git switcher", ex);
            Toast(_root, $"Couldn't go to {branch ?? Name(repo)}: {First(ex.Message)}", error: true);
        }
    }

}
