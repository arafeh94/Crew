using System.Text.Json;

namespace Crew.Core.Ai;

/// <summary>
/// One question Crew asked AI: which feature asked (and about which issue), the route, provider and model, the prompt,
/// what came back, the tokens and how long it took. <see cref="Running"/> until the answer comes.
/// </summary>
/// <param name="Kind">ask (Relay's one-shot ask), task (a Relay agent task) or decide (a Jeff decision).</param>
/// <param name="TokensCached">The part of <paramref name="TokensIn"/> read from the prompt cache.</param>
/// <param name="Calls">How many times the model was called for it (0: not known).</param>
/// <param name="Steps">What the model did on the way ("Reading src/app.rs"), in order, when the ask was followed live.</param>
/// <param name="Resumed">It carried on an earlier session, so the prompt holds only what was new.</param>
public sealed record AiCall(
    string Id, DateTimeOffset At, string Feature, string? IssueKey, string Kind,
    string? Route, string? Provider, string? Model, string? Mode, string Prompt, int Attachments,
    string? Answer = null, string? Error = null, long DurationMs = 0, long TokensIn = 0, long TokensOut = 0, bool Running = true,
    long TokensCached = 0, int Calls = 0, IReadOnlyList<string>? Steps = null, bool Resumed = false)
{
    /// <summary>The input tokens that weren't in the prompt cache: the ones that cost.</summary>
    public long TokensNew => Math.Max(0, TokensIn - TokensCached);

    public bool Failed => !Running && Error is not null;
    public long Tokens => TokensIn + TokensOut;
}

/// <summary>
/// Every AI call Crew makes (the AI log page, and the title bar's tokens). The Relay and Jeff clients record into
/// <see cref="Current"/>, so no feature can call AI without showing here; a feature names itself with
/// <see cref="As"/> around its work. Finished calls go to one file per day (JSON lines) and are kept
/// <see cref="KeepDays"/> days; a call still running lives only in memory. A day's tokens outlive its calls: when its
/// file goes, its totals stay in totals.json (<see cref="TotalsKeptDays"/> days), for the month's count
/// (<see cref="MonthTokens"/>).
/// </summary>
public sealed class AiLog
{
    /// <summary>How many days of calls are kept, today's included (Settings: AiLogDays). A lower one deletes the older days at the next start.</summary>
    public int KeepDays { get; set; }
    public const int DefaultKeepDays = 30;
    /// <summary>How long a deleted day's token totals are kept: over a year, so any month can still be counted.</summary>
    public const int TotalsKeptDays = 400;
    public const string Other = "Other";

    /// <summary>The app's log; null in tests and tools that keep none.</summary>
    public static AiLog? Current { get; set; }

    private static readonly AsyncLocal<(string Feature, string? Issue)?> Scope = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Names the feature (and issue) for the AI calls made inside the returned scope; the innermost name wins.</summary>
    public static IDisposable As(string feature, string? issueKey = null) => Set((feature, issueKey));

    /// <summary>Like <see cref="As"/>, but keeps a name set further out (a widget's chat inside "Widget · name").</summary>
    public static IDisposable Default(string feature, string? issueKey = null) =>
        Scope.Value is null ? Set((feature, issueKey)) : new Restore(Scope.Value);

    private static IDisposable Set((string, string?)? scope)
    {
        var old = Scope.Value;
        Scope.Value = scope;
        return new Restore(old);
    }

    private sealed class Restore((string, string?)? old) : IDisposable
    {
        public void Dispose() => Scope.Value = old;
    }

    private readonly string _folder;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _gate = new();
    private readonly Dictionary<DateOnly, List<AiCall>> _days = [];
    /// <summary>The tokens of days whose calls were deleted (older than <see cref="KeepDays"/>).</summary>
    private readonly Dictionary<DateOnly, (long In, long Out)> _totals = [];

    /// <summary>A call started, changed or finished (on the thread that made it).</summary>
    public event Action<AiCall>? Changed;

