namespace Crew.Core.Teams;

/// <summary>
/// Turns "a chat changed" (from any <see cref="IChatSignal"/>) into reads: one read of that chat's changes since the
/// last one (<see cref="ChatClient.ChangesAsync"/>), handed to the engine (TeamsChat.Take). "Something changed" (null:
/// just connected, back after a drop, Graph missed some) is a catch-up: one read of the chat list, then one read of
/// each chat whose newest message is newer than what was last read of it, and of the open chat. Notices for a chat
/// already waiting are one read; a chat the engine doesn't know yet (a new chat) is a catch-up, so it comes into the
/// list. Each chat is read from where the last read stopped, so a repeat costs one read that finds nothing.
/// </summary>
/// <param name="changes">Reads a chat's changes since a time (ChatClient.ChangesAsync through the engine).</param>
/// <param name="list">Reads the chat list (the engine's RefreshAsync, which also tells it the list).</param>
/// <param name="take">Hands a chat's changes to the engine.</param>
/// <param name="since">The engine's own idea of where a chat's reads start (the open chat's last check, else the time of
/// the chat's newest message); null when the engine doesn't know the chat.</param>
/// <param name="open">The chat on screen, or null.</param>
public sealed class ChatFeed(
    Func<string, DateTimeOffset, CancellationToken, Task<ChatResult<ChatChanges>>> changes,
    Func<CancellationToken, Task<ChatResult<IReadOnlyList<ChatThread>>>> list,
    Action<string, ChatChanges> take,
    Func<string, DateTimeOffset?> since,
    Func<string?> open,
    TimeProvider? time = null,
    Action<string>? log = null)
{
    /// <summary>A catch-up reads this many chats at most (the newest); the others' newest messages came with the list.</summary>
    public const int CatchUpMax = 20;

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly object _gate = new();
    private readonly List<string> _pending = [];
    private readonly Dictionary<string, DateTimeOffset> _read = [];
    // Chats a list read didn't bring (meeting chats, which the engine leaves out): their notices are let go for a while.
    private readonly Dictionary<string, DateTimeOffset> _unlisted = [];
    public static readonly TimeSpan UnlistedFor = TimeSpan.FromHours(6);
    private bool _catchUp;
    private DateTimeOffset _start = DateTimeOffset.MinValue;
    private readonly SemaphoreSlim _wake = new(0, int.MaxValue);
    private DateTimeOffset _quietUntil;

    /// <summary>Chat reads done (for the log and tests).</summary>
    public int Reads { get; private set; }

    /// <summary>
    /// Starts over from now: what came before isn't news (the first catch-up's list read sets the start, as the
    /// engine's first read does). Called when following starts.
    /// </summary>
    public void Reset()
    {
        lock (_gate)
        {
            _pending.Clear();
            _read.Clear();
            _unlisted.Clear();
            _catchUp = false;
            _start = _time.GetUtcNow() - TimeSpan.FromMinutes(1);
        }
    }

    /// <summary>A chat changed (null: something may have, catch up). Returns at once; <see cref="RunAsync"/> reads.</summary>
    public void Notice(string? chatId)
    {
        lock (_gate)
        {
            if (_start == DateTimeOffset.MinValue) _start = _time.GetUtcNow() - TimeSpan.FromMinutes(1);
            if (chatId is null) _catchUp = true;
            else if (!_pending.Contains(chatId)) _pending.Add(chatId);
        }
        _wake.Release();
    }

    /// <summary>Reads as notices come, until cancelled.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await _wake.WaitAsync(ct);
            var quiet = _quietUntil - _time.GetUtcNow();
            if (quiet > TimeSpan.Zero) await Task.Delay(quiet, _time, ct);
            try { await PumpAsync(ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { log?.Invoke("chat feed: " + ex.Message); }
        }
    }

    /// <summary>
    /// Does what is waiting now: the catch-up first (it covers every chat), then each chat once. Stops while Teams
    /// asks to wait (a 429); <see cref="RunAsync"/> carries on after.
    /// </summary>
    public async Task PumpAsync(CancellationToken ct)
    {
        while (_quietUntil <= _time.GetUtcNow())
        {
            bool catchUp;
            string? chat = null;
            lock (_gate)
            {
                catchUp = _catchUp;
                _catchUp = false;
                if (!catchUp && _pending.Count > 0)
                {
                    chat = _pending[0];
                    _pending.RemoveAt(0);
                }
            }
            if (catchUp) await CatchUpAsync(ct);
            else if (chat is not null) await ChatAsync(chat, ct);
            else return;
        }
    }

    private async Task ChatAsync(string chatId, CancellationToken ct)
    {
        if (since(chatId) is not { } known)
        {
            lock (_gate)
                if (_unlisted.TryGetValue(chatId, out var at) && _time.GetUtcNow() - at < UnlistedFor) return;
            // A chat the engine doesn't know (someone started it): the list brings it in, and reads it.
            await CatchUpAsync(ct);
            if (since(chatId) is null)
                lock (_gate) _unlisted[chatId] = _time.GetUtcNow();
            return;
        }
        await ReadAsync(chatId, Max(From(chatId), known), ct);
    }

    private async Task CatchUpAsync(CancellationToken ct)
    {
        // Notices waiting now are covered: a new message shows in the list (and its chat is read), and an edit or a
        // deletion matters only in the open chat, which is always read.
        lock (_gate) _pending.Clear();
        var chats = await list(ct);
        if (!chats.Ok)
        {
            Failed(chats.Problem, chats.RetryAfter, null, catchUp: true);
            return;
        }
        var openId = open();
        var due = chats.Value!
            .Where(c => c.Updated > From(c.Id) || c.Id == openId)
            .OrderByDescending(c => c.Id == openId).ThenByDescending(c => c.Updated)
            .ToList();
        foreach (var c in due.Take(CatchUpMax))
        {
            await ReadAsync(c.Id, c.Id == openId ? Max(From(c.Id), since(c.Id) ?? From(c.Id)) : From(c.Id), ct);
            lock (_gate) // read up to now: at least as far as the list's newest message
                if (_read.TryGetValue(c.Id, out var t) && t < c.Updated) _read[c.Id] = c.Updated;
        }
        // Past the limit: their newest messages came with the list; later reads start from there.
        lock (_gate)
            foreach (var c in due.Skip(CatchUpMax))
                _read[c.Id] = c.Updated;
    }

    private async Task ReadAsync(string chatId, DateTimeOffset from, CancellationToken ct)
    {
        var read = await changes(chatId, from, ct);
        Reads++;
        if (!read.Ok)
        {
            Failed(read.Problem, read.RetryAfter, chatId, catchUp: false);
            return;
        }
        lock (_gate) _read[chatId] = Max(read.Value!.Until, from);
        take(chatId, read.Value!);
    }

    /// <summary>A read that failed: after a 429, the same again once Teams' wait is over; otherwise dropped (logged).</summary>
    private void Failed(ChatProblem problem, TimeSpan? retryAfter, string? chatId, bool catchUp)
    {
        log?.Invoke($"chat feed: {(catchUp ? "catch-up" : "chat read")}: {problem}");
        if (problem != ChatProblem.Throttled) return;
        _quietUntil = _time.GetUtcNow() + (retryAfter ?? ChatClient.DefaultRetry);
        lock (_gate)
        {
            if (catchUp) _catchUp = true;
            else if (chatId is not null && !_pending.Contains(chatId)) _pending.Insert(0, chatId);
        }
        _wake.Release();
    }

    /// <summary>Where this feed's next read of a chat starts: where the last one stopped, else when following started.</summary>
    private DateTimeOffset From(string chatId)
    {
        lock (_gate) return _read.TryGetValue(chatId, out var t) ? t : _start;
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
}
