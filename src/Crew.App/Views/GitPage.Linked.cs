using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A linked project in the Git tab (<see cref="LinkedProject"/>): several repositories open as one. The page keeps
/// showing one repository's files and commits; a row per repository above the left tabs picks which. The top bar,
/// branches, pull and commit act on all of them. A branch is the same in every repository by default, never by force:
/// one that differs is shown, and Sync is offered.
/// </summary>
internal sealed partial class GitPage
{
    private LinkedProject? _link;
    private static string? _lastLink;
    private Dictionary<string, PartState> _parts = new(StringComparer.OrdinalIgnoreCase);
    private int _partsRead;
    private readonly LinkedGit _linked = new(new ProcessGitRunner());
    private TextBlock _repoCaption = null!;

    // The repositories' rows, above the left tabs: built once per linked project, changed in place.
    private readonly StackPanel _partsBox = new() { Spacing = 2, Margin = new Thickness(8, 8, 8, 0), Visibility = Visibility.Collapsed };
    private readonly Dictionary<string, PartRow> _partRows = new(StringComparer.OrdinalIgnoreCase);
    private string _partRowsOf = "";
    private Border? _syncRow;

    private sealed record PartRow(Border Root, Grid Mark, TextBlock Branch, TextBlock Changes, Microsoft.UI.Xaml.Shapes.Ellipse Dot, TextBlock Address);

    private IReadOnlyList<LinkedProject> Links() => LinkedProjects.Open(_host.Settings.LinkedProjects, _host.Settings.GitRepos());

    private LinkedProject? LinkOf(string tag) => tag.StartsWith(LinkedProjects.Prefix, StringComparison.Ordinal) ? Links().FirstOrDefault(l => l.Tag == tag) : null;

    private static string Letters(string repo) => QuickSwitch.Initials(Name(repo));

    private static BranchDropdown.RepoMark MarkOf(string repo) => new(repo, Letters(repo), Theme.Project(Name(repo)));

    private IReadOnlyList<PartState> Parts() => _link is { } l ? l.Repos.Select(r => _parts.GetValueOrDefault(r)).OfType<PartState>().ToList() : [];

    // ---- Opening ------------------------------------------------------------------------------------------------

    /// <summary>A repository, or a linked project, picked by its tag (a square, the repository list).</summary>
    private Task OpenTagAsync(string tag)
    {
        if (LinkOf(tag) is { } link) return OpenLinkAsync(link);
        if (tag.StartsWith(LinkedProjects.Prefix, StringComparison.Ordinal)) return Task.CompletedTask;
        return OpenAloneAsync(tag);
    }

    /// <summary>One repository on its own, also when it's part of the linked project open now.</summary>
    private async Task OpenAloneAsync(string repo)
    {
        var was = _link;
        (_link, _lastLink) = (null, null);
        if (repo != _repo) await OpenRepoLoggedAsync(repo);
        else if (was is not null)
        {
            ShowLink();
            PlaceChanged();
        }
    }

    private async Task OpenLinkAsync(LinkedProject link, string? repo = null)
    {
        var changed = _link?.Id != link.Id;
        _link = link;
        _lastLink = link.Id;
        if (changed) _parts = new(StringComparer.OrdinalIgnoreCase);
        var to = repo ?? (link.Has(_repo) ? _repo : link.Repos[0]);
        if (to != _repo) await OpenRepoLoggedAsync(to);
        else
        {
            ShowLink();
            PlaceChanged();
            await ReadPartsAsync();
        }
        if (changed) _ = FetchPartsAsync(link);
    }

    /// <summary>The page opened <paramref name="repo"/>: a repository that isn't part of the linked project leaves it.</summary>
    private void LinkFor(string repo)
    {
        if (_link is { } l && !l.Has(repo)) (_link, _lastLink) = (null, null);
    }

    /// <summary>Settings or the link changed: the open one as it is now, or none when it's gone.</summary>
    private void RefreshLink()
    {
        if (_link is not { } l) return;
        _link = Links().FirstOrDefault(x => x.Id == l.Id);
        if (_link is null) _lastLink = null;
        else if (!_link.Has(_repo)) _ = OpenRepoLoggedAsync(_link.Repos[0]);
        ShowLink();
    }

