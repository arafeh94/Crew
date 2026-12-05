using System.Globalization;
using System.Text.RegularExpressions;
using Crew.Core.Changes;
using Crew.Core.Settings;
using Crew.Core.Signals;

namespace Crew.Core.Ai;

/// <summary>
/// A decision rule (Settings → Models → Decision rules): when a signal of these kinds, with these words, is broadcast,
/// ask this model of the decision provider (a Jeff function) and do the action its answer means.
/// </summary>
public record DecisionRule
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];

    /// <summary>Off: kept in the list but not asked.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>The signal kinds it's for (<see cref="SignalKinds"/>); none = every kind.</summary>
    public List<string> Events { get; init; } = [];

    /// <summary>Words that must all appear in the signal's title or text (as Inbox rules match); none = any.</summary>
    public List<string> Words { get; init; } = [];

    /// <summary>The decision provider's model that decides (a Jeff function id).</summary>
    public string Model { get; init; } = "";

    /// <summary>For a model with answers of its own: answer → the action (<see cref="DecisionSetup.Actions"/> key) it means.</summary>
    public Dictionary<string, string> Answers { get; init; } = [];
}

/// <summary>
/// The decision model's part in the broadcast: which rule a signal goes to, what the model's answer means, and what
/// each action does to the signal's notification. Jeff first: a decision replaces what the Inbox rules would do.
/// </summary>
public static partial class DecisionEngine
{
    /// <summary>The Inbox tab a reported notification goes to.</summary>
    public const string ReportedTab = "Reported";

    /// <summary>The first switched-on rule for this signal (rules in order), or null.</summary>
    public static DecisionRule? RuleFor(CrewSignal s, IReadOnlyList<DecisionRule> rules) =>
        rules.FirstOrDefault(r => r.Enabled && r.Model.Length > 0
            && (r.Events.Count == 0 || r.Events.Contains(s.Kind))
            && (InboxRule.Of(r.Words) is not { } words || InboxRules.Matches(words, s.Title, s.Body)));

    /// <summary>
    /// A decision model's answer: the value it chose, how sure it is (0 to 1), whether it held back, and every
    /// option's probability when the provider gives them (Jeff's "scores:" line), highest first.
    /// </summary>
    public record Answer(string Value, double? Confidence, bool Abstained, IReadOnlyList<KeyValuePair<string, double>>? Scores = null);

    /// <summary>
    /// Relay's Jeff answer, "flag_perfect (confidence 0.92)", maybe ending "[abstained: low confidence]", maybe with a
    /// second line "scores: {"flag_perfect": 0.92, ...}"; null when blank.
    /// </summary>
    public static Answer? ParseAnswer(string? text)
    {
        var lines = (text ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return null;
        var t = lines[0];
        IReadOnlyList<KeyValuePair<string, double>>? scores = null;
        if (lines.FirstOrDefault(l => l.StartsWith("scores:", StringComparison.OrdinalIgnoreCase)) is { } line)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(line["scores:".Length..]);
                scores = doc.RootElement.EnumerateObject()
                    .Where(o => o.Value.ValueKind == System.Text.Json.JsonValueKind.Number)
                    .Select(o => new KeyValuePair<string, double>(o.Name, o.Value.GetDouble()))
                    .OrderByDescending(kv => kv.Value).ToList();
            }
            catch (System.Text.Json.JsonException) { }
        }
        var abstained = t.Contains("[abstained", StringComparison.OrdinalIgnoreCase);
        if (abstained) t = t[..t.IndexOf("[abstained", StringComparison.OrdinalIgnoreCase)].Trim();
        double? confidence = null;
        if (ConfidenceRx().Match(t) is { Success: true } m)
        {
            confidence = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            t = t[..m.Index].Trim();
        }
        return t.Length == 0 ? null : new Answer(t.Trim('"'), confidence, abstained, scores);
    }

    /// <summary>
    /// The action an answer means: the answer itself when it is one of Crew's actions (a model choosing between them),
    /// else what the rule maps it to; null when it means none.
    /// </summary>
    public static string? ActionFor(DecisionRule rule, string value)
    {
        if (IsAction(value)) return value;
        var mapped = rule.Answers.FirstOrDefault(kv => kv.Key.Equals(value, StringComparison.OrdinalIgnoreCase)).Value;
        return mapped is not null && IsAction(mapped) ? mapped : null;
    }

    public static bool IsAction(string key) => DecisionSetup.Actions.Any(a => a.Key == key);

    /// <summary>Sure enough to act on: not held back, and at least the minimum confidence (an answer without one counts as sure).</summary>
    public static bool Sure(Answer a, double minimum) => !a.Abstained && (a.Confidence ?? 1) >= minimum;

    /// <summary>
    /// What an action does to the signal's notification: perfect = important, in Focused; report = important, in the
    /// Reported tab; notify = shown, with sound, whatever else; ignore = kept, read, not shown; delete = gone.
    /// </summary>
    public static InboxRules.Outcome Outcome(string action) => action switch
    {
        "flag_perfect" => new(["Focused"], Read: false, Important: true, Quiet: false, Ignore: false, Delete: false),
        "flag_report" => new([ReportedTab], Read: false, Important: true, Quiet: false, Ignore: false, Delete: false),
        "flag_ignore" => new([], Read: true, Important: false, Quiet: false, Ignore: true, Delete: false),
        "flag_delete" => new([], Read: false, Important: false, Quiet: false, Ignore: false, Delete: true),
        _ => InboxRules.Outcome.None, // flag_notify
    };

    /// <summary>
    /// A signal that has no notification of its own (an issue I created, a terminal finishing) gets one for these
    /// actions; ignore and delete leave it without.
    /// </summary>
    public static bool Notifies(string action) => action is "flag_perfect" or "flag_report" or "flag_notify";

    /// <summary>The label people read for an action key ("flag perfect").</summary>
    public static string Label(string action) => DecisionSetup.Actions.FirstOrDefault(a => a.Key == action)?.Label ?? action;

    /// <summary>A model id in words: "jeff.agents.after-result.next" under jeff reads "agents · after result · next".</summary>
    public static string ModelLabel(string? provider, string? model)
    {
        var name = model ?? "";
        if (provider is { Length: > 0 } && name.StartsWith(provider + ".", StringComparison.OrdinalIgnoreCase)) name = name[(provider.Length + 1)..];
        return string.Join(" · ", name.Split('.', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Replace('-', ' ').Replace('_', ' ')));
    }

    [GeneratedRegex(@"\(confidence\s+([0-9]*\.?[0-9]+)\)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex ConfidenceRx();
}
