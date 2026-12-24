using Crew.App.Services;
using Crew.Core.Jira;
using Crew.Core.Teams;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>A bubble's colours, the only place they are chosen: the user's own messages, and everyone else's.</summary>
internal sealed record ChatInk(SolidColorBrush Back, SolidColorBrush Text, SolidColorBrush Link, SolidColorBrush Quiet, SolidColorBrush Chip, SolidColorBrush Line)
{
    public static ChatInk Of(bool mine)
    {
        var t = Theme.Current;
        return mine
            // The accent turned down, with the page's own text colours: solid, it was loud and hard to read links and code on.
            ? new(Theme.B(t.Accent, t.Dark ? (byte)0x42 : (byte)0x22), Theme.B(t.Text1), Theme.B(t.AccentText), Theme.B(t.Text2), Theme.B(t.Page), Theme.B(t.Accent, 0x80))
            : new(Theme.B(t.Card2), Theme.B(t.Text1), Theme.B(t.AccentText), Theme.B(t.Text2), Theme.B(t.Page), Theme.B(t.Border));
    }
}

/// <summary>
/// A formatted message's blocks (<see cref="Markup"/>): headings, lists, ticked tasks, quotes, tables, and code with its
/// language and its own Copy. Built once for a message; the words of each line are the message view's
/// (mentions, issue keys, places in code).
/// </summary>
internal static class ChatBlocks
{
    public static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    public static TextBlock Text(ChatInk ink) => new()
    {
        FontSize = 13,
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = true,
        Foreground = ink.Text,
    };

    /// <param name="lines">Puts a block's lines in a text, one under the other.</param>
    /// <param name="menu">The message's right-click menu, on every text (<see cref="ChatCopyMenu"/>).</param>
    public static StackPanel Build(IReadOnlyList<Markup.Block> blocks, ChatInk ink, Action<TextBlock, IReadOnlyList<string>> lines, MenuFlyout menu)
    {
        var t = Theme.Current;
        var panel = new StackPanel { Spacing = 8 };
        foreach (var block in blocks)
            switch (block)
            {
                case Markup.Paragraph p:
                    panel.Children.Add(Words(p.Lines));
                    break;
                case Markup.Heading h:
                    var head = Words([h.Text]);
                    head.FontWeight = FontWeights.SemiBold;
                    head.FontSize = h.Level <= 1 ? 17 : h.Level == 2 ? 15 : 14;
                    panel.Children.Add(head);
                    break;
                case Markup.BulletList l:
                    panel.Children.Add(Rows(l.Items.Select(i => (Mark("•"), i))));
                    break;
                case Markup.OrderedList l:
                    panel.Children.Add(Rows(l.Items.Select((i, n) => (Mark(l.Start + n + "."), i))));
                    break;
                case Markup.TaskList l:
                    panel.Children.Add(Rows(l.Items.Select(i => ((FrameworkElement)new FontIcon
                    {
                        Glyph = i.Done ? "\uE73A" : "\uE739", // ticked box / empty box
                        FontSize = 13,
                        Foreground = i.Done ? ink.Link : ink.Quiet,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(0, 3, 0, 0),
                    }, i.Text))));
                    break;
                case Markup.Quote q:
                    var quoted = Words(q.Lines);
                    quoted.Foreground = ink.Quiet;
                    panel.Children.Add(new Border { BorderBrush = ink.Link, BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(10, 1, 0, 1), Child = quoted });
                    break;
                case Markup.Rule:
                    panel.Children.Add(new Border { Height = 1, Background = ink.Line });
                    break;
                case Markup.Table { Rows.Count: > 0 } table:
                    panel.Children.Add(Table(table));
                    break;
                case Markup.CodeBlock c:
                    panel.Children.Add(Code(c));
                    break;
                case Markup.Panel p:
                    panel.Children.Add(Build(Markup.Parse(p.Text), ink, lines, menu));
                    break;
                case Markup.Expand e:
                    var title = Words([e.Title]);
                    title.FontWeight = FontWeights.SemiBold;
                    panel.Children.Add(title);
                    panel.Children.Add(Build(Markup.Parse(e.Text), ink, lines, menu));
                    break;
            }
        return panel;

        TextBlock Words(IReadOnlyList<string> of)
        {
            var text = Text(ink);
            text.ContextFlyout = menu;
            lines(text, of);
            return text;
        }
        FrameworkElement Mark(string mark) => new TextBlock { Text = mark, FontSize = 13, MinWidth = 10, Foreground = ink.Quiet };
        StackPanel Rows(IEnumerable<(FrameworkElement Mark, string Text)> items)
        {
            var list = new StackPanel { Spacing = 3 };
            foreach (var (mark, item) in items)
            {
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var words = Words([item]);
                Grid.SetColumn(words, 1);
                row.Children.Add(mark);
                row.Children.Add(words);
                list.Children.Add(row);
            }
            return list;
        }
        Border Table(Markup.Table table)
        {
            var columns = table.Rows.Max(r => r.Count);
            var grid = new Grid();
            for (var c = 0; c < columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (var r = 0; r < table.Rows.Count; r++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var isHead = table.Header && r == 0;
                for (var c = 0; c < columns; c++)
                {
                    var words = Words(c < table.Rows[r].Count ? [table.Rows[r][c]] : []);
                    if (isHead) words.FontWeight = FontWeights.SemiBold;
                    var cell = new Border
                    {
                        BorderBrush = ink.Line,
                        BorderThickness = new Thickness(c == 0 ? 0 : 1, r == 0 ? 0 : 1, 0, 0), // shared lines, drawn once
                        Background = isHead ? ink.Chip : null,
                        Padding = new Thickness(9, 5, 9, 5),
                        Child = words,
                    };
                    Grid.SetRow(cell, r);
                    Grid.SetColumn(cell, c);
                    grid.Children.Add(cell);
                }
            }
            return new Border { BorderBrush = ink.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Child = grid };
        }
        string? Colour(CodeKind kind) => kind switch
        {
            CodeKind.Key => t.InfoText,
            CodeKind.String => t.SuccessText,
            CodeKind.Number => t.WarningText,
            CodeKind.Keyword => t.ReviewText,
            CodeKind.Comment => t.Text2,
            _ => null,
        };
        // Code sits on the page's colour in either bubble, so it reads the same in both.
        Border Code(Markup.CodeBlock c)
        {
            var copy = RichText.CopyCode(c.Text);
            copy.Margin = new Thickness(0);
            var bar = new Grid { Padding = new Thickness(12, 3, 4, 0) };
            bar.Children.Add(new TextBlock
            {
                Text = c.Language is { Length: > 0 } language ? char.ToUpperInvariant(language[0]) + language[1..] : "Code",
                FontSize = 11.5,
                Foreground = Theme.B(t.Text2),
                VerticalAlignment = VerticalAlignment.Center,
            });
            bar.Children.Add(copy);
            var words = new TextBlock { FontFamily = Mono, FontSize = 12.5, IsTextSelectionEnabled = true, ContextFlyout = menu, TextWrapping = TextWrapping.NoWrap, Foreground = Theme.B(t.Text1) };
            foreach (var (kind, piece) in CodeColours.Split(c.Text, c.Language))
            {
                var run = new Run { Text = piece };
                if (Colour(kind) is { } hex) run.Foreground = Theme.Shared(hex);
                words.Inlines.Add(run);
            }
            var code = new ScrollViewer
            {
                Padding = new Thickness(12, 2, 12, 10),
                Content = words,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollMode = ScrollMode.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollMode = ScrollMode.Disabled,
            };
            return new Border
            {
                Background = Theme.B(t.Page),
                BorderBrush = Theme.B(t.Border),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                MinWidth = 160,
                Child = new StackPanel { Children = { bar, code } },
            };
        }
    }
}

/// <summary>
/// A file as a card: its icon on its kind's tint, its name, and a line under it (its kind, its size, how far it has gone
/// with a bar). In a message, and in the box before it is sent.
/// </summary>
internal sealed class ChatFileCard
{
    private readonly TextBlock _line;
    private readonly ProgressBar _bar;

