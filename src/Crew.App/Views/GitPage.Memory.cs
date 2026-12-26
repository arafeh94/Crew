using Crew.Core.Git;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>
/// The Git tab's memory: each repo looked at keeps its rows, graphs and what was read, while Crew runs. Coming back
/// to a repo shows all of it at once; the read that follows changes only what moved (a row's counts, a new commit).
/// </summary>
internal sealed partial class GitPage
{
    private sealed class RepoMemory
    {
        public required Dictionary<string, BranchRow> BranchRows { get; init; }
        public required Dictionary<string, Border> StashRows { get; init; }
        public required Dictionary<string, GraphView> Graphs { get; init; }
        public required LinkedList<string> GraphOrder { get; init; }
        public required HashSet<string> Picked { get; init; }
        public required IReadOnlyList<LocalBranch> Branches { get; init; }
        public required IReadOnlyList<LocalBranch> BranchesRead { get; init; }
        public required IReadOnlyList<RemoteBranch> Remotes { get; init; }
        public required IReadOnlyList<StashEntry> Stashes { get; init; }
        public required string Current { get; init; }
        public required bool Dirty { get; init; }
        public required string? DefaultBranch { get; init; }
        public required IReadOnlyList<string> Recent { get; init; }
        public required string? SelBranch { get; set; }
        public required LogCommit? SelCommit { get; init; }
    }

    private readonly Dictionary<string, RepoMemory> _memory = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Puts the repo on screen away (its rows leave the lists, nothing is thrown out).</summary>
    private void Remember()
    {
        if (_repo.Length == 0) return;
        foreach (var r in _branchRows.Values) Unplace(r.Root);
        if (_pinBoxPanel is { } pins) pins.Visibility = Visibility.Collapsed; // no empty dashed box while the next repo's branches load
        _stashList.Children.Clear();
        _memory[_repo] = new RepoMemory
        {
            BranchRows = _branchRows, StashRows = _stashRows, Graphs = _graphs, GraphOrder = _graphOrder, Picked = _picked,
            Branches = _branches, BranchesRead = _branchesRead, Remotes = _remotes, Stashes = _stashes, Current = _current,
            Dirty = _dirty, DefaultBranch = _defaultBranch, Recent = _recent, SelBranch = _selBranch, SelCommit = _selCommit,
        };
    }

    /// <summary>Takes the repo's memory back; a repo not seen yet starts empty. True when it was remembered.</summary>
    private bool Recall(string repo)
    {
        if (!_memory.Remove(repo, out var m))
        {
            (_branchRows, _stashRows, _graphs, _graphOrder, _picked) = ([], [], [], new(), []);
            (_branches, _branchesRead, _remotes, _stashes, _current, _dirty, _defaultBranch, _recent) = ([], [], [], [], "", false, null, []);
            (_selBranch, _selCommit) = (null, null);
            return false;
        }
        (_branchRows, _stashRows, _graphs, _graphOrder, _picked) = (m.BranchRows, m.StashRows, m.Graphs, m.GraphOrder, m.Picked);
        (_branches, _branchesRead, _remotes, _stashes, _current, _dirty, _defaultBranch, _recent) =
            (m.Branches, m.BranchesRead, m.Remotes, m.Stashes, m.Current, m.Dirty, m.DefaultBranch, m.Recent);
        (_selBranch, _selCommit) = (m.SelBranch, m.SelCommit);
        // Another branch was checked out meanwhile (a linked project's switch, a terminal): what's shown, and what Ask
        // Claude works on, goes with it, unless another branch was picked here.
        if (QuickSwitch.HeadBranch(repo) is { } head && head != _current && _branchesRead.Any(b => b.Name == head))
        {
            if (_selBranch is null || _selBranch == _current) (_selBranch, _selCommit) = (head, null);
            SetCurrent(head);
        }
        return true;
    }

    /// <summary>The checked-out branch, and its mark in the lists read before.</summary>
    private void SetCurrent(string name)
    {
        _current = name;
        _branchesRead = _branchesRead
            .Select(b => b.Current == (b.Name == name) ? b : b with { Current = b.Name == name })
            .OrderByDescending(b => b.Current) // as git lists them: the checked-out one first
            .ToList();
        _branches = BranchPins.Order(_branchesRead, BranchPins.Of(_host.Settings, _repo));
    }

    /// <summary>
    /// Git has just checked <paramref name="name"/> out: the page says so at once from what it has (the two rows that
    /// changed, the top bar, the branch's kept graph); the read after the switch changes whatever else moved.
    /// </summary>
    private void ShowCheckedOut(string name)
    {
        _selBranch = name;
        if (_branchesRead.Any(b => b.Name == name))
        {
            SetCurrent(name);
            ShowBranches();
        }
        if (_switching) ShowSwitching(null); // also shows the top bar
        else ShowTop();
        _picked.Clear();
        MarkSelectedBranch();
        ShowAskWhere();
        _ = ShowBranchAsync(keepCommit: true);
    }
}
