using Crew.App.Services;
using Crew.Core.Board;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Diff tab in PR mode (opened from the Pull Requests page): one pull request, fetched to refs/crew/pr/n and
/// compared from where it left its base, with a header of its own (back link, title, branches, reviewers, conflicts)
/// and Merge through the shared merge dialog. No Jira issue is involved.
/// </summary>
public sealed partial class DiffPage
{
    /// <summary>The PR's newest commit on this PC, for the right side's header.</summary>
    private string? _headSha;
    private bool _prMerged;
    /// <summary>The target branch pill; reads "merged into …" after a merge.</summary>
    private readonly Border _target = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _prFiles = Dim("");
    private readonly TextBlock _openTalks = Dim("");
    /// <summary>Shown in the Pull Requests page's side panel: Open in tab and close instead of the back link.</summary>
    private readonly (Action OpenInTab, Action Close)? _inPanel;

    /// <summary>
    /// The page it's on can give it the whole page (the Git tab: the branches and Ask Claude step aside): its ⤢ then
    /// does that, and ⤡ gives the room back, instead of opening a tab.
    /// </summary>
    private readonly Action<bool>? _fullScreen;
    private bool _fullOn;

    private static string RepoNameOf(string repoPath) => System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(repoPath));

    private static TextBlock Dim(string text) => new()
    {
        Text = text,
        FontSize = 13,
        Foreground = Theme.B(Theme.Current.Text2),
        VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
        TextWrapping = TextWrapping.NoWrap,
    };

    /// <summary>A Jira issue key in a pull request's title.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"(?<![A-Za-z0-9])[A-Z][A-Z0-9]+-[0-9]+(?![0-9])")]
    private static partial System.Text.RegularExpressions.Regex TitleKey();

    /// <summary>Two lines: ‹ "#n · title" labels; repo · ⎇ head → target · by · files · +/− · updated · reviewers · conflicts · conversations.</summary>
    private UIElement PrHeader(PrDetails pr)
    {
        var p = Theme.Current;
        var n = pr.Pr.Number;
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        var back = new Button
        {
            Content = new FontIcon { Glyph = "\uE76B", FontSize = 12 },
            Padding = new Thickness(7, 6, 7, 6),
            Margin = new Thickness(-8, 0, 4, 0),
            MinHeight = 0,
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(4),
        };
        Paint(back, clear, Theme.B(p.Card2), Theme.B(p.Border), Theme.B(p.Text2), Theme.B(p.Text1), clear, clear);
        AutomationProperties.SetName(back, "Back to Pull Requests");
        back.Click += (_, _) => App.OpenPullRequests();

        // Draft and the PR's labels, after its title.
        var tags = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        if (pr.Pr.Draft) tags.Children.Add(MergeDialog.Pill("Draft", Theme.B(p.Card2), Theme.B(p.Text2)));
        foreach (var l in pr.Labels) tags.Children.Add(MergeDialog.Pill(l, Theme.B(p.Card2), Theme.B(p.Text2), caps: false));
        tags.Visibility = tags.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var title = Text("", "TitleTextBlockStyle");
        title.Inlines.Clear(); // Text("") leaves an empty run
        title.TextWrapping = TextWrapping.NoWrap;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.FontSize = 20; // one compact line: the diff below is what this page is for
        title.VerticalAlignment = VerticalAlignment.Center;
        title.Inlines.Add(new Run { Text = $"#{n}", Foreground = Theme.B(p.Text2), FontWeight = FontWeights.Normal });
        title.Inlines.Add(new Run { Text = " · " });
        // Issue keys in the title ("INSTRUCT-1091: …") in the accent colour: a click opens the issue popup under the title.
        var at = 0;
        foreach (System.Text.RegularExpressions.Match m in TitleKey().Matches(pr.Pr.Title))
        {
            if (m.Index > at) title.Inlines.Add(new Run { Text = pr.Pr.Title[at..m.Index] });
            var key = m.Value;
            var link = new Hyperlink { Foreground = Theme.B(p.AccentText), UnderlineStyle = UnderlineStyle.None };
            link.Inlines.Add(new Run { Text = key });
            AutomationProperties.SetName(link, "Open " + key);
            link.Click += (_, _) => IssueDialog.Show(title, key);
            title.Inlines.Add(link);
            at = m.Index + m.Length;
        }
        if (at < pr.Pr.Title.Length) title.Inlines.Add(new Run { Text = pr.Pr.Title[at..] });
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);

        _target.Child = MergeDialog.BranchPill(pr.Pr.Base);
        var head = HeadBranch(pr);
        var adds = Dim("+" + pr.Additions);
        adds.FontFamily = Mono;
        adds.Foreground = Theme.B(Theme.TextOn(p.Success));
        var dels = Dim("−" + pr.Deletions);
        dels.FontFamily = Mono;
        dels.Foreground = Theme.B(Theme.TextOn(p.Critical));
        var meta = new PullRequestsPage.ShrinkRow
        {
            Shrink = 1,
            Spacing = 8,
            Children =
            {
                MergeDialog.RepoChip(RepoNameOf(pr.Repo)), head, Dim("→"), _target, Dim("·"), Dim("by " + pr.Pr.Author), Dim("·"),
                _prFiles, Dim("·"), adds, dels, Dim("·"), Dim("updated " + BoardView.Ago(pr.UpdatedAt, DateTimeOffset.Now)),
            },
        };

        // Second line: the facts above, then reviewers, conflicts and conversations; it wraps only when the window is narrow.
        var reviewers = new PullRequestsPage.WrapRow { Spacing = 10, LineSpacing = 4, Margin = new Thickness(0, 2, 0, 0) };
        reviewers.Children.Add(meta);
        reviewers.Children.Add(Dim("·"));
        if (pr.Reviewers.Count == 0) reviewers.Children.Add(Dim("No reviewer"));
        foreach (var r in pr.Reviewers)
        {
            var name = Dim(r.Login);
            name.Foreground = Theme.B(p.Text1);
            reviewers.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { WindowHelpers.Avatar(r.Login, 20), name, MergeDialog.ReviewPill(r.State) },
            });
        }
        reviewers.Children.Add(Dim("·"));
        var (glyph, text, color) = pr.Mergeable switch
        {
            "MERGEABLE" => ("\uE73E", "No conflicts", Theme.TextOn(p.Success)),
            "CONFLICTING" => ("\uE7BA", $"Conflicts with {pr.Pr.Base}", Theme.TextOn(p.Critical)),
            _ => ("\uE823", "Checking for conflicts", p.Text2),
        };
        if (Conflicting(pr)) reviewers.Children.Add(ConflictChip(glyph, text, color)); // a click lists the conflicting files
        else
        {
            var conflicts = Dim(text);
            conflicts.Foreground = Theme.B(color);
            reviewers.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { new FontIcon { Glyph = glyph, FontSize = 13, Foreground = Theme.B(color), VerticalAlignment = VerticalAlignment.Center }, conflicts },
            });
        }
        reviewers.Children.Add(Dim("·"));
        reviewers.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { new FontIcon { Glyph = "\uE90A", FontSize = 13, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center }, _openTalks },
        });

        var refresh = IconButton("\uE72C", "Refresh");
        refresh.Click += async (_, _) => await LoadAsync();
        var github = IconButton("\uE774", "Open on GitHub");
        github.Click += async (_, _) => { if (Uri.TryCreate(pr.Pr.Url, UriKind.Absolute, out var url)) await OpenLinkAsync(url); };
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Top, Children = { refresh, github } };
        PanelButtons(tools);
        if (_inPanel is not null) title.FontSize = 17;

        var header = new Grid { Padding = _inPanel is null ? new Thickness(24, 8, 24, 6) : new Thickness(16, 8, 12, 4), ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // First line: ‹ (back to the list), "#n · title" (trimmed when long), the PR's labels.
        var top = new PullRequestsPage.ShrinkRow { Shrink = 1, Spacing = 0, Children = { back, title, tags } };
        if (_inPanel is not null) { top.Children.Remove(back); top.Shrink = 0; } // the list is right there
        var lines = new StackPanel { Spacing = 2, Children = { top, reviewers } };
        header.Children.Add(lines);
        Grid.SetColumn(tools, 1);
        header.Children.Add(tools);
        ShowOpenTalks();
        return header;
    }

    /// <summary>
    /// The pull request's branch: a click opens it in the Git tab's Files, checked out and up to date with origin
    /// (<see cref="GitPage.OpenBranchFilesAsync"/>). Plain text when the Git tab can't show the repo.
    /// </summary>
    private FrameworkElement HeadBranch(PrDetails pr)
    {
        var p = Theme.Current;
        var name = new TextBlock
        {
            Text = "⎇ " + pr.Pr.Head, FontFamily = Mono, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
        };
        if (!_host.Settings.GitUi || !_host.Settings.GitRepos().Contains(pr.Repo))
        {
            name.Foreground = Theme.B(p.Text1);
            return name;
        }
        // The name's colour is the button's, so it lights with it; the margin takes the padding back: the row stands as before.
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var button = new Button
        {
            Content = name, Padding = new Thickness(6, 1, 6, 2), Margin = new Thickness(-6, 0, -6, 0), MinHeight = 0, MinWidth = 0,
            CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Center,
        };
        Paint(button, clear, Theme.B(p.Card2), Theme.B(p.Border), Theme.B(p.Text1), Theme.B(p.AccentText), clear, clear);
        AutomationProperties.SetName(button, $"Open {pr.Pr.Head} in Files");
        button.Click += (_, _) => App.OpenBranchFiles(pr.Repo, pr.Pr.Head);
        return button;
    }

    private sealed record PrDiff(PrRange Range, IReadOnlyList<DiffFile> Files);

    /// <summary>
    /// PR mode: one query (the PR as it is now, its conversations, Claude's verdict) and, when needed, one fetch (the PR
    /// and its base). When this PC has the PR's newest commit already, its diff shows at once and the fetch waits for
    /// the query: it runs only when GitHub has newer commits or a conflict (<see cref="GitDiffService.NeedsFetch"/>), so
    /// opening a PR again asks git nothing. Otherwise both start together.
    /// </summary>
    private async Task LoadPrAsync(PrDetails pr, CancellationToken ct)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        _conflicts = [];
        _conflictsLoaded = false;
        var onScreen = new TaskCompletionSource();
        var review = LoadPrReviewAsync(pr, onScreen.Task, ct);
        _prsLoaded = review;
        PrDiff? shown = null;
        var opened = Task.CompletedTask;
        Task Show(PrDiff diff, string from)
        {
            shown = diff;
            _headSha = diff.Range.Head;
            ShowDiffs([(diff.Range.Range, diff.Files)]);
            onScreen.TrySetResult();
            Log.Write($"timing: diff of #{pr.Pr.Number}: {diff.Files.Count} file(s) {from} in {watch.ElapsedMilliseconds} ms");
            return OpenFirstAsync(ct);
        }
        try
        {
            var here = await Task.Run(async () =>
                await _host.Diff.PrRangeOnDiskAsync(pr.Repo, pr.Pr.Number, pr.Pr.Base, pr.HeadSha, ct) is { } r
                    ? new PrDiff(r, await _host.Diff.FilesAsync(r.Range, ct)) : null, ct);
            if (ct.IsCancellationRequested) return;
            if (here is not null) opened = Show(here, "on this PC");

            PrDiff? newer = null;
            if (GitDiffService.NeedsFetch(here?.Range.Head, here is null ? null : await review))
                newer = await Task.Run(async () =>
                {
                    var r = await _host.Diff.PrRangeAsync(pr.Repo, pr.Pr.Number, pr.Pr.Base, ct);
                    return r == here?.Range ? null : new PrDiff(r, await _host.Diff.FilesAsync(r.Range, ct));
                }, ct);
            else Log.Write($"timing: diff of #{pr.Pr.Number}: no fetch, GitHub has nothing newer");
            await opened;
            if (ct.IsCancellationRequested) return;
            if (newer is not null) await Show(newer, "fetched");
            await _prsLoaded; // whether it conflicts, as GitHub says now
            if (!ct.IsCancellationRequested && _pr is { } now && shown is { } s) _ = LoadConflictsAsync(now, s.Range.Range, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (shown is null)
            {
                _fileList.Children.Clear();
                _summary.Text = "Couldn't compare: " + ex.Message;
            }
            CompareFailed(ex, keep: shown is not null);
        }
        finally { onScreen.TrySetResult(); }
    }

    /// <summary>PR mode: the query of <see cref="LoadPrAsync"/>, shown once the files are on screen.</summary>
    private async Task<PrDetails?> LoadPrReviewAsync(PrDetails pr, Task onScreen, CancellationToken ct)
    {
        PrReview? read = null;
        try { read = await Task.Run(() => Gh.ReviewAsync(pr.Repo, pr.Pr.Number, CancellationToken.None)); }
        catch (Exception ex) { Log.Write($"diff {_key}: review of #{pr.Pr.Number}: {ex.Message}"); } // no gh, or not GitHub
        await onScreen;
        if (ct.IsCancellationRequested) return null;
        var repo = Repo(pr.Repo);
        repo.Pr = pr.Pr;
        if (read is not null) TakeReview(repo, read);
        if (read?.Details is { } fresh && _pr is { } had && !PullRequestBoard.SameContent(fresh, had)) ShowPr(fresh);
        ReviewLoaded();
        return read?.Details;
    }

    /// <summary>PR mode: the compare failed (gh/git error, offline): a toast, and a note where the diff would be unless one shows already (<paramref name="keep"/>).</summary>
    private void CompareFailed(Exception ex, bool keep)
    {
        if (_pr is not { } pr) return;
        Log.Write($"diff {_key}: {ex.Message}");
        var line = ex.Message.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? ex.Message;
        Toast(_view, keep ? $"Couldn't check #{pr.Pr.Number} for new commits: {line}" : $"Couldn't compare #{pr.Pr.Number}: {line}", error: true);
        if (!keep) ShowMessage("Couldn't fetch the pull request.");
    }

    /// <summary>PR mode: "N files" in the header once the files are known.</summary>
    private void ShowPrFiles()
    {
        if (_pr is null) return;
        _prFiles.Text = _files.Count == 1 ? "1 file" : $"{_files.Count} files";
    }

    /// <summary>A side's header: the base and the branch; in PR mode "dev · merge-base 3f9c2e1" and "head · 1a2b3c4".</summary>
    private string SideName(DiffFile f, bool left)
    {
        static string Short(string sha) => sha.Length > 7 ? sha[..7] : sha;
        if (_pr is not { } pr) return left ? f.Range.BaseName : f.Range.Branch;
        if (left) return $"{f.Range.BaseName} · merge-base {Short(f.Range.Base)}";
        return _headSha is { Length: > 0 } h ? $"{pr.Pr.Head} · {Short(h)}" : pr.Pr.Head;
    }

    /// <summary>What Claude reviews the change against in PR mode (no Jira task): the pull request itself.</summary>
    private string PrTask() => _pr is { } pr
        ? $"Pull request #{pr.Pr.Number} in {RepoNameOf(pr.Repo)}: {pr.Pr.Title}\nBranch {pr.Pr.Head} into {pr.Pr.Base}, by {pr.Pr.Author}."
        : "";

    private bool PrCanMerge() => _pr is { } pr && !_prMerged && pr.CanMerge && pr.State.Equals("OPEN", StringComparison.OrdinalIgnoreCase);

    /// <summary>PR mode: the header, in a holder so a reload can draw it again.</summary>
    private readonly Border _prHeader = new();

    private UIElement PrHeaderHolder(PrDetails pr)
    {
        using var _ = Crew.App.Services.UiWatch.Doing("pull request header");
        _prHeader.Child = PrHeader(pr);
        return _prHeader;
    }

    /// <summary>
    /// PR mode: reads the pull request again from GitHub (reviews, conflicts, closed or merged there) and draws the
    /// header and Merge from it. Kept as it was when GitHub can't be read.
    /// </summary>
    private async Task ReloadPrAsync()
    {
        if (_pr is not { } pr) return;
        PrDetails? fresh;
        try { fresh = await Task.Run(() => Prs.DetailsAsync(pr.Repo, pr.Pr.Number, CancellationToken.None)); }
        catch (Exception ex) { Log.Write($"diff {_key}: details of #{pr.Pr.Number}: {ex.Message}"); return; }
        if (fresh is not null) ShowPr(fresh);
    }

    /// <summary>A review sent from any menu: this page's pull request is read again (pill, Merge).</summary>
    private void PrReviewed(string repo, int number)
    {
        if (_pr is not { } pr || pr.Pr.Number != number || !string.Equals(pr.Repo, repo, StringComparison.OrdinalIgnoreCase)) return;
        _zoom.DispatcherQueue.TryEnqueue(async () => await ReloadPrAsync());
    }

    /// <summary>PR mode: the header and Merge, drawn again from what GitHub says now.</summary>
    private void ShowPr(PrDetails fresh)
    {
        _pr = fresh;
        // The header's kept parts move into the new header.
        foreach (var part in new FrameworkElement[] { _target, _prFiles, _openTalks })
            if (part.Parent is Panel holder) holder.Children.Remove(part);
        _prHeader.Child = PrHeader(fresh);
        if (_prMerged) _target.Child = MergeDialog.BranchPill(fresh.Pr.Base, "merged into " + fresh.Pr.Base);
        UpdateFooter();
    }

    /// <summary>Closes the Crew tab this page is in (the merge's toast stays up; the tab bar picks where to go).</summary>
    private void CloseOwnTab(PrDetails pr) =>
        // The tab's page lives in the main window's page grid, not under the TabView: close the tab by its tag.
        _zoom.DispatcherQueue.TryEnqueue(() => App.ClosePrDiff(pr.Repo, pr.Pr.Number));

    /// <summary>PR mode: the number of conversations still open on the pull request.</summary>
    private void ShowOpenTalks()
    {
        if (_pr is null) return;
        var open = Review.Repos.Values.SelectMany(r => r.Threads).Count(t => !t.Resolved);
        _openTalks.Text = open == 0 ? "No open conversations" : open == 1 ? "1 open conversation" : $"{open} open conversations";
    }
}
