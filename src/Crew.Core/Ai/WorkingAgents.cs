using System.Globalization;
using System.Text.Json;

namespace Crew.Core.Ai;

/// <summary>A task of Relay's as its list has it.</summary>
/// <param name="Prompt">The start of what it was asked.</param>
public sealed record RelayTaskRow(string Id, string State, string? Model, string? Parent, DateTimeOffset Created, string Prompt)
{
    public static IReadOnlyList<RelayTaskRow> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
        return [.. doc.RootElement.EnumerateArray().Where(t => Str(t, "task_id") is { Length: > 0 }).Select(t => new RelayTaskRow(Str(t, "task_id")!, Str(t, "state") ?? "",
            Str(t, "model") ?? Str(t, "provider"), Str(t, "parent"),
            DateTimeOffset.TryParse(Str(t, "created"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : DateTimeOffset.Now, Str(t, "prompt") ?? ""))];
    }

    /// <summary>What it's called in a list: the first line of what it was asked.</summary>
    public string Title
    {
        get
        {
            var line = Prompt.Split('\n').Select(l => l.Trim().TrimStart('#', ' ')).FirstOrDefault(l => l.Length > 0) ?? "A task of Relay's";
            return line.Length <= 80 ? line : line[..79].TrimEnd() + "\u2026";
        }
    }

    internal static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>Where a task of Relay's works, who started it, and the permission it waits for.</summary>
public sealed record RelayTaskPlace(string? Folder, string? By, RelayQuestion? Asks)
{
    public static RelayTaskPlace Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        var asks = r.TryGetProperty("pending_question", out var q) && q.ValueKind == JsonValueKind.Object
            ? RelayQuestion.Of(RelayTaskRow.Str(q, "tool") ?? "a tool", q.TryGetProperty("input", out var input) ? input : default) : null;
        return new RelayTaskPlace(RelayTaskRow.Str(r, "cwd"), RelayTaskRow.Str(r, "caller"), asks);
    }
}

/// <summary>An agent at work now, as the Agents panel lists it.</summary>
/// <param name="key">The same for as long as it works.</param>
public sealed class WorkingAgent(string key, AgentRun run)
{
    public string Key { get; } = key;
    public AgentRun Run { get; } = run;
    /// <summary>The conversation it works for (its issue, else its title), or the folder it works in.</summary>
    public string Where { get; set; } = "";
    /// <summary>What it's on, when its steps don't say.</summary>
    public string? On { get; set; }
    /// <summary>Not of a conversation: another program's or a terminal's, or a widget Crew builds.</summary>
    public bool Outside { get; init; }
    /// <summary>Stops it alone; null when it can't be. False: it couldn't be stopped.</summary>
    public Func<Task<bool>>? Stop { get; init; }
    /// <summary>Stops all of the conversation it works for (once for all its agents, by <see cref="Conversation"/>).</summary>
    public Func<Task<bool>>? StopAll { get; init; }
    public string Conversation { get; init; } = key;
    /// <summary>Shows its conversation.</summary>
    public Action? Open { get; init; }
    /// <summary>The repository, or the folder it works in.</summary>
    public string Folder { get; set; } = "";

    public bool Asks => Run.Asks is not null;
    public string Name => Run.Name ?? Run.Title;

    /// <summary>In a few words: what it waits for, the step it's on, or what it was given.</summary>
    public string Doing => Run.Asks?.What ?? (On is { Length: > 0 } on ? on : Run.Steps.Count > 0 ? new WorkStep(Run.Steps[^1], default).Title : Run.Name is null ? "Working" : Run.Title);
}

public static class WorkingAgents
{
    /// <summary>A task younger than this may be one of Crew's own, whose number it hasn't heard yet.</summary>
    public static readonly TimeSpan New = TimeSpan.FromSeconds(4);

    /// <summary>Those that need an answer first, then the ones that work longest.</summary>
    public static IReadOnlyList<WorkingAgent> Order(IEnumerable<WorkingAgent> all) =>
        [.. all.OrderBy(a => a.Asks ? 0 : 1).ThenBy(a => a.Run.Started).ThenBy(a => a.Key, StringComparer.Ordinal)];

    /// <summary>"3 working \u00B7 1 needs you"; "" when there are none.</summary>
    public static string Summary(IReadOnlyList<WorkingAgent> all)
    {
        var asks = all.Count(a => a.Asks);
        var working = all.Count - asks;
        return string.Join(" \u00B7 ", new[] { working > 0 ? $"{working} working" : null, asks > 0 ? $"{asks} need{(asks == 1 ? "s" : "")} you" : null }.OfType<string>());
    }

    /// <summary>Relay's tasks that no conversation of this Crew started (<paramref name="own"/>: the tasks those have).</summary>
    public static IReadOnlyList<RelayTaskRow> NotOwn(IEnumerable<RelayTaskRow> tasks, IReadOnlySet<string> own, DateTimeOffset now) =>
        [.. tasks.Where(t => !own.Contains(t.Id) && (t.Parent is null || !own.Contains(t.Parent)) && now - t.Created >= New)];

    /// <summary>What Stop all says it stops.</summary>
    public static (string Question, string? Note) StopAllWords(IReadOnlyList<WorkingAgent> all)
    {
        var outside = all.Count(a => a.Outside);
        var conversations = all.Where(a => !a.Outside).Select(a => a.Conversation).Distinct().Count();
        var notes = new List<string>();
        if (conversations > 0) notes.Add(conversations == 1 ? "The answer they work on stops too." : $"The {conversations} answers they work on stop too.");
        if (outside > 0) notes.Add(outside == 1 ? "1 of them isn't from Ask Claude." : $"{outside} of them aren't from Ask Claude.");
        return (all.Count == 1 ? "Stop 1 agent?" : $"Stop {all.Count} agents?", notes.Count == 0 ? null : string.Join(" ", notes));
    }
}
