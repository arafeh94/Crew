using Crew.App.Services;
using Crew.Core.Ai;
using Crew.Core.Git;
using Crew.Core.Widgets;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A thread started from a Jira issue (its Start plan) carries the issue to a pull request (spec 1): under the thread's
/// header, the issue (key and status, in its colour) and the pull request once there is one; then the steps, Plan ·
/// Build · Test · PR · Jira, done ones ticked, with the next one as a button. Every step is a click (never run by
/// itself) and none is a gate. What's done is read from the thread (<see cref="IssueFlow"/>). Jira hears only from a
/// click: Post plan (the Plan step), and Update Jira's comment and move, through AppHost so every view of the issue
/// changes with it.
/// </summary>
internal sealed partial class GitPage
{
    private readonly StackPanel _issueBar = new() { Spacing = 8, Padding = new Thickness(12, 0, 12, 10), Visibility = Visibility.Collapsed };
    private Button _issueChip = null!;
    private TextBlock _issueLine = null!;
    private Button _prChip = null!;
    private readonly Border _prReview = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Dictionary<IssueStep, Button> _stepChips = [];
    private Button _stepGo = null!;
    /// <summary>The thread the bar shows (its issue and steps), so a click acts on it even after the thread on screen changes.</summary>
    private (string Repo, string Id, string Key)? _issueShown;

    /// <summary>Each issue's status as last seen (the issue cache, a read, or a patch from <c>AppHost.Issues</c>).</summary>
    private readonly Dictionary<string, string> _issueStatus = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _issueReading = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Update Jira's comment as written (by Claude, then the user), by thread: closing the box keeps it.</summary>
    private readonly Dictionary<(string Repo, string Id), string> _reports = [];
    private readonly HashSet<(string Repo, string Id)> _reportsWriting = [];

