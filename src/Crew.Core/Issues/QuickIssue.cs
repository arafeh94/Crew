using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Crew.Core.Ai;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Issues;

/// <summary>A suggestion shown after typing @: a team member or an issue type.</summary>
/// <param name="Glyph">An icon for the kind of thing it is (a file, a branch, an issue), shown before it; null for people.</param>
/// <param name="Detail">A quieter word after it ("folder · 6 files", "In Progress").</param>
/// <param name="Continue">No space after it when picked: the next step's suggestions follow (a repo, then its branches).</param>
public record MentionSuggestion(string Handle, string Label, bool IsType, string? Glyph = null, string? Detail = null, bool Continue = false);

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
/// <param name="Labels">Jira labels to set (a widget's bug report); none for drafts from the New issue box.</param>
/// <param name="Parent">The key of the issue it belongs to (Jira's parent); null for none.</param>
public record IssueDraft(
    string ProjectKey,
    string Type,
    TeamMember? Assignee,
    string Summary,
    string Description,
    string Note,
    string? DraftedBy,
    int? Points = null,
    int? Days = null,
    IReadOnlyList<string>? Labels = null,
    string? Parent = null,
    IReadOnlyList<(AssignmentField Field, string AccountId)>? Roles = null);

/// <summary>The AI's part of a draft: title, description, estimate (calendar days), and which model wrote it (null: no AI).</summary>
public record DraftedText(string Summary, string Description, int? Points, int? Days, string? By);

/// <summary>Turns a quick note into a Jira issue: AI writes the text, Crew decides type and assignee.</summary>
public class QuickIssueService(IJiraClient jira, IRelay relay, IModelHealth? health = null)
{
    /// <summary>Drafted titles stay short: a few words that name the work (the New issue box's Title holds no more).</summary>
    public const int SummaryMax = 20;

    /// <summary>The longest title Crew sends to Jira, from anywhere (the Local API's titles aren't drafted here).</summary>
    public const int CreateMax = 120;

    public static readonly JsonElement DraftSchema = JsonDocument.Parse("""
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["summary", "description", "points", "days"],
          "properties": {
            "summary": { "type": "string" },
            "description": { "type": "string" },
            "points": { "type": "integer", "enum": [1, 2, 3, 5, 8, 13, 21] },
            "days": { "type": "integer", "minimum": 1, "maximum": 30 }
          }
        }
        """).RootElement.Clone();

    /// <param name="Points">The AI's difficulty tier; used when the note has no @tier.</param>
    /// <param name="Days">The AI's working days to done; used when the note has no @days.</param>
    private record DraftText(string Summary, string Description, int? Points = null, int? Days = null);

    public async Task<(IssueDraft? Draft, string? Error)> DraftAsync(string input, CrewSettings s, CancellationToken ct)
    {
        var (cmd, error) = QuickIssueParser.Parse(input, s.Team);
        if (cmd is null) return (null, error);
        var project = s.ProjectKeys.FirstOrDefault();
        if (project is null) return (null, "No Jira project configured.");

        var t = await DraftTextAsync(cmd.Text, cmd.Type, s, ct);
        // The note's @tier and @days win; otherwise the AI's estimate.
        return (new IssueDraft(project, cmd.Type, cmd.Assignee, t.Summary, t.Description, cmd.Text, t.By, cmd.Points ?? t.Points, cmd.Days ?? t.Days), null);
    }

    /// <summary>
    /// What the AI writes for a note: the title, the description, and its estimate (a tier, and working days turned
    /// into calendar days from today). Without AI: the note's first sentence and the note, no estimate, By null.
    /// The New issue box sets everything else from the note's @tokens, which win over the estimate.
    /// </summary>
    public async Task<DraftedText> DraftTextAsync(string note, string type, CrewSettings s, CancellationToken ct)
    {
        using var aiLabel = Crew.Core.Ai.AiLog.As("New issue draft");
        var cmd = new QuickCommand(type.ToLowerInvariant(), null, note.Trim());
        var (ok, _) = await RelayTargets.AskFirstAsync<DraftText>(relay, Prompt(cmd), DraftSchema, s, TryParse, ct, health);
        if (ok is not { } a) return new DraftedText(Fallback(cmd.Text), cmd.Text, null, null, null);
        var points = a.Parsed.Points is { } p ? TaskPlan.RoundDown(p) : (int?)null;
        var days = a.Parsed.Days is { } w and > 0 ? CalendarDays(DateOnly.FromDateTime(DateTime.Today), Math.Min(w, 30)) : (int?)null;
        return new DraftedText(Clip(a.Parsed.Summary), a.Parsed.Description.Trim(), points, days, $"{a.Result.Provider}/{a.Result.Model}");
    }

    private record WatcherDraftText(string Summary, string Description, int? Points = null, int? Days = null,
        List<string>? Projects = null, List<string>? Bases = null);

