using System.Text;

namespace Crew.Core.Kv;

/// <summary>
/// crew.kv: one widget's part of the team's store. Its names all start with widgets/&lt;gallery name&gt;/ there, so the
/// same gallery widget finds the same values on every teammate's PC, and no widget reaches another's or Crew's own.
/// </summary>
public sealed class WidgetKv(KvClient kv, string widget)
{
    /// <summary>The most names one list returns.</summary>
    public const int MaxList = 5000;

    /// <summary>What the widget's names start with in the store.</summary>
    public string Root { get; } = "widgets/" + (string.IsNullOrWhiteSpace(widget) || widget.Contains('/')
        ? throw new ArgumentException($"not a widget name: \"{widget}\"") : widget) + "/";

    /// <summary>A widget's name as the store knows it. Throws ArgumentException when it's empty or too long.</summary>
    public string Full(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("crew.kv needs a name");
        var room = KvClient.MaxKeyBytes - Encoding.UTF8.GetByteCount(Root);
        if (Encoding.UTF8.GetByteCount(name) > room) throw new ArgumentException($"a crew.kv name is at most {room} bytes here");
        return Root + name;
    }

    /// <summary>The widget's own name for one of the store's.</summary>
    public string Short(string key) => key.StartsWith(Root, StringComparison.Ordinal) ? key[Root.Length..] : "";

    public Task<KvValue?> GetAsync(string name, CancellationToken ct = default) => kv.GetAsync(Full(name), ct);

    public Task SetAsync(string name, byte[] data, string type, TimeSpan? ttl = null, CancellationToken ct = default) =>
        kv.PutAsync(Full(name), data, type, ttl, ct);

    public Task<bool> RemoveAsync(string name, CancellationToken ct = default) => kv.DeleteAsync(Full(name), ct);

    /// <summary>The widget's names starting with <paramref name="prefix"/> (all of them when empty), at most <see cref="MaxList"/>.</summary>
    public async Task<IReadOnlyList<string>> ListAsync(string prefix = "", CancellationToken ct = default)
    {
        var names = new List<string>();
        await foreach (var key in kv.ListAllAsync(Root + prefix, ct))
        {
            names.Add(Short(key));
            if (names.Count >= MaxList) break;
        }
        return names;
    }

    /// <summary>A listener for the widget's names starting with <paramref name="prefix"/>.</summary>
    public KvWatch Watch(string prefix = "") => kv.Watch(Root + prefix);

    /// <summary>A change as the page gets it: {watch, kind: "ready" | "put" | "delete" | "expire" | "reset", name}.</summary>
    public object Change(string watch, KvEvent e) => new { watch, kind = e.Kind.ToString().ToLowerInvariant(), name = Short(e.Key) };
}