    private StackPanel IssueBar()
    {
        _issueChip = ComposerKit.Chip("", small: true);
        _issueLine = (TextBlock)_issueChip.Content;
        _issueChip.Click += (_, _) => { if (_issueShown is { } s) App.OpenIssue(s.Key); };
        Hint(_issueChip, "Open the issue");
        _prChip = ComposerKit.Chip("", small: true);
        _prChip.Click += (_, _) => { if (_issueShown is { } s && Thread(s.Repo, s.Id)?.PrNumber is { } n) _openPr(s.Repo, n); };
        Hint(_prChip, "Open the pull request");
        var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _issueChip, _prChip, _prReview } };

        var steps = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        foreach (var step in IssueFlow.Steps)
        {
            var chip = ComposerKit.Chip(IssueFlow.Label(step), glyph: "\uEA3A", small: true);
            chip.Padding = new Thickness(8, 3, 9, 4);
            chip.Click += (_, _) => RunStep(step, chip);
            _stepChips[step] = chip;
            steps.Children.Add(chip);
        }
        _stepGo = CrewButton("\uE945", GitAssist.DoIt, primary: true);
        _stepGo.VerticalAlignment = VerticalAlignment.Center;
        _stepGo.Click += (_, _) => { if (_issueShown is { } s && Thread(s.Repo, s.Id) is { } t && IssueFlow.Next(IssueFlow.Done(t, ChangeRole)) is { } next) RunStep(next, _stepGo); };
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // Five steps don't fit a narrow panel beside the button: they scroll sideways instead of pushing it out.
        var stepScroll = new ScrollViewer
        {
            Content = steps,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Enabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Disabled,
        };
        Grid.SetColumn(_stepGo, 1);
        row.Children.Add(stepScroll);
        row.Children.Add(_stepGo);
        _issueBar.Children.Add(chips);
        _issueBar.Children.Add(row);

        // The status follows Jira wherever it changes (this issue's tab, the board, Update Jira).
        _host.Issues.Changed += patch =>
        {
            if (patch.Status is not { } status) return;
            _root.DispatcherQueue.TryEnqueue(() =>
            {
                _issueStatus[patch.Key] = status;
                if (_issueShown is { } s && string.Equals(s.Key, patch.Key, StringComparison.OrdinalIgnoreCase)) ShowIssueBar();
            });
        };
        return _issueBar;
    }

    /// <summary>The bar for the thread on screen, changed in place: hidden for a thread with no issue or an agent's.</summary>
    private void ShowIssueBar()
    {
        var thread = Thread(_threadId);
        if (thread is not { IsAgent: false, IssueKey: { } key })
        {
            _issueShown = null;
            _issueBar.Visibility = Visibility.Collapsed;
            return;
        }
        _issueShown = (ChatRepo, thread.Id, key);
        _issueBar.Visibility = Visibility.Visible;
        var p = P;

        var status = StatusOf(key);
        ShowStatusLine(_issueLine, status is null ? key : key + " \u00B7 ", status ?? "", "");
        LinkOpenPr(thread);
        if (thread.PrNumber is { } number)
        {
            ComposerKit.SetChip(_prChip, null, $"PR #{number}");
            _prChip.Visibility = Visibility.Visible;
            var review = ReviewOf(number);
            if (review is { } state) _prReview.Child = MergeDialog.ReviewPill(state);
            _prReview.Visibility = review is null ? Visibility.Collapsed : Visibility.Visible;
        }
        else
        {
            _prChip.Visibility = Visibility.Collapsed;
            _prReview.Visibility = Visibility.Collapsed;
        }

        var done = IssueFlow.Done(thread, ChangeRole);
        var next = IssueFlow.Next(done);
        foreach (var (step, chip) in _stepChips)
        {
            var isDone = done.Contains(step);
            ComposerKit.SetChip(chip, isDone ? "\uE73E" : "\uEA3A", IssueFlow.Label(step));
            if (chip.Content is StackPanel { Children: [FontIcon icon, ..] }) icon.Foreground = Theme.B(isDone ? p.Success : step == next ? p.AccentText : p.Text3);
            ComposerKit.PaintChip(chip, filled: isDone, accent: step == next);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip, $"{IssueFlow.Label(step)}{(isDone ? ", done" : "")}");
        }
        Hint(_stepChips[IssueStep.Plan], thread.Marked(IssueFlow.PlanPosted) ? $"Posted on {key}" : "Post to Jira");

        // The next step as a button, while nothing runs. Build's Do it already shows under the plan when that's the last answer.
        var go = next is { } n && !thread.IsWorking && !Busy(ChatRepo, thread.Id) ? GoOf(thread, n, done) : null;
        if (go is { } g) Relabel(_stepGo, g.Glyph, g.Label);
        _stepGo.Visibility = go is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>The next step's button: its icon and word; null when there's nothing to click (Claude plans first, or Do it shows).</summary>
    private (string Glyph, string Label)? GoOf(GitThread thread, IssueStep step, IReadOnlySet<IssueStep> done) => step switch
    {
        IssueStep.Plan => null,
        IssueStep.Build when IssueFlow.NeedsBranch(thread.Branch, MainBranch(), done) => ("\uE710", "New branch"),
        IssueStep.Build when thread.Turns.LastOrDefault() is { } last && DoItShows(thread, last.At) => null,
        IssueStep.Build => ("\uE945", GitAssist.DoIt),
        IssueStep.Test => ("\uE768", "Run tests"),
        IssueStep.Pr => ("", "Create PR"), // as the branch's own Create PR
        _ => ("\uE724", "Update Jira"),
    };

    /// <summary>The issue's status as last seen; the first time, read once in the background (then the bar shows it).</summary>
    private string? StatusOf(string key)
    {
        if (_issueStatus.TryGetValue(key, out var known)) return known;
        if (_host.CachedIssue(key) is { } cached) return _issueStatus[key] = cached.Issue.Status;
        if (_issueReading.Add(key)) _ = ReadIssueAsync(key);
        return null;
    }

    private async Task ReadIssueAsync(string key)
    {
        try
        {
            var ctx = await Task.Run(() => _host.LoadIssueAsync(key, CancellationToken.None));
            _issueStatus[key] = ctx.Issue.Status;
            if (_issueShown?.Key == key) ShowIssueBar();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Write($"git: couldn't read {key} for its thread: {First(ex.Message)}");
        }
    }

    /// <summary>An open pull request from the thread's branch (or naming its issue) that the thread doesn't know yet: linked.</summary>
    private void LinkOpenPr(GitThread thread)
    {
        if (thread.PrNumber is not null || thread.IssueKey is not { } key || _prsRepo != _repo || ChatRepo != _repo || _prLists.GetValueOrDefault("open") is not { } open) return;
        if (PullRequests.ForIssue([.. open.Select(x => x.Pr)], key, thread.Branch) is not { } pr) return;
        var (repo, id) = (_repo, thread.Id);
        _root.DispatcherQueue.TryEnqueue(() => Change(repo, id, t => t with { PrNumber = t.PrNumber ?? pr.Number }));
    }

    /// <summary>The pull request's review, from the open list: null when it isn't there or nobody's asked to review.</summary>
    private PrReviewState? ReviewOf(int number) =>
        _prsRepo != _repo ? null : _prLists.GetValueOrDefault("open")?.FirstOrDefault(x => x.Pr.Number == number)?.ReviewDecision switch
        {
            "APPROVED" => PrReviewState.Approved,
            "CHANGES_REQUESTED" => PrReviewState.ChangesRequested,
            "REVIEW_REQUIRED" => PrReviewState.Pending,
            _ => null,
        };

    /// <summary>A pull request made from <paramref name="branch"/>: the issue threads on that branch take it.</summary>
    private void LinkPr(string repo, string branch, int number)
    {
        foreach (var t in _host.GitThreads.All(repo).Where(t => t.IssueKey is not null && t.PrNumber is null && t.Branch == branch && !t.IsAgent))
            Change(repo, t.Id, x => x with { PrNumber = number });
    }

    /// <summary>The issue a branch's thread works on (Create PR puts its key in the title), if any.</summary>
    private (string Key, string Topic)? IssueOfBranch(string repo, string branch) =>
        _host.GitThreads.All(repo).FirstOrDefault(t => t.IssueKey is not null && t.Branch == branch && !t.IsAgent) is { IssueKey: { } key } t
            ? (key, IssueFlow.Topic(key, t.Title)) : null;

    // ---- The steps -----------------------------------------------------------------------------------------------------

    private async void RunStep(IssueStep step, FrameworkElement at)
    {
        if (_issueShown is not { } s || s.Repo != ChatRepo || Thread(s.Repo, s.Id) is not { } thread) return;
        if (thread.IsWorking || Busy(s.Repo, s.Id)) { Toast(_root, "Crew AI is still working on this thread."); return; }
        // A branch and a pull request are made on the page: on the thread's repository, not another of its project.
        if (step is IssueStep.Build or IssueStep.Pr && (!await OnRepoAsync(s.Repo) || _threadId != s.Id)) return;
        var done = IssueFlow.Done(thread, ChangeRole);
        switch (step)
        {
            case IssueStep.Plan:
                _ = PostPlanAsync(at, s.Repo, thread, s.Key);
                break;
            case IssueStep.Build when IssueFlow.NeedsBranch(thread.Branch, MainBranch(), done) && MainBranch() is { } main:
                IssueBranchBox(s.Repo, s.Id, s.Key, main, at);
                break;
            case IssueStep.Build:
                if (thread.Turns.LastOrDefault() is { Role: ChatTurn.Claude, ReadOnly: true, Error: null } plan && DoItShows(thread, plan.At)) DoIt(s.Repo, s.Id, plan);
                else if (ToAuto()) Ask(GitAssist.DoIt, followUp: true, into: s.Id);
                break;
            case IssueStep.Test:
                if (ToAuto()) Ask(IssueFlow.TestRequest, followUp: true, into: s.Id);
                break;
            case IssueStep.Pr:
                CreatePr(at, thread.Branch);
                break;
            case IssueStep.Jira:
                ShareThread(at, s.Repo, s.Id, s.Key);
                break;
        }
    }

    /// <summary>Post plan: Claude's last read-only answer as a comment on the issue, after a confirm at the chip.</summary>
    private async Task PostPlanAsync(FrameworkElement at, string repo, GitThread thread, string key)
    {
        if (thread.Turns.LastOrDefault(t => t.Role == ChatTurn.Claude && t.ReadOnly && t.Error is null && t.Text.Length > 0) is not { } plan)
        {
            Toast(_root, "Crew AI plans first: there's no plan to post yet.");
            return;
        }
        var again = thread.Marked(IssueFlow.PlanPosted);
        if (!await InlineConfirm.AtAsync(at, again ? $"Post the plan to {key} again?" : $"Post the plan to {key}?", "Post")) return;
        try
        {
            await _host.PostCommentAsync(key, IssueFlow.PlanComment(plan.Text), CancellationToken.None);
            Change(repo, thread.Id, t => t.Mark(IssueFlow.PlanPosted));
            Toast(_root, $"Posted the plan on {key}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Toast(_root, $"Couldn't post the plan on {key}: {First(ex.Message)}", error: true);
        }
    }

    /// <summary>Build on the main branch: the issue's branch first (named from its key and title), the thread moved onto it.</summary>
    private void IssueBranchBox(string repo, string id, string key, string from, FrameworkElement at)
    {
        var issue = _host.CachedIssue(key)?.Issue;
        var name = GitBranches.Name(key, issue?.Summary ?? IssueFlow.Topic(key, Thread(repo, id)?.Title ?? ""), issue?.Type);
        NewBranchBox(from, made: branch =>
        {
            Change(repo, id, t => t with { Branch = branch });
            // The issue's branch, as the branch dialog on its page records it: the board and the issue find it.
            var made = new Crew.Core.Settings.IssueBranch(repo, branch, from);
            _host.Settings.IssueBranches[key] = made;
            var onDisk = _host.SettingsStore.Load();
            onDisk.IssueBranches[key] = made;
            _host.SettingsStore.Save(onDisk);
        }).ShowAt(at, name);
    }

    /// <summary>Into Auto for a step that changes code (Build, Test); false (with a toast) when the model has no Auto.</summary>
    private bool ToAuto()
    {
        if (!GitAssist.CanAuto(_host.Settings))
        {
            Toast(_root, "This model has no Auto: pick another one to make the change.", error: true);
            return false;
        }
        if (!GitAssist.Auto(_host.Settings))
        {
            PickMode(readOnly: false);
            var branch = _selBranch ?? _current;
            Toast(_root, branch.Length > 0 ? $"Switched to Auto: Crew AI commits the change on {branch}." : "Switched to Auto.");
        }
        return true;
    }

    /// <summary>
    /// Update Jira and Share (spec 8): a summary of the thread and its changes, written by the thread's model and
    /// editable here. With an issue: a comment for it and the status to move it to (its own moves, as the issue's page
    /// offers them; none keeps it), Post sends both. Copy puts it on the clipboard as Markdown, issue or not.
    /// </summary>
    private void ShareThread(FrameworkElement at, string repo, string id, string? key)
    {
        var p = P;
        var slot = (repo, id);
        var box = new TextBox
        {
            Text = _reports.GetValueOrDefault(slot) ?? "",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 170,
            PlaceholderText = "Comment",
        };
        box.Paste += async (_, e) =>
        {
            e.Handled = true;
            try
            {
                var content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
                if (content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text)) PasteText(box, await content.GetTextAsync(), null);
            }
            catch (Exception ex) { Toast(_root, "Couldn't paste: " + First(ex.Message), error: true); }
        };
        box.TextChanged += (_, _) => { if (!_reportsWriting.Contains(slot)) _reports[slot] = box.Text; };
        var bones = SkeletonLines(5);
        bones.Margin = new Thickness(12, 12, 12, 0);
        bones.IsHitTestVisible = false;
        var write = new Grid { Children = { box, bones } };
        var moveHolder = new Border { Child = Bone(160, 32) };
        var move = new StackPanel
        {
            Spacing = 4,
            Children = { new TextBlock { Text = "MOVE TO", FontSize = 10, FontWeight = FontWeights.SemiBold, CharacterSpacing = 100, Foreground = Theme.B(p.Text3) }, moveHolder },
        };
        var post = CrewButton("\uE724", "Post", primary: true);
        var copy = CrewButton("\uE8C8", "Copy", primary: key is null);
        var cancel = CrewButton("", "Cancel");
        if (key is null) post.Visibility = move.Visibility = Visibility.Collapsed;
        var flyout = new Flyout
        {
            FlyoutPresenterStyle = BranchDropdown.Presenter(480, new Thickness(20, 16, 20, 16)),
            Content = new StackPanel
            {
                Width = 420,
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = key is null ? "Share this thread" : $"Comment on {key}", FontSize = 16, FontWeight = FontWeights.SemiBold },
                    write,
                    move,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { post, copy, cancel } },
                },
            },
        };
        void ShowWriting()
        {
            var writing = _reportsWriting.Contains(slot);
            bones.Visibility = writing ? Visibility.Visible : Visibility.Collapsed;
            box.IsReadOnly = writing;
            box.Opacity = writing ? 0 : 1;
            post.IsEnabled = copy.IsEnabled = !writing;
        }
        cancel.Click += (_, _) => flyout.Hide();
        copy.Click += (_, _) =>
        {
            var text = box.Text.Trim();
            if (text.Length == 0) { Toast(_root, "Nothing to copy yet."); return; }
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(IssueFlow.Markdown(Thread(repo, id)?.Title ?? "Ask AI", text));
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            flyout.Hide();
            Toast(_root, "Copied as Markdown");
        };

        GridPicker? picker = null;
        IReadOnlyList<Crew.Core.Jira.Transition>? moves = null;
        if (key is not null) _ = LoadMovesAsync(key);
        async Task LoadMovesAsync(string key)
        {
            try
            {
                var status = StatusOf(key) ?? (await Task.Run(() => _host.LoadIssueAsync(key, CancellationToken.None))).Issue.Status;
                moves = _host.KnownMoves(key, status) ?? await _host.MovesAsync(key, status, CancellationToken.None);
                picker = MovePicker.Build(key, status, await MovePicker.MenuAsync(key, status, moves), command: false);
                moveHolder.Child = picker?.Root ?? new TextBlock { Text = $"Stays {status}", Foreground = Theme.B(p.Text2) };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                moveHolder.Child = new TextBlock { Text = "Couldn't read the moves", Foreground = Theme.B(p.Text2) };
                Log.Write($"git: {key}'s moves for Update Jira: {First(ex.Message)}");
            }
        }

        post.Click += async (_, _) =>
        {
            if (key is null) return;
            var text = box.Text.Trim();
            if (text.Length == 0) { Toast(_root, "Write the comment first."); return; }
            var pick = picker?.Selected is { Length: > 0 } tag ? tag : null;
            flyout.Hide();
            try
            {
                await _host.PostCommentAsync(key, text, CancellationToken.None);
                _reports.Remove(slot);
                string? moved = null;
                if (pick is not null) moved = (await _host.TransitionAsync(key, pick, CancellationToken.None, moves)).ToStatus;
                Change(repo, id, t => t.Mark(IssueFlow.Reported));
                Toast(_root, moved is null ? $"Posted on {key}" : $"Posted on {key} and moved it to {moved}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Toast(_root, $"Couldn't update {key}: {First(ex.Message)}", error: true);
            }
        };

        flyout.Closed += (_, _) => _reportDone = null;
        _reportDone = () => { if (_reports.GetValueOrDefault(slot) is { } t) box.Text = t; ShowWriting(); };
        if (!_reports.ContainsKey(slot) && !_reportsWriting.Contains(slot)) _ = WriteReportAsync(repo, id, key);
        ShowWriting();
        flyout.ShowAt(at);
    }

    /// <summary>The open Update Jira box shows Claude's comment when it lands (null while it's closed).</summary>
    private Action? _reportDone;

    private async Task WriteReportAsync(string repo, string id, string? key)
    {
        var slot = (repo, id);
        _reportsWriting.Add(slot);
        try
        {
            if (Thread(repo, id) is not { } thread) return;
            var history = thread.Turns.Select(t => (Mine: t.Role == ChatTurn.User, Text: ForClaude(t))).Where(t => t.Text.Length > 0).ToList();
            var pr = thread.PrNumber is { } n ? _prLists.GetValueOrDefault("open")?.FirstOrDefault(x => x.Pr.Number == n)?.Pr : null;
            var prLine = thread.PrNumber is { } number ? IssueFlow.PrLine(number, pr?.Title ?? (key is null ? thread.Title : IssueFlow.Topic(key, thread.Title)), pr?.Url) : null;
            var commits = LandedIn(repo, id).Select(c => $"{c.Commit!.Short} {c.Commit.Subject}").ToList();
            var state = State();
            var (answer, _, error) = await Task.Run(() => GitAssist.AskAsync(_host.Relay, state, history, IssueFlow.ReportQuestion(key, prLine, commits), _host.Settings,
                CancellationToken.None, _host.Health, repo, q => RelayAgents.ReadOnlyRunsGit(q), limit: RelayClient.CallTimeout)); // no Stop here
            if (answer is null) Toast(_root, $"Crew AI couldn't write the {(key is null ? "summary" : "comment for " + key)}: {error ?? "no answer"}", error: true);
            else _reports[slot] = answer.Text.Trim();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Toast(_root, $"Crew AI couldn't write the {(key is null ? "summary" : "comment for " + key)}: {First(ex.Message)}", error: true);
        }
        finally
        {
            _reportsWriting.Remove(slot);
            _reportDone?.Invoke();
        }
    }

    /// <summary>The Plan card's Open thread on an issue's page: the Git tab on the thread's repo, the thread on screen.</summary>
    public async Task OpenIssueThreadAsync(string repo, string id)
    {
        try
        {
            if (repo != _repo) await OpenRepoAsync(repo);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Toast(_root, $"Couldn't open {Name(repo)}: {First(ex.Message)}", error: true);
            return;
        }
        if (repo != _repo) return;
        ScopeChat(_host.GitThreads.Get(repo, id)?.Link is null ? repo : null);
        if (Thread(id) is null) return;
        if (_aiFolded) { FoldAssistant(false); AiFolded.Save(0); }
        OpenThread(id);
    }
}
