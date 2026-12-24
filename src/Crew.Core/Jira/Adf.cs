using System.Text.Json;

namespace Crew.Core.Jira;

/// <summary>Atlassian Document Format: just enough to write plain text and measure descriptions.</summary>
public static class Adf
{
    /// <summary>Blank lines separate paragraphs; single newlines become hard breaks.</summary>
    public static object FromPlainText(string text)
    {
        var paragraphs = text.Replace("\r\n", "\n").Replace('\r', '\n').Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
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
        var paragraphs = text.Replace("\r\n", "\n").Replace('\r', '\n').Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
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
            case "media":
                sb.Append(ImageToken(Alt(n)));
                return;
            case "mediaGroup":
                // Files shown as cards (pdf, zip ...), not pictures.
                if (n.TryGetProperty("content", out var files) && files.ValueKind == JsonValueKind.Array)
                    foreach (var f in files.EnumerateArray()) sb.Append(FileToken(Alt(f))).Append('\n');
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

    /// <summary>
    /// The ADF document as Crew's <see cref="Markup"/> text, so Crew shows (and edits) Jira's formatting: headings,
    /// lists, task lists, quotes, rules, tables, panels, expands, code blocks, the inline marks (bold, italic, strike,
    /// underline, code, links), dates, image and file tokens, blank lines between blocks.
    /// </summary>
    public static string ToMarkup(JsonElement node)
    {
        var sb = new System.Text.StringBuilder();
        MarkupBlocks(node, sb, 0);
        return System.Text.RegularExpressions.Regex.Replace(sb.ToString(), @"\n{3,}", "\n\n").Trim();
    }

