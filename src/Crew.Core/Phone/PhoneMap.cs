using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Crew.Core.Activity;
using Crew.Core.Ai;
using Crew.Core.Changes;
using Crew.Core.Git;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.State;
using Crew.Core.Teams;
using Crew.Core.Widgets;

namespace Crew.Core.Phone;

/// <summary>A changed file as the phone lists it: <paramref name="Ref"/> asks for its diff.</summary>
/// <param name="Status">As git says it: A for a new file, D for one that was deleted.</param>
public sealed record PhoneFile(string Ref, string Path, int Added, int Removed, string Status = "M")
{
    public string Name => Path[(Path.LastIndexOf('/') + 1)..];
    public string Folder => Path.Contains('/') ? Path[..Path.LastIndexOf('/')] : "";
    /// <summary>Lines; none for a binary file (git says -1).</summary>
    public int Added { get; } = Math.Max(0, Added);
    public int Removed { get; } = Math.Max(0, Removed);
}

/// <summary>What Crew knows as the records of docs/phone-protocol.md. Only words and facts: nothing is read or asked here.</summary>
public static partial class PhoneMap
{
    public const string TeamsPerson = "teams:";
    public const int NewestActivity = 200, OutputLines = 200;

    // ---- Jira ----------------------------------------------------------------------------------------------------

    public static string StatusKind(string status, string? category)
    {
        bool Has(params string[] words) => words.Any(w => status.Contains(w, StringComparison.OrdinalIgnoreCase));
        return category == "done" ? "done" : Has("block", "on hold", "imped") ? "blocked" : category == "new" ? "todo" : Has("review", "qa", "test", "verif") ? "review" : "doing";
    }

    public static string TypeKind(string? type)
    {
        bool Has(params string[] words) => type is not null && words.Any(w => type.Contains(w, StringComparison.OrdinalIgnoreCase));
        return Has("bug", "defect", "incident") ? "bug" : Has("story") ? "story" : Has("task") ? "task" : "other";
    }

    /// <summary>A day as the contract has it: its 00:00 UTC, whatever zone the two sides are in.</summary>
    public static long? Day(DateOnly? day) => day is { } d ? new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeMilliseconds() : null;

    public static string ProjectOf(string issueKey) => issueKey[..Math.Max(0, issueKey.LastIndexOf('-'))];

    public static PhoneRecord Issue(JiraIssue i) => PhoneRecord.Of("issue", i.Key, ("title", i.Summary), ("type", i.Type), ("typeKind", TypeKind(i.Type)), ("status", i.Status),
        ("statusKind", StatusKind(i.Status, i.StatusCategory)), ("personId", i.Assignee?.AccountId), ("priority", i.Priority), ("due", Day(i.Due)), ("updated", i.Updated), ("project", ProjectOf(i.Key)),
        ("epic", i.EpicKey is null ? null : PhoneRecord.Object(("key", i.EpicKey), ("name", i.EpicSummary))), ("category", i.StatusCategory?.ToLowerInvariant()), ("stage", PhoneBoard.Stage(i.Status, i.StatusCategory)), ("statusSince", i.StatusCategoryChanged));

    public static PhoneRecord Issue(IssueDetail i) => PhoneRecord.Of("issue", i.Key, ("title", i.Summary), ("type", i.Type), ("typeKind", TypeKind(i.Type)), ("status", i.Status),
        ("statusKind", StatusKind(i.Status, i.StatusCategory)), ("personId", i.Assignee?.AccountId), ("priority", i.Priority), ("due", Day(i.Due)), ("updated", i.Updated), ("project", ProjectOf(i.Key)),
        ("epic", "Epic".Equals(i.Parent?.Type, StringComparison.OrdinalIgnoreCase) ? PhoneRecord.Object(("key", i.Parent!.Key), ("name", i.Parent.Summary)) : null), ("category", i.StatusCategory?.ToLowerInvariant()), ("stage", PhoneBoard.Stage(i.Status, i.StatusCategory)), ("statusSince", i.StatusCategoryChanged));

