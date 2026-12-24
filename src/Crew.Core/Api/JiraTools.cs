using System.Text.Json;
using Crew.Core.Issues;
using Crew.Core.Jira;

namespace Crew.Core.Api;

/// <summary>
/// The Jira answers behind the agent tools (<see cref="CrewMcp"/>) that take more than one call or a reshaped answer:
/// the change history, the whole workflow, the editable fields with their types, a search that picks its fields and
/// pages, issue properties, and one change applied to many issues. Errors carry Jira's own text.
/// </summary>
public static class JiraTools
{
    /// <summary>The most issues one search page returns, and the most issues one bulk call changes.</summary>
    public const int PageMax = 100;

    /// <summary>The fields a search returns when none are named.</summary>
    public static readonly IReadOnlyList<string> SearchFields = ["summary", "status", "assignee", "issuetype"];

    // ------------------------------------------------------------------ change history

    /// <summary>
    /// The issue's history, oldest first: when, who, and each field's change (text and, where Jira keeps one apart,
    /// the id: an assignee's account id, a status id). Only <paramref name="fields"/> when given (e.g. status, assignee).
    /// </summary>
    public static async Task<object> ChangelogAsync(IJiraClient jira, string key, IReadOnlyCollection<string>? fields, CancellationToken ct)
    {
        bool Wanted(ChangeItem i) => fields is not { Count: > 0 } || fields.Any(f => f.Trim().Equals(i.Field, StringComparison.OrdinalIgnoreCase));
        return (await jira.ChangelogAsync(key, ct))
            .OrderBy(h => h.Created)
            .Select(h => new
            {
                at = h.Created,
                by = h.Author?.DisplayName,
                by_id = h.Author?.AccountId,
                changes = h.Items.Where(Wanted).Select(i => new
                {
                    field = i.Field,
                    from = i.FromText ?? i.From,
                    to = i.ToText ?? i.To,
                    from_id = i.From is not null && i.From != i.FromText ? i.From : null,
                    to_id = i.To is not null && i.To != i.ToText ? i.To : null,
                }).ToList(),
            })
            .Where(h => h.changes.Count > 0)
            .ToList();
    }

    // ------------------------------------------------------------------ workflow

