using System.Security.Cryptography;
using System.Text;

namespace Crew.Core.Phone;

public static class PhoneResultState
{
    public const string Working = "working", Done = "done", Failed = "failed", Late = "late", Unsure = "unsure";
}

/// <summary>How a request ended: its state, a sentence for the person, and what was made (an issue key, a thread id).</summary>
public sealed record PhoneOutcome(string State, string? Text = null, string? Ref = null)
{
    public static PhoneOutcome Done(string? text = null, string? made = null) => new(PhoneResultState.Done, text, made);
    public static PhoneOutcome Failed(string text) => new(PhoneResultState.Failed, text);
    /// <summary>It may have happened: <paramref name="text"/> says what to check.</summary>
    public static PhoneOutcome Unsure(string text) => new(PhoneResultState.Unsure, text);
    /// <summary>It's in hand and ends with <paramref name="end"/>, maybe much later: other requests about the same thing don't wait for it.</summary>
    public static PhoneOutcome Waits(string text, Task<PhoneOutcome> end) => new(PhoneResultState.Working, text) { End = end };

    [System.Text.Json.Serialization.JsonIgnore] public Task<PhoneOutcome>? End { get; init; }
}

/// <summary>
/// The requests this PC knows, one small file each, written to the disk before anything is done. A request is
/// <c>waiting</c> (read, not started), <c>begun</c>, or <c>ended</c> with its result; one that is begun or ended is never
/// started again, whatever happens to Crew in between.
/// </summary>
public sealed class PhoneJournal(string folder, Action<string>? log = null)
{
    public const string Waiting = "waiting", Begun = "begun", Ended = "ended";
    /// <summary>Longer than any request is good for: past it, its <c>until</c> alone says it's too late.</summary>
    public static readonly TimeSpan KeptFor = TimeSpan.FromDays(7);

    public sealed class Entry
    {
        public string Id { get; set; } = "";
        public string Item { get; set; } = "";
        public string Do { get; set; } = "";
        public string State { get; set; } = Waiting;
        public long Got { get; set; }
        public long Until { get; set; }
        /// <summary>The whole request while it waits (it isn't delivered twice); gone once it's begun.</summary>
        public string? Request { get; set; }
        public PhoneOutcome? Result { get; set; }
        public long? EndedAt { get; set; }
    }

    // The id came from outside: its hash names the file.
    private string PathOf(string id) => Path.Combine(folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..32].ToLowerInvariant() + ".json");

    public Entry? Get(string id) => PhoneFiles.Read<Entry>(PathOf(id));

    /// <summary>A file is there for the id, also one that can't be read: then it may have been begun.</summary>
    public bool Knows(string id) => File.Exists(PathOf(id));

    /// <summary>On the disk when this returns. Throws when it can't be: then nothing may be done.</summary>
    public void Put(Entry e) => PhoneFiles.Write(PathOf(e.Id), e, flush: true);

    public void Remove(string id)
    {
        try { File.Delete(PathOf(id)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log?.Invoke("phone: a request wasn't forgotten: " + ex.GetType().Name); }
    }

    public IReadOnlyList<Entry> All()
    {
        if (!Directory.Exists(folder)) return [];
        return [.. Directory.EnumerateFiles(folder, "*.json").Select(PhoneFiles.Read<Entry>).OfType<Entry>().OrderBy(e => e.Got)];
    }

    public void CleanUp(DateTimeOffset now)
    {
        foreach (var e in All())
            if (e.State == Ended && now.ToUnixTimeMilliseconds() - e.Got > KeptFor.TotalMilliseconds) Remove(e.Id);
    }
}

/// <summary>
/// Carries out what the phone asks, each request at most once: checks <c>until</c> against this PC's clock, writes the id
/// to the disk, does it, writes the result, deletes the request. One at a time per target.
/// </summary>
public sealed class PhoneRequests
{
    public static readonly TimeSpan SaysWorkingAfter = TimeSpan.FromSeconds(2), GivesUpAfter = TimeSpan.FromMinutes(10);

    private readonly PhoneJournal _journal;
    private readonly Func<PhoneCommand, CancellationToken, Task<PhoneOutcome>> _do;
    private readonly Action<string, PhoneOutcome, DateTimeOffset> _result;
    private readonly Action<string> _delete;
    private readonly TimeProvider _time;
    private readonly Action<string> _log;
    private readonly Dictionary<string, Task> _last = [];
    private readonly Dictionary<string, string> _waiting = []; // the item's id → the request's
    private readonly SemaphoreSlim _opens = new(4);
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private bool _recovered;

