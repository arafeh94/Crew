using System.Globalization;
using System.Text.RegularExpressions;
using Crew.Core.Settings;

namespace Crew.Core.Teams;

/// <summary>What a piece of a message is, as the chat view draws it.</summary>
public enum ChatSpanKind { Text, Mention, Issue, Link, Code }

/// <summary>
/// A piece of a message's text: plain words, an @mention (drawn bold), an issue key or a Jira link to one (opens the
/// issue in Crew; <see cref="Value"/> is the key), a web address (<see cref="Value"/> is the address), or a place in
/// code, "@repo.branch.path:line" (<see cref="Code"/>).
/// </summary>
public record ChatSpan(ChatSpanKind Kind, string Text, string? Value = null, ChatCodeRef? Code = null);

/// <summary>
/// The words and order of Crew's chat view (the title bar's chats and the Chats tab), apart from drawing them: times
/// in the list and over the messages, the list's one-line previews, which messages run together under one name,
/// people's clock state as presence, @mentions and #issue keys in the box, and a message's pieces (mentions, keys,
/// links).
/// </summary>
public static partial class ChatView
{
    /// <summary>What a file is, by its ending, in a word or two for its card ("Spreadsheet", "PDF").</summary>
    public static string FileKind(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".xls" or ".xlsx" or ".xlsm" or ".csv" => "Spreadsheet",
        ".doc" or ".docx" or ".rtf" or ".odt" => "Document",
        ".ppt" or ".pptx" => "Presentation",
        ".pdf" => "PDF",
        ".zip" or ".7z" or ".rar" or ".gz" or ".tar" => "Archive",
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".svg" => "Picture",
        ".mp4" or ".mov" or ".mkv" or ".webm" or ".avi" => "Video",
        ".mp3" or ".wav" or ".m4a" or ".ogg" => "Audio",
        ".txt" or ".md" or ".log" => "Text",
        { Length: > 1 } other => other[1..].ToUpperInvariant() + " file",
        _ => "File",
    };

    /// <summary>A size in words: "240 KB", "61 MB".</summary>
    public static string Size(long bytes) => bytes < 1024 * 1024
        ? $"{Math.Max(1, (bytes + 512) / 1024)} KB" : bytes < 10 * 1024 * 1024
        ? $"{bytes / 1048576.0:0.#} MB" : $"{(bytes + 524288) / 1048576} MB";

    /// <summary>How far a file has gone: "Sending · 38 of 61 MB".</summary>
    public static string Sending(long sent, long total)
    {
        var (unit, name) = total < 1024 * 1024 ? (1024L, "KB") : (1048576L, "MB");
        var all = Math.Max(1, (total + unit / 2) / unit);
        return $"Sending · {Math.Min(all, sent / unit)} of {all} {name}";
    }

    private static readonly CultureInfo En = CultureInfo.InvariantCulture;

    /// <summary>Messages from one person this close together run under one name and one time.</summary>
    public static readonly TimeSpan RunGap = TimeSpan.FromMinutes(5);

    private static DateTimeOffset Local(DateTimeOffset at, TimeZoneInfo? zone) => TimeZoneInfo.ConvertTime(at, zone ?? TimeZoneInfo.Local);

    /// <summary>A time on the clock: "9:41", "16:05".</summary>
    public static string Clock(DateTimeOffset at, TimeZoneInfo? zone = null) => Local(at, zone).ToString("H:mm", En);

    /// <summary>
    /// A chat's time in the list: "now" in the first minute, "5m" in the first hour, the clock later today, then
    /// "Yesterday", the weekday this week ("Mon"), the date this year ("12 Dec"), and the year before that.
    /// </summary>
    public static string ListTime(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        var ago = now - at;
        if (ago < TimeSpan.FromMinutes(1)) return "now";
        if (ago < TimeSpan.FromHours(1)) return ((int)ago.TotalMinutes).ToString(En) + "m";
        var (day, today) = (Local(at, zone).Date, Local(now, zone).Date);
        if (day == today) return Clock(at, zone);
        if (day == today.AddDays(-1)) return "Yesterday";
        if (day > today.AddDays(-7)) return day.ToString("ddd", En);
        return day.ToString(day.Year == today.Year ? "d MMM" : "d MMM yyyy", En);
    }

