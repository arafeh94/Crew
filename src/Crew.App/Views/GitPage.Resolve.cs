using Crew.App.Services;
using Crew.Core;
using Crew.Core.Ai;
using Crew.Core.Git;
using Crew.Core.Widgets;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Spec 6, merge conflicts with Claude: a merge, pull, cherry-pick or revert that conflicted starts again in a worktree
/// of its own (the checkout isn't touched), Claude resolves the conflicts there, and each conflict waits for a decision
/// in the diff (Accept · Ours · Theirs · Edit). Finish commits the decisions there and moves the branch to that commit;
/// Discard drops it all. The thread's card counts what's decided.
/// </summary>
internal sealed partial class GitPage
{
    private const string ResolveRole = "resolve";

    private sealed class ResolveFile(string path, MarkedFile marked, ConflictFile view)
    {
        public string Path => path;
        public MarkedFile Marked => marked;
        public ConflictFile View => view;
        public List<ConflictViews.Decide> Decide { get; set; } = [];
        public int Decided => Decide.Count(d => d.Choice is not null);
        public TextBlock? Count;
    }

    private sealed class ResolveRun
    {
        public required string Repo, Thread, Folder, Temp;
        public required ResolveOp Op;
        public ResolveSnapshot? Before;
        public string? Committed, TaskId;
        public List<ResolveFile> Files = [];
        public readonly CancellationTokenSource Stop = new();
        public bool Deciding, Busy;
        public string Line = "";
        // Its card's parts, changed in place.
        public TextBlock? Status;
        public StackPanel? Rows;
        public Button? Finish, AcceptAll, Discard;
        public int Total => Files.Sum(f => f.Decide.Count);
        public int Decided => Files.Sum(f => f.Decided);
    }

    private readonly Dictionary<string, ResolveRun> _resolves = []; // by thread id

    private static string ResolveKey(ResolveRun run, ResolveFile f) => $"resolve:{run.Thread}:{f.Path}";

    private static List<string> PlanOf(ResolveRun run, string state) =>
        [run.Op.Kind, run.Op.Branch, run.Op.Ref, run.Op.OfMerge ? "1" : "0", run.Folder, run.Temp, state];

    private void WireResolve() => _fileCode.ConflictDecided += (key, spot, choice, text) =>
    {
        foreach (var run in _resolves.Values)
            foreach (var f in run.Files)
                if (ResolveKey(run, f) == key && spot < f.Decide.Count)
                {
                    f.Decide[spot] = f.Decide[spot] with { Choice = choice, Text = choice == "edit" ? text : null };
                    PaintResolve(run);
                }
    };

