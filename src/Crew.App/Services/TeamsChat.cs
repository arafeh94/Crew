using System.Diagnostics;
using Crew.Core.Teams;
using Microsoft.Identity.Client;

namespace Crew.App.Services;

/// <summary>
/// Microsoft Teams chats in Crew, one-to-one and group, as the signed-in user (<see cref="ChatClient"/> over Graph):
/// the chat list, a chat with someone (a Jira person found in Teams by email), groups, sending with mentions, meetings,
/// marking read. Chat has its own token (<see cref="TeamsClock.ChatScopes"/>), asked for only when the user allows
/// chat (<see cref="ConnectAsync"/>); a meeting's token the first time one is started.
/// <para>
/// How Crew hears about new messages is Settings → Microsoft → Teams chat → Delivery (<see cref="Crew.Core.Settings.ChatDelivery"/>):
/// <list type="bullet">
/// <item>Relay, the default: the Crew chat relay (<see cref="ChatRelaySignal"/>; the built-in one,
/// <see cref="TeamsClock.DefaultChatRelayUrl"/>, unless Settings.TeamsChatRelayUrl names another), Graph's change
/// notifications as they happen, started with Crew (<see cref="Follow"/>). Each "chat X changed" is one read of that
/// chat (<see cref="ChatFeed"/>); connecting, and connecting again after a drop, is one read of the chat list and of
/// the chats it shows changed. Down, it says so once (a toast) and <see cref="RelayState"/> shows it. Not ready (the
/// relay's sign-in or chat not allowed yet, e.g. before IT has set the relay's scope up), it is quiet: silent sign-ins
/// only, one log line, a try every hour or when Settings are saved, Test is clicked or chat is allowed.</item>
/// <item>Checking: the checker (the chat list every <see cref="ListEvery"/>, the open chat every <see cref="OpenEvery"/>,
/// asking only what changed since the last check) runs between <see cref="Start"/> and <see cref="Stop"/>. A 429 waits
/// Teams' Retry-After and checks less often for a while.</item>
/// <item>Off: neither; chats are read when the user opens them.</item>
/// </list>
/// Nothing else runs on its own; with the relay chosen the checker never runs. Whatever hears about chats goes through
/// <see cref="Take(IReadOnlyList{ChatThread})"/> and <see cref="Take(string, ChatChanges)"/>, which raise the events the
/// UI listens to. Events come on a background thread.
/// </para>
/// </summary>
public sealed partial class TeamsChat
{
    public static TeamsChat Instance { get; } = new();

    /// <summary>The checker's defaults (Settings.TeamsChatListSeconds / TeamsChatOpenSeconds) and their floors.</summary>
    public static readonly TimeSpan ListEvery = TimeSpan.FromSeconds(60), OpenEvery = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan ListFloor = TimeSpan.FromSeconds(10), OpenFloor = TimeSpan.FromSeconds(2);

    /// <summary>After a 429 the checker waits Teams' Retry-After, then checks this many times less often (doubling
    /// with each 429, 8 at most) for <see cref="SlowFor"/>.</summary>
    public const int SlowMax = 8;
    public static readonly TimeSpan SlowFor = TimeSpan.FromMinutes(10);

    private const string MeetingCall = "start meeting";

    /// <summary>Messages read when a chat opens.</summary>
    public const int FirstPage = 30;

    public enum ChatState
    {
        /// <summary>Nothing asked yet.</summary>
        Idle,
        /// <summary>Chat works.</summary>
        Ready,
        /// <summary>No Microsoft account connected (Settings → Microsoft).</summary>
        NoAccount,
        /// <summary>Crew has no chat token: the user allows chat once (<see cref="ConnectAsync"/>, Microsoft's window).</summary>
        NeedsConsent,
        /// <summary>Teams refused the chat list (403): the organisation doesn't allow Crew's chat permissions.</summary>
        Refused,
        /// <summary>Teams refused the token (401): sign in to Microsoft again.</summary>
        SignedOut,
    }

    private static Crew.Core.Settings.CrewSettings S => AppHost.Instance.Settings;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly ChatInbox _inbox = new();
    private readonly object _openGate = new();
    private ChatConversation? _open;
    private ChatClient? _client;
    private string? _clientFor;
    private string _me = ""; // the connected account's user id, with its client
    private CancellationTokenSource? _cts;
    private TimeSpan? _listEvery, _openEvery;
    private DateTimeOffset _quietUntil, _slowUntil;
    private int _slow = 1;
    private int _lastUnread;
    private string _lastShape = "";

    public ChatState State { get; private set; }
    /// <summary>What went wrong last, in words for the user; null when all is well.</summary>
    public string? Error { get; private set; }
    /// <summary>The chats as last read, newest first.</summary>
    public IReadOnlyList<ChatThread> Chats => _inbox.Chats;
    /// <summary>Chats with something unread.</summary>
    public int Unread => _inbox.Unread;
    /// <summary>The chat on screen (<see cref="OpenAsync"/>), or null.</summary>
    public string? OpenChatId => _open?.ChatId;
    /// <summary>The call or meeting going on in the open chat, as Teams' events in it say; null when none.</summary>
    public ChatCall? OpenLive => _open?.Live;
    /// <summary>True while the checker runs.</summary>
    public bool Checking => _cts is not null;

