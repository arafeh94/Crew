using System.Text;
using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Board;

/// <summary>
/// The AI button under Settings → Jira → Status filters: turns the lead's description ("one for everything
/// waiting on testing, one for planning") into filters that use only the projects' real status names.
/// </summary>
public static class StatusFilterWriter
{
    public static readonly JsonElement Schema = JsonDocument.Parse("""
        {
          "type": "object",
          "properties": {
            "filters": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "name": { "type": "string" },
                  "statuses": { "type": "array", "items": { "type": "string" } }
                },
                "required": ["name", "statuses"]
              }
            }
          },
          "required": ["filters"]
        }
        """).RootElement;

    public static async Task<(List<StatusFilter>? Filters, string? Error)> WriteAsync(
        IRelay relay, string description, IReadOnlyList<JiraStatus> statuses, CrewSettings s, CancellationToken ct, IModelHealth? health = null)
    {
        using var aiLabel = Crew.Core.Ai.AiLog.As("Status filters");
        if (statuses.Count == 0) return (null, "Crew couldn't read the projects' statuses from Jira; check the connection.");
        var (ok, error) = await RelayTargets.AskFirstAsync<List<StatusFilter>>(relay, Prompt(description, statuses), Schema, s, TryParse, ct, health);
        if (ok is not { } r) return (null, error);
        var filters = Keep(r.Parsed, statuses);
        return filters.Count > 0 ? (filters, null) : (null, "The AI's filters used no real status names; try describing them differently.");
    }

    public static string Prompt(string description, IReadOnlyList<JiraStatus> statuses)
    {
        var b = new StringBuilder();
        b.AppendLine("You set up board filters for a software team lead's Jira dashboard. A filter has a short name and the statuses it shows.");
        b.AppendLine("Task: turn the lead's description into filters. Use ONLY the status names listed below, spelled exactly as listed.");
        b.AppendLine("Name each filter in 1-3 words (e.g. \"Review & QA\", \"Planning\"). Put a status in more than one filter only if the description asks for it.");
        b.AppendLine("If the lead already wrote lines like \"Name: Status, Status\", keep them and fix their status names to the listed ones.");
        b.AppendLine("Answer as JSON: {\"filters\": [{\"name\": \"...\", \"statuses\": [\"...\"]}]}");
        b.AppendLine();
        b.AppendLine("Statuses (name · Jira category):");
        foreach (var st in statuses) b.AppendLine($"- {st.Name} · {st.Category ?? "?"}");
        b.AppendLine();
        b.AppendLine("Lead's description:");
        b.AppendLine(string.IsNullOrWhiteSpace(description)
            ? "(empty) Suggest a few useful filters: one per stage of the workflow that has several statuses (e.g. planning, review and QA)."
            : description.Trim());
        return b.ToString();
    }

    /// <summary>Keeps only real statuses (spelled as Jira spells them) and drops filters left empty.</summary>
    public static List<StatusFilter> Keep(IEnumerable<StatusFilter> filters, IReadOnlyList<JiraStatus> statuses) =>
        filters
            .Select(f => new StatusFilter(string.Join(' ', f.Name.Replace(':', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries)), // ":" ends the name in the box
                f.Statuses.Select(x => statuses.FirstOrDefault(st => st.Name.Equals(x.Trim(), StringComparison.OrdinalIgnoreCase))?.Name)
                    .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList()))
            .Where(f => f.Name.Length > 0 && f.Statuses.Count > 0)
            .DistinctBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static bool TryParse(AskResult r, out List<StatusFilter>? filters)
    {
        filters = null;
        try
        {
            JsonElement root;
            JsonDocument? doc = null;
            if (r.Json is { ValueKind: JsonValueKind.Object } j) root = j;
            else if (r.Answer is { } a) { doc = JsonDocument.Parse(RelayTargets.StripFence(a)); root = doc.RootElement; }
            else return false;
            using (doc)
            {
                if (root.ValueKind != JsonValueKind.Object) return false;
                if (!root.TryGetProperty("filters", out var list) || list.ValueKind != JsonValueKind.Array) return false;
                filters = list.EnumerateArray()
                    .Where(f => f.ValueKind == JsonValueKind.Object)
                    .Select(f => new StatusFilter(
                        f.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()! : "",
                        f.TryGetProperty("statuses", out var st) && st.ValueKind == JsonValueKind.Array
                            ? st.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
                            : []))
                    .ToList();
                return filters.Count > 0;
            }
        }
        catch (JsonException) { return false; }
    }
}
