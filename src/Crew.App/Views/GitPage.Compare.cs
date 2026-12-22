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
/// Compare (spec 3): the request on two or three models at once, picked from the list beside Send (remembered per repo,
/// each with how often it was picked here). In Auto the thread's model plans the change once, then each model makes it
/// in a worktree of its own; their cards sit side by side and nothing lands until Pick, which lands that one and throws
/// the others away. Read only, each model answers. One Stop stops them all.
/// </summary>
internal sealed partial class GitPage
{
    /// <summary>The list of models for Compare: several ticks, and Compare at its foot.</summary>
    private readonly SearchPicker _comparePicker = new("", "Search models")
    {
        Multiple = true,
        MaxPicks = GitCompare.Most,
        GroupFilters = true,
        MoreCloses = true,
        MoreGlyph = "\uE8A9",
        Placeholder = "Models",
    };

    private Dictionary<string, ModelRef> _compareRefs = [];

    /// <summary>A compare's cards: each card's model and place in its compare (by card id).</summary>
    private readonly Dictionary<string, ModelRef> _cardModel = [];
    private readonly Dictionary<string, GitCompare.Member> _cardMember = [];

    /// <summary>Cards stopped because another model's change was picked: they end as not picked, not as stopped.</summary>
    private readonly HashSet<string> _unpicked = [];

    /// <summary>Each compare's row of cards, built once (by group id) and kept with the conversation.</summary>
    private readonly Dictionary<string, (Grid Root, string FirstCard)> _compareRows = [];

    private void WireCompare()
    {
        _ask.Compare += at => _ = OpenCompareAsync(at);
        _comparePicker.PickedChanged += picked =>
        {
            if (_repo.Length > 0) _host.GitCompare.SetModels(_repo, picked);
            ShowCompareFoot();
        };
    }

    /// <summary>The list of models, with this repo's last ones ticked; a model locked by a limit (or with no Auto, in Auto) can't be ticked.</summary>
    private async Task OpenCompareAsync(FrameworkElement at)
    {
        var s = _host.Settings;
        var repo = _repo;
        var auto = GitAssist.Auto(s);
        var models = (await BuilderAgents.ModelsAsync()).Where(m => !m.IsAuto).ToList();
        _compareRefs = models.ToDictionary(m => new ModelRef(m.Provider, m.Model).Id, m => new ModelRef(m.Provider, m.Model));
        var now = DateTimeOffset.UtcNow;
        var choices = new List<SearchPicker.Choice> { new("", "Just one model") };
        foreach (var m in models)
        {
            var model = new ModelRef(m.Provider, m.Model);
            string? why = null;
            if (_host.Health is { } health && !health.IsAvailable(model, now, out var reason)) why = reason?.Contains("limit", StringComparison.OrdinalIgnoreCase) == true ? "limit" : "off";
            else if (auto && GitAssist.ModeFor(model, readOnly: false) != "auto") why = "no Auto";
            var shown = BuilderAgents.Model(m, s);
            choices.Add(shown with { Note = why ?? _host.GitCompare.Note(repo, model.Id), Off = why is not null });
        }
        _comparePicker.Set(choices, "");
        _comparePicker.SetPicked(_host.GitCompare.Models(repo));
        ShowCompareFoot();
        _comparePicker.OpenAt(at);
    }

    /// <summary>The foot of the list: Compare with how many models (and, in Auto, worktrees) it runs.</summary>
    private void ShowCompareFoot()
    {
        var n = _comparePicker.Picked.Count;
        var auto = GitAssist.Auto(_host.Settings);
        var what = n < GitCompare.Least ? $"Compare: tick {GitCompare.Least} or {GitCompare.Most}"
            : auto ? $"Compare · {n} models · {n} worktrees" : $"Compare · {n} models";
        _comparePicker.More = (what, StartCompare);
    }

    /// <summary>Compare's click: the box's request on each model ticked.</summary>
    private void StartCompare()
    {
        var picked = _comparePicker.Picked.Select(id => _compareRefs.GetValueOrDefault(id) ?? GitCompare.ModelOf(id)).ToList();
        if (picked.Count < GitCompare.Least) { Toast(_root, $"Tick {GitCompare.Least} or {GitCompare.Most} models to compare."); return; }
        if (!_ask.HasRequest) { Toast(_root, "Type the request first."); return; }
        if (RunCrewCommand(_ask.Input.Text)) return;
        _host.GitCompare.Ran(_repo, picked.Select(m => m.Id));
        Ask(_ask.Request(), fromBox: true, compare: picked);
    }

