using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Crew.Core.Teams;

/// <summary>
/// One chat's messages as Crew keeps them on this PC, so it opens at once and Teams is asked only for what changed: the
/// messages (newest first) and Teams' events without a gap between them, where the ones before start, and the time to
/// ask from next.
/// </summary>
public sealed class ChatKept(string chatId)
{
    /// <summary>The most kept on disk; more is read back from Teams when the user scrolls that far.</summary>
    public const int SavedMax = 120;

    private readonly object _gate = new();
    private readonly Dictionary<string, ChatPost> _posts = [];
    private readonly Dictionary<string, ChatEvent> _events = [];
    private readonly List<ChatCallEvent> _calls = [];
    private DateTimeOffset? _earlier;

    public string ChatId { get; } = chatId;

    /// <summary>The time to ask Teams from; null before the first read.</summary>
    public DateTimeOffset? Since { get; private set; }

    /// <summary>Changed since it was last saved.</summary>
    public bool Dirty { get; private set; }

    /// <summary>The latest page as Teams has it, in place of what was kept (the first read, or after a gap).</summary>
    public void Replace(MessagePage page, DateTimeOffset now)
    {
        lock (_gate)
        {
            _posts.Clear();
            _events.Clear();
            _calls.Clear();
            Put(page.Messages, page.Events, page.Calls);
            _earlier = page.Earlier;
            var latest = page.Messages.Select(m => m.Modified).Concat(page.Calls.Select(c => c.At)).Concat((page.Events ?? []).Select(e => e.At)).ToList();
            Since = latest.Count > 0 ? latest.Max() : now.AddMinutes(-1);
            Dirty = true;
        }
    }

    /// <summary>
    /// What changed, put in place: new and edited messages, deleted ones gone. A change to a message older than the ones
    /// kept is left out. <paramref name="asked"/>: the answer to asking from <see cref="Since"/>, which then moves on;
    /// not for news heard another way, which may have skipped something.
    /// </summary>
    public void Merge(ChatChanges changes, bool asked)
    {
        lock (_gate)
        {
            if (Since is null) return;
            foreach (var m in changes.Messages)
                if (m.Deleted) Dirty |= _posts.Remove(m.Id);
            Put(changes.Messages.Where(m => !m.Deleted && !(_earlier is { } e && m.At < e)), (changes.Events ?? []).Where(x => !(_earlier is { } e && x.At < e)), changes.Calls);
            if (asked && changes.Until > Since) { Since = changes.Until; Dirty = true; }
        }
    }

    /// <summary>A message the user sent.</summary>
    public void Sent(ChatPost post)
    {
        lock (_gate)
            if (Since is not null) Put([post], null, []);
    }

    /// <summary>The page before the ones kept, read from Teams.</summary>
    public void Before(MessagePage page)
    {
        lock (_gate)
        {
            if (Since is null) return;
            Put(page.Messages, page.Events, page.Calls);
            _earlier = page.Earlier;
        }
    }

    private void Put(IEnumerable<ChatPost> posts, IEnumerable<ChatEvent>? events, IEnumerable<ChatCallEvent> calls)
    {
        foreach (var p in posts)
        {
            // The same change read twice, or an older copy of the message: nothing to do.
            if (_posts.TryGetValue(p.Id, out var had) && had.Modified >= p.Modified) continue;
            _posts[p.Id] = p;
            Dirty = true;
        }
        foreach (var e in events ?? [])
            if (_events.TryAdd(e.Id, e)) Dirty = true;
        foreach (var c in calls)
            if (!_calls.Contains(c)) { _calls.Add(c); Dirty = true; }
    }

    /// <summary>
    /// The newest <paramref name="top"/> messages, or more to reach back to <paramref name="from"/> (what the view already
    /// shows); <see cref="MessagePage.Earlier"/> says where the ones before start, kept here or not. Null before the
    /// first read.
    /// </summary>
    public MessagePage? Latest(int top, DateTimeOffset? from = null)
    {
        lock (_gate)
        {
            if (Since is null) return null;
            var all = _posts.Values.OrderByDescending(p => p.At).ToList();
            return Page(all, Math.Max(top, from is { } f ? all.Count(p => p.At >= f) : 0), null);
        }
    }

    /// <summary>The kept messages sent before <paramref name="before"/>, at most <paramref name="top"/>; null when none are (Teams has them).</summary>
    public MessagePage? Earlier(DateTimeOffset before, int top)
    {
        lock (_gate)
        {
            var all = _posts.Values.Where(p => p.At < before).OrderByDescending(p => p.At).ToList();
            return Since is null || all.Count == 0 ? null : Page(all, top, before);
        }
    }

    private MessagePage Page(List<ChatPost> all, int top, DateTimeOffset? before)
    {
        var shown = all.Take(top).ToList();
        var more = all.Count > shown.Count;
        var oldest = more ? shown[^1].At : (DateTimeOffset?)null;
        return new MessagePage(shown, oldest ?? _earlier, _calls.ToList(),
            _events.Values.Where(e => (oldest is null || e.At >= oldest) && (before is null || e.At < before)).OrderBy(e => e.At).ToList());
    }

    private sealed record Saved(string ChatId, DateTimeOffset Since, DateTimeOffset? Earlier, List<ChatPost> Posts, List<ChatEvent> Events, List<ChatCallEvent> Calls);

