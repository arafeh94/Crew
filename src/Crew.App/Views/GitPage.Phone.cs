using Crew.App.Services;
using Crew.Core.Ai;
using Crew.Core.Git;
using Crew.Core.Phone;
using Crew.Core.Projects;
using Crew.Core.Runs;
using Crew.Core.Settings;
using Crew.Core.Widgets;

namespace Crew.App.Views;

/// <summary>
/// What the phone asks of the Git tab: Ask Claude's threads and a project's run, through the same code as the page's own
/// buttons, whichever repository is on screen and also when the tab isn't open. UI thread only.
/// </summary>
internal sealed partial class GitPage
{
    /// <summary>A question from the phone: its repository (or linked project), and the settings with the model and mode it asks for.</summary>
    private sealed record AskAway(string Repo, LinkedProject? Link, CrewSettings Settings);

    /// <summary>
    /// Before the phone uses a repository's threads (once, whichever of it and the tab comes first): questions Relay went on
    /// with while Crew was closed are picked up, and other work that was left says it stopped.
    /// </summary>
    internal void ThreadsReady(string repo)
    {
        if (!_threadsChecked.Add(repo)) return;
        foreach (var t in _host.GitThreads.Interrupted(repo))
            Ask(t.Turns[^1].Text, into: t.Id, away: new(repo, Links().FirstOrDefault(l => l.Id == t.Link), _host.Settings), follow: t.Job);
    }

    /// <summary>Once after Crew starts: also the questions of repositories that aren't open are picked up, so each says when it's done.</summary>
    private async Task PickUpElsewhereAsync()
    {
        if (_pickedUp) return;
        _pickedUp = true;
        var repos = _host.Settings.GitRepos();
        var left = await Task.Run(() => repos.Where(r => _host.GitThreads.All(r).Any(t => t is { IsWorking: true, Job: not null })).ToList());
        foreach (var repo in left) ThreadsReady(repo);
    }

    private static bool _pickedUp;

    /// <summary>What Claude is told of repositories that aren't on screen: read now.</summary>
    private Task<GitState> AwayStateAsync(string repo, LinkedProject? link, string branch) => Task.Run(async () =>
    {
        var ct = CancellationToken.None;
        if (link is not null)
        {
            var parts = new List<LinkedPart>();
            foreach (var r in link.Repos) parts.Add(new(Name(r), r, await _git.CurrentAsync(r, ct), await _git.DirtyAsync(r, ct)));
            return new GitState(link.Name, parts[0].Branch, parts[0].Dirty, [], [], Linked: new LinkedChat(link.Name, parts), On: Name(repo));
        }
        var branches = await _git.BranchesAsync(repo, ct);
        return new GitState(Name(repo), await _git.CurrentAsync(repo, ct), await _git.DirtyAsync(repo, ct), branches, await _git.StashesAsync(repo, ct),
            SelectedBranch: branches.Any(b => b.Name == branch) ? branch : null);
    });

