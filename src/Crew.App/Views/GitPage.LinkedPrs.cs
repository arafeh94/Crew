using Crew.App.Services;
using Crew.Core.Git;
using Crew.Core.Settings;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Create PR and Delete branch for a branch several repositories of a linked project have: a pull request in each
/// one it has commits in, linked to each other, and the branch deleted in all of them at once.
/// </summary>
internal sealed partial class GitPage
{
    private readonly LinkedPrs _linkedPrs = new(new ProcessGitRunner(), new ProcessGitRunner("gh"));

    private static bool HasBranch(PartState s, string branch) => s.Branches.Any(b => b.Name == branch) || s.Remotes.Any(r => r.Branch == branch);

    /// <summary>The repositories of the open linked project the branch is in, here or on origin.</summary>
    private List<PartState> PartsWith(string branch) => _link is null ? [] : Parts().Where(s => HasBranch(s, branch)).ToList();

    private void CreateLinkedPrs(FrameworkElement anchor, string branch)
    {
        if (_link is not { } link) return;
        var p = P;
        var parts = PartsWith(branch);
        var repos = parts.Select(s => s.Repo).ToList();
        var key = (link.Tag, branch);
        var d = _prDrafts.GetValueOrDefault(key) ?? new PrDraft();
        _prDrafts[key] = d;
        // Into: the branches all of them have come first, the shared ones on top.
        var shared = SharedNames();
        var into = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var name in parts.SelectMany(s => s.Branches.Select(b => b.Name).Concat(s.Remotes.Select(r => r.Branch)).Distinct()).Where(n => n != branch)
                     .GroupBy(n => n).OrderByDescending(g => shared.Contains(g.Key)).ThenByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Select(g => g.Key))
            into.Items.Add(name);
        into.SelectedItem = d.Into is { } kept && into.Items.Contains(kept) ? kept : MainBranch() is { } main && into.Items.Contains(main) ? main : into.Items.FirstOrDefault();
        var issue = repos.Select(r => IssueOfBranch(r, branch)).FirstOrDefault(i => i is not null);
        var newest = parts.SelectMany(s => s.Branches).Where(b => b.Name == branch).OrderByDescending(b => b.At).FirstOrDefault();
        var title = new TextBox { Header = "Title", Text = d.Title ?? (issue is { } i ? IssueFlow.PrTitle(i.Key, i.Topic) : newest?.Subject ?? branch) };
        var body = new TextBox { Header = "Description", Text = d.Body ?? (issue is { } j ? $"Jira: {_host.Settings.IssueUrl(j.Key)}" : ""), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 110 };
        var draft = new CheckBox { Content = "Draft", IsChecked = d.Draft, MinWidth = 0 };
        var write = CrewButton(ClaudeIcon(), "Write with Claude");
        var create = CrewButton("", "Create PRs", primary: true);