    /// <summary>
    /// An @claude task's draft: like <see cref="DraftTextAsync"/>, plus the projects and base branches the AI picks,
    /// checked against settings. The title gets "@claude " and the description the watcher's lines. Error: why the
    /// picks can't be used (no AI answer, an unknown name); the text is still filled so the user can fix it by hand.
    /// </summary>
    public async Task<(DraftedText Text, ClaudePicks? Picks, string? Error)> WatcherDraftAsync(string note, string type, CrewSettings s, CancellationToken ct)
    {
        using var aiLabel = Crew.Core.Ai.AiLog.As("Jira watcher draft");
        var known = WatcherTask.Projects(s.ProjectPaths);
        if (known.Count == 0 || s.BaseBranches.Count == 0)
        {
            var (_, why) = WatcherTask.Check(null, null, known, s.BaseBranches);
            return (new DraftedText(WatcherTask.Title(Fallback(note)), note.Trim(), null, null, null), null, why);
        }
        var cmd = new QuickCommand(type.ToLowerInvariant(), null, note.Trim());
        var prompt = Prompt(cmd, WatcherTask.PromptPart(known, s.BaseBranches));
        var (ok, _) = await RelayTargets.AskFirstAsync<WatcherDraftText>(relay, prompt, WatcherTask.Schema, s, TryParseWatcher, ct, health);
        if (ok is not { } a)
            return (new DraftedText(WatcherTask.Title(Fallback(cmd.Text)), cmd.Text, null, null, null), null,
                "The AI didn't answer, so no projects or branches were picked. Try again, or add the projects: and bases: lines by hand.");
        var points = a.Parsed.Points is { } p ? TaskPlan.RoundDown(p) : (int?)null;
        var days = a.Parsed.Days is { } w and > 0 ? CalendarDays(DateOnly.FromDateTime(DateTime.Today), Math.Min(w, 30)) : (int?)null;
        var (picks, error) = WatcherTask.Check(a.Parsed.Projects, a.Parsed.Bases, known, s.BaseBranches);
        var description = a.Parsed.Description.Trim();
        if (picks is not null) description = WatcherTask.WithLines(description, picks);
        return (new DraftedText(WatcherTask.Title(Clip(a.Parsed.Summary)), description, points, days, $"{a.Result.Provider}/{a.Result.Model}"), picks, error);
    }

    private static bool TryParseWatcher(AskResult r, out WatcherDraftText? d)
    {
        d = null;
        try
        {
            if (r.Json is { } j) d = j.Deserialize<WatcherDraftText>(BriefService.Json);
            else if (!string.IsNullOrWhiteSpace(r.Answer)) d = JsonSerializer.Deserialize<WatcherDraftText>(RelayTargets.StripFence(r.Answer), BriefService.Json);
        }
        catch (JsonException) { return false; }
        return d is { Summary.Length: > 0, Description: not null };
    }

    /// <summary>Calendar days from today to the date <paramref name="workdays"/> working days ahead (Saturday and Sunday off).</summary>
    public static int CalendarDays(DateOnly today, int workdays)
    {
        var d = today;
        for (var left = workdays; left > 0;)
        {
            d = d.AddDays(1);
            if (d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) left--;
        }
        return d.DayNumber - today.DayNumber;
    }

    /// <param name="plan">Tier and due date, set right after the issue is created.</param>
    /// <param name="images">Uploaded after creation and shown at the end of the description.</param>
    /// <param name="team">The people an @name in the description mentions (Jira notifies them); none without it.</param>
    public async Task<CreatedIssue> CreateAsync(IssueDraft d, CancellationToken ct, TaskPlan? plan = null, IReadOnlyList<UploadFile>? images = null,
        IReadOnlyList<TeamMember>? team = null)
    {
        team ??= [];
        images ??= [];
        if (images.FirstOrDefault(i => i.Data.LongLength > CommentService.MaxImageBytes) is { } big)
            throw new JiraException(400, $"{big.FileName} is larger than {CommentService.MaxImageBytes / 1024 / 1024} MB.");
        if (string.IsNullOrWhiteSpace(d.Summary)) throw new JiraException(400, "The summary is empty.");
        var types = await jira.IssueTypesAsync(d.ProjectKey, ct);
        var type = types.FirstOrDefault(t => !t.Subtask && t.Name.Equals(d.Type, StringComparison.OrdinalIgnoreCase))
            ?? throw new JiraException(400, $"Project {d.ProjectKey} has no \"{d.Type}\" issue type. It has: {string.Join(", ", types.Where(t => !t.Subtask).Select(t => t.Name))}.");
        // The other people fields (QA, Dev, Lead…), as Jira takes each.
        var roles = d.Roles?.Where(r => r.Field.Id != AssignmentFields.Assignee && r.AccountId.Length > 0)
            .ToDictionary(r => r.Field.Id, r => AssignmentFields.Value(r.Field, r.AccountId));
        var issue = new NewIssue(d.ProjectKey, type.Id, Clip(d.Summary, CreateMax), d.Description, d.Assignee?.AccountId, d.Labels, d.Parent, CommentService.Mentions(team),
            roles is { Count: > 0 } ? roles : null);
        CreatedIssue created;
        try { created = await jira.CreateIssueAsync(issue, ct); }
        catch (JiraException ex) when (issue.Labels is { Count: > 0 } && ex.Status == 400 && ex.Message.Contains("labels", StringComparison.OrdinalIgnoreCase))
        {
            // The project's create screen has no Labels field: the issue matters more than its labels.
            created = await jira.CreateIssueAsync(issue with { Labels = null }, ct);
        }
        if (images.Count > 0)
        {
            try
            {
                var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                var named = images.Select((f, i) => f with { FileName = CommentService.UploadName(f.FileName, stamp, i) }).ToList();
                var uploaded = await jira.AddAttachmentsAsync(created.Key, named, ct);
                var names = uploaded.Count == named.Count ? uploaded.Select(a => a.FileName).ToList() : named.Select(f => f.FileName).ToList();
                await jira.SetWikiDescriptionAsync(created.Key, CommentService.WikiBody(d.Description, team, names), ct);
            }
            catch (JiraException ex) { throw new JiraException(ex.Status, $"Created {created.Key}, but couldn't add the images: {ex.Message}"); }
        }
        if (plan is null) return created;
        try { await TaskPlans.ApplyAsync(jira, created.Key, plan, ct); }
        catch (JiraException ex) { throw new JiraException(ex.Status, $"Created {created.Key}, but couldn't set the tier and date: {ex.Message}"); }
        return created;
    }