    /// <summary>
    /// Sends a message to Claude in a thread (or a new one of <paramref name="repo"/>), as the box does. Returns once it's
    /// asked; the answer comes in the thread.
    /// </summary>
    internal async Task<PhoneOutcome> PhoneAskAsync(string repo, string? threadId, string text, string? mode, ModelRef? model, string? linked = null)
    {
        ThreadsReady(repo);
        LinkedProject? link = null;
        if (threadId is not null)
        {
            if (Thread(repo, threadId) is not { } thread) return PhoneOutcome.Failed(PhoneNoThread);
            if (thread.IsAgent) return PhoneOutcome.Failed("This is an agent's thread. Write in the thread that started it.");
            if (PhoneWaits().ContainsKey(threadId)) return PhoneOutcome.Failed("Claude waits for a permission in this thread. Answer it in Crew on your PC, or stop it first.");
            if (thread.Link is { } id && (link = Links().FirstOrDefault(l => l.Id == id)) is null) return PhoneOutcome.Failed("This thread's projects aren't linked on your PC any more.");
        }
        else if (linked is not null && (link = Links().FirstOrDefault(l => l.Id == linked)) is null) return PhoneOutcome.Failed("These projects aren't linked on your PC any more.");
        var settings = model is null ? _host.Settings : GitCompare.Only(_host.Settings, model);
        var readOnly = mode is null ? settings.GitAskReadOnly : mode == PhoneModes.ReadOnly;
        if (!readOnly && mode is not null && !GitAssist.CanAuto(settings)) return PhoneOutcome.Failed("This model has no Auto. Choose Read only or another model.");
        if (readOnly != settings.GitAskReadOnly)
        {
            if (ReferenceEquals(settings, _host.Settings)) settings = Copy(settings);
            settings.GitAskReadOnly = readOnly;
        }
        if (threadId is null)
        {
            var fresh = GitThread.New(await Task.Run(() => _git.CurrentAsync(repo, CancellationToken.None)), DateTimeOffset.Now) with { Link = link?.Id };
            _host.GitThreads.Put(repo, fresh);
            threadId = fresh.Id;
        }
        else if (Busy(repo, threadId))
        {
            // As the box does while Claude works: it's Next in the thread, and goes when the answer is done.
            var went = new TaskCompletionSource<PhoneOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
            QueueOf(repo, threadId).Add(new(Guid.NewGuid().ToString("N"), text, Phone: (new(repo, link, settings), went)));
            ShowQueue();
            Log.Write("git ask: from the phone, next in its thread");
            return PhoneOutcome.Waits("Next, when Claude is done.", went.Task);
        }
        Log.Write("git ask: from the phone");
        Ask(text, followUp: true, into: threadId, away: new(repo, link, settings));
        return PhoneOutcome.Done(made: threadId);
    }

    private static CrewSettings Copy(CrewSettings s) =>
        System.Text.Json.JsonSerializer.Deserialize<CrewSettings>(System.Text.Json.JsonSerializer.Serialize(s, SettingsStore.Json), SettingsStore.Json)!;

    private const string PhoneNoThread = "This thread isn't on your PC any more.";

    /// <summary>An answer started or stopped waiting for a permission. On the UI thread.</summary>
    internal static event Action? AskWaitsChanged;

    /// <summary>
    /// The threads whose answer waits for a permission, with the sentence that says so. The phone only says it: nothing here
    /// or in the phone's requests answers one.
    /// </summary>
    internal Dictionary<string, string> PhoneWaits() => _asks.Select(a => (a.Key, Says: PhoneMap.Waits(a.Value.Agents))).Where(a => a.Says is not null).ToDictionary(a => a.Key, a => a.Says!);

    /// <summary>The thread's Stop. One Relay went on with while Crew was closed is picked up first, so it's stopped there too.</summary>
    internal PhoneOutcome PhoneStop(string repo, string id)
    {
        ThreadsReady(repo);
        if (Thread(repo, id) is null) return PhoneOutcome.Failed(PhoneNoThread);
        if (!Busy(repo, id)) return PhoneOutcome.Done("Claude wasn't working any more.");
        StopThread(repo, id);
        return PhoneOutcome.Done();
    }