    public ChatFileCard(string name, string line, Action? open = null)
    {
        var t = Theme.Current;
        var tint = ChatView.FileKind(name) switch
        {
            "Spreadsheet" => t.Success,
            "PDF" => t.Critical,
            "Document" or "Text" => t.Info,
            "Presentation" => t.Warning,
            "Video" or "Audio" => t.Review,
            _ => t.Accent,
        };
        var tile = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(7),
            Background = Theme.Soft(tint),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon { Glyph = ChatGlyphs.File, FontSize = 16, Foreground = Theme.B(tint == t.Accent ? t.AccentText : Theme.TextOn(tint)) },
        };
        _line = new TextBlock { Text = line, FontSize = 11.5, Foreground = Theme.B(t.Text2), TextTrimming = TextTrimming.CharacterEllipsis };
        _bar = new ProgressBar { Minimum = 0, Maximum = 1, Foreground = Theme.B(t.Accent), Margin = new Thickness(0, 3, 0, 0), Visibility = Visibility.Collapsed };
        var words = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = name, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(t.Text1), TextTrimming = TextTrimming.CharacterEllipsis },
                _line,
                _bar,
            },
        };
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(words, 1);
        row.Children.Add(tile);
        row.Children.Add(words);
        Root = new Border
        {
            Width = 320,
            MinHeight = 52,
            Background = Theme.B(t.Page),
            BorderBrush = Theme.B(t.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 7, 12, 7),
            Child = row,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Root, open is null ? name : "Open " + name);
        if (open is not null) Pressable(Root, open);
    }

    public Border Root { get; }

    /// <summary>The line under the name, and the bar (0 to 1; null: none).</summary>
    public void Set(string line, double? done = null)
    {
        _line.Text = line;
        _bar.Visibility = done is null ? Visibility.Collapsed : Visibility.Visible;
        if (done is { } d) _bar.Value = d;
    }
}

