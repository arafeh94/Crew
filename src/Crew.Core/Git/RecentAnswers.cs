namespace Crew.Core.Git;

/// <summary>The last <paramref name="keep"/> answers used, by what was asked, for questions whose answer never changes.</summary>
public sealed class RecentAnswers<T>(int keep) where T : class
{
    private readonly Dictionary<string, LinkedListNode<(string Key, T Value)>> _byKey = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Key, T Value)> _latest = new();

    public T? Get(string key)
    {
        lock (_byKey)
        {
            if (!_byKey.TryGetValue(key, out var node)) return null;
            _latest.Remove(node);
            _latest.AddFirst(node);
            return node.Value.Value;
        }
    }

    public void Keep(string key, T value)
    {
        lock (_byKey)
        {
            if (_byKey.Remove(key, out var old)) _latest.Remove(old);
            _byKey[key] = _latest.AddFirst((key, value));
            while (_latest.Count > keep)
            {
                _byKey.Remove(_latest.Last!.Value.Key);
                _latest.RemoveLast();
            }
        }
    }
}
