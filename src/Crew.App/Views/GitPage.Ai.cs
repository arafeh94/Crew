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
/// The Git tab's assistant (the right column): a conversation about this repo, with what's on screen as its context
/// (<see cref="GitAssist"/>), and the repo's own suggestions under it, each a click away (pull, pull all, push, PR).
/// </summary>
internal sealed partial class GitPage
{
    private readonly AgentConversation _chat = new("Ask about this repo (why a pull was skipped, what a commit does), or ask for a change: Claude makes it on a new branch.");
    private readonly AgentBar _ask = new("Ask, or ask for a change…");

    /// <summary>A change card's turn in the conversation (its text is the card's id).</summary>
    private const string ChangeRole = "change";
    private readonly Dictionary<string, GitChangeCard> _cards = [];

    /// <summary>A Run under way or done: the repo and worktree it works in, and how to stop it.</summary>
    private sealed class ChangeRun(string repo, string folder)
    {
        public string Repo { get; } = repo;
        public string Folder { get; } = folder;
        public CancellationTokenSource Stop { get; } = new();

        /// <summary>The commit the worktree started at: what changed is counted from here.</summary>
        public string Start { get; set; } = "HEAD";
    }

    private readonly Dictionary<GitChangeCard, ChangeRun> _runs = [];
    private readonly List<ChatTurn> _turns = [];
    private readonly StackPanel _suggestions = new() { Spacing = 6 };
    private readonly Dictionary<string, Button> _suggestionButtons = [];
    private readonly TextBlock _askWhere = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    /// <summary>The picked commit's diff for the assistant, and the open file it starts with (null: not read yet).</summary>
    private (string Commit, string? Open, bool Whole, string Text)? _commitDiffForAi;
    private bool _asking;

    // Ask Claude folds to a strip on the right edge (kept between runs).
    private readonly ColumnDefinition _aiColumn = new();
    private Grid _aiPanel = null!;
    private Border _aiStrip = null!;
    private ResizeGrip? _aiGrip;
    private bool _aiFolded, _aiWide;
    private Grid _aiHolder = null!;
    private Grid _middle = null!;
    private readonly FontIcon _wideIcon = new() { Glyph = "\uE72B", FontSize = 14 }; // ← grows left; → back

    private Grid AssistantColumn()
    {
        var p = P;
        _askWhere.Foreground = Theme.B(p.Text3);
        var head = new Grid { ColumnSpacing = 8, Padding = new Thickness(16, 12, 16, 12), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(0, 0, 0, 1) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock { Text = "Ask Claude", FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        _askWhere.HorizontalAlignment = HorizontalAlignment.Right;
        var fold = IconButton("\uE76C", "Fold Ask Claude");
        fold.Margin = new Thickness(0, -6, -8, -6);
        fold.Click += (_, _) => { FoldAssistant(true); AiFolded.Save(1); };
        // First, at the left edge it moves: expand over the middle (the graph and commit step aside), or back.
        var wide = IconButton(_wideIcon, "Expand Ask Claude");
        wide.Margin = new Thickness(-8, -6, 0, -6);
        wide.Click += (_, _) => WidenAssistant(!_aiWide);
        Grid.SetColumn(title, 1);
        Grid.SetColumn(_askWhere, 2);
        Grid.SetColumn(fold, 3);
        head.Children.Add(title);
        head.Children.Add(wide);
        head.Children.Add(_askWhere);
        head.Children.Add(fold);
        _chat.Root.Padding = new Thickness(14, 8, 14, 0);
        _chat.Custom = turn => turn.Role == ChangeRole && _cards.TryGetValue(turn.Text, out var card) ? card.Root : null;
        var suggested = new StackPanel { Spacing = 6, Padding = new Thickness(16, 4, 16, 4), Children = { DescriptionView.Caps("Suggested", p.Text3), _suggestions } };
        _ask.Root.Margin = new Thickness(10, 6, 10, 12);
        _ask.Root.MaxWidth = double.PositiveInfinity;
        _ask.Send += () => Ask(_ask.Request());
        var panel = new Grid { Background = Theme.B(p.Card), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Margin = new Thickness(8, 12, 12, 12) };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_chat.Root, 1);
        Grid.SetRow(suggested, 2);
        Grid.SetRow(_ask.Root, 3);
        panel.Children.Add(head);
        panel.Children.Add(_chat.Root);
        panel.Children.Add(suggested);
        panel.Children.Add(_ask.Root);
        _suggestions.Tag = suggested;
        _aiPanel = panel;

        // Folded: a strip with the panel's mark; a click opens it again.
        _aiStrip = FoldedStrip("\uE76B", new Viewbox { Width = 16, Height = 16, Child = ClaudeIcon() }, "Open Ask Claude", new Thickness(0, 12, 12, 12), () => { FoldAssistant(false); AiFolded.Save(0); });
        return new Grid { Children = { panel, _aiStrip } };
    }

    /// <summary>A side panel folded (Ask Claude, the branches): an arrow and the panel's icon, and either opens it again.</summary>
    private static Border FoldedStrip(string arrow, UIElement icon, string name, Thickness margin, Action open)
    {
        var p = P;
        var byArrow = IconButton(arrow, name);
        var byIcon = IconButton(icon, name);
        byArrow.Click += (_, _) => open();
        byIcon.Click += (_, _) => open();
        return new Border
        {
            Width = 44,
            Margin = margin,
            Padding = new Thickness(0, 8, 0, 8),
            Background = Theme.B(p.Card),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Visibility = Visibility.Collapsed,
            Child = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center, Children = { byArrow, byIcon } },
        };
    }

