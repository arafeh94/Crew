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
