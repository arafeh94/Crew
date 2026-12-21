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
/// Nothing runs on its own. The checker (the chat list every <see cref="ListEvery"/>, the open chat every
/// <see cref="OpenEvery"/>, asking only what changed since the last check) runs between <see cref="Start"/> and
/// <see cref="Stop"/>, and only while Settings.TeamsChatChecks is on (off by default). A 429 waits Teams'
/// Retry-After and checks less often for a while. Whatever hears about chats (the checker today, something else
/// later) goes through <see cref="Take(IReadOnlyList{ChatThread})"/> and <see cref="Take(string, ChatChanges)"/>,
/// which raise the events the UI listens to. Events come on a background thread.
/// </para>
/// </summary>
public sealed class TeamsChat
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

    /// <summary>The state or the chat list changed (a chat added, renamed, a new last message, read).</summary>
    public event Action? Changed;
    /// <summary>The number of unread chats changed.</summary>
    public event Action<int>? UnreadChanged;
    /// <summary>A message from someone else arrived (each message once, the open chat's too: the view decides what to toast).</summary>
    public event Action<ChatArrival>? MessageArrived;
    /// <summary>The open chat changed: messages added, edited, removed, or the call in it started or ended.</summary>
    public event Action<string, ConversationChange>? ConversationChanged;

    /// <summary>
    /// Starts the checker with these intervals (else Settings', else <see cref="ListEvery"/> / <see cref="OpenEvery"/>;
    /// never below the floors). Does nothing while Settings.TeamsChatChecks is off; called again, it only takes the
    /// new intervals. Returns whether the checker runs.
    /// </summary>
    public bool Start(TimeSpan? listEvery = null, TimeSpan? openEvery = null)
    {
        _listEvery = listEvery;
        _openEvery = openEvery;
        if (!S.TeamsChatChecks)
        {
            Log.Write("teams chat: checker not started, it is off (Settings.TeamsChatChecks)");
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
        Close();
        _inbox.Reset();
        _client = null;
        _clientFor = null;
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
        if (!TeamsClock.Connected || S.TeamsChatChecks == false)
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
        // Another chat's changes (from something other than the checker): new messages only, not edits of old ones.
        var added = change?.Added ?? changes.Messages.Where(m => !m.Deleted && !m.Edited).ToList();
        if (change is { Any: true }) ConversationChanged?.Invoke(chatId, change);
        var chat = _inbox.Chats.FirstOrDefault(c => c.Id == chatId);
        foreach (var post in added)
            if (!post.Mine && _inbox.Tell(post.Id)) MessageArrived?.Invoke(new ChatArrival(post, chat));
        if (added.Count > 0 && chat is not null && added.MaxBy(m => m.At) is { } newest && newest.At > chat.Updated)
        {
            _inbox.Put(chat with { Last = newest, Updated = newest.At });
            Raise();
        }
    }

    /// <summary>
    /// Opens a chat: reads its latest messages (newest first) and, while the checker runs, follows its changes
    /// (<see cref="ConversationChanged"/>). Doesn't mark it read: <see cref="MarkReadAsync"/> does, when the user reads it.
    /// </summary>
    public async Task<ChatResult<MessagePage>> OpenAsync(string chatId, CancellationToken ct = default)
    {
        var conversation = new ChatConversation(chatId);
        lock (_openGate) _open = conversation;
        var page = await RunAsync("open chat", (c, t) => c.MessagesAsync(chatId, FirstPage, t), ct);
        if (!page.Ok) return page;
        lock (_openGate)
            if (_open == conversation) conversation.Load(page.Value!, DateTimeOffset.UtcNow);
        foreach (var m in page.Value!.Messages) _inbox.Tell(m.Id); // on screen: no toast for these
        return page;
    }

    /// <summary>Closes the open chat: the checker stops following it.</summary>
    public void Close()
    {
        lock (_openGate) _open = null;
    }

    /// <summary>A chat's earlier messages, before the page's <see cref="MessagePage.Earlier"/> (scrolling back).</summary>
    public Task<ChatResult<MessagePage>> EarlierAsync(string chatId, DateTimeOffset before, CancellationToken ct = default) =>
        RunAsync("earlier messages", (c, t) => c.MessagesAsync(chatId, FirstPage, t, before), ct);

    /// <summary>
    /// Sends a message as the user; each "@Name" of <paramref name="mentions"/> in the text becomes a Teams mention.
    /// The open chat and the chat list take it at once.
    /// </summary>
    public async Task<ChatResult<ChatPost>> SendAsync(string chatId, string text, IReadOnlyList<ChatPerson>? mentions = null, CancellationToken ct = default)
    {
        var sent = await RunAsync("send", (c, t) => c.SendAsync(chatId, text, t, mentions), ct);
        if (sent.Ok) Posted(chatId, sent.Value!);
        return sent;
    }

    /// <summary>A message the user just posted: known to the open chat (not shown as new later) and the chat's last.</summary>
    private void Posted(string chatId, ChatPost post)
    {
        _inbox.Tell(post.Id);
        lock (_openGate)
            if (_open is { } open && open.ChatId == chatId) open.Sent(post);
        if (_inbox.Chats.FirstOrDefault(c => c.Id == chatId) is { } chat)
        {
            _inbox.Put(chat with { Last = post, Updated = post.At });
            Raise();
        }
    }

    /// <summary>The one-to-one chat with this person (Teams makes it when there is none).</summary>
    public async Task<ChatResult<ChatThread>> ChatWithAsync(ChatPerson person, CancellationToken ct = default)
    {
        if (_inbox.Chats.FirstOrDefault(c => c.Kind == ChatKind.OneOnOne && c.With?.UserId == person.UserId) is { } known)
            return ChatResult<ChatThread>.Of(known);
        var made = await RunAsync("chat with", (c, t) => c.OneOnOneAsync(person, t), ct);
        if (made.Ok) Add(made.Value!);
        return made;
    }

    /// <summary>The one-to-one chat with a Jira person, found in Teams by email (<see cref="FindPersonAsync"/>).</summary>
    public async Task<ChatResult<ChatThread>> ChatWithAsync(string jiraAccountId, string jiraName, string? email = null, CancellationToken ct = default)
    {
        var person = await FindPersonAsync(jiraAccountId, jiraName, email, ct);
        return person is null
            ? new(null, ChatProblem.NotFound, $"Couldn't find {jiraName} in Teams.")
            : await ChatWithAsync(person, ct);
    }

    /// <summary>
    /// A Jira person as a Teams user, matched as the people dropdowns' names are (<see cref="TeamsNames.Find"/>): by
    /// email (Jira's, when it shows it) among the Teams team's people, else by name; else the directory by email
    /// (User.ReadBasic.All, the names token). Null when not found.
    /// </summary>
    public async Task<ChatPerson?> FindPersonAsync(string jiraAccountId, string jiraName, string? email = null, CancellationToken ct = default)
    {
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
    /// The link to open for a meeting: msteams:// (straight into the Teams app, no browser page first) when an app on
    /// this PC takes msteams: links and the link is a teams.microsoft.com/l/ one, else the https join link.
    /// </summary>
    public static async Task<string> JoinLinkAsync(string joinUrl) =>
        ChatText.AppLink(joinUrl) is { } app && await TeamsAppAsync() ? app : joinUrl;

    private static bool? _teamsApp;
    /// <summary>An app on this PC opens msteams: links (the Teams app), as Windows says. Asked once.</summary>
    public static async Task<bool> TeamsAppAsync()
    {
        if (_teamsApp is { } known) return known;
        try
        {
            var support = await Windows.System.Launcher.QueryUriSupportAsync(new Uri("msteams://teams.microsoft.com/"), Windows.System.LaunchQuerySupportType.Uri);
            _teamsApp = support == Windows.System.LaunchQuerySupportStatus.Available;
        }
        catch (Exception ex)
        {
            Log.Write("teams chat: can't tell whether the Teams app is here: " + ex.Message);
            _teamsApp = false;
        }
        return _teamsApp.Value;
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
            Log.Write($"teams chat: allow: {ex.GetType().Name} {ex.ErrorCode}: {ex.Message}");
            SetState(ChatState.NeedsConsent, ex.ErrorCode == MsalError.AuthenticationCanceledError ? "Cancelled." : "Microsoft didn't allow chat: " + ex.Message);
            return false;
        }
        var first = await RefreshAsync();
        return first.Ok;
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
        }
        _clientFor = account;
        return _client = new ChatClient(_http,
            t => TeamsClock.Instance.ChatTokenAsync(false, t),
            me,
            t => TeamsClock.Instance.MeetingTokenAsync(true, t));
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