    /// <summary>The other repositories fetched once when the project opens, so their counts are current (the shown one fetches itself).</summary>
    private async Task FetchPartsAsync(LinkedProject link)
    {
        var news = false;
        foreach (var repo in link.Repos.Where(r => r != _repo).ToList())
        {
            try
            {
                var known = await Task.Run(() => _host.Git.RemoteStateAsync(repo, CancellationToken.None));
                news |= await Task.Run(() => _host.Git.FetchIfOlderAsync(repo, FetchedLately, known, CancellationToken.None));
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write($"git linked: fetch {Name(repo)} failed: {First(ex.Message)}"); }
        }
        if (news && _link?.Id == link.Id) await ReadPartsAsync();
    }

    /// <summary>Reads every repository of the linked project (off the UI thread) and shows what changed.</summary>
    private async Task ReadPartsAsync()
    {
        if (_link is not { } link) return;
        var read = ++_partsRead;
        var states = await Task.WhenAll(link.Repos.Select(repo => Task.Run(async () =>
        {
            try { return await _linked.ReadAsync(repo, CancellationToken.None); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Write($"git linked: reading {Name(repo)}: {First(ex.Message)}");
                return null;
            }
        })));
        if (read != _partsRead || _link?.Id != link.Id) return;
        foreach (var s in states.OfType<PartState>()) _parts[s.Repo] = s;
        ShowLink();
    }

    // ---- What shows -----------------------------------------------------------------------------------------------

    /// <summary>The top bar and the repositories' rows, for the linked project or for none.</summary>
    private void ShowLink()
    {
        _repoCaption.Text = (_link is null ? "Current repository" : "Linked project").ToUpperInvariant();
        Repos();
        ShowTop();
        ShowCommit();
        ShowParts();
        ShowRunAll();
    }

    /// <summary>After the shown repository's own top bar: in a linked project the blocks speak for all of them.</summary>
    private void ShowLinkTop()
    {
        if (_link is null || _branchCell is null || _commitCell is null)
        {
            if (!_switching && _branchCaption is not null) _branchCaption.Text = "CURRENT BRANCH";
            return;
        }
        var parts = Parts();
        if (parts.Count == 0) return; // not read yet: the shown repository's own, a moment
        var (text, same) = LinkedGit.Describe(parts, Letters);
        if (!_switching)
        {
            _branchCaption.Text = same ? $"CURRENT BRANCH · ALL {parts.Count}" : "CURRENT BRANCHES";
            _branchValue.Text = text;
            _branchValue.Foreground = Theme.B(same ? P.Text1 : P.WarningText);
            Hint(_branchCell, text);
        }
        if (!_pulling && !_pushing)
        {
            var behind = parts.Where(s => s.Branch is { Behind: > 0, UpstreamGone: false }).ToList();
            var ahead = parts.Where(s => s.ToPush > 0).ToList();
            var push = behind.Count == 0 && ahead.Count > 0;
            _pullCaption.Text = push ? "PUSH ORIGIN" : "PULL ORIGIN";
            _pullIcon.Glyph = push ? "\uE898" : "\uE896";
            _pullValue.Text = push ? string.Join("  ", ahead.Select(s => $"{Letters(s.Repo)} ↑{s.ToPush}"))
                : behind.Count > 0 ? string.Join("  ", behind.Select(s => $"{Letters(s.Repo)} ↓{s.Branch!.Behind}")) : "Up to date";
            _pullValue.Foreground = Theme.B(push || behind.Count > 0 ? P.AccentText : P.Text1);
            _pullCell.Opacity = 1;
            Hint(_pullCell, push ? "Push every repository's commits" : "Pull every repository");
        }
        var files = parts.Sum(s => s.Changes);
        var changed = parts.Count(s => s.Changes > 0);
        _commitValue.Text = files == 0 ? "No changes" : $"{files} file{(files == 1 ? "" : "s")} · {changed} repo{(changed == 1 ? "" : "s")}";
        _commitValue.Foreground = Theme.B(files > 0 ? ChangedFileRow.StatusColor("M") : P.Text3);
        _commitCell.Opacity = files > 0 ? 1 : 0.55;
    }

    /// <summary>The shown repository's changes were read again (the folder watcher): its row and the counts follow.</summary>
    private void PartChanged()
    {
        if (_link is null || !_parts.TryGetValue(_repo, out var s)) return;
        if (s.Changes == _changes.Count) return;
        _parts[_repo] = s with { Changes = _changes.Count };
        ShowParts();
    }

