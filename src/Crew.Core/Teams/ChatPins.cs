using System.Text.Json;

namespace Crew.Core.Teams;

/// <summary>The Chats list's filters (design A's chips).</summary>
public enum ChatFilter { All, Unread, People, Groups }

/// <summary>
/// The chats pinned to the top of the list, kept by Crew (Teams tells no app which chats are pinned): their ids, in the
/// order they were pinned, in a file of their own. Pin and Unpin write it at once.
/// </summary>
public sealed class ChatPins(string path)
{
    private readonly object _gate = new();
    private List<string>? _ids;

    public IReadOnlyList<string> Ids
    {
        get { lock (_gate) return [.. Load()]; }
    }

    public bool Has(string chatId)
    {
        lock (_gate) return Load().Contains(chatId, StringComparer.Ordinal);
    }

    /// <summary>Pins the chat (at the end) or unpins it, and writes the file. Whether it's pinned now.</summary>
    public bool Toggle(string chatId)
    {
        bool on;
        List<string> now;
        lock (_gate)
        {
            var ids = Load();
            on = ids.RemoveAll(i => i == chatId) == 0;
            if (on) ids.Add(chatId);
            now = [.. ids];
        }
        try
        {
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(now));
            File.Move(tmp, path, overwrite: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return on;
    }

    private List<string> Load()
    {
        if (_ids is not null) return _ids;
        try { _ids = File.Exists(path) ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path)) ?? [] : []; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { _ids = []; }
        return _ids;
    }

    /// <summary>The chats a chip keeps: unread ones, one-to-one chats (People), or group chats.</summary>
    public static IReadOnlyList<ChatThread> Filter(IReadOnlyList<ChatThread> chats, ChatFilter filter) => filter switch
    {
        ChatFilter.Unread => chats.Where(c => c.Unread).ToList(),
        ChatFilter.People => chats.Where(c => c.Kind == ChatKind.OneOnOne).ToList(),
        ChatFilter.Groups => chats.Where(c => c.Kind == ChatKind.Group).ToList(),
        _ => chats,
    };

    /// <summary>The list split in two: the pinned chats in the order they were pinned, then the rest in their order.</summary>
    public static (IReadOnlyList<ChatThread> Pinned, IReadOnlyList<ChatThread> Others) Split(IReadOnlyList<ChatThread> chats, IReadOnlyList<string> pins)
    {
        if (pins.Count == 0) return ([], chats);
        var set = pins.ToHashSet(StringComparer.Ordinal);
        var byId = chats.Where(c => set.Contains(c.Id)).ToDictionary(c => c.Id, StringComparer.Ordinal);
        return (pins.Where(byId.ContainsKey).Select(i => byId[i]).ToList(), chats.Where(c => !set.Contains(c.Id)).ToList());
    }
}
