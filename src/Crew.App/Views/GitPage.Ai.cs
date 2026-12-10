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
    private readonly AgentConversation _chat = new("Ask about this repo (why a pull was skipped, what a commit does), or ask for a change: Claude makes it and commits it on this branch, for you to review.");
    private readonly AgentBar _ask = new("Ask, or ask for a change…");

    /// <summary>Auto or Read only, in the ask box (kept between runs). A model without an auto mode has Read only alone.</summary>
    private readonly SearchPicker _mode = new("", "") { NoSearch = true };

    /// <summary>A change card's turn in the conversation (its text is the card's id).</summary>
    private const string ChangeRole = "change";
    private readonly Dictionary<string, GitChangeCard> _cards = [];

    /// <summary>A change under way, or made and waiting to get onto its branch: the worktree it's in, and how to stop it.</summary>
    private sealed class ChangeRun(string folder, string? provider)
    {
        public string Folder { get; } = folder;
        public string? Provider { get; } = provider;
        public CancellationTokenSource Stop { get; } = new();

        /// <summary>The commit the worktree started at: what changed is counted from here.</summary>
        public string Start { get; set; } = "HEAD";

        /// <summary>What the agent said at the end, and whether its change is committed in the worktree.</summary>
        public GitReport Report { get; set; } = new("", null);
        public bool Committed { get; set; }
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
        _ask.AddTool((FrameworkElement)_mode.Root);
        _mode.Changed += tag => { _host.SaveGitAskReadOnly(tag == ReadOnlyTag); ShowMode(); };
        ShowMode();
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
    private void ShowAskWhere()
    {
        ShowMode(); // Settings may have another model now
        _askWhere.Text = _repo.Length == 0 ? "" : (_selBranch ?? _current) is { Length: > 0 } b ? $"{Name(_repo)} · {b}" : Name(_repo);
    }

    private const string AutoTag = "auto", ReadOnlyTag = "read";

    private void ShowMode()
    {
        var model = GitAssist.Model(_host.Settings);
        var can = GitAssist.ModeFor(model, readOnly: false) == "auto";
        static Func<IconElement> Glyph(string glyph) => () => new FontIcon { Glyph = glyph, FontSize = 13 };
        var readOnly = new SearchPicker.Choice(ReadOnlyTag, "Read only", Sub: can ? "Answers questions, changes nothing" : $"{model.Provider ?? "Relay's default route"} has no Auto", Icon: Glyph("\uE890"));
        var auto = GitAssist.Auto(_host.Settings);
        _mode.Set(can ? [new(AutoTag, "Auto", Sub: "Edits the code and commits on this branch", Icon: Glyph("\uE945")), readOnly] : [readOnly], auto ? AutoTag : ReadOnlyTag);
        _ask.Input.PlaceholderText = auto ? "Ask, or ask for a change…" : "Ask about this repo…";
    }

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
        var history = _turns.Select(t => (Mine: t.Role == ChatTurn.User, Text: t.Role == ChangeRole ? _cards.GetValueOrDefault(t.Text)?.Note ?? "" : t.Text)).Where(t => t.Text.Length > 0).ToList();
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
            var (answer, by, error) = await Task.Run(() => GitAssist.AskAsync(_host.Relay, state, history, question, _host.Settings, CancellationToken.None, _host.Health, repo, p => Crew.Core.Ai.RelayAgents.ReadOnlyRunsGit(p)));
            if (repo != _repo) // another repo's conversation is on screen now
            {
                if (answer?.Plan is not null) Toast(_root, $"Not started: you left {Name(repo)}. Ask again there.", error: true);
                return;
            }
            _turns.Add(answer is not null ? new ChatTurn(ChatTurn.Claude, answer.Text, DateTimeOffset.Now, By: by) : new ChatTurn(ChatTurn.Claude, "", DateTimeOffset.Now, Error: error ?? "No answer."));
            if (answer?.Plan is { } plan)
            {
                var card = NewCard(repo, plan, question);
                _turns.Add(new ChatTurn(ChangeRole, card.Id, DateTimeOffset.Now));
                _ = RunChangeAsync(card); // Auto: it starts at once
            }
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

    // ---- Changes: Claude works in a worktree of its own, and the result is a commit on the branch -------------------

    /// <summary>A change Claude is about to make: its card, kept by id for the conversation; its buttons run here.</summary>
    private GitChangeCard NewCard(string repo, GitPlan plan, string request)
    {
        var card = new GitChangeCard(repo, plan, request);
        card.Stop += () => { if (_runs.TryGetValue(card, out var run)) run.Stop.Cancel(); };
        card.Review += () => _ = ReviewAsync(card);
        card.Undo += () => _ = UndoChangeAsync(card);
        // Made but not on the branch yet: only that step again. Else the whole change.
        card.Retry += () => _ = _runs.TryGetValue(card, out var run) ? LandChangeAsync(card, run) : RunChangeAsync(card);
        card.Discard += () => _ = DiscardChangeAsync(card);
        return _cards[card.Id] = card;
    }

    /// <summary>
    /// Makes the change: a worktree of the branch on screen, an agent task (Relay, in Auto) in it with its steps on the
    /// card as they happen, then <see cref="LandChangeAsync"/>. A stop or a failure throws the worktree away.
    /// </summary>
    private async Task RunChangeAsync(GitChangeCard card)
    {
        if (_runs.ContainsKey(card)) return;
        if (_host.RelayTasks is not { } tasks)
        {
            card.Failed("Relay isn't set up for agent tasks: Settings → AI analysis.", stopped: false);
            return;
        }
        var (repo, plan) = (card.Repo, card.Plan);
        var model = GitAssist.Model(_host.Settings);
        var run = _runs[card] = new ChangeRun(GitAgent.Folder(repo, plan.Branch), model.Provider);
        card.Working(model.Model ?? model.Provider);
        var agent = new AgentTask(tasks);
        string? taskId = null;
        var made = false;
        try
        {
            run.Start = await _git.AddWorktreeAsync(repo, run.Folder, plan.Branch, plan.From, run.Stop.Token);
            made = true;
            Log.Write($"git: Claude works on {plan.From} in {run.Folder}");
            taskId = await tasks.RunTaskAsync(new RelayTaskRequest(GitAgent.TaskPrompt(Name(repo), plan, card.Request), run.Folder, null, model.Provider, model.Model, "auto"), CancellationToken.None);
            var result = await agent.WaitAsync(taskId, 0, step => App.RunOnUi(() => card.Step(step)), run.Stop.Token);
            if (result.State != "done") throw new RelayTaskException(result.Error ?? "the agent stopped (" + result.State + ")");
            run.Report = GitAgent.Report(result.Answer);
            if ((await _git.WorktreeChangesAsync(run.Folder, run.Start, CancellationToken.None)).Count > 0)
            {
                await LandChangeAsync(card, run);
                return;
            }
            card.NoChange();
            SayOn(card, run.Report.Text);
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
        // Nothing to keep: the worktree and its branch go, so Try again can start over.
        _runs.Remove(card);
        if (made) await DropWorktreeAsync(card, run);
    }

    /// <summary>
    /// The finished change as one commit on its branch. When it can't get there (uncommitted changes in the same file, a
    /// clash with newer commits, a commit hook) the worktree stays, and the card says why with Try again.
    /// </summary>
    private async Task LandChangeAsync(GitChangeCard card, ChangeRun run)
    {
        var (repo, plan) = (card.Repo, card.Plan);
        card.Committing();
        try
        {
            if (!run.Committed) await _git.CommitWorktreeAsync(run.Folder, run.Start, plan.Message, GitAgent.Trailer(run.Provider), CancellationToken.None);
            run.Committed = true;
            var hash = await _git.LandAsync(repo, run.Folder, plan.From, CancellationToken.None);
            var commit = (await _git.LogAsync(repo, [hash], 1, CancellationToken.None))[0];
            card.Committed(commit, await _git.FilesAsync(repo, hash, CancellationToken.None), run.Report.Tests);
            Log.Write($"git: Claude committed {commit.Short} on {plan.From}");
            SayOn(card, run.Report.Text);
            if (repo != _repo) Toast(_root, $"{Name(repo)}: Claude committed \"{commit.Subject}\" on {plan.From}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("git change commit", ex);
            card.Blocked(First(ex.Message));
            // Its card is gone with that repo's conversation: say where the change is.
            if (repo != _repo) Toast(_root, $"{Name(repo)}: Claude's change is on {plan.Branch}, not on {plan.From}. {First(ex.Message)}", error: true);
            return;
        }
        _runs.Remove(card);
        await DropWorktreeAsync(card, run);
        if (repo == _repo) await RefreshAsync();
    }

    private async Task DropWorktreeAsync(GitChangeCard card, ChangeRun run)
    {
        try { await _git.DiscardWorktreeAsync(card.Repo, run.Folder, card.Plan.Branch, CancellationToken.None); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write($"git: couldn't remove {run.Folder}: {First(ex.Message)}"); }
    }

    /// <summary>What the agent said at the end, in place of what Claude said it would do (the turn over the card).</summary>
    private void SayOn(GitChangeCard card, string text)
    {
        var at = _turns.FindIndex(t => t.Role == ChangeRole && t.Text == card.Id);
        if (text.Length == 0 || at < 1 || _turns[at - 1].Role != ChatTurn.Claude) return;
        _turns[at - 1] = _turns[at - 1] with { Text = text };
        _chat.Show(_turns, thinking: _asking);
    }

    /// <summary>Review: the commit in its branch's graph, with its first file's diff open (Ask Claude steps back beside it).</summary>
    private async Task ReviewAsync(GitChangeCard card)
    {
        if (card.Commit is not { } c || card.Repo != _repo) return;
        if (_aiWide) WidenAssistant(false);
        _selBranch = card.Plan.From;
        _selCommit = c;
        _picked.Clear();
        MarkSelectedBranch();
        ShowAskWhere();
        await ShowBranchAsync(keepCommit: true);
        if (_selBranch != card.Plan.From) return; // another branch was picked meanwhile
        if (_selCommit?.Hash != c.Hash) await SelectCommitAsync(c); // further back than the graph goes
        if (_openFile is null && _selCommit?.Hash == c.Hash && _commitFiles.Count > 0) await ShowFileAsync(c, _commitFiles[0]);
    }

    /// <summary>Undo: a new commit takes this one back.</summary>
    private async Task UndoChangeAsync(GitChangeCard card)
    {
        if (card.Commit is not { } c || card.Repo != _repo) return;
        card.Busy(true);
        try
        {
            await RunAsync("", async ct =>
            {
                await _git.UndoAsync(card.Repo, card.Plan.From, c, ct);
                card.Undone();
            }, $"Undoing {c.Short} \"{c.Subject}\" clashes with later commits. Which lines, and how do I take it back?");
        }
        finally { card.Busy(false); }
    }

    /// <summary>Discard: a change that couldn't get onto its branch goes, with its worktree.</summary>
    private async Task DiscardChangeAsync(GitChangeCard card)
    {
        if (!_runs.TryGetValue(card, out var run)) return;
        if (!await ConfirmAsync(_root.XamlRoot, "Discard this change?", $"What Claude did for \"{card.Plan.Message}\" is deleted.", "Discard", "Cancel")) return;
        _runs.Remove(card);
        card.Discarded();
        await DropWorktreeAsync(card, run);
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
