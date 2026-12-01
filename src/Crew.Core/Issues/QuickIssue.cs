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

    /// <summary>"@me": the signed-in Jira user, set by the app from settings. Null until Crew knows who you are.</summary>
    public static TeamMember? Me { get; set; }

    public const string MeHandle = "me";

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
        // @5 = difficulty tier, @3days = due in 3 days.
        if (Regex.Match(partial, @"^(\d+)") is { Success: true } num && int.TryParse(num.Groups[1].Value, out var n))
        {
            var tier = TaskPlan.RoundDown(n);
            var tierLabel = tier == n ? $"@{tier} · difficulty {tier}" : $"@{tier} · difficulty {tier} (rounded down from {n})";
            var dayLabel = n == 1 ? "@1day · due tomorrow" : $"@{n}days · due in {n} days";
            var dayHandle = n == 1 ? "1day" : $"{n}days";
            return partial.Length > num.Length
                ? [new MentionSuggestion(dayHandle, dayLabel, true)]
                : [new MentionSuggestion(tier.ToString(), tierLabel, true), new MentionSuggestion(dayHandle, dayLabel, true)];
        }
        var p = Normalize(partial);
        var types = Types.Where(t => t.StartsWith(p, StringComparison.OrdinalIgnoreCase))
            .Select(t => new MentionSuggestion(t, $"@{t} · new {t}", true));
        var people = For(team)
            .Where(kv => p == "" || kv.Key.StartsWith(p, StringComparison.OrdinalIgnoreCase) || Normalize(kv.Value.DisplayName).Contains(p))
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => new MentionSuggestion(kv.Key, $"@{kv.Key} · {kv.Value.DisplayName}", false));
        var me = Me is { } you && MeHandle.StartsWith(p, StringComparison.OrdinalIgnoreCase)
            ? [new MentionSuggestion(MeHandle, $"@{MeHandle} · you ({you.DisplayName})", false)]
            : Array.Empty<MentionSuggestion>();
        return types.Concat(me).Concat(people).ToList();
    }

    /// <summary>Resolves "@sam", "@sam.astor" or "@samasfour" to a member. Error text when unknown or ambiguous.</summary>
    public static (TeamMember? Member, string? Error) Resolve(string word, IReadOnlyList<TeamMember> team)
    {
        var w = Normalize(word);
        var handles = For(team);
        if (handles.TryGetValue(w, out var exact)) return (exact, null);
        if (w == MeHandle)
            return Me is { } me ? (team.FirstOrDefault(m => m.AccountId == me.AccountId) ?? me, null)
                : (null, "Crew doesn't know who you are yet: Settings → Jira → Test.");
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

    /// <summary>
    /// Rewrites "@Full Name" (as AI text often writes it, with spaces) to the member's @handle, so the tag resolves.
    /// Longest names first, so "@Mohammad Ahmad" wins over a lone "@Mohammad".
    /// </summary>
    public static string Tag(string text, IReadOnlyList<TeamMember> team)
    {
        if (text.IndexOf('@') < 0 || team.Count == 0) return text;
        foreach (var (handle, m) in For(team).OrderByDescending(kv => kv.Value.DisplayName.Length))
        {
            var parts = Regex.Split(m.DisplayName.Trim(), @"[\s._\-]+").Where(p => p.Length > 0).Select(Regex.Escape).ToArray();
            if (parts.Length < 2) continue; // one-word names are already handles
            var pattern = @"(?<![\p{L}\p{N}])@" + string.Join(@"[\s._\-]+", parts) + @"(?![\p{L}\p{N}])";
            text = Regex.Replace(text, pattern, "@" + handle, RegexOptions.IgnoreCase);
        }
        return text;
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
/// <param name="Points">Difficulty tier from @5 (rounded down to a tier).</param>
/// <param name="Days">Due in this many days, from @3days.</param>
public record QuickCommand(string Type, TeamMember? Assignee, string Text, int? Points = null, int? Days = null);

public static partial class QuickIssueParser
{
    private static readonly HashSet<string> Filler = new(StringComparer.OrdinalIgnoreCase) { "add", "create", "new", "open", "a", "an", "to", "for", "assign", "and" };

    /// <summary>Words that only lead into an @tier or @days token ("in @2days", "tier @5"): dropped with it.</summary>
    private static readonly HashSet<string> Lead = new(StringComparer.OrdinalIgnoreCase) { "in", "within", "by", "due", "before", "until", "for", "tier", "difficulty", "points", "pts", "and", "with" };

    /// <summary>Removes words left dangling where an @token was taken out.</summary>
    private static void DropLead(List<string> words)
    {
        while (words.Count > 0 && Lead.Contains(words[^1].TrimEnd(',', ';', ':'))) words.RemoveAt(words.Count - 1);
    }

    public static (QuickCommand? Command, string? Error) Parse(string input, IReadOnlyList<TeamMember> team)
    {
        if (string.IsNullOrWhiteSpace(input)) return (null, "Write something like: @bug @sam \"login fails on Safari\"");

        var quoted = Quoted().Match(input);
        var text = quoted.Success ? quoted.Groups[1].Value : null;
        var rest = quoted.Success ? input.Remove(quoted.Index, quoted.Length) : input;

        string? type = null;
        TeamMember? assignee = null;
        int? points = null, days = null;
        var words = new List<string>();
        foreach (var token in rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!token.StartsWith('@') || token.Length == 1) { words.Add(token); continue; }
            var word = token[1..].TrimEnd(',', ';', ':', '.');
            if (Tier().Match(word) is { Success: true } t)
            {
                var p = TaskPlan.RoundDown(int.Parse(t.Groups[1].Value));
                if (points != null && points != p) return (null, "Use one difficulty tier, e.g. @5.");
                points = p;
                DropLead(words);
                continue;
            }
            if (Days().Match(word) is { Success: true } d)
            {
                var n = int.Parse(d.Groups[1].Value);
                if (days != null && days != n) return (null, "Use one due date, e.g. @3days.");
                days = n;
                DropLead(words);
                continue;
            }
            if (Handles.Types.Contains(word.ToLowerInvariant()))
            {
                if (type != null && type != word.ToLowerInvariant()) return (null, "Use one type: @bug or @task.");
                type = word.ToLowerInvariant();
                continue;
            }
            var (member, error) = Handles.Resolve(word, team);
            if (member is null)
            {
                // @bu → bug, @ta → task, when no one's name starts that way.
                var types = Handles.Types.Where(x => x.StartsWith(word, StringComparison.OrdinalIgnoreCase)).ToList();
                if (types.Count != 1) return (null, error);
                if (type != null && type != types[0]) return (null, "Use one type: @bug or @task.");
                type = types[0];
                continue;
            }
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
        return (new QuickCommand(type ?? "task", assignee, text, points, days), null);
    }

    [GeneratedRegex(@"^(\d{1,4})$")]
    private static partial Regex Tier();

    [GeneratedRegex(@"^(\d{1,4})(?:d|days?)$", RegexOptions.IgnoreCase)]
    private static partial Regex Days();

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
    string? DraftedBy,
    int? Points = null,
    int? Days = null);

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
        return (new IssueDraft(project, cmd.Type, cmd.Assignee, Clip(summary), description.Trim(), cmd.Text, by, cmd.Points, cmd.Days), null);
    }

    /// <param name="plan">Tier and due date, set right after the issue is created.</param>
    /// <param name="images">Uploaded after creation and shown at the end of the description.</param>
    public async Task<CreatedIssue> CreateAsync(IssueDraft d, CancellationToken ct, TaskPlan? plan = null, IReadOnlyList<UploadFile>? images = null)
    {
        images ??= [];
        if (images.FirstOrDefault(i => i.Data.LongLength > CommentService.MaxImageBytes) is { } big)
            throw new JiraException(400, $"{big.FileName} is larger than {CommentService.MaxImageBytes / 1024 / 1024} MB.");
        if (string.IsNullOrWhiteSpace(d.Summary)) throw new JiraException(400, "The summary is empty.");
        var types = await jira.IssueTypesAsync(d.ProjectKey, ct);
        var type = types.FirstOrDefault(t => !t.Subtask && t.Name.Equals(d.Type, StringComparison.OrdinalIgnoreCase))
            ?? throw new JiraException(400, $"Project {d.ProjectKey} has no \"{d.Type}\" issue type. It has: {string.Join(", ", types.Where(t => !t.Subtask).Select(t => t.Name))}.");
        var created = await jira.CreateIssueAsync(new NewIssue(d.ProjectKey, type.Id, Clip(d.Summary), d.Description, d.Assignee?.AccountId), ct);
        if (images.Count > 0)
        {
            try
            {
                var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                var named = images.Select((f, i) => f with { FileName = CommentService.UploadName(f.FileName, stamp, i) }).ToList();
                var uploaded = await jira.AddAttachmentsAsync(created.Key, named, ct);
                var names = uploaded.Count == named.Count ? uploaded.Select(a => a.FileName).ToList() : named.Select(f => f.FileName).ToList();
                await jira.SetWikiDescriptionAsync(created.Key, CommentService.WikiBody(d.Description, [], names), ct);
            }
            catch (JiraException ex) { throw new JiraException(ex.Status, $"Created {created.Key}, but couldn't add the images: {ex.Message}"); }
        }
        if (plan is null) return created;
        try { await TaskPlans.ApplyAsync(jira, created.Key, plan, ct); }
        catch (JiraException ex) { throw new JiraException(ex.Status, $"Created {created.Key}, but couldn't set the tier and date: {ex.Message}"); }
        return created;
    }

    public static string Prompt(QuickCommand c)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Turn this quick note from a team lead into a Jira {c.Type} for the person doing the work.");
        sb.AppendLine("Return JSON with:");
        sb.AppendLine($"- summary: a clear, specific title, at most {SummaryMax} characters, no issue key, no person's name, no trailing period.");
        sb.AppendLine(c.Type == "bug"
            ? "- description: plain text (no markdown). One or two sentences on the problem. Then, only if the note gives the information, lines \"Steps to reproduce:\", \"Expected:\", \"Actual:\". Never invent steps, versions or details."
            : "- description: plain text (no markdown). What needs doing and why, in a few sentences. Add \"Acceptance criteria:\" bullets only if the note states them. Never invent details.");
        sb.AppendLine("Keep the author's facts and wording where it is clear. Fix spelling.");
        sb.AppendLine("Write about the work itself. Never mention the note, its author, or that information is missing, unclear or cut off.");
        sb.AppendLine("A short note gets a short description: say what to do in one or two plain sentences. Don't pad or speculate.");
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
