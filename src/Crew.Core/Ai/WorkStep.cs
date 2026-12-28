using System.Text.RegularExpressions;

namespace Crew.Core.Ai;

public enum WorkStepKind { Run, Read, Search, Edit, Web, Tool }

/// <summary>A step as an answer keeps it: how Relay told it, and how long it took.</summary>
public sealed record KeptStep(string Text, double Seconds)
{
    /// <summary>A command somebody stopped.</summary>
    public bool Stopped { get; init; }
}

/// <summary>
/// One thing a model did while it worked, for people: a plain line ("Check the Dockerfile") and, for a command, what it
/// ran. Relay tells it as "Check the Dockerfile", U+001F, "Running git log -1 -- Dockerfile"; without words of the
/// model's own, just the last part.
/// </summary>
public sealed partial class WorkStep
{
    public const char Why = '\u001f';
    /// <summary>An answer keeps this many of its steps (the last ones), each up to this many characters.</summary>
    private const int Kept = 100, KeptLength = 2000;
    /// <summary>A command that wrote nothing for this long may be waiting for input nobody can give.</summary>
    private static readonly TimeSpan QuietAfter = TimeSpan.FromMinutes(2);

    /// <summary>As Relay told it.</summary>
    public string Text { get; }
    public string Title => Stopped ? "Stopped: " + (_plain ?? _title) : _title;
    private readonly string _title;
    /// <summary>The command's first line, when the title is only that.</summary>
    private readonly string? _plain;
    /// <summary>The whole command; null when the title says it all.</summary>
    public string? Command { get; }
    public WorkStepKind Kind { get; }
    public DateTimeOffset Started { get; }
    public TimeSpan? Took { get; private set; }

    /// <summary>What Relay calls this command, once it runs for a while: how it is stopped on its own.</summary>
    public string? Id { get; private set; }
    /// <summary>It is known to run now (also when the model went on to other steps meanwhile), and can be stopped.</summary>
    public bool Runs { get; private set; }
    public bool Stopped { get; private set; }
    /// <summary>The file its output goes to; null: nobody can tell whether it writes any.</summary>
    public string? Log { get; private set; }
    private long _written;
    private DateTimeOffset _wroteAt;

    public WorkStep(string text, DateTimeOffset started)
    {
        (Text, Started) = (text, started);
        var cut = text.IndexOf(Why);
        var (why, what) = cut < 0 ? ("", text) : (text[..cut].Trim(), text[(cut + 1)..]);
        what = IntoFolder().Replace(InShell().Replace(OwnCopy().Replace(what.Trim(), ""), "Running $2"), "Running ");
        var space = what.IndexOf(' ');
        var (verb, on) = space < 0 ? (what, "") : (what[..space], what[(space + 1)..].Trim());
        if (verb == "Running" && on.Length > 0)
        {
            Command = on;
            Kind = Searches().IsMatch(on) ? WorkStepKind.Search : Reads().IsMatch(on) ? WorkStepKind.Read : WorkStepKind.Run;
            var line = on.Split('\n')[0].TrimEnd();
            _plain = why.Length > 0 ? null : line + (line.Length < on.Length ? " \u2026" : "");
            _title = _plain is null ? why : "Run " + _plain;
            return;
        }
        (Kind, var plain) = verb switch
        {
            "Reading" => (WorkStepKind.Read, "Read"),
            "Listing" => (WorkStepKind.Search, "List"),
            "Searching" => (on.StartsWith("the web", StringComparison.Ordinal) ? WorkStepKind.Web : WorkStepKind.Search, "Search"),
            "Finding" => (WorkStepKind.Search, "Find"),
            "Editing" => (WorkStepKind.Edit, "Edit"),
            "Writing" => (WorkStepKind.Edit, "Write"),
            "Fetching" => (WorkStepKind.Web, "Open"),
            "Using" => (WorkStepKind.Tool, "Use"),
            _ => (WorkStepKind.Tool, verb),
        };
        _title = why.Length > 0 ? why : on switch
        {
            "relay: assign" => "Give the agents their parts",
            "relay: message" => "Send a message",
            "relay: inbox" => "Read the messages",
            _ => (plain + " " + on).Trim(),
        };
    }

