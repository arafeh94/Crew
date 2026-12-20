using System.Text;
using System.Text.RegularExpressions;

namespace Crew.Core.Jira;

/// <summary>
/// Crew's text form of Jira formatting, a small Markdown set: what the comment box and the description editor
/// understand, and what <see cref="Adf.ToMarkup"/> turns Jira's formatting into, so it round-trips.
/// <list type="bullet">
/// <item>Blocks: blank lines separate paragraphs (single newlines are line breaks); "# ".."###### " headings; "- " bullets
/// and "1. " numbered lists; "- [ ] " / "- [x] " task lists; "> " quotes; "---" a rule; ```lang fenced code```;
/// "| a | b |" tables (a "| --- |" line under the first row makes it the header row); ":::panel info" … ":::" panels
/// (info, note, warning, success, error) and ":::expand Title" … ":::" expands, which may hold any of these.</item>
/// <item>Inline: `code`, **bold**, _italic_, ~~strike~~, ++underline++, [text](https://link), nested as they're written
/// ("**_both_**"). "@word" mentions work outside code.</item>
/// </list>
/// </summary>
public static partial class Markup
{
    public abstract record Block;
    public sealed record Paragraph(IReadOnlyList<string> Lines) : Block;
    public sealed record BulletList(IReadOnlyList<string> Items) : Block;
    /// <param name="Start">The first item's number as written: items with text or blank lines between them are lists of their own, and count on.</param>
    public sealed record OrderedList(IReadOnlyList<string> Items, int Start = 1) : Block;
    public sealed record CodeBlock(string? Language, string Text) : Block;
    public sealed record Heading(int Level, string Text) : Block;
    public sealed record Quote(IReadOnlyList<string> Lines) : Block;
    public sealed record Rule : Block;
    public sealed record TaskItem(bool Done, string Text);
    public sealed record TaskList(IReadOnlyList<TaskItem> Items) : Block;
    /// <param name="Header">The first row is the header row.</param>
    public sealed record Table(IReadOnlyList<IReadOnlyList<string>> Rows, bool Header) : Block;
    /// <summary>A tinted box; <paramref name="Type"/> is Jira's panel type (info, note, warning, success, error).</summary>
    public sealed record Panel(string Type, string Text) : Block;
    /// <summary>A collapsed section with a title; its <paramref name="Text"/> is Markup again.</summary>
    public sealed record Expand(string Title, string Text) : Block;

    /// <summary>Inline styles; a piece of text can have several.</summary>
    [Flags]
    public enum Style { None = 0, Bold = 1, Italic = 2, Strike = 4, Underline = 8, Code = 16 }

    public enum InlineKind { Text, Code, Bold }

    /// <summary>A run of text with its styles, and the address when it's a link.</summary>
    public sealed record Inline(string Text, Style Style = Style.None, string? Href = null)
    {
        /// <summary>The run's main look: code, bold or plain.</summary>
        public InlineKind Kind => Style.HasFlag(Style.Code) ? InlineKind.Code : Style.HasFlag(Style.Bold) ? InlineKind.Bold : InlineKind.Text;
        public bool Has(Style s) => Style.HasFlag(s);
    }

    /// <summary>The panel types Jira has; any other name is read as info.</summary>
    public static readonly IReadOnlyList<string> PanelTypes = ["info", "note", "warning", "success", "error"];

