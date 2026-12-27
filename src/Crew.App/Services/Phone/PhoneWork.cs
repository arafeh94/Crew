using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Crew.App.Views;
using Crew.Core.Ai;
using Crew.Core.Git;
using Crew.Core.Jira;
using Crew.Core.Phone;
using Crew.Core.Settings;
using Crew.Core.Teams;

namespace Crew.App.Services;

/// <summary>
/// The phone's records and requests, out of what Crew already has: every source here is one that a page of Crew uses too,
/// and every action is the page's own. The areas run one at a time each, on background threads.
/// </summary>
internal sealed partial class PhoneWork : IPhoneWork
{
    /// <summary>How many of the person's own issues have their text and comments there without asking.</summary>
    private const int IssueTexts = 40;

    private static readonly AppHost Host = AppHost.Instance;
    private static CrewSettings S => Host.Settings;

    public string PcName => Environment.MachineName;
    public string Version => App.Version() ?? "dev";

    private static string NameOf(JiraUser u) => PeopleNames.Of(u);

    // ---- When to look again -----------------------------------------------------------------------------------------

    private long _slowAt = Environment.TickCount64, _lookAt, _pullsAt;
    private bool _looked;

    /// <summary>Once a second: what has no event of its own is looked at again now and then, more often while a phone looks.</summary>
    public void Tick(PhoneHub hub)
    {
        var now = Environment.TickCount64;
        if (now - _slowAt > 10 * 60_000)
        {
            _slowAt = now;
            PeopleNames.RefreshSoon();
            hub.Mark(PhoneArea.MyIssues | PhoneArea.Projects | PhoneArea.Pulls | PhoneArea.Meetings | PhoneArea.People | PhoneArea.Chats);
        }
        var looks = hub.SomeoneLooks;
        var came = looks && !_looked;
        _looked = looks;
        if (!looks || !came && now - _lookAt < 60_000) return;
        _lookAt = now;
        hub.Mark(PhoneArea.Projects | PhoneArea.Meetings);
        if (now - _pullsAt > 3 * 60_000) { _pullsAt = now; hub.Mark(PhoneArea.Pulls); }
        RefreshClock();
    }

    /// <summary>Who is in, on a break or out, read from Teams now (silently: a missing permission only leaves it as it was).</summary>
    private static void RefreshClock() { if (TeamsClock.Configured) App.RunOnUi(() => _ = TeamsClock.Instance.RefreshAsync()); }

    // ---- The areas --------------------------------------------------------------------------------------------------

    public Task PublishAsync(PhoneArea area, PhonePublisher to, CancellationToken ct) => area switch
    {
        PhoneArea.Board => BoardAsync(to, ct),
        PhoneArea.Activity => ActivityAsync(to),
        PhoneArea.Cards => CardsAsync(to),
        PhoneArea.MyIssues => MyIssuesAsync(to, ct),
        PhoneArea.Threads => ThreadsAsync(to, ct),
        PhoneArea.Projects => ProjectsAsync(to, ct),
        PhoneArea.Pulls => PullsAsync(to, ct),
        PhoneArea.PullsHere => PublishPullsAsync(to),
        PhoneArea.Chats => ChatsAsync(to, ct),
        PhoneArea.Meetings => MeetingsAsync(to, ct),
        PhoneArea.People => PeopleAsync(to),
        _ => Task.CompletedTask,
    };

    public Task LiveAsync(string type, string key, PhonePublisher to, CancellationToken ct) => type switch
    {
        "thread" => LiveThreadAsync(key, to),
        "output" => LiveOutputAsync(key, to),
        "pr" => LivePullAsync(key, to),
        _ => Task.CompletedTask,
    };

    // ---- Jira -------------------------------------------------------------------------------------------------------