    /// <summary>
    /// Every workflow the project's issue types use (or <paramref name="type"/>'s alone): its statuses and every move,
    /// from which statuses (a global move: from any), named as Jira shows them. Jira lets only its admins read this.
    /// </summary>
    public static async Task<object> WorkflowAsync(IJiraClient jira, string project, string? type, CancellationToken ct)
    {
        project = project.Trim().ToUpperInvariant();
        var (status, body) = await jira.RawAsync("GET", "/rest/api/3/project/" + Uri.EscapeDataString(project), null, ct);
        Ensure(status, body, "reading project " + project);
        string? projectId;
        using (var p = JsonDocument.Parse(body)) projectId = Str(p.RootElement, "id");
        if (projectId is null) throw new InvalidOperationException($"Jira gave no id for project {project}.");
        var types = (await jira.IssueTypesAsync(project, ct))
            .Where(t => string.IsNullOrWhiteSpace(type) || t.Name.Equals(type.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        if (types.Count == 0) throw new InvalidOperationException($"Project {project} has no issue type {type}.");

        var found = new List<(string Id, List<string> Types, ProjectWorkflow Workflow)>();
        foreach (var t in types)
        {
            (status, body) = await jira.RawAsync("POST", ProjectWorkflow.ForTypePath, ProjectWorkflow.ForTypeBody(projectId, t.Id), ct);
            Ensure(status, body, "reading the workflow (Jira lets only its admins read workflows)");
            using var doc = JsonDocument.Parse(body);
            if (ProjectWorkflow.FirstId(doc.RootElement) is not { } id) continue;
            if (found.FirstOrDefault(f => f.Id == id) is { Types: not null } seen) { seen.Types.Add(t.Name); continue; }
            if (ProjectWorkflow.Parse(doc.RootElement, projectId, id, DateTimeOffset.UtcNow) is { } w) found.Add((id, [t.Name], w));
        }
        IReadOnlyList<JiraStatus> shown = [];
        try { shown = await jira.StatusesAsync(project, ct); } catch (Exception ex) when (ex is not OperationCanceledException) { }
        return found.Select(f =>
        {
            var w = f.Workflow.Localized(shown).Workflow;
            return new
            {
                workflow_id = f.Id,
                issue_types = f.Types,
                statuses = w.Statuses.Select(s => new { name = s.Name, category = s.Category }).ToList(),
                moves = w.Moves.Where(m => m.Type != "INITIAL").Select(m => new
                {
                    name = m.Name,
                    from = m.Type == "GLOBAL" || m.From.Count == 0 ? ["any status"] : m.From,
                    to = m.To,
                }).ToList(),
                created_in = w.Moves.FirstOrDefault(m => m.Type == "INITIAL")?.To,
            };
        }).ToList();
    }

    // ------------------------------------------------------------------ editable fields

    /// <summary>
    /// The fields update_issue may set on the issue: by field id, its name, type, the values it allows (at most 30
    /// named) and the shape update_issue takes for it (e.g. a list of people: [{"accountId": "…"}]).
    /// </summary>
    public static async Task<object> EditableFieldsAsync(IJiraClient jira, string key, CancellationToken ct)
    {
        var (status, body) = await jira.RawAsync("GET", $"/rest/api/3/issue/{Uri.EscapeDataString(key)}/editmeta", null, ct);
        Ensure(status, body, "reading the editable fields of " + key);
        using var doc = JsonDocument.Parse(body);
        var result = new Dictionary<string, object>();
        if (!doc.RootElement.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Object) return result;
        foreach (var f in fields.EnumerateObject())
        {
            var schema = f.Value.TryGetProperty("schema", out var s) ? s : default;
            var kind = Str(schema, "type") ?? "any";
            var items = Str(schema, "items");
            List<string>? allowed = null;
            var more = 0;
            if (f.Value.TryGetProperty("allowedValues", out var av) && av.ValueKind == JsonValueKind.Array)
            {
                var names = av.EnumerateArray().Select(v => Str(v, "name") ?? Str(v, "value") ?? Str(v, "key") ?? Str(v, "id")).OfType<string>().ToList();
                allowed = names.Take(30).ToList();
                more = names.Count - allowed.Count;
            }
            result[f.Name] = new
            {
                name = Str(f.Value, "name") ?? f.Name,
                type = items is null ? kind : $"array of {items}",
                custom = Str(schema, "custom")?.Split(':').LastOrDefault(),
                allowed,
                allowed_more = more > 0 ? more : (int?)null,
                set_as = SetAs(kind, items, allowed?.FirstOrDefault()),
            };
        }
        return result;
    }

    /// <summary>An example of the value update_issue takes for a field of this type.</summary>
    internal static object? SetAs(string kind, string? items, string? sample)
    {
        object? One(string type) => type switch
        {
            "user" => new { accountId = "<account id, see team>" },
            "option" => new { value = sample ?? "<option>" },
            "priority" or "issuetype" or "version" or "component" or "resolution" or "status" => new { name = sample ?? "<name>" },
            "issuelink" or "issuelinks" => null,
            "number" => 1,
            "date" => "2026-12-31",
            "datetime" => "2026-12-31T17:00:00.000+0000",
            "string" => sample ?? "<text>",
            "project" => new { key = "<project key>" },
            _ => null,
        };
        return kind == "array" ? (items is null ? null : One(items) is { } one ? new[] { one } : null) : One(kind);
    }

    // ------------------------------------------------------------------ search

    /// <summary>
    /// One page of a JQL search with the named fields only (default: summary, status, assignee, type), each value
    /// made short (a person: name and account id; a status, type, priority: its name; a description: plain text), and
    /// the token for the next page. <paramref name="countOnly"/>: only how many issues match.
    /// </summary>
    public static async Task<object> SearchAsync(IJiraClient jira, string jql, IReadOnlyList<string>? fields, int max, string? pageToken, bool countOnly, CancellationToken ct)
    {
        if (countOnly) return new { count = await CountAsync(jira, jql, ct) };
        var wanted = fields is { Count: > 0 } ? fields.Select(f => f.Trim()).Where(f => f.Length > 0).Distinct().ToList() : [.. SearchFields];
        var path = $"/rest/api/3/search/jql?jql={Uri.EscapeDataString(jql)}&fields={Uri.EscapeDataString(string.Join(",", wanted))}&maxResults={Math.Clamp(max, 1, PageMax)}"
            + (string.IsNullOrWhiteSpace(pageToken) ? "" : "&nextPageToken=" + Uri.EscapeDataString(pageToken.Trim()));
        var (status, body) = await jira.RawAsync("GET", path, null, ct);
        Ensure(status, body, "searching");
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var issues = new List<Dictionary<string, object?>>();
        if (root.TryGetProperty("issues", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var i in list.EnumerateArray())
            {
                var row = new Dictionary<string, object?> { ["key"] = Str(i, "key") };
                if (i.TryGetProperty("fields", out var f) && f.ValueKind == JsonValueKind.Object)
                    foreach (var name in wanted)
                        if (f.TryGetProperty(name, out var v)) row[name] = Short(v);
                issues.Add(row);
            }
        var last = !root.TryGetProperty("isLast", out var il) || il.ValueKind != JsonValueKind.False;
        var next = last ? null : Str(root, "nextPageToken");
        return new { issues, next_page_token = next, is_last = next is null };
    }

    /// <summary>How many issues match: Jira's count, else the keys paged through (5000 a page).</summary>
    private static async Task<long> CountAsync(IJiraClient jira, string jql, CancellationToken ct)
    {
        var (status, body) = await jira.RawAsync("POST", "/rest/api/3/search/approximate-count", JsonSerializer.Serialize(new { jql }), ct);
        if (status == 200)
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("count", out var c) && c.TryGetInt64(out var n)) return n;
        }
        long total = 0;
        string? token = null;
        for (var page = 0; page < 100; page++)
        {
            var path = $"/rest/api/3/search/jql?jql={Uri.EscapeDataString(jql)}&fields=key&maxResults=5000" + (token is null ? "" : "&nextPageToken=" + Uri.EscapeDataString(token));
            (status, body) = await jira.RawAsync("GET", path, null, ct);
            Ensure(status, body, "counting");
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("issues", out var list) && list.ValueKind == JsonValueKind.Array) total += list.GetArrayLength();
            token = doc.RootElement.TryGetProperty("isLast", out var il) && il.ValueKind == JsonValueKind.False ? Str(doc.RootElement, "nextPageToken") : null;
            if (token is null) break;
        }
        return total;
    }