    /// <summary>The line over a day's messages: "Today", "Yesterday", the weekday this week, else the date.</summary>
    public static string Day(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        var (day, today) = (Local(at, zone).Date, Local(now, zone).Date);
        if (day == today) return "Today";
        if (day == today.AddDays(-1)) return "Yesterday";
        if (day > today.AddDays(-7) && day < today) return day.ToString("dddd", En);
        return day.ToString(day.Year == today.Year ? "dddd d MMMM" : "d MMMM yyyy", En);
    }

    /// <summary>Whether two times are on different days (a day line goes between their messages).</summary>
    public static bool NewDay(DateTimeOffset? before, DateTimeOffset at, TimeZoneInfo? zone = null) =>
        before is not { } b || Local(b, zone).Date != Local(at, zone).Date;

    /// <summary>
    /// Whether a message starts a new run (its sender's name and face show): the first message, another sender, a new
    /// day, or more than <see cref="RunGap"/> after the one before. Messages oldest first.
    /// </summary>
    public static bool StartsRun(ChatPost? before, ChatPost post, TimeZoneInfo? zone = null) =>
        before is null || before.FromId != post.FromId || post.At - before.At > RunGap || NewDay(before.At, post.At, zone)
        || before.Meeting is not null || post.Meeting is not null;

    /// <summary>
    /// The line under a run's last message: the time, with the sender's first name before it in a group when it's not
    /// the user's ("Layla · 9:41"), and "edited" after an edit.
    /// </summary>
    public static string Meta(ChatPost post, bool group, TimeZoneInfo? zone = null)
    {
        var time = Clock(post.At, zone) + (post.Edited ? " · edited" : "");
        return group && !post.Mine && FirstName(post.FromName) is { Length: > 0 } name ? $"{name} · {time}" : time;
    }

    /// <summary>
    /// "Layla" from "Layla Hammoud" ("Layla" from "Hammoud, Layla"), and from a login-like name ("Layla.Hammoud",
    /// "layla_hammoud", "layla.hammoud@corp.com": <see cref="Readable"/>).
    /// </summary>
    public static string FirstName(string? name)
    {
        name = Readable(name);
        if (name.Contains(',')) name = name.Split(',', 2, StringSplitOptions.TrimEntries)[1];
        return name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
    }

