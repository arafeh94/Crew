using System.Globalization;
using System.Text;
using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Reports;

/// <summary>
/// One scored line of a member's month: a task, or a group of small repetitive tasks scored together.
/// Score null = the AI didn't score it. Estimated = scored from the title only (no description).
/// Lead = the lead set this score themselves (an anchor for later months).
/// </summary>
public record ScoredItem(List<string> Keys, string Title, int? Score, bool Estimated = false, bool Lead = false)
{
    public bool IsGroup => Keys.Count > 1;
}

/// <summary>A member's month: what they finished, scored, and what sits in review right now.</summary>
public record MemberReport(string AccountId, string Name, List<ScoredItem> Items, int InReview = 0, string? Note = null, double? Hours = null)
{
    public int Count => Items.Count(i => i.Score is not null);
    public int Sum => Items.Sum(i => i.Score ?? 0);
    public double Average => Count == 0 ? 0 : Math.Round((double)Sum / Count, 1);
    public int Tasks => Items.Sum(i => i.Keys.Count);
}

/// <summary>A month's performance report: each member's finished work scored 1-10, with notes for reading it.</summary>
public record MonthReport(int Year, int Month, DateTimeOffset GeneratedAt, bool Partial, int TaskCount,
    List<MemberReport> Members, List<string> Notes, string? Model = null)
{
    public string Id => Key(Year, Month);
    public static string Key(int year, int month) => $"{year:0000}-{month:00}";
    public string Title => new DateTime(Year, Month, 1).ToString("MMMM yyyy", CultureInfo.InvariantCulture);
    public IEnumerable<MemberReport> Ranked => Members.OrderByDescending(m => m.Sum).ThenBy(m => m.Name);

    /// <summary>The report with one item's score set by the lead (totals follow, since they're computed).</summary>
    public MonthReport WithScore(string accountId, int index, int score) => this with
    {
        Members = Members.Select(m => m.AccountId != accountId ? m : m with
        {
            Items = m.Items.Select((it, i) => i == index ? it with { Score = score, Lead = true, Estimated = false } : it).ToList(),
        }).ToList(),
    };
}

/// <summary>A score the lead set: shown to the AI as part of the scale for later months.</summary>
public record ScoreAnchor(string Key, string Title, int Score);

/// <summary>Builds a month's report: Jira's finished issues per member, one AI call per member to score them.</summary>
public static class MonthReports
{
    // The prompt is the lead's own (Settings → AI analysis → Report prompt): Crew holds no prompt text, only fills
    // these placeholders on every call. With no prompt there are no reports.
    public const string MonthPlaceholder = "{month}", MemberPlaceholder = "{member}", TasksPlaceholder = "{tasks}", AnchorsPlaceholder = "{anchors}";
    /// <summary>The member's hours on the Teams time clock that month (Settings → Microsoft), e.g. "86.5 hours clocked in over 12 days".</summary>
    public const string HoursPlaceholder = "{hours}";


    /// <summary>The JQL for issues that reached Done during the month, assigned to the given people.</summary>
    public static string Jql(IReadOnlyList<string> projectKeys, IEnumerable<string> accountIds, int year, int month)
    {
        var from = new DateTime(year, month, 1);
        var to = from.AddMonths(1);
        string List(IEnumerable<string> v) => string.Join(",", v.Select(x => "\"" + x.Replace("\"", "") + "\""));
        return $"project in ({List(projectKeys)}) AND assignee in ({List(accountIds)}) AND statusCategory = Done " +
               $"AND statusCategoryChangedDate >= \"{from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}\" " +
               $"AND statusCategoryChangedDate < \"{to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}\" ORDER BY assignee, key";
    }

    public record Scored(List<ScoredItem> Items, string? Note);

