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
/// Review comments and failed CI (spec 5): the branch's pull request comes into Ask Claude's thread as a to-do list,
/// one row per open review comment, each with Fix (a change in Auto), Reply (drafted, edited, then posted by the user)
/// and Resolve; failed checks are a suggestion, Fix CI, that sends the failed job's log. Nothing is pushed here.
/// </summary>
internal sealed partial class GitPage
{
    private static readonly ProcessGitRunner GhRunner = new("gh");
    private static readonly PrComments PrNotes = new(GhRunner);

    /// <summary>A to-do list's turn: Text the pull request's number, Plan its rows (<see cref="PrTodo.Encode"/>).</summary>
    private const string TodoRole = "prtodo";

    /// <summary>The branch's pull request, read for the suggestions: its open comments and checks, and when.</summary>
    private sealed record BranchPr(string Repo, string Branch, int Number, IReadOnlyList<ReviewThread> Threads, IReadOnlyList<PrCheck> Checks, DateTimeOffset At);

    private BranchPr? _branchPr;
    private string? _branchPrLoading;

    /// <summary>Rows built once per (thread, review thread), changed in place: their mark and buttons.</summary>
    private readonly Dictionary<(string Thread, string Review), TodoView> _todoViews = [];

    private sealed record TodoView(TextBlock Mark, Border MarkBack, Button Fix, Button Reply, Button Resolve, FrameworkElement Root);

    /// <summary>Each to-do list's panel of rows (by thread id), to add rows read later.</summary>
    private readonly Dictionary<string, StackPanel> _todoLists = [];

    /// <summary>The open pull request from the branch on screen, from the open list (null: none, or not read yet).</summary>
    private PullRequest? BranchPrOf(string branch) =>
        _prsRepo != _repo || branch.Length == 0 ? null : _prLists.GetValueOrDefault("open")?.FirstOrDefault(x => x.Pr.Head == branch)?.Pr;

    /// <summary>What the suggestions show of the branch's pull request; a read is started when it's missing or old.</summary>
    private PrFeedback? PrFeedbackNow()
    {
        var branch = _current;
        if (BranchPrOf(branch) is not { } pr) return null;
        var known = _branchPr is { } b && b.Repo == _repo && b.Branch == branch && b.Number == pr.Number ? b : null;
        if ((known is null || DateTimeOffset.Now - known.At > TimeSpan.FromMinutes(2)) && _branchPrLoading != $"{_repo}|{pr.Number}") _ = ReadBranchPrAsync(_repo, branch, pr.Number);
        return known is null ? null : new PrFeedback(pr.Number, PrTodo.From(known.Threads).Count, [.. known.Checks.Where(c => c.Failed).Select(c => c.Label)]);
    }

    private async Task ReadBranchPrAsync(string repo, string branch, int number)
    {
        _branchPrLoading = $"{repo}|{number}";
        try
        {
            var (threads, checks) = await Task.Run(async () =>
            {
                var t = PrNotes.ThreadsAsync(repo, number, CancellationToken.None);
                var c = PrChecks.ChecksAsync(GhRunner, repo, number, CancellationToken.None);
                return (await t, await c);
            });
            _branchPr = new BranchPr(repo, branch, number, threads, checks, DateTimeOffset.Now);
            if (repo == _repo && _starters.Visibility == Visibility.Visible) ShowSuggestions();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // gh missing, signed out, or not GitHub: no suggestion, and not asked again for a while.
            _branchPr = new BranchPr(repo, branch, number, [], [], DateTimeOffset.Now);
            Log.Write($"git: #{number}'s comments and checks in {Name(repo)}: {First(ex.Message)}");
        }
        finally { _branchPrLoading = null; }
    }

    // ---- Address N comments ---------------------------------------------------------------------------------------

    /// <summary>Address N comments: a thread of its own with the list, one row per open review comment.</summary>
    private void OpenTodo()
    {
        if (_branchPr is not { } b || b.Repo != _repo) return;
        var rows = PrTodo.From(b.Threads);
        if (rows.Count == 0) { Toast(_root, $"#{b.Number} has no open comments now."); return; }
        if (_aiFolded) FoldAssistant(false);
        ScopeChat(_repo);
        NewThread();
        var (repo, id) = (_repo, _threadId);
        Change(repo, id, t => t with
        {
            Title = $"Review comments on #{b.Number}",
            Branch = b.Branch,
            PrNumber = b.Number,
            Turns = [new ChatTurn(TodoRole, b.Number.ToString(), DateTimeOffset.Now, Plan: [.. rows.Select(PrTodo.Encode)])],
            State = GitThreadState.Waiting,
            Status = $"{rows.Count} comment{(rows.Count == 1 ? "" : "s")} to address",
        });
    }