    /// <summary>A field's value made short for an agent: a person's name and id, an object's name, a document's text.</summary>
    internal static object? Short(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => v.GetString(),
        JsonValueKind.Array => v.EnumerateArray().Select(Short).ToList(),
        JsonValueKind.Object when Str(v, "type") == "doc" => Cut(Adf.ToPlainText(v), 4000),
        JsonValueKind.Object when Str(v, "accountId") is { } id => new { name = Str(v, "displayName"), accountId = id },
        JsonValueKind.Object when Str(v, "key") is { } key => v.TryGetProperty("fields", out var pf) && Str(pf, "summary") is { } summary ? $"{key} {summary}" : key,
        JsonValueKind.Object when Str(v, "name") is { } name => name,
        JsonValueKind.Object when Str(v, "value") is { } value => value,
        _ => v.Clone(),
    };

    // ------------------------------------------------------------------ issue properties

    /// <summary>
    /// The issue's properties (values apps and automations keep on it, such as statusBeforePause), by name; "*" reads
    /// every one. A name the issue doesn't have comes back null.
    /// </summary>
    public static async Task<Dictionary<string, object?>> PropertiesAsync(IJiraClient jira, string key, IReadOnlyList<string> names, CancellationToken ct)
    {
        var path = $"/rest/api/3/issue/{Uri.EscapeDataString(key)}/properties";
        var wanted = names.Select(n => n.Trim()).Where(n => n.Length > 0).Distinct().ToList();
        if (wanted.Contains("*"))
        {
            var (s, b) = await jira.RawAsync("GET", path, null, ct);
            Ensure(s, b, "listing the properties of " + key);
            using var doc = JsonDocument.Parse(b);
            wanted = doc.RootElement.TryGetProperty("keys", out var keys) && keys.ValueKind == JsonValueKind.Array
                ? keys.EnumerateArray().Select(k => Str(k, "key")).OfType<string>().ToList() : [];
        }
        var result = new Dictionary<string, object?>();
        foreach (var name in wanted)
        {
            var (s, b) = await jira.RawAsync("GET", path + "/" + Uri.EscapeDataString(name), null, ct);
            if (s == 404) { result[name] = null; continue; }
            Ensure(s, b, $"reading property {name} of {key}");
            using var doc = JsonDocument.Parse(b);
            result[name] = doc.RootElement.TryGetProperty("value", out var v) ? v.Clone() : null;
        }
        return result;
    }

