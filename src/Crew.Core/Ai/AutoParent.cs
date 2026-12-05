using System.Text.Json;
using System.Text.Json.Nodes;
using Crew.Core.Jira;

namespace Crew.Core.Ai;

/// <summary>
/// Auto parent: Jeff picks the epic an issue belongs under. The options are the epics the active sprint is working
/// on (its epics, and the epics its issues belong to), the most recently active first, at most 32 (the function's
/// limit), each given by its title alone. With no active sprint (or none of its work under an epic) the most recently
/// updated open epics stand in. Jeff's function is the open router: the caller gives the question, the options and
/// the issue.
/// </summary>
public static class AutoParent
{
    /// <summary>Jeff's function: routes a request to one of the caller's options.</summary>
    public const string Function = "jeff.routing.router-open.specialist";

    /// <summary>The most epics sent (the function takes up to 32 options).</summary>
    public const int MaxEpics = 32;

    private const string Instructions =
        "Pick the epic this issue belongs under: the one whose work it is part of. The options are the epics the team is working on, by title.";

    public sealed record Epic(string Key, string Title);

    /// <summary>Jeff's pick and how sure it is (0 to 1).</summary>
    public sealed record Pick(Epic Epic, double Confidence)
    {
        public string Fit => AutoAssign.Fit(Confidence);
    }

    /// <summary>One auto parent: what Jeff was given and what it answered, for the More tab.</summary>
    public sealed record Run(AutoAssign.Issue Issue, string From, IReadOnlyList<Epic> Epics, IReadOnlyDictionary<string, Epic> Keys,
        DecisionEngine.Answer Answer, Pick? Pick, DateTimeOffset At)
    {
        /// <summary>Every epic with Jeff's probability, highest first (0 for those it gave none).</summary>
        public IReadOnlyList<(Epic Epic, double Probability)> Ranking =>
            Keys.Select(k => (k.Value, Answer.Scores?.FirstOrDefault(s => s.Key == k.Key).Value ?? 0))
                .OrderByDescending(x => x.Item2).ToList();
    }

    /// <summary>
    /// The active sprint's epics, most recently active first: an epic in the sprint, or the epic a sprint issue belongs
    /// to, placed by its latest updated issue. <paramref name="sprint"/> is the sprint's issues, newest update first;
    /// <paramref name="open"/> the open issues (the epics' titles come from there; a closed epic isn't offered).
    /// </summary>
    public static IReadOnlyList<Epic> SprintEpics(IReadOnlyList<DetailedIssue> sprint, IReadOnlyList<JiraIssue> open, string? self = null)
    {
        var epics = open.Where(IsEpic).GroupBy(i => i.Key).ToDictionary(g => g.Key, g => g.First());
        var result = new List<Epic>();
        foreach (var d in sprint)
        {
            var key = IsEpic(d.Issue) ? d.Issue.Key : d.Parent;
            if (key is null || key.Equals(self, StringComparison.OrdinalIgnoreCase) || result.Any(e => e.Key == key)) continue;
            if (epics.TryGetValue(key, out var epic)) result.Add(new Epic(epic.Key, epic.Summary.Trim()));
            if (result.Count == MaxEpics) break;
        }
        return result;
    }

    /// <summary>The most recently updated open epics: the stand-in when the sprint gives none.</summary>
    public static IReadOnlyList<Epic> RecentEpics(IReadOnlyList<JiraIssue> open, string? self = null) =>
        open.Where(i => IsEpic(i) && !i.Key.Equals(self, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(i => i.Updated).Take(MaxEpics).Select(i => new Epic(i.Key, i.Summary.Trim())).ToList();

    private static bool IsEpic(JiraIssue i) => string.Equals(i.Type, "Epic", StringComparison.OrdinalIgnoreCase);

    /// <summary>The options' keys: e1, e2 … in the epics' order.</summary>
    public static IReadOnlyDictionary<string, Epic> Keys(IReadOnlyList<Epic> epics) =>
        epics.Select((e, n) => (Key: "e" + (n + 1), e)).ToDictionary(x => x.Key, x => x.e);

    /// <summary>
    /// What Jeff is sent: <c>{"input": {"instructions", "options", "state"}, "labels": {key: epic title}}</c>. The
    /// state is the issue as JSON text (title, type, description cut to 1500 characters).
    /// </summary>
    public static string Prompt(AutoAssign.Issue issue, IReadOnlyDictionary<string, Epic> keys)
    {
        var description = issue.Description.Trim();
        if (description.Length > 1500) description = description[..1500].TrimEnd() + "…";
        var state = new JsonObject { ["title"] = issue.Title.Trim(), ["type"] = issue.Type ?? "Task" };
        if (description.Length > 0) state["description"] = description;
        var labels = new JsonObject();
        foreach (var (key, epic) in keys) labels[key] = epic.Title;
        return new JsonObject
        {
            ["input"] = new JsonObject
            {
                ["instructions"] = Instructions,
                ["options"] = new JsonArray([.. keys.Keys.Select(k => (JsonNode?)JsonValue.Create(k))]),
                ["state"] = state.ToJsonString(),
            },
            ["labels"] = labels,
        }.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    /// <summary>Jeff's first choice (or its highest-scored epic when the value isn't one); null when it names none.</summary>
    public static Pick? Read(DecisionEngine.Answer? a, IReadOnlyDictionary<string, Epic> keys)
    {
        if (a is null) return null;
        if (keys.TryGetValue(a.Value.Trim(), out var epic))
            return new Pick(epic, a.Confidence ?? a.Scores?.FirstOrDefault(s => s.Key == a.Value.Trim()).Value ?? 1);
        foreach (var (key, p) in a.Scores ?? [])
            if (keys.TryGetValue(key, out var best)) return new Pick(best, p);
        return null;
    }
}