    private static IReadOnlyList<TodoRow> RowsOf(ChatTurn turn) => [.. (turn.Plan ?? []).Select(PrTodo.Decode).OfType<TodoRow>()];

    private (ChatTurn Turn, IReadOnlyList<TodoRow> Rows, int Number)? TodoOf(string repo, string id) =>
        Thread(repo, id)?.Turns.FirstOrDefault(t => t.Role == TodoRole) is { } turn && int.TryParse(turn.Text, out var n) ? (turn, RowsOf(turn), n) : null;

    /// <summary>Rows changed: saved in the thread's turn, and each changed row's mark and buttons in place.</summary>
    private void SetRows(string repo, string id, Func<TodoRow, TodoRow> change)
    {
        if (TodoOf(repo, id) is not { } todo) return;
        var rows = todo.Rows.Select(change).ToList();
        Change(repo, id, t => t with
        {
            Turns = [.. t.Turns.Select(x => x.Role == TodoRole ? x with { Plan = [.. rows.Select(PrTodo.Encode)] } : x)],
            Status = PrTodo.Waiting(rows) is var w and > 0 ? $"{w} comment{(w == 1 ? "" : "s")} to address" : "Comments addressed",
            State = t.IsWorking ? t.State : PrTodo.Waiting(rows) > 0 ? GitThreadState.Waiting : GitThreadState.Done,
        });
        foreach (var r in rows) if (_todoViews.TryGetValue((id, r.Thread), out var v)) PaintRow(v, r);
    }

