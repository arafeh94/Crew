using Crew.App.Services;
using Crew.Core.Git;
using Crew.Core.Settings;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>The Git tab's branch actions beyond switching: delete a branch (and its copy on origin), check out one from origin.</summary>
internal sealed partial class GitPage
{
    /// <summary>A remote branch's tag in the branch list's Origin tab, when picking it checks it out.</summary>
    private const string OriginTag = "origin:";

    /// <summary>
    /// Delete in the branch menu, for one branch or several picked ones: asks whether their copies on origin go too,
    /// unless Settings → Git (or the dialog's Don't ask again) holds the answer and no commit would be lost. Commits on
    /// no other branch always ask. The branch checked out here or in another worktree is never deleted.
    /// </summary>
    private async Task DeleteBranchesAsync(IReadOnlyList<string> names)
    {
        if (_busy || _repo.Length == 0) return;
        var repo = _repo;
        var list = _branches.Where(b => names.Contains(b.Name) && Deletable(b)).ToList();
        if (list.Count == 0) return;
        var ups = list.ToDictionary(b => b.Name, b => Updatable(b) ? b.Upstream : null);
        var names2 = list.Select(b => b.Name).ToList();
        var upstreamsAll = ups.Values.OfType<string>().ToList();
        int lostHere, lostBoth;
        try
        {
            // Two git calls whatever the count (they ran per branch, one after another: a minute for 15 branches).
            var here = Task.Run(() => _git.LostCommitsAsync(repo, names2, [], CancellationToken.None));
            var both = upstreamsAll.Count == 0 ? here : Task.Run(() => _git.LostCommitsAsync(repo, names2, upstreamsAll, CancellationToken.None));
            (lostHere, lostBoth) = (await here, await both);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Toast(_root, $"Couldn't delete {(list.Count == 1 ? list[0].Name : "the branches")}: {First(ex.Message)}", error: true);
            return;
        }
        var upstreams = ups.Values.OfType<string>().ToList();
        var what = list.Count == 1 ? list[0].Name : $"{list.Count} branches";
        var saved = _host.Settings.GitDeleteRemote;
        var remote = saved == GitDelete.Delete && upstreams.Count > 0;
        if (GitDelete.Asks(saved, remote ? lostBoth : lostHere))
        {
            var remoteSub = upstreams.Count == 1 ? upstreams[0] : $"{upstreams.Count} branches on it";
            if (await DeleteDialogAsync(what, list.Count > 1, upstreams.FirstOrDefault(), remoteSub, lostHere, lostBoth) is not { } answer) return;
            remote = answer.Remote && upstreams.Count > 0;
            _host.SaveGitDelete(answer.DontAsk ? answer.Remote ? GitDelete.Delete : GitDelete.Keep : null, answer.Remote);
        }
        var where = remote ? GitWorkbench.SplitUpstream(upstreams[0]).Remote : "";
        if (_busy || repo != _repo) return; // another action started while the dialog was open
        // Each row says where it is (design S5): Deleting, then Deleted, then it leaves; one git kept says Kept.
        ShowRowState(names2, RowState.Deleting);
        await RunAsync(remote ? $"Deleted {what} here and on {where}" : $"Deleted {what}", async ct =>
        {
            // The remote first: if it refuses (a protected branch, no rights), the branches are still here. One push per
            // remote and one local delete for all of them.
            if (remote) await Task.Run(() => _git.DeleteRemoteBranchesAsync(repo, upstreams, ct));
            await Task.Run(() => _git.DeleteBranchesAsync(repo, names2, ct));
            if (_selBranch is { } sel && names2.Contains(sel)) _selBranch = null;
            ShowRowState(names2, RowState.Deleted);
            await Task.Delay(900, ct); // the ticks show a moment, then the read after the action takes the rows away
        });
        // Rows still here after the read: git refused them (an error toast said why). Kept shows a few seconds.
        var kept = names2.Where(_branchRows.ContainsKey).ToList();
        if (kept.Count == 0) return;
        ShowRowState(kept, RowState.Kept);
        await Task.Delay(5000);
        ShowRowState(kept.Where(_branchRows.ContainsKey), RowState.None);
    }

