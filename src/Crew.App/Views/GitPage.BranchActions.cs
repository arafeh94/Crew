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
    /// Delete branch (the branch menu): asks whether its copy on origin goes too, unless Settings → Git (or the dialog's
    /// Don't ask again) holds the answer and no commit would be lost. Commits on no other branch always ask.
    /// </summary>
    private async Task DeleteBranchAsync(string name)
    {
        if (_busy || _repo.Length == 0 || name == _current) return;
        var repo = _repo;
        if (_branches.FirstOrDefault(x => x.Name == name) is not { } b) return;
        var upstream = b.Upstream is not null && !b.UpstreamGone ? b.Upstream : null;
        int lostHere, lostBoth;
        try
        {
            lostHere = await Task.Run(() => _git.LostCommitsAsync(repo, name, null, CancellationToken.None));
            lostBoth = upstream is null ? lostHere : await Task.Run(() => _git.LostCommitsAsync(repo, name, upstream, CancellationToken.None));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Toast(_root, $"Couldn't delete {name}: {First(ex.Message)}", error: true);
            return;
        }
        var saved = _host.Settings.GitDeleteRemote;
        var remote = saved == GitDelete.Delete && upstream is not null;
        if (GitDelete.Asks(saved, remote ? lostBoth : lostHere))
        {
            if (await DeleteDialogAsync(name, upstream, lostHere, lostBoth) is not { } answer) return;
            remote = answer.Remote && upstream is not null;
            _host.SaveGitDelete(answer.DontAsk ? answer.Remote ? GitDelete.Delete : GitDelete.Keep : null, answer.Remote);
        }
        var where = remote ? GitWorkbench.SplitUpstream(upstream!).Remote : "";
        await RunAsync(remote ? $"Deleted {name} here and on {where}" : $"Deleted {name}", async ct =>
        {
            // The remote first: if it refuses (a protected branch, no rights), the branch is still here.
            if (remote) await Task.Run(() => _git.DeleteRemoteBranchAsync(repo, upstream!, ct));
            await Task.Run(() => _git.DeleteBranchAsync(repo, name, ct));
            if (_selBranch == name) _selBranch = null;
        });
    }

    /// <summary>The delete dialog (design D2): the branch goes here; a box for its copy on origin; Don't ask again.</summary>
    private async Task<(bool Remote, bool DontAsk)?> DeleteDialogAsync(string name, string? upstream, int lostHere, int lostBoth)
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
            Content = Labelled($"Also delete it on {remoteName}", $"{upstream} · gone for everyone"),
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
        body.Children.Add(Line("The branch is deleted on this PC.", 13.5, p.Text2));
        body.Children.Add(warning);
        body.Children.Add(remoteBox);
        body.Children.Add(dontAsk);
        var dialog = new ContentDialog
        {
            XamlRoot = _root.XamlRoot,
            RequestedTheme = Theme.ElementTheme,
            Title = $"Delete {name}?",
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