    /// <summary>
    /// Auto's compare: the plan made once, then a card a model, each on its own branch, run side by side. Their turns
    /// carry the compare's group, so the row comes back together after a restart.
    /// </summary>
    private List<ChatTurn> CompareCards(string repo, string id, GitPlan plan, string request, IReadOnlyList<ModelRef> models)
    {
        var group = Guid.NewGuid().ToString("N")[..10];
        var taken = _branches.Select(b => b.Name).ToHashSet();
        var turns = new List<ChatTurn>();
        foreach (var m in models)
        {
            var branch = GitCompare.BranchFor(plan.Branch, m, taken);
            taken.Add(branch);
            var card = NewCard(repo, id, plan with { Branch = branch }, request);
            var member = new GitCompare.Member(group, m.Id, branch);
            (_cardModel[card.Id], _cardMember[card.Id]) = (m, member);
            card.ForModel(GitCompare.Label(m));
            turns.Add(new ChatTurn(ChangeRole, card.Id, DateTimeOffset.Now, Plan: GitCompare.PlanOf(plan.Message, "", plan.From, "", "", member)));
        }
        return turns;
    }

    /// <summary>
    /// A compare's turn: the first one shows the whole row (its cards side by side, one under another when the column is
    /// narrow); the others show nothing, their card is in it.
    /// </summary>
    private FrameworkElement CompareTurn(string repo, string threadId, ChatTurn turn, GitCompare.Member member)
    {
        if (_compareRows.TryGetValue(member.Group, out var row))
            return row.FirstCard == turn.Text ? row.Root : new Border { Visibility = Visibility.Collapsed };
        var members = Thread(repo, threadId)?.Turns.Where(t => t.Role == ChangeRole && GitCompare.MemberOf(t.Plan)?.Group == member.Group).ToList() ?? [turn];
        var cards = members.Select(t => CompareCardOf(repo, threadId, t)).ToList();
        var p = P;
        var grid = new Grid { ColumnSpacing = 10, RowSpacing = 10 };
        var head = new TextBlock
        {
            Text = $"Compare \u00B7 {members.Count} models",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 60,
            Foreground = Theme.B(p.Text3),
        };
        var root = new Grid { RowSpacing = 6 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(grid, 1);
        root.Children.Add(head);
        root.Children.Add(grid);
        foreach (var c in cards) grid.Children.Add(c);
        var columns = -1;
        void Arrange(double width)
        {
            // Side by side while each gets 240 px; else one under another.
            var n = width >= cards.Count * 240 ? cards.Count : 1;
            if (n == columns) return;
            columns = n;
            grid.ColumnDefinitions.Clear();
            grid.RowDefinitions.Clear();
            for (var i = 0; i < n; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (var i = 0; i < (cards.Count + n - 1) / n; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var i = 0; i < cards.Count; i++)
            {
                Grid.SetColumn(cards[i], i % n);
                Grid.SetRow(cards[i], i / n);
            }
        }
        root.SizeChanged += (_, e) => Arrange(e.NewSize.Width);
        Arrange(0);
        _compareRows[member.Group] = (root, members[0].Text);
        return members[0].Text == turn.Text ? root : new Border { Visibility = Visibility.Collapsed };
    }

    /// <summary>A compare's card for its turn: the live one, one built again after a restart, or what became of it as a line.</summary>
    private FrameworkElement CompareCardOf(string repo, string threadId, ChatTurn turn)
    {
        if (_cards.TryGetValue(turn.Text, out var live)) return live.Root;
        var card = RestoredCard(repo, threadId, turn) ?? RestoredReady(repo, threadId, turn);
        if (card is null) return EndedChange(turn);
        if (GitCompare.MemberOf(turn.Plan) is { } member)
        {
            var model = GitCompare.ModelOf(member.Model);
            (_cardModel[card.Id], _cardMember[card.Id]) = (model, member);
            card.ForModel(GitCompare.Label(model));
        }
        return card.Root;
    }

    /// <summary>
    /// A compare's change that was waiting to be picked when Crew closed: Pick and Diff again, while its worktree is
    /// still there. Null when it isn't (its turn shows as a line).
    /// </summary>
    private GitChangeCard? RestoredReady(string repo, string threadId, ChatTurn turn)
    {
        if (turn.Plan is not [var message, _, var from, { Length: > 0 } hash, "ready", ..] || GitCompare.MemberOf(turn.Plan) is not { } member) return null;
        var folder = GitAgent.Folder(repo, member.Branch);
        if (!Directory.Exists(folder)) return null;
        var model = GitCompare.ModelOf(member.Model);
        var card = NewCard(repo, threadId, new GitPlan(member.Branch, from, [], message), "", turn.Text);
        _runs[card] = new ChangeRun(folder, model.Provider) { Committed = true };
        _ = ShowReadyAsync(card, hash);
        return card;
    }

    private async Task ShowReadyAsync(GitChangeCard card, string hash)
    {
        _restoring.Add(card.Id);
        try { card.Ready(hash, await _git.FilesAsync(card.Repo, hash, CancellationToken.None)); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Write($"git: a compare's change {hash[..Math.Min(8, hash.Length)]} isn't readable: {First(ex.Message)}");
            card.Gone("Its worktree's commit isn't readable any more.");
        }
        finally { _restoring.Remove(card.Id); }
    }

    /// <summary>
    /// The change, made in its worktree, committed there and held: in a compare nothing lands until Pick. The card shows
    /// how big it is; the worktree stays.
    /// </summary>
    private async Task HoldAsync(GitChangeCard card, ChangeRun run)
    {
        card.Committing();
        try
        {
            var hash = await _git.CommitWorktreeAsync(run.Folder, run.Start, card.Plan.Message, GitAgent.Trailer(run.Provider), CancellationToken.None);
            run.Committed = true;
            SayOn(card, run.Report.Text);
            card.Ready(hash, await _git.FilesAsync(card.Repo, hash, CancellationToken.None));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("git compare hold", ex);
            card.Blocked(First(ex.Message));
        }
    }

    /// <summary>Pick: this model's change lands as the usual change; the others in its compare go, with their worktrees.</summary>
    private async Task PickAsync(GitChangeCard card)
    {
        if (!_runs.TryGetValue(card, out var run) || !_cardMember.TryGetValue(card.Id, out var member)) return;
        card.Busy(true);
        await LandChangeAsync(card, run);
        card.Busy(false);
        if (card.Outcome != "committed") return; // couldn't land: the others stay, to pick one of them instead
        _host.GitCompare.Picked(card.Repo, member.Model);
        foreach (var (otherId, m) in _cardMember.Where(x => x.Value.Group == member.Group && x.Key != card.Id).ToList())
        {
            if (!_cards.TryGetValue(otherId, out var other)) continue;
            if (_runs.TryGetValue(other, out var otherRun))
            {
                if (other.IsWorking)
                {
                    _unpicked.Add(otherId); // still at it: stopped, and its run throws its worktree away
                    otherRun.Stop.Cancel();
                    continue;
                }
                _runs.Remove(other);
                other.NotPicked();
                await DropWorktreeAsync(other, otherRun);
            }
        }
    }

    /// <summary>Diff: what this model changed, against where its branch left, in the Diff view.</summary>
    private void DiffOf(GitChangeCard card)
    {
        if (!_cardMember.TryGetValue(card.Id, out var member)) return;
        App.OpenCompare(Name(card.Repo), member.Branch, card.Plan.From);
    }

    /// <summary>
    /// Read only's compare: the question to each model at once, each alone (no fallback), their answers added together,
    /// each under its model's name.
    /// </summary>
    private static async Task<List<ChatTurn>> CompareAnswersAsync(IReadOnlyList<ModelRef> models, Func<ModelRef, Task<(GitAnswer? Answer, string? By, string? Error)>> ask)
    {
        var answers = await Task.WhenAll(models.Select(m => Task.Run(() => ask(m))));
        var turns = new List<ChatTurn>();
        for (var i = 0; i < models.Count; i++)
        {
            var (answer, by, error) = answers[i];
            var name = by ?? GitCompare.Label(models[i]);
            turns.Add(answer is not null
                ? new ChatTurn(ChatTurn.Claude, answer.Text, DateTimeOffset.Now, By: name, ReadOnly: true)
                : new ChatTurn(ChatTurn.Claude, "", DateTimeOffset.Now, Error: $"{GitCompare.Label(models[i])}: {error ?? "no answer"}", By: name));
        }
        return turns;
    }
}