    private static void MarkupBlocks(JsonElement n, System.Text.StringBuilder sb, int depth)
    {
        if (n.ValueKind == JsonValueKind.Array) { foreach (var c in n.EnumerateArray()) MarkupBlocks(c, sb, depth); return; }
        if (n.ValueKind == JsonValueKind.String) { sb.Append(n.GetString()); return; }
        if (n.ValueKind != JsonValueKind.Object) return;
        var type = n.TryGetProperty("type", out var t) ? t.GetString() : null;
        var content = n.TryGetProperty("content", out var c0) ? c0 : default;
        switch (type)
        {
            case "paragraph":
                if (content.ValueKind == JsonValueKind.Array) MarkupInline(content, sb);
                sb.Append("\n\n");
                return;
            case "heading":
                var level = n.TryGetProperty("attrs", out var ha) && ha.TryGetProperty("level", out var hl) && hl.TryGetInt32(out var lv) ? Math.Clamp(lv, 1, 6) : 2;
                sb.Append('#', level).Append(' ');
                if (content.ValueKind == JsonValueKind.Array) MarkupInline(content, sb);
                sb.Append("\n\n");
                return;
            case "blockquote":
                foreach (var line in Inner(content).Split('\n')) sb.Append("> ").Append(line).Append('\n');
                sb.Append('\n');
                return;
            case "panel":
                var panelType = n.TryGetProperty("attrs", out var pa) && pa.TryGetProperty("panelType", out var ptype) && ptype.ValueKind == JsonValueKind.String ? ptype.GetString() : "info";
                sb.Append(":::panel ").Append(panelType).Append('\n').Append(Inner(content)).Append("\n:::\n\n");
                return;
            case "expand" or "nestedExpand":
                var title = n.TryGetProperty("attrs", out var ea) && ea.TryGetProperty("title", out var et) && et.ValueKind == JsonValueKind.String ? et.GetString() : "";
                sb.Append(":::expand ").Append(title).Append('\n').Append(Inner(content)).Append("\n:::\n\n");
                return;
            case "taskList" or "decisionList":
                if (content.ValueKind == JsonValueKind.Array)
                    foreach (var item in content.EnumerateArray())
                    {
                        var it = item.TryGetProperty("type", out var itt) ? itt.GetString() : null;
                        if (it is "taskList" or "decisionList") { MarkupBlocks(item, sb, depth + 1); TrimBlank(sb); sb.Append('\n'); continue; }
                        var done = item.TryGetProperty("attrs", out var ia) && ia.TryGetProperty("state", out var st) && st.GetString() is "DONE" or "DECIDED";
                        sb.Append(new string(' ', depth * 2)).Append(type == "taskList" ? (done ? "- [x] " : "- [ ] ") : "- ");
                        if (item.TryGetProperty("content", out var ic) && ic.ValueKind == JsonValueKind.Array) MarkupInline(ic, sb);
                        sb.Append('\n');
                    }
                if (depth == 0) sb.Append('\n');
                return;
            case "table":
                if (content.ValueKind != JsonValueKind.Array) return;
                var first = true;
                foreach (var row in content.EnumerateArray())
                {
                    if (!row.TryGetProperty("content", out var cells) || cells.ValueKind != JsonValueKind.Array) continue;
                    var texts = cells.EnumerateArray().Select(c => Markup.Cell(c.TryGetProperty("content", out var cc) ? Inner(cc) : "")).ToList();
                    sb.Append("| ").Append(string.Join(" | ", texts)).Append(" |\n");
                    // Under the first row: the header line (Markdown tables need one), as wide as the row.
                    if (first) sb.Append('|').Append(string.Concat(texts.Select(_ => " --- |"))).Append('\n');
                    first = false;
                }
                sb.Append('\n');
                return;
            case "bulletList" or "orderedList":
                var k = 0;
                if (content.ValueKind == JsonValueKind.Array)
                    foreach (var item in content.EnumerateArray())
                    {
                        sb.Append(new string(' ', depth * 2)).Append(type == "orderedList" ? $"{++k}. " : "- ");
                        var itemStart = sb.Length;
                        if (item.TryGetProperty("content", out var parts))
                            foreach (var part in parts.EnumerateArray())
                            {
                                var pt = part.TryGetProperty("type", out var x) ? x.GetString() : null;
                                if (pt is "bulletList" or "orderedList") { sb.Append('\n'); MarkupBlocks(part, sb, depth + 1); TrimBlank(sb); }
                                else if (part.TryGetProperty("content", out var pc)) MarkupInline(pc, sb);
                            }
                        if (type == "bulletList") CheckBox(sb, itemStart);
                        sb.Append('\n');
                    }
                if (depth == 0) sb.Append('\n');
                return;
            case "codeBlock":
                var lang = n.TryGetProperty("attrs", out var ca) && ca.TryGetProperty("language", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() : null;
                var code = new System.Text.StringBuilder();
                if (content.ValueKind == JsonValueKind.Array) MarkupInline(content, code, raw: true);
                var fence = Fence.Around(code.ToString());
                sb.Append(fence).Append(lang).Append('\n').Append(code).Append('\n').Append(fence).Append("\n\n");
                return;
            case "mediaSingle":
                if (content.ValueKind == JsonValueKind.Array) MarkupInline(content, sb);
                sb.Append("\n\n");
                return;
            case "mediaGroup":
                if (content.ValueKind == JsonValueKind.Array)
                    sb.Append(string.Join("\n", content.EnumerateArray().Select(f => FileToken(Alt(f)))));
                sb.Append("\n\n");
                return;
            case "rule":
                sb.Append("---\n\n");
                return;
        }
        if (content.ValueKind == JsonValueKind.Array) MarkupBlocks(content, sb, depth);
    }

    /// <summary>Blocks inside a quote, panel, expand or table cell, as Markup without the blank lines around them.</summary>
    private static string Inner(JsonElement content)
    {
        if (content.ValueKind != JsonValueKind.Array) return "";
        var inner = new System.Text.StringBuilder();
        MarkupBlocks(content, inner, 0);
        return System.Text.RegularExpressions.Regex.Replace(inner.ToString(), @"\n{3,}", "\n\n").Trim('\n');
    }

    private static void TrimBlank(System.Text.StringBuilder sb)
    {
        while (sb.Length > 0 && sb[^1] == '\n') sb.Length--;
    }

    private static void MarkupInline(JsonElement nodes, System.Text.StringBuilder sb, bool raw = false)
    {
        foreach (var n in nodes.EnumerateArray())
        {
            var type = n.TryGetProperty("type", out var t) ? t.GetString() : null;
            switch (type)
            {
                case "text":
                    var text = n.TryGetProperty("text", out var tx) ? tx.GetString() ?? "" : "";
                    if (raw) { sb.Append(text); break; }
                    var marks = n.TryGetProperty("marks", out var m) && m.ValueKind == JsonValueKind.Array
                        ? m.EnumerateArray().Select(x => x.TryGetProperty("type", out var mt) ? mt.GetString() : null).ToList()
                        : [];
                    var shown = text;
                    if (marks.Contains("code")) shown = Markup.Wrap(shown, "`", "`");
                    else
                    {
                        if (marks.Contains("em")) shown = Markup.Wrap(shown, "_", "_");
                        if (marks.Contains("strike")) shown = Markup.Wrap(shown, "~~", "~~");
                        if (marks.Contains("underline")) shown = Markup.Wrap(shown, "++", "++");
                        if (marks.Contains("strong")) shown = Markup.Wrap(shown, "**", "**");
                    }
                    // A link whose text isn't its address keeps the address: [text](address).
                    if (LinkHref(n) is { } href && href != text.Trim()) shown = "[" + shown.Trim() + "](" + href + ")";
                    sb.Append(shown);
                    break;
                case "hardBreak": sb.Append('\n'); break;
                case "media":
                    sb.Append(ImageToken(Alt(n)));
                    break;
                case "date":
                    // Jira keeps the day as milliseconds since 1970 (UTC).
                    if (n.TryGetProperty("attrs", out var da) && da.TryGetProperty("timestamp", out var ts)
                        && long.TryParse(ts.ValueKind == JsonValueKind.String ? ts.GetString() : ts.GetRawText(), out var ms))
                        sb.Append(DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
                    break;
                default:
                    // mentions, emoji, dates, cards: same text as the plain view
                    var plain = new System.Text.StringBuilder();
                    Walk(n, plain, 0);
                    sb.Append(plain.ToString().TrimEnd('\n'));
                    break;
            }
        }
    }

    private static string? LinkHref(JsonElement textNode)
    {
        if (!textNode.TryGetProperty("marks", out var marks) || marks.ValueKind != JsonValueKind.Array) return null;
        foreach (var m in marks.EnumerateArray())
            if (m.TryGetProperty("type", out var t) && t.GetString() == "link"
                && m.TryGetProperty("attrs", out var a) && a.TryGetProperty("href", out var h) && h.ValueKind == JsonValueKind.String)
                return h.GetString();
        return null;
    }

    /// <summary>How an image in a comment or description appears in plain text: "[image: name.png]" or "[image]".</summary>
    /// <summary>
    /// A bullet that starts with a check mark is a ticked checklist item: Jira's wiki text has no checkbox, so Crew
    /// saves "- [x] a" as "* (/) a", which Jira keeps as a ✅ emoji and hands back as ":check_mark: a". It goes back to
    /// "[x] a" here, and "(?)" (an open item, ":question:") to "[ ] a". Repeated marks (ticked again while they weren't
    /// read as ticks) all go.
    /// </summary>
    private static void CheckBox(System.Text.StringBuilder sb, int start)
    {
        var item = sb.ToString(start, sb.Length - start);
        string? box = null;
        var rest = item;
        while (LeadingMark.Match(rest) is { Success: true } m)
        {
            box = m.Groups["done"].Success ? "[x]" : box ?? "[ ]";
            rest = rest[m.Length..];
        }
        if (box is null) return;
        sb.Length = start;
        sb.Append(box).Append(' ').Append(rest);
    }

    private static readonly System.Text.RegularExpressions.Regex LeadingMark = new(@"^\s*(?:(?<done>:check_mark:|:white_check_mark:|:heavy_check_mark:|\u2705|\u2714\uFE0F?)|:question:|\u2753)(?:\s+|$)", System.Text.RegularExpressions.RegexOptions.Compiled);

    public static string ImageToken(string? fileName) => string.IsNullOrWhiteSpace(fileName) ? "[image]" : $"[image: {fileName.Trim()}]";

    private static string? Alt(JsonElement media) =>
        media.TryGetProperty("attrs", out var a) && a.TryGetProperty("alt", out var alt) && alt.ValueKind == JsonValueKind.String ? alt.GetString() : null;

    /// <summary>How an attached file (not a picture) appears: "[file: name.pdf]" or "[file]".</summary>
    public static string FileToken(string? fileName) => string.IsNullOrWhiteSpace(fileName) ? "[file]" : $"[file: {fileName.Trim()}]";

    /// <summary>Finds file tokens; group "name" is the file name (empty for "[file]").</summary>
    public static readonly System.Text.RegularExpressions.Regex FileTokens = new(@"\[file(?::\s*(?<name>[^\]\n]+))?\]");

    /// <summary>Finds image tokens; group "name" is the file name (empty for "[image]").</summary>
    public static readonly System.Text.RegularExpressions.Regex ImageTokens = new(@"\[image(?::\s*(?<name>[^\]\n]+))?\]");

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
