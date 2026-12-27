namespace Crew.Core.Phone;

/// <summary>The records that are there without asking, by where they come from: each is looked at again on its own.</summary>
[Flags]
public enum PhoneArea
{
    None = 0, Board = 1, Activity = 2, Cards = 4, MyIssues = 8, Threads = 16, Projects = 32, Pulls = 64, Chats = 128, Meetings = 256, People = 512,
    /// <summary>What Crew itself knows of the pull requests (hidden, a merge that runs): nothing is read from GitHub.</summary>
    PullsHere = 1024,
    All = 1023,
}

/// <summary>What the app gives the Phone area: its records, and the work a phone asks for. Runs on background threads.</summary>
public interface IPhoneWork
{
    string PcName { get; }
    string Version { get; }
    /// <summary>Writes one area's records with <see cref="PhonePublisher.Sync"/>.</summary>
    Task PublishAsync(PhoneArea area, PhonePublisher to, CancellationToken ct);
    /// <summary>A phone looks at this now: its live part (a turn being written, output). Called at most once a second.</summary>
    Task LiveAsync(string type, string key, PhonePublisher to, CancellationToken ct);
    Task<PhoneOutcome> RunAsync(PhoneCommand command, PhonePublisher to, CancellationToken ct);
}

public enum PhoneState { Off, SignedOut, Serving, OtherServes }

/// <summary>
/// Crew on the phone, the PC's side: with the account in My Apps, answers the phones, keeps the records up to date and
/// carries out requests (docs/phone-protocol.md). Optional, and off until the person turns it on in Settings: while it is
/// off nothing is made (no account, no secret, no file), nothing runs and nothing uses the network. Of several PCs, the
/// one turned on last serves; the others stop by themselves.
/// </summary>
public sealed class PhoneHub : IDisposable
{
    public sealed class Kept
    {
        public bool On { get; set; }
        public long Since { get; set; }
        /// <summary>The phones that were here before: a new one is told to the person.</summary>
        public List<string> Phones { get; set; } = [];
        /// <summary>The PC that was turned on after this one, and when: it serves, also after a restart.</summary>
        public string? Other { get; set; }
        public long OtherSince { get; set; }
    }

    private readonly IPhoneWork _work;
    private readonly Func<IPhoneCloud> _makeCloud;
    private readonly Func<PhoneIds> _makeIds;
    private readonly string _folder;
    private readonly TimeProvider _time;
    private readonly Action<string> _log;
    private readonly Kept _kept;
    private readonly PhonePresence _presence;
    private readonly object _gate = new();
    private readonly HashSet<PhoneArea> _running = [];
    private readonly HashSet<(string, string)> _live = [];
    private PhoneIds? _ids;
    private IPhoneCloud? _cloud;
    private PhonePublisher? _publisher;
    private PhoneRequests? _requests;
    private CancellationTokenSource _stop = new();
    private PhoneArea _changed;
    private DateTimeOffset _cleaned;

    public PhoneHub(IPhoneWork work, Func<IPhoneCloud> cloud, Func<PhoneIds> ids, string folder, TimeProvider time, Action<string>? log = null)
    {
        (_work, _makeCloud, _makeIds, _folder, _time, _log) = (work, cloud, ids, folder, time, log ?? (_ => { }));
        _kept = PhoneFiles.Read<Kept>(StatePath) ?? new();
        _presence = new(time);
    }

    private PhoneIds Ids => _ids ??= _makeIds();
    private string StatePath => Path.Combine(_folder, "phone.json");

    /// <summary>The state, the account's status or the other PC's name changed. On any thread.</summary>
    public event Action? Changed;
    /// <summary>A phone that wasn't here before opened Crew: its name.</summary>
    public event Action<string>? NewPhone;

    public bool On { get { lock (_gate) return _kept.On; } }
    /// <summary>The PC that serves the phone instead of this one, while <see cref="PhoneState.OtherServes"/>.</summary>
    public string? Other { get { lock (_gate) return _kept.Other; } }
    public string? Email => _cloud?.Email;
    public string? Name => _cloud?.Name;
    public PhoneCloudStatus Status => _cloud?.Status ?? PhoneCloudStatus.SignedOut;
    public bool SomeoneLooks => _presence.Anyone;

    public PhoneState State
    {
        get
        {
            lock (_gate)
                return !_kept.On ? PhoneState.Off : _cloud is not { IsSignedIn: true } ? PhoneState.SignedOut : _kept.Other is not null ? PhoneState.OtherServes : PhoneState.Serving;
        }
    }

    /// <summary>The account, made only when the person turns the phone on (or it was on when Crew closed).</summary>
    private IPhoneCloud Account()
    {
        lock (_gate)
        {
            if (_cloud is not null) return _cloud;
            var cloud = _makeCloud();
            _publisher = new(cloud, Ids, Path.Combine(_folder, "sent.json"), _time, _log);
            cloud.Changed += OnChanged;
            cloud.SendEverything += () => { _publisher.StartOver(); SayHere(); Mark(PhoneArea.All); };
            cloud.SignedOut += () => { _publisher.StartOver(); _log("phone: signed out of My Apps"); Raise(); };
            cloud.StatusChanged += Raise;
            return _cloud = cloud;
        }
    }