    /// <summary>The issue's words, its moves and its pictures, and a record for each comment.</summary>
    public static (PhoneRecord Text, IReadOnlyList<PhoneRecord> Comments) IssueText(IssueDetail i, IEnumerable<Transition> moves, Func<JiraUser, string> name)
    {
        var place = AttachmentPlacement.Of(i);
        JsonArray Pictures(object key, string text, IEnumerable<JiraAttachment> more)
        {
            var named = Adf.ImageTokens.Matches(text).Select(m => m.Groups["name"].Value.Trim()).Where(n => n.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var here = (i.Attachments ?? []).Where(a => named.Contains(a.FileName)).Concat(place.UnnamedImages.GetValueOrDefault(key) ?? []).Concat(more)
                .Where(a => CommentService.IsImage(a.FileName)).DistinctBy(a => a.Id);
            return [.. here.Select(a => (JsonNode?)PhoneRecord.Object(("ref", PictureRef(i.Key, a.Id)), ("name", a.FileName)))];
        }
        var record = PhoneRecord.Of("issueText", i.Key, ("text", i.Description),
            ("moves", moves.Select(m => (JsonNode)PhoneRecord.Object(("id", m.Id), ("name", m.Name), ("to", m.ToStatus), ("kind", StatusKind(m.ToStatus, m.ToCategory))))),
            ("pictures", Pictures(i.Description, i.Description, place.Loose)));
        return (record, [.. i.Comments.Where(c => c.Id is not null).Select(c => PhoneRecord.Of("comment", i.Key + "/" + c.Id, ("issueKey", i.Key), ("personId", c.Author?.AccountId),
            ("who", c.Author is { } a ? name(a) : null), ("at", c.Created), ("text", c.Text), ("pictures", Pictures(c, c.Text, []))))]);
    }

    public static string PictureRef(string issueKey, string attachmentId) => $"a-{issueKey}-{attachmentId}";

    /// <summary>The issue and attachment a picture's ref names; null for another kind of ref.</summary>
    public static (string IssueKey, string Id)? AttachmentOf(string reference) =>
        AttachmentRef().Match(reference) is { Success: true } m ? (m.Groups[1].Value, m.Groups[2].Value) : null;

    [GeneratedRegex(@"\Aa-([A-Z][A-Z0-9_]{0,30}-[0-9]{1,9})-([0-9]{1,18})\z")] private static partial Regex AttachmentRef();

    public static IReadOnlyList<PhoneRecord> Activity(IEnumerable<CrewEvent> newestFirst, Func<JiraUser, string> name) =>
        [.. ActivityFeed.Fold(newestFirst).Take(NewestActivity).Select(a =>
        {
            var e = a.Latest;
            JiraUser Named(JiraUser u) => u with { DisplayName = name(u) };
            var who = e.Actor ?? e.Member;
            var says = EventText.For(e with { Member = Named(e.Member), Actor = e.Actor is null ? null : Named(e.Actor) });
            return PhoneRecord.Of("activity", a.Key, ("issueKey", e.IssueKey), ("title", e.IssueKey.Length > 0 ? e.Summary : null), ("personId", who.AccountId),
                ("who", name(who)), ("text", e.IssueKey.Length > 0 ? says.Title : e.Summary), ("at", e.At));
        })];

    public static PhoneRecord Card(ActionCard c, string? personId) => PhoneRecord.Of("card", ActionTaken.TargetOf(c.IssueKey, c.Person), ("title", c.Action), ("why", c.Issue),
        ("issueKey", c.IssueKey), ("personId", personId), ("reply", c.Comment ?? c.Actions?.FirstOrDefault(a => a.Comment is { Length: > 0 })?.Comment));

    // ---- Ask Claude ------------------------------------------------------------------------------------------------

    private const string ChangeRole = "change", AgentRole = "agent", ReportRole = "report";

    /// <summary>A question Claude ended its answer with, while the thread waits for the person: its id is the turn's number.</summary>
    private static int? Asks(GitThread t)
    {
        if (t.State != GitThreadState.Waiting) return null;
        for (var i = t.Turns.Count - 1; i >= 0; i--)
            if (t.Turns[i].Role is ChatTurn.Claude or ChatTurn.User)
                return t.Turns[i] is { Role: ChatTurn.Claude, Error: null } turn && turn.Text.TrimEnd().EndsWith('?') ? i : null;
        return null;
    }

    /// <summary>
    /// The sentence for a permission that an answer, or an agent of it, waits for; null when none does. It's given on the PC
    /// only: what it allows (a command, a file) can't be shown whole on the phone, where paths and secrets are taken out.
    /// </summary>
    public static string? Waits(AgentRuns runs)
    {
        var agent = runs.Asks is null ? runs.All.FirstOrDefault(a => a.Asks is not null) : null;
        if ((runs.Asks ?? agent?.Asks) is not { What: { Length: > 0 } what }) return null;
        return $"{(agent is null ? "Claude" : agent.Name ?? agent.Title)} {char.ToLowerInvariant(what[0])}{what[1..]}. Answer it in Crew on your PC.";
    }

    /// <param name="link">The linked project it is about; <paramref name="project"/> is then its name.</param>
    /// <param name="waits">The permission its running answer waits for (<see cref="Waits"/>).</param>
    public static PhoneRecord Thread(GitThread t, string projectId, string project, string? model, Func<string?, string> safe, string? waits = null, string? link = null)
    {
        if (!t.IsWorking) waits = null; // it ended meanwhile
        var last = t.Turns.LastOrDefault(x => x.Role == ChatTurn.Claude);
        return PhoneRecord.Of("thread", t.Id, ("projectId", projectId), ("project", project), ("branch", t.Branch), ("title", safe(t.Title)),
            ("state", t.State switch { GitThreadState.Working => waits is null ? "working" : "asks", GitThreadState.Failed or GitThreadState.Stopped => "failed", GitThreadState.Waiting when Asks(t) is not null => "asks", _ => "done" }),
            ("status", safe(waits ?? t.Status)), ("since", t.Turns.LastOrDefault(x => x.IsUser)?.At ?? t.Created), ("updated", t.Updated), ("mode", last is null ? null : last.ReadOnly ? PhoneModes.ReadOnly : PhoneModes.Auto),
            ("model", t.Session is { Provider: { } p } s ? new ModelRef(p, s.Model).Id : model), ("link", link));
    }

    /// <summary>
    /// The thread's turns as the phone shows them: what the person asked and what Claude answered, with the changes that
    /// followed. The number is the turn's place in the thread, so it never changes.
    /// </summary>
    /// <param name="files">A commit's files, as <see cref="FileOf"/> says them (null: not known).</param>
    /// <param name="child">An agent's thread by its id: its commits belong to the answer that started it.</param>
    /// <param name="named">The files that go with the answer at a place in the thread (<see cref="PhoneFileList"/>).</param>
    public static IReadOnlyList<PhoneRecord> Turns(GitThread t, Func<string?, string> safe, Func<string, IReadOnlyList<PhoneFile>?> files, Func<string, GitThread?> child, Func<int, IReadOnlyList<PhoneTurnFile>>? named = null)
    {
        var asks = Asks(t);
        var list = new List<PhoneRecord>();
        for (var i = 0; i < t.Turns.Count; i++)
        {
            var turn = t.Turns[i];
            if (turn.Role is not (ChatTurn.User or ChatTurn.Claude or ReportRole)) continue;
            var changes = new List<JsonNode>();
            foreach (var (id, message, hash, undone) in ChangesOf(t, i, child))
            {
                var all = files(hash);
                changes.Add(PhoneRecord.Object(("id", id), ("title", safe(message.Split('\n')[0])), ("files", all?.Select(f => (JsonNode)FileOf(f))), ("added", all?.Sum(f => f.Added)), ("removed", all?.Sum(f => f.Removed)), ("undone", undone)));
            }
            JsonObject? ask = null;
            if (turn.Role == ChatTurn.Claude && turn.Text.TrimEnd().EndsWith('?') && turn.Error is null)
            {
                var answered = t.Turns.Skip(i + 1).Any(x => x.Role == ChatTurn.User);
                if (i == asks || answered)
                    ask = PhoneRecord.Object(("id", Number(i)), ("text", safe(LastQuestion(turn.Text))),
                        ("options", i == asks ? (t.Next ?? []).Select((o, n) => (JsonNode)PhoneRecord.Object(("id", Number(n)), ("title", safe(o)))) : null), ("answered", answered));
            }
            list.Add(PhoneRecord.Of("turn", $"{t.Id}/{i}", ("threadId", t.Id), ("n", i), ("by", turn.IsUser ? "me" : "claude"),
                ("text", safe(turn.IsUser ? AgentAttachments.Words(turn.Text) : turn.Text)), ("at", turn.At), ("steps", turn.Steps?.Select(s => safe(new WorkStep(s.Text, turn.At).Title))),
                ("seconds", turn.Steps is { Count: > 0 } done ? (int)Math.Round(done.Sum(s => s.Seconds)) : null), ("changes", changes),
                ("files", turn.IsUser ? null : named?.Invoke(i).Select(f => (JsonNode)PhoneFileList.Of(f, says: true))), ("ask", ask), ("done", true),
                ("error", turn.Error is null ? null : PhoneText.Error(safe(turn.Error)))));
        }
        return list;
    }

    /// <summary>The commits that followed the answer at <paramref name="i"/>, its agents' too.</summary>
    public static IEnumerable<(string Id, string Message, string Hash, bool Undone)> ChangesOf(GitThread t, int i, Func<string, GitThread?> child) =>
        After(t, i).SelectMany(x => x.Role == AgentRole ? child(x.Text)?.Turns.Where(y => y.Role == ChangeRole) ?? [] : x.Role == ChangeRole ? [x] : [])
            .Select(c => c.Plan is [var message, _, _, { Length: > 0 } hash, var outcome and ("committed" or "undone"), ..] ? (c.Text, message, hash, outcome == "undone") : default)
            .Where(c => c.hash is not null);

    /// <summary>What Crew put under the answer at <paramref name="i"/>.</summary>
    public static IEnumerable<ChatTurn> After(GitThread t, int i) =>
        t.Turns[i].Role == ChatTurn.Claude ? t.Turns.Skip(i + 1).TakeWhile(x => x.Role is not (ChatTurn.User or ChatTurn.Claude)) : [];

    /// <summary>
    /// The key of the turn a thread is writing; null when it writes none. It's the same after Crew was closed and the answer
    /// is picked up again: the thread got no turn since.
    /// </summary>
    public static string? WritingKey(GitThread t) => t.IsWorking ? $"{t.Id}/{t.Turns.Count}" : null;

    /// <summary>The turn being written: sent while a phone looks at it; the finished one takes its place.</summary>
    public static PhoneRecord Writing(GitThread t, string text, IEnumerable<string> steps, DateTimeOffset since, DateTimeOffset now, Func<string?, string> safe) =>
        PhoneRecord.Of("turn", $"{t.Id}/{t.Turns.Count}", ("threadId", t.Id), ("n", t.Turns.Count), ("by", "claude"), ("text", safe(text)), ("at", since),
            ("steps", steps.Select(s => safe(s))), ("seconds", (int)(now - since).TotalSeconds), ("done", false));

    /// <summary>The words an answer to Claude's question stands for; null when that question isn't open any more or has no such option.</summary>
    public static string? AnswerTo(GitThread t, string askId, string? option, string? text)
    {
        if (Asks(t) is not { } asks || Number(asks) != askId) return null;
        var picked = option is null ? null : int.TryParse(option, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n < (t.Next?.Count ?? 0) ? t.Next![n] : null;
        if (option is not null && picked is null) return null;
        return picked is null ? text : text is null ? picked : picked + "\n\n" + text;
    }

    private static string LastQuestion(string text)
    {
        var line = text.Split('\n').Select(l => l.Trim()).Last(l => l.Length > 0);
        return line.Length <= 400 ? line : line[^400..];
    }

    private static string Number(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);

    // ---- Pull requests ---------------------------------------------------------------------------------------------

    /// <summary>"owner/name" out of a pull request's address; the folder's name when it's not GitHub's.</summary>
    public static string RepoOf(PrDetails pr) => PrUrl().Match(pr.Pr.Url) is { Success: true } m ? m.Groups[1].Value : Path.GetFileName(pr.Repo.TrimEnd('\\', '/'));

    [GeneratedRegex(@"\Ahttps?://[^/]+/([A-Za-z0-9._-]+/[A-Za-z0-9._-]+)/pull/[0-9]+")] private static partial Regex PrUrl();

    public static string PrKey(PrDetails pr) => $"{RepoOf(pr)}#{pr.Pr.Number}";

    /// <param name="more">What only the PC knows of it: hidden, methods, method, run.</param>
    public static PhoneRecord Pr(PrDetails pr, IReadOnlyList<PrCheck>? checks, string? me, IEnumerable<string> merges, params (string, object?)[] more)
    {
        bool Me(string login) => me is not null && login.Equals(me, StringComparison.OrdinalIgnoreCase);
        var state = pr.State.ToLowerInvariant() is var s and ("merged" or "closed") ? s : "open";
        return PhoneRecord.Of("pr", PrKey(pr), [("repo", RepoOf(pr)), ("number", pr.Pr.Number), ("title", pr.Pr.Title), ("from", pr.Pr.Head), ("into", pr.Pr.Base), ("head", pr.HeadSha),
            ("who", pr.Pr.Author), ("draft", pr.Pr.Draft), ("state", state),
            ("checks", checks is null ? null : checks.Any(c => c.Failed) ? "failed" : checks.Any(c => c.State == PrCheck.Pending) ? "running" : checks.Any(c => c.State == PrCheck.Pass) ? "passed" : "none"),
            ("conflicts", pr.Mergeable == "CONFLICTING"),
            ("reviews", pr.Reviewers.Select(r => (JsonNode)PhoneRecord.Object(("who", r.Login), ("state", r.State switch
            {
                PrReviewState.Approved => "approved", PrReviewState.ChangesRequested => "changes", PrReviewState.Commented => "commented", PrReviewState.ReviewAgain => "again", _ => "waiting",
            })))),
            ("added", pr.Additions), ("removed", pr.Deletions), ("updated", pr.UpdatedAt),
            ("forMe", pr.Reviewers.Any(r => Me(r.Login) && r.State is PrReviewState.Pending or PrReviewState.ReviewAgain)), ("mine", Me(pr.Pr.Author)),
            ("merges", state == "open" ? merges : null), .. more]);
    }

    public static PhoneRecord PrText(string key, string? summary, IEnumerable<DiffFile> files, Func<DiffFile, string> reference, Func<string?, string> safe) => PhoneRecord.Of("prText", key,
        ("summary", safe(summary)), ("files", files.Select(f => (JsonNode)FileOf(new(reference(f), f.Path, f.Added, f.Removed)))));

    private static JsonObject FileOf(PhoneFile f) => PhoneRecord.Object(("ref", f.Ref), ("name", f.Name), ("folder", f.Folder), ("added", f.Added), ("removed", f.Removed));

    /// <summary>A file that holds secrets: its lines never leave the PC.</summary>
    public static bool IsSecretFile(string path) => SecretFile().IsMatch(path.Replace('\\', '/'));

    [GeneratedRegex(@"(?:\A|/)(?:\.env(?:\.[^/]*)?|[^/]*\.(?:pem|key|pfx|p12|jks|keystore|snk)|id_(?:rsa|dsa|ecdsa|ed25519)|\.npmrc|\.pypirc|\.netrc|credentials(?:\.json)?)\z", RegexOptions.IgnoreCase)]
    private static partial Regex SecretFile();

    /// <summary>A file's diff in hunks: 3 lines around each change, as git shows them.</summary>
    public static PhoneRecord Diff(string reference, string name, IReadOnlyList<DiffRow> rows, bool cut)
    {
        const int around = 3;
        // Side by side to one under the other: a run of changes is its old lines, then its new ones.
        var lines = new List<(char Kind, int? Old, int? New, string Text)>();
        for (var i = 0; i < rows.Count;)
        {
            if (rows[i].Kind == DiffKind.Same) { lines.Add((' ', rows[i].OldNo, rows[i].NewNo, rows[i].New ?? rows[i].Old ?? "")); i++; continue; }
            var start = i;
            while (i < rows.Count && rows[i].Kind != DiffKind.Same) i++;
            for (var j = start; j < i; j++) if (rows[j].OldNo is not null) lines.Add(('-', rows[j].OldNo, null, rows[j].Old ?? ""));
            for (var j = start; j < i; j++) if (rows[j].NewNo is not null) lines.Add(('+', null, rows[j].NewNo, rows[j].New ?? ""));
        }
        var hunks = new List<JsonNode>();
        for (var i = 0; i < lines.Count;)
        {
            if (lines[i].Kind == ' ') { i++; continue; }
            var from = Math.Max(0, i - around);
            var last = i;
            for (var j = i; j < lines.Count && j - last <= around * 2; j++) if (lines[j].Kind != ' ') last = j;
            var to = Math.Min(lines.Count - 1, last + around);
            var part = lines.GetRange(from, to - from + 1);
            int Count(char not) => part.Count(l => l.Kind != not);
            var head = $"@@ -{part.FirstOrDefault(l => l.Old is not null).Old ?? 0},{Count('+')} +{part.FirstOrDefault(l => l.New is not null).New ?? 0},{Count('-')} @@";
            hunks.Add(new JsonObject { ["head"] = head, ["lines"] = new JsonArray([.. part.Select(l => (JsonNode?)new JsonArray(l.Kind.ToString(), l.Old, l.New, l.Text))]) });
            i = to + 1;
        }
        return PhoneRecord.Of("diff", reference, ("name", name), ("hunks", hunks), ("cut", cut ? true : null));
    }

    // ---- Projects --------------------------------------------------------------------------------------------------

    /// <summary>The last lines of a run, without colour codes, secrets and local paths.</summary>
    public static PhoneRecord Output(string projectId, string text, DateTimeOffset at, Func<string?, string> safe) => PhoneRecord.Of("output", projectId,
        ("lines", safe(Ansi().Replace(text, "")).ReplaceLineEndings("\n").TrimEnd('\n').Split('\n').TakeLast(OutputLines).Select(l => string.Concat(l.Where(c => c == '\t' || !char.IsControl(c))).TrimEnd())), ("at", at));

    [GeneratedRegex(@"\x1b(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1b]*(?:\x07|\x1b\\)|[@-Z\\-_])")] private static partial Regex Ansi();

    // ---- Teams -----------------------------------------------------------------------------------------------------

    public static string Clock(ClockState s) => s switch { ClockState.In => "in", ClockState.Break => "break", _ => "out" };

    public static PhoneRecord Person(string id, string name, TeamClock? clock, bool canChat) => PhoneRecord.Of("person", id, ("name", name), ("state", clock is null ? null : Clock(clock.State)),
        ("since", clock is null || clock.Since == default ? null : clock.Since), ("place", clock?.Place), ("canChat", canChat));

    public static PhoneRecord Chat(ChatThread c, string? me, Func<ChatPerson, string> personId) => PhoneRecord.Of("chat", c.Id, ("name", c.Title), ("group", c.Kind == ChatKind.Group),
        ("personIds", c.Members.Select(personId)), ("last", c.Last is { } p ? p.Text.Length > 0 ? Cut(p.Text, 300) : p.Pictures is { Count: > 0 } ? "Picture" : p.Files.FirstOrDefault()?.Name : null),
        ("lastWho", c.Last is { } l ? l.Mine ? me : l.FromName : null), ("at", c.Last?.At ?? c.Updated), ("unread", c.Unread));

    public static PhoneRecord Message(ChatPost m, Func<string, string> personId, IEnumerable<string> issueKeys, string? requestId) => PhoneRecord.Of("message", m.ChatId + "/" + m.Id, ("chatId", m.ChatId),
        ("personId", personId(m.FromId)), ("who", m.FromName), ("mine", m.Mine), ("at", m.At), ("text", m.Pictures is { Count: > 0 } ? m.Text.Replace("[image]", "").Trim() : m.Text), // each picture is shown itself
        ("pictures", (m.Pictures ?? []).Select(p => (JsonNode)PhoneRecord.Object(("ref", "c-" + p.Key), ("w", p.Width > 0 ? p.Width : null), ("h", p.Height > 0 ? p.Height : null)))),
        ("files", m.Files.Select(f => (JsonNode)PhoneRecord.Object(("name", f.Name)))), ("issueKeys", issueKeys), ("requestId", requestId));

    public static PhoneRecord Meeting(CalendarEvent e) => PhoneRecord.Of("meeting", e.Id, ("title", e.Title), ("from", e.Start), ("to", e.End), ("allDay", e.IsAllDay), ("by", e.Organizer?.Name),
        ("people", e.Attendees.Where(a => a.Type != "resource").Select(a => a.Name.Length > 0 ? a.Name : a.Email)), ("place", e.Location), ("text", e.BodyPreview), ("join", e.JoinUrl),
        ("answer", e.IsOrganizer ? "organizer" : e.MyResponse switch
        {
            MeetingResponse.Accepted => "accepted", MeetingResponse.Tentative => "maybe", MeetingResponse.Declined => "declined", MeetingResponse.Organizer => "organizer", _ => "none",
        }), ("cancelled", e.IsCancelled));

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..(char.IsHighSurrogate(text[max - 1]) ? max - 1 : max)] + "…";
}