    private void ShowParts()
    {
        if (_link is not { } link)
        {
            _partsBox.Visibility = Visibility.Collapsed;
            return;
        }
        _partsBox.Visibility = Visibility.Visible;
        var key = link.Id + "|" + string.Join("|", link.Repos);
        if (key != _partRowsOf)
        {
            _partRowsOf = key;
            _partRows.Clear();
            _partsBox.Children.Clear();
            foreach (var r in link.Repos) _partsBox.Children.Add((_partRows[r] = BuildPartRow(r)).Root);
            _partsBox.Children.Add(_syncRow = BuildSyncRow());
        }
        var same = LinkedGit.Describe(Parts(), Letters).Same;
        foreach (var (repo, row) in _partRows)
        {
            row.Mark.Visibility = repo == _repo ? Visibility.Visible : Visibility.Collapsed;
            var s = _parts.GetValueOrDefault(repo);
            row.Branch.Text = s is null ? "" : s.Current.Length > 0 ? s.Current : "no branch";
            row.Changes.Text = s is { Changes: > 0 } ? s.Changes.ToString() : "";
            var (dot, address) = RunLook(repo);
            row.Dot.Visibility = dot is null ? Visibility.Collapsed : Visibility.Visible;
            if (dot is not null) row.Dot.Fill = Theme.B(dot);
            row.Address.Text = address;
        }
        _syncRow!.Visibility = same ? Visibility.Collapsed : Visibility.Visible;
    }

