using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Crew.Core.Ai;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Issues;

/// <summary>A suggestion shown after typing @: a team member or an issue type.</summary>
public record MentionSuggestion(string Handle, string Label, bool IsType);

/// <summary>Short @handles for team members, e.g. "sam.astor" → @sam; unique across the team.</summary>
public static class Handles
{
    public static readonly string[] Types = ["bug", "task"];

    public static IReadOnlyDictionary<string, TeamMember> For(IReadOnlyList<TeamMember> team)
    {
        var byFirst = team.GroupBy(m => First(m.DisplayName)).ToDictionary(g => g.Key, g => g.Count());
        var result = new Dictionary<string, TeamMember>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in team)
        {
            var first = First(m.DisplayName);
            var handle = byFirst[first] == 1 && !Types.Contains(first) ? first : Full(m.DisplayName);
            var h = handle;
            for (var n = 2; result.ContainsKey(h); n++) h = handle + n;
            result[h] = m;
        }
        return result;
    }

    /// <summary>Suggestions for the @word being typed (without the @). Types first, then people.</summary>
    public static IReadOnlyList<MentionSuggestion> Suggest(string partial, IReadOnlyList<TeamMember> team)
    {
        var p = Normalize(partial);
        var types = Types.Where(t => t.StartsWith(p, StringComparison.OrdinalIgnoreCase))
            .Select(t => new MentionSuggestion(t, $"@{t} · new {t}", true));
        var people = For(team)
            .Where(kv => p == "" || kv.Key.StartsWith(p, StringComparison.OrdinalIgnoreCase) || Normalize(kv.Value.DisplayName).Contains(p))
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => new MentionSuggestion(kv.Key, $"@{kv.Key} · {kv.Value.DisplayName}", false));
        return types.Concat(people).ToList();
    }

    /// <summary>Resolves "@sam", "@sam.astor" or "@samasfour" to a member. Error text when unknown or ambiguous.</summary>
    public static (TeamMember? Member, string? Error) Resolve(string word, IReadOnlyList<TeamMember> team)
    {
        var w = Normalize(word);
        var handles = For(team);
        if (handles.TryGetValue(w, out var exact)) return (exact, null);
        var full = team.Where(m => Full(m.DisplayName) == w).ToList();
        if (full.Count == 1) return (full[0], null);
        var prefix = handles.Where(kv => kv.Key.StartsWith(w, StringComparison.OrdinalIgnoreCase) || Full(kv.Value.DisplayName).StartsWith(w)).Select(kv => kv.Value).Distinct().ToList();
        return prefix.Count switch
        {
            1 => (prefix[0], null),
            0 => (null, $"No one called @{word} on the team. Pick from the @ suggestions."),
            _ => (null, $"@{word} matches {string.Join(", ", prefix.Select(m => m.DisplayName))}. Be more specific."),
        };
    }

    private static string First(string name) => Normalize(Regex.Split(name.Trim(), @"[\s._\-]+")[0]);
    private static string Full(string name) => Normalize(name);

    public static string Normalize(string s)
    {
        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var ch in d)
            if (char.IsLetterOrDigit(ch) && CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(ch));
        return sb.ToString();
    }
}

/// <summary>A parsed "@bug @sam \"what's broken\"" command.</summary>
public record QuickCommand(string Type, TeamMember? Assignee, string Text);

public static partial class QuickIssueParser
{
    private static readonly HashSet<string> Filler = new(StringComparer.OrdinalIgnoreCase) { "add", "create", "new", "open", "a", "an", "to", "for", "assign", "and" };

    public static (QuickCommand? Command, string? Error) Parse(string input, IReadOnlyList<TeamMember> team)
    {
        if (string.IsNullOrWhiteSpace(input)) return (null, "Write something like: @bug @sam \"login fails on Safari\"");

        var quoted = Quoted().Match(input);
        var text = quoted.Success ? quoted.Groups[1].Value : null;
        var rest = quoted.Success ? input.Remove(quoted.Index, quoted.Length) : input;

        string? type = null;
        TeamMember? assignee = null;
        var words = new List<string>();
        foreach (var token in rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!token.StartsWith('@') || token.Length == 1) { words.Add(token); continue; }
            var word = token[1..].TrimEnd(',', ';', ':', '.');
            if (Handles.Types.Contains(word.ToLowerInvariant()))
            {
                if (type != null && type != word.ToLowerInvariant()) return (null, "Use one type: @bug or @task.");
                type = word.ToLowerInvariant();
                continue;
            }
            var (member, error) = Handles.Resolve(word, team);
            if (member is null) return (null, error);
            if (assignee != null && assignee.AccountId != member.AccountId) return (null, "Assign to one person only.");
            assignee = member;
        }

