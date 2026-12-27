using Crew.App.Services;
using Crew.Core.Git;
using Crew.Core.Runs;
using Crew.Core.Widgets;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Asking from where you are (spec 4): the editor's selection (Ask Claude, Fix this, Write a test), a blamed line or a
/// commit of the log (Why this change?) and a failed run (Fix on its terminal's tab) go to Ask Claude's thread with that
/// exact context, as a chip in the box.
/// </summary>
internal sealed partial class GitPage
{
    /// <summary>What's attached to the box's next question (a selection), shown as a chip with ×.</summary>
    private AskFrom.Attached? _attached;

    /// <summary>A failed run's turn: its failed tests, each with Fix.</summary>
    private const string FailedRole = "failed";

    private void WireAskFrom()
    {
        _fileCode.AskSelection += s => SelectionAsked(s, TabOf(s.Path)?.Path ?? (s.File ? null : s.Path));
        _diff.AskSelection += s => SelectionAsked(s, s.Path);
        _fileCode.WhyLine += (key, hash, line) => { if (TabOf(key) is { } t) _ = WhyLineAsync(t, hash, line); };
    }

    /// <summary>The selection, attached: Ask Claude leaves the box to finish (never sends); Fix this and Write a test send at once.</summary>
    private void SelectionAsked(MonacoDiffView.SelectionAsk s, string? path)
    {
        if (_repo.Length == 0 || path is null) return;
        ChatToPage();
        var attached = AskFrom.Selection(path, s.From, s.To, s.Text, s.Language);
        if (s.Action == AskFrom.Ask)
        {
            if (_aiFolded) FoldAssistant(false);
            _attached = attached;
            ShowAskContext();
            _ask.Input.Focus(FocusState.Programmatic);
            return;
        }
        if (AskFrom.Request(s.Action) is { Length: > 0 } request) Ask(request, attach: attached);
    }

    /// <summary>The box's chip for what's attached (with ×), after the branch, commit and file ones.</summary>
    private AgentBar.ContextItem? AttachedChip() =>
        _attached is { } a ? new AgentBar.ContextItem("attached", "\uE8C8", a.Label, () => { _attached = null; ShowAskContext(); }) : null;

    /// <summary>Why this change? on a blamed line: its commit, its whole message and issue, and the line.</summary>
    private async Task WhyLineAsync(FileTab t, string hash, int line)
    {
        if (!_blames.TryGetValue(t.Key, out var blame) || !blame.Commits.TryGetValue(hash, out var c)) return;
        await WhyAsync(new LogCommit(c.Hash, [], c.Author, c.When, c.Summary), c.Path, line);
    }

    /// <summary>Why this change?: the commit with its whole message (and its issue, a key in it) to the thread.</summary>
    private async Task WhyAsync(LogCommit c, string? path = null, int line = 0)
    {
        var repo = _repo;
        string message;
        try { message = await Task.Run(() => _git.MessageAsync(repo, c.Hash, CancellationToken.None)); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Toast(_root, $"Couldn't read {c.Short}: {First(ex.Message)}", error: true);
            return;
        }
        if (repo != _repo) return;
        ChatToPage();
        Ask(AskFrom.WhyQuestion(c, path, line), readOnly: true, attach: AskFrom.Commit(c, message, path, line));
    }

