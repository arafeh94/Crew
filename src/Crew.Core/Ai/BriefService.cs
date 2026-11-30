using System.Text.Json;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.State;

namespace Crew.Core.Ai;

public record MemberBrief(string Name, string Now, string Moved, string? Risk);

public record TeamBrief(string Headline, IReadOnlyList<MemberBrief> Members, IReadOnlyList<string> Risks);

public record BriefOutcome(TeamBrief? Brief, string? Provider, string? Model, string? Unavailable);

public class BriefService(IRelay relay)
{
    public const string Route = "team-watch";
    public const string Mode = "readonly";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<BriefOutcome> GenerateAsync(IReadOnlyList<JiraIssue> board, IReadOnlyList<CrewEvent> last24h, CrewSettings s, DateTimeOffset now, CancellationToken ct)
    {
        var prompt = BriefPrompt.Build(board, last24h, s.Team, s.StaleDays, now);
        string? lastError = null;
        foreach (var req in Targets(prompt, BriefPrompt.Schema, s))
        {
            var r = await relay.AskAsync(req, ct);
            if (r.Error is null && TryParse(r, out var brief))
                return new BriefOutcome(brief, r.Provider, r.Model, null);
            lastError = r.Error ?? "the model did not return a valid brief";
        }
        return new BriefOutcome(null, null, null, $"Brief unavailable: {lastError}");
    }

    public async Task<AskResult> TestAsync(CrewSettings s, CancellationToken ct)
    {
        AskResult? last = null;
        foreach (var req in Targets("Reply with the word ok.", null, s))
        {
            last = await relay.AskAsync(req, ct);
            if (last.Error is null) return last;
        }
        return last!;
    }

    private static IEnumerable<AskRequest> Targets(string prompt, JsonElement? schema, CrewSettings s)
    {
        if (s.AiProvider is null)
        {
            yield return new AskRequest(prompt, Route, null, null, Mode, schema);
            yield break;
        }
        yield return new AskRequest(prompt, null, s.AiProvider, s.AiModel, Mode, schema);
        if (s.AiFallbackToAuto) yield return new AskRequest(prompt, Route, null, null, Mode, schema);
    }

    private static bool TryParse(AskResult r, out TeamBrief? brief)
    {
        brief = null;
        try
        {
            if (r.Json is { } j) brief = j.Deserialize<TeamBrief>(Json);
            else if (!string.IsNullOrWhiteSpace(r.Answer)) brief = JsonSerializer.Deserialize<TeamBrief>(StripFence(r.Answer), Json);
        }
        catch (JsonException) { return false; }
        return brief is { Headline: not null, Members: not null, Risks: not null };
    }

    private static string StripFence(string s)
    {
        s = s.Trim();
        if (!s.StartsWith("```")) return s;
        var start = s.IndexOf('\n');
        var end = s.LastIndexOf("```", StringComparison.Ordinal);
        return start >= 0 && end > start ? s[(start + 1)..end] : s;
    }
}
