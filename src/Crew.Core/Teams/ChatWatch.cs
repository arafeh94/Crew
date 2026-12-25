namespace Crew.Core.Teams;

/// <summary>A message from someone else that just arrived, and its chat when the chat list has it (for the toast).</summary>
public record ChatArrival(ChatPost Post, ChatThread? Chat);

/// <summary>
/// The chat list between two reads: which chats got a message from someone else since the last read (for the incoming
/// toast), and how many chats are unread. The first read only sets the start: what was there before Crew looked isn't
/// news. Each message is told once, whether the chat list or the open chat saw it first. Fed by whatever reads the
/// chats (Crew's checker today), so another way of hearing about messages can feed it the same way.
/// </summary>
public sealed class ChatInbox
{
    private Dictionary<string, ChatThread>? _known;
    private readonly HashSet<string> _told = [];
    private readonly Queue<string> _toldOrder = new();
    private readonly object _gate = new();

    public IReadOnlyList<ChatThread> Chats { get; private set; } = [];

    /// <summary>Chats with something unread from someone else.</summary>
    public int Unread => Chats.Count(c => c.Unread);

    /// <summary>True once a list was read.</summary>
    public bool Read => _known is not null;

    /// <summary>
    /// Takes a new read of the chat list. Returns each chat whose newest message came from someone else since the
    /// last read and isn't read yet (in Teams or Crew), newest first; nothing on the first read.
    /// </summary>
    public IReadOnlyList<ChatThread> Update(IReadOnlyList<ChatThread> chats)
    {
        lock (_gate)
        {
            var news = new List<ChatThread>();
            if (_known is not null)
                foreach (var c in chats)
                {
                    if (c.Last is not { Mine: false } last || c.ReadUntil is not null && !c.Unread) continue;
                    var before = _known.GetValueOrDefault(c.Id)?.Last;
                    if (before is not null && (before.Id == last.Id || last.At <= before.At)) continue;
                    if (TellLocked(last.Id)) news.Add(c);
                }
            // Chats beyond the page read stay known, so one coming back with an old message isn't news.
            _known ??= [];
            foreach (var c in chats) _known[c.Id] = c;
            Chats = chats;
            return news.OrderByDescending(c => c.Updated).ToList();
        }
    }

    /// <summary>
    /// The list as kept from last time, to show until Teams is read. Not a read: the first one is still the start, so
    /// what came while Crew was closed isn't told as news.
    /// </summary>
    public bool Show(IReadOnlyList<ChatThread> kept)
    {
        lock (_gate)
        {
            if (_known is not null || Chats.Count > 0 || kept.Count == 0) return false;
            Chats = kept;
            return true;
        }
    }

    /// <summary>A chat made or changed by the user (a new group, a rename): in the list at once, without news.</summary>
    public void Put(ChatThread chat)
    {
        lock (_gate)
        {
            Chats = Chats.Where(c => c.Id != chat.Id).Prepend(chat).OrderByDescending(c => c.Updated).ToList();
            if (_known is not null) _known[chat.Id] = chat;
        }
    }

    /// <summary>True the first time a message id is told (the open chat calls it for what it shows), false after.</summary>
    public bool Tell(string messageId)
    {
        lock (_gate) return TellLocked(messageId);
    }

    private bool TellLocked(string messageId)
    {
        if (!_told.Add(messageId)) return false;
        _toldOrder.Enqueue(messageId);
        if (_toldOrder.Count > 500) _told.Remove(_toldOrder.Dequeue());
        return true;
    }

    /// <summary>The chat read on this PC: no longer unread here, until the next read of the list says otherwise.</summary>
    public void MarkRead(string chatId, DateTimeOffset at)
    {
        lock (_gate)
        {
            Chats = Chats.Select(c => c.Id == chatId ? c with { Unread = false, ReadUntil = at } : c).ToList();
            if (_known?.GetValueOrDefault(chatId) is { } k) _known[chatId] = k with { Unread = false, ReadUntil = at };
        }
    }