    /// <summary>The conflict toast's Resolve: the operation again in a worktree, and Claude on its conflicts.</summary>
    private async Task ResolveAsync(ResolveOp op)
    {
        if (_host.RelayTasks is not { } tasks)
        {
            Toast(_root, "Relay isn't set up for agent tasks: Settings → AI analysis.", error: true);
            return;
        }
        var model = GitAssist.Model(_host.Settings);
        if (GitAssist.ModeFor(model, readOnly: false) != "auto")
        {
            Toast(_root, $"{GitCompare.Label(model)} has no Auto, so it can't resolve.", error: true);
            return;
        }
        var repo = _repo;
        var temp = "crew/resolve-" + DateTime.Now.ToString("MMdd-HHmmss");
        if (_aiFolded) FoldAssistant(false);
        ScopeChat(repo);
        NewThread();
        var run = _resolves[_threadId] = new ResolveRun { Repo = repo, Thread = _threadId, Folder = GitAgent.Folder(repo, temp), Temp = temp, Op = op };
        run.Line = "Starting it again in a worktree";
        Change(repo, run.Thread, t => t with
        {
            Title = op.Label,
            Branch = op.Branch,
            Turns = [new ChatTurn(ResolveRole, op.Label, DateTimeOffset.Now, Plan: PlanOf(run, "working"))],
            State = GitThreadState.Working,
            Status = "Resolving",
        });
        var made = false;
        try
        {
            var files = await _git.StartResolveAsync(repo, op, run.Folder, temp, CancellationToken.None);
            made = true;
            Log.Write($"git: resolving {op.Label} in {run.Folder}: {files.Count} file(s)");
            if (files.Count == 0)
            {
                // It went through this time (the branch moved since): the commit is made, it only lands.
                await _git.LandResolvedAsync(repo, run.Folder, op.Branch, CancellationToken.None);
                EndResolve(run, "done", GitThreadState.Done, "No conflicts this time: done");
                Toast(_root, $"{op.Label}: no conflicts this time, done");
                await DropResolveAsync(run);
                if (repo == _repo) await RefreshAsync();
                return;
            }
            foreach (var path in files)
            {
                var text = await File.ReadAllTextAsync(Path.Combine(run.Folder, path.Replace('/', Path.DirectorySeparatorChar)));
                var split = GitDiffService.SplitConflictsAt(text.Replace("\r\n", "\n"));
                var view = new ConflictFile(path, split.Spots.Count, split.Ours, split.Theirs) { At = split.Spots, Ancestor = split.Ancestor };
                run.Files.Add(new ResolveFile(path, LocalResolve.Parse(text), view));
            }
            if (run.Files.FirstOrDefault(f => f.Marked.Parts.Count == 0) is { } whole)
                throw new InvalidOperationException($"{whole.Path} conflicts as a whole file (deleted, renamed or binary): resolve it in a terminal.");
            run.Before = await _git.SnapshotAsync(run.Folder, CancellationToken.None);
            run.Stop.Token.ThrowIfCancellationRequested(); // discarded while it started
            SetResolveLine(run, $"Crew AI is resolving {files.Count} file{(files.Count == 1 ? "" : "s")}");
            run.TaskId = await tasks.RunTaskAsync(new RelayTaskRequest(LocalResolve.Prompt(op, files), run.Folder, null, model.Provider, model.Model, "auto"), CancellationToken.None);
            var result = await new AgentTask(tasks).WaitAsync(run.TaskId, 0,
                step => App.RunOnUi(() => SetResolveLine(run, step.Detail.Length > 0 ? $"{step.Title} · {step.Detail}" : step.Title)), run.Stop.Token);
            if (result.State != "done") throw new RelayTaskException(result.Error ?? "the agent stopped (" + result.State + ")");
            var whys = LocalResolve.Whys(result.Answer ?? "");
            foreach (var f in run.Files)
            {
                var full = Path.Combine(run.Folder, f.Path.Replace('/', Path.DirectorySeparatorChar));
                var claude = File.Exists(full) ? LocalResolve.ClaudeParts(f.Marked, await File.ReadAllTextAsync(full)) : f.Marked.Parts.Select(_ => (string?)null).ToList();
                f.Decide = [.. f.Marked.Parts.Select((p, i) => new ConflictViews.Decide(
                    claude[i], whys.GetValueOrDefault((f.Path, i + 1)), LocalResolve.Side(p.Ours), LocalResolve.Side(p.Theirs), null, null))];
            }
            run.Deciding = true;
            Change(repo, run.Thread, t => t with { State = GitThreadState.Waiting, Status = $"{run.Total} conflict{(run.Total == 1 ? "" : "s")} to decide" });
            SetPlanState(run, "deciding");
            FillResolveRows(run);
            PaintResolve(run);
            if (repo == _repo) OpenResolveFile(run, run.Files[0]);
            else Toast(_root, $"{Name(repo)}: Crew AI resolved {op.Label}, check each conflict");
        }
        catch (Exception) when (run.Stop.IsCancellationRequested)
        {
            if (made) await DropResolveAsync(run); // Discard may have come before the worktree was there
        }
        catch (Exception ex)
        {
            Log.Error("git resolve", ex);
            EndResolve(run, "failed", GitThreadState.Failed, First(ex.Message));
            Toast(_root, First(ex.Message), error: true);
            if (made) await DropResolveAsync(run);
        }
    }

    /// <summary>A conflicted file in a diff tab, with each conflict's decision bar under it.</summary>
    private void OpenResolveFile(ResolveRun run, ResolveFile f)
    {
        if (run.Repo != _repo) { Toast(_root, $"Open {Name(run.Repo)} to check its conflicts."); return; }
        OpenDiff(ResolveKey(run, f), f.Path, f.View.Name, (run.Op.Branch, run.Op.Incoming, f.View.Ours, f.View.Theirs),
            () => ConflictViews.Of(f.View, run.Op.Branch, run.Op.Branch, run.Op.Incoming, f.Decide));
    }

    /// <summary>Accept all: Claude's resolution for every conflict it resolved and that isn't decided yet.</summary>
    private void AcceptAllResolved(ResolveRun run)
    {
        foreach (var f in run.Files)
            for (var i = 0; i < f.Decide.Count; i++)
                if (f.Decide[i] is { Choice: null, Claude: not null } d) f.Decide[i] = d with { Choice = "claude" };
        PaintResolve(run);
        if (_activeTab is { Conflict: not null } t && t.Key.StartsWith($"resolve:{run.Thread}:", StringComparison.Ordinal)) _ = ShowTabAsync(t, null);
    }

