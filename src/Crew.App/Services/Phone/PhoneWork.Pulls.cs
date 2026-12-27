using System.Text.Json.Nodes;
using Crew.App.Views;
using Crew.Core.Git;
using Crew.Core.Phone;

namespace Crew.App.Services;

/// <summary>The pull requests' views, the ones hidden here, and merging by the project's own commands.</summary>
internal sealed partial class PhoneWork
{
    private const int ViewMost = 500, OpenMost = 100, DoneMost = 40;
    private const string RunsAlready = "A merge of this pull request is running already.";

    /// <summary>The page's own views in the phone's order, then the saved ones. A saved view's id says nothing of it.</summary>
    private static IReadOnlyList<(string Id, string Kind, SavedView View)> PrViews(PhonePublisher to)
    {
        (string Name, string Id)[] own = [("All open", "open"), ("Needs my review", "review"), ("My PRs", "mine"), ("Drafts", "drafts"), ("Recently merged", "merged"), ("Hidden", "hidden")];
        return
        [
            .. own.Select(o => (o.Id, View: PullRequestBoard.BuiltInViews.FirstOrDefault(v => v.Name == o.Name))).Where(o => o.View is not null).Select(o => (o.Id, o.Id, o.View!)),
            .. S.PrSavedFilters.Select(v => ("s-" + to.Ids.Opaque(v.Name), "saved", v)),
        ];
    }

    private PhoneRecord PrBoard(PhonePublisher to)
    {
        var lists = _lists.Values.ToList();
        var hidden = S.PrHidden;
        return PhoneRecord.Of("prBoard", "prs", ("views", PrViews(to).Select(v =>
        {
            var each = lists.Select(l => l.Lists.GetValueOrDefault(PrBatch.Asked(v.View.Filter)) ?? []).ToList();
            var keys = each.SelectMany(l => l).Where(p => PullRequestBoard.Shows(p, v.View.Filter, hidden)).OrderByDescending(p => p.UpdatedAt).Select(PhoneMap.PrKey).Distinct().ToList();
            var most = v.View.Filter.State is "open" or "" ? OpenMost : DoneMost;
            return (JsonNode)PhoneRecord.Object(("id", v.Id), ("name", v.View.Name), ("kind", v.Kind), ("keys", keys.Take(ViewMost)), ("more", keys.Count > ViewMost || each.Any(l => l.Count >= most)));
        })));
    }

    private static IReadOnlyList<(string Id, MergeMethods.Option Option)> MethodsOf(PrDetails pr, IReadOnlySet<string> allowed, PhonePublisher to) =>
        PhoneMerge.Methods(MergeMethods.Options(allowed, MergeMethods.For(S.ProjectCommands, pr.Repo)), id => to.Ids.Opaque(pr.Repo + "|" + id));

    private async Task<PhoneRecord> PrRecordAsync(PrDetails pr, PhonePublisher to)
    {
        var open = IsOpen(pr);
        var checks = open && _checks.TryGetValue(PhoneMap.PrKey(pr), out var had) && had.Head == pr.HeadSha ? had.Checks : null;
        var allowed = _merges.GetValueOrDefault(pr.Repo) ?? new HashSet<string>();
        var methods = open ? MethodsOf(pr, allowed, to) : [];
        var chosen = MergeMethods.Chosen(S.MergeMethod, [.. methods.Select(m => m.Option)]);
        return PhoneMap.Pr(pr, checks, _login, PullRequests.Methods.Select(m => m.Id).Where(allowed.Contains),
            ("hidden", S.PrHidden.Contains(PullRequestBoard.SeenKey(pr)) ? true : null),
            ("methods", methods.Select(m => PhoneMerge.Of(m.Id, m.Option, S.BaseBranches, to.Ids.Opaque))), ("method", methods.FirstOrDefault(m => m.Option.Id == chosen).Id), ("run", await RunOfAsync(pr)));
    }

    /// <summary>A merge command's state as well as Crew knows it: its program runs or has ended, and GitHub shows the merge or doesn't.</summary>
    private async Task<JsonObject?> RunOfAsync(PrDetails pr)
    {
        if (MergeRuns.Of(pr) is not { } run) return null;
        var merged = pr.State.Equals("merged", StringComparison.OrdinalIgnoreCase);
        var (state, text) = merged ? ("done", $"Merged into {pr.Pr.Base}.")
            : run.Unseen ? ("done", "It was started in another app on your PC. Crew can't see how it goes.")
            : run.Ended is not { } end ? ("running", null)
            : end.Stopped ? ("stopped", "It was stopped. The pull request isn't merged.")
            : end.Code == 0 ? ("done", "The command ended. GitHub doesn't show the pull request as merged yet.")
            : ("failed", $"The command ended with code {end.Code}.");
        var safe = await SafeAsync(pr.Repo);
        var steps = MergeRuns.Shown(run).Split('\n').Select(l => safe(l.Trim())).Where(l => l.Any(char.IsLetterOrDigit) && !(l == "[stopped]" || l.StartsWith("[exited with code ", StringComparison.Ordinal))).TakeLast(20).Select(l => l.Length <= 300 ? l : l[..299] + "…");
        return PhoneRecord.Object(("id", run.Id), ("name", run.Name), ("state", state), ("since", run.Since), ("steps", steps), ("text", text));
    }

    private Task PublishPullsAsync(PhonePublisher to) => PublishPullsAsync([.. AllPulls()], to, all: false);