    /// <summary>Folds Ask Claude to its strip (the middle takes the room) or opens it at its kept width.</summary>
    private void FoldAssistant(bool fold)
    {
        if (fold && _aiWide) WidenAssistant(false);
        _aiFolded = fold;
        _aiPanel.Visibility = fold ? Visibility.Collapsed : Visibility.Visible;
        _aiStrip.Visibility = fold ? Visibility.Visible : Visibility.Collapsed;
        if (_aiGrip is not null) _aiGrip.Visibility = _aiPanel.Visibility;
        _aiColumn.Width = fold ? GridLength.Auto : ResizeGrip.ColumnWidth(AiWidth, 390, 280, 760);
    }

    /// <summary>Ask Claude across the middle too (the branch's graph and commit step aside), or back beside them.</summary>
    private void WidenAssistant(bool wide)
    {
        _aiWide = wide;
        _middle.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumn(_aiHolder, wide ? 1 : 2);
        Grid.SetColumnSpan(_aiHolder, wide ? 2 : 1);
        if (_aiGrip is not null) _aiGrip.Visibility = wide || _aiFolded ? Visibility.Collapsed : Visibility.Visible;
        _wideIcon.Glyph = wide ? "\uE72A" : "\uE72B";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName((UIElement)_wideIcon.Parent ?? _wideIcon, wide ? "Back beside the graph" : "Expand Ask Claude");
    }

    /// <summary>The header's "repo · branch": the branch Claude is looking at (the one picked, else the one checked out).</summary>
    private void ShowAskWhere() =>
        _askWhere.Text = _repo.Length == 0 ? "" : (_selBranch ?? _current) is { Length: > 0 } b ? $"{Name(_repo)} · {b}" : Name(_repo);

    private void ResetAssistant()
    {
        _turns.Clear();
        _chat.Show(_turns);
        ShowAskWhere();
    }

    /// <summary>What the assistant sees: the repo's state and what's picked on screen.</summary>
    private GitState State() => new(Name(_repo), _current, _dirty, _branches, _stashes, _lastPullAll, _selBranch, _selCommit,
        _selCommit is null ? null : _commitFiles);

