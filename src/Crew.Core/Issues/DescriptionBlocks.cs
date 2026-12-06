using System.Text.RegularExpressions;

namespace Crew.Core.Issues;

/// <summary>
/// A task description as blocks to draw. Jira stores plain text; Crew reads two things from it:
/// <list type="bullet">
/// <item>Plain text: blank lines part paragraphs; "- " / "* " bullets, "1. " numbers, "- [ ]" / "- [x]" checklists,
/// "#".."###" headings, ``` code, and a short line with no end punctuation right before a list is a heading too
/// ("Initial Scope": Jira's own headings come back as plain lines).</item>
/// <item>Crew blocks, which read as ordinary text in Jira:
/// <code>
/// :::crew &lt;type&gt; key=value key="value with spaces"
/// ...lines...
/// :::
/// </code>
/// Types: parts, steps, checklist, callout, scope, files, api, repro, compare, links. Any other type is
/// <see cref="Unknown"/> with its text kept. No nesting; a block left open runs to the end.</item>
/// </list>
/// <see cref="Parse"/> never throws: whatever it can't read stays text. Blank lines inside a block are allowed (a
/// block that went through Jira comes back with one after its opening line and around its lists).
/// </summary>
public static partial class DescriptionBlocks
{
    /// <summary>A drawn block; <see cref="Kind"/> names it ("p", "ul", "parts"…).</summary>
    public abstract record Block
    {
        public abstract string Kind { get; }
    }

    // ---- Plain text.
    /// <summary>A paragraph as written (its lines, images and mentions are drawn as Jira text).</summary>
    public sealed record Paragraph(string Text) : Block { public override string Kind => "p"; }
    public sealed record Bullets(IReadOnlyList<string> Items) : Block { public override string Kind => "ul"; }
    public sealed record Numbers(IReadOnlyList<string> Items) : Block { public override string Kind => "ol"; }
    public sealed record Heading(int Level, string Text) : Block { public override string Kind => "h"; }
    /// <summary>A fenced code block, fences included, drawn as Jira text draws it.</summary>
    public sealed record Code(string Text) : Block { public override string Kind => "code"; }
    /// <summary>A Jira panel or expand (":::panel info" … ":::"), its lines kept whole (blank ones too), drawn as Jira text.</summary>
    public sealed record Box(string Text) : Block { public override string Kind => "box"; }

    // ---- Shared pieces.
    public sealed record Item(string Title, string? Note);
    /// <summary>A checklist item; <paramref name="Line"/> is its line in the text (from 0, lines split as <see cref="Parse"/> does), -1 when unknown.</summary>
    public sealed record Check(bool Done, string Text, int Line = -1);

    /// <summary>"- [ ]" lines, plain or in a checklist block (with its title).</summary>
    public sealed record Checklist(string? Title, IReadOnlyList<Check> Items) : Block
    {
        public override string Kind => "checklist";
        public int DoneCount => Items.Count(i => i.Done);
    }

    // ---- Crew blocks.
    public sealed record Parts(IReadOnlyList<Item> Items) : Block { public override string Kind => "parts"; }
    public sealed record Steps(IReadOnlyList<Item> Items) : Block { public override string Kind => "steps"; }
    /// <summary>A tinted box: <paramref name="Tone"/> is info, warn, decision or risk.</summary>
    public sealed record Callout(string Tone, string? Title, string Text) : Block { public override string Kind => "callout"; }
    public sealed record Scope(IReadOnlyList<string> In, IReadOnlyList<string> Out, IReadOnlyList<string> Extra) : Block { public override string Kind => "scope"; }
    /// <summary>A file: its repo (null when the line names none), path and note.</summary>
    public sealed record FileRef(string? Repo, string Path, string? Note);
    public sealed record Files(IReadOnlyList<FileRef> Items) : Block { public override string Kind => "files"; }
    /// <summary>An endpoint: its method (null when the line has none), path and note.</summary>
    public sealed record Endpoint(string? Method, string Path, string? Note);
    public sealed record Endpoints(IReadOnlyList<Endpoint> Items) : Block { public override string Kind => "api"; }
    public sealed record Repro(string? Env, IReadOnlyList<string> Steps, string? Expected, string? Actual, IReadOnlyList<string> Extra) : Block { public override string Kind => "repro"; }
    public sealed record Compare(string LeftLabel, string RightLabel, IReadOnlyList<string> Left, IReadOnlyList<string> Right, IReadOnlyList<string> Extra) : Block { public override string Kind => "compare"; }
    /// <summary>A linked issue: its key (null when the line names none) and how it relates.</summary>
    public sealed record IssueLink(string? Key, string? Relation);
    public sealed record Links(IReadOnlyList<IssueLink> Items) : Block { public override string Kind => "links"; }
    /// <summary>A block type Crew doesn't know: drawn as its text, in a dashed box.</summary>
    public sealed record Unknown(string Type, string Text) : Block { public override string Kind => "unknown"; }

