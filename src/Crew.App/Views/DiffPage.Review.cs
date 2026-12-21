using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Diff tab's review: Claude reads each changed code file in its own Relay ask (several at once) and its comments
/// show under their lines as each file comes back. They are posted on the issue's GitHub pull request, where replies and
/// "Resolve conversation" are kept too, so the review lives with the repo. Without an open pull request they stay in
/// Crew while it runs. At the bottom: Mark all read, and Squash and merge.
/// </summary>
public sealed partial class DiffPage
{
    private static readonly PullRequests Prs = new(new ProcessGitRunner("gh"));
    private static readonly PrComments Gh = new(new ProcessGitRunner("gh"));

    /// <summary>Files read by Claude at the same time.</summary>
    private const int Parallel = 4;

    /// <summary>One repo's side of the review: its pull request (null: none open) and its threads.</summary>
    private sealed class RepoReview
    {
        public PullRequest? Pr;
        /// <summary>GitHub's threads, plus Crew-only ones (no pull request, or GitHub refused them).</summary>
        public List<ReviewThread> Threads = [];
        /// <summary>Claude's comments shown while they are being posted.</summary>
        public List<ReviewThread> Pending = [];
    }

    /// <summary>An issue's review, kept while Crew runs (Crew-only threads and the verdict survive closing the tab).</summary>
    private sealed class IssueReview
    {
        public readonly Dictionary<string, RepoReview> Repos = new(StringComparer.OrdinalIgnoreCase);
        public string? Verdict;
        public DateTimeOffset At;
        /// <summary>The verdict card folded to one line (its chevron): folded when read back, open when a review just finished.</summary>
        public bool Folded = true;
    }

    private static readonly Dictionary<string, IssueReview> Reviews = new(StringComparer.OrdinalIgnoreCase);

    private IssueReview Review => Reviews.TryGetValue(_key, out var r) ? r : Reviews[_key] = new IssueReview();

    private RepoReview Repo(string repoPath) =>
        Review.Repos.TryGetValue(repoPath, out var r) ? r : Review.Repos[repoPath] = new RepoReview();

    /// <summary>Each repo's people on GitHub, read once while Crew runs (for @ in replies).</summary>
    private static readonly Dictionary<string, Task<IReadOnlyList<string>>> People = new(StringComparer.OrdinalIgnoreCase);

    private static IReadOnlyList<string> PeopleOf(string repoPath)
    {
        if (!People.TryGetValue(repoPath, out var read) || read.IsFaulted)
            People[repoPath] = read = Task.Run(() => Gh.PeopleAsync(repoPath, CancellationToken.None));
        return read.IsCompletedSuccessfully ? read.Result : [];
    }

    private readonly Dictionary<DiffFile, Border> _badges = [];
    private Task _prsLoaded = Task.CompletedTask;
    private Button _resolveAll = null!;
    private MergeButton _merge = null!;
    private bool _opened; // the review opened a commented file already

    private const string ReviewIdle = "REVIEW WITH CLAUDE";
    private const string ReviewAgain = "REVIEW AGAIN";

    /// <summary>Claude reviewed this change already (a verdict, or comments of its own): the button says "again".</summary>
    private bool Reviewed => Review.Verdict is not null || AllThreads().Any(t => t.ByClaude);