    /// <summary>
    /// Update in the branch menu: pulls the branches from origin as Pull all does (fast-forward, or a merge commit
    /// made without touching a working copy); one that would conflict, has uncommitted changes or is open in another
    /// worktree is left as it was and named in the toast.
    /// </summary>
    private async Task UpdateBranchesAsync(IReadOnlyList<string> names)
    {
        if (_busy || _repo.Length == 0 || names.Count == 0) return;
        var repo = _repo;
        _busy = true;
        try
        {
            var results = await Task.Run(() => _git.PullAllAsync(repo, CancellationToken.None, names.ToHashSet()));
            Log.Write($"git: update {Name(repo)}: " + string.Join(", ", results.Select(r => $"{r.Branch} {r.Outcome}{(r.Reason is { } why ? " " + why : "")}")));
            var pulled = results.Where(r => r.Outcome == PullOutcome.Pulled).ToList();
            var skipped = results.Where(r => r.Outcome == PullOutcome.Skipped).ToList();
            string text;
            if (results.Count == 1)
            {
                var r = results[0];
                text = r.Outcome switch
                {
                    PullOutcome.Pulled => $"Updated {r.Branch}: {r.Commits} commit{(r.Commits == 1 ? "" : "s")} from origin",
                    PullOutcome.UpToDate => $"{r.Branch} is already up to date",
                    _ => $"Couldn't update {r.Branch}: {r.Reason}",
                };
            }
            else text = (pulled.Count == 0 ? "Every branch is up to date" : $"Updated {pulled.Count} branch{(pulled.Count == 1 ? "" : "es")}")
                + (skipped.Count == 0 ? "" : " · skipped " + string.Join(", ", skipped.Select(s => $"{s.Branch} ({s.Reason})")));
            if (skipped.Count > 0)
                Toast(_root, text, error: skipped.Count == results.Count,
                    action: ("Ask Claude", () => Ask($"Update skipped {string.Join(", ", skipped.Select(s => s.Branch))}. Why, and what should I do?")));
            else Toast(_root, text);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("git update", ex);
            Toast(_root, "Update failed: " + First(ex.Message), error: true);
        }
        finally { _busy = false; }
        await RefreshAsync();
    }