    /// <summary>The list: a head (how many, Read again, Fix all) and the rows, built once.</summary>
    private FrameworkElement TodoCard(string repo, string threadId, ChatTurn turn)
    {
        var p = P;
        var number = int.TryParse(turn.Text, out var n) ? n : 0;
        var rows = new StackPanel { Spacing = 4 };
        _todoLists[threadId] = rows;
        foreach (var r in RowsOf(turn)) rows.Children.Add(TodoRowView(repo, threadId, number, r));
        var all = CrewButton(ClaudeIcon(), "Fix all", primary: true);
        all.Click += (_, _) => FixAll(repo, threadId);
        var again = IconButton("\uE72C", "Read again");
        again.Click += async (_, _) => await ReadTodoAgainAsync(repo, threadId);
        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock
        {
            Text = $"REVIEW COMMENTS \u00B7 #{number}",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 60,
            Foreground = Theme.B(p.Text3),
            VerticalAlignment = VerticalAlignment.Center,
        });
        Grid.SetColumn(again, 1);
        Grid.SetColumn(all, 2);
        head.Children.Add(again);
        head.Children.Add(all);
        return new Border
        {
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 12),
            Child = new StackPanel { Spacing = 8, Children = { head, rows } },
        };
    }

    /// <summary>One comment: where, who and what, its mark (open, fixing, fixed, replied, resolved) and its buttons.</summary>
    private FrameworkElement TodoRowView(string repo, string threadId, int number, TodoRow row)
    {
        var p = P;
        var where = new TextBlock { FontSize = 12, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis };
        where.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = row.Where, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1) });
        where.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = " \u00B7 " + row.Author });
        Hint(where, row.Path);
        var text = new TextBlock { Text = row.Text.Trim(), FontSize = 12.5, Foreground = Theme.B(p.Text1), TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis };
        var mark = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold };
        var markBack = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 1), Child = mark, VerticalAlignment = VerticalAlignment.Top };
        var fix = CrewButton(ClaudeIcon(), "Fix", text: true);
        var reply = CrewButton("\uE97A", "Reply", text: true);
        var resolve = CrewButton("\uE73E", "Resolve", text: true);
        fix.Click += (_, _) => FixComment(repo, threadId, number, row.Thread);
        reply.Click += (_, _) => ReplyTo(reply, repo, threadId, number, row.Thread);
        resolve.Click += async (_, _) => await ResolveAsync(repo, threadId, row.Thread);
        var top = new Grid { ColumnSpacing = 8 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(markBack, 1);
        top.Children.Add(where);
        top.Children.Add(markBack);
        var root = new Border
        {
            Background = Theme.B(p.Card2),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 6),
            Child = new StackPanel
            {
                Spacing = 4,
                Children = { top, text, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { fix, reply, resolve } } },
            },
        };
        var view = _todoViews[(threadId, row.Thread)] = new TodoView(mark, markBack, fix, reply, resolve, root);
        PaintRow(view, row);
        return root;
    }

    private static void PaintRow(TodoView v, TodoRow row)
    {
        var p = P;
        var color = row.State switch
        {
            TodoRow.Fixing => p.Accent,
            TodoRow.Fixed => p.Success,
            TodoRow.Replied => p.Info,
            TodoRow.Resolved => p.Text3,
            _ => p.Warning,
        };
        v.Mark.Text = row.State == TodoRow.Fixed && row.Commit is { } c ? $"fixed {c}" : row.State;
        v.Mark.Foreground = Theme.B(row.State == TodoRow.Resolved ? p.Text3 : color);
        v.MarkBack.Background = Theme.Soft(color);
        v.Fix.IsEnabled = row.State is TodoRow.Open;
        v.Reply.IsEnabled = row.State is not (TodoRow.Fixing or TodoRow.Resolved);
        v.Resolve.IsEnabled = row.State is not TodoRow.Resolved;
        v.Root.Opacity = row.State == TodoRow.Resolved ? 0.6 : 1;
    }

    /// <summary>Fix: a change in Auto with the comment as the request; the row is fixing until the change ends.</summary>
    private void FixComment(string repo, string threadId, int number, string review)
    {
        if (TodoOf(repo, threadId)?.Rows.FirstOrDefault(r => r.Thread == review) is not { } row || Busy(repo, threadId)) return;
        if (!ToAuto()) return;
        SetRows(repo, threadId, r => r.Thread == review ? r with { State = TodoRow.Fixing } : r);
        Ask(PrTodo.FixQuestion(row), followUp: true, into: threadId, attach: new AskFrom.Attached(row.Where, PrTodo.FixRequest(number, row)));
    }

    private void FixAll(string repo, string threadId)
    {
        if (TodoOf(repo, threadId) is not { } todo || Busy(repo, threadId)) return;
        var open = todo.Rows.Where(r => r.State == TodoRow.Open).ToList();
        if (open.Count == 0) { Toast(_root, "No open comments to fix."); return; }
        if (!ToAuto()) return;
        var ids = open.Select(r => r.Thread).ToHashSet();
        SetRows(repo, threadId, r => ids.Contains(r.Thread) ? r with { State = TodoRow.Fixing } : r);
        Ask($"Address the {open.Count} open comments on #{todo.Number}", followUp: true, into: threadId,
            attach: new AskFrom.Attached($"{open.Count} comments", PrTodo.FixAllRequest(todo.Number, open)));
    }

    /// <summary>A change in a to-do thread ended: its fixing rows are fixed (with its commit) or open again.</summary>
    private void TodoChangeEnded(string repo, string threadId, GitChangeCard card)
    {
        if (TodoOf(repo, threadId) is not { } todo || todo.Rows.All(r => r.State != TodoRow.Fixing)) return;
        if (card.Outcome == "committed" && card.Commit is { } commit)
            SetRows(repo, threadId, r => r.State == TodoRow.Fixing ? r with { State = TodoRow.Fixed, Commit = commit.Short } : r);
        else if (card.Outcome is not ("ready" or "notpicked"))
            SetRows(repo, threadId, r => r.State == TodoRow.Fixing ? r with { State = TodoRow.Open } : r);
    }

    /// <summary>The thread settled with rows still fixing and no change made (Claude answered instead): open again.</summary>
    private void TodoSettled(string repo, string threadId)
    {
        if (TodoOf(repo, threadId) is { } todo && todo.Rows.Any(r => r.State == TodoRow.Fixing))
            SetRows(repo, threadId, r => r.State == TodoRow.Fixing ? r with { State = TodoRow.Open } : r);
    }

    /// <summary>Read again: GitHub's threads now; rows keep their state, a resolved one is marked, a new one added.</summary>
    private async Task ReadTodoAgainAsync(string repo, string threadId)
    {
        if (TodoOf(repo, threadId) is not { } todo) return;
        try
        {
            var threads = await Task.Run(() => PrNotes.ThreadsAsync(repo, todo.Number, CancellationToken.None));
            var merged = PrTodo.Merge(todo.Rows, threads);
            var added = merged.Where(m => todo.Rows.All(r => r.Thread != m.Thread)).ToList();
            Change(repo, threadId, t => t with { Turns = [.. t.Turns.Select(x => x.Role == TodoRole ? x with { Plan = [.. merged.Select(PrTodo.Encode)] } : x)] });
            SetRows(repo, threadId, r => r);
            if (_todoLists.TryGetValue(threadId, out var list))
                foreach (var r in added) list.Children.Add(TodoRowView(repo, threadId, todo.Number, r));
            Toast(_root, added.Count > 0 ? $"{added.Count} new comment{(added.Count == 1 ? "" : "s")} on #{todo.Number}" : $"#{todo.Number}'s comments are up to date");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Toast(_root, $"Couldn't read #{todo.Number}'s comments: {First(ex.Message)}", error: true);
        }
    }

    /// <summary>Resolve: GitHub's Resolve conversation, the user's click.</summary>
    private async Task ResolveAsync(string repo, string threadId, string review)
    {
        try
        {
            await Task.Run(() => PrNotes.ResolveAsync(repo, review, CancellationToken.None));
            SetRows(repo, threadId, r => r.Thread == review ? r with { State = TodoRow.Resolved } : r);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Toast(_root, $"Couldn't resolve it: {First(ex.Message)}", error: true);
        }
    }

    /// <summary>Reply: "Done in 6f13b17." for a fixed comment, else Claude's draft; the user edits it, then posts it.</summary>
    private void ReplyTo(FrameworkElement at, string repo, string threadId, int number, string review)
    {
        if (TodoOf(repo, threadId)?.Rows.FirstOrDefault(r => r.Thread == review) is not { } row) return;
        var p = P;
        var box = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 120, PlaceholderText = "Reply" };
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
        var bones = SkeletonLines(3);
        bones.Margin = new Thickness(12, 12, 12, 0);
        bones.IsHitTestVisible = false;
        var post = CrewButton("\uE724", "Post", primary: true);
        var cancel = CrewButton("", "Cancel");
        var flyout = new Flyout
        {
            FlyoutPresenterStyle = BranchDropdown.Presenter(480, new Thickness(20, 16, 20, 16)),
            Content = new StackPanel
            {
                Width = 380,
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = $"Reply to {row.Author} on {row.Where}", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1) },
                    new Grid { Children = { box, bones } },
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { post, cancel } },
                },
            },
        };
        void Writing(bool on)
        {
            bones.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            box.Opacity = on ? 0 : 1;
            box.IsReadOnly = on;
            post.IsEnabled = !on;
        }
        cancel.Click += (_, _) => flyout.Hide();
        post.Click += async (_, _) =>
        {
            var text = box.Text.Trim();
            if (text.Length == 0) { Toast(_root, "Write the reply first."); return; }
            flyout.Hide();
            try
            {
                await Task.Run(() => PrNotes.ReplyAsync(repo, number, row.Comment, text, CancellationToken.None));
                SetRows(repo, threadId, r => r.Thread == review && r.State != TodoRow.Resolved ? r with { State = TodoRow.Replied } : r);
                Toast(_root, $"Replied to {row.Author}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Toast(_root, $"Couldn't post the reply: {First(ex.Message)}", error: true);
            }
        };
        if (row.State == TodoRow.Fixed && row.Commit is { } commit)
        {
            box.Text = PrTodo.Done(commit);
            Writing(false);
        }
        else
        {
            Writing(true);
            _ = DraftReplyAsync(repo, threadId, row, draft => { if (box.Text.Length == 0) box.Text = draft ?? ""; Writing(false); });
        }
        flyout.ShowAt(at);
    }

    private async Task DraftReplyAsync(string repo, string threadId, TodoRow row, Action<string?> done)
    {
        string? draft = null;
        try
        {
            var state = State();
            var (answer, _, error) = await Task.Run(() => GitAssist.AskAsync(_host.Relay, state, [], PrTodo.ReplyQuestion(row), _host.Settings,
                CancellationToken.None, _host.Health, repo, q => RelayAgents.ReadOnlyRunsGit(q), limit: RelayClient.CallTimeout)); // no Stop here
            if (answer is null) Toast(_root, $"Claude couldn't draft the reply: {error ?? "no answer"}", error: true);
            else draft = answer.Text.Trim();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Toast(_root, $"Claude couldn't draft the reply: {First(ex.Message)}", error: true);
        }
        done(draft);
    }

    // ---- Fix CI ---------------------------------------------------------------------------------------------------

    /// <summary>Fix CI: the failed checks' logs (the end of each, at most three) to the thread, in the box's mode.</summary>
    private async Task FixCiAsync()
    {
        if (_branchPr is not { } b || b.Repo != _repo) return;
        var failed = b.Checks.Where(c => c.Failed).Take(3).ToList();
        if (failed.Count == 0) return;
        var repo = _repo;
        var requests = new List<string>();
        foreach (var check in failed)
        {
            string? log = null;
            try { log = await Task.Run(() => PrChecks.FailedLogAsync(GhRunner, repo, check, CancellationToken.None)); }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write($"git: {check.Label}'s log on #{b.Number}: {First(ex.Message)}"); }
            requests.Add(PrChecks.Request(b.Number, check, log));
        }
        if (repo != _repo) return;
        ScopeChat(repo);
        var labels = string.Join(", ", failed.Select(c => c.Label));
        Ask($"Fix CI: {labels} failed on #{b.Number}", title: $"Fix CI on #{b.Number}", attach: new AskFrom.Attached("CI log", string.Join("\n\n", requests)));
    }
}
