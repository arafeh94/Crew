using System.Text.Json;

namespace Crew.Core.Git;

/// <summary>
/// The last list of each Pull Requests view (its repos and filter), kept on disk so the page shows it at once, even
/// after a restart, while gh fetches it again. Keeps the <c>keep</c> most recently fetched lists.
/// </summary>
public sealed class PrListCache(string path, int keep = 24)
{
    public sealed record Entry(DateTimeOffset FetchedAt, List<PrDetails> Prs);

    private readonly object _gate = new();
    private Dictionary<string, Entry>? _entries;

    /// <summary>The same for the same repos and filter, whatever the repos' order or case.</summary>
    public static string Key(IEnumerable<string> repos, PrFilter f) =>
        string.Join("|", repos.Select(r => r.TrimEnd('\\', '/').ToLowerInvariant()).Order(StringComparer.Ordinal)) + "\n" + JsonSerializer.Serialize(f);

    public Entry? Get(string key)
    {
        lock (_gate) return Load().TryGetValue(key, out var e) ? e : null;
    }

    /// <summary>Remembers a list and writes the file (call it off the UI thread).</summary>
    public void Put(string key, IReadOnlyList<PrDetails> prs, DateTimeOffset fetchedAt)
    {
        lock (_gate)
        {
            var all = Load();
            all[key] = new Entry(fetchedAt, [.. prs]);
            foreach (var old in all.OrderByDescending(e => e.Value.FetchedAt).Skip(keep).Select(e => e.Key).ToList()) all.Remove(old);
            try
            {
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(all));
                File.Move(tmp, path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // a cache: the next fetch tries again
        }
    }

    private Dictionary<string, Entry> Load()
    {
        if (_entries is not null) return _entries;
        try { _entries = File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(path)) ?? [] : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { _entries = []; }
        return _entries;
    }
}
