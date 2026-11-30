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