    // ------------------------------------------------------------------ many issues

    /// <summary>
    /// <paramref name="key"/> and/or <paramref name="keys"/>, upper-cased, each once. One issue: its own answer, and an
    /// error stops the call. More (at most <see cref="PageMax"/>): run one after another, each with its own result or
    /// error, so one refusal doesn't stop the rest.
    /// </summary>
    public static async Task<object> EachAsync(string? key, IReadOnlyList<string>? keys, Func<string, Task<object>> run)
    {
        var all = (keys ?? []).Prepend(key).Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k!.Trim().ToUpperInvariant())
            .Distinct().ToList();
        if (all.Count == 0) throw new ArgumentException("Give key, or keys for many issues.");
        if (all.Count > PageMax) throw new ArgumentException($"At most {PageMax} issues a call; {all.Count} given.");
        if (all.Count == 1) return await run(all[0]);
        var results = new List<object>();
        var failed = 0;
        foreach (var k in all)
        {
            try { results.Add(new { key = k, ok = true, result = await run(k) }); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                results.Add(new { key = k, ok = false, error = ex.Message });
            }
        }
        return new { done = all.Count - failed, failed, results };
    }

    /// <summary>The most files one attach_files call takes.</summary>
    public const int AttachMax = 20;

    /// <summary>
    /// Files on this PC attached to an issue; with <paramref name="comment"/>, in a comment that shows them. Every file is
    /// checked before any is sent, so a wrong path attaches nothing. A .env file is refused: its values are secrets.
    /// </summary>
    public static async Task<object> AttachAsync(IJiraClient jira, IReadOnlyList<Settings.TeamMember> team, string key, IReadOnlyList<string> files,
        string? comment, CancellationToken ct)
    {
        var paths = files.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim().Trim('"')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (paths.Count == 0) throw new ArgumentException("Give files: the full path of each one.");
        if (paths.Count > AttachMax) throw new ArgumentException($"At most {AttachMax} files a call; {paths.Count} given.");
        foreach (var p in paths)
        {
            var name = Path.GetFileName(p);
            if (!Path.IsPathFullyQualified(p)) throw new ArgumentException($"{p} isn't a full path.");
            if (!File.Exists(p)) throw new ArgumentException($"There's no file {p}.");
            if (name.StartsWith(".env", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException($"{name} holds secrets: it isn't attached.");
            if (new FileInfo(p).Length > Issues.CommentService.MaxImageBytes)
                throw new ArgumentException($"{name} is larger than {Issues.CommentService.MaxImageBytes / 1024 / 1024} MB.");
        }
        var upload = new List<UploadFile>();
        foreach (var p in paths)
            upload.Add(new UploadFile(Path.GetFileName(p), await File.ReadAllBytesAsync(p, ct), Widgets.FolderServe.ContentType(p).Split(';')[0]));
        if (!string.IsNullOrWhiteSpace(comment))
        {
            var posted = await new Issues.CommentService(jira).PostAsync(key, comment, team, ct, upload);
            return new { key, attached = upload.Select(f => f.FileName), comment = posted.Url };
        }
        return new { key, attached = (await jira.AddAttachmentsAsync(key, upload, ct)).Select(a => a.FileName) };
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Throws with Jira's own words when the answer isn't a success.</summary>
    internal static void Ensure(int status, string body, string doing)
    {
        if (status is >= 200 and < 300) return;
        throw new InvalidOperationException($"Jira answered {status} {doing}: {JiraError(body)}");
    }

    /// <summary>Jira's error text: its errorMessages and per-field errors, else the body cut short.</summary>
    internal static string JiraError(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var parts = new List<string>();
            if (doc.RootElement.TryGetProperty("errorMessages", out var m) && m.ValueKind == JsonValueKind.Array)
                parts.AddRange(m.EnumerateArray().Select(x => x.GetString()).OfType<string>());
            if (doc.RootElement.TryGetProperty("errors", out var e) && e.ValueKind == JsonValueKind.Object)
                parts.AddRange(e.EnumerateObject().Select(p => $"{p.Name}: {p.Value}"));
            if (parts.Count > 0) return string.Join("; ", parts);
        }
        catch (JsonException) { }
        return Cut(body, 1500);
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null }
            : null;
}
