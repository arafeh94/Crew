using Crew.Core.Git;
using Crew.Core.Widgets;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Spec 8, checkpoints: each change a thread landed is a point to go back to. Back to here takes back every change the
/// thread landed after it on the same branch with one commit (others' commits in between stay), and the toast's Undo
/// brings them back.
/// </summary>
internal sealed partial class GitPage
{
    /// <summary>The thread's changes that landed and still stand, in the thread's order.</summary>
    private List<GitChangeCard> LandedIn(string repo, string threadId) =>
        [.. (Thread(repo, threadId)?.Turns ?? []).Where(t => t.Role == ChangeRole)
            .Select(t => _cards.GetValueOrDefault(t.Text)).OfType<GitChangeCard>()
            .Where(c => c.Outcome == "committed" && c.Commit is not null)];

    /// <summary>Back to here on each landed change that has later ones on its branch.</summary>
    private void ShowCheckpoints(string repo, string threadId)
    {
        var landed = LandedIn(repo, threadId);
        for (var i = 0; i < landed.Count; i++)
            landed[i].ShowBackTo(landed.Skip(i + 1).Any(c => c.Plan.From == landed[i].Plan.From));
    }

    private async Task BackToAsync(GitChangeCard card)
    {
        if (card.Commit is not { } to || !_cardThread.TryGetValue(card.Id, out var at)) return;
        var landed = LandedIn(at.Repo, at.Id);
        var later = landed.Skip(landed.IndexOf(card) + 1).Where(c => c.Plan.From == card.Plan.From).ToList();
        if (later.Count == 0) return;
        var n = later.Count == 1 ? "1 later change" : $"{later.Count} later changes";
        if (!await InlineConfirm.AtAsync(card.Root, $"Take back {n}?", "Go back", items: [.. later.Select(c => c.Commit!.Subject)], glyph: "\uE81C")) return;
        if (!await OnRepoAsync(card.Repo)) return;
        card.Busy(true);
        try
        {
            await RunAsync("", async ct =>
            {
                var commits = later.Select(c => c.Commit!).Reverse().ToList(); // newest first
                var back = await _git.BackToAsync(card.Repo, card.Plan.From, to, commits, ct);
                foreach (var c in later) c.Undone();
                Note(at.Repo, at.Id, $"Back to {to.Short} \"{to.Subject}\": {n} taken back in {back[..7]}.");
                Toast(_root, $"Back to {to.Short}: {n} taken back", action: ("Undo", () => _ = UndoBackToAsync(card, later, back)));
            }, $"Taking back the changes after {to.Short} clashes with later commits. Which lines, and how do I do it?");
        }
        finally { card.Busy(false); }
    }

    /// <summary>The toast's Undo: a commit takes the Back to here commit back, and its changes stand again.</summary>
    private Task UndoBackToAsync(GitChangeCard card, IReadOnlyList<GitChangeCard> later, string back) =>
        RunAsync("", async ct =>
        {
            var commit = (await _git.LogAsync(card.Repo, [back], 1, ct))[0];
            await _git.UndoAsync(card.Repo, card.Plan.From, commit, ct);
            foreach (var c in later) c.Redone();
            if (_cardThread.TryGetValue(card.Id, out var at)) Note(at.Repo, at.Id, $"Brought back the changes after {card.Commit?.Short}.");
            Toast(_root, "Brought them back");
        });

    /// <summary>A line in the thread from Crew (what was done there by a click), for the developer and for Claude.</summary>
    private void Note(string repo, string threadId, string text) =>
        Change(repo, threadId, t => t with { Turns = [.. t.Turns, new ChatTurn(ChatTurn.Claude, text, DateTimeOffset.Now, By: "Crew")] });
}
