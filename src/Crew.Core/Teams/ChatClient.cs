using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Crew.Core.Teams;

/// <summary>
/// Someone in a Teams chat. <paramref name="UserId"/> is the person's Microsoft Entra (Azure AD) object id: the same
/// id the Teams time clock gives (<see cref="TeamClock.UserId"/>, <see cref="Member.UserId"/>), so a chat member and
/// their clock state match by it.
/// </summary>
public record ChatPerson(string UserId, string Name, string? Email = null);

/// <summary>A file sent in a message (Teams keeps it in OneDrive or SharePoint): its name and address.</summary>
public record ChatFile(string Name, string Url);

/// <summary>A person @mentioned in a message: their user id and the words shown for them.</summary>
public record ChatMention(string UserId, string Text);

/// <summary>A Teams meeting link in a message: the join address, who posted it and when.</summary>
public record ChatMeeting(string JoinUrl, string ById, string ByName, DateTimeOffset At);

/// <summary>
/// One of Teams' own call events in a chat (chatMessage.eventDetail): a call, meeting or screen share that started
/// or ended, with the call's id and who started it.
/// </summary>
public record ChatCallEvent(string CallId, string Kind, bool Started, string ById, string ByName, DateTimeOffset At);

/// <summary>A call or meeting going on in a chat, as Teams' events say: its kind (call, meeting, screenShare), who started it, when.</summary>
public record ChatCall(string CallId, string Kind, string ById, string ByName, DateTimeOffset At);

public enum ChatKind { OneOnOne, Group }

/// <summary>
/// One message of a Teams chat as plain text (<see cref="ChatText.Plain"/>): who sent it (user id and name), when,
/// whether it is the signed-in user's, who it mentions, the Teams meeting it links to, and when it last changed (an
/// edit, a reaction, a deletion: the open chat's check follows that). A deleted message comes only from
/// <see cref="ChatClient.ChangesAsync"/>, with no text, so a view can take it away.
/// </summary>
public record ChatPost(string Id, string ChatId, string FromId, string FromName, DateTimeOffset At, string Text, bool Mine,
    DateTimeOffset Modified, IReadOnlyList<ChatFile> Files, IReadOnlyList<ChatMention> Mentions, bool MentionsMe = false,
    ChatMeeting? Meeting = null, bool Edited = false, bool Deleted = false, string? Copy = null,
    string? Markup = null, IReadOnlyList<ChatPicture>? Pictures = null)
{
    /// <summary>What the bubble draws: the text with its formatting (<see cref="Markup"/>, kept only when it differs from <see cref="Text"/>).</summary>
    public string Body => Markup ?? Text;
}

/// <summary>
/// One of Teams' own events in a chat, in words: a call or meeting that ended (with how long), started, someone added
/// or removed, the chat renamed, a message pinned (<see cref="ChatClient.ParseEvent"/>). Shown as a quiet line in the
/// conversation and as the list's line when the chat has no message newer; never unread, never a notification.
/// </summary>
public record ChatEvent(string Id, DateTimeOffset At, string Text);

/// <summary>
/// A Teams chat, one-to-one or group: its topic (groups only, and only when someone named it), the other people in it
/// (the signed-in user left out), the newest message (from Graph's preview), whether the user hasn't read it yet (the
/// preview is newer than the user's own last read, <see cref="ReadUntil"/>, and isn't the user's: Graph gives only the
/// user's own read time, never the other members'), and a call going on when the newest thing in the chat is Teams'
/// "call started" event (<see cref="LiveMeeting"/>).
/// </summary>
public record ChatThread(string Id, ChatKind Kind, string? Topic, IReadOnlyList<ChatPerson> Members, ChatPost? Last, bool Unread,
    DateTimeOffset? ReadUntil, DateTimeOffset Updated, string? TenantId = null, string? WebUrl = null, ChatCall? LiveMeeting = null,
    ChatEvent? LastEvent = null)
{
    /// <summary>The other person of a one-to-one chat; null for a group.</summary>
    public ChatPerson? With => Kind == ChatKind.OneOnOne ? Members.FirstOrDefault() : null;

    /// <summary>The chat's name: its topic, else the other person, else the first members ("Layla, Tarek, Aya +2").</summary>
    public string Title
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Topic)) return Topic.Trim();
            if (Kind == ChatKind.OneOnOne) return With?.Name ?? "";
            var names = Members.Select(m => m.Name.Trim()).Where(n => n.Length > 0).Select(n => n.Split(' ')[0]).ToList();
            return names.Count <= 3 ? string.Join(", ", names) : string.Join(", ", names.Take(3)) + $" +{names.Count - 3}";
        }
    }
}

/// <summary>
/// A page of a chat, newest first, where the page before it starts (null when there is none), and Teams' call events
/// in it (for <see cref="ChatCalls.Live"/>), and Teams' events in it as words (<see cref="ChatEvent"/>, oldest first).
/// </summary>
public record MessagePage(IReadOnlyList<ChatPost> Messages, DateTimeOffset? Earlier, IReadOnlyList<ChatCallEvent> Calls,
    IReadOnlyList<ChatEvent>? Events = null);

/// <summary>A chat's changes since a time (oldest first), Teams' call events among them, and the time to ask from next.</summary>
/// <param name="Events">Teams' events among them, in words, oldest first.</param>
/// <param name="More">More changed than one answer holds: what came between isn't known.</param>
public record ChatChanges(IReadOnlyList<ChatPost> Messages, DateTimeOffset Until, IReadOnlyList<ChatCallEvent> Calls,
    IReadOnlyList<ChatEvent>? Events = null, bool More = false);

/// <summary>
/// A meeting started from a chat: its join address, its subject, and the message that put it in the chat (null when
/// that post failed: <see cref="PostError"/> says why; the meeting is there all the same).
/// </summary>
public record StartedMeeting(string JoinUrl, string Subject, ChatPost? Posted, string? PostError = null, bool WithCard = false);