    /// <param name="result">Writes a request's <c>result</c> record.</param>
    /// <param name="delete">Deletes a request's item from the account.</param>
    public PhoneRequests(PhoneJournal journal, Func<PhoneCommand, CancellationToken, Task<PhoneOutcome>> act, Action<string, PhoneOutcome, DateTimeOffset> result,
        Action<string> delete, TimeProvider time, Action<string>? log = null) =>
        (_journal, _do, _result, _delete, _time, _log) = (journal, act, result, delete, time, log ?? (_ => { }));

    /// <summary>Everything that was asked so far has ended (tests, and Crew closing).</summary>
    public Task Idle() { lock (_gate) return Task.WhenAll(_last.Values.ToArray()); }

    /// <summary>
    /// After Crew started: what was begun and never ended says "unsure" (nobody knows how far it came), and what was
    /// still waiting goes on.
    /// </summary>
    public void Recover()
    {
        lock (_gate)
        {
            if (_recovered) return; // what is begun now is running, not left over
            _recovered = true;
        }
        foreach (var e in _journal.All())
        {
            if (e.State == PhoneJournal.Begun) End(e, PhoneOutcome.Unsure(ToCheck(e.Do)));
            else if (e.State == PhoneJournal.Waiting && e.Request is not null) Queue(e);
        }
        _journal.CleanUp(_time.GetUtcNow());
    }

    /// <summary>A phone's request arrived. Throws when it can't be written to the disk: then it comes again.</summary>
    public void Receive(string item, PhoneRecord request)
    {
        var id = request.Key;
        if (id.Length > 100) { _delete(item); return; }
        lock (_gate)
        {
            if (_stop.IsCancellationRequested) return;
            if (_journal.Knows(id))
            {
                // Delivered again. Ended: its result again (it may not have arrived) and the request goes. Else it's in hand.
                if (_journal.Get(id) is not { } known) { _result(id, PhoneOutcome.Unsure(ToCheck(request.Text("do") ?? "")), _time.GetUtcNow()); _delete(item); }
                else if (known.State == PhoneJournal.Ended) { _result(id, known.Result!, Ms(known.EndedAt ?? known.Got)); _delete(item); }
                return;
            }
            var now = _time.GetUtcNow();
            var what = request.Text("do") ?? "";
            // Never good for longer than the contract says, whatever the phone wrote.
            var longest = (now + (PhoneCommands.GoodFor(what) ?? TimeSpan.FromMinutes(2))).ToUnixTimeMilliseconds();
            var e = new PhoneJournal.Entry
            {
                Id = id, Item = item, Do = what, Got = now.ToUnixTimeMilliseconds(), Until = Math.Min(request.Number("until") ?? 0, longest), Request = request.ToText(),
            };
            _journal.Put(e);
            Queue(e);
        }
    }

    /// <summary>The phone deleted its request. Before it started, that cancels it; after that it changes nothing.</summary>
    public void Cancelled(string item) { lock (_gate) _waiting.Remove(item); }

    /// <summary>Crew closes: nothing new starts. What runs keeps its file, and says "unsure" next time if it doesn't end.</summary>
    public void Stop() { lock (_gate) if (!_stop.IsCancellationRequested) _stop.Cancel(); }

    private void Queue(PhoneJournal.Entry e)
    {
        var request = PhoneRecord.Parse(e.Request);
        var (command, error) = PhoneCommands.Read(e.Id, e.Do, request?.Data["args"] as System.Text.Json.Nodes.JsonObject);
        var target = command?.Target ?? "bad:" + e.Id;
        lock (_gate)
        {
            _waiting[e.Item] = e.Id;
            var before = _last.GetValueOrDefault(target) ?? Task.CompletedTask;
            var mine = Task.Run(async () =>
            {
                try { await before; } catch (Exception) { /* it said so itself */ }
                await RunAsync(e, command, error);
            });
            _last[target] = mine;
            _ = mine.ContinueWith(t => { lock (_gate) if (_last.GetValueOrDefault(target) == t) _last.Remove(target); }, TaskScheduler.Default);
        }
    }