    public static IReadOnlyList<Block> Parse(string text)
    {
        var blocks = new List<Block>();
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'); // WinUI TextBox lines end in a lone \r
        var para = new List<string>();
        List<string>? bullets = null, numbers = null, quote = null;
        var start = 1;
        List<TaskItem>? tasks = null;
        List<IReadOnlyList<string>>? rows = null;
        var header = false;

        void Flush()
        {
            if (para.Count > 0) { blocks.Add(new Paragraph(para.ToList())); para.Clear(); }
            if (bullets is not null) { blocks.Add(new BulletList(bullets)); bullets = null; }
            if (numbers is not null) { blocks.Add(new OrderedList(numbers, start)); numbers = null; }
            if (quote is not null) { blocks.Add(new Quote(quote)); quote = null; }
            if (tasks is not null) { blocks.Add(new TaskList(tasks)); tasks = null; }
            if (rows is not null) { blocks.Add(new Table(rows, header)); rows = null; header = false; }
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.Trim();
            if (trimmed.StartsWith("```"))
            {
                Flush();
                var lang = trimmed[3..].Trim();
                var code = new List<string>();
                for (i++; i < lines.Length && !lines[i].Trim().StartsWith("```"); i++) code.Add(lines[i]);
                blocks.Add(new CodeBlock(lang.Length == 0 ? null : lang.ToLowerInvariant(), string.Join("\n", code).TrimEnd()));
                continue;
            }
            if (BoxOpening().Match(trimmed) is { Success: true } box)
            {
                // Up to its own ":::" (a panel inside an expand closes first).
                Flush();
                var inner = new List<string>();
                var depth = 1;
                for (i++; i < lines.Length; i++)
                {
                    var t = lines[i].Trim();
                    if (BoxOpening().IsMatch(t)) depth++;
                    else if (t == ":::" && --depth == 0) break;
                    inner.Add(lines[i]);
                }
                var body = string.Join("\n", inner).Trim('\n');
                var arg = box.Groups["arg"].Value.Trim();
                blocks.Add(box.Groups["kind"].Value == "panel"
                    ? new Panel(PanelTypes.Contains(arg.ToLowerInvariant()) ? arg.ToLowerInvariant() : "info", body)
                    : new Expand(arg, body));
                continue;
            }
            if (trimmed.Length == 0) { Flush(); continue; }
            if (HeadingLine().Match(trimmed) is { Success: true } h)
            {
                Flush();
                blocks.Add(new Heading(h.Groups[1].Length, h.Groups[2].Value.Trim()));
                continue;
            }
            if (RuleLine().IsMatch(trimmed)) { Flush(); blocks.Add(new Rule()); continue; }
            if (QuoteLine().Match(line) is { Success: true } q)
            {
                if (quote is null) Flush();
                (quote ??= []).Add(q.Groups[1].Value.TrimEnd());
                continue;
            }
            if (TaskLine().Match(line) is { Success: true } task)
            {
                if (tasks is null) Flush();
                (tasks ??= []).Add(new TaskItem(task.Groups[1].Value.Trim().Length > 0, task.Groups[2].Value.Trim()));
                continue;
            }
            if (trimmed.StartsWith('|') && trimmed.Length > 1)
            {
                if (rows is null) Flush();
                rows ??= [];
                if (SeparatorRow().IsMatch(trimmed)) { if (rows.Count == 1) header = true; continue; }
                rows.Add(Cells(trimmed));
                continue;
            }
            if (BulletItem().Match(line) is { Success: true } b)
            {
                if (bullets is null) Flush();
                (bullets ??= []).Add(b.Groups[1].Value.Trim());
                continue;
            }
            if (NumberedItem().Match(line) is { Success: true } n)
            {
                if (numbers is null)
                {
                    Flush();
                    start = int.TryParse(string.Concat(trimmed.TakeWhile(char.IsAsciiDigit)), out var first) ? first : 1;
                }
                (numbers ??= []).Add(n.Groups[1].Value.Trim());
                continue;
            }
            if (bullets is not null || numbers is not null || quote is not null || tasks is not null || rows is not null) Flush();
            para.Add(trimmed);
        }
        Flush();
        return blocks;
    }

    /// <summary>"| a | b \| c |" → ["a", "b | c"].</summary>
    private static IReadOnlyList<string> Cells(string row)
    {
        var inner = row.Trim();
        if (inner.StartsWith('|')) inner = inner[1..];
        if (inner.EndsWith('|') && !inner.EndsWith("\\|")) inner = inner[..^1];
        var cells = new List<string>();
        var cell = new StringBuilder();
        for (var i = 0; i < inner.Length; i++)
        {
            if (inner[i] == '\\' && i + 1 < inner.Length && inner[i + 1] == '|') { cell.Append('|'); i++; continue; }
            if (inner[i] == '|') { cells.Add(cell.ToString().Trim()); cell.Clear(); continue; }
            cell.Append(inner[i]);
        }
        cells.Add(cell.ToString().Trim());
        return cells;
    }

    /// <summary>
    /// Text still being written, its last line's open marks closed, so "**Sta" already reads as bold instead of showing
    /// its asterisks until the rest comes. A mark with nothing after it yet is left out.
    /// </summary>
    public static string CloseOpen(string text)
    {
        var lines = text.Split('\n');
        if (lines.Count(l => l.TrimStart().StartsWith("```")) % 2 == 1) return text; // in a code block: as it is
        var line = lines[^1].TrimEnd();
        if (line.Count(c => c == '`') % 2 == 1) line = line.EndsWith('`') ? line[..^1].TrimEnd() : line + "`";
        var outside = Regex.Replace(line, "`[^`]*`", "");
        if (Regex.Matches(outside, @"\*\*").Count % 2 == 1)
            line = line.EndsWith("**") ? line[..^2].TrimEnd() : line.EndsWith('*') ? line + "*" : line + "**";
        else if (outside.EndsWith('*') && !outside.EndsWith("**") && line.EndsWith('*')) line = line[..^1].TrimEnd(); // the first of "**"
        lines[^1] = line;
        return string.Join("\n", lines);
    }