    /// <summary>Delivery: Relay (the default), at <see cref="TeamsClock.ChatRelayUrl"/> (Settings → Microsoft → Teams chat).</summary>
    public static bool RelayChosen => Crew.Core.Settings.ChatDelivery.Relays(S);
    /// <summary>Delivery: Checking (the checker runs while a chat view is on screen).</summary>
    public static bool CheckingChosen => Crew.Core.Settings.ChatDelivery.Checks(S);
    /// <summary>The chat relay: Off when not chosen (or no Microsoft account), Up while connected, Down when it can't be,
    /// NotReady while it waits quietly for a sign-in only the user or their organisation can allow.</summary>
    public ChatSignalState RelayState => _signal?.State ?? ChatSignalState.Off;
    /// <summary>Why the chat relay is down, in words for the user; null when it isn't.</summary>
    public string? RelayProblem => _signal?.Problem;

    /// <summary>The state or the chat list changed (a chat added, renamed, a new last message, read).</summary>
    public event Action? Changed;
    /// <summary>The number of unread chats changed.</summary>
    public event Action<int>? UnreadChanged;
    /// <summary>A message from someone else arrived (each message once, the open chat's too: the view decides what to toast).</summary>
    public event Action<ChatArrival>? MessageArrived;
    /// <summary>The open chat changed: messages added, edited, removed, or the call in it started or ended.</summary>
    public event Action<string, ConversationChange>? ConversationChanged;
    /// <summary>The user read a chat in Crew (<see cref="MarkReadAsync"/> went through): its Windows notification comes off.</summary>
    public event Action<string>? ChatRead;

    /// <summary>
    /// Starts the checker with these intervals (else Settings', else <see cref="ListEvery"/> / <see cref="OpenEvery"/>;
    /// never below the floors). Does nothing unless Delivery is Checking; called again, it only takes the new
    /// intervals. Returns whether the checker runs.
    /// </summary>
    public bool Start(TimeSpan? listEvery = null, TimeSpan? openEvery = null)
    {
        _listEvery = listEvery;
        _openEvery = openEvery;
        Follow(); // the chat relay, when it is the delivery chosen
        if (!CheckingChosen)
        {
            Log.Write(RelayChosen ? "teams chat: checker not started, the chat relay delivers" : "teams chat: checker not started, delivery is off");
            return false;
        }
        if (_cts is not null) return true;
        var cts = _cts = new CancellationTokenSource();
        Log.Write($"teams chat: checker on (chats every {ListInterval.TotalSeconds:0} s, open chat every {OpenInterval.TotalSeconds:0} s)");
        _ = Task.Run(() => LoopAsync("chats", ListTickAsync, () => ListInterval, cts.Token));
        _ = Task.Run(() => LoopAsync("open chat", OpenTickAsync, () => OpenInterval, cts.Token));
        Changed?.Invoke();
        return true;
    }

    /// <summary>Stops the checker (the chats and the open chat stay as they are).</summary>
    public void Stop()
    {
        if (Interlocked.Exchange(ref _cts, null) is not { } cts) return;
        cts.Cancel();
        Log.Write("teams chat: checker off");
        Changed?.Invoke();
    }

    /// <summary>Forgets everything (Microsoft disconnected): the checker stops, the chats and the open chat go.</summary>
    public void Reset()
    {
        Stop();
        StopRelay();
        Close();
        _inbox.Reset();
        ForgetKept();
        FilesAllowed = null;
        _client = _uploader = null;
        _clientFor = null;
        lock (_asked) _asked.Clear();
        _lastShape = "";
        _quietUntil = _slowUntil = default;
        _slow = 1;
        if (Interlocked.Exchange(ref _lastUnread, 0) != 0) UnreadChanged?.Invoke(0);
        SetState(ChatState.Idle, null);
    }

    private TimeSpan ListInterval => Max(_listEvery ?? (S.TeamsChatListSeconds > 0 ? TimeSpan.FromSeconds(S.TeamsChatListSeconds) : ListEvery), ListFloor);
    private TimeSpan OpenInterval => Max(_openEvery ?? (S.TeamsChatOpenSeconds > 0 ? TimeSpan.FromSeconds(S.TeamsChatOpenSeconds) : OpenEvery), OpenFloor);
    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    private int Slow
    {
        get
        {
            if (DateTimeOffset.UtcNow > _slowUntil) _slow = 1;
            return _slow;
        }
    }