    /// <summary>A change card's Undo: a new commit that takes Claude's back.</summary>
    internal async Task<PhoneOutcome> PhoneUndoAsync(string repo, string threadId, string cardId)
    {
        ThreadsReady(repo);
        var (id, turn) = _host.GitThreads.All(repo).Where(t => t.Id == threadId || t.ParentId == threadId)
            .SelectMany(t => t.Turns.Select(turn => (t.Id, Turn: turn))).FirstOrDefault(x => x.Turn.Role == ChangeRole && x.Turn.Text == cardId);
        if (turn?.Plan is not [_, _, var from, { Length: > 0 } hash, var outcome, ..]) return PhoneOutcome.Failed("There is no commit to undo here.");
        if (outcome == "undone") return PhoneOutcome.Done("It was undone already.");
        if (outcome != "committed") return PhoneOutcome.Failed("There is no commit to undo here.");
        try
        {
            var card = _cards.GetValueOrDefault(cardId) ?? RestoredCard(repo, id, turn);
            var commit = card?.Commit ?? (await Task.Run(() => _git.LogAsync(repo, [hash], 1, CancellationToken.None)))[0];
            card?.Busy(true);
            try { await _git.UndoAsync(repo, from, commit, CancellationToken.None); }
            finally { card?.Busy(false); }
            card?.Undone();
            if (repo == _repo) await RefreshAsync();
            return PhoneOutcome.Done();
        }
        catch (GitConflictException) { return PhoneOutcome.Failed("It clashes with later commits, so nothing was undone. Undo it on your PC."); }
        catch (Exception ex) when (ex is GitException or InvalidOperationException) { return PhoneOutcome.Failed("It wasn't undone: " + First(ex.Message)); }
    }

    /// <summary>The answer being written in a thread, and what it did so far; null while nothing is asked there.</summary>
    internal (string Text, IReadOnlyList<string> Steps, DateTimeOffset Since)? PhoneLive(string id)
    {
        if (!_asks.TryGetValue(id, out var run)) return null;
        return (run.SoFar.Length > 0 ? run.SoFar : run.Said ?? "", [.. (_steps.GetValueOrDefault(id) ?? []).Select(s => s.Title)], _activity.TryGetValue(id, out var a) ? a.Since : DateTimeOffset.Now);
    }

    // ---- A project's run -----------------------------------------------------------------------------------------

    /// <summary>Whether the phone can start it: only a Run command set up in Project settings, and one that asks for nothing.</summary>
    internal bool PhoneCanRun(string repo) => ProjectOf(repo).RunCommand.Trim() is { Length: > 0 } command && CommandInputs.Parse(command).Count == 0;

    internal async Task<PhoneOutcome> PhoneStartAsync(string repo)
    {
        if (ProjectOf(repo).RunCommand.Trim().Length == 0) return PhoneOutcome.Failed("Set up Run for this project on your PC first.");
        if (!PhoneCanRun(repo)) return PhoneOutcome.Failed("This project asks for something when it starts. Start it on your PC.");
        if (RunningOf(repo) is not null || Starting.Contains(repo)) return PhoneOutcome.Done("It was running already.");
        await RunRepoAsync(_root, repo);
        return StateOf(repo) switch
        {
            (RunState.Failed, var why) => PhoneOutcome.Failed(why.Length > 0 ? why : "It stopped right after it started."),
            (RunState.None, _) => PhoneOutcome.Failed("It didn't start. Look at Crew on your PC."),
            _ => PhoneOutcome.Done(),
        };
    }

    internal async Task<PhoneOutcome> PhoneStopRunAsync(string repo)
    {
        if (RunningOf(repo) is null) return PhoneOutcome.Done("It wasn't running any more.");
        await StopRunAsync(repo);
        return RunningOf(repo) is null ? PhoneOutcome.Done() : PhoneOutcome.Failed("It didn't stop. Look at Crew on your PC.");
    }

    /// <summary>The run's last output and when it started (null: it hasn't run since Crew started).</summary>
    internal static string? PhoneOutput(string repo) => ProjectTerminals.TryGetValue(repo, out var at) ? Terminals.Find(at.Terminal)?.Shown(200_000) : null;

    /// <summary>What a record must never show: the values of the project's own environment (its .env and Project settings), not those every program has.</summary>
    internal IReadOnlyList<string> PhoneSecrets(string repo)
    {
        var everywhere = Crew.Core.Runs.EnvFile.Process();
        return [.. ProjectEnv(repo).Where(v => !everywhere.TryGetValue(v.Key, out var same) || same != v.Value).Select(v => v.Value)];
    }
}
