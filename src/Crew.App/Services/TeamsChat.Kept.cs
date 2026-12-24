using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text;
using Crew.Core.Jira;
using Crew.Core.Teams;
using Microsoft.Identity.Client;
using Windows.Security.Cryptography.DataProtection;

namespace Crew.App.Services;

/// <summary>
/// The chats kept on this PC (<see cref="ChatStore"/>), so a chat opens at once and Teams is asked only for what changed
/// since; and what travels with a message: pictures and files. Kept under LocalState\chats, a folder per Microsoft
/// account, encrypted for the Windows user; gone when Microsoft is disconnected or another account connects.
/// </summary>
public sealed partial class TeamsChat
{
    private static string KeptRoot => Path.Combine(Paths.LocalState, "chats");
    private readonly object _storeGate = new();
    private ChatStore? _store;
    private string? _storeFor;

    private ChatStore Store
    {
        get
        {
            lock (_storeGate)
            {
                var account = S.TeamsAccount.Trim().ToLowerInvariant();
                if (_store is not null && _storeFor == account) return _store;
                if (_store is { } old) _ = old.ClearAsync();
                var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(account)))[..16];
                var store = new ChatStore(Path.Combine(KeptRoot, name), ProtectAsync, UnprotectAsync, Log.Write);
                _storeFor = account;
                _ = Task.Run(async () =>
                {
                    DeleteKept(except: name);
                    await store.TidyAsync(DateTime.UtcNow);
                });
                return _store = store;
            }
        }
    }

    /// <summary>Forgets every chat kept here, and the pictures read from them.</summary>
    private void ForgetKept()
    {
        ChatStore? store;
        lock (_storeGate) (store, _store, _storeFor) = (_store, null, null);
        _ = Task.Run(async () =>
        {
            if (store is not null) await store.ClearAsync();
            DeleteKept(except: null);
            ChatPictures.Forget();
        });
    }

    private static void DeleteKept(string? except)
    {
        try
        {
            if (!Directory.Exists(KeptRoot)) return;
            foreach (var dir in Directory.GetDirectories(KeptRoot))
                if (Path.GetFileName(dir) != except) Directory.Delete(dir, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write("chat store: another account's not deleted: " + ex.Message); }
    }

    private static async Task<byte[]> ProtectAsync(byte[] data) =>
        (await new DataProtectionProvider("LOCAL=user").ProtectAsync(data.AsBuffer())).ToArray();

    private static async Task<byte[]> UnprotectAsync(byte[] data) =>
        (await new DataProtectionProvider().UnprotectAsync(data.AsBuffer())).ToArray();

    private void Save(ChatKept kept)
    {
        var store = Store;
        _ = Task.Run(() => store.SaveAsync(kept));
    }

    /// <summary>The chat list from last time, until Teams is read.</summary>
    private async Task ShowKeptListAsync()
    {
        if (_inbox.Chats.Count > 0) return;
        var store = Store;
        var chats = await Task.Run(store.ListAsync);
        if (!ReferenceEquals(store, _store) || !_inbox.Show(chats)) return;
        Log.Write($"teams chat: {chats.Count} chats from this PC");
        Raise();
    }

    /// <summary>
    /// A chat as kept on this PC, without asking Teams: its newest messages, back to <paramref name="from"/> when the
    /// view shows more. Null when it was never read here.
    /// </summary>
    public async Task<MessagePage?> KeptAsync(string chatId, DateTimeOffset? from = null)
    {
        if (!TeamsClock.Connected) return null;
        var store = Store;
        var kept = store.Get(chatId) ?? await Task.Run(() => store.OpenAsync(chatId));
        return kept.Latest(FirstPage, from);
    }

    /// <summary>
    /// Opens a chat and brings it up to date: one kept here asks Teams only for what changed since; one never read, or
    /// with more changes than an answer holds, is read again. The page is what the view should show, back to
    /// <paramref name="from"/> (the oldest it shows now). While the checker runs, its changes are followed
    /// (<see cref="ConversationChanged"/>). Doesn't mark it read: <see cref="MarkReadAsync"/> does, when the user reads it.
    /// </summary>
    public async Task<ChatResult<MessagePage>> OpenAsync(string chatId, DateTimeOffset? from = null, CancellationToken ct = default)
    {
        var conversation = new ChatConversation(chatId);
        lock (_openGate) _open = conversation;
        ChatKept? kept = null;
        if (TeamsClock.Connected)
        {
            var store = Store;
            kept = store.Get(chatId) ?? await Task.Run(() => store.OpenAsync(chatId), ct);
        }
        if (kept?.Since is { } since)
        {
            Follow(kept.Latest(FirstPage, from)!, since);
            var changes = await RunAsync("chat changes", (c, t) => c.ChangesAsync(chatId, since, t), ct);
            if (!changes.Ok) return changes.As<MessagePage>();
            if (!changes.Value!.More)
            {
                kept.Merge(changes.Value, asked: true);
                Save(kept);
                return Shown(kept.Latest(FirstPage, from)!, kept.Since);
            }
        }
        var page = await RunAsync("open chat", (c, t) => c.MessagesAsync(chatId, FirstPage, t), ct);
        if (!page.Ok && Asked(chatId) is { } asked)
        {
            // Opened before Teams answered (Expected), and there was no such chat yet: once it is made, read again.
            var made = await asked.Made;
            if (!made.Ok) return made.As<MessagePage>();
            if (made.Value!.Id != chatId) return ChatResult<MessagePage>.Of(new MessagePage([], null, [])); // under another id: the view goes there
            page = await RunAsync("open chat", (c, t) => c.MessagesAsync(chatId, FirstPage, t), ct);
        }
        if (!page.Ok) return page;
        if (kept is null) return Shown(page.Value!, null);
        kept.Replace(page.Value!, DateTimeOffset.UtcNow);
        Save(kept);
        return Shown(kept.Latest(FirstPage)!, kept.Since);

        void Follow(MessagePage p, DateTimeOffset? at)
        {
            lock (_openGate)
                if (_open == conversation) conversation.Load(p, DateTimeOffset.UtcNow, at);
        }
        ChatResult<MessagePage> Shown(MessagePage p, DateTimeOffset? at)
        {
            Follow(p, at);
            foreach (var m in p.Messages) _inbox.Tell(m.Id); // on screen: no toast for these
            return ChatResult<MessagePage>.Of(p);
        }
    }

    /// <summary>A chat's earlier messages, before the page's <see cref="MessagePage.Earlier"/> (scrolling back): from this PC, else Teams.</summary>
    public async Task<ChatResult<MessagePage>> EarlierAsync(string chatId, DateTimeOffset before, CancellationToken ct = default)
    {
        var kept = Store.Get(chatId);
        if (kept?.Earlier(before, FirstPage) is { } here) return ChatResult<MessagePage>.Of(here);
        var page = await RunAsync("earlier messages", (c, t) => c.MessagesAsync(chatId, FirstPage, t, before), ct);
        if (page.Ok) kept?.Before(page.Value!);
        return page;
    }

    // ---------------------------------------------------------------- pictures and files

    private readonly HttpClient _uploads = new() { Timeout = TimeSpan.FromMinutes(5) };
    private ChatClient? _uploader; // the same client with time for a message carrying pictures

    /// <summary>A message's picture, from Teams.</summary>
    internal async Task<byte[]> PictureAsync(string url)
    {
        var got = await RunAsync("picture", async (c, t) =>
        {
            try { return ChatResult<byte[]>.Of(await c.PictureAsync(url, t)); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return new(null, ChatProblem.Failed, ex.Message); }
        }, CancellationToken.None);
        return got.Value ?? throw new IOException(got.Error ?? "Teams didn't send the picture.");
    }

    /// <summary>Whether Crew may send files in chats: known once asked (silently) or allowed; null before.</summary>
    public bool? FilesAllowed { get; private set; }

    /// <summary>Asks silently whether the user allowed files (<see cref="TeamsClock.FileScopes"/>).</summary>
    public async Task<bool> CheckFilesAllowedAsync()
    {
        if (FilesAllowed == true) return true;
        try
        {
            await TeamsClock.Instance.FileTokenAsync(false, CancellationToken.None);
            FilesAllowed = true;
        }
        catch (Exception ex) when (ex is MsalException or HttpRequestException)
        {
            FilesAllowed = false;
        }
        return FilesAllowed == true;
    }

    /// <summary>Allow: Microsoft's window for sending files. Null when allowed, else what went wrong.</summary>
    public async Task<string?> AllowFilesAsync()
    {
        try
        {
            await TeamsClock.Instance.FileTokenAsync(true, CancellationToken.None);
            FilesAllowed = true;
            return null;
        }
        catch (MsalException ex)
        {
            Log.Write("teams chat: allow files: " + Said(ex));
            return ex.ErrorCode == MsalError.AuthenticationCanceledError ? "Cancelled." : "Microsoft didn't allow Crew to send files.";
        }
        catch (HttpRequestException ex) { return "Couldn't reach Microsoft: " + ex.Message; }
    }

    /// <summary>
    /// A widget's file (crew.shareFile): into the user's OneDrive, readable by <paramref name="people"/> (user ids).
    /// Microsoft's window the first time, when files aren't allowed yet. Throws with what went wrong.
    /// </summary>
    public async Task<SharedFile> ShareTextAsync(string name, string text, IReadOnlyList<string> people)
    {
        if (!await CheckFilesAllowedAsync() && await AllowFilesAsync() is { } refused) throw new InvalidOperationException(refused);
        return await new ChatFilesClient(_uploads, t => TeamsClock.Instance.FileTokenAsync(false, t))
            .ShareAsync(name, System.Text.Encoding.UTF8.GetBytes(text), people, null, CancellationToken.None);
    }

    /// <summary>Puts a file in the user's OneDrive and shares it with the chat's people, to send in a message.</summary>
    public async Task<ChatResult<SharedFile>> ShareAsync(ChatThread chat, UploadFile file, Action<long> progress)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var shared = await new ChatFilesClient(_uploads, t => TeamsClock.Instance.FileTokenAsync(false, t))
                .ShareAsync(file.FileName, file.Data, [.. chat.Members.Select(m => m.UserId).Where(id => id.Length > 0)], progress, CancellationToken.None);
            Log.Write($"timing: teams chat file sent ({ChatView.Size(file.Data.Length)}) in {watch.ElapsedMilliseconds} ms");
            return ChatResult<SharedFile>.Of(shared);
        }
        catch (MsalException ex)
        {
            FilesAllowed = false;
            Log.Write("teams chat: file: " + Said(ex));
            return new(null, ChatProblem.NeedsSignIn, "Allow Crew to send files.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Log.Write("teams chat: file: " + ex.GetType().Name + " " + (ex as HttpRequestException)?.StatusCode);
            return new(null, ChatProblem.Failed, ex is TaskCanceledException ? $"{file.FileName} took too long to send." : $"Couldn't send {file.FileName}: {ex.Message}");
        }
    }
}