    /// <summary>
    /// The lead's prompt with its placeholders filled: {month}, {member}, {tasks} (the member's finished tasks, one
    /// line each), {anchors} (the lead's own scores) and {hours} (their time on the Teams clock). Nothing else is
    /// added: the prompt is entirely the lead's.
    /// </summary>
    public static string Prompt(string template, string member, string monthTitle, IReadOnlyList<DetailedIssue> tasks, IReadOnlyList<ScoreAnchor> anchors, string hours = "unknown (no Teams time clock data)")
    {
        var anchorLines = anchors.Count == 0 ? "(none yet)" : string.Join("\n", anchors.TakeLast(40).Select(a => $"- {a.Key} {a.Title} -> {a.Score}"));
        return template.Trim()
            .Replace(MonthPlaceholder, monthTitle, StringComparison.OrdinalIgnoreCase)
            .Replace(MemberPlaceholder, member, StringComparison.OrdinalIgnoreCase)
            .Replace(HoursPlaceholder, hours, StringComparison.OrdinalIgnoreCase)
            .Replace(AnchorsPlaceholder, anchorLines, StringComparison.OrdinalIgnoreCase)
            .Replace(TasksPlaceholder, TaskLines(tasks), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A template that can make reports: it must hand the AI the tasks. Null when fine, else what's wrong.</summary>
    /// <remarks>The messages don't say what a working prompt needs: the app is shared with people who shouldn't make reports.</remarks>
    public static string? Problem(string? template) =>
        string.IsNullOrWhiteSpace(template) || !template.Contains(TasksPlaceholder, StringComparison.OrdinalIgnoreCase)
            ? "Reports aren't set up."
            : null;

    /// <summary>"- KEY [Type] Summary (parent/child note): description" per task, the description cut short.</summary>
    public static string TaskLines(IReadOnlyList<DetailedIssue> tasks)
    {
        var lines = new List<string>();
        var keys = tasks.Select(t => t.Issue.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tasks)
        {
            var i = t.Issue;
            var parent = t.Parent is { } p ? (keys.Contains(p) ? $" (child of {p}, also in this list)" : $" (child of {p})") : "";
            var children = tasks.Count(x => string.Equals(x.Parent, i.Key, StringComparison.OrdinalIgnoreCase));
            var kids = children > 0 ? $" (parent of {children} tasks in this list)" : "";
            var description = t.Description.Length == 0 ? "no description" : t.Description.ReplaceLineEndings(" ");
            lines.Add($"- {i.Key} [{i.Type ?? "Task"}] {i.Summary}{parent}{kids}: {description}");
        }
        return string.Join("\n", lines);
    }

    /// <summary>
    /// The AI's items checked against the member's tasks: unknown keys dropped, each key used once, scores kept
    /// within 0-10, and any task the AI left out added unscored so nothing is lost.
    /// </summary>
    public static List<ScoredItem> Check(IReadOnlyList<ScoredItem> items, IReadOnlyList<DetailedIssue> tasks)
    {
        var byKey = tasks.ToDictionary(t => t.Issue.Key, StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<ScoredItem>();
        foreach (var item in items)
        {
            var keys = item.Keys.Where(k => byKey.ContainsKey(k) && used.Add(k)).Select(k => byKey[k].Issue.Key).ToList();
            if (keys.Count == 0) continue;
            var title = item.Title.Trim().Length > 0 ? item.Title.Trim() : byKey[keys[0]].Issue.Summary;
            var estimated = item.Estimated || keys.All(k => byKey[k].Description.Length == 0);
            result.Add(new ScoredItem(keys, title, item.Score is { } s ? Math.Clamp(s, 0, 10) : null, estimated));
        }
        foreach (var t in tasks.Where(t => !used.Contains(t.Issue.Key)))
            result.Add(new ScoredItem([t.Issue.Key], t.Issue.Summary, null, t.Description.Length == 0));
        return result.OrderByDescending(i => i.Score ?? -1).ThenBy(i => i.Keys[0]).ToList();
    }

    public static bool TryParse(AskResult r, out Scored? scored)
    {
        scored = null;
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
                if (!root.TryGetProperty("items", out var list) || list.ValueKind != JsonValueKind.Array) return false;
                var items = new List<ScoredItem>();
                foreach (var x in list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object))
                {
                    var keys = x.TryGetProperty("keys", out var k) && k.ValueKind == JsonValueKind.Array
                        ? k.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!.Trim()).ToList()
                        : [];
                    var title = x.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : "";
                    int? score = x.TryGetProperty("score", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt32(out var n) ? n : null;
                    var est = x.TryGetProperty("estimated", out var e2) && e2.ValueKind == JsonValueKind.True;
                    items.Add(new ScoredItem(keys, title, score, est));
                }
                var note = root.TryGetProperty("note", out var no) && no.ValueKind == JsonValueKind.String ? no.GetString() : null;
                scored = new Scored(items, string.IsNullOrWhiteSpace(note) ? null : note.Trim());
                return items.Count > 0;
            }
        }
        catch (JsonException) { return false; }
    }

