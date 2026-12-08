using System.Text.Json;
using System.Text.RegularExpressions;
using Crew.Core.Ai;
using Crew.Core.Settings;

namespace Crew.Core.Board;

/// <summary>
/// Which icon a status shows, from what its name means, whatever the site calls it. The AI picks once per status
/// name from <see cref="All"/> (the app keeps its picks); until then, or if it can't, the name's words decide
/// (<see cref="ByWords"/>); a name none of them match falls back to Jira's category (<see cref="ByCategory"/>).
/// </summary>
public static class StatusIcons
{
    /// <summary>"None of these fits": the words, then the category, decide.</summary>
    public const string Other = "other";

    /// <summary>The icons, by id, with what each means (the AI reads these).</summary>
    public static readonly IReadOnlyList<(string Id, string Means)> All =
    [
        ("cancelled", "stopped for good without being done: cancelled, rejected, won't do, abandoned, invalid"),
        ("duplicate", "the same as another issue"),
        ("paused", "work stopped for now and will resume: paused, on hold, deferred, parked"),
        ("blocked", "can't go on until something else happens: blocked, impediment, stuck"),
        ("reopened", "came back after it was finished: reopened"),
        ("done", "finished: done, closed, resolved, completed, fixed"),
        ("released", "out to users: released, deployed, live, in production, shipped"),
        ("approved", "approved, accepted or signed off"),
        ("review", "someone reads or reviews the work: in review, code review"),
        ("testing", "the work is tested or verified: QA, testing, UAT, verification"),
        ("waiting", "waiting for the next step to start: ready for, pending, awaiting"),
        ("design", "being designed or specified: design, spec, analysis"),
        ("in-progress", "being worked on now: in progress, in development, doing"),
        ("backlog", "kept for later, not planned yet: backlog"),
        ("to-do", "planned, not started yet: to do, open, new, selected for development"),
    ];

    // The words in a status name that say what it is, in order: Paused before In Progress, Cancelled before Done,
    // "In DEV QA" is testing. A word matches at the start of a word of the name ("dev" in "In DEV QA").
    private static readonly (string Id, string[] Words)[] Words =
    [
        ("cancelled", ["cancel", "abandon", "reject", "decline", "won't do", "wont do", "invalid"]),
        ("duplicate", ["duplicate"]),
        ("paused", ["pause", "hold", "defer", "parked"]),
        ("blocked", ["block", "impediment", "stuck"]),
        ("reopened", ["reopen"]),
        ("done", ["done", "closed", "resolved", "complete", "finished", "fixed"]),
        ("released", ["release", "deploy", "live", "production", "shipped"]),
        ("approved", ["approve", "accepted", "signed off"]),
        ("review", ["review"]),
        ("testing", ["qa", "test", "uat", "verif"]),
        ("waiting", ["wait", "pending", "awaiting", "ready"]),
        ("design", ["design", "spec", "analysis"]),
        ("in-progress", ["progress", "doing", "dev", "develop", "working", "implement", "active", "started"]),
        ("backlog", ["backlog"]),
        ("to-do", ["to do", "todo", "open", "new", "selected"]),
    ];

    /// <summary>The icon the name's words say, or null when none of them is in it.</summary>
    public static string? ByWords(string name)
    {
        var n = " " + Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9']+", " ") + " ";
        foreach (var (id, words) in Words)
            if (words.Any(w => n.Contains(" " + w, StringComparison.Ordinal))) return id;
        return null;
    }

    /// <summary>Jira's category (new, indeterminate, done) as an icon; <see cref="Other"/> without one.</summary>
    public static string ByCategory(string? category) => category?.ToLowerInvariant() switch
    {
        "done" => "done",
        "indeterminate" => "in-progress",
        "new" => "to-do",
        _ => Other,
    };

    /// <summary>The icon a status shows: the AI's pick (unless it found none fitting), its words, its category.</summary>
    public static string For(string name, string? category, string? aiPick) =>
        aiPick is { Length: > 0 } ai && ai != Other && All.Any(i => i.Id == ai) ? ai : ByWords(name) ?? ByCategory(category);

    public static string Prompt(IReadOnlyList<string> names) =>
        "Pick the icon that best describes each Jira status below, by what the status means for the work on an issue.\n" +
        "Icons (id: meaning):\n" + string.Join("\n", All.Select(i => $"- {i.Id}: {i.Means}")) + $"\n- {Other}: none of these fits\n" +
        "Statuses:\n" + string.Join("\n", names.Select(n => "- " + n)) + "\n" +
        "Answer as JSON: {\"icons\": {\"<status exactly as written>\": \"<icon id>\"}}, every status once.";

    public static readonly JsonElement Schema = JsonDocument.Parse(JsonSerializer.Serialize(new
    {
        type = "object",
        properties = new { icons = new { type = "object", additionalProperties = new { type = "string", @enum = All.Select(i => i.Id).Append(Other).ToArray() } } },
        required = new[] { "icons" },
    })).RootElement.Clone();

    /// <summary>The AI's picks for the statuses asked about: invented names and unknown icons are dropped.</summary>
    public static bool TryParse(AskResult r, IReadOnlyCollection<string> names, out Dictionary<string, string>? picks)
    {
        picks = null;
        try
        {
            using var doc = r.Json is { } j ? JsonDocument.Parse(j.GetRawText())
                : !string.IsNullOrWhiteSpace(r.Answer) ? JsonDocument.Parse(RelayTargets.StripFence(r.Answer)) : null;
            if (doc is null || !doc.RootElement.TryGetProperty("icons", out var icons) || icons.ValueKind != JsonValueKind.Object) return false;
            var known = All.Select(i => i.Id).Append(Other).ToHashSet();
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in icons.EnumerateObject())
                if (names.FirstOrDefault(n => n.Equals(p.Name.Trim(), StringComparison.OrdinalIgnoreCase)) is { } name
                    && p.Value.ValueKind == JsonValueKind.String && p.Value.GetString()?.Trim().ToLowerInvariant() is { } id && known.Contains(id))
                    result[name] = id;
            picks = result;
            return result.Count > 0;
        }
        catch (JsonException) { return false; }
    }

    /// <summary>One ask for all <paramref name="names"/>, through the lead's AI chain (Settings → Relay).</summary>
    public static async Task<(Dictionary<string, string>? Picks, string? Error)> PickAsync(IRelay relay, IReadOnlyList<string> names, CrewSettings s,
        CancellationToken ct, IModelHealth? health = null)
    {
        using var aiLabel = Crew.Core.Ai.AiLog.As("Status icons");
        var (ok, error) = await RelayTargets.AskFirstAsync<Dictionary<string, string>>(relay, Prompt(names), Schema, s,
            (AskResult r, out Dictionary<string, string>? p) => TryParse(r, names, out p), ct, health);
        return ok is { } r ? (r.Parsed, null) : (null, error);
    }
}
