using Crew.App.Services;
using Crew.Core.Jira;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>Jira text and AI answers (Crew's Markup) as WinUI blocks, shared by the issue page, side panel, report overviews and the agent conversations.</summary>
public static class RichText
{
    /// <summary>How many unnamed pictures and files the pieces drawn so far have taken (see Render's cursor).</summary>
    public sealed class Cursor
    {
        public int Image;
        public int File;
    }

    /// <summary>
    /// The attachments a text (a description, a comment) refers to, gathered while it is drawn with
    /// <see cref="Render"/>: the text shows a small reference where each one is, and <see cref="Row"/> shows them all
    /// together under it, once each, in the order the text names them.
    /// </summary>
    public sealed class References(Action<string>? onError, string? issueKey)
    {
        private readonly List<Crew.Core.Jira.JiraAttachment> _files = [];
        public IReadOnlyList<Crew.Core.Jira.JiraAttachment> Files => _files;

        public void Add(Crew.Core.Jira.JiraAttachment file)
        {
            if (_files.All(f => f.Id != file.Id)) _files.Add(file);
        }

        /// <summary>A reference's click: a picture opens Crew's viewer over the row's pictures, a file opens.</summary>
        public async void Open(Crew.Core.Jira.JiraAttachment file)
        {
            var pictures = _files.Where(f => Images.IsImage(f.FileName)).ToList();
            if (pictures.FindIndex(f => f.Id == file.Id) is var at and >= 0) { ImageViewer.Show(pictures, at, issueKey); return; }
            try { await Images.OpenAttachmentAsync(file); }
            catch (Exception ex) { onError?.Invoke("Couldn't open " + file.FileName + ": " + ex.Message); }
        }

        /// <summary>"Attachments · n" and their cards; null when the text has none.</summary>
        public UIElement? Row() => _files.Count == 0 ? null : new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(0, 4, 0, 0),
            Children = { DescriptionView.Caps($"Attachments · {_files.Count}", Crew.App.Services.Theme.Current.Text3), Strip(_files, onError, issueKey) },
        };
    }

    private static (string Names, System.Text.RegularExpressions.Regex? Rx) _mentions = ("", null);

    /// <summary>
    /// "@" + a team member's (or your) Jira name: how Jira mentions read in comment text. Longest names first, so
    /// "@Ahmad Hammoud" isn't cut to "@Ahmad". Rebuilt only when the team changes. Null with no team.
    /// </summary>
    private static System.Text.RegularExpressions.Regex? MentionPattern()
    {
        var s = AppHost.Instance.Settings;
        var names = s.Team.Select(m => m.DisplayName).Append(s.MyDisplayName)
            .OfType<string>().Where(n => n.Trim().Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(n => n.Length).ToList();
        var key = string.Join("\n", names);
        if (key == _mentions.Names) return _mentions.Rx;
        var rx = names.Count == 0 ? null : new System.Text.RegularExpressions.Regex(
            @"(?<![\w@])@(?:" + string.Join("|", names.Select(System.Text.RegularExpressions.Regex.Escape)) + @")(?![\w.])",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        _mentions = (key, rx);
        return rx;
    }

    /// <summary>
    /// Comment or description text (Crew's Markup, read from Jira's formatting) as WinUI blocks: paragraphs, headings,
    /// bullet/numbered/task lists, quotes, rules, tables, panels, expands and code blocks; bold, italic, strikethrough,
    /// underline, links and `inline code` in a monospace font.
    /// Each "[image: name]" becomes a link that opens the attachment in the OS image viewer; images with no
    /// name take <paramref name="unnamed"/> in order. Images with no matching attachment stay as plain text.
    /// </summary>
    /// <param name="onError">Told when an attachment can't be opened (e.g. shown in a hint line).</param>
    /// <param name="unnamedFiles">Attached files (not pictures) for "[file]" tokens with no name, in order.</param>
    /// <param name="highlight">Colour the important items (a description): bold, upper-case phrases, warning words, issue keys.</param>
    /// <param name="refs">
    /// Draw each picture and file as a small reference in the text (a click opens it) and gather them in
    /// <paramref name="refs"/>, for the caller to show together under the text (<see cref="References.Row"/>).
    /// </param>
    /// <param name="cursor">
    /// Where the unnamed pictures and files are up to, when one text is drawn in pieces (a description between its
    /// Crew blocks): each piece takes the next ones, not the first ones again.
    /// </param>
    /// <param name="whole">
    /// An AI answer: its paragraphs, headings and lists are one text, so a selection can run across them.
    /// </param>
    /// <param name="codeLinks">
    /// For inline code: what a click on it does (open the file it names at its line), or null when it's only code.
    /// </param>
    public static StackPanel Render(string text, IReadOnlyList<Crew.Core.Jira.JiraAttachment> attachments, IReadOnlyList<Crew.Core.Jira.JiraAttachment> unnamed, Action<string>? onError = null,
        IReadOnlyList<Crew.Core.Jira.JiraAttachment>? unnamedFiles = null, string? issueKey = null, Cursor? cursor = null, bool highlight = false, References? refs = null,
        bool whole = false, Func<string, Action?>? codeLinks = null)
    {
        var panel = new StackPanel { Spacing = 8 };
        // Jira's editor leaves paragraphs holding only invisible characters (zero-width space, joiners, BOM). They
        // aren't whitespace, so each became a full empty line: a tall blank space under pictures.
        text = System.Text.RegularExpressions.Regex.Replace(text, "[​-‍⁠﻿­]", "");
        var cur = cursor ?? new Cursor();
        var mono = new FontFamily("Cascadia Mono, Consolas");

        TextBlock Block()
        {
            var b = Text("", "BodyTextBlockStyle");
            // Text("") leaves one empty run inside: the block then never looked empty, so every paragraph began with
            // a blank line and an "empty" block was added after each row of pictures (the tall gap below them).
            b.Inlines.Clear();
            b.IsTextSelectionEnabled = true;
            return b;
        }

        // The attachment an "[image: …]" / "[file: …]" token stands for (by name; unnamed ones in order).
        (Crew.Core.Jira.JiraAttachment? File, string Name) Resolve(System.Text.RegularExpressions.Match m, bool image)
        {
            var name = m.Groups["name"].Value.Trim();
            var file = name.Length > 0
                ? attachments.LastOrDefault(a => a.FileName.Equals(name, StringComparison.OrdinalIgnoreCase))
                : image ? (cur.Image < unnamed.Count ? unnamed[cur.Image++] : null)
                : (unnamedFiles is not null && cur.File < unnamedFiles.Count ? unnamedFiles[cur.File++] : null);
            if (name.Length == 0 && file is not null) name = file.FileName;
            return (file, name);
        }

        // In order, without tokens that overlap an earlier one (e.g. "[image: [file]" matches both patterns).
        static IEnumerable<(System.Text.RegularExpressions.Match M, bool Image)> Tokens(string s)
        {
            var end = 0;
            foreach (var t in Crew.Core.Jira.Adf.ImageTokens.Matches(s).Select(m => (m, true))
                .Concat(Crew.Core.Jira.Adf.FileTokens.Matches(s).Select(m => (m, false)))
                .OrderBy(x => x.Item1.Index))
            {
                if (t.Item1.Index < end) continue;
                end = t.Item1.Index + t.Item1.Length;
                yield return t;
            }
        }

        // A line that is only attachments (how Jira places pasted images and files): shown as previews, like Jira.
        bool MediaLine(string line)
        {
            if (whole) return false; // an answer has no attachments
            if (refs is not null) return false; // references stay in the text; the cards go under it
            var rest = line;
            foreach (var (m, _) in Tokens(line).Reverse()) rest = rest.Remove(m.Index, m.Length);
            return Tokens(line).Any() && rest.Trim().Length == 0;
        }

        // Attachments that follow each other (across lines and paragraphs) share one wrapping row of cards;
        // any text in between starts a new row.
        UIElementCollection? strip = null;
        List<Crew.Core.Jira.JiraAttachment> gallery = []; // the row's pictures: the viewer steps through them
        void Media(string line)
        {
            if (strip is null)
            {
                gallery = [];
                var wrap = new VariableSizedWrapGrid
                {
                    Orientation = Orientation.Horizontal,
                    ItemWidth = CardWidth + 10,
                    ItemHeight = CardHeight + 10,
                };
                strip = wrap.Children;
                panel.Children.Add(wrap);
            }
            foreach (var (m, image) in Tokens(line))
            {
                var (file, name) = Resolve(m, image);
                strip.Add(file is null
                    ? MissingCard(name.Length > 0 ? name : image ? "image" : "file", image)
                    : image || Images.IsImage(file.FileName) ? ImageCard(file, onError, gallery, issueKey) : FileCard(file, onError));
            }
        }

        // Plain text with image tokens turned into links.
        void AddText(InlineCollection into, string s, bool bold)
        {
            var last = 0;
            foreach (var (m, image) in Tokens(s))
            {
                if (m.Index < last) continue;
                if (m.Index > last) AddPlain(into, s[last..m.Index], bold);
                last = m.Index + m.Length;
                var (file, name) = Resolve(m, image);
                if (refs is not null)
                {
                    into.Add(Reference(file, name.Length > 0 ? name : image ? "image" : "file", image || (file is not null && Images.IsImage(file.FileName))));
                    continue;
                }
                var label = (image ? "\U0001F5BC " : "\U0001F4CE ") + (name.Length > 0 ? name : image ? "image" : "file");
                if (file is null)
                {
                    into.Add(new Run { Text = label, Foreground = Brush("TextFillColorSecondaryBrush") });
                    continue;
                }
                var link = new Hyperlink { UnderlineStyle = UnderlineStyle.None };
                link.Inlines.Add(new Run { Text = label });
                link.Click += async (_, _) =>
                {
                    try { await Images.OpenAttachmentAsync(file); }
                    catch (Exception ex) { onError?.Invoke("Couldn't open " + file.FileName + ": " + ex.Message); }
                };
                into.Add(link);
            }
            if (last < s.Length) AddPlain(into, s[last..], bold);
        }

        // A picture or file named in the text, with the cards under it (refs): its icon and name, in the accent
        // colour; a click opens it. One Jira didn't list stays greyed.
        Inline Reference(Crew.Core.Jira.JiraAttachment? file, string name, bool picture)
        {
            var shown = name.Length > 36 ? name[..16] + "…" + name[^16..] : name;
            Run Icon() => new() { Text = picture ? "\uEB9F" : "\uE8A5", FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 12 };
            if (file is null)
            {
                var span = new Span { Foreground = Crew.App.Services.Theme.B(Crew.App.Services.Theme.Current.Text3) };
                span.Inlines.Add(Icon());
                span.Inlines.Add(new Run { Text = " " + shown });
                return span;
            }
            refs!.Add(file);
            var link = new Hyperlink { UnderlineStyle = UnderlineStyle.None, Foreground = Crew.App.Services.Theme.B(Crew.App.Services.Theme.Current.AccentText) };
            link.Inlines.Add(Icon());
            link.Inlines.Add(new Run { Text = " " + shown, FontWeight = FontWeights.SemiBold });
            link.Click += (_, _) => refs.Open(file);
            return link;
        }

        // Tagged people ("@Ahmad Hammoud", "@mohamad.hammoud") stand out in the accent colour.
        void AddPlain(InlineCollection into, string s, bool bold)
        {
            var last = 0;
            if (MentionPattern() is { } rx)
                foreach (System.Text.RegularExpressions.Match m in rx.Matches(s))
                {
                    if (m.Index > last) AddLinks(into, s[last..m.Index], bold);
                    into.Add(new Run { Text = m.Value, FontWeight = FontWeights.SemiBold, Foreground = Brush("AccentTextFillColorPrimaryBrush") });
                    last = m.Index + m.Length;
                }
            if (last < s.Length) AddLinks(into, s[last..], bold);
        }

        // Text with web addresses (e.g. a Discord invite) as clickable links.
        void AddLinks(InlineCollection into, string s, bool bold)
        {
            var weight = bold ? FontWeights.SemiBold : FontWeights.Normal;
            var last = 0;
            foreach (System.Text.RegularExpressions.Match u in Markup.WebAddress.Matches(s))
            {
                if (u.Index > last) AddWords(into, s[last..u.Index], bold);
                last = u.Index + u.Length;
                if (!Uri.TryCreate(u.Value, UriKind.Absolute, out var uri)) { into.Add(new Run { Text = u.Value, FontWeight = weight }); continue; }
                var link = new Hyperlink { UnderlineStyle = UnderlineStyle.None };
                link.Inlines.Add(new Run { Text = u.Value, FontWeight = weight });
                link.Click += async (_, _) => await OpenLinkAsync(uri);
                into.Add(link);
            }
            if (last < s.Length) AddWords(into, s[last..], bold);
        }

        // Plain words. Highlighted (a description): bold in the accent colour, and the important items TextHighlights
        // finds (upper-case phrases and warning words in amber, issue keys in the accent colour).
        void AddWords(InlineCollection into, string s, bool bold)
        {
            var weight = bold ? FontWeights.SemiBold : FontWeights.Normal;
            if (!highlight) { into.Add(new Run { Text = s, FontWeight = weight }); return; }
            var accent = Crew.App.Services.Theme.B(Crew.App.Services.Theme.Current.AccentText);
            var warn = Crew.App.Services.Theme.B(Crew.App.Services.Theme.TextOn(Crew.App.Services.Theme.Current.Warning));
            Run Plain(string t) => bold ? new Run { Text = t, FontWeight = weight, Foreground = accent } : new Run { Text = t, FontWeight = weight };
            var last = 0;
            foreach (var h in Crew.Core.Issues.TextHighlights.Find(s))
            {
                if (h.Start > last) into.Add(Plain(s[last..h.Start]));
                into.Add(new Run
                {
                    Text = s.Substring(h.Start, h.Length),
                    FontWeight = FontWeights.SemiBold,
                    Foreground = h.Kind == Crew.Core.Issues.TextHighlights.Kind.Key ? accent : warn,
                });
                last = h.Start + h.Length;
            }
            if (last < s.Length) into.Add(Plain(s[last..]));
        }

        void AddLine(InlineCollection into, string line)
        {
            foreach (var part in Markup.Inlines(line))
            {
                // Italic, strikethrough and underline wrap the run's own pieces (mentions, links, highlights).
                var target = into;
                if (part.Has(Markup.Style.Italic) || part.Has(Markup.Style.Strike) || part.Has(Markup.Style.Underline))
                {
                    var span = new Span();
                    if (part.Has(Markup.Style.Italic)) span.FontStyle = Windows.UI.Text.FontStyle.Italic;
                    var lines = Windows.UI.Text.TextDecorations.None;
                    if (part.Has(Markup.Style.Strike)) lines |= Windows.UI.Text.TextDecorations.Strikethrough;
                    if (part.Has(Markup.Style.Underline)) lines |= Windows.UI.Text.TextDecorations.Underline;
                    span.TextDecorations = lines;
                    into.Add(span);
                    target = span.Inlines;
                }
                if (part.Href is { } href)
                {
                    // [text](address): the text, opening the address (an issue's address opens it in Crew).
                    var link = new Hyperlink { UnderlineStyle = UnderlineStyle.None };
                    var run = new Run { Text = part.Text, FontWeight = part.Has(Markup.Style.Bold) ? FontWeights.SemiBold : FontWeights.Normal };
                    if (part.Has(Markup.Style.Code)) run.FontFamily = mono;
                    link.Inlines.Add(run);
                    if (Uri.TryCreate(href, UriKind.Absolute, out var uri)) link.Click += async (_, _) => await OpenLinkAsync(uri);
                    target.Add(link);
                    continue;
                }
                if (part.Has(Markup.Style.Code) && codeLinks?.Invoke(part.Text) is { } open)
                {
                    // A file of the repo (`app/main.py:42`): opens it at that line, underlined so it reads as a link.
                    var link = new Hyperlink { UnderlineStyle = UnderlineStyle.Single, Foreground = Theme.B(Theme.Current.AccentText) };
                    link.Inlines.Add(new Run { Text = part.Text, FontFamily = mono });
                    link.Click += (_, _) => open();
                    target.Add(link);
                }
                else if (part.Has(Markup.Style.Code))
                    target.Add(new Run { Text = part.Text, FontFamily = mono, Foreground = Brush("AccentTextFillColorPrimaryBrush") });
                else AddText(target, part.Text, part.Has(Markup.Style.Bold));
            }
        }

        // whole: the text so far that the next paragraph, heading or list joins; anything else drawn in between ends it.
        RichTextBlock? flow = null;
        Paragraph Flow(string? marker = null, bool next = false)
        {
            if (flow is null || !ReferenceEquals(panel.Children[^1], flow))
                panel.Children.Add(flow = new RichTextBlock { FontSize = 14, LineHeight = 21, Foreground = Theme.B(Theme.Current.Text1), TextWrapping = TextWrapping.Wrap });
            var para = new Paragraph { Margin = new Thickness(marker is null ? 0 : 22, flow.Blocks.Count == 0 ? 0 : next ? 2 : 8, 0, 0) };
            if (marker is not null)
            {
                // The marker hangs left of the item, so its wrapped lines start under its words.
                var mark = new TextBlock { Text = marker, FontSize = 14 };
                mark.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                para.TextIndent = -(mark.DesiredSize.Width + 7); // 7: the en space after it
                para.Inlines.Add(new Run { Text = marker + "\u2002", Foreground = Theme.B(Theme.Current.Text2) });
            }
            flow.Blocks.Add(para);
            return para;
        }

        UIElement ListItem(string marker, string item) => ListRow(Text(marker, "BodyTextBlockStyle", "TextFillColorSecondaryBrush"), item);

        UIElement ListRow(FrameworkElement marker, string item, bool done = false)
        {
            var row = new Grid { ColumnSpacing = 8, Margin = new Thickness(4, 0, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var body = Block();
            AddLine(body.Inlines, item);
            if (done) body.Foreground = Theme.B(Theme.Current.Text3); // a ticked task reads as finished
            Grid.SetColumn(body, 1);
            row.Children.Add(marker);
            row.Children.Add(body);
            return row;
        }

        // A panel's colour and icon by Jira's panel type.
        (string Tint, string Glyph) PanelLook(string type) => type switch
        {
            "warning" => (Theme.Current.Warning, "\uE7BA"),
            "error" => (Theme.Current.Critical, "\uEA39"),
            "success" => (Theme.Current.Success, "\uE73E"),
            "note" => (Theme.Current.Review, "\uE70B"),
            _ => (Theme.Current.Info, "\uE946"),
        };

        // A piece of Markup inside a panel or an expand: drawn the same way, taking the pictures in turn.
        StackPanel Inner(string inner) => Render(inner, attachments, unnamed, onError, unnamedFiles, issueKey, cur, highlight, refs, whole);

        foreach (var block in Markup.Parse(text))
        {
            switch (block)
            {
                case Markup.Paragraph p when whole:
                    var said = Flow();
                    for (var i = 0; i < p.Lines.Count; i++)
                    {
                        if (i > 0) said.Inlines.Add(new LineBreak());
                        AddLine(said.Inlines, p.Lines[i]);
                    }
                    break;
                case Markup.BulletList l when whole:
                    for (var i = 0; i < l.Items.Count; i++) AddLine(Flow("•", next: i > 0).Inlines, l.Items[i]);
                    break;
                case Markup.OrderedList l when whole:
                    for (var i = 0; i < l.Items.Count; i++) AddLine(Flow(l.Start + i + ".", next: i > 0).Inlines, l.Items[i]);
                    break;
                case Markup.Heading h when whole:
                    var title = Flow();
                    title.FontWeight = FontWeights.SemiBold;
                    title.FontSize = h.Level <= 1 ? 18 : h.Level == 2 ? 16 : 14.5;
                    AddLine(title.Inlines, h.Text);
                    break;
                case Markup.Paragraph p:
                    var tb = Block();
                    foreach (var line in p.Lines)
                    {
                        if (MediaLine(line))
                        {
                            if (tb.Inlines.Count > 0) { panel.Children.Add(tb); tb = Block(); }
                            Media(line);
                            continue;
                        }
                        // A line that shows nothing (only spaces or invisible characters) adds no empty line: Jira's
                        // text had several, each a blank line in the description (a tall gap under pictures).
                        var before = tb.Inlines.Count;
                        if (before > 0) tb.Inlines.Add(new LineBreak());
                        AddLine(tb.Inlines, line);
                        if (Blank(tb.Inlines.Skip(before)))
                        {
                            while (tb.Inlines.Count > before) tb.Inlines.RemoveAt(tb.Inlines.Count - 1);
                            continue;
                        }
                        strip = null;
                    }
                    if (tb.Inlines.Count > 0) panel.Children.Add(tb);
                    break;
                case Markup.BulletList l:
                    strip = null;
                    var bullets = new StackPanel { Spacing = 2 };
                    foreach (var item in l.Items) bullets.Children.Add(ListItem("•", item));
                    panel.Children.Add(bullets);
                    break;
                case Markup.OrderedList l:
                    strip = null;
                    var numbers = new StackPanel { Spacing = 2 };
                    for (var i = 0; i < l.Items.Count; i++) numbers.Children.Add(ListItem(l.Start + i + ".", l.Items[i]));
                    panel.Children.Add(numbers);
                    break;
                case Markup.Heading h:
                    strip = null;
                    var head = Block();
                    head.FontWeight = FontWeights.SemiBold;
                    head.FontSize = h.Level <= 1 ? 18 : h.Level == 2 ? 16 : 14.5;
                    head.Margin = new Thickness(0, 4, 0, 0);
                    AddLine(head.Inlines, h.Text);
                    panel.Children.Add(head);
                    break;
                case Markup.Quote q:
                    strip = null;
                    var quoted = Block();
                    quoted.Foreground = Theme.B(Theme.Current.Text2);
                    for (var i = 0; i < q.Lines.Count; i++)
                    {
                        if (i > 0) quoted.Inlines.Add(new LineBreak());
                        AddLine(quoted.Inlines, q.Lines[i]);
                    }
                    panel.Children.Add(new Border { BorderBrush = Theme.B(Theme.Current.Border), BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(12, 2, 0, 2), Child = quoted });
                    break;
                case Markup.Rule:
                    strip = null;
                    panel.Children.Add(new Border { Height = 1, Background = Theme.B(Theme.Current.Border), Margin = new Thickness(0, 4, 0, 4) });
                    break;
                case Markup.TaskList t:
                    strip = null;
                    var tasks = new StackPanel { Spacing = 2 };
                    foreach (var item in t.Items)
                    {
                        var box = new FontIcon
                        {
                            Glyph = item.Done ? "\uE73A" : "\uE739", // ticked box / empty box
                            FontSize = 14,
                            Foreground = Theme.B(item.Done ? Theme.Current.AccentText : Theme.Current.Text3),
                            VerticalAlignment = VerticalAlignment.Top,
                            Margin = new Thickness(0, 3, 0, 0),
                        };
                        tasks.Children.Add(ListRow(box, item.Text, item.Done));
                    }
                    panel.Children.Add(tasks);
                    break;
                case Markup.Table t when t.Rows.Count > 0:
                    strip = null;
                    var columns = t.Rows.Max(r => r.Count);
                    var table = new Grid();
                    for (var c = 0; c < columns; c++) table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    for (var r = 0; r < t.Rows.Count; r++)
                    {
                        table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                        var isHead = t.Header && r == 0;
                        for (var c = 0; c < columns; c++)
                        {
                            var cellText = Block();
                            if (isHead) cellText.FontWeight = FontWeights.SemiBold;
                            if (c < t.Rows[r].Count) AddLine(cellText.Inlines, t.Rows[r][c]);
                            var cell = new Border
                            {
                                BorderBrush = Theme.B(Theme.Current.Border),
                                BorderThickness = new Thickness(c == 0 ? 1 : 0, r == 0 ? 1 : 0, 1, 1), // shared lines, drawn once
                                Background = isHead ? Theme.B(Theme.Current.Card2) : null,
                                Padding = new Thickness(10, 6, 10, 6),
                                Child = cellText,
                            };
                            Grid.SetRow(cell, r);
                            Grid.SetColumn(cell, c);
                            table.Children.Add(cell);
                        }
                    }
                    panel.Children.Add(table);
                    break;
                case Markup.Panel box:
                    strip = null;
                    var (tint, glyph) = PanelLook(box.Type);
                    var boxGrid = new Grid { ColumnSpacing = 10 };
                    boxGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    boxGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    boxGrid.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14, Foreground = Theme.B(Theme.TextOn(tint)), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0) });
                    var boxBody = Inner(box.Text);
                    Grid.SetColumn(boxBody, 1);
                    boxGrid.Children.Add(boxBody);
                    panel.Children.Add(new Border
                    {
                        Background = Theme.Soft(tint),
                        BorderBrush = Theme.B(tint, 0x55),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(12, 10, 12, 10),
                        Child = boxGrid,
                    });
                    break;
                case Markup.Expand e:
                {
                    // Closed, like Jira: the title with a chevron; a click opens or closes what's inside.
                    strip = null;
                    var chevron = new FontIcon { Glyph = "\uE76C", FontSize = 10, Foreground = Theme.B(Theme.Current.Text2), VerticalAlignment = VerticalAlignment.Center };
                    var titleText = new TextBlock { Text = e.Title.Length > 0 ? e.Title : "Details", FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
                    var titleRow = new Border
                    {
                        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(6, 4, 6, 4),
                        Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { chevron, titleText } },
                    };
                    var inside = Inner(e.Text);
                    inside.Margin = new Thickness(24, 4, 6, 6);
                    inside.Visibility = Visibility.Collapsed;
                    Pressable(titleRow, () =>
                    {
                        var open = inside.Visibility == Visibility.Collapsed;
                        inside.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                        chevron.Glyph = open ? "\uE70D" : "\uE76C";
                    });
                    panel.Children.Add(new Border
                    {
                        BorderBrush = Theme.B(Theme.Current.Border),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(4),
                        Child = new StackPanel { Children = { titleRow, inside } },
                    });
                    break;
                }
                case Markup.CodeBlock c:
                    strip = null;
                    var code = new TextBlock { Text = c.Text, FontFamily = mono, FontSize = 13, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.NoWrap };
                    panel.Children.Add(new Border
                    {
                        Background = Brush("CrewChipBackground"),
                        CornerRadius = new CornerRadius(6),
                        Child = new Grid
                        {
                            Children =
                            {
                                new ScrollViewer
                                {
                                    // Room on the right for Copy, so it never covers the end of a short line.
                                    Padding = new Thickness(12, 8, 40, 8),
                                    Content = code,
                                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                                    HorizontalScrollMode = ScrollMode.Auto,
                                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                                    VerticalScrollMode = ScrollMode.Disabled,
                                },
                                CopyCode(c.Text),
                            },
                        },
                    });
                    break;
            }
        }
        return panel;
    }

    /// <summary>
    /// A code block's Copy, in its top right corner: copies the code as it is (no fences), and shows a tick for a moment.
    /// </summary>
    private static Button CopyCode(string text)
    {
        var icon = new FontIcon { Glyph = "\uE8C8", FontSize = 13 };
        var copy = IconButton(icon, "Copy");
        copy.Width = copy.Height = 28;
        copy.Margin = new Thickness(0, 4, 4, 0);
        copy.HorizontalAlignment = HorizontalAlignment.Right;
        copy.VerticalAlignment = VerticalAlignment.Top;
        copy.CornerRadius = new CornerRadius(6);
        copy.Click += (_, _) =>
        {
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(text.TrimEnd('\n', '\r'));
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            icon.Glyph = "\uE73E";
            var back = copy.DispatcherQueue.CreateTimer();
            back.Interval = TimeSpan.FromSeconds(1.5);
            back.IsRepeating = false;
            back.Tick += (_, _) => icon.Glyph = "\uE8C8";
            back.Start();
        };
        return copy;
    }

    /// <summary>True when the inlines show nothing: no letter, digit, symbol or picture, only spaces and invisible characters.</summary>
    private static bool Blank(IEnumerable<Inline> inlines)
    {
        foreach (var i in inlines)
            switch (i)
            {
                case Run r when r.Text.Any(Visible): return false;
                case Span sp when !Blank(sp.Inlines): return false;
                case InlineUIContainer: return false;
            }
        return true;

        static bool Visible(char c) => !char.IsWhiteSpace(c) && char.GetUnicodeCategory(c) is not
            (System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.Control
             or System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.EnclosingMark);
    }

    /// <summary>
    /// Attachments as one wrapping row of cards (pictures as thumbnails that open Crew's viewer, stepping through the
    /// row; other files with their icon and size), like the rows inside the text.
    /// </summary>
    public static UIElement Strip(IReadOnlyList<Crew.Core.Jira.JiraAttachment> files, Action<string>? onError, string? issueKey)
    {
        var wrap = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = CardWidth + 10, ItemHeight = CardHeight + 10 };
        List<Crew.Core.Jira.JiraAttachment> gallery = [];
        foreach (var file in files)
            wrap.Children.Add(Images.IsImage(file.FileName) ? ImageCard(file, onError, gallery, issueKey) : FileCard(file, onError));
        return wrap;
    }

    /// <summary>Largest image previewed; bigger ones show a file card (click opens them all the same).</summary>
    private const long PreviewMaxBytes = 15_000_000;
    private const double CardWidth = 144, CardHeight = 120, ThumbHeight = 88;

    /// <summary>A card like Jira's attachment strip: the preview area on top, the file name under it; a click opens it.</summary>
    private static Border AttachmentCard(UIElement preview, string name, Action<string>? onError, Crew.Core.Jira.JiraAttachment? file, Action? open = null)
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ThumbHeight) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var caption = new TextBlock
        {
            Text = name,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Brush("TextFillColorSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 10, 0),
        };
        Grid.SetRow(caption, 1);
        grid.Children.Add(preview);
        grid.Children.Add(caption);
        var card = new Border
        {
            Width = CardWidth,
            Height = CardHeight,
            Background = Brush("CrewChipBackground"),
            BorderBrush = Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = grid,
        };
        if (open is not null) Pressable(card, open);
        else if (file is not null)
            Pressable(card, async () =>
            {
                try { await Images.OpenAttachmentAsync(file); }
                catch (Exception ex) { onError?.Invoke("Couldn't open " + file.FileName + ": " + ex.Message); }
            });
        return card;
    }

    private static UIElement IconArea(string glyph) => new FontIcon
    {
        Glyph = glyph,
        FontSize = 30,
        Foreground = Brush("TextFillColorTertiaryBrush"),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>An attached image: a thumbnail filling the top of the card (a skeleton while it downloads, once, kept on disk).</summary>
    private static UIElement ImageCard(Crew.Core.Jira.JiraAttachment file, Action<string>? onError, List<Crew.Core.Jira.JiraAttachment> gallery, string? issueKey)
    {
        if (file.Size > PreviewMaxBytes) return FileCard(file, onError);
        gallery.Add(file);
        var area = new Border { Child = Bone(0, ThumbHeight, 0) };
        _ = LoadAsync();
        // A click opens Crew's viewer (zoom, previous/next through the row, full screen).
        return AttachmentCard(area, file.FileName, onError, file, () => ImageViewer.Show(gallery, gallery.IndexOf(file), issueKey));

        async Task LoadAsync()
        {
            try
            {
                var path = await Images.DownloadAsync(file, CancellationToken.None);
                area.Child = new Image
                {
                    Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(path)) { DecodePixelWidth = (int)(CardWidth * 2) },
                    Stretch = Stretch.UniformToFill,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Top,
                };
            }
            catch (Exception) { area.Child = IconArea("\uEB9F"); } // couldn't preview: still opens on click
        }
    }

    /// <summary>An attached file (not a picture): its icon, name and size.</summary>
    private static UIElement FileCard(Crew.Core.Jira.JiraAttachment file, Action<string>? onError)
    {
        var size = file.Size >= 1_000_000 ? $"{file.Size / 1_000_000.0:0.#} MB" : $"{Math.Max(1, file.Size / 1000)} KB";
        var icon = new StackPanel
        {
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { IconArea(Images.IsImage(file.FileName) ? "\uEB9F" : "\uE8A5"), Text(size, "CaptionTextBlockStyle", "TextFillColorTertiaryBrush") },
        };
        return AttachmentCard(icon, file.FileName, onError, file);
    }

    /// <summary>An attachment the text names but Jira didn't list: its name, greyed, not clickable.</summary>
    private static UIElement MissingCard(string name, bool image) =>
        AttachmentCard(IconArea(image ? "\uEB9F" : "\uE8A5"), name, null, null);
}
