using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Commit in a linked project: every repository with changes, each with its branch and its files ticked. One message
/// for all of them, or one each; a commit is made in each repository, on the branch it has checked out. A repository
/// still on a shared branch while the others are on another says so, and one click moves its changes there.
/// </summary>
internal sealed partial class GitPage
{
    private readonly Flyout _linkCommit = new() { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft, FlyoutPresenterStyle = BranchDropdown.Presenter(640, new Thickness(20, 16, 20, 16)) };
    private string _linkSummary = "", _linkBody = "";

    private async Task OpenLinkedCommitAsync()
    {
        if (_link is not { } link) return;
        var changes = new List<(string Repo, IReadOnlyList<WorkChange> Files)>();
        foreach (var r in await Task.WhenAll(link.Repos.Select(repo => Task.Run(async () =>
        {
            try { return (repo, Files: await _git.ChangesAsync(repo, CancellationToken.None)); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Write($"git linked: changes of {Name(repo)}: {First(ex.Message)}");
                return (repo, Files: (IReadOnlyList<WorkChange>)[]);
            }
        }))))
            if (r.Files.Count > 0) changes.Add(r);
        if (_link?.Id != link.Id) return;
        _linkCommit.Content = LinkedCommitPanel(changes);
        _linkCommit.ShowAt(_commitCell);
    }

