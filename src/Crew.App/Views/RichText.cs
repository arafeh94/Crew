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
    public static StackPanel Render(string text, IReadOnlyList<Crew.Core.Jira.JiraAttachment> attachments, IReadOnlyList<Crew.Core.Jira.JiraAttachment> unnamed, Action<string>? onError = null,
        IReadOnlyList<Crew.Core.Jira.JiraAttachment>? unnamedFiles = null)
    {
        var panel = new StackPanel { Spacing = 8 };
        var nextUnnamed = 0;
        var nextUnnamedFile = 0;
        var mono = new FontFamily("Cascadia Mono, Consolas");

        TextBlock Block()
        {
            var b = Text("", "BodyTextBlockStyle");
            b.IsTextSelectionEnabled = true;
            return b;
        }

        // Plain text with image tokens turned into links.
        void AddText(InlineCollection into, string s, bool bold)
        {
            var last = 0;
            var tokens = Crew.Core.Jira.Adf.ImageTokens.Matches(s).Select(m => (m, image: true))
                .Concat(Crew.Core.Jira.Adf.FileTokens.Matches(s).Select(m => (m, image: false)))
                .OrderBy(x => x.m.Index);
            foreach (var (m, image) in tokens)
            {
                if (m.Index < last) continue;
                if (m.Index > last) AddPlain(into, s[last..m.Index], bold);
                last = m.Index + m.Length;
                var name = m.Groups["name"].Value.Trim();
                var file = name.Length > 0
                    ? attachments.LastOrDefault(a => a.FileName.Equals(name, StringComparison.OrdinalIgnoreCase))
                    : image ? (nextUnnamed < unnamed.Count ? unnamed[nextUnnamed++] : null)
                    : (unnamedFiles is not null && nextUnnamedFile < unnamedFiles.Count ? unnamedFiles[nextUnnamedFile++] : null);
                if (name.Length == 0 && file is not null) name = file.FileName;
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
                if (u.Index > last) into.Add(new Run { Text = s[last..u.Index], FontWeight = weight });
                last = u.Index + u.Length;
                if (!Uri.TryCreate(u.Value, UriKind.Absolute, out var uri)) { into.Add(new Run { Text = u.Value, FontWeight = weight }); continue; }
                var link = new Hyperlink { UnderlineStyle = UnderlineStyle.None };
                link.Inlines.Add(new Run { Text = u.Value, FontWeight = weight });
                link.Click += async (_, _) => await OpenLinkAsync(uri);
                into.Add(link);
            }
            if (last < s.Length) into.Add(new Run { Text = s[last..], FontWeight = weight });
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
                    for (var i = 0; i < p.Lines.Count; i++)
                    {
                        if (i > 0) tb.Inlines.Add(new LineBreak());
                        AddLine(tb.Inlines, p.Lines[i]);
                    }
                    panel.Children.Add(tb);
                    break;
                case Markup.BulletList l:
                    var bullets = new StackPanel { Spacing = 2 };
                    foreach (var item in l.Items) bullets.Children.Add(ListItem("•", item));
                    panel.Children.Add(bullets);
                    break;
                case Markup.OrderedList l:
                    var numbers = new StackPanel { Spacing = 2 };
                    for (var i = 0; i < l.Items.Count; i++) numbers.Children.Add(ListItem((i + 1) + ".", l.Items[i]));
                    panel.Children.Add(numbers);
                    break;
                case Markup.CodeBlock c:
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
}
