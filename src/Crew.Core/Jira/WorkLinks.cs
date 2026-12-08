using System.Text.Json;

namespace Crew.Core.Jira;

/// <summary>One of the Jira site's link types, with its words both ways ("blocks" / "is blocked by").</summary>
public record LinkType(string Id, string Name, string Inward, string Outward);

/// <summary>A way to link from this issue: a type and its direction (<see cref="Outward"/>: "this blocks that").</summary>
public record LinkRelation(LinkType Type, bool Outward)
{
    /// <summary>How it reads from this issue: "blocks", "is blocked by", "relates to".</summary>
    public string Label => Outward ? Type.Outward : Type.Inward;

    /// <summary>Its tag in a picker: the type's id and the direction.</summary>
    public string Tag => Type.Id + (Outward ? ":out" : ":in");
}

/// <summary>An issue linked to this one: Jira's link id (to unlink), how it's linked in this issue's words, and the other issue.</summary>
public record WorkLink(string Id, string Relation, string TypeId, string Key, string Summary, string? Status, string? StatusCategory, string? Type);

/// <summary>Jira's linked work items: reading them from an issue, the site's link types, and making a link.</summary>
public static class WorkLinks
{
    /// <summary>
    /// An issue's "issuelinks": each link names the other issue as its inward or outward issue. An outward issue is
    /// read with the type's outward words ("this blocks OTHER"), an inward one with its inward words.
    /// </summary>
    public static IReadOnlyList<WorkLink> Parse(JsonElement links)
    {
        if (links.ValueKind != JsonValueKind.Array) return [];
        var list = new List<WorkLink>();
        foreach (var l in links.EnumerateArray())
        {
            if (Str(l, "id") is not { } id || !l.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.Object) continue;
            var outward = l.TryGetProperty("outwardIssue", out var o) && o.ValueKind == JsonValueKind.Object;
            var other = outward ? o : l.TryGetProperty("inwardIssue", out var n) && n.ValueKind == JsonValueKind.Object ? n : default;
            if (other.ValueKind != JsonValueKind.Object || Str(other, "key") is not { } key) continue;
            var f = other.TryGetProperty("fields", out var ff) && ff.ValueKind == JsonValueKind.Object ? ff : default;
            var status = f.ValueKind == JsonValueKind.Object && f.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.Object ? st : default;
            list.Add(new WorkLink(
                id,
                (outward ? Str(type, "outward") : Str(type, "inward")) ?? Str(type, "name") ?? "linked",
                Str(type, "id") ?? "",
                key,
                f.ValueKind == JsonValueKind.Object ? Str(f, "summary") ?? "" : "",
                status.ValueKind == JsonValueKind.Object ? Str(status, "name") : null,
                status.ValueKind == JsonValueKind.Object && status.TryGetProperty("statusCategory", out var sc) && sc.ValueKind == JsonValueKind.Object ? Str(sc, "key") : null,
                f.ValueKind == JsonValueKind.Object && f.TryGetProperty("issuetype", out var it) && it.ValueKind == JsonValueKind.Object ? Str(it, "name") : null));
        }
        return list;
    }

    /// <summary>The site's link types, from GET /rest/api/2/issueLinkType.</summary>
    public static IReadOnlyList<LinkType> ParseTypes(JsonElement root)
    {
        if (!root.TryGetProperty("issueLinkTypes", out var types) || types.ValueKind != JsonValueKind.Array) return [];
        return types.EnumerateArray()
            .Select(t => Str(t, "id") is { } id && Str(t, "name") is { } name
                ? new LinkType(id, name, Str(t, "inward") ?? name, Str(t, "outward") ?? name) : null)
            .OfType<LinkType>().ToList();
    }