    private StackPanel LinkedCommitPanel(IReadOnlyList<(string Repo, IReadOnlyList<WorkChange> Files)> changes)
    {
        var p = P;
        var panel = new StackPanel { Width = 520, Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = "Commit", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1) });
        if (changes.Count == 0)
        {
            panel.Children.Add(new TextBlock { Text = "No changes to commit.", FontSize = 13, Foreground = Theme.B(p.Text3) });
            return panel;
        }
        var off = changes.ToDictionary(c => c.Repo, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.OrdinalIgnoreCase);
        var own = new Dictionary<string, TextBox>(StringComparer.OrdinalIgnoreCase);
        var list = new StackPanel { Spacing = 10 };
        var summary = new TextBox { PlaceholderText = "Summary", Text = _linkSummary };
        var body = new TextBox { PlaceholderText = "Description", Text = _linkBody, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 64 };
        var each = new CheckBox { Content = "A message per repo", MinWidth = 0, FontSize = 13 };
        var commit = CrewButton("\uE73E", "Commit", primary: true);
        var push = CrewButton("\uE898", "Commit & push");
        List<WorkChange> Picked(string repo) => changes.First(c => c.Repo == repo).Files.Where(f => !off[repo].Contains(f.Path)).ToList();
        var states = new List<Action>();
        void State()
        {
            foreach (var s in states) s();
            var on = changes.Where(c => Picked(c.Repo).Count > 0).ToList();
            var said = each.IsChecked == true ? on.All(c => own[c.Repo].Text.Trim().Length > 0) : summary.Text.Trim().Length > 0;
            commit.IsEnabled = push.IsEnabled = on.Count > 0 && said && !_busy;
            Relabel(commit, "\uE73E", on.Count > 1 ? $"Commit {on.Count} repos" : "Commit");
        }

        // The branch most of them are on: a repository left on a shared one is offered it.
        var parts = Parts();
        var shared = SharedNames();
        var work = parts.Select(s => s.Current).Where(b => b.Length > 0 && !shared.Contains(b)).GroupBy(b => b).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
        foreach (var (repo, files) in changes)
        {
            var branch = _parts.GetValueOrDefault(repo)?.Current ?? "";
            var onShared = shared.Contains(branch);
            var all = new CheckBox { MinWidth = 0, Padding = new Thickness(0) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(all, "All of " + Name(repo));
            var count = new TextBlock { FontSize = 12, Foreground = Theme.B(p.Text3) };
            var group = new StackPanel { Spacing = 2 };
            group.Children.Add(RepoLine(repo, branch.Length > 0 ? branch : "no branch", onShared ? p.WarningText : p.Text2, all, count));
            if (onShared)
            {
                var text = new TextBlock { Text = $"{branch} is shared with everyone.", FontSize = 12.5, Foreground = Theme.B(p.WarningText), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
                var move = CrewButton(BranchIcon(), work is null ? "New branch" : "Use the same branch");
                move.HorizontalAlignment = HorizontalAlignment.Right;
                move.Click += (_, _) =>
                {
                    (_linkSummary, _linkBody) = (summary.Text, body.Text); // kept for when it opens again
                    _linkCommit.Hide();
                    if (work is null) NewBranch("");
                    else _ = MoveAndCommitAsync(repo, work);
                };
                var row = new Grid { ColumnSpacing = 10 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(move, 1);
                row.Children.Add(text);
                row.Children.Add(move);
                group.Children.Add(new Border { Background = Theme.Soft(p.WarningText), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 6, 8, 6), Margin = new Thickness(0, 4, 0, 2), Child = row });
            }
            var ticks = new List<(string Path, CheckBox Tick)>();
            foreach (var f in files)
            {
                var tick = new CheckBox { IsChecked = true, MinWidth = 0, Padding = new Thickness(0), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tick, f.Path);
                void Set(bool on)
                {
                    if (on) off[repo].Remove(f.Path);
                    else off[repo].Add(f.Path);
                    State();
                }
                tick.Click += (_, _) => Set(tick.IsChecked == true);
                var row = new ChangedFileRow(new FileLook(f.Path, f.Status, 0, 0), f.From is { } from ? $"{from} → {f.Path}" : f.Path, 0, false, () =>
                {
                    tick.IsChecked = tick.IsChecked != true;
                    Set(tick.IsChecked == true);
                }, tintName: true);
                var line = new Grid { ColumnSpacing = 2 };
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(row.Root, 1);
                line.Children.Add(tick);
                line.Children.Add(row.Root);
                group.Children.Add(line);
                ticks.Add((f.Path, tick));
            }
            var message = own[repo] = new TextBox { PlaceholderText = "Summary for " + Name(repo), Text = CommitSummary.Default(files), Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 0, 0) };
            message.TextChanged += (_, _) => State();
            group.Children.Add(message);
            all.Click += (_, _) =>
            {
                if (off[repo].Count == 0) off[repo].UnionWith(files.Select(f => f.Path));
                else off[repo].Clear();
                foreach (var (path, tick) in ticks) tick.IsChecked = !off[repo].Contains(path);
                State();
            };
            states.Add(() =>
            {
                var n = Picked(repo).Count;
                all.IsChecked = n == files.Count ? true : n == 0 ? false : null;
                count.Text = n == files.Count ? Count(n, "file") : $"{n} of {files.Count}";
            });
            list.Children.Add(group);
        }
        panel.Children.Add(new ScrollViewer { MaxHeight = 380, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = list });
        panel.Children.Add(summary);
        panel.Children.Add(body);
        each.Click += (_, _) =>
        {
            var on = each.IsChecked == true;
            summary.Visibility = body.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            foreach (var box in own.Values) box.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            State();
        };
        summary.TextChanged += (_, _) => State();
        async Task Go(bool pushToo)
        {
            var text = body.Text.Trim().Length > 0 ? summary.Text.Trim() + "\n\n" + body.Text.Trim() : summary.Text.Trim();
            var jobs = changes.Select(c => (c.Repo, Message: each.IsChecked == true ? own[c.Repo].Text.Trim() : text, Files: (IReadOnlyList<WorkChange>)Picked(c.Repo)))
                .Where(j => j.Files.Count > 0).ToList();
            if (jobs.Count == 0 || jobs.Any(j => j.Message.Length == 0) || _busy) return;
            (_linkSummary, _linkBody) = (summary.Text, body.Text);
            _linkCommit.Hide();
            await RunAsync("", async ct =>
            {
                var done = await Task.Run(() => _linked.CommitAsync(jobs, pushToo, ct));
                Log.Write($"git linked: commit: {string.Join(", ", done.Select(d => $"{Name(d.Repo)} {d.Text}"))}");
                if (done.All(d => d.Count > 0)) (_linkSummary, _linkBody) = ("", ""); // every commit was made: the message is used up
                var unpushed = done.Any(d => !d.Ok && d.Count > 0);
                (string, Action)? action = unpushed || !pushToo && done.All(d => d.Ok) ? (unpushed ? "Retry push" : "Push", () => _ = PushLinkAsync())
                    : done.Any(d => !d.Ok) ? ("Retry", () => _ = OpenLinkedCommitAsync()) : null;
                Tell(done, "Nothing to commit", action);
            });
        }
        commit.Click += (_, _) => _ = Go(pushToo: false);
        push.Click += (_, _) => _ = Go(pushToo: true);
        summary.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            if (CtrlHeld()) { if (commit.IsEnabled) _ = Go(pushToo: false); }
            else body.Focus(FocusState.Keyboard);
        };
        var foot = new Grid { ColumnSpacing = 8 };
        foreach (var w in new[] { new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) foot.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        Grid.SetColumn(push, 1);
        Grid.SetColumn(commit, 2);
        if (changes.Count > 1) foot.Children.Add(each);
        foot.Children.Add(push);
        foot.Children.Add(commit);
        panel.Children.Add(foot);
        State();
        return panel;
    }

    /// <summary>Use the same branch: the repository joins the others on their branch, its changes with it, and Commit opens again.</summary>
    private async Task MoveAndCommitAsync(string repo, string branch)
    {
        if (!_parts.TryGetValue(repo, out var s)) return;
        await SwitchLinkAsync(branch, from: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [repo] = s.Current });
        if (_parts.GetValueOrDefault(repo)?.Current == branch) await OpenLinkedCommitAsync();
    }

    private async Task PushLinkAsync()
    {
        if (_link is not { } link) return;
        await RunAsync("", async ct =>
        {
            var done = await Task.Run(() => _linked.PushAsync(link.Repos, ct));
            Tell(done, "Nothing to push", done.Any(d => !d.Ok) ? ("Retry", () => _ = PushLinkAsync()) : null);
        });
    }
}
