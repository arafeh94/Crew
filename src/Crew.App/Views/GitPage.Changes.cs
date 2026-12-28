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
/// Ask Claude's changes and agents: a change runs in a worktree of its own and lands as one commit on the branch
/// (<see cref="GitChangeCard"/>); an agent Claude starts is a thread of its own under the one that started it, with its
/// task and its change, and when it ends it reports back there.
/// </summary>
internal sealed partial class GitPage
{
    /// <summary>A thread's turns of Crew's own: a change's card (its text is the card's id), an agent it started (the agent's
    /// thread id), what an agent reported back (by: its title), and an agent's task (by: the thread that gave it).</summary>
    private const string ChangeRole = "change", AgentRole = "agent", ReportRole = "report", TaskRole = "task";

    private readonly Dictionary<string, GitChangeCard> _cards = [];

    /// <summary>Which thread each card is in (repo, thread id).</summary>
    private readonly Dictionary<string, (string Repo, string Id)> _cardThread = [];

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
        /// <summary>The Relay task that works on it, and since when.</summary>
        public string? Task { get; set; }
        public DateTimeOffset Since { get; } = DateTimeOffset.Now;
        public bool Committed { get; set; }
    }

    private readonly Dictionary<GitChangeCard, ChangeRun> _runs = [];

    /// <summary>Agents that reported back already (a change undone later ends its card again).</summary>
    private readonly HashSet<string> _reported = [];

    // ---- Turns of Crew's own in the conversation ---------------------------------------------------------------------

    /// <summary>The element of a turn that isn't words: a change's card, an agent's card, a report, a task.</summary>
    private FrameworkElement? OwnTurn(string repo, string threadId, ChatTurn turn) => turn.Role switch
    {
        ChangeRole when GitCompare.MemberOf(turn.Plan) is { } member => CompareTurn(repo, threadId, turn, member),
        ChangeRole => _cards.TryGetValue(turn.Text, out var card) ? card.Root : RestoredCard(repo, threadId, turn)?.Root ?? EndedChange(turn),
        AgentRole => AgentCard(repo, turn.Text),
        ReportRole => ReportCard(turn),
        TaskRole => TaskCard(turn),
        FailedRole => FailedTestsCard(repo, threadId, turn),
        TodoRole => TodoCard(repo, threadId, turn),
        ResolveRole => ResolveCard(repo, threadId, turn),
        RunRole => RunCard(repo, turn),
        TouchedRole => TouchedCard(turn),
        _ => null,
    };

    /// <summary>Cards being built again from a saved turn: their end isn't news, so the thread isn't touched.</summary>
    private readonly HashSet<string> _restoring = [];

    /// <summary>
    /// A commit Claude made before Crew restarted: its card again, with Review and Undo (or as undone), once the commit is
    /// read from the repo. Null for a change that didn't become a commit.
    /// </summary>
    private GitChangeCard? RestoredCard(string repo, string threadId, ChatTurn turn)
    {
        if (turn.Plan is not [var message, _, var from, { Length: > 0 } hash, var outcome and ("committed" or "undone"), ..]) return null;
        var card = NewCard(repo, threadId, new GitPlan("", from, [], message), "", turn.Text);
        _ = ShowRestoredAsync(card, hash, outcome == "undone");
        return card;
    }

    private async Task ShowRestoredAsync(GitChangeCard card, string hash, bool undone)
    {
        _restoring.Add(card.Id);
        try
        {
            var commits = await _git.LogAsync(card.Repo, [hash], 1, CancellationToken.None);
            var files = await _git.FilesAsync(card.Repo, hash, CancellationToken.None);
            card.Committed(commits[0], files, null);
            if (undone) card.Undone();
            else _ = CountHunksAsync(card, hash);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Write($"git: commit {hash[..Math.Min(8, hash.Length)]} of a saved change isn't there: {First(ex.Message)}");
            card.Gone($"Commit {hash[..Math.Min(8, hash.Length)]} isn't in the repo any more.");
        }
        finally { _restoring.Remove(card.Id); }
    }

    /// <summary>A change from before Crew was restarted: its card is gone, so what became of it, as a line.</summary>
    private static FrameworkElement EndedChange(ChatTurn turn)
    {
        var p = P;
        var (message, note) = turn.Plan is [var m, var n, ..] ? (m, n.Trim('(', ')', '.')) : ("A change", "");
        return new Border
        {
            Background = Theme.B(p.Card2),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 10),
            Child = new StackPanel
            {
                Spacing = 3,
                Children =
                {
                    new TextBlock { Text = message, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = note.Length > 0 ? note : "Stopped: Crew was closed while it ran.", FontSize = 12, Foreground = Theme.B(p.Text2), TextWrapping = TextWrapping.Wrap },
                },
            },
        };
    }

    /// <summary>What an agent reported back, in the thread that started it.</summary>
    private static FrameworkElement ReportCard(ChatTurn turn)
    {
        var p = P;
        return new Border
        {
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 12),
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 6,
                        Children =
                        {
                            new FontIcon { Glyph = "\uE99A", FontSize = 12, Foreground = Theme.B(p.Text3) },
                            new TextBlock { Text = $"{turn.By} · reported back", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis },
                        },
                    },
                    RichText.Render(turn.Text, [], [], whole: true),
                },
            },
        };
    }

    /// <summary>An agent's task, at the top of its thread: what Claude asked of it, and from which thread.</summary>
    private static FrameworkElement TaskCard(ChatTurn turn)
    {
        var p = P;
        return new Border
        {
            Background = Theme.B(p.Card2),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 12),
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 8,
                        Children =
                        {
                            ClaudeMark(13),
                            new TextBlock { Text = "Task from Claude", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text2) },
                            new TextBlock { Text = "in " + turn.By, FontSize = 12, Foreground = Theme.B(p.Text3), TextTrimming = TextTrimming.CharacterEllipsis },
                        },
                    },
                    new TextBlock { Text = turn.Text, FontSize = 13.5, LineHeight = 20, Foreground = Theme.B(p.Text1), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
                },
            },
        };
    }

    // An agent's card in the thread that started it: kept by the agent's thread id, changed in place as it goes.
    private readonly Dictionary<string, (Border Root, Action<GitThread> Show)> _agentCards = [];

    private FrameworkElement AgentCard(string repo, string id)
    {
        var key = repo + "|" + id;
        if (_agentCards.TryGetValue(key, out var kept)) return kept.Root;
        var p = P;
        var title = new TextBlock { FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis };
        var sub = new TextBlock { FontSize = 12, Foreground = Theme.B(p.Text3), TextTrimming = TextTrimming.CharacterEllipsis };
        var ring = new ProgressRing { Width = 13, Height = 13, IsActive = true, VerticalAlignment = VerticalAlignment.Center };
        var mark = new FontIcon { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        var state = new TextBlock { FontSize = 12, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center };
        var row = new Grid { ColumnSpacing = 10 };
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        var words = new StackPanel { Spacing = 2, Children = { title, sub } };
        var end = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { ring, mark, state } };
        var chevron = new FontIcon { Glyph = "\uE76C", FontSize = 11, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
        var icon = new FontIcon { Glyph = "\uE99A", FontSize = 14, Foreground = Theme.B(p.AccentText), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        Grid.SetColumn(words, 1);
        Grid.SetColumn(end, 2);
        Grid.SetColumn(chevron, 3);
        row.Children.Add(icon);
        row.Children.Add(words);
        row.Children.Add(end);
        row.Children.Add(chevron);
        var card = Pressable(new Border
        {
            Background = Theme.B(p.Card),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 10),
            Child = row,
        }, () => { if (repo == ChatRepo) OpenThread(id); });
        void Show(GitThread t)
        {
            title.Text = t.Title;
            sub.Text = "Agent · " + (t.Status ?? "");
            var working = t.IsWorking;
            ring.Visibility = working ? Visibility.Visible : Visibility.Collapsed;
            mark.Visibility = working ? Visibility.Collapsed : Visibility.Visible;
            var (glyph, color, word) = t.State switch
            {
                GitThreadState.Working => ("", p.Text2, "Working"),
                GitThreadState.Failed => ("\uE783", p.CriticalText, "Didn't finish"),
                GitThreadState.Stopped => ("\uE71A", p.Text3, "Stopped"),
                _ => ("\uE73E", p.Success, "Done"),
            };
            mark.Glyph = glyph;
            mark.Foreground = Theme.B(color);
            state.Text = word;
        }
        _agentCards[key] = (card, Show);
        if (Thread(repo, id) is { } thread) Show(thread);
        else Show(GitThread.New("", DateTimeOffset.Now, title: "An agent") with { Status = "gone" });
        return card;
    }

    // ---- Agents ----------------------------------------------------------------------------------------------------

    /// <summary>An agent Claude started: its thread (its task at the top), then its change, at once.</summary>
    private void StartAgent(string repo, string parentId, GitThread child, GitAgentTask agent, string request, ModelRef? model = null)
    {
        var parent = Thread(repo, parentId);
        var card = NewCard(repo, child.Id, agent.Plan, $"{agent.Task}\n\n(Claude handed you this from the developer's request: {request.Trim()})");
        if (model is not null) _cardModel[card.Id] = model; // asked from the phone with a model of its own
        child = child with
        {
            Title = agent.Title,
            State = GitThreadState.Working,
            Status = "Starting",
            Turns =
            [
                new ChatTurn(TaskRole, agent.Task, DateTimeOffset.Now, By: parent?.Title ?? "a thread"),
                new ChatTurn(ChangeRole, card.Id, DateTimeOffset.Now, Plan: [agent.Plan.Message, ""]),
            ],
        };
        _host.GitThreads.Put(repo, child);
        if (repo == ChatRepo) ThreadChanged(child);
        Log.Write($"git: Claude started an agent \"{agent.Title}\" on {agent.Plan.From}");
        _ = RunChangeAsync(card);
    }

    /// <summary>An agent's change ended: it reports back in the thread that started it (once), and that thread settles.</summary>
    private void ReportBack(string repo, GitThread child, GitChangeCard card)
    {
        if (child.ParentId is not { } parentId || !_reported.Add(card.Id)) return;
        var said = _runs.TryGetValue(card, out var run) && run.Report.Text.Length > 0 ? run.Report.Text : (card.Note ?? "").Trim('(', ')');
        Change(repo, parentId, t => t with { Turns = [.. t.Turns, new ChatTurn(ReportRole, said, DateTimeOffset.Now, By: child.Title)] });
        Settle(repo, parentId);
    }

    // ---- Changes: Claude works in a worktree of its own, and the result is a commit on the branch -------------------

    /// <summary>A change Claude is about to make: its card, kept by id for the conversation; its buttons run here.</summary>
    private GitChangeCard NewCard(string repo, string threadId, GitPlan plan, string request, string? id = null)
    {
        var card = new GitChangeCard(repo, plan, request, id);
        card.Review += () => _ = ReviewAsync(card);
        card.Undo += () => _ = UndoChangeAsync(card);
        card.BackTo += () => _ = BackToAsync(card);
        // Made but not on the branch yet: only that step again (a compare's: held again until Pick). Else the whole change.
        card.Retry += () => _ = !_runs.TryGetValue(card, out var run) ? RunChangeAsync(card)
            : _cardMember.ContainsKey(card.Id) && card.ReadyHash is null ? HoldAsync(card, run)
            : LandChangeAsync(card, run);
        card.Pick += () => _ = PickAsync(card);
        card.Diff += () => DiffOf(card);
        card.Discard += () => _ = DiscardChangeAsync(card);
        card.Activity += (label, detail) =>
        {
            var since = _activity.TryGetValue(threadId, out var was) ? was.Since : DateTimeOffset.Now;
            _activity[threadId] = (label, detail, since, card.By);
            AgentsMoved();
            if (repo == ChatRepo && threadId == _threadId) ShowWorking();
            // The list says what it's on, without saving each step.
            if (repo == ChatRepo && Thread(threadId) is { } t) ThreadChanged(t with { Status = detail.Length > 0 ? $"{label} {detail}" : label });
        };
        card.Ended += () => ChangeEnded(repo, threadId, card);
        _cardThread[card.Id] = (repo, threadId);
        return _cards[card.Id] = card;
    }

    /// <summary>A change ended (or was undone, discarded): its turn keeps what became of it, and its thread says so.</summary>
    private void ChangeEnded(string repo, string threadId, GitChangeCard card)
    {
        ShowCheckpoints(repo, threadId);
        AgentsMoved();
        if (_restoring.Contains(card.Id)) return;
        var member = _cardMember.GetValueOrDefault(card.Id);
        // A compare's card waits for Pick; the others still working keep the thread working.
        var comparing = member is not null && _cardMember.Any(x => x.Value.Group == member.Group && x.Key != card.Id && _cards.TryGetValue(x.Key, out var c) && c.IsWorking);
        var (state, status) = card.Outcome switch
        {
            "ready" => comparing ? (GitThreadState.Working, "Comparing") : (GitThreadState.Waiting, "Pick one change"),
            "notpicked" => (GitThreadState.Done, (string?)null),
            "committed" => (GitThreadState.Done, $"Committed {card.Commit?.Short}"),
            "nochange" => (GitThreadState.Done, "No changes"),
            "undone" => (GitThreadState.Done, "Undone"),
            "discarded" => (GitThreadState.Done, "Discarded"),
            "stopped" => (GitThreadState.Stopped, "Stopped"),
            "blocked" => (GitThreadState.Failed, "Not committed"),
            _ => (GitThreadState.Failed, "Didn't finish"),
        };
        var thread = Change(repo, threadId, t => t with
        {
            Turns = [.. t.Turns.Select(x => x.Role == ChangeRole && x.Text == card.Id
                ? x with { Plan = GitCompare.PlanOf(card.Plan.Message, card.Note ?? "", card.Plan.From, card.Commit?.Hash ?? card.ReadyHash ?? "", card.Outcome ?? "", member) } : x)],
            // Not picked: the picked one's end says where the thread is.
            State = status is null ? t.State : state,
            Status = status ?? t.Status,
        });
        if (thread is not null) ReportBack(repo, thread, card);
        TodoChangeEnded(repo, threadId, card);
        Settle(repo, threadId);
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
        var model = _cardModel.GetValueOrDefault(card.Id) ?? GitAssist.Model(_host.Settings); // a compare's own model
        if (GitAssist.ModeFor(model, readOnly: false) != "auto")
        {
            card.Failed($"{GitCompare.Label(model)} has no Auto, so it can't make changes.", stopped: false);
            return;
        }
        var run = _runs[card] = new ChangeRun(GitAgent.Folder(repo, plan.Branch), model.Provider);
        if (_cardThread.TryGetValue(card.Id, out var at)) Change(at.Repo, at.Id, t => t with { State = GitThreadState.Working, Status = "Working" });
        card.Working(model.Model ?? model.Provider);
        var agent = new AgentTask(tasks);
        string? taskId = null;
        var made = false;
        try
        {
            run.Start = await _git.AddWorktreeAsync(repo, run.Folder, plan.Branch, plan.From, run.Stop.Token);
            made = true;
            Log.Write($"git: Claude works on {plan.From} in {run.Folder}");
            taskId = await tasks.RunTaskAsync(new RelayTaskRequest(GitAgent.TaskPrompt(Name(repo), plan, card.Request, Crew.Core.Handlers.FileSkills.List(FileHandlerHost.Installed)), run.Folder, null, model.Provider, model.Model, "auto") { OwnTools = true }, CancellationToken.None);
            run.Task = taskId;
            AgentsMoved();
            var result = await agent.WaitAsync(taskId, 0, step => App.RunOnUi(() => card.Step(step)), run.Stop.Token);
            if (result.State != "done") throw new RelayTaskException(result.Error ?? "the agent stopped (" + result.State + ")");
            run.Report = GitAgent.Report(result.Answer);
            if ((await _git.WorktreeChangesAsync(run.Folder, run.Start, CancellationToken.None)).Count > 0)
            {
                if (_cardMember.ContainsKey(card.Id)) await HoldAsync(card, run); // a compare's: it waits for Pick
                else await LandChangeAsync(card, run);
                return;
            }
            SayOn(card, run.Report.Text);
            card.NoChange();
        }
        catch (Exception) when (run.Stop.IsCancellationRequested)
        {
            if (taskId is not null) await agent.StopAsync(taskId);
            if (_unpicked.Remove(card.Id)) card.NotPicked(); // another model's change was picked meanwhile
            else card.Failed("", stopped: true);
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
            SayOn(card, run.Report.Text);
            var files = await _git.FilesAsync(repo, hash, CancellationToken.None);
            card.Committed(commit, files, run.Report.Tests);
            _ = CountHunksAsync(card, hash);
            Log.Write($"git: Claude committed {commit.Short} on {plan.From}");
            // The files it made open in Files, when they're in the folder (its branch is the one checked out).
            if (repo == _repo && files.Where(f => f.Status.StartsWith('A')).Take(GitAgent.MaxOpen).Select(f => new CodeRef(f.Path, 0, 0)).ToList() is { Count: > 0 } made
                && made.Any(m => File.Exists(FullOf(m.Path))))
                OpenAll(repo, made.Where(m => File.Exists(FullOf(m.Path))).ToList());
            if (repo != _repo) Toast(_root, $"{Name(repo)}: Claude committed \"{commit.Subject}\" on {plan.From}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("git change commit", ex);
            card.Blocked(First(ex.Message));
            if (repo != _repo) Toast(_root, $"{Name(repo)}: Claude's change is on {plan.Branch}, not on {plan.From}. {First(ex.Message)}", error: true);
            return;
        }
        _runs.Remove(card);
        await DropWorktreeAsync(card, run);
        if (repo == _repo) await RefreshAsync();
    }

    /// <summary>The card says how many hunks its commit has (Review keeps or drops each); a count that fails is left out.</summary>
    private async Task CountHunksAsync(GitChangeCard card, string hash)
    {
        try { card.Hunks(await Task.Run(() => _git.HunkCountAsync(card.Repo, hash, CancellationToken.None))); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write($"git: couldn't count the hunks of {hash[..Math.Min(8, hash.Length)]}: {First(ex.Message)}"); }
    }

    private async Task DropWorktreeAsync(GitChangeCard card, ChangeRun run)
    {
        try { await _git.DiscardWorktreeAsync(card.Repo, run.Folder, card.Plan.Branch, CancellationToken.None); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write($"git: couldn't remove {run.Folder}: {First(ex.Message)}"); }
    }

    /// <summary>What the agent said at the end, in place of what Claude said it would do (the turn over the card).</summary>
    private void SayOn(GitChangeCard card, string text)
    {
        if (text.Length == 0 || !_cardThread.TryGetValue(card.Id, out var at)) return;
        Change(at.Repo, at.Id, t =>
        {
            var i = t.Turns.ToList().FindIndex(x => x.Role == ChangeRole && x.Text == card.Id);
            // An agent's thread has no answer over its card: what it said goes after it.
            if (i < 1 || t.Turns[i - 1].Role != ChatTurn.Claude)
                return t with { Turns = [.. t.Turns, new ChatTurn(ChatTurn.Claude, text, DateTimeOffset.Now, By: card.By)] };
            var turns = t.Turns.ToList();
            turns[i - 1] = turns[i - 1] with { Text = text };
            return t with { Turns = turns };
        });
    }

    /// <summary>Review: the commit in its branch's graph, with its first file's diff open (Ask Claude steps back beside it).</summary>
    private async Task ReviewAsync(GitChangeCard card)
    {
        if (card.Commit is not { } c || !await OnRepoAsync(card.Repo)) return;
        if (_aiWide) WidenAssistant(false);
        CloseAll();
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
        if (card.Commit is not { } c || !await OnRepoAsync(card.Repo)) return;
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

    /// <summary>Discard: a change that couldn't get onto its branch goes, with its worktree (the card asked first, in its row).</summary>
    private async Task DiscardChangeAsync(GitChangeCard card)
    {
        if (!_runs.TryGetValue(card, out var run)) return;
        _runs.Remove(card);
        card.Discarded();
        await DropWorktreeAsync(card, run);
    }
}
