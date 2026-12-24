using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Crew.Core.Teams;

/// <summary>
/// Teams chat text both ways: a message's HTML as plain text for Crew (line breaks and links kept, entities decoded,
/// emoji from their alt text, mentions as "@Name"), Crew's plain text as the HTML Teams takes (escaped, line breaks as
/// &lt;br&gt;, links clickable, "@Name" as a mention), and the issue keys a message names (for the issue cards under it).
/// </summary>
public static partial class ChatText
{
    // Tags that start and end a line of their own.
    private static readonly HashSet<string> Blocks = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "div", "li", "ul", "ol", "tr", "table", "blockquote", "pre", "codeblock", "h1", "h2", "h3", "h4", "h5", "h6", "hr",
    };

    /// <summary>
    /// A message body as plain text. <paramref name="html"/> false: Teams' text body, kept as it is (trimmed). HTML: tags
    /// dropped, block ends and &lt;br&gt; as line breaks, list items with "• ", a link as "text (url)" (the url alone when
    /// the text is the url), a mention as "@Name", an emoji as its character, an inline picture as "[image]", file
    /// placeholders dropped (the files come apart, <see cref="ChatPost.Files"/>), entities decoded, spaces collapsed
    /// outside &lt;pre&gt;.
    /// </summary>
    public static string Plain(string? content, bool html = true)
    {
        if (string.IsNullOrEmpty(content)) return "";
        if (!html) return Tidy(content.Replace("\r\n", "\n").Replace('\r', '\n'));

        content = Comments().Replace(content, "");
        content = Hidden().Replace(content, "");
        var sb = new StringBuilder();
        var pre = 0;
        var links = new Stack<(int Start, string? Href)>();
        var at = 0;
        foreach (Match tag in Tag().Matches(content))
        {
            Text(sb, content[at..tag.Index], pre > 0);
            at = tag.Index + tag.Length;
            var closing = tag.Groups[1].Value == "/";
            var name = tag.Groups[2].Value.ToLowerInvariant();
            var attrs = tag.Groups[3].Value;
            switch (name)
            {
                case "br":
                    sb.Append('\n');
                    break;
                case "a" when !closing:
                    links.Push((sb.Length, Attr(attrs, "href")));
                    break;
                case "a":
                    if (links.Count == 0) break;
                    var (start, href) = links.Pop();
                    if (href is null || !(href.StartsWith("http", StringComparison.OrdinalIgnoreCase) || href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))) break;
                    var label = sb.ToString(start, sb.Length - start).Trim();
                    if (label.Length == 0) sb.Append(href);
                    else if (!SameLink(label, href)) sb.Append(" (").Append(href).Append(')');
                    break;
                case "at" when !closing: // a mention: "@Layla Hammoud", as the person wrote it
                    sb.Append('@');
                    break;
                case "emoji" when !closing:
                    sb.Append(Attr(attrs, "alt") ?? "");
                    break;
                case "img":
                    var alt = Attr(attrs, "alt");
                    var emoji = (Attr(attrs, "itemtype") ?? "").Contains("Emoji", StringComparison.OrdinalIgnoreCase);
                    sb.Append(emoji && alt is not null ? alt : "[image]");
                    break;
                default:
                    if (!Blocks.Contains(name)) break;
                    if (name is "pre" or "codeblock") pre = Math.Max(0, pre + (closing ? -1 : 1));
                    Line(sb);
                    if (name == "li" && !closing) sb.Append("• ");
                    break;
            }
        }
        Text(sb, content[at..], pre > 0);
        return Tidy(sb.ToString());
    }

    /// <summary>
    /// The text of a message's code blocks (Teams' &lt;codeblock&gt;, or &lt;pre&gt;), each exactly as written: tags
    /// inside dropped, &lt;br&gt; as line breaks, entities decoded, spaces and empty lines kept. Several are joined by an
    /// empty line. Null when the message has none: what a copiable message's Copy takes.
    /// </summary>
    public static string? CodeBlocks(string? html)
    {
        if (string.IsNullOrEmpty(html)) return null;
        var blocks = CodeBlock().Matches(Comments().Replace(html, ""))
            .Select(m => WebUtility.HtmlDecode(Tag().Replace(LineBreak().Replace(m.Groups[2].Value, "\n"), "")).Replace('\u00A0', ' ').Replace("\r\n", "\n").Trim('\n'))
            .Where(b => b.Trim().Length > 0)
            .ToList();
        return blocks.Count == 0 ? null : string.Join("\n\n", blocks);
    }

    [GeneratedRegex(@"<(codeblock|pre)\b[^>]*>(.*?)</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex CodeBlock();

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreak();

    /// <summary>A piece of text between tags: entities decoded, runs of spaces as one (kept as they are in &lt;pre&gt;).</summary>
    private static void Text(StringBuilder sb, string raw, bool pre)
    {
        if (raw.Length == 0) return;
        if (!pre)
        {
            raw = Spaces().Replace(raw, " ");
            if (raw.StartsWith(' ') && (sb.Length == 0 || sb[^1] is ' ' or '\n')) raw = raw[1..];
        }
        sb.Append(WebUtility.HtmlDecode(raw).Replace('\u00A0', ' '));
    }

    /// <summary>Starts a new line unless the text already is at the start of one.</summary>
    private static void Line(StringBuilder sb)
    {
        while (sb.Length > 0 && sb[^1] == ' ') sb.Length--;
        if (sb.Length > 0 && sb[^1] != '\n') sb.Append('\n');
    }

    /// <summary>Spaces off the ends of each line, at most one empty line in a row, nothing around the whole.</summary>
    private static string Tidy(string text)
    {
        var lines = text.Split('\n').Select(l => l.TrimEnd());
        return ManyLines().Replace(string.Join('\n', lines), "\n\n").Trim();
    }

    private static bool SameLink(string label, string href)
    {
        static string Bare(string s) => Scheme().Replace(s.Trim(), "").TrimEnd('/');
        return Bare(label).Equals(Bare(href), StringComparison.OrdinalIgnoreCase);
    }

    private static string? Attr(string attrs, string name)
    {
        foreach (Match m in Attribute().Matches(attrs))
            if (m.Groups[1].Value.Equals(name, StringComparison.OrdinalIgnoreCase))
                return WebUtility.HtmlDecode(m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Success ? m.Groups[4].Value : m.Groups[5].Value);
        return null;
    }

    /// <summary>
    /// Plain text as the HTML a Teams message takes: &amp; &lt; &gt; and quotes escaped, line breaks as &lt;br&gt;, runs
    /// of spaces kept, and web addresses as links, so the other person can click them in Teams.
    /// </summary>
    public static string Html(string text) => Html(text, null).Html;

    /// <summary>
    /// <see cref="Html(string)"/> with mentions: each "@Name" in the text for one of <paramref name="mentions"/> (by
    /// their name, any case, not inside a word or an email) becomes Teams' &lt;at id="n"&gt;Name&lt;/at&gt;. Returns the HTML
    /// and who each id is (id n is <c>Mentioned[n]</c>), for the message's mentions list. A person whose "@Name" isn't
    /// in the text isn't mentioned.
    /// </summary>
    public static (string Html, IReadOnlyList<ChatPerson> Mentioned) Html(string text, IReadOnlyList<ChatPerson>? mentions)
    {
        var sb = new StringBuilder();
        var mentioned = new List<ChatPerson>();
        HtmlInto(sb, text.Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n'), mentions, mentioned);
        return (sb.ToString(), mentioned);
    }

    /// <summary>Writes a piece of text as <see cref="Html(string, IReadOnlyList{ChatPerson})"/> does, going on from the mentions before it.</summary>
    private static void HtmlInto(StringBuilder sb, string text, IReadOnlyList<ChatPerson>? mentions, List<ChatPerson> mentioned)
    {
        var spots = new List<(int Start, int Length, ChatPerson Person)>();
        // Longest names first, so "@Ali Hassan" isn't taken for "@Ali".
        foreach (var p in (mentions ?? []).Where(p => p.UserId.Length > 0 && p.Name.Trim().Length > 0).DistinctBy(p => p.UserId).OrderByDescending(p => p.Name.Trim().Length))
        {
            var token = "@" + p.Name.Trim();
            for (var i = text.IndexOf(token, StringComparison.OrdinalIgnoreCase); i >= 0; i = text.IndexOf(token, i + 1, StringComparison.OrdinalIgnoreCase))
            {
                if (i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] is '_' or '.' or '-')) continue; // an email, not a mention
                var end = i + token.Length;
                if (end < text.Length && char.IsLetterOrDigit(text[end])) continue;
                if (spots.Any(s => i < s.Start + s.Length && s.Start < end)) continue;
                spots.Add((i, token.Length, p with { Name = p.Name.Trim() }));
            }
        }
        var at = 0;
        foreach (var (start, length, person) in spots.OrderBy(s => s.Start))
        {
            sb.Append(Segment(text[at..start]));
            sb.Append("<at id=\"").Append(mentioned.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("\">").Append(Escape(person.Name)).Append("</at>");
            mentioned.Add(person);
            at = start + length;
        }
        sb.Append(Segment(text[at..]));
    }

    /// <summary>A piece of plain text as HTML: escaped, web addresses as links.</summary>
    private static string Segment(string text)
    {
        var sb = new StringBuilder();
        var at = 0;
        foreach (Match m in Url().Matches(text))
        {
            sb.Append(Escape(text[at..m.Index]));
            var url = m.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', '\'', '"');
            var esc = Escape(url);
            sb.Append("<a href=\"").Append(esc).Append("\">").Append(esc).Append("</a>");
            sb.Append(Escape(m.Value[url.Length..]));
            at = m.Index + m.Length;
        }
        sb.Append(Escape(text[at..]));
        return sb.ToString();
    }

    private static string Escape(string s) => s.Length == 0 ? s : s
        .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&#39;")
        .Replace("\t", "    ").Replace("  ", " &nbsp;").Replace("\n", "<br>");

    /// <summary>
    /// The Jira issue keys a message names ("PROJ-12", also inside a link), each once, in the order they come. With
    /// <paramref name="projects"/>, only keys of those projects count, so "UTF-8" or "ISO-8601" isn't taken for one.
    /// </summary>
    public static IReadOnlyList<string> IssueKeys(string? text, IEnumerable<string>? projects = null)
    {
        var keys = new List<string>();
        foreach (var (_, _, key) in IssueKeySpots(text, projects))
            if (!keys.Contains(key)) keys.Add(key);
        return keys;
    }

    /// <summary>
    /// Where <see cref="IssueKeys"/> finds each key in the text (every time it comes, in order): its start, length and
    /// the key, for a view that draws the keys in a message differently.
    /// </summary>
    public static IReadOnlyList<(int Start, int Length, string Key)> IssueKeySpots(string? text, IEnumerable<string>? projects = null)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var only = projects?.Select(p => p.Trim().ToUpperInvariant()).Where(p => p.Length > 0).ToHashSet();
        var spots = new List<(int, int, string)>();
        foreach (Match m in IssueKey().Matches(text))
        {
            if (only is { Count: > 0 } && !only.Contains(m.Groups[1].Value)) continue;
            spots.Add((m.Index, m.Length, m.Value));
        }
        return spots;
    }

    /// <summary>
    /// The Teams meeting join links in a message's HTML, text or card JSON, each once: the classic
    /// teams.microsoft.com/l/meetup-join/… and the newer teams.microsoft.com/meet/… (with its ?p= passcode).
    /// </summary>
    public static IReadOnlyList<string> MeetingLinks(string? content)
    {
        if (string.IsNullOrEmpty(content)) return [];
        var links = new List<string>();
        foreach (Match m in MeetingLink().Matches(content.Replace("\\/", "/")))
        {
            var url = WebUtility.HtmlDecode(m.Value).TrimEnd('.', ',', ';', ')');
            if (!links.Contains(url)) links.Add(url);
        }
        return links;
    }

    /// <summary>
    /// The link that opens a meeting straight in the Teams app: msteams:// in place of https:// for a
    /// teams.microsoft.com/l/… link (Teams' own deep-link scheme, no browser page first). Null for other links (the
    /// newer /meet/ ones open through the browser). Only for a PC with the Teams app: without it the scheme does nothing
    /// (<see cref="TeamsApp.Link"/> decides). Matched as <see cref="SafeJoinLink"/> writes links (scheme and host in
    /// lower case) and checks the app form, case and all: a "/L/" path has no app form, so it stays on the web.
    /// </summary>
    public static string? AppLink(string joinUrl) =>
        joinUrl.StartsWith("https://teams.microsoft.com/l/", StringComparison.Ordinal)
            ? "msteams://" + joinUrl["https://".Length..]
            : null;

    /// <summary>
    /// <see cref="AppLink"/> undone: an msteams://teams.microsoft.com/l/… link back in its https:// form, the same
    /// meeting or chat on the web, for a PC without the Teams app, as the parsed link writes it (canonical, escaped).
    /// Any other link is given back as it is.
    /// </summary>
    public static string WebLink(string link)
    {
        if (!Uri.TryCreate(link.Trim(), UriKind.Absolute, out var app) || !app.AbsoluteUri.StartsWith(TeamsAppPrefix, StringComparison.Ordinal))
            return link;
        return Uri.TryCreate("https://" + app.AbsoluteUri[(app.Scheme.Length + 3)..], UriKind.Absolute, out var web) ? web.AbsoluteUri : "";
    }

    private const string TeamsAppPrefix = "msteams://teams.microsoft.com/l/";

    /// <summary>
    /// A join link Crew may hand to Windows to open: an absolute https: link with no user name before its host (Zoom,
    /// Webex and the rest go too), or the msteams:// form <see cref="AppLink"/> makes (teams.microsoft.com/l/…).
    /// Anything else is "": a file:, ms-settings:, javascript: or any other protocol handler's link from a meeting's text
    /// or a notification's argument never gets launched, and plain http: neither; nor a link that only looks like
    /// Teams' ("https://teams.microsoft.com@other.example/…" goes to other.example). The link comes back as the parsed
    /// link writes it (<see cref="Uri.AbsoluteUri"/>: scheme and host in lower case, a newline or a bidi mark escaped),
    /// so what was checked is what gets launched.
    /// </summary>
    public static string SafeJoinLink(string? url)
    {
        if (!Uri.TryCreate(url?.Trim() ?? "", UriKind.Absolute, out var uri) || uri.Host.Length == 0) return "";
        var link = uri.AbsoluteUri;
        if (uri.Scheme == Uri.UriSchemeHttps) return uri.UserInfo.Length == 0 ? link : "";
        return uri.Scheme == "msteams" && link.StartsWith(TeamsAppPrefix, StringComparison.Ordinal) ? link : "";
    }

    /// <summary>The GitHub pull requests a message links to ("https://github.com/owner/repo/pull/922"), once each, in order.</summary>
    public static IReadOnlyList<(string Owner, string Repo, int Number, string Url)> PrLinks(string? text)
    {
        var found = new List<(string, string, int, string)>();
        if (string.IsNullOrEmpty(text)) return found;
        foreach (Match m in PrLink().Matches(text))
        {
            if (!int.TryParse(m.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n <= 0) continue;
            var link = (m.Groups["owner"].Value, m.Groups["repo"].Value, n, m.Value);
            if (!found.Any(f => f.Item1.Equals(link.Item1, StringComparison.OrdinalIgnoreCase) && f.Item2.Equals(link.Item2, StringComparison.OrdinalIgnoreCase) && f.Item3 == n))
                found.Add(link);
        }
        return found;
    }

    [GeneratedRegex(@"https://github\.com/(?<owner>[A-Za-z0-9-]+)/(?<repo>[A-Za-z0-9._-]+)/pull/(?<n>\d{1,7})(?![0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex PrLink();

    [GeneratedRegex(@"https://teams\.microsoft\.com/(?:l/meetup-join/[^\s""'<>\\]+|meet/\d+(?:\?p=[A-Za-z0-9]+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex MeetingLink();

    [GeneratedRegex(@"(?<![A-Za-z0-9_-])([A-Z][A-Z0-9_]+)-\d+(?![0-9A-Za-z_])")]
    private static partial Regex IssueKey();

    [GeneratedRegex(@"<(/?)([a-zA-Z][a-zA-Z0-9]*)\b((?:[^>""']|""[^""]*""|'[^']*')*)/?>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"([a-zA-Z_:][-a-zA-Z0-9_:.]*)\s*(=\s*(?:""([^""]*)""|'([^']*)'|([^\s""'>]+)))?")]
    private static partial Regex Attribute();

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex Comments();

    [GeneratedRegex(@"<(script|style)\b[^>]*>.*?</\1\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex Hidden();

    [GeneratedRegex(@"[ \t\r\n\f]+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ManyLines();

    [GeneratedRegex(@"^(https?://|mailto:)", RegexOptions.IgnoreCase)]
    private static partial Regex Scheme();

    [GeneratedRegex(@"https?://[^\s<>""]+", RegexOptions.IgnoreCase)]
    private static partial Regex Url();
}