    /// <summary>
    /// Text cut into the blocks that read on their own: at blank lines outside code blocks, unless what follows goes on
    /// a list ("- ", "1. ") or is indented under it. An answer being written is drawn block by block, so the blocks
    /// already written stay as they are and only the last one is drawn again as it grows.
    /// </summary>
    public static IReadOnlyList<string> Blocks(string text)
    {
        var blocks = new List<string>();
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var block = new List<string>();
        var inCode = false;
        var blank = false;
        foreach (var line in lines)
        {
            if (!inCode && line.Trim().Length == 0)
            {
                if (block.Count > 0) blank = true;
                continue;
            }
            if (blank && !Continues(line) && block.Count > 0)
            {
                blocks.Add(string.Join("\n", block));
                block.Clear();
            }
            else if (blank) block.Add("");
            blank = false;
            block.Add(line);
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal)) inCode = !inCode;
        }
        if (block.Count > 0) blocks.Add(string.Join("\n", block));
        return blocks;

        static bool Continues(string line) =>
            line.StartsWith(' ') || line.StartsWith('\t') || Regex.IsMatch(line, @"^([-*+]|\d+[.)])\s");
    }

    /// <summary>A table cell as Markup writes it: one line, "|" escaped.</summary>
    public static string Cell(string text) => Regex.Replace(text.Trim(), @"\s*\n\s*", " ").Replace("|", "\\|");

    /// <summary>The styled runs of one line, in order; plain text outside any mark.</summary>
    public static IReadOnlyList<Inline> Inlines(string line)
    {
        var result = new List<Inline>();
        InlinesInto(line, Style.None, null, result);
        return result;
    }

    private static void InlinesInto(string s, Style style, string? href, List<Inline> into)
    {
        var last = 0;
        foreach (Match m in InlineMarks().Matches(s))
        {
            if (m.Index > last) into.Add(new Inline(s[last..m.Index], style, href));
            if (m.Groups["code"].Success) into.Add(new Inline(m.Groups["code"].Value, style | Style.Code, href));
            else if (m.Groups["lt"].Success) InlinesInto(m.Groups["lt"].Value, style, m.Groups["lu"].Value, into);
            else if (m.Groups["b"].Success) InlinesInto(m.Groups["b"].Value, style | Style.Bold, href, into);
            else if (m.Groups["s"].Success) InlinesInto(m.Groups["s"].Value, style | Style.Strike, href, into);
            else if (m.Groups["u"].Success) InlinesInto(m.Groups["u"].Value, style | Style.Underline, href, into);
            else if (m.Groups["i"].Success) InlinesInto(m.Groups["i"].Value, style | Style.Italic, href, into);
            last = m.Index + m.Length;
        }
        if (last < s.Length) into.Add(new Inline(s[last..], style, href));
    }

    /// <summary>A line's text without its marks ("**Expected**" → "Expected").</summary>
    public static string PlainText(string line) => string.Concat(Inlines(line).Select(i => i.Text));

    /// <summary>
    /// <paramref name="text"/> in a mark ("**", "_"…), spaces kept outside it: "**Done **" wouldn't read as bold.
    /// </summary>
    public static string Wrap(string text, string open, string close)
    {
        var core = text.Trim();
        if (core.Length == 0) return text;
        var lead = text[..(text.Length - text.TrimStart().Length)];
        var trail = text[text.TrimEnd().Length..];
        return lead + open + core + close + trail;
    }

    /// <summary>Splits text into plain runs and resolved "@word" mentions (unresolved ones stay text).</summary>
    public static IEnumerable<(string? Text, Adf.Mention? Mention)> Mentions(string text, Func<string, Adf.Mention?> resolve)
    {
        var pending = new StringBuilder();
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == '@' && (i == 0 || !char.IsLetterOrDigit(text[i - 1])))
            {
                var j = i + 1;
                while (j < text.Length && (char.IsLetterOrDigit(text[j]) || text[j] is '.' or '_' or '-')) j++;
                var word = text[(i + 1)..j].TrimEnd('.', '-', '_');
                if (word.Length > 0 && resolve(word) is { } m)
                {
                    if (pending.Length > 0) { yield return (pending.ToString(), null); pending.Clear(); }
                    yield return (null, m);
                    i += 1 + word.Length;
                    continue;
                }
            }
            pending.Append(text[i]);
            i++;
        }
        if (pending.Length > 0) yield return (pending.ToString(), null);
    }

    // ---------- ADF (REST v3) ----------

    public static object ToAdf(string text, Func<string, Adf.Mention?> resolve) =>
        new { type = "doc", version = 1, content = AdfBlocks(text, resolve) };

    private static List<object> AdfBlocks(string text, Func<string, Adf.Mention?> resolve)
    {
        var content = new List<object>();
        foreach (var block in Parse(text))
        {
            switch (block)
            {
                case Paragraph p:
                    content.Add(new { type = "paragraph", content = AdfLines(p.Lines, resolve) });
                    break;
                case BulletList l:
                    content.Add(new { type = "bulletList", content = l.Items.Select(item => AdfItem(item, resolve)).ToList() });
                    break;
                case OrderedList l:
                    content.Add(new { type = "orderedList", content = l.Items.Select(item => AdfItem(item, resolve)).ToList() });
                    break;
                case CodeBlock c:
                    var code = c.Text.Length == 0 ? new List<object>() : [new { type = "text", text = c.Text }];
                    content.Add(c.Language is { } lang
                        ? new { type = "codeBlock", attrs = new { language = lang }, content = code }
                        : (object)new { type = "codeBlock", content = code });
                    break;
                case Heading h:
                    content.Add(new { type = "heading", attrs = new { level = Math.Clamp(h.Level, 1, 6) }, content = AdfInline(h.Text, resolve).ToList() });
                    break;
                case Quote q:
                    content.Add(new { type = "blockquote", content = new List<object> { new { type = "paragraph", content = AdfLines(q.Lines, resolve) } } });
                    break;
                case Rule:
                    content.Add(new { type = "rule" });
                    break;
                case TaskList t:
                    content.Add(new
                    {
                        type = "taskList",
                        attrs = new { localId = Guid.NewGuid().ToString() },
                        content = t.Items.Select(item => (object)new
                        {
                            type = "taskItem",
                            attrs = new { localId = Guid.NewGuid().ToString(), state = item.Done ? "DONE" : "TODO" },
                            content = AdfInline(item.Text, resolve).ToList(),
                        }).ToList(),
                    });
                    break;
                case Table t:
                    content.Add(new
                    {
                        type = "table",
                        content = t.Rows.Select((row, r) => (object)new
                        {
                            type = "tableRow",
                            content = row.Select(cell => (object)new
                            {
                                type = t.Header && r == 0 ? "tableHeader" : "tableCell",
                                content = new List<object> { new { type = "paragraph", content = AdfInline(cell, resolve).ToList() } },
                            }).ToList(),
                        }).ToList(),
                    });
                    break;
                case Panel p:
                    content.Add(new { type = "panel", attrs = new { panelType = p.Type }, content = AdfBlocks(p.Text, resolve) });
                    break;
                case Expand e:
                    content.Add(new { type = "expand", attrs = new { title = e.Title }, content = AdfBlocks(e.Text, resolve) });
                    break;
            }
        }
        return content;
    }

    private static List<object> AdfLines(IReadOnlyList<string> lines, Func<string, Adf.Mention?> resolve)
    {
        var inline = new List<object>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0) inline.Add(new { type = "hardBreak" });
            inline.AddRange(AdfInline(lines[i], resolve));
        }
        return inline;
    }

    private static object AdfItem(string item, Func<string, Adf.Mention?> resolve) =>
        new { type = "listItem", content = new List<object> { new { type = "paragraph", content = AdfInline(item, resolve).ToList() } } };

    private static IEnumerable<object> AdfInline(string line, Func<string, Adf.Mention?> resolve)
    {
        foreach (var part in Inlines(line))
        {
            if (part.Has(Style.Code))
            {
                var marks = new List<object> { new { type = "code" } };
                if (part.Href is { } h) marks.Add(new { type = "link", attrs = new { href = h } });
                yield return new { type = "text", text = part.Text, marks };
                continue;
            }
            foreach (var (text, mention) in Mentions(part.Text, resolve))
            {
                if (mention is { } m)
                    yield return new { type = "mention", attrs = new { id = m.AccountId, text = "@" + m.DisplayName, accessLevel = "" } };
                else
                    foreach (var node in AdfText(text!, part.Style, part.Href)) yield return node;
            }
        }
    }

    /// <summary>Text nodes with their marks; bare web addresses get a link mark so they're clickable in Jira.</summary>
    private static IEnumerable<object> AdfText(string text, Style style, string? href)
    {
        object Node(string t, string? link)
        {
            var marks = new List<object>();
            if (style.HasFlag(Style.Bold)) marks.Add(new { type = "strong" });
            if (style.HasFlag(Style.Italic)) marks.Add(new { type = "em" });
            if (style.HasFlag(Style.Strike)) marks.Add(new { type = "strike" });
            if (style.HasFlag(Style.Underline)) marks.Add(new { type = "underline" });
            if (link is not null) marks.Add(new { type = "link", attrs = new { href = link } });
            return marks.Count == 0 ? new { type = "text", text = t } : new { type = "text", text = t, marks };
        }
        if (href is not null) { yield return Node(text, href); yield break; }
        var last = 0;
        foreach (Match u in Url().Matches(text))
        {
            if (u.Index > last) yield return Node(text[last..u.Index], null);
            yield return Node(u.Value, u.Value);
            last = u.Index + u.Length;
        }
        if (last < text.Length) yield return Node(text[last..], null);
    }

    /// <summary>Web addresses as Crew finds them in text (for making them clickable).</summary>
    public static Regex WebAddress => Url();

    // ---------- Wiki markup (REST v2, used when images are attached) ----------

    /// <summary>Languages Jira's {code} macro highlights; others get a plain {code} block.</summary>
    private static readonly HashSet<string> WikiLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "actionscript", "ada", "applescript", "bash", "c", "c#", "c++", "cpp", "css", "erlang", "go", "groovy", "haskell",
        "html", "java", "javascript", "json", "kotlin", "lua", "objc", "perl", "php", "python", "r", "ruby", "scala",
        "sql", "swift", "typescript", "visualbasic", "xml", "yaml",
    };

    private static readonly Dictionary<string, string> LanguageAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["js"] = "javascript", ["ts"] = "typescript", ["py"] = "python", ["sh"] = "bash", ["shell"] = "bash",
        ["csharp"] = "c#", ["cs"] = "c#", ["yml"] = "yaml", ["rb"] = "ruby", ["kt"] = "kotlin",
    };

    /// <summary>Panel types as wiki macros ({info}, {note}, {warning}, {tip}).</summary>
    private static string WikiPanel(string type) => type switch
    {
        "note" => "note",
        "warning" or "error" => "warning",
        "success" => "tip",
        _ => "info",
    };

    public static string ToWiki(string text, Func<string, Adf.Mention?> resolve)
    {
        var parts = new List<string>();
        foreach (var block in Parse(text))
        {
            parts.Add(block switch
            {
                Paragraph p => string.Join("\n", p.Lines.Select(l => WikiInline(l, resolve, lineStart: true))),
                BulletList l => string.Join("\n", l.Items.Select(i => "* " + WikiInline(i, resolve, lineStart: false))),
                OrderedList l => string.Join("\n", l.Items.Select(i => "# " + WikiInline(i, resolve, lineStart: false))),
                CodeBlock c => WikiCode(c),
                Heading h => $"h{Math.Clamp(h.Level, 1, 6)}. " + WikiInline(h.Text, resolve, lineStart: false),
                Quote q => "{quote}\n" + string.Join("\n", q.Lines.Select(l => WikiInline(l, resolve, lineStart: true))) + "\n{quote}",
                Rule => "----",
                TaskList t => string.Join("\n", t.Items.Select(i => (i.Done ? "* (/) " : "* (?) ") + WikiInline(i.Text, resolve, lineStart: false))),
                Table t => string.Join("\n", t.Rows.Select((row, r) =>
                {
                    var bar = t.Header && r == 0 ? "||" : "|";
                    return bar + string.Join(bar, row.Select(c => WikiInline(c, resolve, lineStart: false))) + bar;
                })),
                Panel p => $"{{{WikiPanel(p.Type)}}}\n{ToWiki(p.Text, resolve)}\n{{{WikiPanel(p.Type)}}}",
                Expand e => $"*{WikiEscape(e.Title, atLineStart: false)}*\n{ToWiki(e.Text, resolve)}",
                _ => "",
            });
        }
        return string.Join("\n\n", parts);
    }

    private static string WikiCode(CodeBlock c)
    {
        var lang = c.Language is { } l ? LanguageAliases.GetValueOrDefault(l, l) : null;
        var open = lang is not null && WikiLanguages.Contains(lang) ? "{code:" + lang + "}" : "{code}";
        return open + "\n" + c.Text + "\n{code}";
    }

    private static string WikiInline(string line, Func<string, Adf.Mention?> resolve, bool lineStart)
    {
        var sb = new StringBuilder();
        foreach (var part in Inlines(line))
        {
            string piece;
            if (part.Has(Style.Code)) piece = "{{" + part.Text + "}}";
            else
            {
                var inner = new StringBuilder();
                foreach (var (t, mention) in Mentions(part.Text, resolve))
                {
                    if (mention is { } m) { inner.Append("[~accountid:" + m.AccountId + "]"); continue; }
                    // URLs stay as typed (escaping "_" or "~" would break them); Jira links bare URLs itself.
                    var last = 0;
                    foreach (Match u in Url().Matches(t!))
                    {
                        inner.Append(WikiEscape(t![last..u.Index], lineStart && sb.Length == 0 && inner.Length == 0));
                        inner.Append(u.Value);
                        last = u.Index + u.Length;
                    }
                    inner.Append(WikiEscape(t![last..], lineStart && sb.Length == 0 && inner.Length == 0));
                }
                piece = inner.ToString();
                if (part.Has(Style.Italic)) piece = Wrap(piece, "_", "_");
                if (part.Has(Style.Strike)) piece = Wrap(piece, "-", "-");
                if (part.Has(Style.Underline)) piece = Wrap(piece, "+", "+");
                if (part.Has(Style.Bold)) piece = Wrap(piece, "*", "*");
            }
            if (part.Href is { } href) piece = "[" + piece + "|" + href + "]";
            sb.Append(piece);
        }
        return sb.ToString();
    }

    /// <summary>Escapes characters that Jira wiki would turn into formatting; "- "/"# " only at a line start.</summary>
    public static string WikiEscape(string s, bool atLineStart)
    {
        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            var listMarker = atLineStart && i == s.Length - s.TrimStart().Length && c is '-' or '#' && i + 1 < s.Length && s[i + 1] == ' ';
            if ("*_{}[]|!^~+".IndexOf(c) >= 0 || listMarker) sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }

    [GeneratedRegex(@"https?://[^\s()<>]+[^\s()<>.,;:!?'""]")]
    private static partial Regex Url();

    [GeneratedRegex(@"^\s*[-*]\s+(.+)$")]
    private static partial Regex BulletItem();

    [GeneratedRegex(@"^\s*\d+[.)]\s+(.+)$")]
    private static partial Regex NumberedItem();

    [GeneratedRegex(@"^(#{1,6})\s+(.+)$")]
    private static partial Regex HeadingLine();

    [GeneratedRegex(@"^(?:-{3,}|\*{3,}|_{3,})$")]
    private static partial Regex RuleLine();

    [GeneratedRegex(@"^\s*>\s?(.*)$")]
    private static partial Regex QuoteLine();

    [GeneratedRegex(@"^\s*[-*]\s+\[([ xX])\]\s+(.*)$")]
    private static partial Regex TaskLine();

    [GeneratedRegex(@"^\|?\s*:?-{3,}:?\s*(?:\|\s*:?-{3,}:?\s*)*\|?$")]
    private static partial Regex SeparatorRow();

    [GeneratedRegex(@"^:::(?<kind>panel|expand)(?:\s+(?<arg>.*))?$")]
    private static partial Regex BoxOpening();

    // Code first (nothing inside it is a mark), then links, then the marks; bold/strike/underline/italic nest.
    // ++underline++ and _italic_ need a non-word character outside them, so "C++ and C++" and snake_case stay text.
    [GeneratedRegex(@"`(?<code>[^`\n]+)`"
        + @"|\[(?<lt>[^\]\n]+)\]\((?<lu>https?://[^\s)]+)\)"
        + @"|\*\*(?<b>(?:(?!\*\*)[^\n])+)\*\*"
        + @"|~~(?<s>(?:(?!~~)[^\n])+)~~"
        + @"|(?<![\w+])\+\+(?=\S)(?<u>(?:(?!\+\+)[^\n])+?)(?<=\S)\+\+(?![\w+])"
        + @"|(?<![\w*_])_(?=\S)(?<i>[^_\n]+?)(?<=\S)_(?![\w_])")]
    private static partial Regex InlineMarks();
}
