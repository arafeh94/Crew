using System.Text;
using System.Text.RegularExpressions;

namespace Crew.Core.Jira;

/// <summary>
/// The small Markdown set the comment box understands, turned into real Jira formatting when posted:
/// ```lang fenced code blocks```, `inline code`, **bold**, "- " bullets and "1. " numbered lists.
/// Blank lines separate paragraphs; single newlines are line breaks. "@word" mentions work outside code.
/// </summary>
public static partial class Markup
{
    public abstract record Block;
    public sealed record Paragraph(IReadOnlyList<string> Lines) : Block;
    public sealed record BulletList(IReadOnlyList<string> Items) : Block;
    public sealed record OrderedList(IReadOnlyList<string> Items) : Block;
    public sealed record CodeBlock(string? Language, string Text) : Block;

    public enum InlineKind { Text, Code, Bold }
    public sealed record Inline(InlineKind Kind, string Text);

    public static IReadOnlyList<Block> Parse(string text)
    {
        var blocks = new List<Block>();
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'); // WinUI TextBox lines end in a lone \r
        var para = new List<string>();
        List<string>? bullets = null, numbers = null;

        void Flush()
        {
            if (para.Count > 0) { blocks.Add(new Paragraph(para.ToList())); para.Clear(); }
            if (bullets is not null) { blocks.Add(new BulletList(bullets)); bullets = null; }
            if (numbers is not null) { blocks.Add(new OrderedList(numbers)); numbers = null; }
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
            if (trimmed.Length == 0) { Flush(); continue; }
            if (BulletItem().Match(line) is { Success: true } b)
            {
                if (bullets is null) Flush();
                (bullets ??= []).Add(b.Groups[1].Value.Trim());
                continue;
            }
            if (NumberedItem().Match(line) is { Success: true } n)
            {
                if (numbers is null) Flush();
                (numbers ??= []).Add(n.Groups[1].Value.Trim());
                continue;
            }
            if (bullets is not null || numbers is not null) Flush();
            para.Add(trimmed);
        }
        Flush();
        return blocks;
    }

    /// <summary>`code` and **bold** within one line; everything else is text.</summary>
    public static IReadOnlyList<Inline> Inlines(string line)
    {
        var result = new List<Inline>();
        var last = 0;
        foreach (Match m in InlineMarks().Matches(line))
        {
            if (m.Index > last) result.Add(new Inline(InlineKind.Text, line[last..m.Index]));
            result.Add(m.Groups["code"].Success ? new Inline(InlineKind.Code, m.Groups["code"].Value) : new Inline(InlineKind.Bold, m.Groups["bold"].Value));
            last = m.Index + m.Length;
        }
        if (last < line.Length) result.Add(new Inline(InlineKind.Text, line[last..]));
        return result;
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

    public static object ToAdf(string text, Func<string, Adf.Mention?> resolve)
    {
        var content = new List<object>();
        foreach (var block in Parse(text))
        {
            switch (block)
            {
                case Paragraph p:
                    var inline = new List<object>();
                    for (var i = 0; i < p.Lines.Count; i++)
                    {
                        if (i > 0) inline.Add(new { type = "hardBreak" });
                        inline.AddRange(AdfInline(p.Lines[i], resolve));
                    }
                    content.Add(new { type = "paragraph", content = inline });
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
            }
        }
        return new { type = "doc", version = 1, content };
    }

    private static object AdfItem(string item, Func<string, Adf.Mention?> resolve) =>
        new { type = "listItem", content = new List<object> { new { type = "paragraph", content = AdfInline(item, resolve).ToList() } } };

    private static IEnumerable<object> AdfInline(string line, Func<string, Adf.Mention?> resolve)
    {
        foreach (var part in Inlines(line))
        {
            if (part.Kind == InlineKind.Code)
            {
                yield return new { type = "text", text = part.Text, marks = new[] { new { type = "code" } } };
                continue;
            }
            foreach (var (text, mention) in Mentions(part.Text, resolve))
            {
                if (mention is { } m)
                    yield return new { type = "mention", attrs = new { id = m.AccountId, text = "@" + m.DisplayName, accessLevel = "" } };
                else
                    foreach (var node in AdfText(text!, part.Kind == InlineKind.Bold)) yield return node;
            }
        }
    }

    /// <summary>Text nodes; web addresses get a link mark so they're clickable in Jira (ADF doesn't link bare URLs).</summary>
    private static IEnumerable<object> AdfText(string text, bool bold)
    {
        object Node(string t, string? href)
        {
            var marks = new List<object>();
            if (bold) marks.Add(new { type = "strong" });
            if (href is not null) marks.Add(new { type = "link", attrs = new { href } });
            return marks.Count == 0 ? new { type = "text", text = t } : new { type = "text", text = t, marks };
        }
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
            if (part.Kind == InlineKind.Code)
            {
                sb.Append("{{").Append(part.Text).Append("}}");
                continue;
            }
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
            sb.Append(part.Kind == InlineKind.Bold ? "*" + inner + "*" : inner.ToString());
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

    [GeneratedRegex(@"`(?<code>[^`\n]+)`|\*\*(?<bold>[^*\n]+)\*\*")]
    private static partial Regex InlineMarks();
}