/// <summary>Why a chat call didn't work, for the UI to say. None: it worked.</summary>
public enum ChatProblem
{
    None,
    /// <summary>403: the account may not do this (no consent for Crew's chat permissions, or blocked by policy).</summary>
    Forbidden,
    /// <summary>429: Teams asks to slow down; try again after <see cref="ChatResult{T}.RetryAfter"/>, not before.</summary>
    Throttled,
    /// <summary>401: the token was refused; sign in again.</summary>
    SignedOut,
    /// <summary>404: no such chat (or the user is no longer in it).</summary>
    NotFound,
    /// <summary>409: Graph has one already (a second subscription to the same chats, from Crew on another PC).</summary>
    Conflict,
    /// <summary>No token for chat yet (Crew's own check, before Graph): the user allows chat once, or connects Microsoft.</summary>
    NeedsSignIn,
    /// <summary>Anything else: Teams' error, a request Crew won't send (an empty message), or Teams couldn't be reached.</summary>
    Failed,
}

/// <summary>
/// A chat call's outcome: the value, or the problem with Teams' words for it. Graph's refusals (403, 429 and the rest)
/// and a failed connection come back as a result, never as an exception, so the UI can show them as they are.
/// </summary>
public sealed record ChatResult<T>(T? Value, ChatProblem Problem = ChatProblem.None, string? Error = null, TimeSpan? RetryAfter = null)
{
    public bool Ok => Problem == ChatProblem.None;

    public static ChatResult<T> Of(T value) => new(value);

    /// <summary>The same problem as a result of another type.</summary>
    public ChatResult<TOther> As<TOther>() => new(default, Problem, Error, RetryAfter);
}