    /// <summary>
    /// A name as people read it: a login-like name (no space; dots or underscores between its words, or an email)
    /// becomes words with capitals ("Lamia.Eid" and "lamia.eid@corp.com": "Lamia Eid"). Any other name is kept as it is.
    /// </summary>
    public static string Readable(string? name)
    {
        var n = name?.Trim() ?? "";
        if (n.Length == 0 || n.Contains(' ') || n.Contains(',')) return n;
        var at = n.IndexOf('@');
        if (at > 0) n = n[..at];
        var words = n.Split(['.', '_'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || (words.Length == 1 && at <= 0)) return n;
        return string.Join(' ', words.Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
    }

    /// <summary>
    /// What a message says in one line: its text on one line, else its file ("report.pdf", "report.pdf and 2 more"),
    /// a meeting's title, or "Message deleted".
    /// </summary>
    public static string Summary(ChatPost post)
    {
        if (post.Deleted) return "Message deleted";
        if (post.Meeting is not null) return "Meeting: " + MeetingTitle(post);
        var pictures = Regex.Count(post.Text, @"\[image\]");
        var text = OneLine(post.Text.Replace("[image]", " "));
        if (text.Length > 0) return text;
        if (pictures > 0 || post.Pictures is { Count: > 0 }) return Math.Max(pictures, post.Pictures?.Count ?? 0) is > 1 and var n ? $"{n} pictures" : "Picture";
        return post.Files.Count switch
        {
            0 => "Message",
            1 => post.Files[0].Name,
            _ => $"{post.Files[0].Name} and {post.Files.Count - 1} more",
        };
    }

    /// <summary>
    /// A chat's line in the list: its newest message, "You: …" when it's the user's, "Omar: …" in a group; Teams' own
    /// event when that is newest ("Call · 12 min"); "No messages yet" for an empty chat.
    /// </summary>
    public static string Preview(ChatThread chat)
    {
        if (chat.Last is not { } last) return chat.LastEvent?.Text ?? "No messages yet";
        var text = Summary(last);
        if (last.Mine) return "You: " + text;
        return chat.Kind == ChatKind.Group && FirstName(last.FromName) is { Length: > 0 } name ? $"{name}: {text}" : text;
    }

    /// <summary>Text on one line: line breaks as spaces, runs of spaces as one, at most <paramref name="max"/> characters.</summary>
    public static string OneLine(string? text, int max = 160)
    {
        var line = Spaces().Replace(text ?? "", " ").Trim();
        return line.Length <= max ? line : line[..(max - 1)].TrimEnd() + "…";
    }

    /// <summary>
    /// A meeting post's title: its first line, without the join link ("Release crew", "Mohamad Arafeh and Layla
    /// Hammoud"); "Teams meeting" when it has no words of its own.
    /// </summary>
    public static string MeetingTitle(ChatPost post)
    {
        foreach (var raw in post.Text.Split('\n'))
        {
            var line = Url().Replace(raw, "").Replace("()", "").Trim();
            if (line.Length == 0 || line.Equals("Join the meeting", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("Join the meeting", StringComparison.OrdinalIgnoreCase)) continue;
            return OneLine(line, 80);
        }
        return "Teams meeting";
    }

    /// <summary>
    /// Who started a meeting, for its card: "You started it · 10:02", "Omar started it · 10:15".
    /// </summary>
    public static string StartedBy(ChatPost post, TimeZoneInfo? zone = null) =>
        $"{(post.Mine ? "You" : FirstName(post.FromName) is { Length: > 0 } n ? n : "Someone")} started it · {Clock(post.At, zone)}";

    /// <summary>The bar over a chat while a call goes on: "Omar started it · 10:15" (the user: "You started it").</summary>
    public static string LiveLine(ChatCall call, string? myId, TimeZoneInfo? zone = null) =>
        $"{(call.ById == myId ? "You" : FirstName(call.ByName) is { Length: > 0 } n ? n : "Someone")} started it · {Clock(call.At, zone)}";

    /// <summary>A meeting going on: the list's and the bar's words for it.</summary>
    public const string LiveWords = "Meeting in progress";

    /// <summary>
    /// The meeting post a call going on belongs to: the newest one posted from <see cref="MeetingLead"/> before the
    /// call started to <see cref="MeetingSlack"/> after it (the post can come a moment after Teams' "call started").
    /// Null when no call goes on or none was posted near it (a call started in Teams): then no card says
    /// "In progress". A guess: Teams' events don't say which meeting a call is.
    /// </summary>
    public static ChatPost? LiveMeetingPost(IEnumerable<ChatPost> posts, ChatCall? live) =>
        live is null ? null
        : posts.Where(p => p.Meeting is not null && !p.Deleted && p.At >= live.At - MeetingLead && p.At <= live.At + MeetingSlack)
            .MaxBy(p => p.At);

    /// <summary>How long before a call's start its meeting may have been posted (Crew's start at once, an hour on paper).</summary>
    public static readonly TimeSpan MeetingLead = TimeSpan.FromHours(1);

    /// <summary>How long after a call's start its meeting post may still come.</summary>
    public static readonly TimeSpan MeetingSlack = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Where Join goes for the call going on in a chat: its meeting's join link when one was posted for it, else the
    /// chat in Teams (where the call shows its own Join).
    /// </summary>
    public static string? JoinTarget(IEnumerable<ChatPost> posts, ChatThread chat, ChatCall? live) =>
        LiveMeetingPost(posts, live)?.Meeting?.JoinUrl ?? chat.WebUrl;

    // ---- Presence: the Teams time clock (Shifts) as each person's state ----

    /// <summary>A person's clock today, by their Microsoft user id (the chat member's id is the clock's); null when the clock doesn't have them.</summary>
    public static TeamClock? ClockOf(string? userId, IReadOnlyList<TeamClock> team) =>
        userId is null ? null : team.FirstOrDefault(c => c.UserId.Equals(userId, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A person's state in words: "Online · Office since 9:12", "Online since 9:12" (no place), "On break since 10:40",
    /// "Offline"; "" when the clock doesn't have them.
    /// </summary>
    /// <summary>
    /// Whether a GitHub <paramref name="login"/> is <paramref name="name"/>'s: it holds their first and last names as
    /// words ("aya-shabal", "mohammad-md-ahmad" for Mohammad Ahmad). Crew has no link from a person to their login, so a
    /// single name never counts.
    /// </summary>
    public static bool IsLoginOf(string login, string? name)
    {
        var names = (name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (names.Length < 2 || login.Length == 0) return false;
        var words = login.Split(['-', '_', '.'], StringSplitOptions.RemoveEmptyEntries);
        bool Has(string n) => words.Any(w => w.Equals(n, StringComparison.OrdinalIgnoreCase));
        return Has(names[0]) && Has(names[^1]);
    }

    /// <summary>Teams' link that starts a call with <paramref name="email"/> (a video call with <paramref name="video"/>).</summary>
    public static string CallLink(string email, bool video) =>
        "https://teams.microsoft.com/l/call/0/0?users=" + Uri.EscapeDataString(email) + (video ? "&withVideo=true" : "");

    public static string PresenceLine(TeamClock? clock, TimeZoneInfo? zone = null)
    {
        if (clock is null) return "";
        var since = clock.Since == DateTimeOffset.MinValue ? "" : " since " + Clock(clock.Since, zone);
        return clock.State switch
        {
            ClockState.In => (clock.Place is { Length: > 0 } place ? "Online · " + place : "Online") + since,
            ClockState.Break => "On break" + since,
            _ => "Offline",
        };
    }

    /// <summary>How many of these people are clocked in (on a break doesn't count).</summary>
    public static int Online(IEnumerable<ChatPerson> people, IReadOnlyList<TeamClock> team) =>
        people.Count(p => ClockOf(p.UserId, team)?.State == ClockState.In);

    /// <summary>Whether the clock knows any of these people (else a view says nothing about who's online).</summary>
    public static bool Known(IEnumerable<ChatPerson> people, IReadOnlyList<TeamClock> team) =>
        people.Any(p => ClockOf(p.UserId, team) is not null);

    /// <summary>
    /// The line under a chat's name: a one-to-one chat's person's state (<see cref="PresenceLine"/>); a group's members
    /// by first name ("Layla, Omar, Sara +2") and, when the clock knows them, " · 2 online".
    /// </summary>
    public static string Subtitle(ChatThread chat, IReadOnlyList<TeamClock> team, TimeZoneInfo? zone = null)
    {
        if (chat.Kind == ChatKind.OneOnOne) return PresenceLine(ClockOf(chat.With?.UserId, team), zone);
        var names = chat.Members.Select(m => FirstName(m.Name)).Where(n => n.Length > 0).ToList();
        var who = names.Count <= 3 ? string.Join(", ", names) : string.Join(", ", names.Take(3)) + $" +{names.Count - 3}";
        return Known(chat.Members, team) ? $"{who} · {Online(chat.Members, team)} online" : who;
    }

    /// <summary>
    /// A group's head count for its details: "4 people · 2 online" (the user counted), without the online part when the
    /// clock knows none of them.
    /// </summary>
    public static string HeadCount(ChatThread chat, IReadOnlyList<TeamClock> team, bool meOnline)
    {
        var people = chat.Members.Count + 1;
        var line = $"{people} people";
        if (!Known(chat.Members, team)) return line;
        return $"{line} · {Online(chat.Members, team) + (meOnline ? 1 : 0)} online";
    }

    /// <summary>
    /// A group's members in the details' order: in, on a break, out, then those the clock doesn't have; by name within
    /// each.
    /// </summary>
    public static IReadOnlyList<ChatPerson> MembersOrder(IEnumerable<ChatPerson> members, IReadOnlyList<TeamClock> team) =>
        members.OrderBy(m => ClockOf(m.UserId, team)?.State switch { ClockState.In => 0, ClockState.Break => 1, ClockState.Out => 2, _ => 3 })
            .ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>
    /// New chat's line under the faces: who it will be with ("Pick people", "One to one with Layla", "2 people with you").
    /// </summary>
    public static string NewChatLine(IReadOnlyList<string> names) => names.Count switch
    {
        0 => "Pick people",
        1 => "One to one with " + FirstName(names[0]),
        _ => $"{names.Count} people with you",
    };

    /// <summary>
    /// The message box's placeholder for who a message goes to: "Message Layla" for one person, "Message Release crew"
    /// for a named group, else "Message group" ("Message" for no one yet).
    /// </summary>
    public static string ComposeHint(IReadOnlyList<string> names, string? groupName = null) => names.Count switch
    {
        0 => "Message",
        1 => FirstName(names[0]) is { Length: > 0 } first ? "Message " + first : "Message",
        _ => groupName?.Trim() is { Length: > 0 } named ? "Message " + named : "Message group",
    };

    /// <summary>The message box's placeholder in a chat (<see cref="ComposeHint(IReadOnlyList{string}, string?)"/>).</summary>
    public static string ComposeHint(ChatThread chat) => chat.Kind == ChatKind.OneOnOne
        ? ComposeHint(chat.With is { } with ? [with.Name] : [])
        : chat.Topic?.Trim() is { Length: > 0 } named ? "Message " + named : "Message group";

    /// <summary>
    /// The one-to-one chat the user already has with a Jira person (New chat with one person picked shows it, as Teams
    /// does): its member matched as <see cref="JiraOf"/> matches. Null when there is none yet.
    /// </summary>
    public static ChatThread? OneOnOneWith(IEnumerable<ChatThread> chats, string accountId, IReadOnlyList<TeamMember> team, Func<string, string?> emailOf) =>
        Ordered(chats.Where(c => c.Kind == ChatKind.OneOnOne && c.With is not null))
            .FirstOrDefault(c => JiraOf(c.With!, team, emailOf)?.AccountId == accountId);

    /// <summary>
    /// A person's issues as the board shows them grouped by status (<see cref="Board.BoardGrouping.ByStatus"/>), the
    /// latest change first in each: the open issues assigned to <paramref name="accountId"/>.
    /// </summary>
    public static IReadOnlyList<Board.BoardGrouping.Group> IssuesOf(IEnumerable<Jira.JiraIssue> open, string accountId) =>
        Board.BoardGrouping.ByStatus(open.Where(i => i.Assignee?.AccountId == accountId).OrderByDescending(i => i.Updated));

    // ---- The box: @mentions and #issues ----

    /// <summary>
    /// The word each member is @mentioned by: their first name, or their whole name when another member has the same
    /// first name. By user id.
    /// </summary>
    public static Dictionary<string, string> MentionNames(IReadOnlyList<ChatPerson> members)
    {
        var first = members.ToDictionary(m => m.UserId, m => FirstName(m.Name) is { Length: > 0 } f ? f : m.Name.Trim());
        var clash = first.Values.GroupBy(v => v, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return members.ToDictionary(m => m.UserId, m => clash.Contains(first[m.UserId]) ? m.Name.Trim() : first[m.UserId]);
    }

    /// <summary>
    /// The members a message mentions: each whose @word (<see cref="MentionNames"/>) is in the text, not inside a word
    /// or an email, as the person with that word for a name (the mention Teams shows). In the order they come.
    /// </summary>
    public static IReadOnlyList<ChatPerson> Mentioned(string text, IReadOnlyList<ChatPerson> members)
    {
        var words = MentionNames(members);
        var found = new List<(int At, ChatPerson Person)>();
        foreach (var m in members)
        {
            var word = words[m.UserId];
            if (word.Length == 0) continue;
            var at = MentionAt(text, word);
            if (at >= 0) found.Add((at, m with { Name = word }));
        }
        return found.OrderBy(f => f.At).Select(f => f.Person).ToList();
    }

    /// <summary>Where "@word" first stands in the text on its own (not inside a word or an email), or -1.</summary>
    private static int MentionAt(string text, string word)
    {
        var from = 0;
        while (from < text.Length)
        {
            var at = text.IndexOf("@" + word, from, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return -1;
            var end = at + 1 + word.Length;
            var before = at == 0 || !char.IsLetterOrDigit(text[at - 1]);
            var after = end >= text.Length || !char.IsLetterOrDigit(text[end]);
            if (before && after) return at;
            from = at + 1;
        }
        return -1;
    }

    /// <summary>
    /// Whether the character just typed before the caret is a "#" that starts a word (the start, or after a space or
    /// an opening bracket): the box then offers issues.
    /// </summary>
    public static bool HashTyped(string text, int caret) =>
        caret > 0 && caret <= text.Length && text[caret - 1] == '#'
        && (caret == 1 || char.IsWhiteSpace(text[caret - 2]) || text[caret - 2] is '(' or '[');

    /// <summary>
    /// Puts an issue in the box as "#PROJ-12" (so it gets a card): in place of the "#" at <paramref name="hash"/> when there is one, else at
    /// <paramref name="caret"/>, with a space after it unless one follows. Returns the text and where the caret goes.
    /// </summary>
    public static (string Text, int Caret) PutKey(string text, int caret, string key, int? hash = null)
    {
        caret = Math.Clamp(caret, 0, text.Length);
        int start = caret, end = caret;
        if (hash is { } h && h >= 0 && h < text.Length && text[h] == '#') (start, end) = (h, h + 1);
        var before = text[..start];
        var after = text[end..];
        var lead = before.Length > 0 && !char.IsWhiteSpace(before[^1]) && before[^1] is not '(' and not '[' ? " " : "";
        var trail = after.Length > 0 && char.IsWhiteSpace(after[0]) ? "" : " ";
        var put = lead + "#" + key + trail;
        return (before + put + after, before.Length + put.Length + (trail.Length == 0 && after.Length > 0 ? 1 : 0));
    }

    // ---- A message's pieces ----

    /// <summary>
    /// A message's text in pieces for drawing: @mentions of <paramref name="mentions"/> (by the words shown for them),
    /// web addresses (a Jira link to an issue counts as that issue), issue keys of <paramref name="projects"/>
    /// (any project's when none are given), and the words between. A link written "text (url)" whose text is the issue
    /// key keeps one piece: the key. With <paramref name="repos"/>, "@repo.branch.path:line" is a place in code
    /// (<see cref="ChatRefs.Spots"/>).
    /// </summary>
    public static IReadOnlyList<ChatSpan> Spans(string? text, IReadOnlyList<ChatMention>? mentions = null, IEnumerable<string>? projects = null,
        IReadOnlyList<string>? repos = null, Func<string, IReadOnlyList<string>?>? branchesOf = null)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var projectList = projects?.ToList();
        var marks = new List<(int Start, int Length, ChatSpan Span)>();
        bool Free(int start, int length) => marks.All(m => start + length <= m.Start || start >= m.Start + m.Length);

        // Web addresses first: a Jira issue link becomes the issue.
        foreach (Match m in Url().Matches(text))
        {
            var url = m.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '\'', '"');
            if (url.Length == 0) continue;
            var key = JiraKey(url, projectList);
            // "INSTRUCT-12 (https://…/browse/INSTRUCT-12)": the words before already say the key; the link goes.
            var start = m.Index;
            var length = url.Length;
            if (key is not null && start >= 2 && text[start - 1] == '(' && start + length < text.Length && text[start + length] == ')'
                && text[..(start - 1)].TrimEnd().EndsWith(key, StringComparison.OrdinalIgnoreCase))
            {
                var open = text.LastIndexOf('(', start);
                var from = open > 0 && text[open - 1] == ' ' ? open - 1 : open;
                marks.Add((from, start + length + 1 - from, new ChatSpan(ChatSpanKind.Text, "", null)));
                continue;
            }
            marks.Add((start, length, key is null ? new ChatSpan(ChatSpanKind.Link, url, url) : new ChatSpan(ChatSpanKind.Issue, key, key)));
        }

        // Mentions: "@Name" as the message shows it.
        foreach (var mention in mentions ?? [])
        {
            var word = mention.Text.Trim();
            if (word.Length == 0) continue;
            var from = 0;
            while (from < text.Length)
            {
                var at = text.IndexOf("@" + word, from, StringComparison.OrdinalIgnoreCase);
                if (at < 0) break;
                if (Free(at, word.Length + 1))
                {
                    marks.Add((at, word.Length + 1, new ChatSpan(ChatSpanKind.Mention, text.Substring(at, word.Length + 1), mention.UserId)));
                    break;
                }
                from = at + 1;
            }
        }

        // Places in code, before the keys a path may hold.
        if (repos is { Count: > 0 })
            foreach (var (start, length, code) in ChatRefs.Spots(text, repos, branchesOf ?? (_ => null)))
                if (Free(start, length)) marks.Add((start, length, new ChatSpan(ChatSpanKind.Code, text.Substring(start, length), null, code)));

        // Issue keys in the words.
        foreach (var (start, length, key) in ChatText.IssueKeySpots(text, projectList))
        {
            // "#PROJ-12": the "#" goes with the key (it asks for a card, KeysOf).
            var from = start > 0 && HashTyped(text, start) ? start - 1 : start;
            var size = start + length - from;
            if (Free(from, size)) marks.Add((from, size, new ChatSpan(ChatSpanKind.Issue, text.Substring(from, size), key)));
        }

        var spans = new List<ChatSpan>();
        var pos = 0;
        foreach (var (start, length, span) in marks.OrderBy(m => m.Start))
        {
            if (start < pos) continue;
            if (start > pos) Add(spans, text[pos..start]);
            if (span.Kind != ChatSpanKind.Text) spans.Add(span);
            pos = start + length;
        }
        if (pos < text.Length) Add(spans, text[pos..]);
        return spans;

        static void Add(List<ChatSpan> to, string words)
        {
            if (words.Length == 0) return;
            if (to.Count > 0 && to[^1].Kind == ChatSpanKind.Text) to[^1] = to[^1] with { Text = to[^1].Text + words };
            else to.Add(new ChatSpan(ChatSpanKind.Text, words));
        }
    }

    /// <summary>The issue a Jira link points at ("…/browse/PROJ-12", "…?selectedIssue=PROJ-12"), else null.</summary>
    public static string? JiraKey(string url, IReadOnlyList<string>? projects = null)
    {
        var m = JiraLink().Match(url);
        if (!m.Success) return null;
        var key = (m.Groups[1].Success ? m.Groups[1] : m.Groups[2]).Value.ToUpperInvariant();
        return projects is { Count: > 0 } && !projects.Any(p => key.StartsWith(p.Trim().ToUpperInvariant() + "-", StringComparison.Ordinal)) ? null : key;
    }

    /// <summary>
    /// The issues a chat shares, newest message first, each once (the details pane's "In this chat"): those of
    /// <paramref name="projects"/> written "#PROJ-12" (<see cref="KeysOf"/>).
    /// </summary>
    public static IReadOnlyList<string> KeysIn(IEnumerable<ChatPost> posts, IEnumerable<string>? projects = null)
    {
        var projectList = projects?.ToList();
        var keys = new List<string>();
        foreach (var post in posts.OrderByDescending(p => p.At))
            foreach (var key in KeysOf(post, projectList))
                if (!keys.Contains(key)) keys.Add(key);
        return keys;
    }

    /// <summary>
    /// The issues a message shares as "#PROJ-12", each once, in order (the cards under it). A bare key or a Jira link is
    /// only a link in the text: a pasted log or JSON full of keys gets no cards.
    /// </summary>
    public static IReadOnlyList<string> KeysOf(ChatPost post, IEnumerable<string>? projects = null) =>
        Spans(post.Text, null, projects).Where(s => s.Kind == ChatSpanKind.Issue && s.Text.StartsWith('#')).Select(s => s.Value!).Distinct().ToList();

    // ---- People ----

    /// <summary>
    /// The Jira person a chat member is, among the team in Settings: by email (<paramref name="emailOf"/> gives a Jira
    /// person's, when Jira shows it), else by name as the people dropdowns match (<see cref="TeamsNames.Find"/>).
    /// Null when no one, or more than one, matches by name.
    /// </summary>
    public static TeamMember? JiraOf(ChatPerson person, IReadOnlyList<TeamMember> team, Func<string, string?> emailOf)
    {
        if (person.Email?.Trim() is { Length: > 0 } mail
            && team.FirstOrDefault(m => emailOf(m.AccountId)?.Trim().Equals(mail, StringComparison.OrdinalIgnoreCase) == true) is { } byMail)
            return byMail;
        var me = new TeamsPerson(person.UserId, person.Name, person.Email is { Length: > 0 } e ? [e] : []);
        var hits = team.Where(m => TeamsNames.Find(m.DisplayName, emailOf(m.AccountId), [me]) is not null).ToList();
        return hits.Count == 1 ? hits[0] : null;
    }

    /// <summary>
    /// The list's order: the chats newest first (Teams' own last change, or the newest message when that is later),
    /// unread or not.
    /// </summary>
    public static IReadOnlyList<ChatThread> Ordered(IEnumerable<ChatThread> chats) =>
        chats.OrderByDescending(c => c.Last?.At > c.Updated ? c.Last.At : c.Updated).ThenBy(c => c.Id, StringComparer.Ordinal).ToList();

    /// <summary>The chats whose name, members or newest message has <paramref name="query"/> in it (all of them for none).</summary>
    public static IReadOnlyList<ChatThread> Search(IReadOnlyList<ChatThread> chats, string? query)
    {
        var q = query?.Trim() ?? "";
        if (q.Length == 0) return chats;
        return chats.Where(c => c.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
            || c.Members.Any(m => m.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
            || (c.Last?.Text.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"https?://[^\s<>""]+", RegexOptions.IgnoreCase)]
    private static partial Regex Url();

    [GeneratedRegex(@"/browse/([A-Z][A-Z0-9_]+-\d+)\b|[?&]selectedIssue=([A-Z][A-Z0-9_]+-\d+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex JiraLink();
}
