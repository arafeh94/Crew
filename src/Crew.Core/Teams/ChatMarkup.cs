using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Crew.Core.Jira;

namespace Crew.Core.Teams;

/// <summary>
/// A message's formatting both ways, through Crew's small Markdown (<see cref="Markup"/>), so a chat draws headings,
/// lists, tasks, quotes, tables and code with the same rules as the rest of Crew: Teams' HTML as Markup, and Markup
/// typed in Crew as the HTML Teams takes.
/// </summary>
public static partial class ChatText
{
    /// <summary>A piece being read: the text of a tag that wraps what is in it (bold, a link, a quote, a cell).</summary>
    private sealed record Piece(string Tag, string Attrs, StringBuilder Text, bool Block);

    /// <summary>
    /// A message body as Markup. Pictures kept in Teams are left out (<see cref="Pictures"/> has them) and so are files;
    /// a picture from another site is a link: Crew doesn't fetch from an address someone sent. Markdown that was typed
    /// as plain words ("**done**") reads as formatting too.
    /// </summary>
    public static string Markup(string? content, bool html = true)
    {
        if (string.IsNullOrEmpty(content)) return "";
        if (!html) return Tidy(content.Replace("\r\n", "\n").Replace('\r', '\n'));
        content = Hidden().Replace(Comments().Replace(content, ""), "");

        var root = new Piece("", "", new StringBuilder(), true);
        var open = new List<Piece> { root };
        var lists = new Stack<(bool Ordered, int Next)>();
        var rows = new Stack<(List<(string Text, bool Head)> Row, List<string> Lines)>();
        var pre = 0;
        var item = false; // right after "- ": a <p> there starts no line
        StringBuilder Now() => open[^1].Text;

        char Last()
        {
            for (var i = open.Count - 1; i >= 0; i--)
            {
                if (open[i].Text.Length > 0) return open[i].Text[^1];
                if (open[i].Block) return '\n';
            }
            return '\n';
        }
        void NewLine()
        {
            if (item) return;
            if (Last() != '\n') Now().Append('\n');
        }
        void Words(string raw)
        {
            if (raw.Length == 0) return;
            if (pre == 0)
            {
                raw = Spaces().Replace(raw, " ");
                if (raw.StartsWith(' ') && Last() is ' ' or '\n') raw = raw.TrimStart(' ');
                if (raw.Length == 0) return;
            }
            Now().Append(WebUtility.HtmlDecode(raw).Replace('\u00A0', ' '));
            item = false;
        }
        void Close(string tag)
        {
            var at = open.FindLastIndex(p => p.Tag == tag);
            if (at <= 0) return;
            while (open.Count > at)
            {
                var piece = open[^1];
                open.RemoveAt(open.Count - 1);
                End(piece);
            }
        }
        void End(Piece piece)
        {
            var text = piece.Text.ToString();
            switch (piece.Tag)
            {
                case "b": Mark(text, "**"); break;
                case "i": Mark(text, "_"); break;
                case "s": Mark(text, "~~"); break;
                case "u": Mark(text, "++"); break;
                case "code":
                    Now().Append(text.Trim().Length == 0 || text.Contains('`') || text.Contains('\n') ? text : $"`{text}`");
                    break;
                case "a":
                    var href = Attr(piece.Attrs, "href");
                    var label = text.Trim();
                    if (href is null || !(href.StartsWith("http", StringComparison.OrdinalIgnoreCase) || href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))) Now().Append(text);
                    else if (label.Length == 0 || SameLink(label, href)) Now().Append(label.StartsWith("http", StringComparison.OrdinalIgnoreCase) || label.Length == 0 ? href : label.Contains('@') ? label : href);
                    else if (!href.StartsWith("http", StringComparison.OrdinalIgnoreCase)) Now().Append(text);
                    else Now().Append(LinkMarkup(label, href));
                    break;
                case "blockquote":
                    NewLine();
                    foreach (var line in Tidy(text).Split('\n')) Now().Append("> ").Append(line).Append('\n');
                    break;
                case "pre":
                    pre = 0;
                    NewLine();
                    Now().Append(Jira.Fence.Around(text)).Append(Language(Attr(piece.Attrs, "class"))).Append('\n').Append(text.Trim('\n')).Append('\n').Append(Jira.Fence.Around(text)).Append('\n');
                    break;
                case "td":
                case "th":
                    if (rows.Count > 0) rows.Peek().Row.Add((Crew.Core.Jira.Markup.Cell(text), piece.Tag == "th"));
                    break;
            }
        }
        // The marks go around each line's words: one can't span lines.
        void Mark(string text, string mark) =>
            Now().Append(string.Join('\n', text.Split('\n').Select(l => l.Contains(mark) ? l : Crew.Core.Jira.Markup.Wrap(l, mark, mark))));
        void Row()
        {
            if (rows.Count == 0 || rows.Peek().Row.Count == 0) return;
            var (row, lines) = rows.Peek();
            // The first row is the header when its cells are header cells, or all bold (as Crew sends one).
            var head = lines.Count == 0 && row.All(c => c.Head || c.Text.Length > 4 && c.Text.StartsWith("**", StringComparison.Ordinal) && c.Text.EndsWith("**", StringComparison.Ordinal));
            lines.Add("| " + string.Join(" | ", row.Select(c => head ? c.Text.Trim('*') : c.Text)) + " |");
            if (head) lines.Add("|" + string.Concat(row.Select(_ => " --- |")));
            row.Clear();
        }