/// <summary>
/// Microsoft Teams chats, one-to-one and group, through Microsoft Graph as the signed-in user (delegated Chat.ReadWrite
/// and ChatMessage.Send; meetings OnlineMeetings.ReadWrite; none needs admin consent): the user's chats, a chat with
/// someone (Graph returns the one there is), a new group, renaming it, adding someone, the messages, sending (with
/// mentions), starting a meeting in a chat, and marking a chat read. What is sent is the user's own message: the
/// others answer in Teams or in Crew.
/// https://learn.microsoft.com/graph/api/resources/chat
/// </summary>
/// <param name="token">A token with the chat permissions (Crew asks for it apart from the clock's, so a tenant that
/// refuses chat costs only chat).</param>
/// <param name="myUserId">The signed-in user's Graph id: tells the user's own messages from the others'.</param>
/// <param name="meetingToken">A token with OnlineMeetings.ReadWrite, asked for only when a meeting is started.</param>
public partial class ChatClient(HttpClient http, Func<CancellationToken, Task<string>> token, string myUserId,
    Func<CancellationToken, Task<string>>? meetingToken = null)
{
    public const string Graph = ShiftsClient.Graph;

    /// <summary>Graph gives at most 50 chats or messages a page.</summary>
    public const int PageMax = 50;

    /// <summary>A group chat's topic: Graph takes at most 250 characters, and no ':'.</summary>
    public const int TopicMax = 250;

    /// <summary>A meeting started from a chat lasts this long on paper (people may stay longer).</summary>
    public static readonly TimeSpan MeetingLength = TimeSpan.FromHours(1);

    /// <summary>How long to wait after a 429 that doesn't say (Graph normally sends Retry-After).</summary>
    public static readonly TimeSpan DefaultRetry = TimeSpan.FromSeconds(30);

    public string MyUserId => myUserId;

    // The chat list's query: members and the last message, newest first. Graph documents both, but not together: when it
    // refuses the order (400), the list is asked without it, and that is remembered. Either way it is sorted here too.
    private static readonly string[] ChatQueries =
    [
        "$expand=members,lastMessagePreview&$orderby=lastMessagePreview/createdDateTime desc&$top=50",
        "$expand=members,lastMessagePreview&$top=50",
    ];
    private int _query;

    /// <summary>
    /// The user's one-to-one and group chats, newest message first, <paramref name="pages"/> pages of Graph's list at
    /// most (50 chats a page; the first page is the latest chats). Meeting chats, chats with oneself, and chats the
    /// user hid in Teams (unless something unread came) are left out. A group's members come from Graph's expand,
    /// which gives 25 at most.
    /// </summary>
    public async Task<ChatResult<IReadOnlyList<ChatThread>>> ChatsAsync(CancellationToken ct, int pages = 1)
    {
        var chats = new List<ChatThread>();
        var now = DateTimeOffset.UtcNow;
        string? url = null;
        for (var page = 0; page < Math.Max(1, pages); page++)
        {
            if (page > 0 && url is null) break;
            JsonNode? json;
            while (true)
            {
                var (body, problem) = await CallAsync(HttpMethod.Get, url ?? $"{Graph}/me/chats?{ChatQueries[_query]}", null, ct);
                if (problem is { Status: 400 } && url is null && _query < ChatQueries.Length - 1)
                {
                    _query++;
                    continue;
                }
                if (problem is not null) return problem.Result.As<IReadOnlyList<ChatThread>>();
                json = body;
                break;
            }
            foreach (var c in json?["value"]?.AsArray() ?? [])
                if (ParseChat(c, myUserId, now) is { } chat) chats.Add(chat);
            url = Str(json?["@odata.nextLink"]);
        }
        return ChatResult<IReadOnlyList<ChatThread>>.Of(chats
            .GroupBy(c => c.Id).Select(g => g.First())
            .OrderByDescending(c => c.Updated)
            .ToList());
    }

    /// <summary>
    /// The id Teams gives the one-to-one chat of two people: both user ids, in order. Known without asking, so the chat
    /// can open while Teams is asked for it; null when an id isn't a user's (or both are the same).
    /// </summary>
    public static string? OneOnOneId(string me, string other)
    {
        if (!Guid.TryParse(me, out var a) || !Guid.TryParse(other, out var b) || a == b) return null;
        var ids = new[] { a.ToString("D"), b.ToString("D") };
        Array.Sort(ids, StringComparer.Ordinal);
        return $"19:{ids[0]}_{ids[1]}@unq.gbl.spaces";
    }

    /// <summary>
    /// The one-to-one chat with this person: Graph returns the one there is, or makes it (it then has no messages).
    /// https://learn.microsoft.com/graph/api/chat-post
    /// </summary>
    public async Task<ChatResult<ChatThread>> OneOnOneAsync(ChatPerson other, CancellationToken ct)
    {
        if (other.UserId.Length == 0 || other.UserId == myUserId) return new(null, ChatProblem.Failed, "Pick someone else to chat with.");
        var (json, problem) = await CallAsync(HttpMethod.Post, $"{Graph}/chats", NewChatBody(ChatKind.OneOnOne, myUserId, [other.UserId], null), ct);
        if (problem is not null) return problem.Result.As<ChatThread>();
        return Made(json, ChatKind.OneOnOne, null, [other]);
    }

    /// <summary>
    /// A new group chat with these people and the user, everyone an owner (as Teams makes them), named
    /// <paramref name="topic"/> when one is given.
    /// </summary>
    public async Task<ChatResult<ChatThread>> CreateGroupAsync(IReadOnlyList<ChatPerson> people, string? topic, CancellationToken ct)
    {
        var others = people.Where(p => p.UserId.Length > 0 && p.UserId != myUserId).DistinctBy(p => p.UserId).ToList();
        if (others.Count < 2) return new(null, ChatProblem.Failed, "A group chat needs at least two other people.");
        topic = string.IsNullOrWhiteSpace(topic) ? null : topic.Trim();
        if (topic is not null && TopicError(topic) is { } bad) return new(null, ChatProblem.Failed, bad);
        var (json, problem) = await CallAsync(HttpMethod.Post, $"{Graph}/chats", NewChatBody(ChatKind.Group, myUserId, others.Select(p => p.UserId).ToList(), topic), ct);
        if (problem is not null) return problem.Result.As<ChatThread>();
        return Made(json, ChatKind.Group, topic, others);
    }

    /// <summary>The chat Graph made (it sends no members back): the people Crew asked for, as they were.</summary>
    private ChatResult<ChatThread> Made(JsonNode? json, ChatKind kind, string? topic, IReadOnlyList<ChatPerson> people)
    {
        if (Str(json?["id"]) is not { } id) return new(null, ChatProblem.Failed, "Teams made the chat but sent no id back.");
        var parsed = ParseChat(json, myUserId, DateTimeOffset.UtcNow, keepHidden: true);
        var members = parsed is { Members.Count: > 0 } ? parsed.Members : people;
        var at = Time(json?["lastUpdatedDateTime"]) ?? Time(json?["createdDateTime"]) ?? DateTimeOffset.MinValue;
        return ChatResult<ChatThread>.Of(parsed is not null
            ? parsed with { Kind = kind, Members = members, Topic = parsed.Topic ?? topic }
            : new ChatThread(id, kind, topic, members, null, false, null, at, Str(json?["tenantId"]), Str(json?["webUrl"])));
    }

    /// <summary>
    /// The body that makes a chat: the user and the others as owners, bound by user id, and the topic of a group when
    /// there is one. https://learn.microsoft.com/graph/api/chat-post
    /// </summary>
    public static JsonObject NewChatBody(ChatKind kind, string myUserId, IReadOnlyList<string> otherUserIds, string? topic)
    {
        var members = new JsonArray();
        foreach (var id in otherUserIds.Prepend(myUserId))
            members.Add(new JsonObject
            {
                ["@odata.type"] = "#microsoft.graph.aadUserConversationMember",
                ["roles"] = new JsonArray("owner"),
                ["user@odata.bind"] = $"{Graph}/users('{id.Replace("'", "''")}')",
            });
        var body = new JsonObject { ["chatType"] = kind == ChatKind.Group ? "group" : "oneOnOne" };
        if (kind == ChatKind.Group && !string.IsNullOrWhiteSpace(topic)) body["topic"] = topic.Trim();
        body["members"] = members;
        return body;
    }

    /// <summary>Renames a group chat (Teams names only groups). https://learn.microsoft.com/graph/api/chat-patch</summary>
    public async Task<ChatResult<bool>> RenameAsync(string chatId, string topic, CancellationToken ct)
    {
        topic = topic.Trim();
        if (TopicError(topic) is { } bad) return new(false, ChatProblem.Failed, bad);
        var (_, problem) = await CallAsync(HttpMethod.Patch, $"{Graph}/chats/{Esc(chatId)}", new JsonObject { ["topic"] = topic }, ct);
        return problem?.Result ?? ChatResult<bool>.Of(true);
    }

    /// <summary>Why Graph wouldn't take a topic, or null when it would.</summary>
    public static string? TopicError(string topic) =>
        topic.Length == 0 ? "Give the chat a name."
        : topic.Length > TopicMax ? $"A chat name has {TopicMax} characters at most."
        : topic.Contains(':') ? "Teams doesn't allow ':' in a chat name."
        : null;

    /// <summary>
    /// Adds someone to a group chat as an owner, seeing the whole history when <paramref name="shareHistory"/>, else
    /// only what comes after. https://learn.microsoft.com/graph/api/chat-post-members
    /// </summary>
    public async Task<ChatResult<bool>> AddMemberAsync(string chatId, string userId, CancellationToken ct, bool shareHistory = true)
    {
        var (_, problem) = await CallAsync(HttpMethod.Post, $"{Graph}/chats/{Esc(chatId)}/members", AddMemberBody(userId, shareHistory), ct);
        return problem?.Result ?? ChatResult<bool>.Of(true);
    }

    /// <summary>The body that adds someone: an owner, bound by user id, with all the history (0001-01-01) or none.</summary>
    public static JsonObject AddMemberBody(string userId, bool shareHistory)
    {
        var body = new JsonObject
        {
            ["@odata.type"] = "#microsoft.graph.aadUserConversationMember",
            ["user@odata.bind"] = $"{Graph}/users/{Esc(userId)}",
        };
        if (shareHistory) body["visibleHistoryStartDateTime"] = "0001-01-01T00:00:00Z";
        body["roles"] = new JsonArray("owner");
        return body;
    }

    /// <summary>
    /// A chat's messages, newest first: the latest <paramref name="top"/> (50 at most), or those sent before
    /// <paramref name="before"/> (the page's <see cref="MessagePage.Earlier"/>, for scrolling back). Teams' own events
    /// (someone added, the chat renamed) and deleted messages are left out; its call events come apart.
    /// https://learn.microsoft.com/graph/api/chat-list-messages
    /// </summary>
    public async Task<ChatResult<MessagePage>> MessagesAsync(string chatId, int top, CancellationToken ct, DateTimeOffset? before = null)
    {
        var url = $"{Graph}/chats/{Esc(chatId)}/messages?$top={Math.Clamp(top, 1, PageMax)}&$orderby=createdDateTime desc";
        if (before is { } b) url += "&$filter=createdDateTime lt " + Utc(b);
        var (json, problem) = await CallAsync(HttpMethod.Get, url, null, ct);
        if (problem is not null) return problem.Result.As<MessagePage>();
        var items = json?["value"]?.AsArray() ?? [];
        var messages = items.Select(m => ParseMessage(m, chatId, myUserId)).OfType<ChatPost>().Where(m => !m.Deleted).OrderByDescending(m => m.At).ToList();
        // The next page starts before the oldest item read, events included, so a page of events alone still moves on.
        var oldest = items.Select(m => Time(m?["createdDateTime"])).OfType<DateTimeOffset>().DefaultIfEmpty().Min();
        var more = Str(json?["@odata.nextLink"]) is not null && items.Count > 0 && oldest != default;
        var events = items.Select(m => ParseEvent(m, myUserId)).OfType<ChatEvent>().OrderBy(e => e.At).ToList();
        return ChatResult<MessagePage>.Of(new MessagePage(messages, more ? oldest : null, CallEvents(items), events));
    }

    /// <summary>
    /// What changed in a chat since <paramref name="since"/>: new messages, edits and deletions (a deleted one with
    /// <see cref="ChatPost.Deleted"/>), oldest first, call events, and the time to ask from next
    /// (<see cref="ChatChanges.Until"/>, past Teams' own events too). Asks Graph only for that date range, as Teams'
    /// rules for checking again want.
    /// </summary>
    public async Task<ChatResult<ChatChanges>> ChangesAsync(string chatId, DateTimeOffset since, CancellationToken ct)
    {
        var url = $"{Graph}/chats/{Esc(chatId)}/messages?$top={PageMax}&$orderby=lastModifiedDateTime desc&$filter=lastModifiedDateTime gt {Utc(since)}";
        var (json, problem) = await CallAsync(HttpMethod.Get, url, null, ct);
        if (problem is not null) return problem.Result.As<ChatChanges>();
        var items = json?["value"]?.AsArray() ?? [];
        var until = items.Select(m => Time(m?["lastModifiedDateTime"]) ?? Time(m?["createdDateTime"])).OfType<DateTimeOffset>().Append(since).Max();
        return ChatResult<ChatChanges>.Of(new ChatChanges(items
            .Select(m => ParseMessage(m, chatId, myUserId)).OfType<ChatPost>()
            .Where(m => m.Modified > since) // in case Graph ignored the filter
            .OrderBy(m => m.Modified)
            .ToList(), until, CallEvents(items),
            items.Select(m => ParseEvent(m, myUserId)).OfType<ChatEvent>().OrderBy(e => e.At).ToList(),
            Str(json?["@odata.nextLink"]) is not null && items.Count >= PageMax));
    }

    /// <summary>
    /// Sends a message as the user: the text as HTML (escaped, line breaks kept, links clickable), and each "@Name" of
    /// <paramref name="mentions"/> in it as a Teams mention. Returns the message Teams made.
    /// https://learn.microsoft.com/graph/api/chat-post-messages
    /// </summary>
    public async Task<ChatResult<ChatPost>> SendAsync(string chatId, string text, CancellationToken ct, IReadOnlyList<ChatPerson>? mentions = null,
        IReadOnlyList<OutgoingPicture>? pictures = null, IReadOnlyList<SharedFile>? files = null)
    {
        if (string.IsNullOrWhiteSpace(text) && pictures is not { Count: > 0 } && files is not { Count: > 0 }) return new(null, ChatProblem.Failed, "Nothing to send.");
        return await PostAsync(chatId, SendBody(text, mentions, pictures, files), ct);
    }

    /// <summary>
    /// A picture's bytes. Only from Teams' own address (<see cref="ChatText.IsTeamsPicture"/>): the request carries the
    /// user's token. https://learn.microsoft.com/graph/api/chatmessagehostedcontent-get
    /// </summary>
    public async Task<byte[]> PictureAsync(string url, CancellationToken ct)
    {
        if (!ChatText.IsTeamsPicture(url)) throw new InvalidOperationException("Not a picture Teams keeps.");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await token(ct));
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"Teams answered {(int)response.StatusCode}.", null, response.StatusCode);
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    private async Task<ChatResult<ChatPost>> PostAsync(string chatId, JsonObject body, CancellationToken ct)
    {
        var (json, problem) = await CallAsync(HttpMethod.Post, $"{Graph}/chats/{Esc(chatId)}/messages", body, ct);
        if (problem is not null) return problem.Result.As<ChatPost>();
        return ParseMessage(json, chatId, myUserId) is { } sent
            ? ChatResult<ChatPost>.Of(sent with { Mine = true })
            : new(null, ChatProblem.Failed, "Teams took the message but sent nothing back.");
    }

    /// <summary>
    /// The body Teams takes for a message: the text as HTML, and, when it mentions people, Graph's mentions list (each
    /// &lt;at id="n"&gt; in the HTML with the person it is).
    /// </summary>
    /// <param name="pictures">Shown under the words, each travelling in the message itself (hostedContents).</param>
    /// <param name="files">Files already in OneDrive, as attachments.</param>
    public static JsonObject SendBody(string text, IReadOnlyList<ChatPerson>? mentions = null, IReadOnlyList<OutgoingPicture>? pictures = null,
        IReadOnlyList<SharedFile>? files = null)
    {
        var (html, mentioned) = ChatText.Formatted(text, mentions);
        var hosted = new JsonArray();
        foreach (var p in pictures ?? [])
        {
            var id = (hosted.Count + 1).ToString(CultureInfo.InvariantCulture);
            var size = p is { Width: > 0, Height: > 0 } ? $" width=\"{p.Width}\" height=\"{p.Height}\"" : "";
            html += $"<p><img src=\"../hostedContents/{id}/$value\"{size}></p>";
            hosted.Add(new JsonObject { ["@microsoft.graph.temporaryId"] = id, ["contentBytes"] = Convert.ToBase64String(p.Data), ["contentType"] = p.ContentType });
        }
        var attached = new JsonArray();
        foreach (var f in files ?? [])
        {
            html += $"<attachment id=\"{f.Id}\"></attachment>";
            attached.Add(new JsonObject { ["id"] = f.Id, ["contentType"] = "reference", ["contentUrl"] = f.Url, ["name"] = f.Name });
        }
        var body = new JsonObject { ["body"] = new JsonObject { ["contentType"] = "html", ["content"] = html } };
        if (hosted.Count > 0) body["hostedContents"] = hosted;
        if (attached.Count > 0) body["attachments"] = attached;
        if (mentioned.Count == 0) return body;
        var list = new JsonArray();
        for (var i = 0; i < mentioned.Count; i++)
            list.Add(new JsonObject
            {
                ["id"] = i,
                ["mentionText"] = mentioned[i].Name,
                ["mentioned"] = new JsonObject
                {
                    ["user"] = new JsonObject { ["displayName"] = mentioned[i].Name, ["id"] = mentioned[i].UserId, ["userIdentityType"] = "aadUser" },
                },
            });
        body["mentions"] = list;
        return body;
    }

    /// <summary>
    /// Starts a Teams meeting now (an hour on paper) and posts it in the chat: the subject and a Join link, with an
    /// Adaptive Card that has a Join button. When Teams won't take the card from a user, the link is posted alone.
    /// The meeting stays even if the post fails (<see cref="StartedMeeting.PostError"/>), so the UI can still open it.
    /// https://learn.microsoft.com/graph/api/application-post-onlinemeetings
    /// </summary>
    /// <param name="myName">The user's name, for a one-to-one chat's subject ("Mohamad Arafeh and Layla Hammoud").</param>
    public async Task<ChatResult<StartedMeeting>> StartMeetingAsync(ChatThread chat, string myName, DateTimeOffset now, CancellationToken ct)
    {
        var subject = MeetingSubject(chat, myName);
        var (json, problem) = await CallAsync(HttpMethod.Post, $"{Graph}/me/onlineMeetings", MeetingBody(subject, now), ct, meetingToken ?? token);
        if (problem is not null) return problem.Result.As<StartedMeeting>();
        if (Str(json?["joinWebUrl"]) is not { } join) return new(null, ChatProblem.Failed, "Teams made the meeting but sent no join link.");

        var posted = await PostAsync(chat.Id, MeetingPost(subject, join, myName, Guid.NewGuid().ToString("N")), ct);
        var withCard = posted.Ok;
        if (!posted.Ok && posted.Problem is ChatProblem.Failed or ChatProblem.Forbidden)
            posted = await PostAsync(chat.Id, MeetingPost(subject, join, myName, null), ct);
        return ChatResult<StartedMeeting>.Of(new StartedMeeting(join, subject, posted.Value, posted.Ok ? null : posted.Error, withCard));
    }

    /// <summary>The meeting's subject: the group's topic, else "Me and Them" for a one-to-one chat, else the members.</summary>
    public static string MeetingSubject(ChatThread chat, string myName)
    {
        if (!string.IsNullOrWhiteSpace(chat.Topic)) return chat.Topic.Trim();
        if (chat.Kind == ChatKind.OneOnOne && chat.With is { } other)
            return string.Join(" and ", new[] { myName.Trim(), other.Name.Trim() }.Where(n => n.Length > 0)) is { Length: > 0 } s ? s : "Meeting";
        return chat.Title is { Length: > 0 } t ? t : "Meeting";
    }

    /// <summary>The meeting Graph makes: starting now, <see cref="MeetingLength"/> long, with the subject.</summary>
    public static JsonObject MeetingBody(string subject, DateTimeOffset now) => new()
    {
        ["startDateTime"] = Utc(now),
        ["endDateTime"] = Utc(now + MeetingLength),
        ["subject"] = subject,
    };

    /// <summary>
    /// The message that puts a meeting in the chat: the subject and a Join link, and with <paramref name="cardId"/> an
    /// Adaptive Card with a Join button (Graph takes cards as an attachment the HTML points to).
    /// </summary>
    public static JsonObject MeetingPost(string subject, string joinUrl, string byName, string? cardId)
    {
        var html = $"<p><b>{Escape(subject)}</b></p><p><a href=\"{Escape(joinUrl)}\">Join the meeting</a></p>";
        var body = new JsonObject { ["body"] = new JsonObject { ["contentType"] = "html", ["content"] = html } };
        if (cardId is null) return body;
        var card = new JsonObject
        {
            ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json",
            ["type"] = "AdaptiveCard",
            ["version"] = "1.2",
            ["body"] = new JsonArray(
                new JsonObject { ["type"] = "TextBlock", ["text"] = subject, ["weight"] = "Bolder", ["size"] = "Medium", ["wrap"] = true },
                new JsonObject { ["type"] = "TextBlock", ["text"] = $"Teams meeting started by {byName}", ["isSubtle"] = true, ["wrap"] = true }),
            ["actions"] = new JsonArray(new JsonObject { ["type"] = "Action.OpenUrl", ["title"] = "Join", ["url"] = joinUrl }),
        };
        body["body"]!["content"] = html + $"<attachment id=\"{cardId}\"></attachment>";
        body["attachments"] = new JsonArray(new JsonObject
        {
            ["id"] = cardId,
            ["contentType"] = "application/vnd.microsoft.card.adaptive",
            ["contentUrl"] = null,
            ["content"] = card.ToJsonString(),
            ["name"] = null,
            ["thumbnailUrl"] = null,
        });
        return body;
    }

    private static string Escape(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

    /// <summary>
    /// Marks the chat read for the user up to now, as reading it in Teams does (Graph v1.0, delegated Chat.ReadWrite).
    /// Never called on its own: only when the user reads the chat.
    /// https://learn.microsoft.com/graph/api/chat-markchatreadforuser
    /// </summary>
    public async Task<ChatResult<bool>> MarkReadAsync(string chatId, string tenantId, CancellationToken ct)
    {
        var body = new JsonObject { ["user"] = new JsonObject { ["id"] = myUserId, ["tenantId"] = tenantId } };
        var (_, problem) = await CallAsync(HttpMethod.Post, $"{Graph}/chats/{Esc(chatId)}/markChatReadForUser", body, ct);
        return problem?.Result ?? ChatResult<bool>.Of(true);
    }

    /// <summary>
    /// A chat from Graph's JSON, or null when it isn't one to show: a meeting chat, a one-to-one chat with no one else
    /// in it, or a chat the user hid in Teams with nothing unread (unless <paramref name="keepHidden"/>). A newest item
    /// that is Teams' "call started" event (less than <see cref="ChatCalls.Stale"/> before <paramref name="now"/>) is
    /// the chat's <see cref="ChatThread.LiveMeeting"/>.
    /// </summary>
    public static ChatThread? ParseChat(JsonNode? chat, string myUserId, DateTimeOffset now, bool keepHidden = false)
    {
        var id = Str(chat?["id"]);
        var kind = Str(chat?["chatType"]) switch
        {
            "oneOnOne" => ChatKind.OneOnOne,
            "group" => ChatKind.Group,
            null => (ChatKind?)ChatKind.OneOnOne, // Graph's answer to a new chat may leave the type out
            _ => null,
        };
        if (id is null || kind is null) return null;
        var members = new List<ChatPerson>();
        var tenant = Str(chat?["tenantId"]);
        foreach (var m in chat?["members"]?.AsArray() ?? [])
        {
            var user = Str(m?["userId"]);
            if (user == myUserId) tenant ??= Str(m?["tenantId"]);
            if (user is null || user == myUserId || members.Any(x => x.UserId == user)) continue;
            members.Add(new ChatPerson(user, Str(m?["displayName"]) ?? "", Str(m?["email"])));
        }
        if (kind == ChatKind.OneOnOne && members.Count == 0 && chat?["members"] is JsonArray) return null; // a chat with oneself
        var preview = chat?["lastMessagePreview"];
        var last = Preview(preview, id, myUserId);
        var live = CallEvent(preview, isPreview: true) is { Started: true } started && now - started.At < ChatCalls.Stale
            ? new ChatCall(started.CallId, started.Kind, started.ById, started.ByName, started.At) : null;
        // Graph's "never read" is 0001-01-01: everything from the others is unread then.
        var read = chat?["viewpoint"]?["lastMessageReadDateTime"];
        DateTimeOffset? readUntil = read is null ? null : Time(read) ?? DateTimeOffset.MinValue;
        var unread = last is { Mine: false } && readUntil is { } r && last.At > r;
        if (!keepHidden && !unread && chat?["viewpoint"]?["isHidden"] is JsonValue h && h.TryGetValue<bool>(out var hidden) && hidden) return null;
        var updated = last?.At ?? Time(preview?["createdDateTime"]) ?? Time(chat?["lastUpdatedDateTime"]) ?? Time(chat?["createdDateTime"]) ?? DateTimeOffset.MinValue;
        // The newest thing is Teams' own (a call, someone added): the list says that, not "No messages yet".
        var lastEvent = last is null ? ParseEvent(preview, myUserId) : null;
        return new ChatThread(id, kind.Value, Str(chat?["topic"]), members, last, unread, readUntil, updated, tenant, Str(chat?["webUrl"]), live, lastEvent);
    }

    /// <summary>A chat's last-message preview as a message (null for Teams' own events and deleted messages).</summary>
    private static ChatPost? Preview(JsonNode? preview, string chatId, string myUserId)
    {
        if (preview is null || Str(preview["messageType"]) is { } type && type != "message") return null;
        if (preview["isDeleted"] is JsonValue d && d.TryGetValue<bool>(out var deleted) && deleted) return null;
        var id = Str(preview["id"]);
        var at = Time(preview["createdDateTime"]);
        if (id is null || at is null) return null;
        var (fromId, fromName) = From(preview["from"]);
        var content = Str(preview["body"]?["content"]);
        var text = ChatText.Plain(content, !IsText(preview["body"]));
        if (text.Length == 0 && content?.Contains("<attachment", StringComparison.OrdinalIgnoreCase) == true) text = "[file]";
        var meeting = ChatText.MeetingLinks(content).FirstOrDefault() is { } link ? new ChatMeeting(link, fromId, fromName, at.Value) : null;
        return new ChatPost(id, chatId, fromId, fromName, at.Value, text, fromId.Length > 0 && fromId == myUserId, at.Value, [], [], Meeting: meeting);
    }

    /// <summary>
    /// A message from Graph's JSON as plain text, or null when it isn't a person's message (Teams' events: someone
    /// added, the chat renamed, a call). Files sent with it are in <see cref="ChatPost.Files"/>, the people it
    /// mentions in <see cref="ChatPost.Mentions"/>, a Teams meeting link in it (or in a card) in <see cref="ChatPost.Meeting"/>.
    /// </summary>
    public static ChatPost? ParseMessage(JsonNode? message, string chatId, string myUserId)
    {
        var id = Str(message?["id"]);
        var at = Time(message?["createdDateTime"]);
        if (id is null || at is null || Str(message?["messageType"]) is { } type && type != "message") return null;
        var (fromId, fromName) = From(message?["from"]);
        var deleted = Time(message?["deletedDateTime"]) is not null;
        var attachments = message?["attachments"]?.AsArray() ?? [];
        var files = attachments
            .Where(a => Str(a?["contentType"]) == "reference" && Str(a?["contentUrl"]) is not null)
            .Select(a => new ChatFile(Str(a?["name"]) ?? Path.GetFileName(Str(a?["contentUrl"])!), Str(a?["contentUrl"])!))
            .ToList();
        var mentions = (message?["mentions"]?.AsArray() ?? [])
            .Select(m => (Id: Str(m?["mentioned"]?["user"]?["id"]), Text: Str(m?["mentionText"]) ?? Str(m?["mentioned"]?["user"]?["displayName"]) ?? ""))
            .Where(m => m.Id is not null)
            .Select(m => new ChatMention(m.Id!, m.Text))
            .ToList();
        var content = Str(message?["body"]?["content"]);
        var text = deleted ? "" : ChatText.Plain(content, !IsText(message?["body"]));
        var markup = deleted ? "" : ChatText.Markup(content, !IsText(message?["body"]));
        if (!deleted && Quoted(attachments) is { } quote) markup = ChatMessages.WithQuote(quote, markup);
        // A copiable message: its code blocks, exactly as written (a Copy button takes them).
        var copy = deleted || IsText(message?["body"]) ? null : ChatText.CodeBlocks(content);
        var link = deleted ? null : ChatText.MeetingLinks(content).Concat(attachments.SelectMany(a => ChatText.MeetingLinks(Str(a?["content"])))).FirstOrDefault();
        var modified = Time(message?["lastModifiedDateTime"]) ?? at.Value;
        var edited = Time(message?["lastEditedDateTime"]) is not null;
        return new ChatPost(id, Str(message?["chatId"]) ?? chatId, fromId, fromName, at.Value, text, fromId.Length > 0 && fromId == myUserId,
            modified, files, mentions, mentions.Any(m => m.UserId == myUserId),
            link is null ? null : new ChatMeeting(link, fromId, fromName, at.Value), edited, deleted, copy,
            markup == text ? null : markup, deleted || IsText(message?["body"]) || ChatText.Pictures(content) is not { Count: > 0 } pictures ? null : pictures);
    }

    /// <summary>
    /// One of Teams' own events (a message, or a chat's preview, whose messageType isn't "message") in words: "Call ·
    /// 12 min", "Meeting ended · 1 h 5 min", "Layla started a call", "You added Omar", "Layla renamed the chat to
    /// “Release”", "Omar pinned a message". Null for a person's message and for events not worth a line.
    /// https://learn.microsoft.com/graph/api/resources/eventmessagedetail
    /// </summary>
    public static ChatEvent? ParseEvent(JsonNode? message, string myUserId)
    {
        if (message is null || Str(message["messageType"]) is null or "message") return null;
        var id = Str(message["id"]);
        var at = Time(message["createdDateTime"]);
        var detail = message["eventDetail"];
        if (id is null || at is null || detail is null) return null;
        var (byId, byName) = From(detail["initiator"]);
        var who = byId.Length > 0 && byId == myUserId ? "You" : byName.Length > 0 ? byName : "Someone";
        var kind = Str(detail["callEventType"]) switch { "meeting" => "meeting", "screenShare" => "screen share", _ => "call" };
        var text = Str(detail["@odata.type"]) switch
        {
            "#microsoft.graph.callEndedEventMessageDetail" => Duration(Str(detail["callDuration"])) is { } took
                ? (kind == "call" ? "Call · " : Capital(kind) + " ended · ") + took
                : Capital(kind) + " ended",
            "#microsoft.graph.callStartedEventMessageDetail" => $"{who} started a {kind}",
            "#microsoft.graph.callRecordingEventMessageDetail" => "Recording ready",
            "#microsoft.graph.callTranscriptEventMessageDetail" => "Transcript ready",
            "#microsoft.graph.membersAddedEventMessageDetail" => $"{who} added {Names(detail["members"], myUserId)}",
            "#microsoft.graph.membersDeletedEventMessageDetail" => $"{who} removed {Names(detail["members"], myUserId)}",
            "#microsoft.graph.membersJoinedEventMessageDetail" => $"{Names(detail["members"], myUserId)} joined",
            "#microsoft.graph.membersLeftEventMessageDetail" => $"{Names(detail["members"], myUserId)} left",
            "#microsoft.graph.chatRenamedEventMessageDetail" when Str(detail["chatDisplayName"]) is { } topic => $"{who} renamed the chat to “{topic}”",
            "#microsoft.graph.messagePinnedEventMessageDetail" => $"{who} pinned a message",
            _ => null,
        };
        return text is null ? null : new ChatEvent(id, at.Value, text);

        static string Capital(string s) => char.ToUpperInvariant(s[0]) + s[1..];
    }

    /// <summary>A call's length as people say it: "45 s", "12 min", "1 h 5 min"; null for none (or nothing).</summary>
    internal static string? Duration(string? iso)
    {
        if (iso is null) return null;
        TimeSpan took;
        try { took = System.Xml.XmlConvert.ToTimeSpan(iso); }
        catch (FormatException) { return null; }
        if (took <= TimeSpan.Zero) return null;
        if (took < TimeSpan.FromMinutes(1)) return $"{(int)took.TotalSeconds} s";
        if (took < TimeSpan.FromHours(1)) return $"{(int)Math.Round(took.TotalMinutes, MidpointRounding.AwayFromZero)} min";
        return took.Minutes == 0 ? $"{(int)took.TotalHours} h" : $"{(int)took.TotalHours} h {took.Minutes} min";
    }

    /// <summary>The people an event names: "Omar", "Omar and Aya", "Omar, Aya and 2 more"; "you" for the user.</summary>
    private static string Names(JsonNode? members, string myUserId)
    {
        var names = (members as JsonArray ?? [])
            .Select(m => Str(m?["id"]) == myUserId ? "you" : Str(m?["displayName"]))
            .OfType<string>().ToList();
        var count = (members as JsonArray)?.Count ?? 0;
        if (names.Count == 0) return count == 1 ? "someone" : count > 1 ? $"{count} people" : "people";
        if (names.Count == 1) return names[0] + (count > 1 ? $" and {count - 1} more" : "");
        if (names.Count == 2 && count <= 2) return $"{names[0]} and {names[1]}";
        return $"{names[0]}, {names[1]} and {Math.Max(count, names.Count) - 2} more";
    }

    /// <summary>Teams' call events among a page of messages, oldest first.</summary>
    private static List<ChatCallEvent> CallEvents(JsonArray items) =>
        items.Select(m => CallEvent(m, isPreview: false)).OfType<ChatCallEvent>().OrderBy(e => e.At).ToList();

    /// <summary>
    /// A call event from a message or a chat's preview: Teams' callStartedEventMessageDetail or
    /// callEndedEventMessageDetail (a call, meeting or screen share in the chat, with its id and who started it).
    /// </summary>
    public static ChatCallEvent? CallEvent(JsonNode? message, bool isPreview = false)
    {
        var detail = message?["eventDetail"];
        var started = Str(detail?["@odata.type"]) switch
        {
            "#microsoft.graph.callStartedEventMessageDetail" => true,
            "#microsoft.graph.callEndedEventMessageDetail" => false,
            _ => (bool?)null,
        };
        var at = Time(message?["createdDateTime"]);
        if (started is null || at is null) return null;
        var (byId, byName) = From(detail?["initiator"]);
        return new ChatCallEvent(Str(detail?["callId"]) ?? "", Str(detail?["callEventType"]) ?? "call", started.Value, byId, byName, at.Value);
    }

    /// <summary>Who sent it: the user (id, name), else the app (a bot), else nobody.</summary>
    private static (string Id, string Name) From(JsonNode? from)
    {
        if (from?["user"] is JsonObject user) return (Str(user["id"]) ?? "", Str(user["displayName"]) ?? "");
        if (from?["application"] is JsonObject app) return (Str(app["id"]) ?? "", Str(app["displayName"]) ?? "");
        return ("", "");
    }

    private static bool IsText(JsonNode? body) => string.Equals(Str(body?["contentType"]), "text", StringComparison.OrdinalIgnoreCase);

    /// <summary>A Graph time, or null for none (and for Graph's "never": 0001-01-01).</summary>
    private static DateTimeOffset? Time(JsonNode? node) =>
        DateTimeOffset.TryParse(Str(node), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) && t.Year > 1 ? t : null;

    private static string Utc(DateTimeOffset t) => t.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static string Esc(string s) => Uri.EscapeDataString(s);

    // Bodies as they are (a message's HTML, a name with an apostrophe), not \u-escaped: they go to Graph, not into a page.
    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;

    /// <summary>A refusal from Graph: its status (0 when Teams wasn't reached) and the result to hand on.</summary>
    private sealed record Refusal(int Status, ChatResult<bool> Result);

    private async Task<(JsonNode? Json, Refusal? Problem)> CallAsync(HttpMethod method, string url, JsonNode? body, CancellationToken ct,
        Func<CancellationToken, Task<string>>? withToken = null)
    {
        HttpResponseMessage response;
        string text;
        try
        {
            using var request = new HttpRequestMessage(method, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await (withToken ?? token)(ct));
            if (body is not null) request.Content = new StringContent(body.ToJsonString(Plain), Encoding.UTF8, "application/json");
            response = await http.SendAsync(request, ct);
            text = await response.Content.ReadAsStringAsync(ct);
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            var why = ex is TaskCanceledException ? "Teams didn't answer in time." : "Couldn't reach Teams: " + ex.Message;
            return (null, new Refusal(0, new(false, ChatProblem.Failed, why)));
        }
        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                try { return (text.Length == 0 ? null : JsonNode.Parse(text), null); }
                catch (JsonException) { return (null, new Refusal(0, new(false, ChatProblem.Failed, "Teams sent an answer Crew can't read."))); }
            }
            var status = (int)response.StatusCode;
            var problem = status switch
            {
                401 => ChatProblem.SignedOut,
                403 => ChatProblem.Forbidden,
                404 => ChatProblem.NotFound,
                429 => ChatProblem.Throttled,
                409 => ChatProblem.Conflict,
                _ => ChatProblem.Failed,
            };
            TimeSpan? retry = problem == ChatProblem.Throttled ? RetryAfter(response.Headers.RetryAfter, DateTimeOffset.UtcNow) : null;
            return (null, new Refusal(status, new(false, problem, Message(status, text), retry)));
        }
    }

    /// <summary>How long Graph asks to wait after a 429: its Retry-After (seconds or a date), else <see cref="DefaultRetry"/>.</summary>
    public static TimeSpan RetryAfter(RetryConditionHeaderValue? header, DateTimeOffset now)
    {
        if (header?.Delta is { } delta && delta > TimeSpan.Zero) return delta;
        if (header?.Date is { } date && date > now) return date - now;
        return DefaultRetry;
    }

    /// <summary>Graph's refusal in plain words, with the usual causes spelled out.</summary>
    public static string Message(int status, string body)
    {
        var (detail, _) = ShiftsClient.Error(body);
        var hint = status switch
        {
            401 => "Sign in to Microsoft again.",
            403 => "Teams refused: Crew's app needs Chat.ReadWrite and ChatMessage.Send (OnlineMeetings.ReadWrite for meetings) for your account, allowed in Microsoft Entra, and your organisation must let you do this.",
            404 => "Teams has no such chat, or you're no longer in it.",
            429 => "Teams asks Crew to slow down; it tries again later.",
            _ => null,
        };
        return string.Join(" ", new[] { hint, detail }.Where(s => !string.IsNullOrWhiteSpace(s))) is { Length: > 0 } m ? m : $"Teams answered {status}.";
    }
}

/// <summary>Whether a call or meeting is going on in a chat, from Teams' call events in it.</summary>
public static class ChatCalls
{
    /// <summary>A "call started" with no end after this long is taken as over (an end event Teams never sent).</summary>
    public static readonly TimeSpan Stale = TimeSpan.FromHours(8);

    /// <summary>
    /// The call going on: the latest one that started and hasn't ended (no end event with its id, or with no id, after
    /// it), started less than <see cref="Stale"/> before <paramref name="now"/>. Null when none.
    /// </summary>
    public static ChatCall? Live(IEnumerable<ChatCallEvent> events, DateTimeOffset now)
    {
        var list = events.OrderBy(e => e.At).ToList();
        for (var i = list.Count - 1; i >= 0; i--)
        {
            var e = list[i];
            if (!e.Started) continue;
            if (now - e.At >= Stale) return null;
            var ended = list.Skip(i + 1).Any(x => !x.Started && (x.CallId == e.CallId || x.CallId.Length == 0 || e.CallId.Length == 0));
            return ended ? null : new ChatCall(e.CallId, e.Kind, e.ById, e.ByName, e.At);
        }
        return null;
    }
}