    private async Task RunAsync(PhoneJournal.Entry e, PhoneCommand? command, string? error)
    {
        var opens = command is PhoneCommand.Open;
        if (opens) await _opens.WaitAsync();
        try
        {
            lock (_gate)
            {
                if (_stop.IsCancellationRequested) return; // still "waiting" on the disk: next time
                if (!_waiting.Remove(e.Item)) { _journal.Remove(e.Id); return; } // cancelled
                if (_time.GetUtcNow().ToUnixTimeMilliseconds() > e.Until) { End(e, new(PhoneResultState.Late, "Your PC got this too late, so it wasn't done.")); return; }
                if (command is null) { End(e, PhoneOutcome.Failed(error!)); return; }
                e.State = PhoneJournal.Begun;
                e.Request = null;
                _journal.Put(e); // on the disk before anything is done
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log("phone: " + e.Do + " not done, the disk refused: " + ex.GetType().Name);
            _result(e.Id, PhoneOutcome.Failed("Crew couldn't write to your PC's disk, so it wasn't done."), _time.GetUtcNow());
            _delete(e.Item);
            return;
        }
        finally { if (opens) _opens.Release(); }

        PhoneOutcome outcome;
        using var limit = new CancellationTokenSource(GivesUpAfter, _time);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, _stop.Token);
        try
        {
            var work = _do(command!, stop.Token);
            if (await Task.WhenAny(work, Task.Delay(SaysWorkingAfter, _time, stop.Token)) != work && !stop.IsCancellationRequested)
                _result(e.Id, new(PhoneResultState.Working), _time.GetUtcNow());
            outcome = await work;
            if (outcome.End is { } end)
            {
                _result(e.Id, outcome, _time.GetUtcNow());
                _ = EndLaterAsync(e, end);
                return;
            }
        }
        catch (Exception ex)
        {
            if (_stop.IsCancellationRequested) return; // "begun" on the disk: unsure, next time
            _log($"phone: {e.Do}: {ex.GetType().Name}");
            // The network gave up in the middle: the other side may have done it.
            outcome = ex is OperationCanceledException or HttpRequestException or TimeoutException && Changes(e.Do) ? PhoneOutcome.Unsure(ToCheck(e.Do))
                : PhoneOutcome.Failed(ex is OperationCanceledException or HttpRequestException or TimeoutException ? "Your PC couldn't reach it. Try again." : PhoneText.Error(null));
        }
        Finish(e, outcome);
    }

    private async Task EndLaterAsync(PhoneJournal.Entry e, Task<PhoneOutcome> end)
    {
        try { Finish(e, await end.WaitAsync(_stop.Token)); }
        catch (OperationCanceledException) { } // Crew closes: "begun" on the disk, so unsure next time
        catch (Exception ex) { _log($"phone: {e.Do}: {ex.GetType().Name}"); End(e, PhoneOutcome.Unsure(ToCheck(e.Do))); }
    }

    private void Finish(PhoneJournal.Entry e, PhoneOutcome outcome)
    {
        End(e, outcome with { Text = outcome.Text is { Length: > 0 } t ? PhoneText.Error(t) : null });
        _log($"phone: {e.Do}: {outcome.State}");
    }

    private void End(PhoneJournal.Entry e, PhoneOutcome outcome)
    {
        var now = _time.GetUtcNow();
        (e.State, e.Request, e.Result, e.EndedAt) = (PhoneJournal.Ended, null, outcome, now.ToUnixTimeMilliseconds());
        try { _journal.Put(e); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("phone: a result wasn't kept: " + ex.GetType().Name); }
        _result(e.Id, outcome, now);
        _delete(e.Item);
    }

    private static DateTimeOffset Ms(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms);

    private static bool Changes(string what) => what is not ("open" or "refresh" or "issue.draft");

    /// <summary>What to look at when nobody knows whether it happened.</summary>
    private static string ToCheck(string what) => what switch
    {
        "issue.comment" => "Crew can't tell if the comment was sent. Look at the issue before you send it again.",
        "issue.move" or "issue.assign" => "Crew can't tell if the issue was changed. Look at it first.",
        "issue.create" => "Crew can't tell if the issue was made. Look for it in Jira first.",
        "ask.send" or "ask.answer" => "Crew can't tell if Crew AI got this. Look at the thread first.",
        "ask.undo" => "Crew can't tell if the change was undone. Look at the thread first.",
        "pr.merge" => "Crew can't tell if it was merged. Look at the pull request first.",
        "project.start" or "project.stop" => "Crew can't tell if the project was started or stopped. Look at it first.",
        "clock.in" or "clock.break" or "clock.back" or "clock.out" => "Crew can't tell if the clock changed. Check it in Teams.",
        "chat.send" => "Crew can't tell if the message was sent. Look at the chat first.",
        "meeting.answer" => "Crew can't tell if your answer was sent. Look at the meeting first.",
        "open" or "refresh" or "issue.draft" => "Crew stopped before this was ready. Try again.",
        _ => "Crew stopped in the middle. Check it before you try again.",
    };
}
