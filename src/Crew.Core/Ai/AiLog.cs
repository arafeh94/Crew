using System.Text.Json;

namespace Crew.Core.Ai;

/// <summary>
/// One question Crew asked AI: which feature asked (and about which issue), the route, provider and model, the prompt,
/// what came back, the tokens and how long it took. <see cref="Running"/> until the answer comes.
/// </summary>
/// <param name="Kind">ask (Relay's one-shot ask), task (a Relay agent task) or decide (a Jeff decision).</param>
public sealed record AiCall(
    string Id, DateTimeOffset At, string Feature, string? IssueKey, string Kind,
    string? Route, string? Provider, string? Model, string? Mode, string Prompt, int Attachments,
    string? Answer = null, string? Error = null, long DurationMs = 0, long TokensIn = 0, long TokensOut = 0, bool Running = true)
{
    public bool Failed => !Running && Error is not null;
    public long Tokens => TokensIn + TokensOut;
}

/// <summary>
/// Every AI call Crew makes (the AI log page, and the title bar's tokens). The Relay and Jeff clients record into
/// <see cref="Current"/>, so no feature can call AI without showing here; a feature names itself with
/// <see cref="As"/> around its work. Finished calls go to one file per day (JSON lines) and are kept
/// <see cref="KeepDays"/> days; a call still running lives only in memory.
/// </summary>
public sealed class AiLog
{
    public const int KeepDays = 7;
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

    /// <summary>A call started, changed or finished (on the thread that made it).</summary>
    public event Action<AiCall>? Changed;

    public AiLog(string folder, Func<DateTimeOffset>? now = null)
    {
        _folder = folder;
        _now = now ?? (() => DateTimeOffset.Now);
        try
        {
            Directory.CreateDirectory(folder);
            var oldest = DateOnly.FromDateTime(_now().LocalDateTime).AddDays(-(KeepDays - 1));
            foreach (var file in Directory.EnumerateFiles(folder, "*.jsonl"))
                if (DateOnly.TryParse(Path.GetFileNameWithoutExtension(file), out var day) && day < oldest) File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static DateOnly DayOf(DateTimeOffset at) => DateOnly.FromDateTime(at.LocalDateTime);

    /// <summary>Records a call that is starting, under the feature named by the scope around it.</summary>
    public AiCall Start(string kind, string prompt, string? route, string? provider, string? model, string? mode, int attachments = 0)
    {
        var scope = Scope.Value;
        var call = new AiCall(Guid.NewGuid().ToString("N"), _now(), scope?.Feature ?? Other, scope?.Issue, kind,
            route, provider, model, mode, prompt, attachments);
        lock (_gate) Load(DayOf(call.At)).Add(call);
        Changed?.Invoke(call);
        return call;
    }

    /// <summary>Records how a call ended and writes it to its day's file.</summary>
    public AiCall End(AiCall call, string? answer, string? error, string? provider, string? model, long durationMs, long tokensIn = 0, long tokensOut = 0)
    {
        var done = call with
        {
            Answer = answer, Error = error is { Length: > 0 } ? error : null,
            Provider = provider ?? call.Provider, Model = model ?? call.Model,
            DurationMs = durationMs, TokensIn = tokensIn, TokensOut = tokensOut, Running = false,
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

    private string FileOf(DateOnly day) => Path.Combine(_folder, day.ToString("yyyy-MM-dd") + ".jsonl");

    /// <summary>The day's list (under the lock): read from its file the first time.</summary>
    private List<AiCall> Load(DateOnly day)
    {
        if (_days.TryGetValue(day, out var list)) return list;
        list = [];
        try
        {
            if (File.Exists(FileOf(day)))
                foreach (var line in File.ReadLines(FileOf(day)))
                {
                    if (line.Length == 0) continue;
                    try { if (JsonSerializer.Deserialize<AiCall>(line, Json) is { } c) list.Add(c); }
                    catch (JsonException) { } // a line cut short by a crash
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        _days[day] = list;
        return list;
    }

    /// <summary>A short form of a token count: 940, 12.4k, 1.2M.</summary>
    public static string Short(long n) => n switch
    {
        < 1000 => n.ToString(),
        < 1_000_000 => (n / 1000.0).ToString(n < 10_000 ? "0.0" : "0", System.Globalization.CultureInfo.InvariantCulture) + "k",
        _ => (n / 1_000_000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "M",
    };

    /// <summary>What an ask's answer was for the log: its text, or its JSON when the text is empty.</summary>
    public static string? AnswerOf(AskResult r) =>
        r.Answer is { Length: > 0 } text ? text : r.Json is { } j ? JsonSerializer.Serialize(j, new JsonSerializerOptions { WriteIndented = true }) : r.Answer;
}