    /// <summary>The button's resting label, once no review is running.</summary>
    private void ShowReviewIdle()
    {
        if (_reviewing) return;
        var again = Reviewed;
        _reviewLabel.Text = again ? ReviewAgain : ReviewIdle;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_review, again ? "Review again" : "Review with Claude");
    }
    private readonly Button _review;
    private readonly LiquidMorphText _reviewLabel = new(ReviewIdle, Theme.B(Theme.Current.OnAccent).Color);
    private Action<bool> _reviewSpin = _ => { };
    private bool _reviewing;
    private string[] _reviewSteps = [ReviewIdle];
    private int _reviewStep;

    private Button ReviewButton()
    {
        var b = CrewButton("", ReviewIdle, primary: true);
        var (icon, spin) = SpinningClaudeIcon(); // turns while Claude works, then eases back upright
        _reviewSpin = spin;
        b.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Children = { icon, _reviewLabel } };
        b.HorizontalAlignment = HorizontalAlignment.Stretch;
        b.HorizontalContentAlignment = HorizontalAlignment.Center;
        b.Padding = new Thickness(14, 10, 16, 10);
        // The label's melt never shows outside the button's rounded shape.
        b.SizeChanged += (_, _) => b.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, b.ActualWidth, b.ActualHeight) };
        b.IsEnabled = false; // until the branches are compared
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, "Review with Claude");
        b.Click += async (_, _) => await ReviewAsync();
        return b;
    }

    /// <summary>Approve and Request changes, shown for an open pull request only.</summary>
    private Grid _reviewRow = null!;

    /// <summary>Mark all read (resolves every comment of Claude's), then Squash and merge, under the files.</summary>
    private StackPanel ReviewFooter()
    {
        _resolveAll = CrewButton("\uE9D5", "Mark all read");
        _resolveAll.HorizontalAlignment = HorizontalAlignment.Stretch;
        _resolveAll.HorizontalContentAlignment = HorizontalAlignment.Center;
        _resolveAll.Padding = new Thickness(14, 8, 16, 8);
        _resolveAll.Click += async (_, _) => await ResolveAllAsync();
        // The shared merge button: the tab's pull request, or the issue's open ones.
        _merge = new MergeButton(() => _pr is { } pr ? [pr.Repo] : OpenPrs().Select(x => x.RepoPath).ToList(), MergeTargetsAsync, MergedHere, ClosedHere);
        _merge.Fill(); // as wide as Mark all read above it
        // Your review of the tab's pull request (design R1-R2), the same as the Merge arrow's items: side by side above Merge.
        var approve = CrewButton("\uE73E", "Approve");
        var changes = CrewButton("\uE8F2", "Request changes");
        foreach (var b in new[] { approve, changes })
        {
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Center;
            b.Padding = new Thickness(10, 8, 12, 8);
        }
        approve.Click += async (_, _) =>
        {
            if (_pr is not { } pr) return;
            approve.IsEnabled = false;
            try { await MergeDialog.ApproveAsync(approve, pr); }
            finally { approve.IsEnabled = true; }
        };
        changes.Click += (_, _) => { if (_pr is { } pr) MergeDialog.ShowRequestChanges(changes, pr); };
        _reviewRow = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } },
            Children = { approve, changes },
        };
        Grid.SetColumn(changes, 1);
        var footer = new StackPanel { Spacing = 8, Margin = new Thickness(0, 4, 0, 0), Children = { _resolveAll, _reviewRow, _merge.Root } };
        UpdateFooter();
        return footer;
    }

    private IEnumerable<ReviewThread> AllThreads() => Review.Repos.Values.SelectMany(r => r.Threads.Concat(r.Pending));

    private IEnumerable<ReviewThread> ThreadsOn(DiffFile f) =>
        Review.Repos.TryGetValue(f.Range.RepoPath, out var r)
            ? r.Threads.Concat(r.Pending).Where(t => t.Path.Equals(f.Path, StringComparison.OrdinalIgnoreCase))
            : [];

    /// <summary>Claude's comments still open (not resolved), where a click can resolve them.</summary>
    private List<(string RepoPath, ReviewThread Thread)> OpenClaude() =>
        Review.Repos.SelectMany(r => r.Value.Threads.Where(t => t.ByClaude && !t.Resolved).Select(t => (r.Key, t))).ToList();

    private List<(string RepoPath, PullRequest Pr)> OpenPrs() =>
        _ranges.Select(r => r.RepoPath).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(p => Review.Repos.TryGetValue(p, out var r) && r.Pr is not null)
            .Select(p => (p, Review.Repos[p].Pr!)).ToList();

    private void UpdateFooter()
    {
        if (_resolveAll is null) return;
        _resolveAll.IsEnabled = OpenClaude().Count > 0;
        _reviewRow.Visibility = _pr is { } open && open.State.Equals("OPEN", StringComparison.OrdinalIgnoreCase) && !_prMerged ? Visibility.Visible : Visibility.Collapsed;
        _merge.Refresh();
        if (_pr is not { } pr) _merge.IsEnabled = OpenPrs().Count > 0;
        else _merge.Blocker = PrCanMerge() ? null
            : pr.State.Equals("OPEN", StringComparison.OrdinalIgnoreCase) ? pr.MergeBlocker ?? "GitHub won't merge it now" : pr.State.ToLowerInvariant();
        ShowOpenTalks();
    }

    /// <summary>The pull requests of the issue's compared branches, and their threads and Claude's verdict, from GitHub: the repos side by side.</summary>
    private async Task LoadReviewAsync()
    {
        await Task.WhenAll(_ranges.DistinctBy(r => r.RepoPath, StringComparer.OrdinalIgnoreCase).ToList().Select(async range =>
        {
            var repo = Repo(range.RepoPath);
            try
            {
                repo.Pr = PullRequests.ForIssue(await Task.Run(() => Prs.OpenAsync(range.RepoPath, CancellationToken.None)), _key, range.Branch);
                if (repo.Pr is { } pr) TakeReview(repo, await Task.Run(() => Gh.ReviewAsync(range.RepoPath, pr.Number, CancellationToken.None)));
            }
            catch (Exception ex) { Log.Write($"diff {_key}: pull request of {range.Repo}: {ex.Message}"); } // no gh, or not GitHub
        }));
        ReviewLoaded();
    }

    private void TakeReview(RepoReview repo, PrReview read)
    {
        repo.Threads = [.. read.Threads, .. repo.Threads.Where(t => t.Local)];
        if (read.Verdict is { } v && (Review.Verdict is null || v.At > Review.At)) (Review.Verdict, Review.At) = (v.Text, v.At.ToLocalTime());
    }

    /// <summary>The threads and the verdict are read: on the files, the open diff and the footer.</summary>
    private void ReviewLoaded()
    {
        PickUpBackgroundReview();
        foreach (var f in _files) UpdateBadge(f);
        ShowVerdict();
        UpdateFooter();
        Redraw();
    }

    /// <summary>
    /// Starts Claude's review in the background reviewer (Crew with no window, see <see cref="BackgroundReviews"/>),
    /// which keeps going if this tab or Crew closes, then follows it: comments show as files are done.
    /// </summary>
    private async Task ReviewAsync()
    {
        if (_files.Count == 0 || _reviewing) return; // never two reviews from a double click; the button keeps its look
        var files = _files.Where(DiffReview.Reviewable).ToList();
        if (files.Count == 0) { Toast(_review, "Nothing for Claude to review: only docs and generated files changed"); return; }
        StartReviewing("READING THE TASK");
        string? task = null;
        var title = _pr?.Pr.Title; // for the notification when it's done
        if (_pr is not null) task = PrTask(); // no Jira task in PR mode
        else try
        {
            var issue = await _host.Jira.GetIssueAsync(_key, CancellationToken.None);
            title = $"{_key}: {issue.Summary}";
            task = Crew.Core.Issues.ClaudeTask.Prompt(issue, _host.Settings.IssueUrl(_key), ask: "Review the code change below against this task.");
        }
        catch (Exception ex) { Log.Write($"diff {_key}: review: task: {ex.Message}"); } // review the code alone
        await _prsLoaded;
        if (OpenPrs().Count == 0) Toast(_review, "No open pull request for this branch: Claude's comments stay in Crew");
        var prs = OpenPrs().ToDictionary(x => x.RepoPath, x => x.Pr.Number, StringComparer.OrdinalIgnoreCase);
        if (BackgroundReviews.Start(new ReviewJob(_key, task, files, prs, title)) is { } error)
        {
            Toast(_review, error, error: true);
            await StopReviewingAsync();
            return;
        }
        Follow(files.Count);
    }

    private CancellationTokenSource? _cycleStop;
    private Task _cycling = Task.CompletedTask;
    private bool _following;
    private ReviewProgress? _seen;
    private ReviewProgress? _next;
    private bool _applying;
    private DateTime _reloadedAt;

    private void StartReviewing(string step)
    {
        _reviewing = true;
        _opened = false;
        Steps(step);
        _reviewSpin(true);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_review, "Reviewing with Claude"); // not every word change
        _cycleStop = new CancellationTokenSource();
        _cycling = CycleAsync(_cycleStop.Token);
    }

    private async Task StopReviewingAsync()
    {
        if (_following) { _following = false; BackgroundReviews.Progressed -= OnReviewProgress; BackgroundReviews.Unfollow(_key); }
        _cycleStop?.Cancel();
        await _cycling;
        _reviewing = false;
        ShowReviewIdle();
        await _reviewLabel.WhenSettled();
        _reviewSpin(false);
    }

    /// <summary>Follows the key's running review: progress on the button, comments as they come, the verdict at the end.</summary>
    private void Follow(int total)
    {
        Steps("CLAUDE IS REVIEWING", $"0 OF {total} FILES");
        if (_following) return;
        _following = true;
        _seen = null;
        BackgroundReviews.Progressed += OnReviewProgress;
        BackgroundReviews.Follow(_key);
        _zoom.Unloaded += Left; // the tab closed: the review goes on, and a notification says when it's done
    }

    private void Left(object sender, RoutedEventArgs e)
    {
        _zoom.Unloaded -= Left;
        if (!_following) return;
        _following = false;
        BackgroundReviews.Progressed -= OnReviewProgress;
        BackgroundReviews.Unfollow(_key);
    }

    private void OnReviewProgress(ReviewProgress p)
    {
        if (p.Key.Equals(_key, StringComparison.OrdinalIgnoreCase)) _view.DispatcherQueue.TryEnqueue(() => _ = ApplyAsync(p));
    }

    /// <summary>One step of the review on screen; steps that come while GitHub is being read wait for it.</summary>
    private async Task ApplyAsync(ReviewProgress p)
    {
        if (_applying) { _next = p; return; }
        _applying = true;
        try
        {
            while (true)
            {
                if (_reviewSteps.Length > 1)
                {
                    _reviewSteps[1] = $"{p.Done} OF {p.Total} FILES";
                    if (_reviewStep == 1) _reviewLabel.Text = _reviewSteps[1];
                }
                // Posted comments are read back from GitHub, at most every few seconds and once at the end.
                if (_seen is null || p.Done != _seen.Done || !p.Running)
                {
                    if (!p.Running || DateTime.UtcNow - _reloadedAt > TimeSpan.FromSeconds(4))
                    {
                        _reloadedAt = DateTime.UtcNow;
                        foreach (var (path, _) in OpenPrs()) await ReloadAsync(path);
                    }
                    ApplyLocal(p);
                    Changed(_files);
                }
                _seen = p;
                if (!p.Running)
                {
                    if (p.Verdict is { } v) (Review.Verdict, Review.At, Review.Folded) = (v, p.VerdictAt ?? DateTimeOffset.Now, false);
                    ShowVerdict();
                    UpdateFooter();
                    Toast(_review, BackgroundReviews.Summary(p), error: p.State == ReviewState.Failed);
                    await StopReviewingAsync();
                    return;
                }
                if (_next is not { } later) return;
                (p, _next) = (later, null);
            }
        }
        finally { _applying = false; }
    }

    /// <summary>Comments the review kept in Crew (no pull request, or GitHub refused them), as Crew-only threads.</summary>
    private void ApplyLocal(ReviewProgress p)
    {
        foreach (var (repoPath, c) in p.Local)
        {
            var repo = Repo(repoPath);
            var words = PrComments.Words(c); // the text, then the recommendation (shown apart)
            if (repo.Threads.Any(t => t.Local && t.Path == c.Path && t.Line == c.Line && t.Notes[0].Text == words)) continue;
            repo.Threads.Add(new ReviewThread("", c.Path, c.Line, false, null, [new ThreadNote(0, "Claude", DateTimeOffset.Now, words, true, c.Severity)]));
        }
    }

    /// <summary>On opening: the last review's Crew-only comments and verdict, and following it if it's still running.</summary>
    private void PickUpBackgroundReview()
    {
        if (BackgroundReviews.Read(_key) is not { } last) return;
        ApplyLocal(last);
        if (last.Verdict is { } v && last.VerdictAt is { } at && (Review.Verdict is null || at > Review.At)) (Review.Verdict, Review.At) = (v, at);
        if (!last.Running || _reviewing) return;
        StartReviewing("CLAUDE IS REVIEWING");
        Follow(last.Total);
        _ = ApplyAsync(last);
    }

    /// <summary>Reads the repo's threads from GitHub again (after posting, replying or resolving), keeping Crew-only ones.</summary>
    private async Task ReloadAsync(string repoPath)
    {
        var repo = Repo(repoPath);
        if (repo.Pr is not { } pr) return;
        try
        {
            var threads = await Task.Run(() => Gh.ThreadsAsync(repoPath, pr.Number, CancellationToken.None));
            repo.Threads = [.. threads, .. repo.Threads.Where(t => t.Local)];
        }
        catch (Exception ex) { Log.Write($"diff {_key}: threads of #{pr.Number}: {ex.Message}"); }
    }

    /// <summary>A file's threads changed: its count, the open diff if it's this file, the footer; the first commented file opens.</summary>
    private void Changed(DiffFile f) => Changed([f]);

    /// <summary>
    /// Files' threads changed (every file, on each step of a review): the counts that differ, then once the footer and
    /// the open diff. Each step used to redo the footer and the diff's cards once per file (71 times every 1.5 s).
    /// </summary>
    private void Changed(IReadOnlyCollection<DiffFile> files)
    {
        foreach (var f in files) UpdateBadge(f);
        UpdateFooter();
        if (!_opened && _reviewing && files.FirstOrDefault(f => ThreadsOn(f).Any()) is { } first)
        {
            _opened = true;
            if (_current is null || !ThreadsOn(_current).Any()) { _ = OpenAsync(first); return; }
        }
        if (_current is { } open && files.Contains(open)) Redraw();
    }

    /// <summary>The open file's threads changed: the diff draws new and changed cards, keeps the rest and where it's scrolled to.</summary>
    private void Redraw()
    {
        if (_current is { } f && _shownFile == f) _monaco.SetThreads(WebThreads(f), Commentable(f));
    }

    /// <summary>The comment count by a file: open threads, or a check when all are resolved.</summary>
    private void UpdateBadge(DiffFile f)
    {
        if (!_badges.TryGetValue(f, out var badge)) return;
        var threads = ThreadsOn(f).ToList();
        var open = threads.Count(t => !t.Resolved);
        if (badge.Tag is ValueTuple<int, int> was && was == (open, threads.Count)) return; // the same count: nothing to change
        badge.Tag = (open, threads.Count);
        if (threads.Count == 0) { badge.Child = null; return; }
        var color = open > 0 ? Theme.Current.Info : Theme.Current.Text3;
        badge.Child = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 3, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new FontIcon { Glyph = open > 0 ? "\uE90A" : "\uE73E", FontSize = 11, Foreground = Theme.B(color) },
                new TextBlock { Text = (open > 0 ? open : threads.Count).ToString(), FontSize = 11.5, Foreground = Theme.B(color) },
            },
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(badge, open > 0 ? $"{open} open comments" : "All comments resolved");
    }

    private void Steps(params string[] steps)
    {
        _reviewSteps = steps;
        _reviewStep = 0;
        _reviewLabel.Text = steps[0];
    }

    /// <summary>While Claude works the label melts to the next step every 2 s (900 ms melt, 1100 ms hold), round and round.</summary>
    private async Task CycleAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await Task.Delay(2000, ct);
                if (_reviewSteps.Length < 2) continue;
                _reviewStep = (_reviewStep + 1) % _reviewSteps.Length;
                _reviewLabel.Text = _reviewSteps[_reviewStep];
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>The files on the left (again after a review, for the comment counts), keeping the open one marked.</summary>
    private void RenderFiles()
    {
        _files.Clear();
        _fileRows.Clear();
        _badges.Clear();
        _groups.Clear();
        _fileList.Children.Clear();
        foreach (var (range, files) in _diffs) RenderGroup(range, files);
        ShowFileItems();
        if (_current is { } c && _files.FirstOrDefault(f => f.Range.RepoPath == c.Range.RepoPath && f.Path == c.Path) is { } same)
        {
            _current = same;
            if (_fileRows.TryGetValue(same, out var row)) row.Selected = true;
        }
    }

    /// <summary>Claude's verdict above the files: who, when, the summary, and how many comments are still open.</summary>
    private void ShowVerdict()
    {
        ShowReviewIdle();
        if (Review.Verdict is not { } verdict) { _verdict.Visibility = Visibility.Collapsed; return; }
        var p = Theme.Current;
        var claude = AllThreads().Where(t => t.ByClaude).ToList();
        var open = claude.Count(t => !t.Resolved);
        var text = Crew.Core.Git.DiffReview.Unwrap(verdict); // reviews saved before the fix still hold the JSON
        var folded = Review.Folded;
        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var who = new TextBlock { Text = "Claude", FontWeight = FontWeights.SemiBold, FontSize = 13, Foreground = Theme.B(p.Text1), VerticalAlignment = VerticalAlignment.Center };
        // Folded: the verdict's start on Claude's line; open: when it was written, the whole verdict below.
        var after = folded
            ? new TextBlock { Text = text, FontSize = 12.5, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center }
            : new TextBlock { Text = When(Review.At), FontSize = 12, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(who, 1);
        Grid.SetColumn(after, 2);
        head.Children.Add(Avatar(20));
        head.Children.Add(who);
        head.Children.Add(after);
        var fold = IconButton(new FontIcon { Glyph = folded ? "\uE70D" : "\uE70E", FontSize = 12 }, folded ? "Show the verdict" : "Fold the verdict");
        fold.VerticalAlignment = VerticalAlignment.Center;
        fold.Click += (_, _) => { Review.Folded = !Review.Folded; ShowVerdict(); };
        var top = new Grid { ColumnSpacing = 4 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(fold, 1);
        top.Children.Add(head);
        top.Children.Add(fold);
        var count = new TextBlock
        {
            Text = claude.Count == 0 ? "No comments" : open == 0 ? $"All {claude.Count} comments resolved" : $"{open} open · {claude.Count - open} resolved",
            FontSize = 12, Foreground = Theme.B(folded ? p.Text3 : p.Text2), Margin = new Thickness(28, folded ? 0 : 6, 0, 0),
        };
        var card = new StackPanel { Children = { top } };
        if (!folded)
        {
            count.Margin = new Thickness(0, 6, 0, 0);
            card.Children.Add(new TextBlock
            {
                Text = text, FontSize = 13, LineHeight = 19, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
                Foreground = Theme.B(p.Text1), Margin = new Thickness(0, 6, 0, 0),
            });
        }
        card.Children.Add(count);
        _verdict.Background = Theme.B(p.Card2);
        _verdict.BorderBrush = Theme.B(p.Border);
        _verdict.BorderThickness = new Thickness(1);
        _verdict.CornerRadius = new CornerRadius(8);
        _verdict.Padding = folded ? new Thickness(12, 6, 6, 8) : new Thickness(12, 6, 6, 12);
        _verdict.Child = card;
        _verdict.Visibility = Visibility.Visible;
    }

    private static Border Avatar(double size)
    {
        var icon = (FrameworkElement)ClaudeIcon();
        icon.Width = icon.Height = size * 0.58;
        if (icon is IconElement ie) ie.Foreground = Theme.B(Theme.Current.OnAccent);
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 2),
            Background = Theme.B(Theme.Current.Accent), VerticalAlignment = VerticalAlignment.Center,
            Child = icon,
        };
    }

    private static string When(DateTimeOffset at) =>
        (at.LocalDateTime.Date == DateTime.Today ? "Today " : at.LocalDateTime.ToString("MMM d") + " ") + at.LocalDateTime.ToString("h:mm tt");

    private static (string Label, string Color) Severity(string? s) => s switch
    {
        "bug" => ("Bug", Theme.Current.Critical),
        "risk" => ("Risk", Theme.Current.Warning),
        "question" or AutoResolve.Severity => ("Question", Theme.Current.Text2), // Auto resolve's questions too
        _ => ("Suggestion", Theme.Current.Info),
    };

    private static Border Chip(string text, string color) => new()
    {
        Background = Theme.Soft(color), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 2), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(color) },
    };

    /// <summary>Replies in the thread: on the pull request, or in Crew for a Crew-only thread.</summary>
    private async Task<bool> ReplyAsync(string repoPath, ReviewThread t, string text)
    {
        var repo = Repo(repoPath);
        try
        {
            if (t.Local || repo.Pr is null)
                Swap(repo, t, t with { Notes = [.. t.Notes, new ThreadNote(0, "You", DateTimeOffset.Now, text, false, Mine: true)] });
            else
            {
                await Task.Run(() => Gh.ReplyAsync(repoPath, repo.Pr.Number, t.Notes[0].Id, text, CancellationToken.None));
                await ReloadAsync(repoPath);
            }
            AfterThreadChange();
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"diff {_key}: reply: {ex.Message}");
            Toast(_review, "Couldn't post the reply: " + ex.Message, error: true);
            return false;
        }
    }

    /// <summary>Changes the text of a comment of your own in the thread: on the pull request, or in Crew for a Crew-only thread.</summary>
    private async Task<bool> EditAsync(string repoPath, ReviewThread t, int index, string text)
    {
        var repo = Repo(repoPath);
        try
        {
            if (t.Local || repo.Pr is null)
                Swap(repo, t, t with { Notes = [.. t.Notes.Select((n, i) => i == index ? n with { Text = text } : n)] });
            else
            {
                await Task.Run(() => Gh.EditAsync(repoPath, t.Notes[index].Id, text, CancellationToken.None));
                await ReloadAsync(repoPath);
            }
            AfterThreadChange();
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"diff {_key}: edit: {ex.Message}");
            Toast(_review, "Couldn't save the edit: " + ex.Message.Split('\n')[0], error: true);
            return false;
        }
    }

    /// <summary>Threads Claude is answering (Discuss), by the key the diff view names them with: what it's doing.</summary>
    private readonly Dictionary<string, string> _thinking = [];

    /// <summary>
    /// Discuss: the reply is posted (as Reply does), then Claude reads the thread, the file's changes and the files the
    /// thread names (from the branch), and answers in the thread: on the pull request, marked as Claude's, or in Crew.
    /// </summary>
    private async void DiscussFromView(string key, string text)
    {
        if (_current is not { } f || !_shownThreads.TryGetValue(key, out var t) || _thinking.ContainsKey(key)) { _monaco.Failed(key); return; }
        var repoPath = f.Range.RepoPath;
        if (!await ReplyAsync(repoPath, t, text)) { _monaco.Failed(key); return; }
        var thread = Find(repoPath, t) ?? t with { Notes = [.. t.Notes, new ThreadNote(0, "You", DateTimeOffset.Now, text, false, Mine: true)] };
        var named = DiffDiscuss.Referenced(thread.Notes.Select(n => n.Text), f.Path);
        _thinking[key] = named.Count > 0 ? "reading " + string.Join(", ", named) : "thinking";
        Redraw();
        try
        {
            var files = await ReadNamedAsync(f.Range, named);
            var rows = await RowsAsync(f);
            var (answer, error) = await Task.Run(() => DiffDiscuss.AnswerAsync(_host.Relay, _key, f, rows, thread, files, _host.Settings, CancellationToken.None, _host.Health));
            if (answer is null)
            {
                Toast(_review, "Claude couldn't answer: " + error, error: true);
                return;
            }
            var repo = Repo(repoPath);
            var now = Find(repoPath, thread) ?? thread;
            if (now.Local || repo.Pr is null)
                Swap(repo, now, now with { Notes = [.. now.Notes, new ThreadNote(0, "Claude", DateTimeOffset.Now, answer, true, "answer")] });
            else
            {
                await Task.Run(() => Gh.ReplyAsync(repoPath, repo.Pr.Number, now.Notes[0].Id, PrComments.AnswerBody(answer), CancellationToken.None));
                await ReloadAsync(repoPath);
            }
            Log.Write($"diff {_key}: Claude answered in {f.Path}:{thread.Line}");
        }
        catch (Exception ex)
        {
            Log.Write($"diff {_key}: discuss: {ex.Message}");
            Toast(_review, "Claude's answer didn't go through: " + ex.Message, error: true);
        }
        finally
        {
            _thinking.Remove(key);
            AfterThreadChange();
        }
    }

    /// <summary>The thread as the repo holds it now (a reply or a reload replaces the record).</summary>
    private ReviewThread? Find(string repoPath, ReviewThread t) =>
        Repo(repoPath).Threads.FirstOrDefault(x => t.Local
            ? x.Local && x.Path == t.Path && x.Line == t.Line && x.Left == t.Left && x.Notes.Count > 0 && x.Notes[0].Text == t.Notes[0].Text
            : x.Id == t.Id);

    /// <summary>The files a thread names, as the branch has them (a bare name when one file has it); unreadable ones are left out.</summary>
    private async Task<IReadOnlyDictionary<string, string>> ReadNamedAsync(DiffRange range, IReadOnlyList<string> named)
    {
        var files = new Dictionary<string, string>();
        if (named.Count == 0) return files;
        try
        {
            var commit = await CommitAsync(range, left: false);
            var all = await Task.Run(() => Lookup.FilesAsync(range.RepoPath, commit, CancellationToken.None));
            foreach (var n in named)
                if (DiffDiscuss.Resolve(n, all) is { } path && !files.ContainsKey(path))
                    files[path] = await Task.Run(() => Lookup.ShowAsync(range.RepoPath, commit, path, CancellationToken.None));
        }
        catch (Exception ex) { Log.Write($"diff {_key}: discuss: reading named files: {ex.Message}"); }
        return files;
    }

    /// <summary>Resolves the thread: GitHub's "Resolve conversation", or in Crew for a Crew-only thread.</summary>
    private async Task<bool> ResolveAsync(string repoPath, ReviewThread t, bool reload = true)
    {
        var repo = Repo(repoPath);
        try
        {
            if (t.Local || repo.Pr is null) Swap(repo, t, t with { Resolved = true, ResolvedBy = "you" });
            else
            {
                await Task.Run(() => Gh.ResolveAsync(repoPath, t.Id, CancellationToken.None));
                if (reload) await ReloadAsync(repoPath);
            }
            if (reload) AfterThreadChange();
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"diff {_key}: resolve: {ex.Message}");
            Toast(_review, "Couldn't resolve: " + ex.Message, error: true);
            return false;
        }
    }

    private static void Swap(RepoReview repo, ReviewThread was, ReviewThread now)
    {
        var i = repo.Threads.IndexOf(was);
        if (i >= 0) repo.Threads[i] = now;
    }

    private void AfterThreadChange()
    {
        foreach (var f in _files) UpdateBadge(f);
        ShowVerdict();
        UpdateFooter();
        Redraw();
    }

    /// <summary>Resolves every open comment of Claude's.</summary>
    private async Task ResolveAllAsync()
    {
        var open = OpenClaude();
        if (open.Count == 0) return;
        _resolveAll.IsEnabled = false;
        var done = 0;
        foreach (var (path, t) in open)
            if (await ResolveAsync(path, t, reload: false)) done++;
        foreach (var path in open.Select(o => o.RepoPath).Distinct(StringComparer.OrdinalIgnoreCase)) await ReloadAsync(path);
        AfterThreadChange();
        if (done > 0) Toast(_resolveAll, $"Marked {done} comment{(done == 1 ? "" : "s")} read");
    }

    /// <summary>What the merge button merges: the tab's pull request (read again from GitHub first), or the issue's open ones.</summary>
    private async Task<IReadOnlyList<PrDetails>> MergeTargetsAsync()
    {
        if (_pr is not null)
        {
            await ReloadPrAsync();
            return _pr is { } fresh && PrCanMerge() ? [fresh] : [];
        }
        var read = await Task.WhenAll(OpenPrs().Select(x => Task.Run(() => Prs.DetailsAsync(x.RepoPath, x.Pr.Number, CancellationToken.None))));
        return read.OfType<PrDetails>().ToList();
    }

    /// <summary>
    /// After a merge from this tab. The tab's pull request: the diff closes (side panel or tab), the work is done. The
    /// issue's pull requests: each is noted on Jira and fetched, then the diff loads again.
    /// </summary>
    /// <summary>Closed from the merge button's menu: a pull request's tab or panel closes; an issue's diff drops its repo.</summary>
    private async void ClosedHere(IReadOnlyList<PrDetails> closed)
    {
        App.RefreshPullRequests();
        if (_pr is { } pr)
        {
            if (_inPanel is { } panel) panel.Close();
            else CloseOwnTab(pr);
            return;
        }
        foreach (var d in closed) Review.Repos.Remove(d.Repo);
        await LoadAsync();
        UpdateFooter();
    }

    private async void MergedHere(IReadOnlyList<PrDetails> merged)
    {
        if (_pr is { } pr)
        {
            _prMerged = true;
            _merge.Root.Visibility = Visibility.Collapsed;
            _target.Child = MergeDialog.BranchPill(pr.Pr.Base, "merged into " + pr.Pr.Base);
            UpdateFooter();
            App.RefreshPullRequests();
            if (_inPanel is { } panel) panel.Close();
            else CloseOwnTab(pr);
            return;
        }
        foreach (var d in merged)
        {
            var repoName = System.IO.Path.GetFileName(d.Repo.TrimEnd('\\', '/'));
            try { await _host.PostCommentAsync(_key, $"Merged pull request #{d.Pr.Number} ({d.Pr.Head} → {d.Pr.Base}, in {repoName}): {d.Pr.Url}", CancellationToken.None, null); }
            catch (Exception ex) { Log.Write($"diff {_key}: Jira note after merge: {ex.Message}"); }
            Review.Repos.Remove(d.Repo); // the pull request is closed now
        }
        await LoadAsync();
        UpdateFooter();
    }
}