    private IReadOnlyList<JiraIssue>? _mine; // the person's own open issues; null until they were read
    private readonly ConcurrentDictionary<string, byte> _touched = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DateTimeOffset? Updated, PhoneRecord Text, IReadOnlyList<PhoneRecord> Comments)> _texts = []; // MyIssues' alone

    /// <summary>An issue was changed in Crew: its text and comments are read again.</summary>
    public void IssueTouched(string key) => _touched[key] = 0;

    private async Task BoardAsync(PhonePublisher to, CancellationToken ct)
    {
        if (!Host.IsConfigured) { to.Sync("issue", []); to.Sync("jira", []); to.Sync("board", []); return; }
        PublishIssues(to);
        var projects = new List<PhoneRecord>();
        foreach (var key in S.ProjectKeys.ToList())
        {
            try
            {
                var types = await Host.IssueTypeNamesAsync(key, ct);
                projects.Add(PhoneRecord.Of("jira", key, ("name", key), ("types", types.Select(t => (JsonNode)PhoneRecord.Object(("id", t), ("name", t))))));
            }
            catch (Exception ex) when (ex is JiraException or HttpRequestException) { projects.Add(PhoneRecord.Of("jira", key, ("name", key))); }
        }
        to.Sync("jira", projects);
        await PublishBoardAsync(to, ct);
    }

    private void PublishIssues(PhonePublisher to)
    {
        // The board's copy is the newest: edits made here are in it at once.
        to.Sync("issue", Held().Select(PhoneMap.Issue), Volatile.Read(ref _mine) is null ? _ => false : null);
    }

    private async Task MyIssuesAsync(PhonePublisher to, CancellationToken ct)
    {
        if (!Host.IsConfigured) { to.Sync("issueText", []); to.Sync("comment", []); return; }
        Volatile.Write(ref _mine, [.. (await Host.MyDeadlinesAsync(ct)).Select(d => d.Issue)]);
        PublishIssues(to);
        var mine = _mine!.OrderByDescending(i => i.Updated).Take(IssueTexts).ToList();
        var touched = _touched.Keys.ToList();
        var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var i in mine)
        {
            var changed = _touched.TryRemove(i.Key, out _);
            if (!changed && _texts.TryGetValue(i.Key, out var had) && had.Updated == i.Updated) continue;
            try
            {
                var (_, text, comments) = await ReadIssueAsync(i.Key, ct);
                _texts[i.Key] = (i.Updated, text, comments);
            }
            catch (Exception ex) when (ex is JiraException or HttpRequestException) { failed.Add(i.Key); }
        }
        var keys = mine.Select(i => i.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var gone in _texts.Keys.Where(k => !keys.Contains(k)).ToList()) _texts.Remove(gone);
        to.Sync("issueText", _texts.Values.Select(t => t.Text), k => !failed.Contains(k));
        to.Sync("comment", _texts.Values.SelectMany(t => t.Comments), k => !failed.Contains(k.Split('/')[0]));
        // One a phone opened and that changed here since.
        foreach (var key in touched.Where(k => !keys.Contains(k)))
        {
            _touched.TryRemove(key, out _);
            if (to.Has("issueText", key)) await OpenIssueAsync(key, to, ct);
        }
    }

    private static async Task<(IssueDetail Issue, PhoneRecord Text, IReadOnlyList<PhoneRecord> Comments)> ReadIssueAsync(string key, CancellationToken ct)
    {
        var issue = await Host.Jira.GetIssueAsync(key, ct);
        var moves = await Host.MovesAsync(key, issue.Status, ct);
        var (text, comments) = PhoneMap.IssueText(issue, moves, NameOf);
        return (issue, text, comments);
    }

    private async Task<PhoneOutcome> OpenIssueAsync(string key, PhonePublisher to, CancellationToken ct)
    {
        var (issue, text, comments) = await ReadIssueAsync(key, ct);
        to.Open(PhoneMap.Issue(issue));
        to.Open(text);
        foreach (var c in comments) to.Open(c);
        foreach (var gone in to.Keys("comment").Where(k => k.StartsWith(key + "/", StringComparison.Ordinal)).Except(comments.Select(c => c.Key)).ToList()) to.Remove("comment", gone);
        return PhoneOutcome.Done();
    }

    private static Task ActivityAsync(PhonePublisher to)
    {
        to.Sync("activity", PhoneMap.Activity(Host.State.RecentEvents(PhoneMap.NewestActivity * 3), NameOf));
        return Task.CompletedTask;
    }

    /// <summary>The cards still to do, as Home shows them.</summary>
    private static IEnumerable<ActionCard> Cards()
    {
        if (Host.LastBrief() is not { Brief.Mine: true } last) return [];
        return last.Brief.Cards.Where(c => CardDone.For(c, Host.State.Actions(TargetOf(c), last.At), last.At) is null);
    }

    private static string TargetOf(ActionCard c) => Crew.Core.State.ActionTaken.TargetOf(c.IssueKey, c.Person);

    private static Task CardsAsync(PhonePublisher to)
    {
        to.Sync("card", Cards().Select(c => PhoneMap.Card(c, S.Team.FirstOrDefault(m => m.DisplayName.Equals(c.Person, StringComparison.OrdinalIgnoreCase))?.AccountId)));
        return Task.CompletedTask;
    }

    /// <summary>A picture of an issue or a message, small or full.</summary>
    private async Task<PhoneOutcome> OpenPictureAsync(string key, PhonePublisher to, CancellationToken ct)
    {
        var full = key.EndsWith("/full", StringComparison.Ordinal);
        var reference = full ? key[..^5] : key;
        byte[] data;
        if (PhoneMap.AttachmentOf(reference) is { } at)
        {
            if (!KnownProject(at.IssueKey)) return PhoneOutcome.Failed("This picture isn't there any more.");
            var issue = await Host.Jira.GetIssueAsync(at.IssueKey, ct);
            if (issue.Attachments?.FirstOrDefault(a => a.Id == at.Id) is not { } a || !Crew.Core.Issues.CommentService.IsImage(a.FileName)) return PhoneOutcome.Failed("This picture isn't there any more.");
            if (a.Size > 40_000_000) return PhoneOutcome.Failed("This picture is too big for the phone. Open it on your PC.");
            data = await Host.Jira.DownloadAttachmentAsync(a.Id, ct);
        }
        else if (await ChatPictureAsync(reference) is { } url) data = await TeamsChat.Instance.PictureAsync(url);
        else return PhoneOutcome.Failed("This picture isn't there any more.");
        // Base64 makes it a third larger, and the record around it needs a little too.
        if (await ChatPictures.SmallAsync(data, full ? 2000 : 480, (to.MaxItemBytes - 1000) / 4 * 3) is not { } made) return PhoneOutcome.Failed("This picture can't be shown.");
        return to.Open(PhoneRecord.Of("picture", key, ("mime", PhonePicture.Mime), ("w", made.Width), ("h", made.Height), ("data", Convert.ToBase64String(made.Data))))
            ? PhoneOutcome.Done() : PhoneOutcome.Failed("This picture is too big for the phone. Open it on your PC.");
    }

    /// <summary>Only the projects Crew follows: a phone's request reaches no others.</summary>
    private static bool KnownProject(string issueKey) => S.ProjectKeys.Contains(PhoneMap.ProjectOf(issueKey), StringComparer.OrdinalIgnoreCase);
}
