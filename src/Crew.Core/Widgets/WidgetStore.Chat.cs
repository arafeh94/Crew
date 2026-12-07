using System.Text.Json;

namespace Crew.Core.Widgets;

/// <summary>
/// The widget's conversation with its builder agent (<see cref="WidgetChat"/>): conversation.json next to widget.json,
/// so it outlives restarts, saves and undos, stays out of the widget's own files (and its .zip), and goes when the
/// widget is deleted.
/// </summary>
public sealed partial class WidgetStore
{
    private string ChatPath(string id) => Path.Combine(Dir(id), "conversation.json");

    /// <summary>The turns, oldest first; none when there is no conversation yet (or the file can't be read).</summary>
    public IReadOnlyList<ChatTurn> Chat(string id)
    {
        var path = ChatPath(id);
        if (!File.Exists(path)) return [];
        try { return JsonSerializer.Deserialize<List<ChatTurn>>(File.ReadAllText(path), Json) ?? []; }
        catch (JsonException) { return []; }
    }

    public void PutChat(string id, IReadOnlyList<ChatTurn> turns)
    {
        if (!Directory.Exists(Dir(id))) return; // deleted meanwhile (a discarded widget whose answer came late)
        var path = ChatPath(id);
        File.WriteAllText(path + ".part", JsonSerializer.Serialize(turns, Json));
        File.Move(path + ".part", path, overwrite: true);
    }
}