    private async Task LoopAsync(string what, Func<CancellationToken, Task> tick, Func<TimeSpan> every, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var quiet = _quietUntil - DateTimeOffset.UtcNow;
                if (quiet > TimeSpan.Zero) await Task.Delay(quiet, ct);
                try { await tick(ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write($"teams chat: {what}: {ex.Message}"); }
                await Task.Delay(every() * Slow, ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task ListTickAsync(CancellationToken ct)
    {
        if (!TeamsClock.Connected || !CheckingChosen)
        {
            if (!TeamsClock.Connected) SetState(ChatState.NoAccount, null);
            Stop();
            return;
        }
        var result = await RefreshAsync(ct);
        // Stops when chat can't work until the user does something: no token, refused, signed out.
        if (result.Problem is ChatProblem.Forbidden or ChatProblem.SignedOut or ChatProblem.NeedsSignIn) Stop();
    }

    private async Task OpenTickAsync(CancellationToken ct)
    {
        if (_open is not { } open || State != ChatState.Ready) return;
        var since = open.Since;
        var result = await RunAsync("open chat check", (c, t) => c.ChangesAsync(open.ChatId, since, t), ct);
        if (result.Ok) Take(open.ChatId, result.Value!);
    }

    /// <summary>
    /// Reads the chat list now (the checker does this on its own; the UI calls it when the chat list opens). Raises
    /// <see cref="Changed"/>, <see cref="UnreadChanged"/> and <see cref="MessageArrived"/> as needed.
    /// </summary>
    public async Task<ChatResult<IReadOnlyList<ChatThread>>> RefreshAsync(CancellationToken ct = default)
    {
        var result = await RunAsync("chats", (c, t) => c.ChatsAsync(t), ct);
        if (result.Ok) Take(result.Value!);
        else if (result.Problem == ChatProblem.Forbidden) SetState(ChatState.Refused, result.Error);
        return result;
    }

    /// <summary>
    /// A read of the chat list, from the checker or anything else that hears about chats: the list as it is now, and
    /// <see cref="MessageArrived"/> for each new message from someone else.
    /// </summary>
    public void Take(IReadOnlyList<ChatThread> chats)
    {
        var news = _inbox.Update(chats);
        Raise();
        foreach (var chat in news)
            if (chat.Last is { } last) MessageArrived?.Invoke(new ChatArrival(last, chat));
    }

    /// <summary>
    /// A chat's changes, from the checker or anything else: for the open chat, <see cref="ConversationChanged"/>; for
    /// any chat, <see cref="MessageArrived"/> for each new message from someone else.
    /// </summary>
    public void Take(string chatId, ChatChanges changes)
    {
        ConversationChange? change = null;
        lock (_openGate)
            if (_open is { } open && open.ChatId == chatId) change = open.Apply(changes, DateTimeOffset.UtcNow);
        // The copy on this PC keeps up. Only the open chat's reads go on from where it was read to.
        if (Store.Get(chatId) is { } kept)
        {
            kept.Merge(changes, asked: change is not null && !changes.More);
            Save(kept);
        }
        // Another chat's changes (from something other than the checker): new messages only, not edits of old ones.
        var added = change?.Added ?? changes.Messages.Where(m => !m.Deleted && !m.Edited).ToList();
        if (change is { Any: true }) ConversationChanged?.Invoke(chatId, change);
        var chat = _inbox.Chats.FirstOrDefault(c => c.Id == chatId);
        foreach (var post in added)
            if (!post.Mine && _inbox.Tell(post.Id)) MessageArrived?.Invoke(new ChatArrival(post, chat));
        if (added.Count > 0 && chat is not null && added.MaxBy(m => m.At) is { } newest && newest.At > chat.Updated)
        {
            // Someone else's message after the user's last read: the chat is unread, as Teams' own list would say.
            var unread = chat.Unread || newest is { Mine: false } && chat.ReadUntil is { } read && newest.At > read;
            _inbox.Put(chat with { Last = newest, Updated = newest.At, Unread = unread });
            Raise();
        }
    }

    /// <summary>Closes the open chat: the checker stops following it.</summary>
    public void Close()
    {
        lock (_openGate) _open = null;
    }

    /// <summary>
    /// Sends a message as the user; each "@Name" of <paramref name="mentions"/> in the text becomes a Teams mention.
    /// The open chat and the chat list take it at once.
    /// </summary>
    public async Task<ChatResult<ChatPost>> SendAsync(string chatId, string text, IReadOnlyList<ChatPerson>? mentions = null, CancellationToken ct = default,
        IReadOnlyList<OutgoingPicture>? pictures = null, IReadOnlyList<SharedFile>? files = null)
    {
        if (Asked(chatId) is { } asked) // opened before Teams had it: it must be there first
        {
            var made = await asked.Made;
            if (!made.Ok) return made.As<ChatPost>();
            chatId = made.Value!.Id;
        }
        var sent = await RunAsync("send", (c, t) => (pictures is { Count: > 0 } ? _uploader ?? c : c).SendAsync(chatId, text, t, mentions, pictures, files), ct);
        if (sent.Ok) Posted(chatId, sent.Value!);
        return sent;
    }

    /// <summary>A message the user just posted: known to the open chat (not shown as new later) and the chat's last.</summary>
    private void Posted(string chatId, ChatPost post)
    {
        _inbox.Tell(post.Id);
        lock (_openGate)
            if (_open is { } open && open.ChatId == chatId) open.Sent(post);
        if (Store.Get(chatId) is { } kept)
        {
            kept.Sent(post);
            Save(kept);
        }
        if (_inbox.Chats.FirstOrDefault(c => c.Id == chatId) is { } chat)
        {
            _inbox.Put(chat with { Last = post, Updated = post.At });
            Raise();
        }
    }

    /// <summary>The one-to-one chat with this person (Teams makes it when there is none).</summary>
    public Task<ChatResult<ChatThread>> ChatWithAsync(ChatPerson person) =>
        Known(person) is { } known ? Task.FromResult(ChatResult<ChatThread>.Of(known)) : AskFor(person).Made;

    /// <summary>
    /// The one-to-one chat with this person to open at once, before Teams answers: the one in the list, else the one
    /// Teams would give (<see cref="ChatClient.OneOnOneId"/>), asked for meanwhile. <see cref="OpenAsync"/> and
    /// <see cref="SendAsync"/> wait for it where they must; <see cref="ChatWithAsync(ChatPerson)"/> is the answer. Null
    /// when Crew can't tell its id yet.
    /// </summary>
    public ChatThread? Expected(ChatPerson person)
    {
        if (Known(person) is { } known) return known;
        if (!TeamsClock.Connected || _clientFor != S.TeamsAccount || ChatClient.OneOnOneId(_me, person.UserId) is null) return null;
        var asked = AskFor(person);
        return asked.Made is { IsCompletedSuccessfully: true, Result: { Ok: true, Value: { } made } } ? made : asked.Chat;
    }

    /// <summary>A chat by its id: in the list, or opened before Teams answered (<see cref="Expected"/>).</summary>
    public ChatThread? Find(string chatId) => _inbox.Chats.FirstOrDefault(c => c.Id == chatId) ?? Asked(chatId)?.Chat;

    private ChatThread? Known(ChatPerson person) =>
        _inbox.Chats.FirstOrDefault(c => c.Kind == ChatKind.OneOnOne && c.With?.UserId == person.UserId);

    /// <summary>One-to-one chats asked of Teams since Crew started, by the id each should have.</summary>
    private readonly Dictionary<string, (ChatThread Chat, Task<ChatResult<ChatThread>> Made)> _asked = [];

    private (ChatThread Chat, Task<ChatResult<ChatThread>> Made)? Asked(string chatId)
    {
        lock (_asked) return _asked.TryGetValue(chatId, out var a) ? a : null;
    }

    private (ChatThread Chat, Task<ChatResult<ChatThread>> Made) AskFor(ChatPerson person)
    {
        var id = ChatClient.OneOnOneId(_me, person.UserId) ?? person.UserId;
        lock (_asked)
        {
            if (_asked.TryGetValue(id, out var before) && !(before.Made.IsCompleted && before.Made is not { IsCompletedSuccessfully: true, Result.Ok: true })) return before;
            return _asked[id] = (new ChatThread(id, ChatKind.OneOnOne, null, [person], null, false, null, DateTimeOffset.UtcNow), Ask());
        }

        async Task<ChatResult<ChatThread>> Ask()
        {
            await Task.Yield(); // not under the lock
            var made = await RunAsync("chat with", (c, t) => c.OneOnOneAsync(person, t), CancellationToken.None);
            if (made.Ok) Add(made.Value!);
            return made;
        }
    }

    /// <summary>The one-to-one chat with a Jira person, found in Teams by email (<see cref="FindPersonAsync"/>).</summary>
    public async Task<ChatResult<ChatThread>> ChatWithAsync(string jiraAccountId, string jiraName, string? email = null, CancellationToken ct = default)
    {
        var person = await FindPersonAsync(jiraAccountId, jiraName, email, ct);
        return person is null
            ? new(null, ChatProblem.NotFound, $"Couldn't find {jiraName} in Teams.")
            : await ChatWithAsync(person);
    }

    /// <summary>
    /// A Jira person as a Teams user, matched as the people dropdowns' names are (<see cref="TeamsNames.Find"/>): by
    /// email (Jira's, when it shows it) among the Teams team's people, else by name; else the directory by email
    /// (User.ReadBasic.All, the names token). Null when not found.
    /// </summary>
    public async Task<ChatPerson?> FindPersonAsync(string jiraAccountId, string jiraName, string? email = null, CancellationToken ct = default)
    {
        // The person their name came from: the label ("Souheir Jam.") no longer matches their Teams name by itself.
        if (PeopleNames.TeamsPersonOf(jiraAccountId) is { } known) return new ChatPerson(known.UserId, known.DisplayName, known.Emails.FirstOrDefault());
        email ??= PeopleNames.EmailOf(jiraAccountId);
        try
        {
            var people = await TeamsClock.Instance.PeopleAsync(ct) ?? [];
            if (TeamsNames.Find(jiraName, email, people) is { } p) return new ChatPerson(p.UserId, p.DisplayName, p.Emails.FirstOrDefault());
            if (email is not null && await TeamsClock.Instance.Client().FindUserAsync(email, ct) is { } u)
                return new ChatPerson(u.UserId, u.DisplayName, u.Emails.FirstOrDefault());
        }
        catch (Exception ex) when (ex is ShiftsException or MsalException or HttpRequestException or TaskCanceledException)
        {
            Log.Write("teams chat: find person: " + ex.Message);
        }
        return null;
    }

    /// <summary>A new group chat with these people (two at least) and the user, named when a topic is given.</summary>
    public async Task<ChatResult<ChatThread>> CreateGroupAsync(IReadOnlyList<ChatPerson> people, string? topic = null, CancellationToken ct = default)
    {
        var made = await RunAsync("new group", (c, t) => c.CreateGroupAsync(people, topic, t), ct);
        if (made.Ok) Add(made.Value!);
        return made;
    }

    /// <summary>Renames a group chat.</summary>
    public async Task<ChatResult<bool>> RenameAsync(string chatId, string topic, CancellationToken ct = default)
    {
        var done = await RunAsync("rename", (c, t) => c.RenameAsync(chatId, topic, t), ct);
        if (done.Ok && _inbox.Chats.FirstOrDefault(c => c.Id == chatId) is { } chat) Add(chat with { Topic = topic.Trim() });
        return done;
    }

    /// <summary>Adds someone to a group chat, seeing its history when <paramref name="shareHistory"/>.</summary>
    public async Task<ChatResult<bool>> AddMemberAsync(string chatId, ChatPerson person, bool shareHistory = true, CancellationToken ct = default)
    {
        var done = await RunAsync("add member", (c, t) => c.AddMemberAsync(chatId, person.UserId, t, shareHistory), ct);
        if (done.Ok && _inbox.Chats.FirstOrDefault(c => c.Id == chatId) is { } chat && chat.Members.All(m => m.UserId != person.UserId))
            Add(chat with { Members = [.. chat.Members, person] });
        return done;
    }

    /// <summary>Marks a chat read for the user (in Teams too). Only when the user reads it: nothing calls it on its own.</summary>
    public async Task<ChatResult<bool>> MarkReadAsync(string chatId, CancellationToken ct = default)
    {
        var tenant = _inbox.Chats.FirstOrDefault(c => c.Id == chatId)?.TenantId ?? TeamsClock.TenantId;
        var done = await RunAsync("mark read", (c, t) => c.MarkReadAsync(chatId, tenant, t), ct);
        if (done.Ok)
        {
            _inbox.MarkRead(chatId, DateTimeOffset.UtcNow);
            Raise();
            ChatRead?.Invoke(chatId);
        }
        return done;
    }

    /// <summary>
    /// Starts a Teams meeting now and posts it in the chat (subject, Join link and card). The first time, Microsoft asks
    /// the user to allow meetings (OnlineMeetings.ReadWrite). To join, open the result's JoinUrl through <see cref="JoinLinkAsync"/>.
    /// </summary>
    public async Task<ChatResult<StartedMeeting>> StartMeetingAsync(string chatId, CancellationToken ct = default)
    {
        if (_inbox.Chats.FirstOrDefault(c => c.Id == chatId) is not { } chat) return new(null, ChatProblem.NotFound, "Open the chat first.");
        var me = TeamsClock.Instance.MyName ?? "";
        var started = await RunAsync(MeetingCall, (c, t) => c.StartMeetingAsync(chat, me, DateTimeOffset.UtcNow, t), ct);
        if (started.Ok && started.Value!.Posted is { } post) Posted(chatId, post);
        if (started.Ok && started.Value!.PostError is { } why) Log.Write("teams chat: meeting made, its post failed: " + why);
        return started;
    }

    /// <summary>
    /// The link to open for a meeting or a chat: msteams:// (straight into the Teams app, no browser page first) when an
    /// app on this PC takes msteams: links (<see cref="Requirements.TeamsAppAsync"/>: asked again unless the last answer
    /// was yes, <see cref="TeamsApp.AskAgain"/>) and the link is a teams.microsoft.com/l/ one, else the same meeting or
    /// chat on the web (<see cref="TeamsApp.Link"/>). Only those two (<see cref="ChatText.SafeJoinLink"/>): any other
    /// link (file:, ms-settings:, another app's protocol) is "", so nothing opens.
    /// </summary>
    public static async Task<string> JoinLinkAsync(string joinUrl) =>
        TeamsApp.Link(joinUrl, await Requirements.TeamsAppAsync(recheck: TeamsApp.AskAgain(Requirements.TeamsAppKnown)));

    /// <summary>
    /// Opens a link <see cref="JoinLinkAsync"/> gave, for every Join and Open in Teams (the chats, the calendar, a
    /// meeting's reminder). When Windows couldn't open an msteams: link (the Teams app gone since Windows was asked),
    /// the same meeting or chat opens on the web (<see cref="TeamsApp.AfterFailedLaunch"/>) and Windows is asked again
    /// for the next Join. Whether something opened. Checked first (<see cref="ChatText.SafeJoinLink"/>), whoever calls it:
    /// a link it refuses never opens.
    /// </summary>
    public static async Task<bool> OpenJoinLinkAsync(string link)
    {
        link = ChatText.SafeJoinLink(link);
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri)) return false;
        if (await Windows.System.Launcher.LaunchUriAsync(uri)) return true;
        if (!Uri.TryCreate(TeamsApp.AfterFailedLaunch(link), UriKind.Absolute, out var web)) return false;
        Log.Write("teams: the Teams app didn't open the link: opening it on the web");
        _ = Requirements.TeamsAppAsync(recheck: true);
        return await Windows.System.Launcher.LaunchUriAsync(web);
    }

    /// <summary>The issue keys a message names, of the Jira projects in Settings (for issue cards under it).</summary>
    public static IReadOnlyList<string> IssueKeys(string text) => ChatText.IssueKeys(text, S.ProjectKeys);

    /// <summary>
    /// Allows chat: Microsoft's window when Crew has no chat token yet (the user's one-time consent), then reads the
    /// chats. Only from the user's click. Returns whether chat works.
    /// </summary>
    public async Task<bool> ConnectAsync()
    {
        if (!TeamsClock.Connected)
        {
            SetState(ChatState.NoAccount, "Connect your Microsoft account in Settings → Microsoft first.");
            return false;
        }
        try
        {
            await TeamsClock.Instance.ChatTokenAsync(true, CancellationToken.None);
            SetState(ChatState.Ready, null);
        }
        catch (MsalException ex)
        {
            Log.Write("teams chat: allow: " + Said(ex)); // its kind and codes, no Microsoft text (it can name the account)
            SetState(ChatState.NeedsConsent, ex.ErrorCode == MsalError.AuthenticationCanceledError ? "Cancelled." : "Microsoft didn't allow chat: " + ex.Message);
            return false;
        }
        RememberAllowed();
        FollowAndRetry(); // chat allowed: the relay, if it waited for that, tries again now (silently)
        var first = await RefreshAsync();
        return first.Ok;
    }

    /// <summary>The connected account let Crew use its chats, as last known (setup's Chat step).</summary>
    public static bool AllowedNow => Crew.Core.Settings.Onboarding.ChatAllowed(S);

    /// <summary>
    /// Whether Microsoft lets Crew use the connected account's chats, asked silently (never a window): someone who
    /// allowed it before isn't asked again in setup. A yes is kept (<see cref="Crew.Core.Settings.CrewSettings.TeamsChatAllowedFor"/>).
    /// </summary>
    public static async Task<bool> AllowedAsync(CancellationToken ct = default)
    {
        if (!TeamsClock.Connected) return false;
        if (AllowedNow) return true;
        try { await TeamsClock.Instance.ChatTokenAsync(false, ct); }
        catch (Exception ex) when (ex is MsalException or OperationCanceledException or HttpRequestException)
        {
            Log.Write("teams chat: allowed? " + (ex is MsalException m ? Said(m) : ex.GetType().Name));
            return false;
        }
        RememberAllowed();
        return true;
    }

    /// <summary>Keeps that the connected account allowed chat, in the live settings and the file.</summary>
    private static void RememberAllowed()
    {
        if (AllowedNow || !TeamsClock.Connected) return;
        var account = S.TeamsAccount;
        AppHost.Instance.SaveProjectEdits(s => s.TeamsChatAllowedFor = account);
        Log.Write("teams chat: allowed");
    }

    // ---------------------------------------------------------------- the chat relay (Delivery: Relay)

    private readonly object _relayGate = new();
    private IChatSignal? _signal;
    private string _signalFor = "";
    private ChatFeed? _feed;
    private CancellationTokenSource? _feedCts;
    private bool _toldDown;

    /// <summary>
    /// Follows Settings' delivery: with Relay chosen (the default) and a Microsoft account connected, the chat relay
    /// runs (started again when the address or the account changed); otherwise it stops, and the subscription it had at
    /// Graph is deleted. Called when Crew starts, when a chat view opens and when a Microsoft account is connected.
    /// Only silent sign-ins: no Microsoft window opens from here.
    /// </summary>
    public void Follow()
    {
        if (TeamsClock.Connected) _ = ShowKeptListAsync();
        if (RelayChosen && TeamsClock.Connected)
        {
            StartRelay();
            return;
        }
        var had = _signal is not null;
        StopRelay();
        if (had || TeamsClock.Connected && AppHost.Instance.Secrets.Get(Crew.Core.Settings.SecretNames.TeamsChatRelay) is not null)
            _ = ForgetRelayAsync();
    }

    /// <summary>
    /// <see cref="Follow"/>, and a relay already running that waits to try again (not ready, or down) tries now:
    /// Settings were saved or chat was allowed, which may have fixed what it waited for.
    /// </summary>
    public void FollowAndRetry()
    {
        var before = _signal;
        Follow();
        if (before is not null && ReferenceEquals(before, _signal)) before.Retry();
    }

    private void StartRelay()
    {
        var url = TeamsClock.ChatRelayUrl();
        var key = url + "|" + S.TeamsAccount;
        lock (_relayGate)
        {
            if (_signal is not null && _signalFor == key) return;
        }
        StopRelay();
        if (ChatRelaySignal.UrlError(url) is { } bad)
        {
            Log.Write("teams chat: chat relay not started: " + bad);
            return;
        }
        var feed = new ChatFeed(
            (chat, since, ct) => RunAsync("chat relay read", (c, t) => c.ChangesAsync(chat, since, t), ct),
            ct => RefreshAsync(ct),
            Take,
            SinceOf,
            () => OpenChatId,
            log: Log.Write);
        feed.Reset();
        var signal = new ChatRelaySignal(url, RelayTokenAsync, Subscription(), log: Log.Write);
        signal.ChatChanged += feed.Notice;
        signal.StateChanged += RelayChanged;
        var cts = new CancellationTokenSource();
        lock (_relayGate)
        {
            _feed = feed;
            _feedCts = cts;
            _signal = signal;
            _signalFor = key;
            _toldDown = false;
        }
        _ = Task.Run(() => feed.RunAsync(cts.Token));
        Log.Write("teams chat: chat relay on (" + new Uri(url).Host + ")");
        signal.Start();
    }

    private void StopRelay()
    {
        IChatSignal? signal;
        CancellationTokenSource? cts;
        lock (_relayGate)
        {
            signal = _signal;
            cts = _feedCts;
            _signal = null;
            _signalFor = "";
            _feed = null;
            _feedCts = null;
        }
        if (signal is null) return;
        signal.StateChanged -= RelayChanged;
        signal.Stop();
        cts?.Cancel();
        Log.Write("teams chat: chat relay off");
        Changed?.Invoke();
    }

    /// <summary>
    /// Ends the chat subscription at Graph and forgets it (signing out, or Delivery switched away from Relay), within
    /// a few seconds: without a token any more, Graph ends it on its own within three days.
    /// </summary>
    public async Task ForgetRelayAsync()
    {
        StopRelay(); // first, so it doesn't make the subscription again
        if (AppHost.Instance.Secrets.Get(Crew.Core.Settings.SecretNames.TeamsChatRelay) is null) return;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try { await Subscription().ForgetAsync(limit.Token); }
        catch (Exception ex) { Log.Write("teams chat: chat relay subscription not deleted: " + ex.GetType().Name); }
    }

    private ChatSubscription Subscription() => new(RelayClientAsync, AppHost.Instance.Secrets, log: Log.Write);

    /// <summary>The client for the relay's Graph calls, with sign-in problems in words for the relay's state.</summary>
    private async Task<ChatClient> RelayClientAsync(CancellationToken ct)
    {
        try
        {
            await TeamsClock.Instance.ChatTokenAsync(false, ct); // chat allowed? (the token comes from MSAL's cache)
            return await ClientAsync(ct);
        }
        catch (MsalException ex)
        {
            throw new ChatRelayException(NoChat, notReady: true, detail: Said(ex));
        }
        catch (ShiftsException ex) when (ex.Status == 401)
        {
            throw new ChatRelayException("Sign in to Microsoft again (Settings → Microsoft).");
        }
    }

    private const string NoChat = "Allow Crew to use your Teams chats: Connect in the chat view.";

    /// <summary>
    /// The user's sign-in for the relay, only ever silent: at start and in the background no Microsoft window opens
    /// (Settings' Test and the chat view's Connect are the clicks that may ask). Chat must be allowed first, since the
    /// relay is only for chat. Either missing (before IT has set the relay's scope up, Microsoft refuses the relay's
    /// token: AADSTS65001, AADSTS650053, AADSTS70011…) is "not ready": the relay waits quietly
    /// (<see cref="ChatRelaySignal.NotReadyEvery"/>), logs it once and shows no toast.
    /// </summary>
    private static async Task<string> RelayTokenAsync(CancellationToken ct)
    {
        try { await TeamsClock.Instance.ChatTokenAsync(false, ct); }
        catch (MsalException ex) { throw new ChatRelayException(NoChat, notReady: true, detail: Said(ex)); }
        try { return await TeamsClock.Instance.ChatRelayTokenAsync(false, ct); }
        catch (MsalException ex)
        {
            throw new ChatRelayException("Microsoft doesn't sign Crew in to the chat relay yet: your organisation may still be setting it up. Test asks again.",
                notReady: true, detail: Said(ex));
        }
    }

    /// <summary>What MSAL said, for the log: its type, code and Entra's AADSTS codes, none of its text (no account in the log).</summary>
    private static string Said(MsalException ex) => ChatRelayException.SignInDetail(ex.GetType().Name, ex.ErrorCode, ex.Message);

    /// <summary>Where the engine's own reads of a chat stand: the open chat's last check, else its newest message.</summary>
    private DateTimeOffset? SinceOf(string chatId)
    {
        lock (_openGate)
            if (_open is { } open && open.ChatId == chatId) return open.Since;
        return _inbox.Chats.FirstOrDefault(c => c.Id == chatId)?.Updated;
    }

    /// <summary>A drop the relay comes back from within this long (a restart, a network blip) isn't worth a toast.</summary>
    private static readonly TimeSpan TellDownAfter = TimeSpan.FromSeconds(30);
    private bool _downCheck;

    /// <summary>
    /// The relay's state changed: the UI hears it through <see cref="Changed"/> (Settings' small mark). Down for
    /// <see cref="TellDownAfter"/>, a toast says so, once per outage; back up after that, a toast says so.
    /// </summary>
    private void RelayChanged()
    {
        if (_signal is not { } signal) return;
        if (signal.State == ChatSignalState.Up && _toldDown)
        {
            _toldDown = false;
            Crew.App.App.Toast("Teams chat relay is back");
        }
        else if (signal.State == ChatSignalState.Down && !_toldDown && !_downCheck)
        {
            _downCheck = true;
            _ = Task.Run(async () =>
            {
                await Task.Delay(TellDownAfter);
                _downCheck = false;
                if (!ReferenceEquals(_signal, signal) || signal.State is ChatSignalState.Up or ChatSignalState.Off or ChatSignalState.NotReady || _toldDown) return;
                _toldDown = true;
                Crew.App.App.Toast("Teams chat relay is down. " + (signal.Problem ?? "It can't be reached."), error: true);
            });
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Settings' Test: the relay at <paramref name="url"/> (empty: the built-in one) answers /health as a Crew chat
    /// relay, Crew may read the user's chats (Microsoft's window when not allowed yet), and the relay's socket takes the
    /// user's sign-in (asked in Microsoft's window when needed) and answers a ping. Nothing is subscribed. Returns
    /// whether all went through and what to tell the user. When it works, a relay waiting to try again tries now.
    /// </summary>
    public async Task<(bool Ok, string Message)> TestRelayAsync(string url, CancellationToken ct = default)
    {
        url = TeamsClock.ChatRelayUrl(url);
        if (ChatRelaySignal.UrlError(url) is { } bad) return (false, bad);
        try
        {
            using var health = await _http.GetAsync(url + ChatRelayWire.HealthPath, ct);
            var text = await health.Content.ReadAsStringAsync(ct);
            if (!health.IsSuccessStatusCode) return (false, $"The chat relay answered {(int)health.StatusCode}.");
            if (!text.Contains(ChatRelayWire.Service, StringComparison.Ordinal)) return (false, "That address answers, but it isn't a Crew chat relay.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            Log.Write("teams chat: relay test: " + ex.Message);
            return (false, "Can't reach the chat relay at " + new Uri(url).Host + ".");
        }
        if (!TeamsClock.Connected) return (false, "The chat relay answers. Connect your Microsoft account to finish the test.");
        string token;
        try
        {
            await TeamsClock.Instance.ChatTokenAsync(true, ct);
            token = await TeamsClock.Instance.ChatRelayTokenAsync(true, ct);
        }
        catch (MsalException ex)
        {
            Log.Write($"teams chat: relay test: sign-in ({ex.GetType().Name} {ex.ErrorCode})");
            return (false, ex.ErrorCode == MsalError.AuthenticationCanceledError ? "Cancelled."
                : "Microsoft didn't sign Crew in to the chat relay. Your organisation may need to set up Crew's app registration for it (see the README).");
        }
        try
        {
            using var ws = await ChatRelaySignal.ConnectAsync(ChatRelaySignal.ListenUri(url), token, ct);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(10));
            await ChatRelayWire.SendAsync(ws, ChatRelayWire.Ping(), limit.Token);
            var answer = await ChatRelayWire.ReceiveAsync(ws, limit.Token);
            if (answer is null || ChatRelayWire.Read(answer)?.Type != "pong") return (false, "The chat relay took the sign-in but didn't answer.");
            try { await ws.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, null, limit.Token); } catch (Exception) { }
            _signal?.Retry(); // the sign-in it waited for is there now
            return (true, "The chat relay works");
        }
        catch (ChatRelayException ex) { return (false, ex.Message); }
        catch (Exception ex) when (ex is System.Net.WebSockets.WebSocketException or OperationCanceledException or IOException or InvalidDataException && !ct.IsCancellationRequested)
        {
            Log.Write("teams chat: relay test: " + ex.Message);
            return (false, "The chat relay's connection failed: " + ex.Message);
        }
    }

    private void Add(ChatThread chat)
    {
        _inbox.Put(chat);
        Raise();
    }

    /// <summary>Changed when the list's shape changed, UnreadChanged when the count did.</summary>
    private void Raise()
    {
        var shape = string.Join("|", _inbox.Chats.Select(c => $"{c.Id}/{c.Last?.Id}/{c.Unread}/{c.Topic}/{c.Members.Count}/{c.LiveMeeting?.CallId}"));
        if (shape != _lastShape)
        {
            _lastShape = shape;
            Changed?.Invoke();
            if (State == ChatState.Ready && TeamsClock.Connected)
            {
                var (store, chats) = (Store, _inbox.Chats);
                _ = Task.Run(() => store.SaveListAsync(chats));
            }
        }
        var unread = _inbox.Unread;
        if (Interlocked.Exchange(ref _lastUnread, unread) != unread) UnreadChanged?.Invoke(unread);
    }

    private void SetState(ChatState state, string? error)
    {
        if (State == state && Error == error) return;
        State = state;
        Error = error;
        Changed?.Invoke();
    }

    /// <summary>The client for the connected account (a new one, and a fresh start, when the account changed).</summary>
    private async Task<ChatClient> ClientAsync(CancellationToken ct)
    {
        var account = S.TeamsAccount;
        if (_client is { } c && _clientFor == account) return c;
        var me = await TeamsClock.Instance.MyIdAsync(ct);
        if (_clientFor is not null && _clientFor != account)
        {
            _inbox.Reset();
            Close();
            FilesAllowed = null;
            ChatNotifications.Reset("another account"); // the last account's chats: their counts and notifications go
        }
        if (_clientFor != account)
            lock (_asked) _asked.Clear();
        _me = me;
        _clientFor = account;
        ChatClient Make(HttpClient http) => new(http,
            t => TeamsClock.Instance.ChatTokenAsync(false, t),
            me,
            t => TeamsClock.Instance.MeetingTokenAsync(true, t));
        _uploader = Make(_uploads);
        return _client = Make(_http);
    }

    /// <summary>
    /// One Graph call through the client: the token problems as results (no chat token yet: NeedsSignIn), a 429's
    /// back-off noted, a timing line in the log (never a message's words or a token).
    /// </summary>
    private async Task<ChatResult<T>> RunAsync<T>(string what, Func<ChatClient, CancellationToken, Task<ChatResult<T>>> call, CancellationToken ct)
    {
        if (!TeamsClock.Connected)
        {
            SetState(ChatState.NoAccount, "Connect your Microsoft account in Settings → Microsoft first.");
            return new(default, ChatProblem.NeedsSignIn, Error);
        }
        var watch = Stopwatch.StartNew();
        ChatClient client;
        try
        {
            client = await ClientAsync(ct);
        }
        catch (Exception ex) when (ex is MsalException || ex is ShiftsException { Status: 401 })
        {
            // Who the user is comes with the clock's own sign-in: gone, so Microsoft wants the user to sign in again.
            Log.Write($"teams chat: {what}: who am I: {ex.GetType().Name}");
            SetState(ChatState.SignedOut, "Sign in to Microsoft again (Settings → Microsoft).");
            return new(default, ChatProblem.SignedOut, Error);
        }
        catch (Exception ex) when (ex is ShiftsException || ex is HttpRequestException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            Log.Write($"teams chat: {what}: who am I: {ex.Message}");
            return new(default, ChatProblem.Failed, "Couldn't reach Teams.");
        }
        ChatResult<T> result;
        try
        {
            result = await call(client, ct);
        }
        catch (MsalException ex) when (what == MeetingCall)
        {
            // The meeting permission, asked the first time a meeting is started: refused or cancelled. Chat goes on.
            Log.Write($"teams chat: {what}: no meeting token ({ex.GetType().Name} {ex.ErrorCode})");
            return new(default, ChatProblem.NeedsSignIn, ex.ErrorCode == MsalError.AuthenticationCanceledError
                ? "Cancelled." : "Microsoft didn't allow Crew to start Teams meetings.");
        }
        catch (MsalException ex)
        {
            Log.Write($"teams chat: {what}: no chat token ({ex.GetType().Name} {ex.ErrorCode})");
            SetState(ChatState.NeedsConsent, "Allow Crew to use your Teams chats.");
            return new(default, ChatProblem.NeedsSignIn, Error);
        }
        Log.Write($"timing: teams chat {what} in {watch.ElapsedMilliseconds} ms{(result.Ok ? "" : $" ({result.Problem})")}");
        switch (result.Problem)
        {
            case ChatProblem.None:
                SetState(ChatState.Ready, null);
                break;
            case ChatProblem.Throttled:
                var wait = result.RetryAfter ?? ChatClient.DefaultRetry;
                var now = DateTimeOffset.UtcNow;
                if (now + wait > _quietUntil) _quietUntil = now + wait;
                _slow = Math.Min(Slow * 2, SlowMax);
                _slowUntil = now + SlowFor;
                Log.Write($"teams chat: {what}: Teams asks to slow down; waiting {wait.TotalSeconds:0} s, then checking {_slow}× less often for {SlowFor.TotalMinutes:0} min");
                break;
            case ChatProblem.SignedOut:
                SetState(ChatState.SignedOut, result.Error);
                break;
            default:
                Log.Write($"teams chat: {what}: {result.Problem}: {result.Error}");
                break;
        }
        return result;
    }
}