    private async Task PublishPullsAsync(IReadOnlyList<PrDetails> list, PhonePublisher to, bool all)
    {
        var records = new List<PhoneRecord>();
        foreach (var pr in list) records.Add(await PrRecordAsync(pr, to));
        var read = list.Select(PhoneMap.RepoOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        to.Sync("pr", records, all ? null : k => read.Contains(k.Split('#')[0]));
        if (!_lists.IsEmpty) to.Sync("prBoard", [PrBoard(to)]); // none read yet: what the phone has stays
    }

    /// <summary>A phone looks at a pull request whose merge runs: its last lines.</summary>
    private async Task LivePullAsync(string key, PhonePublisher to)
    {
        if (AllPulls().FirstOrDefault(p => PhoneMap.PrKey(p).Equals(key, StringComparison.OrdinalIgnoreCase)) is { } pr && MergeRuns.Of(pr) is { Running: true }) to.Put(await PrRecordAsync(pr, to));
    }

    private async Task<PhoneOutcome> HideAsync(PhoneCommand.PrHide c, CancellationToken ct)
    {
        var cut = c.Key.LastIndexOf('#');
        if (!_repoOf.ContainsKey(c.Key[..cut])) await ReadPullsAsync(ct);
        if (AllPulls().FirstOrDefault(p => PhoneMap.PrKey(p).Equals(c.Key, StringComparison.OrdinalIgnoreCase)) is not { } pr) return PhoneOutcome.Failed("Crew can't find this pull request.");
        await PhoneService.OnUi(() => { MergeRuns.Hide(PullRequestBoard.SeenKey(pr), c.Hidden); return Task.FromResult(true); }); // the phone hears of it as of one hidden here
        return PhoneOutcome.Done();
    }

    private async Task<PhoneOutcome> CloseAsync(PhoneCommand.PrClose c, PhonePublisher to, CancellationToken ct)
    {
        if (await FindPrAsync(c.Key, ct) is not { } pr) return PhoneOutcome.Failed("Crew can't find this pull request.");
        if (NotNow(pr, c.Head) is { } why) return PhoneOutcome.Failed(why);
        try { await _prs.CloseAsync(pr.Repo, pr.Pr.Number, null, ct); }
        catch (Exception ex) when (IsGh(ex))
        {
            try { if (await _prs.DetailsAsync(pr.Repo, pr.Pr.Number, ct) is { } now && IsOpen(now)) return PhoneOutcome.Failed(PhoneText.Error(ex.Message)); }
            catch (Exception again) when (IsGh(again)) { return PhoneOutcome.Unsure("Crew can't tell if it was closed. Look at the pull request first."); }
        }
        to.Open(await PrRecordAsync(pr with { State = "CLOSED" }, to)); // it's in no list any more, but the phone still shows it
        PublishAgain?.Invoke(PhoneArea.Pulls);
        return PhoneOutcome.Done();
    }

    /// <summary>Why a pull request can't be merged or closed as the phone saw it; null when it can.</summary>
    private static string? NotNow(PrDetails pr, string head) =>
        pr.State.Equals("merged", StringComparison.OrdinalIgnoreCase) ? "It was merged already."
        : !IsOpen(pr) ? "This pull request is closed."
        : !pr.HeadSha.Equals(head, StringComparison.OrdinalIgnoreCase) ? "New commits came since you looked. Look at them first."
        : MergeRuns.Of(pr) is { Running: true } ? RunsAlready : null;

    /// <summary>One of the project's commands, looked up here by its id: a phone never sends what is run.</summary>
    private async Task<PhoneOutcome> MergeByCommandAsync(PhoneCommand.PrMerge c, PrDetails pr, PhonePublisher to, CancellationToken ct)
    {
        if (MethodsOf(pr, await MergesAsync(pr.Repo, ct), to).FirstOrDefault(m => m.Id == c.Method).Option is not { Command: { } command } method) return PhoneOutcome.Failed("This way to merge isn't there any more. Choose another one.");
        if (pr.MergeBlocker is { } why) return PhoneOutcome.Failed($"It can't be merged now: {why}.");
        var (typed, error) = PhoneMerge.Fill(command, CommandRunner.IsAgent(command.Program), pr.Pr, c.Inputs ?? new Dictionary<string, string>(), S.BaseBranches, to.Ids.Opaque);
        if (error is not null) return PhoneOutcome.Failed(error);
        if (await PhoneService.OnUi(() => Task.FromResult(MergeRuns.Start(pr, command, method.Label, typed, _ => PublishAgain?.Invoke(PhoneArea.Pulls), show: false))) is { } failed) return PhoneOutcome.Failed(PhoneText.Error((await SafeAsync(pr.Repo))(failed)));
        return PhoneOutcome.Done();
    }

    private async Task<PhoneOutcome> StopMergeAsync(PhoneCommand.PrStop c)
    {
        if (AllPulls().FirstOrDefault(p => PhoneMap.PrKey(p).Equals(c.Key, StringComparison.OrdinalIgnoreCase)) is not { } pr || MergeRuns.Of(pr) is not { } run || run.Id != c.Run) return PhoneOutcome.Failed("This run isn't there any more.");
        if (!run.Running) return PhoneOutcome.Done("It had ended already.");
        await Task.Run(() => MergeRuns.Stop(run));
        return run.Running ? PhoneOutcome.Failed("It didn't stop. Look at Crew on your PC.") : PhoneOutcome.Done();
    }
}
