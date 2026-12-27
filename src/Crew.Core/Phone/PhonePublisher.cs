using System.Security.Cryptography;
using System.Text;

namespace Crew.Core.Phone;

/// <summary>
/// The PC's records in the account. Writes a record only when its content changed (what was sent is kept in a file, as
/// hashes), deletes what is no longer there, and cleans up by age. A record is there <b>always</b> (<see cref="Sync"/>:
/// the whole set of a type), or because a phone opened it (<see cref="Open"/>): those leave after 7 days.
/// </summary>
public sealed class PhonePublisher
{
    public static readonly TimeSpan OpenedFor = TimeSpan.FromDays(7), ResultsFor = TimeSpan.FromDays(1), ForeignAfter = TimeSpan.FromSeconds(60);

    public sealed class Sent
    {
        public string T { get; set; } = "";
        public string K { get; set; } = "";
        public string Hash { get; set; } = "";
        public bool Always { get; set; }
        public long? Opened { get; set; }
    }

    private readonly IPhoneCloud _cloud;
    private readonly PhoneIds _ids;
    private readonly string _path;
    private readonly TimeProvider _time;
    private readonly Action<string> _log;
    private readonly Dictionary<string, Sent> _sent;
    private readonly Dictionary<string, DateTimeOffset> _foreign = [];
    private readonly object _gate = new();
    private bool _serving;

    public PhonePublisher(IPhoneCloud cloud, PhoneIds ids, string path, TimeProvider time, Action<string>? log = null)
    {
        (_cloud, _ids, _path, _time, _log) = (cloud, ids, path, time, log ?? (_ => { }));
        _sent = PhoneFiles.Read<Dictionary<string, Sent>>(path) ?? [];
    }

    public PhoneIds Ids => _ids;
    public int MaxItemBytes => _cloud.MaxItemBytes;

    /// <summary>Off: nothing is written, whoever asks (another PC serves, or the phone is off here).</summary>
    public bool Serving
    {
        get { lock (_gate) return _serving; }
        set { lock (_gate) { _serving = value; _foreign.Clear(); } }
    }

    public bool Has(string type, string key) { lock (_gate) return _sent.ContainsKey(_ids.Of(type, key)); }

    /// <summary>The keys of a type that are in the account now.</summary>
    public IReadOnlyList<string> Keys(string type) { lock (_gate) return [.. _sent.Values.Where(s => s.T == type).Select(s => s.K)]; }

    /// <summary>
    /// All the records of a type that are there without asking: changed ones are written, those gone are deleted (unless a
    /// phone opened them). <paramref name="within"/>: only the keys it says yes to are looked at (one issue's comments).
    /// </summary>
    public void Sync(string type, IEnumerable<PhoneRecord> all, Func<string, bool>? within = null)
    {
        lock (_gate)
        {
            if (!_serving) return;
            var changes = new List<PhoneChange>();
            var here = new HashSet<string>();
            foreach (var r in all)
            {
                if (r.Type != type) throw new ArgumentException($"A {r.Type} among the {type} records");
                if (here.Add(_ids.Of(r.Type, r.Key))) Write(r, changes, always: true);
            }
            foreach (var (id, s) in _sent.Where(p => p.Value.T == type && p.Value.Always && !here.Contains(p.Key) && within?.Invoke(p.Value.K) != false).ToList())
            {
                s.Always = false;
                if (s.Opened is null) Drop(id, changes);
            }
            Send(changes);
        }
    }

    /// <summary>Writes one record that belongs to a type's set, without looking at the others.</summary>
    public void Put(PhoneRecord record) => One(record, always: true);

    /// <summary>Writes a record a phone asked for: it stays 7 days from now. False: too big to send.</summary>
    public bool Open(PhoneRecord record) => One(record, always: false);