    /// <summary>The next one started, or the answer did.</summary>
    public void End(DateTimeOffset now) => Took ??= now - Started;

    /// <summary>
    /// News of a command among the steps (<see cref="RelayEvent.Command"/>). False when it is about none of them, or was
    /// known already (told again after a lost connection).
    /// </summary>
    public static bool Apply(IReadOnlyList<WorkStep> steps, RelayEvent e, DateTimeOffset now)
    {
        if (e.Command is not { } id) return false;
        var step = steps.LastOrDefault(s => s.Id == id);
        if (e.State == "running")
        {
            if (step is not null || steps.LastOrDefault(s => s.Id is null && s.Text == e.Step) is not { } started) return false;
            (started.Id, started.Runs, started.Log, started._wroteAt) = (id, e.CanStop, e.Log, started.Started);
            return true;
        }
        if (step is not { Runs: true }) return false;
        (step.Runs, step.Stopped, step.Took) = (false, e.State == "stopped", now - step.Started);
        return true;
    }

    /// <summary>How much its <see cref="Log"/> holds now.</summary>
    public void Wrote(long length, DateTimeOffset now)
    {
        if (length != _written) (_written, _wroteAt) = (length, now);
    }

    /// <summary>How long it has written nothing, once that is long enough to say; null while it isn't, or nobody can tell.</summary>
    public TimeSpan? Quiet(DateTimeOffset now) => Runs && Log is not null && now - _wroteAt is var quiet && quiet >= QuietAfter ? quiet : null;

    /// <summary>What the answer keeps of them; null when there were none.</summary>
    public static IReadOnlyList<KeptStep>? Keep(IReadOnlyList<WorkStep>? steps, DateTimeOffset now) => steps is not { Count: > 0 } ? null
        : [.. steps.TakeLast(Kept).Select(s => new KeptStep(s.Text.Length > KeptLength ? s.Text[..KeptLength].TrimEnd() + "\u2026" : s.Text, Math.Round((s.Took ?? now - s.Started).TotalSeconds, 1)) { Stopped = s.Stopped })];

    /// <summary>An answer's steps, back from what it kept.</summary>
    public static List<WorkStep> From(IReadOnlyList<KeptStep> kept) =>
        [.. kept.Select(k => new WorkStep(k.Text, DateTimeOffset.UnixEpoch) { Took = TimeSpan.FromSeconds(k.Seconds), Stopped = k.Stopped })];

    /// <summary>Going to its folder first isn't what a command is about: "Running cd "C:/\u2026" && git log" is git log.</summary>
    /// <summary>An agent's own copy of the folder (Relay's worktrees): its files are named as in the folder.</summary>
    [GeneratedRegex(@"[^\s""']*[/\\]worktrees[/\\]ask-[\w-]+[/\\]")]
    private static partial Regex OwnCopy();

    [GeneratedRegex(@"^Running (cd|Set-Location) (""[^""]*""|'[^']*'|\S+)\s*(&&|;|\n)\s*(?=\S)")]
    private static partial Regex IntoFolder();

    /// <summary>Codex runs each command through a shell: "Running "C:\\...\\powershell.exe" -Command 'npm test'" is npm test. Not one inside another program ("docker exec web bash -c ..."): where it runs matters.</summary>
    [GeneratedRegex(@"^Running (?:""(?:[^""\r\n]*[\\/])?(?:powershell|pwsh|bash)(?:\.exe)?""|(?:[^\s""]*[\\/])?(?:powershell|pwsh|bash)(?:\.exe)?)(?: -NoProfile)? (?:-Command|-lc|-c) (['""]?)(.+)\1$", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex InShell();

    [GeneratedRegex(@"^(git (-C \S+ )?(grep|ls-files)|grep|rg|find|ls|dir|Select-String|Get-ChildItem)\b")]
    private static partial Regex Searches();

    [GeneratedRegex(@"^(cat|head|tail|sed -n|less|Get-Content)\b")]
    private static partial Regex Reads();
}