    /// <summary>Asks the assistant (a toast's Ask AI, a suggestion, Explain, or the box).</summary>
    /// <param name="whole">About the commit itself: its whole diff goes, not only the open file's.</param>
    private async void Ask(string question, bool whole = false)
    {
        question = question.Trim();
        if (question.Length == 0 || _asking || _repo.Length == 0) return;
        if (_aiFolded) { FoldAssistant(false); AiFolded.Save(0); }
        _asking = true;
        var history = _turns.Where(t => t.Role is ChatTurn.User or ChatTurn.Claude).Select(t => (t.Role == ChatTurn.User, t.Text)).ToList();
        _turns.Add(new ChatTurn(ChatTurn.User, question, DateTimeOffset.Now));
        _chat.Show(_turns, thinking: true);
        _ask.Clear();
        try
        {
            // What's on screen when the question is sent: picking something else while its diff is read doesn't change it.
            var state = State();
            var (repo, commit, open) = (_repo, _selCommit, _openFile);
            // Asked now: files may have changed in an editor since the page was read, and a new file counts.
            state = state with { Dirty = await Task.Run(() => _git.DirtyAsync(repo, CancellationToken.None, newFiles: true)) };
            state = state with { OpenFile = commit is null ? null : open, WholeCommit = whole && commit is not null };
            // Read only for a model that can't run git: one in Auto looks the commit up itself.
            if (commit is { } c && GitAssist.NeedsDiff(_host.Settings, _host.Settings.GitAskReadOnly))
            {
                if (_commitDiffForAi is not { } kept || kept.Commit != c.Hash || kept.Open != open || kept.Whole != whole)
                {
                    var files = await _git.FilesAsync(repo, c.Hash, CancellationToken.None); // remembered: the list may still be loading
                    kept = (c.Hash, open, whole, await CommitDiffAsync(repo, c, GitAssist.DiffFiles(files, open, whole), whole ? GitAssist.MaxDiff : GitAssist.ShortDiff));
                    state = state with { CommitFiles = files };
                    _commitDiffForAi = kept;
                }
                state = state with { CommitDiff = kept.Text };
            }
            var (answer, by, error) = await Task.Run(() => GitAssist.AskAsync(_host.Relay, state, history, question, _host.Settings, CancellationToken.None, _host.Health, repo));
            _turns.Add(answer is not null ? new ChatTurn(ChatTurn.Claude, answer.Text, DateTimeOffset.Now, By: by) : new ChatTurn(ChatTurn.Claude, "", DateTimeOffset.Now, Error: error ?? "No answer."));
            if (answer?.Plan is { } plan) _turns.Add(new ChatTurn(ChangeRole, NewCard(plan, question), DateTimeOffset.Now));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("git ask", ex);
            _turns.Add(new ChatTurn(ChatTurn.Claude, "", DateTimeOffset.Now, Error: First(ex.Message)));
        }
        finally
        {
            _asking = false;
            _chat.Show(_turns);
        }
    }

    // ---- Changes: Claude works in a worktree of its own ---------------------------------------------------------

    /// <summary>A plan Claude offered: its card, kept by id for the conversation; its buttons run here.</summary>
    private string NewCard(GitPlan plan, string request)
    {
        var id = Guid.NewGuid().ToString("N");
        var card = new GitChangeCard(plan, request, _current);
        card.Run += () => _ = RunChangeAsync(card);
        card.Change += () =>
        {
            _ask.Input.Text = "Change the plan: ";
            _ask.Input.SelectionStart = _ask.Input.Text.Length;
            _ask.Focus();
        };
        card.Stop += () => { if (_runs.TryGetValue(card, out var run)) run.Stop.Cancel(); };
        card.Commit += message => _ = CommitChangeAsync(card, message);
        card.Discard += () => _ = DiscardChangeAsync(card);
        card.ShowFile += f => _ = ShowChangeFileAsync(card, f);
        _cards[id] = card;
        return id;
    }