    /// <summary>The delete dialog (design D2): the branches go here; a box for their copies on origin; Don't ask again.</summary>
    private async Task<(bool Remote, bool DontAsk)?> DeleteDialogAsync(string what, bool many, string? upstream, string remoteSub, int lostHere, int lostBoth)
    {
        var p = P;
        var s = _host.Settings;
        TextBlock Line(string text, double size, string hex, bool bold = false) => new()
        {
            Text = text, FontSize = size, Foreground = Theme.B(hex), TextWrapping = TextWrapping.Wrap,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        };
        StackPanel Labelled(string label, string sub) => new() { Spacing = 2, Children = { Line(label, 13.5, p.Text1, bold: true), Line(sub, 12, p.Text3) } };

        var lostText = Line("", 13, p.Text1);
        var warning = new Border
        {
            Background = Theme.Soft(p.WarningText),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 10),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Children = { new FontIcon { Glyph = "\uE7BA", FontSize = 14, Foreground = Theme.B(p.WarningText) }, lostText },
            },
        };
        lostText.MaxWidth = 400;
        var remoteName = upstream is null ? "" : GitWorkbench.SplitUpstream(upstream).Remote;
        var remoteBox = new CheckBox
        {
            Content = Labelled($"Also delete {(many ? "them" : "it")} on {remoteName}", $"{remoteSub} · gone for everyone"),
            IsChecked = s.GitDeleteRemote == GitDelete.Delete || (s.GitDeleteRemote == GitDelete.Ask && s.GitDeleteRemoteLast),
            Visibility = upstream is null ? Visibility.Collapsed : Visibility.Visible,
        };
        var dontAsk = new CheckBox
        {
            Content = Labelled("Don't ask again", "Your choice becomes the default. Change it in Settings → Git."),
            IsChecked = s.GitDeleteRemote is GitDelete.Delete or GitDelete.Keep,
        };
        void ShowLost()
        {
            var lost = upstream is not null && remoteBox.IsChecked == true ? lostBoth : lostHere;
            warning.Visibility = lost > 0 ? Visibility.Visible : Visibility.Collapsed;
            lostText.Text = $"{lost} commit{(lost == 1 ? " isn't" : "s aren't")} on any other branch: deleting loses {(lost == 1 ? "it" : "them")}.";
        }
        remoteBox.Checked += (_, _) => ShowLost();
        remoteBox.Unchecked += (_, _) => ShowLost();
        ShowLost();

        var body = new StackPanel { Spacing = 14, MaxWidth = 460 };
        body.Children.Add(Line(many ? "The branches are deleted on this PC." : "The branch is deleted on this PC.", 13.5, p.Text2));
        body.Children.Add(warning);
        body.Children.Add(remoteBox);
        body.Children.Add(dontAsk);
        var dialog = new ContentDialog
        {
            XamlRoot = _root.XamlRoot,
            RequestedTheme = Theme.ElementTheme,
            Title = $"Delete {what}?",
            Content = body,
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        return (remoteBox.IsChecked == true, dontAsk.IsChecked == true);
    }

    /// <summary>The branch list's Origin tab: a branch only on origin becomes a local one tracking it, then the switch runs as any other.</summary>
    private async Task CheckOutAsync(string remoteName)
    {
        if (_busy || _repo.Length == 0) return;
        var repo = _repo;
        if (_remotes.FirstOrDefault(r => r.Name == remoteName) is not { } r) return;
        if (_branches.All(b => b.Name != r.Branch))
        {
            try { await Task.Run(() => _git.TrackAsync(repo, r, CancellationToken.None)); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Toast(_root, $"Couldn't check out {r.Branch}: {First(ex.Message)}", error: true);
                return;
            }
        }
        await SwitchAsync(r.Branch);
        if (_current != r.Branch) await RefreshAsync(); // the switch was cancelled: the new branch still shows in the list
    }

    /// <summary>
    /// The Origin tab's rows: the branches only on origin first (Check out makes them local), then the ones this PC
    /// also has (a click switches to the local one).
    /// </summary>
    private IEnumerable<SearchPicker.Choice> OriginChoices(DateTimeOffset now)
    {
        // Several local branches can track one remote branch (uat and uat-2 both on origin/uat): the one named like it
        // wins, else the first.
        var tracked = _branches.Where(b => b.Upstream is not null).GroupBy(b => b.Upstream!)
            .ToDictionary(g => g.Key, g => (g.FirstOrDefault(b => g.Key.EndsWith("/" + b.Name, StringComparison.Ordinal)) ?? g.First()).Name);
        var local = _branches.Select(b => b.Name).ToHashSet();
        string Sub(RemoteBranch r)
        {
            var ago = Ago(r.At, now);
            var when = ago.Length == 0 ? "" : ago == "now" ? "last commit just now" : char.IsDigit(ago[0]) ? $"last commit {ago} ago" : $"last commit {ago}";
            return string.Join(" · ", new[] { when, r.Author }.Where(x => x.Length > 0));
        }
        static IconElement Cloud() => new FontIcon { Glyph = "\uE753", FontSize = 14 };
        var rows = _remotes.Select(r => (r, Mine: tracked.TryGetValue(r.Name, out var mine) ? mine : local.Contains(r.Branch) ? r.Branch : null)).ToList();
        foreach (var (r, _) in rows.Where(x => x.Mine is null))
            yield return new SearchPicker.Choice(OriginTag + r.Name, r.Name, "Only on origin", Sub: Sub(r), Icon: Cloud, Tab: 1, Action: "Check out");
        foreach (var (r, mine) in rows.Where(x => x.Mine is not null))
            yield return new SearchPicker.Choice(mine!, r.Name, "Also on this PC", "on this PC", Sub(r), Cloud, Tab: 1);
    }
}