        var head = new Grid { ColumnSpacing = 8 };
        foreach (var w in new[] { new GridLength(1, GridUnitType.Star), GridLength.Auto, new GridLength(1, GridUnitType.Star) }) head.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        var word = new TextBlock { Text = "into", Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(word, 1);
        Grid.SetColumn(into, 2);
        head.Children.Add(new TextBlock { Text = branch, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        head.Children.Add(word);
        head.Children.Add(into);

        var off = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var read = new Dictionary<string, PrPart>(StringComparer.OrdinalIgnoreCase);
        var ticks = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);
        var says = new Dictionary<string, TextBlock>(StringComparer.OrdinalIgnoreCase);
        var list = new StackPanel { Spacing = 6 };
        List<PrPart> Picked() => repos.Where(r => !off.Contains(r)).Select(r => read.GetValueOrDefault(r)).OfType<PrPart>().Where(x => x.Ready).ToList();
        void State()
        {
            foreach (var repo in repos)
            {
                var part = read.GetValueOrDefault(repo);
                ticks[repo].IsEnabled = part?.Ready == true;
                ticks[repo].IsChecked = part?.Ready == true && !off.Contains(repo);
                says[repo].Text = part?.Text ?? "\u2026";
            }
            var n = Picked().Count;
            create.IsEnabled = n > 0 && title.Text.Trim().Length > 0 && !_busy;
            write.IsEnabled = n > 0 && !d.Writing;
            Relabel(create, "", n > 1 ? $"Create {n} PRs" : "Create PR");
        }
        foreach (var repo in repos)
        {
            var tick = ticks[repo] = new CheckBox { MinWidth = 0, Padding = new Thickness(0) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tick, Name(repo));
            tick.Click += (_, _) =>
            {
                if (tick.IsChecked == true) off.Remove(repo);
                else off.Add(repo);
                State();
            };
            var line = RepoLine(repo, "\u2026", p.Text2, tick);
            says[repo] = (TextBlock)((StackPanel)((Grid)line.Child).Children[2]).Children[1];
            list.Children.Add(line);
        }
        var load = 0;
        async Task ReadAsync()
        {
            if (into.SelectedItem is not string target) return;
            var mine = ++load;
            read.Clear();
            State();
            await Task.WhenAll(repos.Select(async repo =>
            {
                PrPart part;
                try { part = await Task.Run(() => _linkedPrs.ReadAsync(repo, branch, target, CancellationToken.None)); }
                catch (Exception ex) when (ex is not OperationCanceledException) { part = new PrPart(repo, First(ex.Message), 0); }
                if (mine != load) return;
                read[repo] = part;
                State();
            }));
        }

        var foot = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { create, write, draft } };
        var flyout = IssuePage.PickerFlyout(FlyoutPlacementMode.BottomEdgeAlignedLeft);
        flyout.Content = new StackPanel
        {
            Width = 460, Spacing = 12,
            Children =
            {
                new TextBlock { Text = "Create pull requests", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1) },
                head, new ScrollViewer { MaxHeight = 220, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = list }, title, body, foot,
            },
        };
        void Keep() => (d.Into, d.Title, d.Body, d.Draft) = (into.SelectedItem as string, title.Text, body.Text, draft.IsChecked == true);
        d.Done = () =>
        {
            title.Text = d.Title ?? title.Text;
            body.Text = d.Body ?? body.Text;
            State();
        };
        flyout.Closed += (_, _) =>
        {
            Keep();
            d.Done = null;
        };
        into.SelectionChanged += (_, _) => _ = ReadAsync();
        title.TextChanged += (_, _) => State();
        write.Click += (_, _) =>
        {
            if (into.SelectedItem is not string target || d.Writing || Picked() is not { Count: > 0 } on) return;
            Keep();
            _ = WritePrAsync(anchor, on[0].Repo, branch, target, d, on.Select(x => x.Repo).ToList(), link.Tag);
            State();
        };
        create.Click += async (_, _) =>
        {
            if (into.SelectedItem is not string target || title.Text.Trim().Length == 0 || Picked() is not { Count: > 0 } on || _busy) return;
            var (name, text, asDraft) = (title.Text.Trim(), body.Text, draft.IsChecked == true);
            var already = read.Values.Select(x => x.Open).OfType<string>().ToList();
            flyout.Hide();
            await RunAsync("", async ct =>
            {
                var done = await Task.Run(() => _linkedPrs.CreateAsync(on, branch, target, name, text, asDraft, already, ct));
                Log.Write($"git linked: pull requests of {branch}: {string.Join(", ", done.Select(x => $"{Name(x.Part.Repo)} {x.Part.Text}"))}");
                foreach (var (part, url) in done)
                    if (url is not null) LinkPr(part.Repo, branch, PullRequests.NumberIn(url));
                if (done.All(x => x.Url is not null) && !d.Writing) _prDrafts.Remove(key);
                (string, Action)? action = done.Any(x => x.Url is null) ? ("Retry", () => CreateLinkedPrs(anchor.XamlRoot is not null ? anchor : _root, branch))
                    : done.Select(x => (x.Part.Repo, x.Url)).FirstOrDefault() is { Url: { } first } one ? ("Open", () => _openPr(one.Repo, PullRequests.NumberIn(first))) : null;
                Tell(done.Select(x => x.Part).ToList(), "No pull request was opened", action);
                _ = LoadPrsAsync("open", force: true);
            });
        };
        State();
        _ = ReadAsync();
        flyout.ShowAt(anchor);
    }

    // ---- Delete ---------------------------------------------------------------------------------------------------

    /// <summary>The repositories a branch can be deleted in: never a shared one, nor where it's checked out.</summary>
    private List<(string Repo, LocalBranch Branch)> DeletableIn(string name) => SharedNames().Contains(name) ? []
        : PartsWith(name).Select(s => (s.Repo, Branch: s.Branches.FirstOrDefault(b => b.Name == name)))
            .Where(x => x.Branch is { Worktree.Length: 0 } b && !b.Current).Select(x => (x.Repo, x.Branch!)).ToList();

    /// <summary>Delete in every repository: asked once, with what would be lost in all of them together.</summary>
    private async Task DeleteEverywhereAsync(string name)
    {
        if (_busy || _link is not { } link) return;
        var from = DeletableIn(name);
        if (from.Count == 0) return;
        string? Up(LocalBranch b) => Updatable(b) ? b.Upstream : null;
        int lostHere, lostBoth;
        try
        {
            var lost = await Task.WhenAll(from.Select(x => Task.Run(async () => (
                Here: await _git.LostCommitsAsync(x.Repo, name, null, CancellationToken.None),
                Both: await _git.LostCommitsAsync(x.Repo, name, Up(x.Branch), CancellationToken.None)))));
            (lostHere, lostBoth) = (lost.Sum(l => l.Here), lost.Sum(l => l.Both));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Toast(_root, $"Couldn't delete {name}: {First(ex.Message)}", error: true);
            return;
        }
        var ups = from.Count(x => Up(x.Branch) is not null);
        var saved = _host.Settings.GitDeleteRemote;
        var remote = saved == GitDelete.Delete && ups > 0;
        if (GitDelete.Asks(saved, remote ? lostBoth : lostHere))
        {
            FrameworkElement at = _branchRows.TryGetValue(name, out var row) ? row.Root : _root;
            if (await DeleteDialogAsync(at, $"{name} in {string.Join(", ", from.Select(x => Name(x.Repo)))}", many: false, from.Select(x => Up(x.Branch)).OfType<string>().FirstOrDefault(),
                    ups == 1 ? "in 1 repo" : $"in {ups} repos", lostHere, lostBoth) is not { } answer) return;
            remote = answer.Remote && ups > 0;
            _host.SaveGitDelete(answer.DontAsk ? answer.Remote ? GitDelete.Delete : GitDelete.Keep : null, answer.Remote);
        }
        if (_busy || _link?.Id != link.Id) return; // another action started while the dialog was open
        await RunAsync("", async ct =>
        {
            var done = await Task.Run(() => _linked.DeleteAsync(from.Select(x => (x.Repo, remote ? Up(x.Branch) : null)).ToList(), name, ct));
            Log.Write($"git linked: delete {name}: {string.Join(", ", done.Select(x => $"{Name(x.Repo)} {x.Text}"))}");
            if (_selBranch == name) _selBranch = null;
            Tell(done, "Nothing was deleted");
        });
    }
}