    /// <param name="extra">More instructions, added just before the note (an @claude task's projects and branches).</param>
    public static string Prompt(QuickCommand c, string? extra = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Turn this quick note from a team lead into a Jira {c.Type} for the person doing the work.");
        sb.AppendLine("Everyone on this team writes and reviews code with AI coding agents (Claude Code and the like), so the");
        sb.AppendLine("description is read by a developer and by their agent, and the work goes at that pace.");
        sb.AppendLine("Return JSON with:");
        sb.AppendLine($"- summary: a short title of 2 to 4 words, at most {SummaryMax} characters, that names the work (e.g. \"Fix Safari login\", \"Export grades CSV\"). No issue key, no person's name, no trailing period.");
        sb.AppendLine(c.Type == "bug"
            ? "- description: plain text (no markdown headings or bold; \"- \" bullets are fine) with Crew blocks. First the problem in one or two sentences: what goes wrong, where, for whom. Then a repro block with the steps, expected and actual lines, only with what the note gives (leave the block out when the note gives no steps). Then a checklist block titled \"Done when\" with 1 to 3 checkable items (the problem no longer happens; a test covers it when it's code)."
            : "- description: plain text (no markdown headings or bold; \"- \" bullets are fine) with Crew blocks. First the goal and why it matters, in one to three sentences. Then a scope block with an in: line for each concrete change the note implies (out: lines only when the note rules something out). Then a checklist block titled \"Done when\" with 2 to 4 checkable items that follow from the note.");
        sb.AppendLine("  Other blocks (steps, parts, callout, files, api, links) only when the note names that content.");
        sb.AppendLine("Never invent facts: no names, versions, numbers, screens, endpoints or steps the note doesn't give. Scope and Done when may only spell out what the note already means.");
        sb.AppendLine("Keep the author's facts and wording where it is clear. Fix spelling.");
        sb.AppendLine("Write about the work itself. Never mention the note, its author, or that information is missing, unclear or cut off.");
        sb.AppendLine("A very short note gets a short description: no padding, no speculation.");
        sb.AppendLine();
        sb.AppendLine(DescriptionBlocks.PromptGuide);
        sb.AppendLine();
        sb.AppendLine("- points: the difficulty tier, one of 1, 2, 3, 5, 8, 13, 21, judged for someone working with an agent: 1 a one-line or config change, 2 a small fix in one place, 3 a change across a few files with tests, 5 a feature touching several parts, 8 a large feature or a tricky migration, 13 and 21 only for work that should really be split.");
        sb.AppendLine("- days: working days until it can be done, with an agent doing most of the typing and the first review: most tier 1 to 3 work is 1 day, tier 5 is 2 to 3, tier 8 is about a week. Count waiting on others only when the note says so.");
        sb.AppendLine();
        if (extra is { Length: > 0 })
        {
            sb.AppendLine(extra);
            sb.AppendLine();
        }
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

    /// <summary>At most <paramref name="max"/> characters (a drafted title's 20 by default), cut at a word when one ends close enough.</summary>
    public static string Clip(string s, int max = SummaryMax)
    {
        s = s.Replace('\n', ' ').Trim().TrimEnd('.');
        if (s.Length <= max) return s;
        var cut = s.LastIndexOf(' ', max);
        return (cut >= max / 2 ? s[..cut] : s[..max]).TrimEnd(' ', ',', ';', ':', '-');
    }
}