    /// <summary>What a phone has was opened again and is still as it was: its 7 days start again. False: it isn't there.</summary>
    public bool Touch(string type, string key)
    {
        lock (_gate)
        {
            if (!_serving || !_sent.TryGetValue(_ids.Of(type, key), out var s)) return false;
            s.Opened = _time.GetUtcNow().ToUnixTimeMilliseconds();
            Keep();
            return true;
        }
    }

    private bool One(PhoneRecord record, bool always)
    {
        lock (_gate)
        {
            if (!_serving) return false;
            var changes = new List<PhoneChange>();
            var fits = Write(record, changes, always);
            if (changes.Count > 0) Send(changes);
            else if (fits && !always) Keep(); // opened again: its 7 days start again
            return fits;
        }
    }

    public void Remove(string type, string key)
    {
        lock (_gate)
        {
            var id = _ids.Of(type, key);
            if (!_serving || !_sent.ContainsKey(id)) return;
            var changes = new List<PhoneChange>();
            Drop(id, changes);
            Send(changes);
        }
    }

    /// <summary>Everything is written again from here on: the account is new, or another PC served in between.</summary>
    public void StartOver() { lock (_gate) { _sent.Clear(); Keep(); } }

    /// <summary>What this PC sent is no longer what the account has: another device wrote or deleted a PC's item.</summary>
    public void Heard(PhoneChange change)
    {
        lock (_gate)
        {
            if (!change.Id.StartsWith(PhoneIds.Prefix, StringComparison.Ordinal)) return;
            if (_sent.TryGetValue(change.Id, out var s))
            {
                if (change.Text is not null && s.Hash == HashOf(change.Text)) return; // our own, come back after signing in
                _sent.Remove(change.Id);
            }
            if (change.Text is null || !_serving) _foreign.Remove(change.Id);
            else _foreign.TryAdd(change.Id, _time.GetUtcNow());
        }
    }

    /// <summary>
    /// Deletes what is too old, and the records another PC left behind when this one took over. Those wait a minute: if
    /// that PC is the one that serves now, its `pc` record has come by then and this one has stopped.
    /// </summary>
    public void CleanUp()
    {
        lock (_gate)
        {
            if (!_serving) return;
            var now = _time.GetUtcNow();
            var changes = new List<PhoneChange>();
            foreach (var (id, s) in _sent.ToList())
                if (!s.Always && now.ToUnixTimeMilliseconds() - (s.Opened ?? 0) > (s.T == "result" ? ResultsFor : OpenedFor).TotalMilliseconds) Drop(id, changes);
            foreach (var (id, at) in _foreign.ToList())
            {
                if (now - at < ForeignAfter) continue;
                _foreign.Remove(id);
                if (!_sent.ContainsKey(id)) changes.Add(new(id, null));
            }
            Send(changes);
        }
    }

    private bool Write(PhoneRecord r, List<PhoneChange> changes, bool always)
    {
        var id = _ids.Of(r.Type, r.Key);
        var text = PhoneTrim.Fit(r, _cloud.MaxItemBytes);
        if (text is null) { _log($"phone: a {r.Type} is too big to send"); return false; }
        var hash = HashOf(text);
        var known = _sent.TryGetValue(id, out var s);
        if (!known) _sent[id] = s = new Sent { T = r.Type, K = r.Key };
        if (always) s!.Always = true;
        else s!.Opened = _time.GetUtcNow().ToUnixTimeMilliseconds();
        if (known && s.Hash == hash) return true;
        s.Hash = hash;
        _foreign.Remove(id);
        changes.Add(new(id, text));
        return true;
    }

    private void Drop(string id, List<PhoneChange> changes)
    {
        _sent.Remove(id);
        changes.Add(new(id, null));
    }

    private void Send(List<PhoneChange> changes)
    {
        if (changes.Count == 0) return;
        _cloud.Save(changes);
        Keep();
    }

    private void Keep()
    {
        try { PhoneFiles.Write(_path, _sent, flush: false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("phone: what was sent wasn't kept: " + ex.GetType().Name); }
    }

    private static string HashOf(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..24];
}