    /// <summary>The chat marked unread from a message on: unread here at once, as Teams now has it.</summary>
    public void MarkUnread(string chatId, DateTimeOffset readUntil)
    {
        lock (_gate)
        {
            Chats = Chats.Select(c => c.Id == chatId ? c with { Unread = true, ReadUntil = readUntil } : c).ToList();
            if (_known?.GetValueOrDefault(chatId) is { } k) _known[chatId] = k with { Unread = true, ReadUntil = readUntil };
        }
    }

    /// <summary>Starts over (another account): the next read is a first read again.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _known = null;
            Chats = [];
        }
    }
}

/// <summary>
/// The open chat's messages between two checks: what is new, what was edited, what was deleted, and the call going on
/// in it (<see cref="LiveChanged"/> when that changed).
/// </summary>
public record ConversationChange(IReadOnlyList<ChatPost> Added, IReadOnlyList<ChatPost> Edited, IReadOnlyList<string> Removed,
    ChatCall? Live = null, bool LiveChanged = false)
{
    public bool Any => Added.Count + Edited.Count + Removed.Count > 0 || LiveChanged;
}

/// <summary>
/// The open chat, followed by its changes (<see cref="ChatClient.ChangesAsync"/>): the messages it knows by id, the
/// time to ask from next (so each check asks Teams only for what changed since the last one), and Teams' call events
/// (for the call going on, <see cref="Live"/>).
/// </summary>
public sealed class ChatConversation(string chatId)
{
    private readonly Dictionary<string, ChatPost> _messages = [];
    private readonly List<ChatCallEvent> _calls = [];

    public string ChatId { get; } = chatId;

    /// <summary>The time the next check asks from: the latest change seen.</summary>
    public DateTimeOffset Since { get; private set; } = DateTimeOffset.MinValue;

    /// <summary>The call or meeting going on in the chat, as its events say (null when none).</summary>
    public ChatCall? Live { get; private set; }

    /// <summary>
    /// The first page, as the chat opens: known from now on, with the check asking from its latest change (from
    /// <paramref name="now"/> less a minute when the chat has no messages yet).
    /// </summary>
    /// <param name="since">Where the check asks from instead (the chat kept on this PC knows how far it was read).</param>
    public void Load(MessagePage page, DateTimeOffset now, DateTimeOffset? since = null)
    {
        foreach (var m in page.Messages) _messages[m.Id] = m;
        foreach (var c in page.Calls)
            if (!_calls.Contains(c)) _calls.Add(c);
        Live = ChatCalls.Live(_calls, now);
        Since = _messages.Count > 0 ? _messages.Values.Max(m => m.Modified) : now.AddMinutes(-1);
        if (page.Calls.Count > 0 && page.Calls.Max(c => c.At) > Since) Since = page.Calls.Max(c => c.At);
        if (since is { } from) Since = from;
    }

    /// <summary>A message the user sent from Crew: known, so the next check doesn't show it as new.</summary>
    public void Sent(ChatPost message) => _messages[message.Id] = message;

    /// <summary>A check's answer: what is new, edited (text changed) or deleted since the last one, and the call going on.</summary>
    public ConversationChange Apply(ChatChanges changes, DateTimeOffset now)
    {
        List<ChatPost> added = [], edited = [];
        List<string> removed = [];
        foreach (var m in changes.Messages)
        {
            var had = _messages.GetValueOrDefault(m.Id);
            if (m.Deleted)
            {
                if (_messages.Remove(m.Id)) removed.Add(m.Id);
                continue;
            }
            _messages[m.Id] = m;
            if (had is null) added.Add(m);
            else if (had.Text != m.Text || had.Edited != m.Edited) edited.Add(m);
        }
        foreach (var e in changes.Calls)
            if (!_calls.Contains(e)) _calls.Add(e);
        var live = ChatCalls.Live(_calls, now);
        var liveChanged = live != Live;
        Live = live;
        if (changes.Until > Since) Since = changes.Until;
        return new ConversationChange(added, edited, removed, live, liveChanged);
    }
}
