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
/// Crew while it runs. At the bottom: Resolve all, and Squash and merge.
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
    private Button _merge = null!;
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

    /// <summary>Resolve all, then Squash and merge, under the files.</summary>
    private StackPanel ReviewFooter()
    {
        _resolveAll = CrewButton("\uE9D5", "Resolve all");
        _resolveAll.HorizontalAlignment = HorizontalAlignment.Stretch;
        _resolveAll.HorizontalContentAlignment = HorizontalAlignment.Center;
        _resolveAll.Padding = new Thickness(14, 8, 16, 8);
        _resolveAll.Click += async (_, _) => await ResolveAllAsync();
        _merge = _pr is null ? CrewButton("\uE73E", "Squash and merge", primary: true) : CrewButton(MergeDialog.Glyph, "Merge", primary: true);
        _merge.HorizontalAlignment = HorizontalAlignment.Stretch;
        _merge.HorizontalContentAlignment = HorizontalAlignment.Center;
        _merge.Padding = new Thickness(14, 10, 16, 10);
        _merge.Click += (_, _) => { if (_pr is null) ConfirmMerge(); else MergeFromDialog(); };
        var footer = new StackPanel { Spacing = 8, Margin = new Thickness(0, 4, 0, 0), Children = { _resolveAll, _merge } };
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
        _merge.IsEnabled = _pr is null ? OpenPrs().Count > 0 : PrCanMerge();
        ShowOpenTalks();
    }

    /// <summary>The pull requests of the compared branches, and their threads and Claude's verdict, from GitHub.</summary>
    private async Task LoadReviewAsync()
    {
        foreach (var range in _ranges.DistinctBy(r => r.RepoPath, StringComparer.OrdinalIgnoreCase).ToList())
        {
            var repo = Repo(range.RepoPath);
            try
            {
                // PR mode compares one known pull request; an issue's is found by its key or branch.
                repo.Pr = _pr is { } fixedPr ? fixedPr.Pr
                    : PullRequests.ForIssue(await Task.Run(() => Prs.OpenAsync(range.RepoPath, CancellationToken.None)), _key, range.Branch);
                if (repo.Pr is not { } pr) continue;
                var threads = await Task.Run(() => Gh.ThreadsAsync(range.RepoPath, pr.Number, CancellationToken.None));
                repo.Threads = [.. threads, .. repo.Threads.Where(t => t.Local)];
                var verdict = await Task.Run(() => Gh.VerdictAsync(range.RepoPath, pr.Number, CancellationToken.None));
                if (verdict is { } v && (Review.Verdict is null || v.At > Review.At)) (Review.Verdict, Review.At) = (v.Text, v.At.ToLocalTime());
            }
            catch (Exception ex) { Log.Write($"diff {_key}: pull request of {range.Repo}: {ex.Message}"); } // no gh, or not GitHub
        }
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
                    foreach (var f in _files) Changed(f);
                }
                _seen = p;
                if (!p.Running)
                {
                    if (p.Verdict is { } v) (Review.Verdict, Review.At) = (v, p.VerdictAt ?? DateTimeOffset.Now);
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
            if (repo.Threads.Any(t => t.Local && t.Path == c.Path && t.Line == c.Line && t.Notes[0].Text == c.Text)) continue;
            repo.Threads.Add(new ReviewThread("", c.Path, c.Line, false, null, [new ThreadNote(0, "Claude", DateTimeOffset.Now, c.Text, true, c.Severity)]));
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
    private void Changed(DiffFile f)
    {
        UpdateBadge(f);
        UpdateFooter();
        if (!_opened && _reviewing && ThreadsOn(f).Any())
        {
            _opened = true;
            if (_current is null || !ThreadsOn(_current).Any()) { _ = OpenAsync(f); return; }
        }
        if (_current == f) Redraw();
    }

    /// <summary>Draws the open file's rows again in place (new or changed threads), keeping where it is scrolled to.</summary>
    private void Redraw()
    {
        if (_current is not { } f || _repeater is null || !_rowCache.TryGetValue(f, out var read) || !read.IsCompletedSuccessfully) return;
        _marks = Marks(ThreadsOn(f));
        _cards.Clear();
        _items = new System.Collections.ObjectModel.ObservableCollection<object>(Items(read.Result));
        _repeater.ItemsSource = _items;
        _change = -1;
        UpdatePosition();
    }

    /// <summary>The comment count by a file: open threads, or a check when all are resolved.</summary>
    private void UpdateBadge(DiffFile f)
    {
        if (!_badges.TryGetValue(f, out var badge)) return;
        var threads = ThreadsOn(f).ToList();
        if (threads.Count == 0) { badge.Child = null; return; }
        var open = threads.Count(t => !t.Resolved);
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
            if (_fileRows.TryGetValue(same, out var row)) row.Background = Brush("CardBackgroundFillColorSecondaryBrush");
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
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        head.Children.Add(Avatar(20));
        head.Children.Add(new TextBlock { Text = "Claude", FontWeight = FontWeights.SemiBold, FontSize = 13, Foreground = Theme.B(p.Text1), VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(new TextBlock { Text = When(Review.At), FontSize = 12, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center });
        var count = new TextBlock
        {
            Text = claude.Count == 0 ? "No comments" : open == 0 ? $"All {claude.Count} comments resolved" : $"{open} open · {claude.Count - open} resolved",
            FontSize = 12, Foreground = Theme.B(p.Text2), Margin = new Thickness(0, 6, 0, 0),
        };
        var summary = new TextBlock
        {
            Text = verdict, FontSize = 13, LineHeight = 19, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
            Foreground = Theme.B(p.Text1), Margin = new Thickness(0, 6, 0, 0),
        };
        _verdict.Background = Theme.B(p.Card2);
        _verdict.BorderBrush = Theme.B(p.Border);
        _verdict.BorderThickness = new Thickness(1);
        _verdict.CornerRadius = new CornerRadius(8);
        _verdict.Padding = new Thickness(12, 10, 12, 12);
        _verdict.Child = new StackPanel { Children = { head, summary, count } };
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

    /// <summary>A person's round initial.</summary>
    private static Border Person(string login, double size) => new()
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(size / 2),
        Background = Theme.B(Theme.Project(login)), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = login.Length > 0 ? char.ToUpperInvariant(login[0]).ToString() : "?", FontSize = size * 0.48, FontWeight = FontWeights.SemiBold,
            Foreground = Theme.B(Theme.Current.OnAccent), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        },
    };

    private static string When(DateTimeOffset at) =>
        (at.LocalDateTime.Date == DateTime.Today ? "Today " : at.LocalDateTime.ToString("MMM d") + " ") + at.LocalDateTime.ToString("h:mm tt");

    private static (string Label, string Color) Severity(string? s) => s switch
    {
        "bug" => ("Bug", Theme.Current.Critical),
        "risk" => ("Risk", Theme.Current.Warning),
        "question" => ("Question", Theme.Current.Text2),
        _ => ("Suggestion", Theme.Current.Info),
    };

    private static Border Chip(string text, string color) => new()
    {
        Background = Theme.Soft(color), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 2), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(color) },
    };

    /// <summary>One comment: who (Claude's spark or a person's initial), when, the text with `code` as code.</summary>
    private static Grid Note(ThreadNote n, bool first)
    {
        var p = Theme.Current;
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        head.Children.Add(new TextBlock { Text = n.Claude ? "Claude" : n.Author, FontWeight = FontWeights.SemiBold, FontSize = 13.5, Foreground = Theme.B(p.Text1), VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(new TextBlock { Text = When(n.At), FontSize = 12.5, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center });
        if (first && n.Claude) { var (label, color) = Severity(n.Severity); head.Children.Add(Chip(label, color)); }
        var body = new TextBlock
        {
            FontSize = 13.5, LineHeight = 20, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
            Foreground = Theme.B(p.Text1), Margin = new Thickness(0, 4, 0, 0),
        };
        var parts = n.Text.Split('`');
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0) continue;
            var run = new Microsoft.UI.Xaml.Documents.Run { Text = parts[i] };
            if (i % 2 == 1) { run.FontFamily = Mono; run.Foreground = Theme.B(p.AccentText); }
            body.Inlines.Add(run);
        }
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var avatar = n.Claude ? Avatar(26) : Person(n.Author, 26);
        avatar.VerticalAlignment = VerticalAlignment.Top;
        var text = new StackPanel { Children = { head, body } };
        Grid.SetColumn(text, 1);
        grid.Children.Add(avatar);
        grid.Children.Add(text);
        return grid;
    }

    /// <summary>
    /// A thread under its line on the branch's side, as in IntelliJ: Claude's comment, the replies, then Reply and
    /// Resolve. Resolved, it folds to one line ("Resolved by …") that opens on click.
    /// </summary>
    private FrameworkElement ThreadCard(ReviewThread t)
    {
        var p = Theme.Current;
        var repoPath = _current?.Range.RepoPath ?? "";
        var notes = new StackPanel { Spacing = 14 };
        for (var i = 0; i < t.Notes.Count; i++) notes.Children.Add(Note(t.Notes[i], i == 0));
        var content = new StackPanel { Spacing = 10, Children = { notes } };
        var pending = Repo(repoPath).Pending.Contains(t);

        if (t.Resolved)
        {
            var first = t.Notes[0];
            var (label, color) = Severity(first.Severity);
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            line.Children.Add(first.Claude ? Avatar(20) : Person(first.Author, 20));
            line.Children.Add(new TextBlock { Text = first.Claude ? "Claude" : first.Author, FontWeight = FontWeights.SemiBold, FontSize = 13, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center });
            if (first.Claude) line.Children.Add(Chip(label, color));
            line.Children.Add(Chip(t.ResolvedBy is { } by ? $"Resolved by {by}" : "Resolved", p.Success));
            var chevron = new FontIcon { Glyph = "\uE70D", FontSize = 10, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
            line.Children.Add(chevron);
            notes.Visibility = Visibility.Collapsed;
            var toggle = new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Child = line };
            toggle.Tapped += (_, _) =>
            {
                var show = notes.Visibility == Visibility.Collapsed;
                notes.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                chevron.Glyph = show ? "\uE70E" : "\uE70D";
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, "Resolved comment: show or hide");
            content.Children.Insert(0, toggle);
        }
        else if (!pending)
            content.Children.Add(Actions(t, repoPath, content));

        var card = new Border
        {
            Background = Theme.B(t.Resolved ? p.Card : p.Page), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10, 16, 12), Margin = new Thickness(10, 6, 16, 10),
            Opacity = pending ? 0.7 : 1,
            Child = content,
        };
        var first0 = t.Notes[0];
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card, $"{(first0.Claude ? "Claude" : first0.Author)}, line {t.Line}{(t.Resolved ? ", resolved" : "")}: {first0.Text}");
        var row = RowGrid();
        Grid.SetColumn(card, 2);
        Grid.SetColumnSpan(card, 2);
        row.Children.Add(card);
        return row;
    }

    /// <summary>Reply and Resolve under an open thread; Reply opens a box with Comment and Cancel in its place.</summary>
    private StackPanel Actions(ReviewThread t, string repoPath, StackPanel content)
    {
        var reply = CrewButton("\uE97A", "Reply", text: true);
        var resolve = CrewButton("\uE73E", "Resolve", text: true);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(30, 0, 0, 0), Children = { reply, resolve } };

        resolve.Click += async (_, _) =>
        {
            reply.IsEnabled = resolve.IsEnabled = false;
            if (await ResolveAsync(repoPath, t)) Toast(resolve, "Comment resolved");
            else reply.IsEnabled = resolve.IsEnabled = true;
        };

        reply.Click += (_, _) =>
        {
            var box = new TextBox
            {
                PlaceholderText = t.Local ? "Reply (kept in Crew: no pull request)" : "Reply on the pull request",
                AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64, MaxHeight = 220,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, "Reply");
            // @ suggests the thread's people, then the repo's on GitHub.
            var inThread = t.Notes.Where(n => !n.Claude && n.Author != "You").Select(n => n.Author).ToList();
            MentionPopup.Attach(box, partial => PrComments.Suggest(partial, inThread, PeopleOf(repoPath)));
            var send = CrewButton("\uE724", "Comment", primary: true);
            var cancel = CrewButton("", "Cancel", text: true);
            send.IsEnabled = false;
            box.TextChanged += (_, _) => send.IsEnabled = box.Text.Trim().Length > 0;
            var editor = new StackPanel
            {
                Spacing = 8, Margin = new Thickness(38, 0, 0, 0),
                Children = { box, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { send, cancel } } },
            };
            void Close()
            {
                content.Children.Remove(editor);
                if (!content.Children.Contains(actions)) content.Children.Add(actions);
            }
            cancel.Click += (_, _) => Close();
            async Task Send()
            {
                var text = box.Text.Trim();
                if (text.Length == 0) return;
                send.IsEnabled = box.IsEnabled = false;
                if (await ReplyAsync(repoPath, t, text)) return; // redrawn with the reply
                send.IsEnabled = box.IsEnabled = true;
            }
            send.Click += async (_, _) => await Send();
            // Ctrl+Enter sends, as in GitHub.
            var enter = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.Enter, Modifiers = Windows.System.VirtualKeyModifiers.Control };
            enter.Invoked += async (_, e) => { e.Handled = true; await Send(); };
            box.KeyboardAccelerators.Add(enter);
            content.Children.Remove(actions);
            content.Children.Add(editor);
            box.Focus(FocusState.Programmatic);
        };
        return actions;
    }

    /// <summary>Replies in the thread: on the pull request, or in Crew for a Crew-only thread.</summary>
    private async Task<bool> ReplyAsync(string repoPath, ReviewThread t, string text)
    {
        var repo = Repo(repoPath);
        try
        {
            if (t.Local || repo.Pr is null)
                Swap(repo, t, t with { Notes = [.. t.Notes, new ThreadNote(0, "You", DateTimeOffset.Now, text, false)] });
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
        if (done > 0) Toast(_resolveAll, $"Resolved {done} comment{(done == 1 ? "" : "s")}");
    }

    /// <summary>Asks first (naming the pull request and the comments still open), then squash-merges it on GitHub.</summary>
    private void ConfirmMerge()
    {
        var prs = OpenPrs();
        if (prs.Count == 0) return;
        var open = OpenClaude().Count;
        var what = string.Join(", ", prs.Select(x => $"#{x.Pr.Number} into {x.Pr.Base}"));
        var text = new TextBlock
        {
            Text = $"Squash and merge {what}?" + (open > 0 ? $"\n{open} of Claude's comment{(open == 1 ? " is" : "s are")} still open." : ""),
            TextWrapping = TextWrapping.Wrap, MaxWidth = 300, Foreground = Theme.B(Theme.Current.Text1),
        };
        var go = CrewButton("\uE73E", "Squash and merge", primary: true);
        var keep = CrewButton("", "Cancel", text: true);
        var flyout = new Flyout
        {
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Top,
            Content = new StackPanel { Spacing = 12, Children = { text, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { go, keep } } } },
        };
        keep.Click += (_, _) => flyout.Hide();
        var started = false; // a double click merges once
        go.Click += async (_, _) =>
        {
            if (started) return;
            started = true;
            go.IsEnabled = false;
            flyout.Hide();
            await MergeAsync(prs);
        };
        flyout.ShowAt(_merge);
    }

    private async Task MergeAsync(List<(string RepoPath, PullRequest Pr)> prs)
    {
        _merge.IsEnabled = false;
        var merged = new List<string>();
        foreach (var (path, pr) in prs)
        {
            try { await Task.Run(() => Prs.MergeAsync(path, pr.Number, "squash", CancellationToken.None)); }
            catch (Exception ex)
            {
                Log.Write($"diff {_key}: merge #{pr.Number}: {ex.Message}");
                Toast(_merge, $"Couldn't merge #{pr.Number}: " + ex.Message, error: true);
                continue;
            }
            merged.Add($"#{pr.Number}");
            var repoName = System.IO.Path.GetFileName(path.TrimEnd('\\', '/'));
            try { await _host.PostCommentAsync(_key, $"Squashed and merged pull request #{pr.Number} ({pr.Head} → {pr.Base}, in {repoName}): {pr.Url}", CancellationToken.None, null); }
            catch (Exception ex) { Log.Write($"diff {_key}: Jira note after merge: {ex.Message}"); }
            try { await Task.Run(() => _host.Git.FetchNowAsync(path, CancellationToken.None)); }
            catch (Exception ex) { Log.Write($"diff {_key}: fetch after merge: {ex.Message}"); }
            Review.Repos.Remove(path); // the pull request is closed now
        }
        if (merged.Count > 0)
        {
            Toast(_merge, $"Pull request {string.Join(", ", merged)} squashed and merged; noted on Jira");
            await LoadAsync();
        }
        UpdateFooter();
    }
}
