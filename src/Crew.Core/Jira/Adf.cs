using System.Text.Json;

namespace Crew.Core.Jira;

/// <summary>Atlassian Document Format: just enough to write plain text and measure descriptions.</summary>
public static class Adf
{
    /// <summary>Blank lines separate paragraphs; single newlines become hard breaks.</summary>
    public static object FromPlainText(string text)
    {
        var paragraphs = text.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p =>
            {
                var content = new List<object>();
                var lines = p.Split('\n');
                for (var i = 0; i < lines.Length; i++)
                {
                    if (i > 0) content.Add(new { type = "hardBreak" });
                    if (lines[i].Length > 0) content.Add(new { type = "text", text = lines[i] });
                }
                return (object)new { type = "paragraph", content };
            })
            .ToList();
        return new { type = "doc", version = 1, content = paragraphs };
    }

    /// <summary>A person to turn "@word" into a real Jira mention.</summary>
    public record Mention(string AccountId, string DisplayName);

    /// <summary>
    /// Like <see cref="FromPlainText"/>, but each "@word" that <paramref name="resolve"/> maps to a person
    /// becomes an ADF mention node (Jira notifies them). Unresolved "@word"s stay plain text.
    /// </summary>
    public static object FromTextWithMentions(string text, Func<string, Mention?> resolve)
    {
        var paragraphs = text.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p =>
            {
                var content = new List<object>();
                var lines = p.Split('\n');
                for (var i = 0; i < lines.Length; i++)
                {
                    if (i > 0) content.Add(new { type = "hardBreak" });
                    AddLine(content, lines[i], resolve);
                }
                return (object)new { type = "paragraph", content };
            })
            .ToList();
        return new { type = "doc", version = 1, content = paragraphs };
    }

    private static void AddLine(List<object> content, string line, Func<string, Mention?> resolve)
    {
        var pending = new System.Text.StringBuilder();
        var i = 0;
        while (i < line.Length)
        {
            var atWordStart = line[i] == '@' && (i == 0 || !char.IsLetterOrDigit(line[i - 1]));
            if (atWordStart)
            {
                var j = i + 1;
                while (j < line.Length && (char.IsLetterOrDigit(line[j]) || line[j] is '.' or '_' or '-')) j++;
                var word = line[(i + 1)..j].TrimEnd('.', '-', '_');
                if (word.Length > 0 && resolve(word) is { } m)
                {
                    if (pending.Length > 0) { content.Add(new { type = "text", text = pending.ToString() }); pending.Clear(); }
                    content.Add(new { type = "mention", attrs = new { id = m.AccountId, text = "@" + m.DisplayName, accessLevel = "" } });
                    i += 1 + word.Length;
                    continue;
                }
            }
            pending.Append(line[i]);
            i++;
        }
        if (pending.Length > 0) content.Add(new { type = "text", text = pending.ToString() });
    }

    /// <summary>Readable plain text from an ADF document (paragraphs, lists, mentions, code). Strings pass through.</summary>
    public static string ToPlainText(JsonElement node)
    {
        var sb = new System.Text.StringBuilder();
        Walk(node, sb, 0);
        return System.Text.RegularExpressions.Regex.Replace(sb.ToString(), @"\n{3,}", "\n\n").Trim();
    }

    private static void Walk(JsonElement n, System.Text.StringBuilder sb, int listDepth)
    {
        switch (n.ValueKind)
        {
            case JsonValueKind.String: sb.Append(n.GetString()); return;
            case JsonValueKind.Array: foreach (var c in n.EnumerateArray()) Walk(c, sb, listDepth); return;
            case JsonValueKind.Object: break;
            default: return;
        }
        var type = n.TryGetProperty("type", out var t) ? t.GetString() : null;
        switch (type)
        {
            case "text": sb.Append(n.TryGetProperty("text", out var tx) ? tx.GetString() : ""); return;
            case "hardBreak": sb.Append('\n'); return;
            case "mention" or "emoji" or "status" or "date":
                if (n.TryGetProperty("attrs", out var at))
                    sb.Append(at.TryGetProperty("text", out var a1) ? a1.GetString() : at.TryGetProperty("shortName", out var a2) ? a2.GetString() : "");
                return;
            case "inlineCard" or "blockCard":
                if (n.TryGetProperty("attrs", out var ca) && ca.TryGetProperty("url", out var u)) sb.Append(u.GetString());
                return;
            case "listItem":
                sb.Append(new string(' ', Math.Max(0, listDepth - 1) * 2)).Append("- ");
                if (n.TryGetProperty("content", out var li)) Walk(li, sb, listDepth);
                return;
            case "bulletList" or "orderedList":
                if (n.TryGetProperty("content", out var items)) foreach (var item in items.EnumerateArray()) Walk(item, sb, listDepth + 1);
                return;
        }
        if (n.TryGetProperty("content", out var content)) Walk(content, sb, listDepth);
        if (type is "paragraph" or "heading" or "codeBlock" or "blockquote" or "rule" or "panel" or "tableRow") sb.Append('\n');
    }

    /// <summary>Account ids of the people @mentioned in an ADF document.</summary>
    public static IReadOnlyList<string> MentionIds(JsonElement node)
    {
        var ids = new List<string>();
        void Visit(JsonElement n)
        {
            if (n.ValueKind == JsonValueKind.Array) { foreach (var c in n.EnumerateArray()) Visit(c); return; }
            if (n.ValueKind != JsonValueKind.Object) return;
            if (n.TryGetProperty("type", out var t) && t.GetString() == "mention"
                && n.TryGetProperty("attrs", out var a) && a.TryGetProperty("id", out var id) && id.GetString() is { } s)
                ids.Add(s);
            if (n.TryGetProperty("content", out var content)) Visit(content);
        }
        Visit(node);
        return ids.Distinct().ToList();
    }

    /// <summary>Characters of text in an ADF node (0 for null/empty).</summary>
    public static int TextLength(JsonElement node)
    {
        switch (node.ValueKind)
        {
            case JsonValueKind.Object:
                var n = node.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()!.Trim().Length : 0;
                if (node.TryGetProperty("content", out var c)) n += TextLength(c);
                return n;
            case JsonValueKind.Array:
                return node.EnumerateArray().Sum(TextLength);
            case JsonValueKind.String:
                return node.GetString()!.Trim().Length;
            default:
                return 0;
        }
    }
}
