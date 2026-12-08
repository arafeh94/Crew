using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Crew.Core.Ai;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Board;

/// <summary>
/// The board search's AI button: turns a question in plain words into a Jira search (JQL). Crew runs it within the
/// lead's projects only (<see cref="Scope"/>), so the AI's query can narrow the search but never widen it.
/// </summary>
public static partial class JqlWriter
{
    public const int MaxResults = 100;

    public static readonly JsonElement Schema = JsonDocument.Parse("""
        {
          "type": "object",
          "properties": {
            "jql": { "type": "string" },
            "explanation": { "type": "string" }
          },
          "required": ["jql", "explanation"]
        }
        """).RootElement;

    public record Written(string Jql, string Explanation);

    public static async Task<(Written? Query, string? Error)> WriteAsync(
        IRelay relay, string question, IReadOnlyList<JiraStatus> statuses, CrewSettings s, DateTimeOffset now, CancellationToken ct, IModelHealth? health = null)
    {
        using var aiLabel = Crew.Core.Ai.AiLog.As("Board search");
        var (ok, error) = await RelayTargets.AskFirstAsync<Written>(relay, Prompt(question, statuses, s, now), Schema, s, TryParse, ct, health);
        return ok is { } r ? (r.Parsed with { Jql = Scope(r.Parsed.Jql, s.ProjectKeys) }, null) : (null, error);
    }

    public static string Prompt(string question, IReadOnlyList<JiraStatus> statuses, CrewSettings s, DateTimeOffset now)
    {
        var b = new StringBuilder();
        b.AppendLine("You turn a software team lead's question about their Jira issues into one JQL query (Jira Cloud).");
        b.AppendLine("Rules:");
        b.AppendLine("- Write only the condition and an optional ORDER BY. Crew adds the project restriction itself, so don't mention projects.");
        b.AppendLine("- Use the people's account ids below for assignee/reporter (assignee = \"<id>\"), never their names. \"me\"/\"my\" = currentUser().");
        b.AppendLine("- Use only the status names below, in quotes. For words in the title or description use text ~ \"word\" (or summary ~).");
        b.AppendLine("- Dates: relative forms like updated >= -7d, created >= startOfWeek(), statusCategoryChangedDate <= -14d.");
        b.AppendLine("- Default ORDER BY updated DESC. Keep it simple and valid; no functions you aren't sure Jira Cloud has.");
        b.AppendLine("- explanation: one short sentence saying what the query finds, in the question's language.");
        b.AppendLine("Answer as JSON: {\"jql\": \"...\", \"explanation\": \"...\"}");
        b.AppendLine();
        b.AppendLine("Today: " + now.ToString("yyyy-MM-dd (dddd)", System.Globalization.CultureInfo.InvariantCulture));
        b.AppendLine("People (name = account id; group in brackets):");
        foreach (var m in s.Team) b.AppendLine($"- {m.DisplayName} = {m.AccountId}{(string.IsNullOrWhiteSpace(m.Group) ? "" : $" [{m.Group}]")}");
        if (s.Me() is { } me && s.Team.All(t => t.AccountId != me.AccountId)) b.AppendLine($"- {me.DisplayName} (the lead) = {me.AccountId}");
        b.AppendLine("Statuses (name · category):");
        foreach (var st in statuses) b.AppendLine($"- {st.Name} · {st.Category ?? "?"}");
        b.AppendLine("Issue types: Task, Bug, Story, Epic, Subtask.");
        b.AppendLine();
        b.AppendLine("Question:");
        b.AppendLine(question.Trim());
        return b.ToString();
    }

    /// <summary>
    /// "project in (keys) AND (condition) ORDER BY …": the AI's condition can only narrow the lead's projects. A query
    /// that is only an ORDER BY becomes the projects alone. Semicolons are cut (one query only).
    /// </summary>
    public static string Scope(string jql, IReadOnlyList<string> projectKeys)
    {
        var q = jql.Split(';')[0].Trim();
        var order = OrderBy().Match(q);
        var condition = (order.Success ? q[..order.Index] : q).Trim();
        var orderBy = order.Success ? q[order.Index..].Trim() : "ORDER BY updated DESC";
        var projects = $"project in ({string.Join(",", projectKeys.Select(k => "\"" + k.Replace("\"", "") + "\""))})";
        return (condition.Length == 0 ? projects : $"{projects} AND ({condition})") + " " + orderBy;
    }

    [GeneratedRegex(@"\border\s+by\b", RegexOptions.IgnoreCase)]
    private static partial Regex OrderBy();

    public static bool TryParse(AskResult r, out Written? query)
    {
        query = null;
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
                var jql = root.TryGetProperty("jql", out var q) && q.ValueKind == JsonValueKind.String ? q.GetString()!.Trim() : "";
                var why = root.TryGetProperty("explanation", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString()!.Trim() : "";
                if (jql.Length == 0) return false;
                query = new Written(jql, why);
                return true;
            }
        }
        catch (JsonException) { return false; }
    }
}