    /// <summary>A commit of the log, right-clicked: Why this change?.</summary>
    private void CommitMenu(FrameworkElement row, Windows.Foundation.Point at, LogCommit c)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(MenuItem("Why this change?", "\uE8BD", () => _ = WhyAsync(c)));
        menu.ShowAt(row, at);
    }

    // ---- A failed run ---------------------------------------------------------------------------------------------

    /// <summary>
    /// A run Crew starts in a terminal (a run configuration, the tests): if it fails, its tab offers Fix. Fix sends the
    /// end of its output, what ran and the files its traces name; a test run naming several failed tests shows them in
    /// a new thread, each with Fix (and Fix all).
    /// </summary>
    private void OfferFix(string terminal, string repo, string title, string command)
    {
        if (Terminals.Find(terminal) is not { } session) return;
        session.Fix = () => _root.DispatcherQueue.TryEnqueue(() => FixRun(repo, title, command, session));
    }

    /// <summary>A linked project's other repository: it's shown first, then its thread takes the failure.</summary>
    private async Task FixInLinkAsync(string repo, string title, string command, TerminalSession session)
    {
        await OpenRepoLoggedAsync(repo);
        if (repo == _repo) FixRun(repo, title, command, session);
    }

    private void FixRun(string repo, string title, string command, TerminalSession session)
    {
        if (repo != _repo && _link?.Has(repo) == true)
        {
            _ = FixInLinkAsync(repo, title, command, session);
            return;
        }
        if (repo != _repo)
        {
            Toast(_root, $"Open {Name(repo)} in the Git tab to fix it there.", error: true);
            return;
        }
        App.ShowGit();
        ScopeChat(repo); // its files and trace are named from its folder
        var output = session.Tail(RunFailure.MostTail * 2);
        var tail = RunFailure.Tail(output);
        var refs = RunFailure.Refs(output, repo, rel => File.Exists(Path.Combine(repo, rel.Replace('/', '\\'))));
        var tests = RunFailure.FailedTests(output);
        if (tests.Count < 2)
        {
            var request = RunFailure.Request(title, command, session.ExitCode, tail, refs, tests);
            Ask(request.Split('\n')[0].Trim(), title: "Fix " + title, attach: new AskFrom.Attached("output", request));
            return;
        }
        // Several failed tests: each its own Fix, in a thread of their own.
        if (_aiFolded) FoldAssistant(false);
        NewThread();
        var id = _threadId;
        var plan = new List<string> { command, session.ExitCode?.ToString() ?? "", tail, string.Join("|", refs.Select(r => $"{r.Path}:{r.Line}")) };
        plan.AddRange(tests);
        Change(repo, id, t => t with
        {
            Title = "Fix " + title,
            Turns = [new ChatTurn(FailedRole, title, DateTimeOffset.Now, Plan: plan)],
            State = GitThreadState.Waiting,
            Status = $"{tests.Count} tests failed",
        });
    }

    /// <summary>A failed run's tests, each with Fix, and Fix all: built once with its turn.</summary>
    private FrameworkElement FailedTestsCard(string repo, string threadId, ChatTurn turn)
    {
        var p = P;
        if (turn.Plan is not { Count: > 4 } plan) return new Border { Visibility = Visibility.Collapsed };
        var (command, exit, tail, refsText) = (plan[0], plan[1], plan[2], plan[3]);
        var tests = plan.Skip(4).ToList();
        var refs = refsText.Split('|', StringSplitOptions.RemoveEmptyEntries)
            .Select(r => r.LastIndexOf(':') is var i and > 0 && int.TryParse(r[(i + 1)..], out var line) ? new StackRef(r[..i], line) : null)
            .OfType<StackRef>().ToList();
        int? code = int.TryParse(exit, out var c) ? c : null;
        void Fix(string? test) => Ask(test is null ? $"Fix the {tests.Count} failing tests." : $"Fix the test {test}.", followUp: true, into: threadId,
            attach: new AskFrom.Attached("output", RunFailure.Request(turn.Text, command, code, tail, refs, tests, test)));
        var rows = new StackPanel { Spacing = 2 };
        foreach (var name in tests)
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var mark = new FontIcon { Glyph = "\uEA39", FontSize = 12, Foreground = Theme.B(p.CriticalText), VerticalAlignment = VerticalAlignment.Center };
            var label = new TextBlock { Text = name, FontSize = 12.5, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            Hint(label, name);
            var fix = CrewButton(ClaudeIcon(), "Fix", text: true);
            var test = name;
            fix.Click += (_, _) => Fix(test);
            Grid.SetColumn(label, 1);
            Grid.SetColumn(fix, 2);
            row.Children.Add(mark);
            row.Children.Add(label);
            row.Children.Add(fix);
            rows.Children.Add(row);
        }
        var all = CrewButton(ClaudeIcon(), "Fix all", primary: true);
        all.Click += (_, _) => Fix(null);
        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock
        {
            Text = $"{turn.Text} \u00B7 {tests.Count} tests failed",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.B(p.Text1),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        Grid.SetColumn(all, 1);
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
}
