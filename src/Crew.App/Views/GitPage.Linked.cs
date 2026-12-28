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
/// showing one repository's commits; Files and Branches list all of them, a folder per repository. The top bar,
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
    private FontIcon _repoIcon = null!;

    private void ShowRepoCaption()
    {
        _repoCaption.Text = _link is null ? "CURRENT REPOSITORY" : "LINKED";
        _repoIcon.Glyph = _link is null ? "\uE8B7" : "\uE71B";
    }

    private IReadOnlyList<LinkedProject> Links() => LinkedProjects.Open(_host.Settings.LinkedProjects, _host.Settings.GitRepos());

    internal LinkedProject? LinkOf(string tag) => tag.StartsWith(LinkedProjects.Prefix, StringComparison.Ordinal) ? Links().FirstOrDefault(l => l.Tag == tag) : null;

    private static string Letters(string repo) => QuickSwitch.Initials(Name(repo));

    internal static BranchDropdown.RepoMark MarkOf(string repo) => new(repo, Letters(repo), Theme.Project(Name(repo)));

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
            SwitchTabsTo(repo);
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
            SwitchTabsTo(to);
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
        else SwitchTabsTo(_repo); // a repository joined or left: its tabs too
        ShowLink();
        ResetAssistant(); // its first repository may be another now, and the chat with it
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
        FollowAll();
        if (_branchDrop.IsOpen) FillBranches();
        // The open repository was switched outside Crew: the page reads it again, so what it shows is what's checked out.
        if (!_busy && _parts.GetValueOrDefault(_repo)?.Current is { Length: > 0 } now && now != _current) _ = RefreshAsync();
    }

    // ---- What shows -----------------------------------------------------------------------------------------------

    /// <summary>The top bar and the repositories' rows, for the linked project or for none.</summary>
    private void ShowLink()
    {
        WatchOthers();
        ShowRepoCaption();
        Repos();
        ShowTop();
        ResetAssistant(); // the chat is the linked project's, or this repository's
        ShowCommit();
        ShowParts();
        ShowRun();
        ShowStashes();
        ShowLinkPrs();
        ShowWorkChanges();
        if (_link is null) CloseAll();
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
        var (text, same) = LinkedGit.Describe(parts, Name);
        if (!_switching)
        {
            _branchCaption.Text = same ? $"BRANCH · ALL {parts.Count}" : "DIFFERENT BRANCHES";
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
        _parts[_repo] = s with { Changes = _changes.Count, Files = _changes };
        if (s.Changes != _changes.Count) ShowParts();
    }

    private void PartMenu(MenuFlyout menu, string repo)
    {
        menu.Items.Clear();
        var running = RunningOf(repo) is not null;
        menu.Items.Add(MenuItem(running ? "Reload" : "Run", running ? "\uE72C" : "\uE768", () => _ = RunRepoAsync(RunAnchor, repo)));
        menu.Items.Add(MenuItem("Stop", "\uE71A", () => _ = StopRunsAsync([repo]), enabled: running));
        if (UpAt.TryGetValue(repo, out var url) && running && url.Length > 0) menu.Items.Add(MenuItem("Open " + new Uri(url).Authority, "\uE774", () => _ = OpenRunPageAsync(repo, url)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("Switch branch", BranchIcon(), () => _branchDrop.OpenAt(_branchCell, repo)));
        menu.Items.Add(MenuItem("Open on its own", "\uE8A7", () => _ = OpenAloneAsync(repo)));
        menu.Items.Add(new MenuFlyoutSeparator());
        // What any folder's menu has.
        menu.Items.Add(MenuItem("New file", "\uE710", () => _ = InPartAsync(repo, () => NewItem("", folder: false, _dirHead))));
        menu.Items.Add(MenuItem("New folder", "\uE8F4", () => _ = InPartAsync(repo, () => NewItem("", folder: true, _dirHead))));
        menu.Items.Add(MenuItem("Paste", "\uE77F", () => _ = InPartAsync(repo, () => _ = PasteAsync("")), enabled: _clip is not null || ClipHasFiles()));
        menu.Items.Add(MenuItem("Search here", "\uE721", () => _ = InPartAsync(repo, () => OpenFind(here: true))));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("Show in Explorer", "\uE838", () => Reveal(repo, select: false)));
        menu.Items.Add(MenuItem("Open in terminal", "\uE756", () => OpenTerminalAt(repo, of: repo)));
        if (AgentApps.CodeExe() is not null) menu.Items.Add(MenuItem("Open in VS Code", "\uE943", () => OpenInCode(repo)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("Run tests", "\uE9D5", () => RunTests(repo)));
        menu.Items.Add(MenuItem("Stash", "\uE8F1", () => _ = StashLinkAsync([repo]), enabled: (repo == _repo ? _changes.Count : _parts.GetValueOrDefault(repo)?.Changes ?? 0) > 0));
        menu.Items.Add(MenuItem(ProjectSettingsView.TabName, ProjectSettingsView.Glyph, () => _ = OpenProjectTabAsync(repo)));
    }

    // ---- Branches -------------------------------------------------------------------------------------------------

    /// <summary>dev, uat, app and main (and the base branches in Settings): shared by everyone, first in the branch list.</summary>
    private IReadOnlyList<string> SharedNames() => new[] { "dev", "uat", "app", "main", "master" }.Concat(_host.Settings.BaseBranches).Distinct(StringComparer.Ordinal).ToList();

    private static string When(DateTimeOffset at, DateTimeOffset now) => Ago(at, now);

    /// <summary>The branch list as it opens: the repository's, or in a linked project every repository's.</summary>
    private void FillBranches()
    {
        if (_link is not null && Parts() is { Count: > 0 } parts)
        {
            _branchDrop.SetScopes([("", $"All {parts.Count}", null), .. parts.Select(s => (s.Repo, Name(s.Repo), (BranchDropdown.RepoMark?)MarkOf(s.Repo)))]);
            _branchDrop.Differ = parts.GroupBy(s => s.Current).OrderByDescending(g => g.Count())
                .Select(g => (g.Key, (IReadOnlyList<BranchDropdown.RepoMark>)g.Select(s => MarkOf(s.Repo)).ToList())).ToList();
            if (parts.FirstOrDefault(s => s.Repo == _branchDrop.Scope) is { } one) FillBranchesOf(one.Repo, one.Branches, one.Remotes, one.Current);
            else FillLinkedBranches(parts);
            return;
        }
        _branchDrop.SetScopes([]);
        _branchDrop.Differ = [];
        FillBranchesOf(_repo, _branches, _remotes, _current);
    }

    /// <summary>One repository's branches: the page's, or in a linked project the one picked in the list.</summary>
    private void FillBranchesOf(string repo, IReadOnlyList<LocalBranch> branches, IReadOnlyList<RemoteBranch> remotes, string current)
    {
        var now = DateTimeOffset.Now;
        static string Counts(LocalBranch b) => string.Join(" ", new[] { b.Ahead > 0 && !b.UpstreamGone ? $"↑{b.Ahead}" : "", b.Behind > 0 ? $"↓{b.Behind}" : "" }.Where(x => x.Length > 0));
        BranchDropdown.Row Local(LocalBranch b, string group) => new(b.Name, b.Name, group, When(b.At, now), Counts(b), b.Current, Last: b.Subject, At: b.At);
        var byName = branches.ToDictionary(b => b.Name);
        var shared = SharedNames().Where(byName.ContainsKey).ToList();
        var recent = (repo == _repo ? MostUsedBranches().Concat(_recent) : []).Prepend(current).Concat(branches.OrderByDescending(b => b.At).Select(b => b.Name)).Where(n => byName.ContainsKey(n) && !shared.Contains(n)).Distinct().Take(6).ToList();
        var rows = recent.Select(n => Local(byName[n], "Recent"))
            .Concat(branches.Where(b => !shared.Contains(b.Name) && !recent.Contains(b.Name)).OrderByDescending(b => b.At).Select(b => Local(b, "Others"))).ToList();
        var tracked = branches.Select(b => b.Upstream).OfType<string>().ToHashSet(StringComparer.Ordinal);
        rows.AddRange(remotes.Where(r => !tracked.Contains(r.Name) && !byName.ContainsKey(r.Branch))
            .Select(r => new BranchDropdown.Row(OriginTag + r.Name, r.Branch, "On origin", When(r.At, now), "", Origin: true, Last: r.Subject, At: r.At)));
        _branchDrop.Set(shared.Select(n => Local(byName[n], "")).ToList(), rows);
    }

    private void FillLinkedBranches(IReadOnlyList<PartState> parts)
    {
        var now = DateTimeOffset.Now;
        var all = LinkedGit.Branches(parts);
        var byName = all.ToDictionary(b => b.Name);
        BranchDropdown.Row Row(LinkedBranch b, string group) => new(b.Name, b.Name, group, When(b.At, now),
            Counts(b), parts.All(s => s.Current == b.Name), b.Local.Count == 0, b.Repos.ToList(), b.Subject, b.At);
        // One repository's counts; several: all of them together, as the top bar counts (each one's own are in its list).
        static string Counts(LinkedBranch b) => string.Join(" ", new[] { ("↑", b.Counts.Sum(c => c.Ahead)), ("↓", b.Counts.Sum(c => c.Behind)) }.Where(c => c.Item2 > 0).Select(c => c.Item1 + c.Item2));
        var shared = SharedNames().Where(n => byName.TryGetValue(n, out var b) && b.Local.Count > 0).ToList();
        var recent = parts.Select(s => s.Current).Concat(MostUsedBranches()).Concat(_recent).Concat(all.Where(b => b.Local.Count > 0).Select(b => b.Name))
            .Where(n => byName.ContainsKey(n) && !shared.Contains(n)).Distinct().Take(6).ToList();
        var rows = recent.Select(n => Row(byName[n], "Recent"))
            .Concat(all.Where(b => b.Local.Count > 0 && !shared.Contains(b.Name) && !recent.Contains(b.Name)).Select(b => Row(b, "Others")))
            .Concat(all.Where(b => b.Local.Count == 0).Select(b => Row(b, "On origin"))).ToList();
        _branchDrop.Set(shared.Select(n => Row(byName[n], "")).ToList(), rows, parts.Select(s => MarkOf(s.Repo)).ToList());
    }

    private void PickBranch(string tag)
    {
        if (_link is not null) _ = SwitchLinkAsync(tag.StartsWith(OriginTag, StringComparison.Ordinal) ? tag[(tag.IndexOf('/') + 1)..] : tag, only: _branchDrop.Scope is { Length: > 0 } one ? one : null); // the shown repository's own list, before the others were read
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
                if (moved.Any(m => m.Repo == _repo)) ShowCheckedOut(name);
                foreach (var m in moved) if (_memory.TryGetValue(m.Repo, out var kept)) kept.SelBranch = null; // opened next, it shows the new branch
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
    private static Border RepoLine(string repo, string text, string hex, FrameworkElement? before = null, FrameworkElement? after = null) =>
        RepoLine(repo, text, hex, before, after, out _, out _);

    private static Border RepoLine(string repo, string text, string hex, FrameworkElement? before, FrameworkElement? after, out TextBlock name, out TextBlock about)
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
        name = new TextBlock { Text = Name(repo), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis };
        about = new TextBlock { Text = text, FontSize = 12, Foreground = Theme.B(hex), TextTrimming = TextTrimming.CharacterEllipsis, Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed };
        Put(new StackPanel { Children = { name, about } }, 2);
        Put(after, 3);
        return new Border { Background = Theme.B(p.Card2), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 12, 8), Child = grid };
    }

    /// <summary>New branch from the list: in the repository, or in a linked project one name for its repositories.</summary>
    private void NewBranch(string typed)
    {
        if (_link is not null && Parts() is { Count: > 0 } parts) NewBranchWindow(parts, _branchCell, typed, (name, from) => _ = SwitchLinkAsync(name, from: from));
        else if (_current.Length > 0) NewBranchFrom(_current, _branchCell, typed);
    }

    /// <summary>
    /// New branch in the repository on screen, starting from <paramref name="start"/>; it's created and checked out, then
    /// <paramref name="made"/> hears its name.
    /// </summary>
    private void NewBranchFrom(string start, FrameworkElement at, string typed = "", Action<string>? made = null) =>
        NewBranchWindow([new PartState(_repo, _current, _branches, _remotes, _changes.Count, Files: _changes)], at, typed, (name, from) =>
            _ = RunAsync("Created and switched to " + name, async ct =>
            {
                await _git.CreateBranchAsync(_repo, name, from[_repo], ct);
                _selBranch = name;
                made?.Invoke(name);
            }), start);

    /// <summary>
    /// The New branch window: a name, typed or suggested, for the repositories ticked: those with changes, or all of them
    /// when none has any (only the one the branch list is on, when it is on one). Each says what happens to its changes,
    /// and from which branch it starts. A repository alone has nothing to tick, and starts from <paramref name="start"/>.
    /// </summary>
    private void NewBranchWindow(IReadOnlyList<PartState> parts, FrameworkElement at, string typed, Action<string, IReadOnlyDictionary<string, string>> create, string? start = null)
    {
        var alone = start is not null;
        var p = P;
        var flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
            {
                BasedOn = FlyoutBase(),
                Setters =
                {
                    new Setter(FrameworkElement.MaxWidthProperty, 640),
                    new Setter(Control.PaddingProperty, new Thickness(18)),
                    new Setter(Control.CornerRadiusProperty, new CornerRadius(12)),
                    new Setter(Control.BackgroundProperty, Theme.B(p.Card)),
                    new Setter(Control.BorderBrushProperty, Theme.B(p.Border)),
                },
            },
        };
        var ideas = Ideas(parts);
        var name = NameField(new TextBox { PlaceholderText = ideas.Count > 0 ? ideas[0].Name : "feature/my-change", Text = typed, IsSpellCheckEnabled = false });
        name.TextChanged += (_, _) =>
        {
            var kept = GitAgent.TypedBranch(name.Text);
            if (kept == name.Text) return;
            var caret = Math.Max(0, name.SelectionStart - (name.Text.Length - kept.Length));
            name.Text = kept;
            name.SelectionStart = Math.Min(caret, kept.Length);
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(name, "Branch name");
        var body = new StackPanel { Width = 442, Spacing = 16 };
        body.Children.Add(new TextBlock { Text = "New branch", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1) });
        var tab = AskBox.Key("Tab");
        (tab.HorizontalAlignment, tab.Margin, tab.IsHitTestVisible) = (HorizontalAlignment.Right, new Thickness(0, 0, 11, 0), false);
        body.Children.Add(new Grid { Children = { name, tab } });
        void Take(string idea)
        {
            name.Text = idea;
            name.Focus(FocusState.Programmatic);
            name.SelectionStart = idea.Length;
        }
        var offered = ideas.Select(i => IdeaRow(i, () => Take(i.Name))).ToList();
        if (offered.Count > 0)
        {
            var offers = new StackPanel { Spacing = 2 };
            foreach (var o in offered) offers.Children.Add(o.Root);
            body.Children.Add(new StackPanel
            {
                Spacing = 6,
                Children = { new TextBlock { Text = "Suggestions", FontSize = 12, FontWeight = FontWeights.Medium, Foreground = Theme.B(p.Text3) }, offers },
            });
        }
        // The one Tab takes while nothing is typed, then the one the name holds.
        void Offer()
        {
            var empty = name.Text.Length == 0;
            tab.Visibility = empty && ideas.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            for (var i = 0; i < offered.Count; i++) offered[i].Light(empty ? i == 0 : ideas[i].Name == name.Text);
        }
        name.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Tab || name.Text.Length > 0 || ideas.Count == 0
                || Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
            e.Handled = true;
            Take(ideas[0].Name);
        };
        var list = new StackPanel();
        body.Children.Add(new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = alone ? "Repository" : "Repositories", FontSize = 12, FontWeight = FontWeights.Medium, Foreground = Theme.B(p.Text3) },
                new Border { BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Child = list },
            },
        });
        var rows = new List<(string Repo, CheckBox On, SearchPicker From)>();
        // Solid once it can be pressed, plain grey until then.
        Button Foot(string label, double side) => new()
        {
            Content = new TextBlock { Text = label, FontSize = 13, FontWeight = FontWeights.SemiBold },
            Height = 32,
            MinHeight = 0,
            Padding = new Thickness(side, 0, side, 1),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6),
        };
        var none = Theme.B(p.Card2, 0);
        var go = Foot("Create", 18);
        Paint(go, Theme.B(p.Accent), Theme.B(p.AccentHover), Theme.B(p.AccentPressed), Theme.B(p.OnAccent), Theme.B(p.OnAccent), none, none, Theme.B(p.Card2), Theme.B(p.Text3));
        var changed = parts.Any(s => s.Changes > 0);
        void State() => go.IsEnabled = GitAgent.TypedBranch(name.Text, whole: true).Length > 0 && rows.Any(r => r.On.IsChecked == true);
        foreach (var s in parts)
        {
            var on = new CheckBox { IsChecked = alone || (_branchDrop.Scope.Length > 0 ? _branchDrop.Scope == s.Repo : s.Changes > 0 || !changed), MinWidth = 0, Padding = new Thickness(0) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(on, Name(s.Repo));
            var from = new SearchPicker("", "Find a branch")
            {
                GroupInLabel = false,
                Drawn = new TextBlock { Text = "from", FontSize = 12.5, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center },
            };
            from.Set(new[] { s.Current }.Concat(SharedNames()).Concat(s.Branches.Select(b => b.Name)).Where(n => s.Branches.Any(b => b.Name == n)).Distinct()
                .Select(n => new SearchPicker.Choice(n, n)).ToList(), start ?? s.Current);
            ((FrameworkElement)from.Root).MaxWidth = 220;
            rows.Add((s.Repo, on, from));
            var line = RepoLine(s.Repo, "No changes", p.Text3, alone ? null : on, (FrameworkElement)from.Root, out var repoName, out var about);
            (line.Background, line.CornerRadius, line.Padding) = (null, default, new Thickness(alone ? 2 : 12, 10, 10, 10)); // the gap after the tick stays without one; on the list's own card, a line between each two
            if (list.Children.Count > 0) list.Children.Add(new Border { Height = 1, Background = Theme.B(p.Border) });
            list.Children.Add(line);
            void Say()
            {
                repoName.Foreground = Theme.B(on.IsChecked == true ? p.Text1 : p.Text2);
                // From another branch than the one it is on they may not fit: that is asked after Create.
                if (s.Changes > 0) about.Text = Count(s.Changes, "changed file") + (from.Selected == s.Current ? s.Changes == 1 ? " comes along" : " come along" : "");
            }
            on.Click += (_, _) => { Say(); State(); };
            from.Changed += _ => Say();
            Say();
        }
        var cancel = Foot("Cancel", 14);
        Paint(cancel, none, Theme.B(p.Card2), Theme.B(p.Border), Theme.B(p.Text2), Theme.B(p.Text1), none, none);
        cancel.Click += (_, _) => flyout.Hide();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cancel, "Cancel");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(go, "Create");
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, go } });
        void Create()
        {
            var n = GitAgent.TypedBranch(name.Text, whole: true);
            var from = rows.Where(r => r.On.IsChecked == true && r.From.Selected.Length > 0).ToDictionary(r => r.Repo, r => r.From.Selected, StringComparer.OrdinalIgnoreCase);
            if (n.Length == 0 || from.Count == 0) return;
            flyout.Hide();
            create(n, from);
        }
        go.Click += (_, _) => Create();
        name.TextChanged += (_, _) => { State(); Offer(); };
        name.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            Create();
        };
        flyout.Content = body;
        flyout.Opened += (_, _) => { name.Focus(FocusState.Programmatic); name.SelectionStart = name.Text.Length; };
        State();
        Offer();
        flyout.ShowAt(at);
    }

    /// <summary>Names for a new branch, from what is already here: the open chat, its issue and the uncommitted changes.</summary>
    private IReadOnlyList<BranchIdea> Ideas(IReadOnlyList<PartState> parts)
    {
        var chat = Thread(_threadId);
        if (chat?.ParentId is { } parent) chat = Thread(parent); // an agent's work is its conversation's
        (string, string, string?)? issue = null;
        if (chat?.IssueKey is { } key)
        {
            var known = _host.CachedIssue(key)?.Issue;
            issue = (key, known?.Summary ?? IssueFlow.Topic(key, chat.Title), known?.Type);
        }
        var title = chat is { IssueKey: null, Turns.Count: > 0 } && !ThreadTitles.Needs(chat) ? chat.Title : null;
        return BranchIdeas.For(issue, title, _linkSummary, [.. parts.SelectMany(s => s.Files ?? [])],
            [.. parts.SelectMany(s => s.Branches.Select(b => b.Name).Concat(s.Remotes.Select(r => r.Branch)))]);
    }

    /// <summary>A suggested name and where it comes from; <c>Light</c> marks the one that is taken next, or is taken.</summary>
    private static (FrameworkElement Root, Action<bool> Light) IdeaRow(BranchIdea idea, Action take)
    {
        var p = P;
        var icon = BranchIcon();
        var back = new Border { Background = Theme.B(p.Card2), CornerRadius = new CornerRadius(6) };
        var words = new TextBlock { Text = idea.Name, FontSize = 13, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var from = new TextBlock { Text = idea.From, FontSize = 12, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
        var line = new Grid { ColumnSpacing = 10 };
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) line.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        Grid.SetColumn(words, 1);
        Grid.SetColumn(from, 2);
        line.Children.Add(icon);
        line.Children.Add(words);
        line.Children.Add(from);
        var press = new Button
        {
            Content = line,
            Height = 32,
            MinHeight = 0,
            Padding = new Thickness(10, 0, 12, 0),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        var none = Theme.B(p.Card2, 0);
        Paint(press, none, Theme.B(p.Card2), Theme.B(p.Border), Theme.B(p.Text1), Theme.B(p.Text1), none, none);
        press.Click += (_, _) => take();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(press, $"{idea.Name}, {idea.From}");
        return (new Grid { Children = { back, press } }, on =>
        {
            back.Opacity = on ? 1 : 0;
            icon.Foreground = Theme.B(on ? p.AccentText : p.Text3);
        });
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

    /// <summary>Stash in a linked project: every repository's changes are put aside, each in its own repository.</summary>
    private Task StashLinkAsync(IReadOnlyList<string> repos) => RunAsync("", async ct =>
    {
        var done = await Task.Run(() => _linked.StashAsync(repos, ct));
        Log.Write($"git linked: stash: {string.Join(", ", done.Select(d => $"{Name(d.Repo)} {d.Text}"))}");
        Tell(done, "Nothing to stash: no uncommitted changes", done.Any(d => d.Ok && d.Count > 0) ? ("Show", ShowStashMenu) : null);
    });

    /// <summary>Pull all branches in a linked project: every repository's, side by side; a branch that would conflict is skipped and said.</summary>
    private async Task PullAllLinkAsync(LinkedProject link)
    {
        _pullAll.IsEnabled = false;
        try
        {
            await RunAsync("", async ct =>
            {
                var done = await Task.Run(() => Task.WhenAll(link.Repos.Select(async repo =>
                {
                    try
                    {
                        var all = await _git.PullAllAsync(repo, ct);
                        var pulled = all.Count(r => r.Outcome == PullOutcome.Pulled);
                        var skipped = all.Where(r => r.Outcome == PullOutcome.Skipped).ToList();
                        var said = new[] { pulled > 0 ? $"pulled {pulled} branch{(pulled == 1 ? "" : "es")}" : "", skipped.Count > 0 ? "skipped " + string.Join(", ", skipped.Select(s => $"{s.Branch} ({s.Reason})")) : "" };
                        return (Part: new PartResult(repo, true, string.Join(", ", said.Where(x => x.Length > 0)), pulled + skipped.Count), All: (IReadOnlyList<BranchPull>?)all);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException) { return (Part: new PartResult(repo, false, First(ex.Message)), All: (IReadOnlyList<BranchPull>?)null); }
                })));
                if (done.FirstOrDefault(d => d.Part.Repo == _repo).All is { } own) _lastPullAll = own;
                Log.Write($"git linked: pull all {link.Name}: {string.Join(", ", done.Select(d => $"{Name(d.Part.Repo)} {d.Part.Text}"))}");
                Tell(done.Select(d => d.Part).ToList(), "Every branch is up to date");
            });
        }
        finally { _pullAll.IsEnabled = true; }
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
        var commands = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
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
            var set = CrewButton("", "Set", text: true);
            set.Visibility = Visibility.Collapsed;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(set, "Set the run command of " + Name(repo));
            var line = RepoLine(repo, "…", p.Text3, on, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { set, (FrameworkElement)starts.Root } });
            list.Children.Add(line);
            var words = (StackPanel)((Grid)line.Child).Children[2];
            set.Click += (_, _) =>
            {
                // Typed in its place; saved in the repository's own settings with the dialog.
                var box = new TextBox { PlaceholderText = "npm run dev", FontSize = 12, Margin = new Thickness(0, 4, 0, 0) };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, "Run command of " + Name(repo));
                box.TextChanged += (_, _) => commands[repo] = box.Text.Trim();
                words.Children[1].Visibility = set.Visibility = Visibility.Collapsed;
                words.Children.Add(box);
                box.Focus(FocusState.Programmatic);
            };
            _ = ShowRunCommandAsync(repo, (TextBlock)words.Children[1], set);
        }
        name.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = draft.Repos.Count >= LinkedProjects.Fewest && name.Text.Trim().Length > 0;
        State();
        var answer = await dialog.ShowAsync();
        if (answer == ContentDialogResult.None) return null;
        var saved = _host.Settings.LinkedProjects.Where(l => l.Id != draft.Id).ToList();
        if (answer == ContentDialogResult.Primary)
        {
            draft.Name = name.Text.Trim();
            // Its chat is kept with the first one: that stays first, also when it was unticked and ticked again.
            if (edit is not null && draft.Repos.FirstOrDefault(r => r.Equals(edit.Repos[0], StringComparison.OrdinalIgnoreCase)) is { } home)
            {
                draft.Repos.Remove(home);
                draft.Repos.Insert(0, home);
            }
            var at = _host.Settings.LinkedProjects.FindIndex(l => l.Id == draft.Id);
            saved.Insert(at < 0 ? saved.Count : at, draft);
            foreach (var (repo, command) in commands.Where(c => c.Value.Length > 0 && draft.Has(c.Key)))
            {
                ProjectOf(repo).RunCommand = command;
                if (!Runs.Save(repo)) Toast(_root, $"Couldn't save the run command of {Name(repo)}", error: true);
            }
        }
        _host.SaveLinkedProjects(saved);
        Log.Write($"git linked: {(answer == ContentDialogResult.Primary ? $"saved {draft.Name}: {string.Join(", ", draft.Repos.Select(Name))}" : "unlinked " + edit!.Name)}");
        RefreshLink();
        ShowShortcuts();
        return answer == ContentDialogResult.Primary ? Links().FirstOrDefault(l => l.Id == draft.Id) : null;
    }

    /// <summary>The command ▶ runs in a repository, under its name in the link's settings.</summary>
    private async Task ShowRunCommandAsync(string repo, TextBlock at, Button set)
    {
        var s = ProjectOf(repo);
        try
        {
            var command = await Task.Run(() => Crew.Core.Projects.ProjectRuns.RunOf(s, s.RunCommand.Trim().Length > 0 ? null : GuessRunOf(repo, s)).Command);
            at.Text = command.Length > 0 ? command : "No run command yet";
            set.Visibility = command.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { at.Text = "No run command yet"; }
    }
}
