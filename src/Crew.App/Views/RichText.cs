using Crew.App.Services;
using Crew.Core.Jira;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>Jira text (Crew's Markup) as WinUI blocks, shared by the issue page, side panel and report overviews.</summary>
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
    /// Comment or description text (Crew's Markup, read from Jira's formatting) as WinUI blocks: paragraphs,
    /// bullet/numbered lists, **bold**, `inline code` in a monospace font, and code blocks in a shaded box.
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
    public static StackPanel Render(string text, IReadOnlyList<Crew.Core.Jira.JiraAttachment> attachments, IReadOnlyList<Crew.Core.Jira.JiraAttachment> unnamed, Action<string>? onError = null,
        IReadOnlyList<Crew.Core.Jira.JiraAttachment>? unnamedFiles = null, string? issueKey = null, Cursor? cursor = null, bool highlight = false, References? refs = null)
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
                if (part.Kind == Markup.InlineKind.Code)
                    into.Add(new Run { Text = part.Text, FontFamily = mono, Foreground = Brush("AccentTextFillColorPrimaryBrush") });
                else AddText(into, part.Text, part.Kind == Markup.InlineKind.Bold);
            }
        }

        UIElement ListItem(string marker, string item)
        {
            var row = new Grid { ColumnSpacing = 8, Margin = new Thickness(4, 0, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var m = Text(marker, "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
            var body = Block();
            AddLine(body.Inlines, item);
            Grid.SetColumn(body, 1);
            row.Children.Add(m);
            row.Children.Add(body);
            return row;
        }

        foreach (var block in Markup.Parse(text))
        {
            switch (block)
            {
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
                    for (var i = 0; i < l.Items.Count; i++) numbers.Children.Add(ListItem((i + 1) + ".", l.Items[i]));
                    panel.Children.Add(numbers);
                    break;
                case Markup.CodeBlock c:
                    strip = null;
                    var code = new TextBlock { Text = c.Text, FontFamily = mono, FontSize = 13, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.NoWrap };
                    panel.Children.Add(new Border
                    {
                        Background = Brush("CrewChipBackground"),
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(12, 8, 12, 8),
                        Child = new ScrollViewer
                        {
                            Content = code,
                            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                            HorizontalScrollMode = ScrollMode.Auto,
                            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                            VerticalScrollMode = ScrollMode.Disabled,
                        },
                    });
                    break;
            }
        }
        return panel;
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
    private const double CardWidth = 180, CardHeight = 150, ThumbHeight = 110;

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