    private PartRow BuildPartRow(string repo)
    {
        var p = P;
        var tint = Theme.Project(Name(repo));
        var tile = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(7),
            Background = Theme.Soft(tint),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = Letters(repo), FontSize = 11.5, FontWeight = FontWeights.Bold, Foreground = Theme.B(Theme.TextOn(tint)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var name = new TextBlock { Text = Name(repo), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis };
        var branch = new TextBlock { FontSize = 11.5, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis };
        var changes = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(ChangedFileRow.StatusColor("M")), VerticalAlignment = VerticalAlignment.Center };
        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        var address = new TextBlock { FontSize = 11.5, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, branch } };
        var end = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { address, dot, changes } };
        var grid = new Grid { ColumnSpacing = 10, Padding = new Thickness(10, 6, 10, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(words, 1);
        Grid.SetColumn(end, 2);
        grid.Children.Add(tile);
        grid.Children.Add(words);
        grid.Children.Add(end);
        var mark = PickedMark();
        var card = new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(p.Card, 0), Child = new Grid { Children = { mark, grid } } };
        var root = Pressable(card, () => { if (repo != _repo) _ = OpenRepoLoggedAsync(repo); });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(root, Name(repo));
        var menu = new MenuFlyout();
        menu.Opening += (_, _) => PartMenu(menu, repo);
        root.ContextFlyout = menu;
        return new PartRow(root, mark, branch, changes, dot, address);
    }

    private void PartMenu(MenuFlyout menu, string repo)
    {
        menu.Items.Clear();
        var running = RunningOf(repo) is not null;
        menu.Items.Add(MenuItem(running ? "Reload" : "Run", running ? "\uE72C" : "\uE768", () => _ = RunRepoAsync(_runAll, repo)));
        menu.Items.Add(MenuItem("Stop", "\uE71A", () => _ = StopRunsAsync([repo]), enabled: running));
        if (UpAt.TryGetValue(repo, out var url) && running && url.Length > 0) menu.Items.Add(MenuItem("Open " + new Uri(url).Authority, "\uE774", () => _ = OpenRunPageAsync(repo, url)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("Open on its own", "\uE8A7", () => _ = OpenAloneAsync(repo)));
        menu.Items.Add(MenuItem(ProjectSettingsView.TabName, ProjectSettingsView.Glyph, () => _ = OpenProjectTabAsync(repo)));
    }

    /// <summary>Under the rows while the branches differ: Sync, with each branch the others could move to.</summary>
    private Border BuildSyncRow()
    {
        var sync = CrewButton("\uE895", "Sync branches");
        sync.HorizontalAlignment = HorizontalAlignment.Stretch;
        sync.Click += (_, _) =>
        {
            var menu = new MenuFlyout();
            foreach (var g in Parts().Where(s => s.Current.Length > 0).GroupBy(s => s.Current).OrderByDescending(g => g.Count()))
                menu.Items.Add(MenuItem($"All to {g.Key}", BranchIcon(), () => _ = SwitchLinkAsync(g.Key, create: true)));
            menu.ShowAt(sync);
        };
        return new Border { Padding = new Thickness(2, 6, 2, 2), Child = sync, Visibility = Visibility.Collapsed };
    }

    // ---- Branches -------------------------------------------------------------------------------------------------

    /// <summary>dev, uat, app and main (and the base branches in Settings): shared by everyone, first in the branch list.</summary>
    private IReadOnlyList<string> SharedNames() => new[] { "dev", "uat", "app", "main", "master" }.Concat(_host.Settings.BaseBranches).Distinct(StringComparer.Ordinal).ToList();

    private static string When(DateTimeOffset at, DateTimeOffset now) => Ago(at, now);

    /// <summary>The branch list as it opens: the repository's, or in a linked project every repository's.</summary>
    private void FillBranches()
    {
        if (_link is not null && Parts() is { Count: > 0 } parts) FillLinkedBranches(parts);
        else FillOwnBranches();
    }

    private void FillOwnBranches()
    {
        var now = DateTimeOffset.Now;
        static string Counts(LocalBranch b) => string.Join(" ", new[] { b.Ahead > 0 && !b.UpstreamGone ? $"↑{b.Ahead}" : "", b.Behind > 0 ? $"↓{b.Behind}" : "" }.Where(x => x.Length > 0));
        BranchDropdown.Row Local(LocalBranch b, string group) => new(b.Name, b.Name, group, When(b.At, now), Counts(b), b.Current);
        var byName = _branches.ToDictionary(b => b.Name);
        var shared = SharedNames().Where(byName.ContainsKey).Take(4).ToList();
        var recent = MostUsedBranches().Concat(_recent).Prepend(_current).Where(n => byName.ContainsKey(n) && !shared.Contains(n)).Distinct().Take(6).ToList();
        var rows = recent.Select(n => Local(byName[n], "Recent"))
            .Concat(_branches.Where(b => !shared.Contains(b.Name) && !recent.Contains(b.Name)).OrderByDescending(b => b.At).Select(b => Local(b, "Others"))).ToList();
        var tracked = _branches.Select(b => b.Upstream).OfType<string>().ToHashSet(StringComparer.Ordinal);
        rows.AddRange(_remotes.Where(r => !tracked.Contains(r.Name) && !byName.ContainsKey(r.Branch))
            .Select(r => new BranchDropdown.Row(OriginTag + r.Name, r.Branch, "On origin", When(r.At, now), "", Origin: true)));
        _branchDrop.Set(shared.Select(n => Local(byName[n], "")).ToList(), rows);
    }

    private void FillLinkedBranches(IReadOnlyList<PartState> parts)
    {
        var now = DateTimeOffset.Now;
        var all = LinkedGit.Branches(parts);
        var byName = all.ToDictionary(b => b.Name);
        BranchDropdown.Row Row(LinkedBranch b, string group) => new(b.Name, b.Name, group, When(b.At, now),
            string.Join(" ", b.Counts.Where(c => c.Behind > 0).Select(c => $"{Letters(c.Repo)} ↓{c.Behind}")),
            parts.All(s => s.Current == b.Name), b.Local.Count == 0, b.Repos.ToList());
        var shared = SharedNames().Where(n => byName.TryGetValue(n, out var b) && b.Local.Count > 0).Take(4).ToList();
        var recent = parts.Select(s => s.Current).Concat(MostUsedBranches()).Concat(_recent)
            .Where(n => byName.ContainsKey(n) && !shared.Contains(n)).Distinct().Take(6).ToList();
        // The rows carry who has it; the counts would crowd them (the tiles say them for the shared branches).
        var rows = recent.Select(n => Row(byName[n], "Recent") with { Counts = "" })
            .Concat(all.Where(b => b.Local.Count > 0 && !shared.Contains(b.Name) && !recent.Contains(b.Name)).Select(b => Row(b, "Others") with { Counts = "" }))
            .Concat(all.Where(b => b.Local.Count == 0).Select(b => Row(b, "On origin"))).ToList();
        _branchDrop.Set(shared.Select(n => Row(byName[n], "")).ToList(), rows, parts.Select(s => MarkOf(s.Repo)).ToList());
    }

    private void PickBranch(string tag)
    {
        if (_link is not null) _ = SwitchLinkAsync(tag.StartsWith(OriginTag, StringComparison.Ordinal) ? tag[(tag.IndexOf('/') + 1)..] : tag); // the shown repository's own list, before the others were read
        else if (tag.StartsWith(OriginTag, StringComparison.Ordinal)) _ = CheckOutAsync(tag[OriginTag.Length..]);
        else if (tag != _current) _ = SwitchAsync(tag);
    }

    /// <summary>A branch's right-click in the list: in a linked project, one repository alone, or made in the ones without it.</summary>
    private MenuFlyout? BranchListMenu(BranchDropdown.Row r)
    {
        var menu = new MenuFlyout();
        void Copy() => menu.Items.Add(MenuItem("Copy name", "\uE8C8", () =>
        {
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(r.Name);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
        }));
        if (_link is not { } link || r.Repos is not { } has)
        {
            Copy();
            return menu;
        }
        menu.Items.Add(MenuItem("Switch", "\uE8AB", () => { _branchDrop.Hide(); PickBranch(r.Tag); }));
        foreach (var repo in has.Where(_ => has.Count > 1))
            menu.Items.Add(MenuItem($"Only in {Name(repo)}", () => { _branchDrop.Hide(); _ = SwitchLinkAsync(r.Name, only: repo); }));
        if (has.Count < link.Repos.Count) menu.Items.Add(MenuItem("Create in the others and switch", "\uE710", () => { _branchDrop.Hide(); _ = SwitchLinkAsync(r.Name, create: true); }));
        Copy();
        return menu;
    }

    /// <summary>
    /// Where a new branch starts in a repository: the shared branch it has checked out, else dev (or its main branch):
    /// a branch made for one piece of work doesn't take another's commits along.
    /// </summary>
    private string BaseOf(PartState s)
    {
        var shared = SharedNames();
        if (shared.Contains(s.Current)) return s.Current;
        return shared.FirstOrDefault(n => s.Branches.Any(b => b.Name == n)) ?? s.Current;
    }

    /// <summary>
    /// Switches the linked project to a branch: every repository that has it (here or on origin), or <paramref name="only"/>
    /// one; with <paramref name="create"/>, it's made in the ones that don't. Uncommitted changes are asked about before
    /// anything moves, and one that fails puts the others back.
    /// </summary>
    private async Task SwitchLinkAsync(string name, string? only = null, bool create = false, IReadOnlyDictionary<string, string>? from = null)
    {
        if (_busy || _link is not { } link || name.Length == 0) return;
        var repos = from is not null ? from.Keys.ToList() : only is not null ? [only] : link.Repos.ToList();
        var bases = from ?? (create ? Parts().ToDictionary(s => s.Repo, BaseOf, StringComparer.OrdinalIgnoreCase) : null);
        var mine = _busy = true; // from the plan on: nothing else may move the repositories under it
        ShowSwitching(name);
        try
        {
            IReadOnlyList<PartMove> plan;
            try { plan = await Task.Run(() => _linked.PlanAsync(repos, name, CancellationToken.None, bases)); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Toast(_root, $"Couldn't switch to {name}: {First(ex.Message)}", error: true);
                return;
            }
            var changes = MoveChanges.None;
            var blocked = plan.Where(m => m.State is MoveState.Changes or MoveState.Clash).ToList();
            if (blocked.Count > 0)
            {
                ShowSwitching(null);
                if (await ChangesInRepositoriesAsync(name, plan, blocked) is not { } answer) return;
                changes = answer;
                ShowSwitching(name);
            }
            mine = _busy = false; // RunAsync takes it from here
            await RunAsync("", async ct =>
            {
                var moved = await Task.Run(() => _linked.SwitchAsync(plan, name, changes, ct));
                Log.Write($"git linked: {link.Name} to {name}: {string.Join(", ", plan.Select(m => $"{Name(m.Repo)} {m.State}{(m.Create ? " (made)" : "")}"))}{(blocked.Count > 0 ? ", changes: " + changes : "")}");
                if (moved.Any(m => m.Repo == _repo)) _selBranch = name;
                var missing = plan.Where(m => m.State == MoveState.Missing).ToList();
                var stashed = changes == MoveChanges.Stash ? " · changes are in Stashes" : "";
                if (moved.Count == 0) Toast(_root, missing.Count == plan.Count ? $"No repository has {name}" : $"Already on {name}");
                else if (missing.Count == 0) Toast(_root, $"{(from is not null ? "Created" : "Switched to")} {name} in {Count(moved.Count, "repo")}{stashed}");
                else
                    Toast(_root, $"Switched {string.Join(", ", moved.Select(m => Letters(m.Repo)))} to {name}. {string.Join(", ", missing.Select(m => Letters(m.Repo)))} {(missing.Count == 1 ? "doesn't" : "don't")} have it{stashed}",
                        action: ("Create there", () => _ = SwitchLinkAsync(name, create: true)));
            });
        }
        finally
        {
            if (mine) _busy = false;
            if (_switching) ShowSwitching(null);
            ShowLinkTop();
        }
    }

    private static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";

    /// <summary>Uncommitted changes in the way, repository by repository: bring them (when none clash), stash them, or cancel (null).</summary>
    private async Task<MoveChanges?> ChangesInRepositoriesAsync(string name, IReadOnlyList<PartMove> plan, IReadOnlyList<PartMove> blocked)
    {
        var p = P;
        var body = new StackPanel { Spacing = 8, Width = 440 };
        body.Children.Add(new TextBlock { Text = "Nothing switched yet: there are uncommitted changes.", TextWrapping = TextWrapping.Wrap, Foreground = Theme.B(p.Text2), Margin = new Thickness(0, 0, 0, 4) });
        foreach (var m in plan)
        {
            var (text, hex) = m.State switch
            {
                MoveState.Clash => ("Changes clash with the branch: they can only be stashed", p.WarningText),
                MoveState.Changes => ("Changes can come along", p.WarningText),
                MoveState.Missing => ("Doesn't have it: stays on " + m.Current, p.Text3),
                MoveState.There => ("Already on it", p.Text3),
                _ => ("Ready to switch", p.SuccessText),
            };
            body.Children.Add(RepoLine(m.Repo, text, hex));
        }
        var bring = blocked.All(m => m.State == MoveState.Changes);
        var dialog = new ContentDialog
        {
            XamlRoot = _root.XamlRoot,
            RequestedTheme = Theme.ElementTheme,
            Title = $"Switch to {name}?",
            Content = body,
            PrimaryButtonText = bring ? "Bring changes" : "",
            SecondaryButtonText = "Stash changes",
            CloseButtonText = "Cancel",
            DefaultButton = bring ? ContentDialogButton.Primary : ContentDialogButton.Secondary,
        };
        return await dialog.ShowAsync() switch { ContentDialogResult.Primary => MoveChanges.Bring, ContentDialogResult.Secondary => MoveChanges.Stash, _ => null };
    }

    /// <summary>A repository on a card: its letters, its name over a line about it, and something at the right.</summary>
    private static Border RepoLine(string repo, string text, string hex, FrameworkElement? before = null, FrameworkElement? after = null)
    {
        var p = P;
        var grid = new Grid { ColumnSpacing = 10 };
        foreach (var w in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        void Put(FrameworkElement? e, int at)
        {
            if (e is null) return;
            e.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(e, at);
            grid.Children.Add(e);
        }
        Put(before, 0);
        Put(BranchDropdown.Chip(MarkOf(repo)), 1);
        Put(new StackPanel
        {
            Children =
            {
                new TextBlock { Text = Name(repo), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = text, FontSize = 12, Foreground = Theme.B(hex), TextTrimming = TextTrimming.CharacterEllipsis },
            },
        }, 2);
        Put(after, 3);
        return new Border { Background = Theme.B(p.Card2), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 12, 8), Child = grid };
    }

    /// <summary>New branch from the list: the repository's own box, or in a linked project one name for every repository.</summary>
    private void NewBranch(string typed)
    {
        if (_link is not null && Parts() is { Count: > 0 } parts) NewLinkedBranch(parts, typed);
        else if (_current.Length > 0) NewBranchBox(_current).ShowAt(_branchCell, typed);
    }

    private void NewLinkedBranch(IReadOnlyList<PartState> parts, string typed)
    {
        var flyout = IssuePage.PickerFlyout(FlyoutPlacementMode.BottomEdgeAlignedLeft);
        var name = new TextBox { PlaceholderText = "feature/my-change", Text = typed, IsSpellCheckEnabled = false };
        name.TextChanged += (_, _) =>
        {
            var kept = GitAgent.TypedBranch(name.Text);
            if (kept == name.Text) return;
            var caret = Math.Max(0, name.SelectionStart - (name.Text.Length - kept.Length));
            name.Text = kept;
            name.SelectionStart = Math.Min(caret, kept.Length);
        };
        var body = new StackPanel { Width = 480, Spacing = 8 };
        body.Children.Add(new TextBlock { Text = "New branch", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(P.Text1) });
        body.Children.Add(name);
        var rows = new List<(string Repo, CheckBox On, SearchPicker From)>();
        var go = CrewButton("\uE710", "Create", primary: true);
        void State() => go.IsEnabled = GitAgent.TypedBranch(name.Text, whole: true).Length > 0 && rows.Any(r => r.On.IsChecked == true);
        foreach (var s in parts)
        {
            var on = new CheckBox { IsChecked = true, MinWidth = 0, Padding = new Thickness(0) };
            on.Click += (_, _) => State();
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(on, Name(s.Repo));
            var from = new SearchPicker("", "Find a branch") { GroupInLabel = false };
            from.Set(new[] { s.Current }.Concat(SharedNames()).Concat(s.Branches.Select(b => b.Name)).Where(n => s.Branches.Any(b => b.Name == n)).Distinct()
                .Select(n => new SearchPicker.Choice(n, n)).ToList(), s.Current);
            ((FrameworkElement)from.Root).MaxWidth = 200;
            rows.Add((s.Repo, on, from));
            body.Children.Add(RepoLine(s.Repo, "From", P.Text3, on, (FrameworkElement)from.Root));
        }
        body.Children.Add(new TextBlock { Text = "Uncommitted changes stay in each repo.", FontSize = 12, Foreground = Theme.B(P.Text3) });
        go.HorizontalAlignment = HorizontalAlignment.Right;
        body.Children.Add(go);
        void Create()
        {
            var n = GitAgent.TypedBranch(name.Text, whole: true);
            var from = rows.Where(r => r.On.IsChecked == true && r.From.Selected.Length > 0).ToDictionary(r => r.Repo, r => r.From.Selected, StringComparer.OrdinalIgnoreCase);
            if (n.Length == 0 || from.Count == 0) return;
            flyout.Hide();
            _ = SwitchLinkAsync(n, from: from);
        }
        go.Click += (_, _) => Create();
        name.TextChanged += (_, _) => State();
        name.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            Create();
        };
        flyout.Content = body;
        flyout.Opened += (_, _) => { name.Focus(FocusState.Programmatic); name.SelectionStart = name.Text.Length; };
        State();
        flyout.ShowAt(_branchCell);
    }

    // ---- Pull and push ---------------------------------------------------------------------------------------------

    /// <summary>The pull block in a linked project: pulls every repository, or pushes them when there's nothing to pull.</summary>
    private async Task SyncLinkAsync()
    {
        if (_busy || _link is not { } link) return;
        var parts = Parts();
        var push = parts.All(s => s.Branch is not { Behind: > 0, UpstreamGone: false }) && parts.Any(s => s.ToPush > 0);
        ShowPulling(true);
        if (push) _pullCaption.Text = "PUSHING ORIGIN";
        ShowPull(new GitProgress(push ? "Pushing…" : "Pulling…", 0.4));
        await RunAsync("", async ct =>
        {
            var done = await Task.Run(() => push ? _linked.PushAsync(link.Repos, ct) : _linked.PullAsync(link.Repos, ct));
            Log.Write($"git linked: {(push ? "push" : "pull")} {link.Name}: {string.Join(", ", done.Select(d => $"{Name(d.Repo)} {d.Text}"))}");
            Tell(done, push ? "Nothing to push" : "Every repository is up to date", done.Any(d => !d.Ok) ? ("Retry", () => _ = SyncLinkAsync()) : null);
        });
        ShowPulling(false);
    }

    /// <summary>What each repository did, the ones that failed first; <paramref name="nothing"/> when none had anything to do.</summary>
    private void Tell(IReadOnlyList<PartResult> done, string nothing, (string, Action)? action = null)
    {
        var failed = done.Where(d => !d.Ok).ToList();
        var did = done.Where(d => d.Ok && d.Count > 0).ToList();
        var text = failed.Count + did.Count == 0 ? nothing : string.Join(" · ", failed.Concat(did).Select(d => $"{Name(d.Repo)}: {d.Text}"));
        Toast(_root, text, error: failed.Count > 0, action: action);
    }

    // ---- Linking ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// Link repos, or a linked project's settings: its name, its repositories, and for each whether it starts right away
    /// in Run all or after another one is up. Null when cancelled.
    /// </summary>
    private async Task<LinkedProject?> LinkDialogAsync(LinkedProject? edit)
    {
        var p = P;
        var others = Links().Where(l => l.Id != edit?.Id).SelectMany(l => l.Repos).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var repos = _host.Settings.GitRepos().Distinct(StringComparer.OrdinalIgnoreCase).Where(r => !others.Contains(r))
            .OrderByDescending(r => edit?.Has(r) == true).ToList();
        var draft = new LinkedProject { Repos = edit is null ? [] : [.. edit.Repos], After = edit is null ? [] : new(edit.After) };
        if (edit is not null) draft.Id = edit.Id;
        var name = new TextBox { Header = "Name", PlaceholderText = "Schools", Text = edit?.Name ?? "" };
        var suggested = name.Text;
        var list = new StackPanel { Spacing = 6 };
        var body = new StackPanel { Spacing = 14, Width = 500 };
        body.Children.Add(name);
        body.Children.Add(new ScrollViewer { MaxHeight = 380, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = list });
        var dialog = new ContentDialog
        {
            XamlRoot = _root.XamlRoot,
            RequestedTheme = Theme.ElementTheme,
            Title = edit is null ? "Link repos" : "Edit " + edit.Name,
            Content = body,
            PrimaryButtonText = edit is null ? "Link" : "Save",
            SecondaryButtonText = edit is null ? "" : "Unlink",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        var pickers = new Dictionary<string, SearchPicker>(StringComparer.OrdinalIgnoreCase);
        void State()
        {
            dialog.IsPrimaryButtonEnabled = draft.Repos.Count >= LinkedProjects.Fewest && name.Text.Trim().Length > 0;
            foreach (var (repo, picker) in pickers)
            {
                var root = (FrameworkElement)picker.Root;
                root.Visibility = draft.Has(repo) && draft.Repos.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
                picker.Set([new SearchPicker.Choice("", "Starts right away"), .. draft.Repos.Where(r => r != repo && (draft.WaitsFor(repo) == r || draft.CanWait(repo, r))).Select(r => new SearchPicker.Choice(r, "After " + Name(r)))],
                    draft.WaitsFor(repo) ?? "");
            }
        }
        foreach (var repo in repos)
        {
            var on = new CheckBox { IsChecked = draft.Has(repo), MinWidth = 0, Padding = new Thickness(0) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(on, Name(repo));
            on.Click += (_, _) =>
            {
                if (on.IsChecked == true) draft.Repos.Add(repo);
                else
                {
                    draft.Repos.Remove(repo);
                    foreach (var k in draft.After.Where(a => a.Key == repo || a.Value == repo).Select(a => a.Key).ToList()) draft.After.Remove(k);
                }
                if (name.Text == suggested) name.Text = suggested = LinkedProjects.SuggestName(draft.Repos.Select(Name).ToList());
                State();
            };
            var starts = pickers[repo] = new SearchPicker("", "") { NoSearch = true, Placeholder = "Starts right away", GroupInLabel = false };
            starts.Changed += first =>
            {
                if (first.Length == 0) draft.After.Remove(repo);
                else draft.After[repo] = first;
                State();
            };
            var line = RepoLine(repo, "…", p.Text3, on, (FrameworkElement)starts.Root);
            list.Children.Add(line);
            _ = ShowRunCommandAsync(repo, (TextBlock)((StackPanel)((Grid)line.Child).Children[2]).Children[1]);
        }
        name.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = draft.Repos.Count >= LinkedProjects.Fewest && name.Text.Trim().Length > 0;
        State();
        var answer = await dialog.ShowAsync();
        if (answer == ContentDialogResult.None) return null;
        var saved = _host.Settings.LinkedProjects.Where(l => l.Id != draft.Id).ToList();
        if (answer == ContentDialogResult.Primary)
        {
            draft.Name = name.Text.Trim();
            var at = _host.Settings.LinkedProjects.FindIndex(l => l.Id == draft.Id);
            saved.Insert(at < 0 ? saved.Count : at, draft);
        }
        _host.SaveLinkedProjects(saved);
        Log.Write($"git linked: {(answer == ContentDialogResult.Primary ? $"saved {draft.Name}: {string.Join(", ", draft.Repos.Select(Name))}" : "unlinked " + edit!.Name)}");
        RefreshLink();
        ShowShortcuts();
        return answer == ContentDialogResult.Primary ? Links().FirstOrDefault(l => l.Id == draft.Id) : null;
    }

    /// <summary>The command ▶ runs in a repository, under its name in the link's settings.</summary>
    private async Task ShowRunCommandAsync(string repo, TextBlock at)
    {
        var s = ProjectOf(repo);
        try
        {
            var command = await Task.Run(() => Crew.Core.Projects.ProjectRuns.RunOf(s, s.RunCommand.Trim().Length > 0 ? null : GuessRunOf(repo, s)).Command);
            at.Text = command.Length > 0 ? command : "No run command yet";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { at.Text = "No run command yet"; }
    }
}