    internal byte[] Save()
    {
        lock (_gate)
        {
            var page = Page(_posts.Values.OrderByDescending(p => p.At).ToList(), SavedMax, null);
            Dirty = false;
            return JsonSerializer.SerializeToUtf8Bytes(new Saved(ChatId, Since ?? default, page.Earlier, [.. page.Messages], [.. page.Events ?? []], _calls.TakeLast(40).ToList()), ChatStore.Json);
        }
    }

    internal static ChatKept? Read(byte[] json, string chatId)
    {
        if (JsonSerializer.Deserialize<Saved>(json, ChatStore.Json) is not { } s || s.ChatId != chatId || s.Since == default) return null;
        var kept = new ChatKept(chatId);
        kept.Put(s.Posts, s.Events, s.Calls);
        kept._earlier = s.Earlier;
        kept.Since = s.Since;
        kept.Dirty = false;
        return kept;
    }
}

/// <summary>
/// The chats kept on this PC, one file each and one for the chat list, all encrypted (<paramref name="protect"/>: for
/// the Windows user, so another account on the PC can't read them). A file that can't be read is as if it weren't there:
/// Teams has everything. Chats not opened for <see cref="KeepFor"/> are deleted.
/// </summary>
public sealed class ChatStore(string folder, Func<byte[], Task<byte[]>> protect, Func<byte[], Task<byte[]>> unprotect, Action<string>? log = null)
{
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);
    internal static readonly JsonSerializerOptions Json = new() { IgnoreReadOnlyProperties = true };

    private readonly Dictionary<string, ChatKept> _kept = [];
    private readonly SemaphoreSlim _disk = new(1, 1);
    private int _era; // moves on at Clear: a read or a save begun before it leaves nothing behind

    /// <summary>The chat as kept in memory; null when it isn't there (<see cref="OpenAsync"/> looks on disk).</summary>
    public ChatKept? Get(string chatId)
    {
        lock (_kept) return _kept.GetValueOrDefault(chatId);
    }

    /// <summary>The chat as kept, from disk the first time; empty (<see cref="ChatKept.Since"/> null) when it never was.</summary>
    public async Task<ChatKept> OpenAsync(string chatId)
    {
        if (Get(chatId) is { } here) return here;
        var era = _era;
        ChatKept? read = null;
        if (await ReadAsync(FileOf(chatId)) is { } json)
            try { read = ChatKept.Read(json, chatId); }
            catch (Exception ex) when (ex is JsonException or NotSupportedException) { log?.Invoke("chat store: a chat couldn't be read: " + ex.GetType().Name); }
        lock (_kept)
        {
            if (_kept.TryGetValue(chatId, out var now)) return now;
            var kept = era == _era && read is not null ? read : new ChatKept(chatId);
            return _kept[chatId] = kept;
        }
    }

    public async Task SaveAsync(ChatKept chat)
    {
        if (!chat.Dirty || chat.Since is null || !ReferenceEquals(Get(chat.ChatId), chat)) return;
        await WriteAsync(FileOf(chat.ChatId), chat.Save());
    }

    /// <summary>The chat list as last read; none when it never was.</summary>
    public async Task<IReadOnlyList<ChatThread>> ListAsync()
    {
        try { return await ReadAsync(ListFile) is { } json ? JsonSerializer.Deserialize<List<ChatThread>>(json, Json) ?? [] : []; }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { return []; }
    }

    public Task SaveListAsync(IReadOnlyList<ChatThread> chats) => WriteAsync(ListFile, JsonSerializer.SerializeToUtf8Bytes(chats, Json));

    /// <summary>Forgets everything (another account, Microsoft disconnected).</summary>
    public async Task ClearAsync()
    {
        lock (_kept)
        {
            _era++;
            _kept.Clear();
        }
        await _disk.WaitAsync();
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log?.Invoke("chat store: couldn't clear: " + ex.Message); }
        finally { _disk.Release(); }
    }

    /// <summary>Deletes chats not opened for a while.</summary>
    public async Task TidyAsync(DateTime utcNow)
    {
        await _disk.WaitAsync();
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (var file in new DirectoryInfo(folder).GetFiles())
                if (utcNow - file.LastWriteTimeUtc > KeepFor) file.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log?.Invoke("chat store: couldn't tidy: " + ex.Message); }
        finally { _disk.Release(); }
    }

    private string ListFile => Path.Combine(folder, "list.bin");
    private string FileOf(string chatId) => Path.Combine(folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(chatId)))[..32] + ".bin");

    private async Task<byte[]?> ReadAsync(string file)
    {
        await _disk.WaitAsync();
        try { return File.Exists(file) ? await unprotect(await File.ReadAllBytesAsync(file)) : null; }
        catch (Exception ex) { log?.Invoke("chat store: read failed: " + ex.GetType().Name); return null; }
        finally { _disk.Release(); }
    }

    private async Task WriteAsync(string file, byte[] json)
    {
        var era = _era;
        await _disk.WaitAsync();
        try
        {
            var data = await protect(json);
            if (era != _era) return;
            Directory.CreateDirectory(folder);
            await File.WriteAllBytesAsync(file + ".part", data);
            File.Move(file + ".part", file, overwrite: true);
        }
        catch (Exception ex) { log?.Invoke("chat store: save failed: " + ex.GetType().Name); }
        finally { _disk.Release(); }
    }
}