    /// <summary>
    /// Run: a new worktree on the plan's branch (from the branch on screen), then a Claude Code task (Relay) in it, its
    /// steps on the card as they happen. It ends with what changed; a stop or a failure throws the worktree away.
    /// </summary>
    private async Task RunChangeAsync(GitChangeCard card)
    {
        if (_host.RelayTasks is not { } tasks)
        {
            Toast(_root, "Relay isn't set up for agent tasks: Settings → AI analysis.", error: true);
            return;
        }
        if (_runs.ContainsKey(card)) return;
        var plan = card.Plan;
        var repo = _repo;
        var run = new ChangeRun(repo, GitAgent.Folder(repo, plan.Branch));
        _runs[card] = run;
        // Git AI's model (Settings → Models) when one is picked, else the widget builder's agent.
        var (route, provider, model) = AgentTask.Target(_host.Settings.JobModel(Crew.Core.Ai.AiJob.Git)?.Id ?? _host.Settings.WidgetBuilder);
        card.Running(model ?? provider ?? route);
        var agent = new AgentTask(tasks);
        string? taskId = null;
        var made = false;
        try
        {
            run.Start = await _git.AddWorktreeAsync(repo, run.Folder, plan.Branch, plan.From, run.Stop.Token);
            made = true;
            Log.Write($"git: Claude works on {plan.Branch} in {run.Folder}");
            taskId = await tasks.RunTaskAsync(new RelayTaskRequest(GitAgent.TaskPrompt(Name(repo), plan, card.Request), run.Folder, route, provider, model), CancellationToken.None);
            var result = await agent.WaitAsync(taskId, 0, step => App.RunOnUi(() => card.Step(step)), run.Stop.Token);
            if (result.State != "done") throw new RelayTaskException(result.Error ?? "the agent stopped (" + result.State + ")");
            var files = await _git.WorktreeChangesAsync(run.Folder, run.Start, CancellationToken.None);
            card.Finished(result.Answer?.Trim(), files);
            if (repo == _repo) await RefreshAsync(); // its branch shows in the list
            return;
        }
        catch (Exception) when (run.Stop.IsCancellationRequested)
        {
            if (taskId is not null) await agent.StopAsync(taskId);
            card.Failed("", stopped: true);
        }
        catch (Exception ex)
        {
            Log.Error("git change", ex);
            card.Failed(First(ex.Message), stopped: false);
        }
        // Stopped or failed: nothing is kept (the worktree and its branch go), so Run can start again.
        _runs.Remove(card);
        if (made)
        {
            try { await _git.DiscardWorktreeAsync(repo, run.Folder, plan.Branch, CancellationToken.None); }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write($"git: couldn't remove {run.Folder}: {First(ex.Message)}"); }
        }
    }

    /// <summary>Commit: everything the agent changed, with the message; the worktree goes, the branch keeps the commit.</summary>
    private async Task CommitChangeAsync(GitChangeCard card, string message)
    {
        if (!_runs.TryGetValue(card, out var run)) return;
        card.Busy(true);
        try
        {
            await _git.CommitWorktreeAsync(run.Repo, run.Folder, message, CancellationToken.None);
            _runs.Remove(card);
            card.Ended(committed: true);
            var branch = card.Plan.Branch;
            Toast(_root, $"Committed on {branch}", action: ("Show", () => { if (_repo == run.Repo) SelectBranch(branch); }));
            if (run.Repo == _repo) await RefreshAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("git change commit", ex);
            Toast(_root, "Couldn't commit: " + First(ex.Message), error: true);
        }
        finally { card.Busy(false); }
    }

    /// <summary>Discard: the worktree and its branch go, with everything the agent changed.</summary>
    private async Task DiscardChangeAsync(GitChangeCard card)
    {
        if (!_runs.TryGetValue(card, out var run)) return;
        if (!await ConfirmAsync(_root.XamlRoot, $"Discard {card.Plan.Branch}?", "Claude's changes and its branch are deleted.", "Discard", "Cancel")) return;
        card.Busy(true);
        try
        {
            await _git.DiscardWorktreeAsync(run.Repo, run.Folder, card.Plan.Branch, CancellationToken.None);
            _runs.Remove(card);
            card.Ended(committed: false);
            if (run.Repo == _repo) await RefreshAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("git change discard", ex);
            Toast(_root, "Couldn't discard: " + First(ex.Message), error: true);
        }
        finally { card.Busy(false); }
    }

    /// <summary>A file the agent changed, in the middle's diff view (Ask Claude steps back beside it).</summary>
    private async Task ShowChangeFileAsync(GitChangeCard card, CommitFile f)
    {
        if (!_runs.TryGetValue(card, out var run)) return;
        if (_aiWide) WidenAssistant(false);
        _files.Pick(null);
        _openFile = null;
        try
        {
            var rows = GitDiffService.Rows(await _git.WorktreeFileDiffAsync(run.Folder, run.Start, f.Path, f.OldPath, CancellationToken.None));
            if (rows.Count == 0) { ShowDiffNote("No text changes (a binary file?)."); return; }
            var (oldText, newText) = GitDiffService.Sides(rows);
            _diffNote.Visibility = Visibility.Collapsed;
            _diff.Root.Visibility = Visibility.Visible;
            var files = card.Changed;
            bool Changed(string path) => files.Any(x => x.Path == path);
            // Not committed yet: the right side is the worktree's files as they are.
            _diff.Place = left => Task.FromResult<CodePlace?>(left ? new CodePlace(run.Folder, run.Start, card.Plan.From, Changed) : new CodePlace(run.Folder, "", card.Plan.Branch, Changed));
            _openInDiff = path => files.FirstOrDefault(x => x.Path == path) is { } other ? ShowChangeFileAsync(card, other) : Task.CompletedTask;
            _diff.Show(f.Path, card.Plan.From, card.Plan.Branch, oldText, newText, false, []);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("git change diff", ex);
            ShowDiffNote("Couldn't read the diff: " + First(ex.Message));
        }
    }

    /// <summary>The picked commit's diff for the assistant, file by file, until it's over <paramref name="max"/> characters.</summary>
    private async Task<string> CommitDiffAsync(string repo, LogCommit c, IReadOnlyList<CommitFile> files, int max)
    {
        var text = new System.Text.StringBuilder();
        foreach (var f in files)
        {
            if (text.Length > max) break;
            try
            {
                var unified = await new ProcessGitRunner().RunAsync(repo, ["diff-tree", "-p", "-M", "--root", "-m", "--first-parent", "--unified=3", "--no-commit-id", c.Hash, "--", f.Path], CancellationToken.None);
                text.AppendLine(unified);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { text.AppendLine($"({f.Path}: {First(ex.Message)})"); }
        }
        return text.ToString();
    }

    /// <summary>The repo's suggestions as buttons, kept by their text; a click runs it.</summary>
    private void ShowSuggestions()
    {
        var list = GitAssist.Suggestions(State(), MainBranch(), DateTimeOffset.Now);
        var texts = list.Select(s => s.Text).ToHashSet();
        foreach (var gone in _suggestionButtons.Keys.Where(k => !texts.Contains(k)).ToList())
        {
            _suggestions.Children.Remove(_suggestionButtons[gone]);
            _suggestionButtons.Remove(gone);
        }
        for (var i = 0; i < list.Count; i++)
        {
            var s = list[i];
            if (!_suggestionButtons.TryGetValue(s.Text, out var button))
            {
                button = CrewButton(ClaudeIcon(), s.Text, text: true);
                button.HorizontalAlignment = HorizontalAlignment.Left;
                // A suggestion reads as a sentence, not a button label in capitals.
                if (button.Content is StackPanel { Children: [_, TextBlock label] }) { label.Text = s.Text; label.CharacterSpacing = 0; label.FontWeight = FontWeights.Normal; }
                button.Click += async (_, _) => await RunSuggestionAsync(s);
                _suggestionButtons[s.Text] = button;
            }
            if (_suggestions.Children.IndexOf(button) != i)
            {
                _suggestions.Children.Remove(button);
                _suggestions.Children.Insert(i, button);
            }
        }
        ((FrameworkElement)_suggestions.Tag).Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task RunSuggestionAsync(GitSuggestion s)
    {
        switch (s.Kind)
        {
            case GitSuggestionKind.Pull: await PullAsync(); break;
            case GitSuggestionKind.PullAll: await PullAllAsync(); break;
            case GitSuggestionKind.Push: await PushAsync(); break;
            case GitSuggestionKind.CreatePr: CreatePr(_createPr.Visibility == Visibility.Visible ? _createPr : _root, _current); break;
            case GitSuggestionKind.Stashes: _tabs.Select(1); ShowLeft(); break;
            case GitSuggestionKind.Ask: Ask(s.Text); break;
        }
    }
}