    /// <summary>The types <see cref="Parse"/> draws as designed blocks.</summary>
    public static readonly IReadOnlyList<string> Types = ["parts", "steps", "checklist", "callout", "scope", "files", "api", "repro", "compare", "links"];

    /// <summary>A short line before a list, under this many characters and without end punctuation, is a heading.</summary>
    public const int HeadingMax = 48;

    /// <summary>The blocks of <paramref name="text"/>, in order; [] for none. Never throws.</summary>
    public static IReadOnlyList<Block> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        try { return Read(text); }
        catch { return [new Paragraph(text.Trim())]; } // a parser bug must never break the page
    }

    /// <summary>How many Crew blocks (designed ones, unknown types included) the text has.</summary>
    public static int CrewBlockCount(IReadOnlyList<Block> blocks) =>
        blocks.Count(b => b is Parts or Steps or Callout or Scope or Files or Endpoints or Repro or Compare or Links or Unknown
            || b is Checklist { Title: not null });

    private static List<Block> Read(string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var blocks = new List<Block>();
        var para = new List<string>();
        List<string>? bullets = null, numbers = null;
        List<Check>? checks = null;

        void Flush()
        {
            if (para.Count > 0) { blocks.Add(new Paragraph(string.Join("\n", para))); para.Clear(); }
            if (bullets is not null) { blocks.Add(new Bullets(bullets)); bullets = null; }
            if (numbers is not null) { blocks.Add(new Numbers(numbers)); numbers = null; }
            if (checks is not null) { blocks.Add(new Checklist(null, checks)); checks = null; }
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.Trim();

            if (Opening().Match(trimmed) is { Success: true } open)
            {
                Flush();
                var body = new List<string>();
                var start = i + 1;
                for (i++; i < lines.Length && lines[i].Trim() != ":::"; i++) body.Add(lines[i]);
                blocks.Add(CrewBlock(open.Groups["type"].Value.ToLowerInvariant(), Attributes(open.Groups["attrs"].Value), body, start));
                continue;
            }
            if (BoxOpening().IsMatch(trimmed))
            {
                // Up to its own ":::" (a panel inside an expand closes first); blank lines inside stay in it.
                Flush();
                var box = new List<string> { line };
                var depth = 1;
                for (i++; i < lines.Length; i++)
                {
                    box.Add(lines[i]);
                    var t = lines[i].Trim();
                    if (BoxOpening().IsMatch(t)) depth++;
                    else if (t == ":::" && --depth == 0) break;
                }
                blocks.Add(new Box(string.Join("\n", box)));
                continue;
            }
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                Flush();
                var code = new List<string> { line };
                for (i++; i < lines.Length; i++)
                {
                    code.Add(lines[i]);
                    if (lines[i].Trim().StartsWith("```", StringComparison.Ordinal)) break;
                }
                blocks.Add(new Code(string.Join("\n", code)));
                continue;
            }
            if (trimmed.Length == 0) { Flush(); continue; }
            if (HeadingLine().Match(trimmed) is { Success: true } h)
            {
                Flush();
                blocks.Add(new Heading(h.Groups[1].Length, h.Groups[2].Value.Trim()));
                continue;
            }
            if (CheckLine().Match(trimmed) is { Success: true } c)
            {
                if (checks is null) Flush();
                (checks ??= []).Add(new Check(c.Groups[1].Value.Trim().Length > 0, c.Groups[2].Value.Trim(), i));
                continue;
            }
            if (BulletLine().Match(trimmed) is { Success: true } b)
            {
                if (bullets is null) Flush();
                (bullets ??= []).Add(b.Groups[1].Value.Trim());
                continue;
            }
            if (NumberLine().Match(trimmed) is { Success: true } n)
            {
                if (numbers is null) Flush();
                (numbers ??= []).Add(n.Groups[1].Value.Trim());
                continue;
            }
            if (bullets is not null || numbers is not null || checks is not null) Flush();
            para.Add(trimmed);
        }
        Flush();

        // A short one-line paragraph right before a list reads as its heading ("Initial Scope"), and so does a short
        // line that is all bold ("**Description**"): how people write headings in Jira's editor.
        for (var k = 0; k < blocks.Count; k++)
            if (blocks[k] is Paragraph p && !p.Text.Contains('\n') && p.Text.Length < HeadingMax
                && ((k + 1 < blocks.Count && !EndPunctuation().IsMatch(p.Text) && blocks[k + 1] is Bullets or Numbers or Checklist)
                    || BoldLine().IsMatch(p.Text)))
                blocks[k] = new Heading(3, p.Text);
        return blocks;
    }

    private static Dictionary<string, string> Attributes(string text)
    {
        var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Attribute().Matches(text))
            attrs[m.Groups["key"].Value] = m.Groups["quoted"].Success ? m.Groups["quoted"].Value : m.Groups["plain"].Value;
        return attrs;
    }

    /// <param name="start">The line of the text <paramref name="body"/> starts at (checklist items keep their lines).</param>
    private static Block CrewBlock(string type, Dictionary<string, string> attrs, List<string> body, int start)
    {
        // Lines with words; blank ones only part a callout's paragraphs.
        var lines = body.Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        string? Attr(string key) => attrs.TryGetValue(key, out var v) && v.Trim().Length > 0 ? v.Trim() : null;
        switch (type)
        {
            case "parts":
                return new Parts(lines.Select(l => SplitNote(StripMarker(l))).ToList());
            case "steps":
                return new Steps(lines.Select(l => SplitNote(StripMarker(l))).ToList());
            case "checklist":
                return new Checklist(Attr("title"), body.Select((l, k) => (Text: l.Trim(), Line: start + k)).Where(l => l.Text.Length > 0)
                    .Select(l => CheckLine().Match(l.Text) is { Success: true } c
                        ? new Check(c.Groups[1].Value.Trim().Length > 0, c.Groups[2].Value.Trim(), l.Line)
                        : new Check(false, StripMarker(l.Text), l.Line)).ToList());
            case "callout":
            {
                var tone = Attr("tone")?.ToLowerInvariant() switch
                {
                    "warn" or "warning" => "warn",
                    "decision" => "decision",
                    "risk" => "risk",
                    _ => "info",
                };
                var paragraphs = string.Join("\n", body.Select(l => l.Trim())).Trim();
                return new Callout(tone, Attr("title"), Regex.Replace(paragraphs, @"\n{3,}", "\n\n"));
            }
            case "scope":
            {
                List<string> inside = [], outside = [], extra = [];
                foreach (var l in lines.Select(StripMarker))
                    if (Prefixed(l, "in") is { } v) inside.Add(v);
                    else if (Prefixed(l, "out") is { } o) outside.Add(o);
                    else extra.Add(l);
                return new Scope(inside, outside, extra);
            }
            case "files":
                return new Files(lines.Select(l =>
                {
                    var (title, note) = SplitNote(StripMarker(l));
                    var colon = title.IndexOf(':');
                    // "repo:path"; a drive letter ("C:\…") or a path with no repo keeps the whole text as the path.
                    return colon > 1 && !title[..colon].Contains('/') && !title[..colon].Contains('\\') && !title[..colon].Contains(' ')
                        ? new FileRef(title[..colon], title[(colon + 1)..].Trim(), note)
                        : new FileRef(null, title, note);
                }).ToList());
            case "api":
                return new Endpoints(lines.Select(l =>
                {
                    var (title, note) = SplitNote(StripMarker(l));
                    return Method().Match(title) is { Success: true } m
                        ? new Endpoint(m.Groups[1].Value.ToUpperInvariant(), m.Groups[2].Value.Trim(), note)
                        : new Endpoint(null, title, note);
                }).ToList());
            case "repro":
            {
                List<string> steps = [], extra = [];
                string? expected = null, actual = null;
                foreach (var l in lines)
                    if (Prefixed(l, "expected") is { } e) expected = e;
                    else if (Prefixed(l, "actual") is { } a) actual = a;
                    else if (NumberLine().Match(l) is { Success: true } n) steps.Add(n.Groups[1].Value.Trim());
                    else if (BulletLine().Match(l) is { Success: true } b) steps.Add(b.Groups[1].Value.Trim());
                    else extra.Add(l);
                return new Repro(Attr("env"), steps, expected, actual, extra);
            }
            case "compare":
            {
                List<string> left = [], right = [], extra = [];
                foreach (var l in lines.Select(StripMarker))
                    if (Prefixed(l, "left") is { } v) left.Add(v);
                    else if (Prefixed(l, "right") is { } r) right.Add(r);
                    else extra.Add(l);
                return new Compare(Attr("left") ?? "Before", Attr("right") ?? "After", left, right, extra);
            }
            case "links":
                return new Links(lines.Select(l =>
                {
                    var (title, note) = SplitNote(StripMarker(l));
                    return IssueKey().Match(title) is { Success: true } k && k.Index == 0
                        ? new IssueLink(k.Value.ToUpperInvariant(), note ?? (title.Length > k.Length ? title[k.Length..].Trim() : null))
                        : new IssueLink(null, l);
                }).ToList());
            default:
                return new Unknown(type, string.Join("\n", body).Trim());
        }
    }

    /// <summary>
    /// <paramref name="text"/> with the checklist item on <paramref name="line"/> (<see cref="Check.Line"/>) ticked or
    /// cleared: "- [ ] x" ↔ "- [x] x", and an item written without a box ("- x" in a checklist block) gets one. Lines end
    /// in "\n" after. Null when there is no such line, or it is blank or a block's ":::" line (the text changed since it was read).
    /// </summary>
    public static string? SetCheck(string text, int line, bool done)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        if (line < 0 || line >= lines.Length) return null;
        var l = lines[line];
        var trimmed = l.Trim();
        if (trimmed.Length == 0 || trimmed == ":::" || Opening().IsMatch(trimmed)) return null;
        var indent = l[..(l.Length - l.TrimStart().Length)];
        var box = done ? "[x]" : "[ ]";
        lines[line] = CheckLine().Match(trimmed) is { Success: true } c
            ? $"{indent}{trimmed[0]} {box} {c.Groups[2].Value.Trim()}"
            : $"{indent}- {box} {StripMarker(trimmed)}";
        return string.Join("\n", lines);
    }

    /// <summary>"Title — note" (an em or en dash, or a hyphen with spaces around it); the note is null when there's none.</summary>
    public static Item SplitNote(string line)
    {
        var m = NoteDash().Match(line);
        if (!m.Success) return new Item(line.Trim(), null);
        var note = line[(m.Index + m.Length)..].Trim();
        return new Item(line[..m.Index].Trim(), note.Length == 0 ? null : note);
    }

    /// <summary>The line without its "- ", "* " or "1. " marker.</summary>
    private static string StripMarker(string line) =>
        BulletLine().Match(line) is { Success: true } b ? b.Groups[1].Value.Trim()
        : NumberLine().Match(line) is { Success: true } n ? n.Groups[1].Value.Trim()
        : line.Trim();

    /// <summary>"in: x" → "x" (case ignored), else null.</summary>
    private static string? Prefixed(string line, string word) =>
        line.Length > word.Length && line.StartsWith(word, StringComparison.OrdinalIgnoreCase) && line[word.Length] == ':'
            ? line[(word.Length + 1)..].Trim()
            : null;

    [GeneratedRegex(@"^:::crew(?:\s+(?<type>[A-Za-z][\w-]*)?(?<attrs>.*))?$")]
    private static partial Regex Opening();

    [GeneratedRegex(@"(?<key>[A-Za-z][\w-]*)=(?:""(?<quoted>[^""]*)""|(?<plain>\S+))")]
    private static partial Regex Attribute();

    [GeneratedRegex(@"^(#{1,6})\s+(.+)$")]
    private static partial Regex HeadingLine();

    [GeneratedRegex(@"^:::(?:panel|expand)(?:\s.*)?$")]
    private static partial Regex BoxOpening();

    [GeneratedRegex(@"^\*\*[^*\n]+\*\*$")]
    private static partial Regex BoldLine();

    [GeneratedRegex(@"^[-*]\s+\[([ xX]?)\]\s*(.*)$")]
    private static partial Regex CheckLine();

    [GeneratedRegex(@"^[-*•]\s+(.*)$")]
    private static partial Regex BulletLine();

    [GeneratedRegex(@"^\d{1,3}[.)]\s+(.*)$")]
    private static partial Regex NumberLine();

    [GeneratedRegex(@"[.:;,!?…]$")]
    private static partial Regex EndPunctuation();

    [GeneratedRegex(@"\s+[—–-]\s+")]
    private static partial Regex NoteDash();

    [GeneratedRegex(@"^(GET|POST|PUT|PATCH|DELETE|HEAD|OPTIONS)\s+(\S.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex Method();

    [GeneratedRegex(@"[A-Za-z][A-Za-z0-9]+-\d+")]
    private static partial Regex IssueKey();
}