        var pos = 0;
        foreach (Match tag in Tag().Matches(content))
        {
            Words(content[pos..tag.Index]);
            pos = tag.Index + tag.Length;
            var closing = tag.Groups[1].Value == "/";
            var attrs = tag.Groups[3].Value;
            var name = tag.Groups[2].Value.ToLowerInvariant() switch
            {
                "strong" => "b", "em" => "i", "strike" or "del" => "s", "codeblock" => "pre", var n => n,
            };
            if (pre > 0 && name != "pre")
            {
                if (name == "br") Now().Append('\n');
                continue; // inside code only its text counts
            }
            switch (name)
            {
                case "br":
                    Now().Append('\n');
                    break;
                case "b" or "i" or "s" or "u" or "code" or "a":
                    if (closing) Close(name);
                    else open.Add(new Piece(name, attrs, new StringBuilder(), false));
                    break;
                case "pre":
                    if (closing) Close(name);
                    else if (pre == 0)
                    {
                        pre = 1;
                        item = false;
                        open.Add(new Piece(name, attrs, new StringBuilder(), true));
                    }
                    break;
                case "blockquote":
                    if (closing) Close(name);
                    else open.Add(new Piece(name, attrs, new StringBuilder(), true));
                    break;
                case "td" or "th":
                    if (closing) Close(name);
                    else open.Add(new Piece(name, attrs, new StringBuilder(), true));
                    item = false;
                    break;
                case "tr":
                    if (closing) Row();
                    break;
                case "table":
                    if (!closing) rows.Push(([], []));
                    else if (rows.Count > 0)
                    {
                        Row();
                        NewLine();
                        foreach (var line in rows.Pop().Lines) Now().Append(line).Append('\n');
                        Now().Append('\n');
                    }
                    break;
                case "ul" or "ol":
                    item = false;
                    NewLine();
                    if (!closing) lists.Push((name == "ol", int.TryParse(Attr(attrs, "start"), out var first) ? first : 1));
                    else if (lists.Count > 0) lists.Pop();
                    break;
                case "li":
                    item = false;
                    NewLine();
                    if (closing) break;
                    if (lists.Count > 0 && lists.Pop() is { Ordered: true } numbered)
                    {
                        Now().Append(numbered.Next).Append(". ");
                        lists.Push((true, numbered.Next + 1));
                    }
                    else
                    {
                        if (lists.Count >= 0) lists.Push((false, 1));
                        Now().Append("- ");
                    }
                    item = true;
                    break;
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                    item = false;
                    NewLine();
                    if (!closing) Now().Append('#', name[1] - '0').Append(' ');
                    break;
                case "hr":
                    NewLine();
                    Now().Append("---\n");
                    break;
                case "at" when !closing:
                    Now().Append('@');
                    item = false;
                    break;
                case "emoji" when !closing:
                    Now().Append(Attr(attrs, "alt") ?? "");
                    item = false;
                    break;
                case "img":
                    var alt = Attr(attrs, "alt");
                    if ((Attr(attrs, "itemtype") ?? "").Contains("Emoji", StringComparison.OrdinalIgnoreCase)) Now().Append(alt ?? "");
                    else if (Attr(attrs, "src") is { } src && !IsTeamsPicture(src) && src.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) Now().Append(LinkMarkup("Picture", src));
                    break;
                case "p" or "div":
                    NewLine();
                    break;
            }
        }
        Words(content[pos..]);
        while (open.Count > 1)
        {
            var piece = open[^1];
            open.RemoveAt(open.Count - 1);
            End(piece);
        }
        return Tasks().Replace(Tidy(root.Text.ToString()), m => m.Groups[1].Value == "☐" ? "- [ ] " : "- [x] ");
    }

    /// <summary>"[text](address)", with nothing in either that would end it early.</summary>
    public static string LinkMarkup(string label, string href) =>
        $"[{label.Replace('[', '(').Replace(']', ')').Replace('\n', ' ')}]({href.Trim().Replace(" ", "%20").Replace("(", "%28").Replace(")", "%29")})";

    /// <summary>
    /// An address typed for a link as one that opens: "example.com" gets https://; null for what isn't a web address.
    /// </summary>
    public static string? WebAddress(string? typed)
    {
        var text = typed?.Trim() ?? "";
        if (text.Length == 0 || text.Any(char.IsWhiteSpace)) return null;
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            && (uri!.Host.Contains('.') || uri.Host == "localhost") ? text : null;
    }

    private static string Language(string? css) =>
        css?.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(c => c.StartsWith("language-", StringComparison.Ordinal) ? c[9..] : c)
            .FirstOrDefault(c => c.All(x => char.IsLetterOrDigit(x) || x is '+' or '#' or '-'))?.ToLowerInvariant() ?? "";

    /// <summary>The pictures Teams keeps with a message (its hostedContents), in order, with the size it gives them.</summary>
    public static IReadOnlyList<ChatPicture> Pictures(string? html)
    {
        if (string.IsNullOrEmpty(html) || !html.Contains("<img", StringComparison.OrdinalIgnoreCase)) return [];
        var found = new List<ChatPicture>();
        foreach (Match tag in Tag().Matches(html))
        {
            if (!tag.Groups[2].Value.Equals("img", StringComparison.OrdinalIgnoreCase)) continue;
            var attrs = tag.Groups[3].Value;
            if (Attr(attrs, "src") is not { } src || !IsTeamsPicture(src) || found.Any(p => p.Url == src)) continue;
            found.Add(new ChatPicture(src, Size(attrs, "width"), Size(attrs, "height")));
        }
        return found;

        static int Size(string attrs, string name) =>
            double.TryParse(Attr(attrs, name)?.Replace("px", ""), System.Globalization.CultureInfo.InvariantCulture, out var n) && n is > 0 and < 20000 ? (int)n : 0;
    }

    /// <summary>
    /// A picture Teams keeps, at Microsoft Graph's own address: the only kind Crew fetches, since the request carries
    /// the user's token.
    /// </summary>
    public static bool IsTeamsPicture(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0
        && uri.Host.Equals("graph.microsoft.com", StringComparison.OrdinalIgnoreCase)
        && uri.AbsolutePath.Contains("/hostedContents/", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Text typed in Crew as a message's HTML. Plain words go as <see cref="Html(string, IReadOnlyList{ChatPerson})"/>
    /// writes them (their spaces and lines kept); with any formatting in them, each Markup block becomes Teams' own, so
    /// people reading in Teams see it formatted too.
    /// </summary>
    public static (string Html, IReadOnlyList<ChatPerson> Mentioned) Formatted(string text, IReadOnlyList<ChatPerson>? mentions)
    {
        if (!HasFormat(text)) return Html(text, mentions);
        var sb = new StringBuilder();
        var mentioned = new List<ChatPerson>();
        Blocks(text);
        return (sb.ToString(), mentioned);

        void Blocks(string markup)
        {
            foreach (var block in Crew.Core.Jira.Markup.Parse(markup))
                switch (block)
                {
                    case Crew.Core.Jira.Markup.Paragraph p: sb.Append("<p>"); Lines(p.Lines); sb.Append("</p>"); break;
                    case Crew.Core.Jira.Markup.Heading h:
                        var level = Math.Clamp(h.Level, 1, 3); // Teams has three
                        sb.Append($"<h{level}>"); Line(h.Text); sb.Append($"</h{level}>");
                        break;
                    case Crew.Core.Jira.Markup.BulletList l: sb.Append("<ul>"); Items(l.Items); sb.Append("</ul>"); break;
                    case Crew.Core.Jira.Markup.OrderedList l:
                        sb.Append(l.Start == 1 ? "<ol>" : $"<ol start=\"{l.Start}\">"); Items(l.Items); sb.Append("</ol>");
                        break;
                    case Crew.Core.Jira.Markup.TaskList t: // Teams has no tasks: a box before each
                        sb.Append("<p>");
                        for (var i = 0; i < t.Items.Count; i++)
                        {
                            sb.Append(i > 0 ? "<br>" : "").Append(t.Items[i].Done ? "☑ " : "☐ ");
                            Line(t.Items[i].Text);
                        }
                        sb.Append("</p>");
                        break;
                    case Crew.Core.Jira.Markup.Quote q: sb.Append("<blockquote><p>"); Lines(q.Lines); sb.Append("</p></blockquote>"); break;
                    case Crew.Core.Jira.Markup.Rule: sb.Append("<hr>"); break;
                    case Crew.Core.Jira.Markup.CodeBlock c:
                        var lang = Language(c.Language);
                        sb.Append("<codeblock class=\"").Append(lang.Length > 0 ? char.ToUpperInvariant(lang[0]) + lang[1..] : "").Append("\"><code>")
                            .Append(WebUtility.HtmlEncode(c.Text)).Append("</code></codeblock>");
                        break;
                    case Crew.Core.Jira.Markup.Table t:
                        sb.Append("<table><tbody>");
                        for (var r = 0; r < t.Rows.Count; r++)
                        {
                            sb.Append("<tr>");
                            foreach (var cell in t.Rows[r])
                            {
                                var head = t.Header && r == 0;
                                sb.Append(head ? "<td><strong>" : "<td>"); Line(cell); sb.Append(head ? "</strong></td>" : "</td>");
                            }
                            sb.Append("</tr>");
                        }
                        sb.Append("</tbody></table>");
                        break;
                    case Crew.Core.Jira.Markup.Panel p: Blocks(p.Text); break;
                    case Crew.Core.Jira.Markup.Expand e: sb.Append("<p><strong>"); Line(e.Title); sb.Append("</strong></p>"); Blocks(e.Text); break;
                }
        }
        void Items(IReadOnlyList<string> items)
        {
            foreach (var i in items) { sb.Append("<li>"); Line(i); sb.Append("</li>"); }
        }
        void Lines(IReadOnlyList<string> lines)
        {
            for (var i = 0; i < lines.Count; i++) { if (i > 0) sb.Append("<br>"); Line(lines[i]); }
        }
        void Line(string line)
        {
            foreach (var part in Crew.Core.Jira.Markup.Inlines(line))
            {
                List<string> tags = [];
                if (part.Has(Crew.Core.Jira.Markup.Style.Bold)) tags.Add("strong");
                if (part.Has(Crew.Core.Jira.Markup.Style.Italic)) tags.Add("em");
                if (part.Has(Crew.Core.Jira.Markup.Style.Strike)) tags.Add("s");
                if (part.Has(Crew.Core.Jira.Markup.Style.Underline)) tags.Add("u");
                if (part.Has(Crew.Core.Jira.Markup.Style.Code)) tags.Add("code");
                if (part.Href is { } href) sb.Append("<a href=\"").Append(Escape(href)).Append("\">");
                foreach (var t in tags) sb.Append('<').Append(t).Append('>');
                if (part.Href is not null || part.Has(Crew.Core.Jira.Markup.Style.Code)) sb.Append(Escape(part.Text));
                else HtmlInto(sb, part.Text, mentions, mentioned);
                foreach (var t in Enumerable.Reverse(tags)) sb.Append("</").Append(t).Append('>');
                if (part.Href is not null) sb.Append("</a>");
            }
        }
    }

    /// <summary>Whether the text has any formatting (a heading, a list, code, bold…), not only words and lines.</summary>
    public static bool HasFormat(string text) => Crew.Core.Jira.Markup.Parse(text).Any(b =>
        b is not Crew.Core.Jira.Markup.Paragraph p || p.Lines.Any(l => Crew.Core.Jira.Markup.Inlines(l).Any(i => i.Href is not null || i.Style != Crew.Core.Jira.Markup.Style.None)));

    [GeneratedRegex(@"^([☐☑])\s+", RegexOptions.Multiline)]
    private static partial Regex Tasks();
}
