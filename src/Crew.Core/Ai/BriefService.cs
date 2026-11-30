using System.Text.Json;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.State;

namespace Crew.Core.Ai;

/// <summary>One recommended action for the team lead, about one issue (or one person).</summary>
public record ActionCard(
    string? IssueKey,
    string Person,
    string Issue,
    string Action,
    string? Comment,
    string Priority);

/// <summary>The AI's action list. Replaces the old prose team brief.</summary>
public record ActionBrief(string Headline, IReadOnlyList<ActionCard> Cards);

public record BriefOutcome(ActionBrief? Brief, string? Provider, string? Model, string? Unavailable);

public class BriefService(IRelay relay)
{
    public const string Route = "team-watch";
    public const string Mode = "readonly";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string[] Priorities = ["high", "medium", "low"];

    public async Task<BriefOutcome> GenerateAsync(IReadOnlyList<JiraIssue> board, IReadOnlyList<CrewEvent> last24h, CrewSettings s, DateTimeOffset now, CancellationToken ct)
    {
        var prompt = BriefPrompt.Build(board, last24h, s.Team, s.StaleDays, now);
        var (r, error) = await RelayTargets.AskFirstAsync<ActionBrief>(relay, prompt, BriefPrompt.Schema, s, TryParse, ct);
        return r is { } ok
            ? new BriefOutcome(Normalize(ok.Parsed, board), ok.Result.Provider, ok.Result.Model, null)
            : new BriefOutcome(null, null, null, $"Actions unavailable: {error}");
    }

    public async Task<AskResult> TestAsync(CrewSettings s, CancellationToken ct)
    {
        AskResult? last = null;
        foreach (var req in RelayTargets.For("Reply with the word ok.", null, s))
        {
            last = await relay.AskAsync(req, ct);
            if (last.Error is null) return last;
        }
        return last!;
    }

    /// <summary>Drops cards about issues that aren't on the board (the model must not invent keys) and sorts by priority.</summary>
    private static ActionBrief Normalize(ActionBrief b, IReadOnlyList<JiraIssue> board)
    {
        var keys = board.Select(i => i.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var cards = b.Cards
            .Where(c => !string.IsNullOrWhiteSpace(c.Action))
            .Select(c => c with
            {
                IssueKey = string.IsNullOrWhiteSpace(c.IssueKey) ? null : c.IssueKey.Trim().ToUpperInvariant(),
                Priority = Priorities.Contains(c.Priority?.ToLowerInvariant()) ? c.Priority!.ToLowerInvariant() : "medium",
                Comment = string.IsNullOrWhiteSpace(c.Comment) ? null : c.Comment.Trim(),
            })
            .Where(c => c.IssueKey is null || keys.Contains(c.IssueKey))
            .OrderBy(c => Array.IndexOf(Priorities, c.Priority))
            .ToList();
        return new ActionBrief(b.Headline, cards);
    }

    internal static bool TryParse(AskResult r, out ActionBrief? brief)
    {
        brief = null;
        try
        {
            if (r.Json is { } j) brief = j.Deserialize<ActionBrief>(Json);
            else if (!string.IsNullOrWhiteSpace(r.Answer)) brief = JsonSerializer.Deserialize<ActionBrief>(RelayTargets.StripFence(r.Answer), Json);
        }
        catch (JsonException) { return false; }
        return brief is { Headline: not null, Cards: not null };
    }
}

/// <summary>Which Relay targets to try, in order, for the configured model.</summary>
public static class RelayTargets
{
    public static IEnumerable<AskRequest> For(string prompt, JsonElement? schema, CrewSettings s)
    {
        if (s.AiProvider is null)
        {
            yield return new AskRequest(prompt, BriefService.Route, null, null, BriefService.Mode, schema);
            yield break;
        }
        yield return new AskRequest(prompt, null, s.AiProvider, s.AiModel, BriefService.Mode, schema);
        if (s.AiFallbackToAuto) yield return new AskRequest(prompt, BriefService.Route, null, null, BriefService.Mode, schema);
    }

    public delegate bool Parser<T>(AskResult r, out T? parsed);

    /// <summary>Asks each target until one answers with something <paramref name="parse"/> accepts.</summary>
    public static async Task<((AskResult Result, T Parsed)? Ok, string? Error)> AskFirstAsync<T>(
        IRelay relay, string prompt, JsonElement? schema, CrewSettings s, Parser<T> parse, CancellationToken ct) where T : class
    {
        string? lastError = null;
        foreach (var req in For(prompt, schema, s))
        {
            var r = await relay.AskAsync(req, ct);
            if (r.Error is null && parse(r, out var parsed) && parsed is not null)
                return ((r, parsed), null);
            lastError = r.Error ?? "the model did not return a valid answer";
        }
        return (null, lastError);
    }

    public static string StripFence(string s)
    {
        s = s.Trim();
        if (!s.StartsWith("```")) return s;
        var start = s.IndexOf('\n');
        var end = s.LastIndexOf("```", StringComparison.Ordinal);
        return start >= 0 && end > start ? s[(start + 1)..end] : s;
    }
}