/// <summary>
/// A message's pictures under its bubble: one as wide as its shape allows, more side by side, two in a row. The place is
/// kept while a picture comes; a click opens the picture viewer on all of them (on one that didn't come: tries again).
/// </summary>
internal sealed class ChatPictureStrip(HorizontalAlignment align)
{
    private const double Gap = 6;
    private IReadOnlyList<ChatPicture> _pictures = [];
    private List<JiraAttachment> _files = [];
    private readonly List<(Border Tile, Image Image)> _tiles = [];
    private double _max;

    public Grid Root { get; } = new() { HorizontalAlignment = align, RowSpacing = Gap, ColumnSpacing = Gap, Visibility = Visibility.Collapsed };

    /// <summary>A picture still on its way out: its bytes are here, not in Teams.</summary>
    public const string Local = "crew-local:";

    public void Show(IReadOnlyList<ChatPicture> pictures, double max)
    {
        if (pictures.SequenceEqual(_pictures)) return;
        // Sent: the same pictures under their Teams addresses. They stay as they are, only the names behind them change.
        var arrived = pictures.Count == _pictures.Count && _pictures.All(p => p.Url.StartsWith(Local, StringComparison.Ordinal));
        _pictures = pictures;
        _files = [.. pictures.Select(ChatPictures.Of)];
        if (arrived && pictures.Count > 0) return;
        Root.Children.Clear();
        Root.RowDefinitions.Clear();
        Root.ColumnDefinitions.Clear();
        _tiles.Clear();
        for (var i = 0; i < pictures.Count; i++)
        {
            if (i % 2 == 0) Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            if (i < 2) Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var tile = Tile(i);
            Grid.SetRow(tile, i / 2);
            Grid.SetColumn(tile, i % 2);
            Root.Children.Add(tile);
        }
        Root.Visibility = pictures.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SetMaxWidth(max);
    }

    public void SetMaxWidth(double max)
    {
        _max = max;
        for (var i = 0; i < _tiles.Count; i++)
        {
            var (w, h) = Size(_pictures[i]);
            (_tiles[i].Tile.Width, _tiles[i].Tile.Height) = (w, h);
        }
    }

    private (double W, double H) Size(ChatPicture p)
    {
        if (_pictures.Count > 1)
        {
            var w = Math.Min(222, Math.Floor((_max - Gap) / 2));
            return (w, Math.Round(w * 150 / 222));
        }
        var most = Math.Min(400, _max);
        if (p is not { Width: > 0, Height: > 0 }) return (Math.Min(280, most), 180);
        var scale = Math.Min(1, Math.Min(most / p.Width, 320.0 / p.Height));
        return (Math.Max(48, Math.Round(p.Width * scale)), Math.Max(48, Math.Round(p.Height * scale)));
    }

    /// <summary>Couldn't be sent: a red edge around each.</summary>
    public void Failed(bool on)
    {
        var t = Theme.Current;
        foreach (var (tile, _) in _tiles) tile.BorderBrush = Theme.B(on ? t.Critical : t.Border);
    }

    private Border Tile(int index)
    {
        var t = Theme.Current;
        // Several fill their tiles; one shows whole.
        var image = new Image { Stretch = _pictures.Count > 1 ? Stretch.UniformToFill : Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var mark = new FontIcon { Glyph = "\uEB9F", FontSize = 20, Foreground = Theme.B(t.Text3) };
        var tile = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = Theme.B(t.Card2),
            BorderBrush = Theme.B(t.Border),
            BorderThickness = new Thickness(1),
            Child = new Border { CornerRadius = new CornerRadius(9), Child = new Grid { Children = { mark, image } } },
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, "Open picture");
        Pressable(tile, () =>
        {
            if (image.Source is null) _ = LoadAsync(image, index, say: true);
            else ImageViewer.Show(_files, index);
        });
        _tiles.Add((tile, image));
        _ = LoadAsync(image, index, say: false);
        return tile;
    }

    private async Task LoadAsync(Image image, int index, bool say)
    {
        try
        {
            var path = await Images.DownloadAsync(_files[index], CancellationToken.None);
            // Decoded near the size it shows at (twice, for a sharp screen): a 4K screenshot's pixels aren't needed here.
            var bitmap = new BitmapImage();
            if (_pictures.Count > 1 || _pictures[index].Width is 0 or > 400) bitmap.DecodePixelWidth = 800;
            bitmap.UriSource = new Uri(path);
            image.Source = bitmap;
        }
        catch (Exception ex)
        {
            Log.Write("chat picture: " + ex.GetType().Name);
            if (say) Toast(Root, "Couldn't load the picture: " + ex.Message, error: true);
        }
    }
}
