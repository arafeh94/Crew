using Crew.App.Services;
using Crew.Core.Ai;
using Crew.Core.Git;
using Crew.Core.Widgets;
using Microsoft.UI.Xaml;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Reviewing what Ask Claude changed, from the code: a commit it made opens with Keep · Drop over each hunk, and Drop
/// N hunks takes the marked ones back with one new commit (the change's own commit is never rewritten). A comment on a
/// line of any commit's diff isn't posted anywhere: it waits in the thread's queue, to be sent to Claude as a follow-up.
/// </summary>
internal sealed partial class GitPage
{
    /// <summary>The commit diff on screen: the commit, its file and both sides' text (a comment quotes its lines).</summary>
    private (LogCommit Commit, CommitFile File, string Old, string New)? _shownDiff;

    /// <summary>Hunks marked to drop, by commit and file. Kept while Crew runs, so moving between files keeps them.</summary>
    private readonly Dictionary<string, Dictionary<string, HashSet<Hunk>>> _drops = [];

    /// <summary>The change card whose commit this is, while it's on its branch (not undone): its diff is a review.</summary>
    private GitChangeCard? ReviewCard(string hash) =>
        _cards.Values.FirstOrDefault(c => c.Repo == _repo && c.Outcome == "committed" && c.Commit?.Hash == hash);

    private static string KeyOf(Hunk h) => $"{h.OldStart},{h.OldEnd},{h.NewStart},{h.NewEnd}";

    private int DropCount(string hash) => _drops.TryGetValue(hash, out var files) ? files.Values.Sum(h => h.Count) : 0;

    /// <summary>What the diff is told of a change under review: this file's marked hunks, and how many in all.</summary>
    private object ReviewOf(string hash, string path) => new
    {
        dropped = _drops.TryGetValue(hash, out var files) && files.TryGetValue(path, out var hunks) ? hunks.Select(KeyOf).ToArray() : [],
        count = DropCount(hash),
    };

    private void WireReview()
    {
        _diff.HunkMarked += MarkHunk;
        _diff.DropHunks += () => _ = DropHunksAsync();
        _diff.Comment += CommentToThread;
    }

    private void MarkHunk(string path, Hunk hunk, bool drop)
    {
        if (_shownDiff is not { } d || d.File.Path != path) return;
        var files = _drops.TryGetValue(d.Commit.Hash, out var f) ? f : _drops[d.Commit.Hash] = [];
        var hunks = files.TryGetValue(path, out var h) ? h : files[path] = [];
        if (drop) hunks.Add(hunk); else hunks.Remove(hunk);
        _diff.ReviewCount(DropCount(d.Commit.Hash));
    }

    /// <summary>Drop N hunks: one new commit takes them back on the change's branch, with a card of its own (and Undo).</summary>
    private async Task DropHunksAsync()
    {
        if (_shownDiff is not { } d || ReviewCard(d.Commit.Hash) is not { Commit: { } change } card || !_cardThread.TryGetValue(card.Id, out var at)) return;
        var files = _drops.TryGetValue(change.Hash, out var marked) ? marked : [];
        var count = DropCount(change.Hash);
        if (count == 0) return;
        var drops = files.Where(f => f.Value.Count > 0)
            .Select(f => new FileDrop(f.Key, _commitFiles.FirstOrDefault(x => x.Path == f.Key)?.OldPath, [.. f.Value])).ToList();
        string? made = null;
        await RunAsync($"Dropped {count} hunk{(count == 1 ? "" : "s")} on {card.Plan.From}",
            async ct => made = await _git.DropHunksAsync(at.Repo, card.Plan.From, change, drops, ct),
            $"Dropping {count} hunks of {change.Short} \"{change.Subject}\" clashes with later commits. Which lines, and how do I take them back?");
        if (made is null)
        {
            _diff.ReviewCount(count); // its button works again
            return;
        }
        _drops.Remove(change.Hash);
        try
        {
            var commit = (await _git.LogAsync(at.Repo, [made], 1, CancellationToken.None))[0];
            var changed = await _git.FilesAsync(at.Repo, made, CancellationToken.None);
            var plan = new GitPlan("", card.Plan.From, [], commit.Subject);
            var dropCard = NewCard(at.Repo, at.Id, plan, "");
            Change(at.Repo, at.Id, t => t with { Turns = [.. t.Turns, new ChatTurn(ChangeRole, dropCard.Id, DateTimeOffset.Now, Plan: [plan.Message, ""])] });
            dropCard.Committed(commit, changed, null);
            dropCard.Hunks(count);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write($"git: dropped hunks as {made[..Math.Min(8, made.Length)]}, its card: {First(ex.Message)}"); }
        if (_shownDiff is { } now && now.Commit.Hash == change.Hash) await ShowFileAsync(now.Commit, now.File); // nothing marked now
    }