    /// <summary>
    /// Every way to link, as the picker lists them: each type outward then inward ("blocks", "is blocked by"), once
    /// when both read the same ("relates to"); the one used last (<paramref name="lastUsed"/>, a <see cref="LinkRelation.Tag"/>) first.
    /// </summary>
    public static IReadOnlyList<LinkRelation> Relations(IReadOnlyList<LinkType> types, string? lastUsed = null)
    {
        var all = new List<LinkRelation>();
        foreach (var t in types)
        {
            all.Add(new LinkRelation(t, true));
            if (!t.Inward.Equals(t.Outward, StringComparison.OrdinalIgnoreCase)) all.Add(new LinkRelation(t, false));
        }
        if (lastUsed is not null && all.FindIndex(r => r.Tag == lastUsed) is > 0 and var at)
        {
            var last = all[at];
            all.RemoveAt(at);
            all.Insert(0, last);
        }
        return all;
    }

    /// <summary>
    /// The body of POST /rest/api/2/issueLink for "<paramref name="thisKey"/> [relation] <paramref name="otherKey"/>".
    /// Which side Jira gives the outward words to isn't the same everywhere, so <paramref name="swap"/> turns the sides
    /// round (<see cref="ReadsAs"/> checks a link once it's made).
    /// </summary>
    public static string Body(LinkRelation r, string thisKey, string otherKey, bool swap = false)
    {
        var (inward, outward) = r.Outward ^ swap ? (thisKey, otherKey) : (otherKey, thisKey);
        return JsonSerializer.Serialize(new
        {
            type = new { id = r.Type.Id },
            inwardIssue = new { key = inward.ToUpperInvariant() },
            outwardIssue = new { key = outward.ToUpperInvariant() },
        });
    }

    /// <summary>
    /// The link to <paramref name="otherKey"/> made just now, as Jira reads it from this issue: <c>Right</c> when it reads
    /// as the relation asked for (always, for a type whose words are the same both ways). Null when it isn't there.
    /// </summary>
    public static (WorkLink Link, bool Right)? ReadsAs(IReadOnlyList<WorkLink> links, LinkRelation r, string otherKey, IReadOnlyCollection<string> before)
    {
        var made = links.FirstOrDefault(l => l.TypeId == r.Type.Id && l.Key.Equals(otherKey, StringComparison.OrdinalIgnoreCase) && !before.Contains(l.Id));
        if (made is null) return null;
        return (made, made.Relation.Equals(r.Label, StringComparison.OrdinalIgnoreCase) || r.Type.Inward.Equals(r.Type.Outward, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Links "<paramref name="thisKey"/> [relation] <paramref name="otherKey"/>" and reads the issue's links back (Jira
    /// answers a link with no body). When Jira reads the new link the other way round, it is removed and made with the
    /// sides turned. Returns the issue's links and the side order that worked, to use from then on.
    /// </summary>
    /// <param name="known">The issue's link ids before (empty for a new issue): the new link is the one not among them.</param>
    public static async Task<(IReadOnlyList<WorkLink> Links, bool Swap)> MakeAsync(IJiraClient jira, LinkRelation r, string thisKey, string otherKey,
        IReadOnlyCollection<string> known, bool swap, CancellationToken ct)
    {
        await jira.PostLinkAsync(Body(r, thisKey, otherKey, swap), ct);
        var after = await jira.WorkLinksAsync(thisKey, ct);
        if (ReadsAs(after, r, otherKey, known) is not { Right: false } wrong) return (after, swap);
        await jira.UnlinkAsync(wrong.Link.Id, ct);
        await jira.PostLinkAsync(Body(r, thisKey, otherKey, !swap), ct);
        return (await jira.WorkLinksAsync(thisKey, ct), !swap);
    }

    /// <summary>The links grouped by how they read, in the order each first appears.</summary>
    public static IReadOnlyList<(string Relation, IReadOnlyList<WorkLink> Links)> Groups(IReadOnlyList<WorkLink> links) =>
        links.GroupBy(l => l.Relation, StringComparer.OrdinalIgnoreCase).Select(g => (g.Key, (IReadOnlyList<WorkLink>)g.ToList())).ToList();

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number
            ? v.ToString() : null;
}