    /// <summary>At Crew's start: carries on when it was on.</summary>
    public void Start() { if (On) Begin(); }

    /// <summary>The person signs in with My Apps here; that turns the phone on, and this PC is the one that serves.</summary>
    public async Task SignInAsync(CancellationToken ct)
    {
        var account = Account();
        try { if (!account.IsSignedIn) await account.SignInAsync(ct); }
        catch { Release(); throw; } // still off: nothing stays behind
        TurnOn();
    }

    /// <summary>The account in My Apps, where a device is signed out for real. Nothing while the phone is off.</summary>
    public Task OpenAccountAsync() => _cloud?.OpenMyAppsAsync() ?? Task.CompletedTask;

    public async Task SignOutAsync()
    {
        lock (_gate) { _kept.On = false; Keep(); }
        End(); // its last record first: after signing out nothing can be written
        var account = Account();
        await Task.Run(() => WaitSent(TimeSpan.FromSeconds(3)));
        try { await account.SignOutAsync(); }
        finally { Release(); Forget(); Raise(); }
    }

    /// <summary>Turns the phone on here: from now on this PC serves.</summary>
    public void TurnOn()
    {
        Account();
        lock (_gate)
        {
            _kept.On = true;
            _kept.Since = Math.Max(_time.GetUtcNow().ToUnixTimeMilliseconds(), _kept.OtherSince + 1); // the newest, also when the other PC's clock is ahead
            _kept.Other = null;
            Keep();
        }
        _publisher!.StartOver(); // another PC may have served in between: its records come again and are cleaned up
        Account().ReceiveEverything();
        Begin();
    }

    /// <summary>Off: says so to the phone, then no records and no requests; the SDK stops with it.</summary>
    public void TurnOff()
    {
        lock (_gate)
        {
            if (!_kept.On) return;
            _kept.On = false;
            Keep();
        }
        End();
        Raise();
        _ = Task.Run(() => { WaitSent(TimeSpan.FromSeconds(3)); Release(); });
    }

    /// <summary>The SDK stops: no network until the phone is turned on again. Who is signed in can still be read.</summary>
    private void Release()
    {
        IPhoneCloud? old;
        lock (_gate)
        {
            if (_kept.On) return; // turned on again meanwhile
            (old, _cloud) = (_cloud, null);
        }
        old?.Dispose();
    }

    /// <summary>Signed out: what was kept goes too, but not a request that was begun (it must never be done twice).</summary>
    private void Forget()
    {
        lock (_gate)
        {
            if (_kept.On) return;
            (_kept.Since, _kept.Other, _kept.OtherSince, _kept.Phones) = (0, null, 0, []);
            try
            {
                File.Delete(StatePath);
                File.Delete(Path.Combine(_folder, "sent.json"));
                var journal = new PhoneJournal(Path.Combine(_folder, "requests"), _log);
                foreach (var e in journal.All()) if (e.State == PhoneJournal.Ended) journal.Remove(e.Id);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("phone: not everything was forgotten: " + ex.GetType().Name); }
        }
    }

    private void WaitSent(TimeSpan most)
    {
        var until = Environment.TickCount64 + (long)most.TotalMilliseconds;
        while (_cloud is { IsSignedIn: true, NotSent: > 0, Status: PhoneCloudStatus.UpToDate or PhoneCloudStatus.Connecting } && Environment.TickCount64 < until) Thread.Sleep(25);
    }

    private void Begin()
    {
        var cloud = Account();
        lock (_gate)
        {
            if (_requests is not null) _publisher!.Serving = _kept.Other is null;
            else
            {
                _stop = new();
                _publisher!.Serving = _kept.Other is null;
                _requests = new(new PhoneJournal(Path.Combine(_folder, "requests"), _log), (c, ct) => _work.RunAsync(c, _publisher, ct), Result, item => cloud.Save([new(item, null)]), _time, _log);
            }
        }
        cloud.Start();
        SayHere();
        if (State == PhoneState.Serving) _requests.Recover();
        Mark(PhoneArea.All);
        Raise();
    }

    private void End()
    {
        lock (_gate)
        {
            if (_requests is null) return;
            _requests.Stop();
            _requests = null;
            _stop.Cancel();
            Say(on: false);
            _publisher!.Serving = false;
        }
    }

    /// <summary>Crew closes: the phone hears it now, not 20 seconds after its next look. Waits up to <paramref name="wait"/> for it to be sent.</summary>
    public void Close(TimeSpan wait)
    {
        End();
        WaitSent(wait);
        Dispose();
    }

    /// <summary>Something of this area may have changed: it's looked at on the next tick.</summary>
    public void Mark(PhoneArea area) { lock (_gate) _changed |= area; }

    private void SayHere() { lock (_gate) if (_kept.Other is null && _kept.On) Say(on: true); }

