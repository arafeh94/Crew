using System.Text.Json;
using Crew.Core.Issues;
using Crew.Core.Jira;

namespace Crew.Core.Widgets;

/// <summary>
/// What a widget sends with <c>crew.reportBug</c>: a bug for the New issue panel, used as written (no AI draft).
/// {project, summary, description, labels?, files?}; files are [{name, type, data}] with base64 data.
/// </summary>
public static class WidgetBugReport
{
    /// <summary>The longest label Jira takes.</summary>
    public const int LabelMax = 255;

    /// <param name="projects">Crew's Jira projects (Settings): the report's project must be one of them.</param>
    public static (IssueDraft Draft, IReadOnlyList<UploadFile> Files) Read(JsonElement report, IReadOnlyList<string> projects)
    {
        if (report.ValueKind != JsonValueKind.Object) throw new ArgumentException("reportBug takes {project, summary, description, labels?, files?}");
        var given = Str(report, "project")?.Trim() ?? "";
        var list = string.Join(", ", projects);
        if (given.Length == 0) throw new ArgumentException($"reportBug needs a project: one of {list} (crew.jiraProjects())");
        var project = projects.FirstOrDefault(p => p.Equals(given, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"{given} isn't one of Crew's Jira projects: {list} (crew.jiraProjects())");
        var summary = Str(report, "summary") ?? "";
        if (string.IsNullOrWhiteSpace(summary)) throw new ArgumentException("reportBug needs a summary");
        var description = (Str(report, "description") ?? "").Replace("\r\n", "\n").Trim();

        var labels = new List<string>();
        if (report.TryGetProperty("labels", out var ls) && ls.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            if (ls.ValueKind != JsonValueKind.Array) throw new ArgumentException("labels is an array of strings");
            foreach (var l in ls.EnumerateArray())
            {
                if (l.ValueKind != JsonValueKind.String) throw new ArgumentException("labels is an array of strings");
                var label = l.GetString()!.Trim();
                if (label.Length == 0) continue;
                if (label.Any(char.IsWhiteSpace)) throw new ArgumentException($"label \"{label}\" has a space: Jira labels can't");
                if (label.Length > LabelMax) throw new ArgumentException($"label \"{label[..20]}…\" is longer than {LabelMax} characters");
                if (!labels.Contains(label, StringComparer.Ordinal)) labels.Add(label);
            }
        }

        var files = WidgetComment.Read(report).Files;
        if (files.FirstOrDefault(f => f.Data.LongLength > CommentService.MaxImageBytes) is { } big)
            throw new ArgumentException($"{big.FileName} is larger than {CommentService.MaxImageBytes / 1024 / 1024} MB");

        var draft = new IssueDraft(project, "bug", null, QuickIssueService.Clip(summary, QuickIssueService.CreateMax), description, description, null,
            Labels: labels.Count > 0 ? labels : null);
        return (draft, files);
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