    /// <summary>
    /// A comment on lines of the commit on screen: it waits in the thread's queue (the change's own thread, for one
    /// Claude made; else the thread on screen), shown in the diff as a draft until it's sent.
    /// </summary>
    private void CommentToThread(string key, bool left, int start, int end, string text)
    {
        if (_shownDiff is not { } d || _repo.Length == 0) return;
        var repo = _repo;
        ScopeChat(repo);
        string id;
        if (ReviewCard(d.Commit.Hash) is { } card && _cardThread.TryGetValue(card.Id, out var at) && at.Repo == repo) id = at.Id;
        else
        {
            if (Thread(_threadId) is not { IsAgent: false }) NewThread();
            id = _threadId;
        }
        var code = LineComments.Lines(left ? d.Old : d.New, start, end);
        var note = new LineComment(d.Commit.Hash, d.Commit.Short, d.File.Path, left, start, end, code, text.Trim());
        QueueOf(repo, id).Add(new Queued(Guid.NewGuid().ToString("N"), note.Text, note));
        if (id != _threadId || _listView.Visibility == Visibility.Visible) OpenThread(id);
        if (_aiFolded) { FoldAssistant(false); AiFolded.Save(0); }
        ShowQueue();
        _diff.Posted(key);
    }

    /// <summary>The comments waiting on the file on screen, as drafts in the diff (dimmed, no buttons).</summary>
    private IReadOnlyList<object> CommentDrafts(string hash, string path)
    {
        var p = P;
        return _queued.Where(q => q.Key.StartsWith(_repo + "|", StringComparison.Ordinal)).SelectMany(q => q.Value)
            .Where(q => q.Note is { } n && n.Commit == hash && n.Path == path)
            .Select(q => (object)new
            {
                key = "draft:" + q.Id,
                sig = q.Id,
                line = q.Note!.End,
                left = q.Note.Old,
                pending = true,
                local = true,
                resolved = false,
                notes = new[] { new { author = "You", color = p.Accent, when = "waits in the thread", text = q.Note.Text, claude = false, mine = false } },
            }).ToList();
    }

    /// <summary>The drafts in the diff follow the queue: one sent or taken out goes from the code too.</summary>
    private void ShowDrafts()
    {
        if (_shownDiff is { } d) _diff.SetThreads(CommentDrafts(d.Commit.Hash, d.File.Path), commentable: true);
    }

    /// <summary>Comments sent: as one follow-up in their thread (queued behind what's running there).</summary>
    private void SendComments(string repo, string id, IReadOnlyList<Queued> items)
    {
        var notes = items.Where(q => q.Note is not null).ToList();
        if (notes.Count == 0 || repo != _repo) return;
        var list = QueueOf(repo, id);
        foreach (var q in notes) list.Remove(q);
        var text = LineComments.Prompt(notes.Select(q => q.Note!).ToList());
        if (Busy(repo, id)) list.Add(new Queued(Guid.NewGuid().ToString("N"), text));
        ShowQueue();
        if (!Busy(repo, id)) Ask(text, followUp: true, into: id);
    }
}
