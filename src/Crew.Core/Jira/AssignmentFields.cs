using System.Text.Json;

namespace Crew.Core.Jira;

/// <summary>
/// A field that says who does a part of the work: Assignee, and the site's own people fields (QA, Dev, Lead,
/// Reviewer…). <paramref name="Many"/>: Jira keeps a list of people in it (only one is chosen in Crew).
/// </summary>
public record AssignmentField(string Id, string Name, bool Many);

/// <summary>
/// The assignment fields of a project's issue type (Jira's create screen) or of an issue (its edit screen): every
/// field holding a person or a list of people, Assignee first, the rest in Jira's order. Reporter and Creator say who
/// filed the issue, not who works on it, so they aren't among them. Nothing here is named: any site's fields count.
/// </summary>
public static class AssignmentFields
{
    public const string Assignee = "assignee";
    private static readonly HashSet<string> NotWork = new(StringComparer.OrdinalIgnoreCase) { "reporter", "creator" };

    /// <summary>
    /// From createmeta's "fields" (a list, each with a fieldId; "values" in some versions) or editmeta's "fields" (an
    /// object keyed by field id).
    /// </summary>
    public static IReadOnlyList<AssignmentField> Read(JsonElement root)
    {
        var found = new List<AssignmentField>();
        void Add(string id, JsonElement f)
        {
            if (NotWork.Contains(id) || !f.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.Object) return;
            var type = schema.TryGetProperty("type", out var t) ? t.GetString() : null;
            var items = schema.TryGetProperty("items", out var it) ? it.GetString() : null;
            var many = type == "array" && items == "user";
            if (type != "user" && !many) return;
            var name = f.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } s ? s : id;
            if (found.All(x => x.Id != id)) found.Add(new AssignmentField(id, name, many));
        }
        foreach (var key in new[] { "fields", "values" })
        {
            if (!root.TryGetProperty(key, out var fields)) continue;
            if (fields.ValueKind == JsonValueKind.Array)
            {
                foreach (var f in fields.EnumerateArray())
                    if (f.TryGetProperty("fieldId", out var id) && id.GetString() is { Length: > 0 } fid) Add(fid, f);
            }
            else if (fields.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in fields.EnumerateObject()) Add(p.Name, p.Value);
            }
        }
        return [.. found.Where(f => f.Id == Assignee), .. found.Where(f => f.Id != Assignee)];
    }

    /// <summary>The people in a field's value (one user, a list of them, or none).</summary>
    public static IReadOnlyList<JiraUser> People(JsonElement value)
    {
        static JiraUser? One(JsonElement u) =>
            u.ValueKind == JsonValueKind.Object && u.TryGetProperty("accountId", out var id) && id.GetString() is { Length: > 0 } a
                ? new JiraUser(a, u.TryGetProperty("displayName", out var n) ? n.GetString() ?? a : a) : null;
        if (value.ValueKind == JsonValueKind.Array) return value.EnumerateArray().Select(One).OfType<JiraUser>().ToList();
        return One(value) is { } one ? [one] : [];
    }

    /// <summary>Jira's error body ({"errorMessages":[...],"errors":{"field":"message"}}) in one line, else the status.</summary>
    public static string Errors(int status, string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var parts = new List<string>();
            if (doc.RootElement.TryGetProperty("errorMessages", out var em) && em.ValueKind == JsonValueKind.Array)
                parts.AddRange(em.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x != ""));
            if (doc.RootElement.TryGetProperty("errors", out var er) && er.ValueKind == JsonValueKind.Object)
                parts.AddRange(er.EnumerateObject().Select(p => p.Value.GetString() ?? p.Name));
            if (parts.Count > 0) return string.Join("; ", parts);
        }
        catch (JsonException) { }
        return $"Jira answered {status}.";
    }

    /// <summary>What Jira takes for the field: a person, a list of one, or nothing (cleared).</summary>
    public static object? Value(AssignmentField field, string? accountId) =>
        accountId is not { Length: > 0 } a ? (field.Many ? Array.Empty<object>() : null)
        : field.Many ? new object[] { new { accountId = a } } : new { accountId = a };
}