    /// <summary>The <c>pc</c> record: always written, its time is the answer.</summary>
    private void Say(bool on)
    {
        if (_cloud is not { IsSignedIn: true } || _publisher is not { Serving: true } p) return;
        p.Put(PhoneRecord.Of("pc", Ids.Pc, ("name", _work.PcName), ("version", _work.Version), ("since", _kept.Since), ("seenAt", _time.GetUtcNow()), ("on", on)));
    }

    private void Result(string id, PhoneOutcome outcome, DateTimeOffset at) =>
        _publisher!.Open(PhoneRecord.Of("result", id, ("state", outcome.State), ("text", outcome.Text), ("at", at), ("ref", outcome.Ref)));

    private void OnChanged(IReadOnlyList<PhoneChange> changes)
    {
        if (!On) return;
        var read = changes.Select(c => (Change: c, Record: PhoneRecord.Parse(c.Text))).ToList();
        foreach (var (c, r) in read) if (r?.Type == "pc" && c.Id.StartsWith(PhoneIds.Prefix, StringComparison.Ordinal)) OtherPc(r); // first: it may say that this PC doesn't serve any more
        var serving = State == PhoneState.Serving;
        var answer = false;
        foreach (var (c, r) in read)
        {
            if (c.Id.StartsWith(PhoneIds.Prefix, StringComparison.Ordinal))
            {
                if (r?.Type != "pc") _publisher!.Heard(c);
                continue;
            }
            if (c.Text is null) { _requests?.Cancelled(c.Id); continue; }
            if (r?.Type == "phone") answer |= Phone(r, serving);
            else if (r?.Type == "request" && serving) _requests?.Receive(c.Id, r);
        }
        if (answer && serving) SayHere();
    }

    private bool Phone(PhoneRecord r, bool serving)
    {
        var here = _presence.Heard(r);
        bool isNew;
        lock (_gate)
        {
            isNew = serving && !_kept.Phones.Contains(r.Key) && r.Key.Length <= 100;
            if (isNew) { _kept.Phones.Add(r.Key); if (_kept.Phones.Count > 50) _kept.Phones.RemoveAt(0); Keep(); }
        }
        if (isNew)
        {
            var name = string.Concat((r.Text("name") ?? "").Where(c => !char.IsControl(c))).Trim();
            NewPhone?.Invoke(name.Length == 0 ? "a phone" : name.Length <= 60 ? name : name[..60]);
        }
        return here;
    }

    private void OtherPc(PhoneRecord pc)
    {
        if (pc.Key == Ids.Pc) return;
        var since = pc.Number("since") ?? 0;
        lock (_gate)
        {
            if (since > _kept.OtherSince) _kept.OtherSince = since;
            if (since < _kept.Since || since == _kept.Since && string.CompareOrdinal(pc.Key, Ids.Pc) < 0) return;
            var name = pc.Text("name") is { Length: > 0 } n ? n : "another PC";
            if (_kept.Other == name) return;
            _kept.Other = name;
            Keep();
            _publisher!.Serving = false;
        }
        _log("phone: another PC serves the phone now");
        Raise();
    }

    /// <summary>
    /// Once a second: starts the areas that changed (each one at a time), and the live parts a phone looks at. Nothing
    /// waits for anything slow here.
    /// </summary>
    public void Tick()
    {
        if (State != PhoneState.Serving || _publisher is not { } to || _requests is null) return;
        List<PhoneArea> areas = [];
        CancellationToken ct;
        lock (_gate)
        {
            ct = _stop.Token;
            foreach (var a in Enum.GetValues<PhoneArea>())
                if (a is not (PhoneArea.None or PhoneArea.All) && _changed.HasFlag(a) && _running.Add(a)) { _changed &= ~a; areas.Add(a); }
        }
        foreach (var a in areas) _ = Run(a.ToString(), () => _work.PublishAsync(a, to, ct), () => { lock (_gate) _running.Remove(a); });
        foreach (var at in _presence.Looking)
        {
            lock (_gate) if (!_live.Add(at)) continue; // the last one is still going
            _ = Run("live " + at.Type, () => _work.LiveAsync(at.Type, at.Key, to, ct), () => { lock (_gate) _live.Remove(at); });
        }
        var now = _time.GetUtcNow();
        if (now - _cleaned < TimeSpan.FromSeconds(30)) return;
        _cleaned = now;
        to.CleanUp();
    }

    private Task Run(string what, Func<Task> work, Action done) => Task.Run(async () =>
    {
        try { await work(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _log($"phone: {what}: {ex.GetType().Name}: {PhoneText.Error(ex.Message)}"); }
        finally { done(); }
    });

    /// <summary>What was started by <see cref="Tick"/> and the requests have ended (tests).</summary>
    public async Task IdleAsync()
    {
        while (true)
        {
            lock (_gate) if (_running.Count == 0 && _live.Count == 0) break;
            await Task.Delay(5);
        }
        if (_requests is { } r) await r.Idle();
    }

    private void Keep()
    {
        try { PhoneFiles.Write(StatePath, _kept, flush: false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("phone: the settings weren't kept: " + ex.GetType().Name); }
    }

    private void Raise() => Changed?.Invoke();

    public void Dispose()
    {
        _requests?.Stop();
        _stop.Cancel();
        _cloud?.Dispose();
        _cloud = null;
    }
}