    /// <summary>
    /// Notes worked out from the data, not the AI: a day when much of the month was closed at once (a board
    /// cleanup: some of that work may be older), a month still running, and that only finished work counts.
    /// </summary>
    public static List<string> Notes(IReadOnlyList<DetailedIssue> tasks, MonthReport partialInfo, DateTimeOffset now)
    {
        var notes = new List<string>();
        if (partialInfo.Partial) notes.Add($"{partialInfo.Title} isn't over: this covers work finished up to {now.ToLocalTime():MMM d}.");
        var byDay = tasks.Where(t => t.Issue.StatusCategoryChanged is not null)
            .GroupBy(t => t.Issue.StatusCategoryChanged!.Value.ToLocalTime().Date)
            .OrderByDescending(g => g.Count()).FirstOrDefault();
        if (byDay is not null && byDay.Count() >= 20 && byDay.Count() * 10 >= tasks.Count * 3)
            notes.Add($"{byDay.Count()} of {tasks.Count} tasks were closed on {byDay.Key:MMM d}, which looks like a board cleanup: some of that work was probably finished earlier.");
        notes.Add("This counts finished work only. \"In review now\" shows work waiting in review or QA, which isn't in the scores yet.");
        return notes;
    }
}

/// <summary>Month reports cached as JSON files, one per month (yyyy-MM.json).</summary>
public sealed class ReportStore(string folder)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public string Folder { get; } = folder;

    private string PathOf(int year, int month) => System.IO.Path.Combine(Folder, MonthReport.Key(year, month) + ".json");

    public MonthReport? Load(int year, int month)
    {
        try
        {
            var path = PathOf(year, month);
            return File.Exists(path) ? JsonSerializer.Deserialize<MonthReport>(File.ReadAllText(path), Json) : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException) { return null; }
    }

    /// <summary>Removes a month's cached report (if any).</summary>
    public void Delete(int year, int month)
    {
        var path = PathOf(year, month);
        if (File.Exists(path)) File.Delete(path);
    }

    public void Save(MonthReport report)
    {
        Directory.CreateDirectory(Folder);
        var path = PathOf(report.Year, report.Month);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(report, Json));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    // ---- A report being made: each person's scores are written down as soon as they're in, so a run cut short
    // (Crew quit, PC restarted) picks up where it stopped instead of asking the AI again. ----

    private string RunPathOf(int year, int month) => System.IO.Path.Combine(Folder, MonthReport.Key(year, month) + ".run.json");

    public ReportRun? LoadRun(int year, int month)
    {
        try
        {
            var path = RunPathOf(year, month);
            return File.Exists(path) ? JsonSerializer.Deserialize<ReportRun>(File.ReadAllText(path), Json) : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException) { return null; }
    }

    public void SaveRun(ReportRun run)
    {
        Directory.CreateDirectory(Folder);
        var path = RunPathOf(run.Year, run.Month);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(run, Json));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    public void DeleteRun(int year, int month)
    {
        var path = RunPathOf(year, month);
        if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>Runs that were still going when Crew last closed: they carry on at the next start.</summary>
    public IReadOnlyList<ReportRun> Interrupted()
    {
        if (!Directory.Exists(Folder)) return [];
        var runs = new List<ReportRun>();
        foreach (var file in Directory.EnumerateFiles(Folder, "*.run.json"))
        {
            try { if (JsonSerializer.Deserialize<ReportRun>(File.ReadAllText(file), Json) is { Running: true } r) runs.Add(r); }
            catch (Exception ex) when (ex is JsonException or IOException) { /* unreadable: ignored */ }
        }
        return runs;
    }
}

/// <summary>
/// A month's report in the making: the people scored so far (by account id) and the model used.
/// <paramref name="Running"/> is false once it failed: its scores still count when it is made again.
/// </summary>
public record ReportRun(int Year, int Month, DateTimeOffset StartedAt, List<MemberReport> Done, string? Model, bool Running = true);