    /// <summary>Finish: the decisions as the operation's commit in the worktree, then the branch moved to it.</summary>
    private async Task FinishResolveAsync(ResolveRun run)
    {
        if (run.Busy || !run.Deciding || run.Decided < run.Total || run.Before is null) return;
        run.Busy = true;
        PaintResolve(run);
        try
        {
            IReadOnlyList<string> strays = [];
            if (run.Committed is null)
            {
                var files = run.Files.Select(f => (f.Path, LocalResolve.Compose(f.Marked, [.. f.Decide.Select(d => d.Choice switch
                {
                    "claude" => d.Claude ?? "",
                    "ours" => d.Ours,
                    "theirs" => d.Theirs,
                    _ => d.Text ?? "",
                })]))).ToList();
                (run.Committed, strays) = await _git.FinishResolveAsync(run.Folder, run.Before, files, CancellationToken.None);
            }
            await _git.LandResolvedAsync(run.Repo, run.Folder, run.Op.Branch, CancellationToken.None);
            var left = strays.Count > 0 ? $"; Crew AI's other changes ({string.Join(", ", strays.Take(3))}{(strays.Count > 3 ? "…" : "")}) left out" : "";
            Log.Write($"git: resolved {run.Op.Label} as {run.Committed}{left}");
            Toast(_root, $"{run.Op.Label}: resolved and committed{left}");
            CloseResolveTabs(run);
            EndResolve(run, "done", GitThreadState.Done, "Resolved");
            await DropResolveAsync(run);
            if (run.Repo == _repo) await RefreshAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("git resolve finish", ex);
            Toast(_root, First(ex.Message), error: true);
            run.Busy = false;
            PaintResolve(run);
        }
    }

    /// <summary>Discard: Claude stops, and the worktree and its branch go. The branch on screen never changed.</summary>
    private async Task DiscardResolveAsync(ResolveRun run)
    {
        run.Stop.Cancel();
        if (run.TaskId is { } task && !run.Deciding && _host.RelayTasks is { } tasks) await new AgentTask(tasks).StopAsync(task); // before its folder goes
        CloseResolveTabs(run);
        EndResolve(run, "discarded", GitThreadState.Stopped, "Discarded");
        await DropResolveAsync(run);
    }

    private void CloseResolveTabs(ResolveRun run)
    {
        foreach (var t in _repoTabs.Values.SelectMany(r => r.Tabs).Where(t => t.Key.StartsWith($"resolve:{run.Thread}:", StringComparison.Ordinal)).ToList())
            _ = CloseTabAsync(t, ask: false);
    }

    private async Task DropResolveAsync(ResolveRun run)
    {
        try { await _git.DiscardWorktreeAsync(run.Repo, run.Folder, run.Temp, CancellationToken.None); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write($"git: couldn't remove {run.Folder}: {First(ex.Message)}"); }
    }

    private void EndResolve(ResolveRun run, string state, string threadState, string line)
    {
        _resolves.Remove(run.Thread);
        run.Deciding = false;
        run.Busy = false;
        Change(run.Repo, run.Thread, t => t with { State = threadState, Status = line });
        SetPlanState(run, state);
        SetResolveLine(run, line);
        PaintResolve(run);
    }

    private void SetPlanState(ResolveRun run, string state) =>
        Change(run.Repo, run.Thread, t => t with { Turns = [.. t.Turns.Select(x => x.Role == ResolveRole ? x with { Plan = PlanOf(run, state) } : x)] });

    private void SetResolveLine(ResolveRun run, string line)
    {
        run.Line = line;
        if (run.Status is { } s) s.Text = line;
    }

    // ---- The card ----------------------------------------------------------------------------------------------------

