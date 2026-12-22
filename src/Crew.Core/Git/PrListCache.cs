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
    private readonly object _fileGate = new();
    private Dictionary<string, Entry>? _entries;

    /// <summary>The same for the same repos and filter, whatever the repos' order or case. Hidden lists what All open does.</summary>
    public static string Key(IEnumerable<string> repos, PrFilter f) =>
        string.Join("|", repos.Select(r => r.TrimEnd('\\', '/').ToLowerInvariant()).Order(StringComparer.Ordinal)) + "\n" + JsonSerializer.Serialize(PrBatch.Asked(f));

    public Entry? Get(string key)
    {
        lock (_gate) return Load().TryGetValue(key, out var e) ? e : null;
    }

    /// <summary>Remembers a list and writes the file (call it off the UI thread).</summary>
    public void Put(string key, IReadOnlyList<PrDetails> prs, DateTimeOffset fetchedAt)
    {
        Keep([new(key, prs)], fetchedAt);
        Save();
    }

    /// <summary>Remembers lists, in memory only: <see cref="Save"/> writes them.</summary>
    public void Keep(IEnumerable<KeyValuePair<string, IReadOnlyList<PrDetails>>> lists, DateTimeOffset fetchedAt)
    {
        lock (_gate)
        {
            var all = Load();
            foreach (var (key, prs) in lists) all[key] = new Entry(fetchedAt, [.. prs]);
            foreach (var old in all.OrderByDescending(e => e.Value.FetchedAt).Skip(keep).Select(e => e.Key).ToList()) all.Remove(old);
        }
    }

    /// <summary>Every open pull request in the kept lists, once each (the most recently fetched copy), newest update first: no call to GitHub.</summary>
    public IReadOnlyList<PrDetails> Open()
    {
        lock (_gate)
            return Load().Values.OrderByDescending(e => e.FetchedAt).SelectMany(e => e.Prs)
                .Where(p => p.State.Equals("OPEN", StringComparison.OrdinalIgnoreCase))
                .DistinctBy(p => (p.Repo.ToLowerInvariant(), p.Pr.Number)).OrderByDescending(p => p.UpdatedAt).ToList();
    }

    /// <summary>Takes an open pull request out of every list (it was merged or closed), in memory only.</summary>
    public void Remove(string repo, int number)
    {
        lock (_gate)
        {
            var all = Load();
            bool It(PrDetails p) => p.Pr.Number == number && p.Repo.Equals(repo, StringComparison.OrdinalIgnoreCase) && p.State.Equals("OPEN", StringComparison.OrdinalIgnoreCase);
            foreach (var (key, e) in all.Where(x => x.Value.Prs.Any(It)).ToList()) all[key] = e with { Prs = e.Prs.Where(p => !It(p)).ToList() };
        }
    }

    /// <summary>
    /// Writes the file (call it off the UI thread), outside the lock <see cref="Get"/> takes: a view picked meanwhile
    /// doesn't wait for the disk.
    /// </summary>
    public void Save()
    {
        lock (_fileGate) // one write at a time, each with the lists as they are then: the last one has them all
        {
            Dictionary<string, Entry> now;
            lock (_gate) now = new(Load());
            try
            {
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(now));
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