        if (text is null)
        {
            while (words.Count > 0 && Filler.Contains(words[0])) words.RemoveAt(0);
            text = string.Join(' ', words);
        }
        text = text.Trim();
        if (text.Length == 0) return (null, "Add a description, e.g. @bug @sam \"login fails on Safari\"");
        return (new QuickCommand(type ?? "task", assignee, text), null);
    }

    [GeneratedRegex("[\"“”]([^\"“”]+)[\"“”]")]
    private static partial Regex Quoted();
}

/// <summary>A drafted issue the lead can edit before creating.</summary>
public record IssueDraft(
    string ProjectKey,
    string Type,
    TeamMember? Assignee,
    string Summary,
    string Description,
    string Note,
    string? DraftedBy);

/// <summary>Turns a quick note into a Jira issue: AI writes the text, Crew decides type and assignee.</summary>
public class QuickIssueService(IJiraClient jira, IRelay relay, IModelHealth? health = null)
{
    public const int SummaryMax = 120;

    public static readonly JsonElement DraftSchema = JsonDocument.Parse("""
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["summary", "description"],
          "properties": {
            "summary": { "type": "string" },
            "description": { "type": "string" }
          }
        }
        """).RootElement.Clone();

    private record DraftText(string Summary, string Description);

    public async Task<(IssueDraft? Draft, string? Error)> DraftAsync(string input, CrewSettings s, CancellationToken ct)
    {
        var (cmd, error) = QuickIssueParser.Parse(input, s.Team);
        if (cmd is null) return (null, error);
        var project = s.ProjectKeys.FirstOrDefault();
        if (project is null) return (null, "No Jira project configured.");

        var (ok, _) = await RelayTargets.AskFirstAsync<DraftText>(relay, Prompt(cmd), DraftSchema, s, TryParse, ct, health);
        var summary = ok is { } a ? a.Parsed.Summary : Fallback(cmd.Text);
        var description = ok is { } b ? b.Parsed.Description : cmd.Text;
        var by = ok is { } c ? $"{c.Result.Provider}/{c.Result.Model}" : null;
        return (new IssueDraft(project, cmd.Type, cmd.Assignee, Clip(summary), description.Trim(), cmd.Text, by), null);
    }

    public async Task<CreatedIssue> CreateAsync(IssueDraft d, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(d.Summary)) throw new JiraException(400, "The summary is empty.");
        var types = await jira.IssueTypesAsync(d.ProjectKey, ct);
        var type = types.FirstOrDefault(t => !t.Subtask && t.Name.Equals(d.Type, StringComparison.OrdinalIgnoreCase))
            ?? throw new JiraException(400, $"Project {d.ProjectKey} has no \"{d.Type}\" issue type. It has: {string.Join(", ", types.Where(t => !t.Subtask).Select(t => t.Name))}.");
        return await jira.CreateIssueAsync(new NewIssue(d.ProjectKey, type.Id, Clip(d.Summary), d.Description, d.Assignee?.AccountId), ct);
    }

    public static string Prompt(QuickCommand c)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Turn this quick note from a team lead into a Jira {c.Type}.");
        sb.AppendLine("Return JSON with:");
        sb.AppendLine($"- summary: a clear, specific title, at most {SummaryMax} characters, no issue key, no person's name, no trailing period.");
        sb.AppendLine(c.Type == "bug"
            ? "- description: plain text (no markdown). One or two sentences on the problem. Then, only if the note gives the information, lines \"Steps to reproduce:\", \"Expected:\", \"Actual:\". Never invent steps, versions or details."
            : "- description: plain text (no markdown). What needs doing and why, in a few sentences. Add \"Acceptance criteria:\" bullets only if the note states them. Never invent details.");
        sb.AppendLine("Keep the author's facts and wording where it is clear. Fix spelling.");
        sb.AppendLine();
        sb.AppendLine("NOTE:");
        sb.AppendLine(c.Text);
        return sb.ToString();
    }

    private static bool TryParse(AskResult r, out DraftText? d)
    {
        d = null;
        try
        {
            if (r.Json is { } j) d = j.Deserialize<DraftText>(BriefService.Json);
            else if (!string.IsNullOrWhiteSpace(r.Answer)) d = JsonSerializer.Deserialize<DraftText>(RelayTargets.StripFence(r.Answer), BriefService.Json);
        }
        catch (JsonException) { return false; }
        return d is { Summary.Length: > 0, Description: not null };
    }

    /// <summary>Without AI: first sentence of the note as the summary.</summary>
    public static string Fallback(string text)
    {
        var first = Regex.Split(text.Trim(), @"(?<=[.!?])\s+|\n")[0].Trim().TrimEnd('.');
        return Clip(first.Length > 0 ? char.ToUpperInvariant(first[0]) + first[1..] : text);
    }

    private static string Clip(string s)
    {
        s = s.Replace('\n', ' ').Trim();
        return s.Length <= SummaryMax ? s : s[..(SummaryMax - 1)].TrimEnd() + "…";
    }
}