    /// <summary>The thread's card: what's resolving, a row per file with its count, and Discard · Accept all · Finish.</summary>
    private FrameworkElement ResolveCard(string repo, string threadId, ChatTurn turn)
    {
        var p = P;
        var plan = turn.Plan ?? [];
        var state = plan.Count > 6 ? plan[6] : "";
        var head = new TextBlock
        {
            Text = "RESOLVE \u00B7 " + turn.Text,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 60,
            Foreground = Theme.B(p.Text3),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var status = new TextBlock { FontSize = 12.5, Foreground = Theme.B(p.Text2), TextWrapping = TextWrapping.Wrap };
        var rows = new StackPanel { Spacing = 2 };
        var discard = CrewButton("\uE711", "Discard", text: true);
        var all = CrewButton(ClaudeIcon(), "Accept all");
        var finish = CrewButton("\uE73E", "Finish", primary: true);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { discard, all, finish } };
        var actions = new Border { Child = buttons };
        var card = new Border
        {
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 12),
            Child = new StackPanel { Spacing = 8, Children = { head, status, rows, actions } },
        };
        if (_resolves.TryGetValue(threadId, out var run))
        {
            (run.Status, run.Rows, run.Finish, run.AcceptAll, run.Discard) = (status, rows, finish, all, discard);
            status.Text = run.Line;
            all.Click += (_, _) => AcceptAllResolved(run);
            finish.Click += async (_, _) => await FinishResolveAsync(run);
            discard.Click += async (_, _) =>
            {
                if (await InlineConfirm.InPlaceAsync(actions, "Discard Crew AI's resolution?", "Discard")) await DiscardResolveAsync(run);
            };
            FillResolveRows(run);
            PaintResolve(run);
            return card;
        }
        // Not running here: it ended, or Crew closed while it was open (its worktree may still be there).
        all.Visibility = finish.Visibility = Visibility.Collapsed;
        var open = state is "working" or "deciding";
        discard.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        status.Text = state switch
        {
            "done" => "Resolved",
            "discarded" => "Discarded",
            "failed" => "Stopped on an error",
            _ => "Crew closed while this was open: discard it and resolve again.",
        };
        if (open && plan.Count > 6)
            discard.Click += async (_, _) =>
            {
                try { await _git.DiscardWorktreeAsync(repo, plan[4], plan[5], CancellationToken.None); }
                catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write($"git: couldn't remove {plan[4]}: {First(ex.Message)}"); }
                Change(repo, threadId, t => t with
                {
                    State = GitThreadState.Stopped,
                    Status = "Discarded",
                    Turns = [.. t.Turns.Select(x => x.Role == ResolveRole ? x with { Plan = [.. plan.Take(6), "discarded"] } : x)],
                });
                status.Text = "Discarded";
                discard.Visibility = Visibility.Collapsed;
            };
        return card;
    }

    /// <summary>A row per conflicted file (built once, when Claude is done): its name, its count, and it opens on a click.</summary>
    private void FillResolveRows(ResolveRun run)
    {
        if (run.Rows is not { } rows || !run.Deciding) return;
        rows.Children.Clear();
        var p = P;
        foreach (var f in run.Files)
        {
            var name = new TextBlock { FontSize = 12.5, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            name.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = f.View.Name, FontWeight = FontWeights.SemiBold });
            if (f.View.Folder.Length > 0) name.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "  " + f.View.Folder, Foreground = Theme.B(p.Text3) });
            f.Count = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(8, 5, 8, 5) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(f.Count, 1);
            row.Children.Add(name);
            row.Children.Add(f.Count);
            var file = f;
            var box = new Border { CornerRadius = new CornerRadius(6), Child = row };
            Pressable(box, () => OpenResolveFile(run, file));
            Hint(box, f.Path);
            rows.Children.Add(box);
        }
    }

    /// <summary>The counts, the line and the buttons, in place.</summary>
    private void PaintResolve(ResolveRun run)
    {
        var p = P;
        foreach (var f in run.Files)
            if (f.Count is { } c)
            {
                var done = f.Decided == f.Decide.Count;
                c.Text = done ? "Decided" : $"{f.Decided} of {f.Decide.Count}";
                c.Foreground = Theme.B(done ? p.Success : p.Text3);
                c.FontWeight = done ? FontWeights.SemiBold : FontWeights.Normal;
            }
        var live = _resolves.ContainsKey(run.Thread);
        if (run.Deciding && run.Status is { } s) s.Text = run.Line = $"{run.Decided} of {run.Total} decided";
        if (run.Finish is { } finish)
        {
            finish.Visibility = live && run.Deciding ? Visibility.Visible : Visibility.Collapsed;
            finish.IsEnabled = !run.Busy && run.Decided == run.Total;
        }
        if (run.AcceptAll is { } all)
            all.Visibility = live && run.Deciding && run.Files.Any(f => f.Decide.Any(d => d is { Choice: null, Claude: not null })) ? Visibility.Visible : Visibility.Collapsed;
        if (run.Discard is { } discard) discard.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
    }
}