    public AiLog(string folder, Func<DateTimeOffset>? now = null, int keepDays = DefaultKeepDays)
    {
        KeepDays = Math.Max(1, keepDays);
        _folder = folder;
        _now = now ?? (() => DateTimeOffset.Now);
        try
        {
            Directory.CreateDirectory(folder);
            ReadTotals();
            var today = DateOnly.FromDateTime(_now().LocalDateTime);
            var oldest = today.AddDays(-(KeepDays - 1));
            var changed = false;
            foreach (var file in Directory.EnumerateFiles(folder, "*.jsonl").ToList())
                if (DateOnly.TryParse(Path.GetFileNameWithoutExtension(file), out var day) && day < oldest)
                {
                    var calls = ReadDay(file);
                    _totals[day] = (calls.Sum(c => c.TokensIn), calls.Sum(c => c.TokensOut)); // its tokens stay
                    File.Delete(file);
                    changed = true;
                }
            foreach (var day in _totals.Keys.Where(d => d < today.AddDays(-TotalsKeptDays)).ToList()) changed |= _totals.Remove(day);
            if (changed) WriteTotals();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private string TotalsFile => Path.Combine(_folder, "totals.json");

    private void ReadTotals()
    {
        if (!File.Exists(TotalsFile)) return;
        try
        {
            var saved = JsonSerializer.Deserialize<Dictionary<string, long[]>>(File.ReadAllText(TotalsFile)) ?? [];
            foreach (var (key, t) in saved)
                if (DateOnly.TryParse(key, System.Globalization.CultureInfo.InvariantCulture, out var day) && t is [var tin, var tout]) _totals[day] = (tin, tout);
        }
        catch (JsonException) { } // unreadable: the old days count as none
    }

    private void WriteTotals() => File.WriteAllText(TotalsFile, JsonSerializer.Serialize(
        _totals.OrderBy(e => e.Key).ToDictionary(e => e.Key.ToString("yyyy-MM-dd"), e => new[] { e.Value.In, e.Value.Out })));

    public static DateOnly DayOf(DateTimeOffset at) => DateOnly.FromDateTime(at.LocalDateTime);

    /// <summary>Records a call that is starting, under the feature named by the scope around it.</summary>
    public AiCall Start(string kind, string prompt, string? route, string? provider, string? model, string? mode, int attachments = 0, bool resumed = false)
    {
        var scope = Scope.Value;
        var call = new AiCall(Guid.NewGuid().ToString("N"), _now(), scope?.Feature ?? Other, scope?.Issue, kind,
            route, provider, model, mode, prompt, attachments, Resumed: resumed);
        lock (_gate) Load(DayOf(call.At)).Add(call);
        Changed?.Invoke(call);
        return call;
    }

    /// <summary>Records how a call ended and writes it to its day's file.</summary>
    public AiCall End(AiCall call, string? answer, string? error, string? provider, string? model, long durationMs, long tokensIn = 0, long tokensOut = 0,
        long tokensCached = 0, int calls = 0, IReadOnlyList<string>? steps = null)
    {
        var done = call with
        {
            Answer = answer, Error = error is { Length: > 0 } ? error : null,
            Provider = provider ?? call.Provider, Model = model ?? call.Model,
            DurationMs = durationMs, TokensIn = tokensIn, TokensOut = tokensOut, Running = false,
            TokensCached = tokensCached, Calls = calls, Steps = steps is { Count: > 0 } ? [.. steps] : null,
        };
        lock (_gate)
        {
            var list = Load(DayOf(call.At));
            var at = list.FindIndex(c => c.Id == call.Id);
            if (at >= 0) list[at] = done;
            else list.Add(done);
            try { File.AppendAllText(FileOf(DayOf(call.At)), JsonSerializer.Serialize(done, Json) + "\n"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        Changed?.Invoke(done);
        return done;
    }

    /// <summary>The calls of one day, oldest first.</summary>
    public IReadOnlyList<AiCall> Day(DateOnly day)
    {
        lock (_gate) return [.. Load(day)];
    }

    /// <summary>The days with calls, today first (today always).</summary>
    public IReadOnlyList<DateOnly> Days()
    {
        var today = DayOf(_now());
        var days = new SortedSet<DateOnly>(Comparer<DateOnly>.Create((a, b) => b.CompareTo(a))) { today };
        try
        {
            foreach (var file in Directory.EnumerateFiles(_folder, "*.jsonl"))
                if (DateOnly.TryParse(Path.GetFileNameWithoutExtension(file), out var day)) days.Add(day);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return [.. days];
    }

    /// <summary>The newest day that has calls: today once there is one, else the last day with some (today when none has).</summary>
    public DateOnly LatestDay()
    {
        var days = Days();
        return days.FirstOrDefault(d => Day(d).Count > 0, days[0]);
    }

    /// <summary>Tokens spent on <paramref name="day"/>: in (prompts) and out (answers).</summary>
    public (long In, long Out) Tokens(DateOnly day)
    {
        lock (_gate)
        {
            var list = Load(day);
            return (list.Sum(c => c.TokensIn), list.Sum(c => c.TokensOut));
        }
    }

    /// <summary>
    /// Tokens spent in <paramref name="day"/>'s month, from its 1st up to that day: the title bar's count, which starts
    /// again each month. Days whose calls are gone count from their kept totals.
    /// </summary>
    public (long In, long Out) MonthTokens(DateOnly day)
    {
        long tin = 0, tout = 0;
        lock (_gate)
            for (var d = new DateOnly(day.Year, day.Month, 1); d <= day; d = d.AddDays(1))
            {
                if (_totals.TryGetValue(d, out var kept)) { tin += kept.In; tout += kept.Out; continue; }
                foreach (var c in Load(d)) { tin += c.TokensIn; tout += c.TokensOut; }
            }
        return (tin, tout);
    }

    /// <summary>The month <paramref name="at"/> falls in, as its 1st.</summary>
    public static DateOnly MonthOf(DateTimeOffset at) => DayOf(at) is var d ? new DateOnly(d.Year, d.Month, 1) : default;

    private string FileOf(DateOnly day) => Path.Combine(_folder, day.ToString("yyyy-MM-dd") + ".jsonl");

    /// <summary>The day's list (under the lock): read from its file the first time.</summary>
    private List<AiCall> Load(DateOnly day)
    {
        if (_days.TryGetValue(day, out var list)) return list;
        list = [];
        try
        {
            if (File.Exists(FileOf(day))) list = ReadDay(FileOf(day));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        _days[day] = list;
        return list;
    }

    private static List<AiCall> ReadDay(string file)
    {
        var list = new List<AiCall>();
        foreach (var line in File.ReadLines(file))
        {
            if (line.Length == 0) continue;
            try { if (JsonSerializer.Deserialize<AiCall>(line, Json) is { } c) list.Add(c); }
            catch (JsonException) { } // a line cut short by a crash
        }
        return list;
    }

    /// <summary>A short form of a token count: 940, 12.4k, 1.2M.</summary>
    public static string Short(long n) => n switch
    {
        < 1000 => n.ToString(),
        < 1_000_000 => (n / 1000.0).ToString(n < 10_000 ? "0.0" : "0", System.Globalization.CultureInfo.InvariantCulture) + "k",
        _ => (n / 1_000_000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "M",
    };

    /// <summary>
    /// A step as the log keeps it: its first line, at most 100 characters. A whole command can hold a password or a
    /// long script; the conversation shows it while it runs, the log on disk doesn't keep it.
    /// </summary>
    public static string ShortStep(string step)
    {
        step = step.Replace(WorkStep.Why.ToString(), ": ");
        var line = step.Split('\n')[0].TrimEnd();
        return line.Length > 100 ? line[..100].TrimEnd() + "…" : line.Length < step.TrimEnd().Length ? line + "…" : line;
    }

    /// <summary>What an ask's answer was for the log: its text, or its JSON when the text is empty.</summary>
    public static string? AnswerOf(AskResult r) =>
        r.Answer is { Length: > 0 } text ? text : r.Json is { } j ? JsonSerializer.Serialize(j, new JsonSerializerOptions { WriteIndented = true }) : r.Answer;
}
