using Crew.App.Services;
using Crew.Core.Jira;
using Crew.Core.Teams;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// One message in a conversation, built once and changed in place: the bubble (the user's in a soft accent on the right,
/// others' on the raised colour on the left), @mentions bold, issue keys and links clickable, the files sent with it,
/// a card for each issue it names, and the time under the last message of a run. In a group, the sender's face and
/// first name open each of their runs. Formatting shows as in Teams (<see cref="ChatBlocks"/>), pictures under the bubble
/// (<see cref="ChatPictureStrip"/>); a long formatted one folds with Show more.
/// </summary>
internal sealed class ChatMessageView
{
    /// <summary>Issue cards under a message: at most this many (the rest stay keys in the text).</summary>
    private const int MaxCards = 3;

    /// <summary>A copiable message longer than this many lines shows folded.</summary>
    private const int FoldLines = 12;

    /// <summary>A formatted message (lists, tables, code…) longer than this many lines shows folded, at this height.</summary>
    private const int RichFoldLines = 16;
    private const double RichFoldHeight = 260;

    private readonly bool _group;
    private readonly Grid _root = new() { ColumnSpacing = 8 };
    private readonly StackPanel _column;
    private readonly PresenceFace? _face;
    private readonly TextBlock? _sender;
    private readonly Border _bubble;
    private readonly TextBlock _text;
    private readonly ChatCopyMenu _menu;
    private FrameworkElement? _content;
    private bool _hasCode;
    private int _lines;
    private readonly ChatPictureStrip _pictures;
    private readonly List<ChatFileCard> _fileCards = [];
    private StackPanel? _again;
    private readonly Grid _body = new() { ColumnSpacing = 6 };
    private Button? _copy;
    private string? _copyText;
    private ShowMore? _more;
    private readonly StackPanel _extras = new() { Spacing = 6 };
    private readonly TextBlock _meta;
    private readonly Func<ChatPost, FrameworkElement?>? _special;
    private FrameworkElement? _specialShown;
    private double _maxWidth;
    private (bool Start, bool End)? _run;
    private string _extrasFor = "";

    public ChatPost Post { get; private set; }
    public FrameworkElement Root => _root;

    /// <param name="group">A group chat: the sender's name and face over their runs.</param>
    /// <param name="maxWidth">The bubble's widest.</param>
    /// <param name="behind">The conversation's colour, around the faces' presence dots.</param>
    /// <param name="special">A card drawn in place of the bubble (a meeting), or null for the bubble.</param>
    /// <param name="menu">The right-click menu's actions besides copying.</param>
    public ChatMessageView(ChatPost post, bool group, double maxWidth, string behind, Func<ChatPost, FrameworkElement?>? special = null, ChatMessageMenu? menu = null)
    {
        var t = Theme.Current;
        Post = post;
        _group = group;
        _maxWidth = maxWidth;
        _special = special;
        var mine = post.Mine;
        _text = new TextBlock
        {
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center, // a short one in the middle of its bubble's least width
            IsTextSelectionEnabled = true,
            Foreground = ChatInk.Of(mine).Text,
        };
        _bubble = new Border
        {
            Background = ChatInk.Of(mine).Back,
            BorderBrush = mine ? ChatInk.Of(mine).Line : null,
            BorderThickness = new Thickness(mine ? 1 : 0),
            // Rounded, not a pill: a one-word message was a blob at 14. The tail corner points at the sender's side.
            CornerRadius = mine ? new CornerRadius(12, 12, 4, 12) : new CornerRadius(12, 12, 12, 4),
            Padding = new Thickness(12, 7, 12, 8),
            MinWidth = 36,
            MaxWidth = maxWidth,
            HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Child = _body,
        };
        _menu = new ChatCopyMenu(_bubble, () => Post, menu);
        _text.ContextFlyout = _menu.Menu;
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _pictures = new ChatPictureStrip(mine ? HorizontalAlignment.Right : HorizontalAlignment.Left);
        _meta = new TextBlock
        {
            FontSize = 11,
            Foreground = Theme.B(t.Text3),
            HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
        };
        _column = new StackPanel { Spacing = 4, HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left };
        if (group && !mine)
        {
            _sender = new TextBlock
            {
                Text = ChatView.FirstName(post.FromName),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.B(Theme.Person(post.FromName).Ink), // the sender's own colour, as their face
            };
            _column.Children.Add(_sender);
            _face = new PresenceFace(post.FromName, 26, behind);
            _face.Root.VerticalAlignment = VerticalAlignment.Top;
            _face.Root.Margin = new Thickness(0, 18, 0, 0); // level with the bubble, under the name
            _root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _root.Children.Add(_face.Root);
        }
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_column, _root.ColumnDefinitions.Count - 1);
        _column.Children.Add(_bubble);
        _column.Children.Add(_pictures.Root);
        _column.Children.Add(_extras);
        _column.Children.Add(_meta);
        _root.Children.Add(_column);
        Show(post);
        ShowPresence();
    }

    /// <summary>The message changed (an edit, a deletion, its read of files): its pieces again, in place.</summary>
    public void Show(ChatPost post)
    {
        Post = post;
        var special = post.Deleted ? null : _special?.Invoke(post);
        if (special is not null)
        {
            if (!ReferenceEquals(special, _specialShown))
            {
                if (_specialShown is not null) _column.Children.Remove(_specialShown);
                _column.Children.Insert(_column.Children.IndexOf(_bubble), special);
                _specialShown = special;
            }
            _bubble.Visibility = Visibility.Collapsed;
        }
        else
        {
            if (_specialShown is not null) { _column.Children.Remove(_specialShown); _specialShown = null; }
            Fill(post);
            ShowCopy(post);
            _bubble.Visibility = Rich || _text.Inlines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        _meta.Text = ChatView.Meta(post, group: !_group); // a group names the sender over the run, a one-to-one chat here
        _pictures.Show(post.Deleted ? [] : post.Pictures ?? [], _maxWidth);
        ShowExtras(post, special is not null);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_root,
            $"{(post.Mine ? "You" : post.FromName)}: {ChatView.Summary(post)}, {ChatView.Clock(post.At)}");
    }

    /// <summary>Where it stands in its run: the first shows the sender (a group), the last the time.</summary>
    public void SetRun(bool start, bool end)
    {
        if (_run == (start, end)) return;
        _run = (start, end);
        _root.Margin = new Thickness(0, start ? 10 : 0, 0, 0);
        if (_sender is not null) _sender.Visibility = start ? Visibility.Visible : Visibility.Collapsed;
        if (_face is not null)
        {
            _face.Root.Opacity = start ? 1 : 0;
            _face.Root.Margin = new Thickness(0, start ? 18 : 0, 0, 0);
        }
        _meta.Visibility = end ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The bubble's widest (the conversation got wider or narrower).</summary>
    public void SetMaxWidth(double width)
    {
        if (Math.Abs(width - _maxWidth) < 1) return;
        _maxWidth = width;
        _bubble.MaxWidth = width;
        _pictures.SetMaxWidth(width);
        foreach (var child in _extras.Children.OfType<FrameworkElement>()) child.MaxWidth = Math.Min(width, 320);
    }

    /// <summary>The sender's clock changed: their face's dot.</summary>
    public void ShowPresence() => _face?.Show(ChatSession.Clock(Post.FromId));

    private void Fill(ChatPost post)
    {
        _text.Inlines.Clear();
        _text.TextHighlighters.Clear();
        _menu.Links.Clear();
        _hasCode = false;
        _lines = 0;
        var ink = ChatInk.Of(post.Mine);
        if (post.Deleted)
        {
            _text.Inlines.Add(new Run { Text = "Message deleted", FontStyle = Windows.UI.Text.FontStyle.Italic });
            _text.Foreground = ink.Quiet;
            Place(_text);
            return;
        }
        _lines = post.Body.Count(c => c == '\n') + 1;
        var blocks = ChatText.HasFormat(post.Body) ? Markup.Parse(post.Body) : null;
        if (blocks is not null && blocks.Any(b => b is not Markup.Paragraph))
        {
            _hasCode = blocks.Any(b => b is Markup.CodeBlock);
            Place(new Border { Child = ChatBlocks.Build(blocks, ink, (text, lines) => Write(text, lines, post, ink), _menu.Menu) });
            return;
        }
        // Words, with at most bold, links and the like in them: one text, so a selection goes across all of it.
        if (blocks is null) Words(_text, post.Body, post, ink, Markup.Style.None);
        else
            Write(_text, [.. blocks.Cast<Markup.Paragraph>().SelectMany((p, n) => n > 0 ? p.Lines.Prepend("") : p.Lines)], post, ink);
        Place(_text);
    }

    /// <summary>What the bubble holds: the text, or a formatted message's blocks.</summary>
    private void Place(FrameworkElement content)
    {
        if (ReferenceEquals(_content, content)) return;
        if (_content is not null) _body.Children.Remove(_content);
        _body.Children.Insert(0, _content = content);
    }

    /// <summary>Lines of Markup into a text: bold, italic, struck, code on a chip, links, and in the words what <see cref="Words"/> finds.</summary>
    private void Write(TextBlock text, IReadOnlyList<string> lines, ChatPost post, ChatInk ink)
    {
        var chips = new TextHighlighter { Background = ink.Chip, Foreground = ink.Text };
        var at = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0) { text.Inlines.Add(new Run { Text = "\n" }); at++; }
            foreach (var part in Markup.Inlines(lines[i]))
            {
                if (part.Has(Markup.Style.Code))
                {
                    text.Inlines.Add(new Run { Text = part.Text, FontFamily = ChatBlocks.Mono, FontSize = 12.5 });
                    chips.Ranges.Add(new TextRange { StartIndex = at, Length = part.Text.Length });
                }
                else if (part.Href is { } href && Uri.TryCreate(href, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto")
                {
                    var web = new Hyperlink { Foreground = ink.Link };
                    web.Inlines.Add(Styled(new Run { Text = part.Text }, part.Style));
                    web.Click += async (_, _) => await OpenLinkAsync(uri!);
                    text.Inlines.Add(web);
                    _menu.Links.Add((text, web, href));
                }
                else Words(text, part.Text, post, ink, part.Style);
                at += part.Text.Length;
            }
        }
        if (chips.Ranges.Count > 0) text.TextHighlighters.Add(chips);
    }

    private static Run Styled(Run run, Markup.Style style)
    {
        if (style.HasFlag(Markup.Style.Bold)) run.FontWeight = FontWeights.SemiBold;
        if (style.HasFlag(Markup.Style.Italic)) run.FontStyle = Windows.UI.Text.FontStyle.Italic;
        if (style.HasFlag(Markup.Style.Strike)) run.TextDecorations |= Windows.UI.Text.TextDecorations.Strikethrough;
        if (style.HasFlag(Markup.Style.Underline)) run.TextDecorations |= Windows.UI.Text.TextDecorations.Underline;
        return run;
    }

    /// <summary>Words into a text, with their mentions, issue keys, places in code and addresses.</summary>
    private void Words(TextBlock text, string words, ChatPost post, ChatInk ink, Markup.Style style)
    {
        foreach (var span in ChatView.Spans(words, post.Mentions, AppHost.Instance.Settings.ProjectKeys, ChatCode.RepoNames(), ChatCode.Branches))
        {
            switch (span.Kind)
            {
                case ChatSpanKind.Mention:
                    var at = Styled(new Run { Text = span.Text }, style | Markup.Style.Bold);
                    if (!post.Mine && post.MentionsMe) at.Foreground = ink.Link;
                    text.Inlines.Add(at);
                    break;
                case ChatSpanKind.Issue when span.Value is { } key:
                    var issue = new Hyperlink { Foreground = ink.Link, UnderlineStyle = UnderlineStyle.None };
                    issue.Inlines.Add(Styled(new Run { Text = span.Text }, style | Markup.Style.Bold));
                    issue.Click += (_, _) => IssueDialog.Show(text, key); // its popup, as the card's
                    text.Inlines.Add(issue);
                    break;
                case ChatSpanKind.Code when span.Code is { } code:
                    // A place in code: its words in the code font, opening Files at the line.
                    var place = new Hyperlink { Foreground = ink.Link, UnderlineStyle = UnderlineStyle.None };
                    place.Inlines.Add(new Run { Text = span.Text, FontFamily = ChatBlocks.Mono, FontWeight = FontWeights.SemiBold });
                    place.Click += (_, _) => ChatCode.Open(text, code);
                    text.Inlines.Add(place);
                    break;
                case ChatSpanKind.Link when span.Value is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri):
                    var web = new Hyperlink { Foreground = ink.Link };
                    web.Inlines.Add(Styled(new Run { Text = span.Text }, style));
                    web.Click += async (_, _) => await OpenLinkAsync(uri);
                    text.Inlines.Add(web);
                    _menu.Links.Add((text, web, url));
                    break;
                default:
                    text.Inlines.Add(Styled(new Run { Text = span.Text }, style));
                    break;
            }
        }
    }

    /// <summary>
    /// A copiable message's Copy (in the bubble's corner, the code exactly; code blocks have their own) and the fold of a
    /// long one. Built again only when the code changed (an edit).
    /// </summary>
    private void ShowCopy(ChatPost post)
    {
        var code = post.Deleted || _hasCode ? null : post.Copy;
        if (code != _copyText)
        {
            _copyText = code;
            if (_copy is not null) _body.Children.Remove(_copy);
            _copy = null;
            if (code is not null)
            {
                _copy = RichText.CopyCode(code);
                _copy.Margin = new Thickness(0, -2, -6, 0);
                if (_copy.Content is FontIcon icon) icon.Foreground = ChatInk.Of(post.Mine).Quiet;
                Grid.SetColumn(_copy, 1);
                _body.Children.Add(_copy);
            }
        }
        var fold = Rich ? _lines > RichFoldLines : code is not null && _lines > FoldLines;
        if (fold && _more is null)
        {
            _more = new ShowMore(_bubble);
            _more.Toggled += _ => Folded();
            _column.Children.Insert(_column.Children.IndexOf(_bubble) + 1, _more.Button);
        }
        if (_more is not null)
        {
            _more.Long = fold;
            _more.Button.HorizontalAlignment = post.Mine ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        }
        Folded();
    }

    private bool Rich => _content is not null && !ReferenceEquals(_content, _text);

    /// <summary>Cut while folded (text at <see cref="FoldLines"/> lines, blocks at a height), whole when open or short.</summary>
    private void Folded()
    {
        var cut = _more is { Long: true, Open: false };
        if (Rich) _content!.MaxHeight = cut ? RichFoldHeight : double.PositiveInfinity;
        _text.MaxLines = cut ? FoldLines : 0;
        _text.TextTrimming = cut ? TextTrimming.CharacterEllipsis : TextTrimming.None;
    }

    /// <summary>How a message of the user's own stands: gone, on its way, or not sent.</summary>
    public enum Going { Sent, Sending, Failed }

    /// <summary>
    /// On its way: faded. Not sent (one with pictures or files, which stays here rather than going back to the box): a red
    /// edge, Retry, and Remove.
    /// </summary>
    public void SetGoing(Going going, Action? retry = null, Action? remove = null)
    {
        _bubble.Opacity = _pictures.Root.Opacity = going == Going.Sent ? 1 : 0.55;
        _pictures.Failed(going == Going.Failed);
        foreach (var card in _fileCards)
        {
            card.Root.BorderBrush = Theme.B(going == Going.Failed ? Theme.Current.Critical : Theme.Current.Border);
            if (going == Going.Failed) card.Set("Not sent");
        }
        if (_again is not null) { _column.Children.Remove(_again); _again = null; }
        if (going != Going.Failed) return;
        var again = CrewButton("\uE72C", "Retry");
        again.Click += (_, _) => retry?.Invoke();
        var drop = CrewButton("\uE74D", "Remove", text: true);
        drop.Click += (_, _) => remove?.Invoke();
        _again = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Children = { drop, again } };
        _column.Children.Insert(_column.Children.IndexOf(_meta), _again);
    }

    /// <summary>How far a file being sent has gone.</summary>
    public void FileProgress(int index, long sent, long total)
    {
        if (index < _fileCards.Count) _fileCards[index].Set(ChatView.Sending(sent, total), total == 0 ? 1 : (double)sent / total);
    }

    /// <summary>Files and issue cards under the bubble: built again only when they changed.</summary>
    private void ShowExtras(ChatPost post, bool special)
    {
        var keys = post.Deleted || special ? [] : ChatView.KeysOf(post, AppHost.Instance.Settings.ProjectKeys).Take(MaxCards).ToList();
        var files = post.Deleted ? [] : post.Files;
        // Pull requests it links to in a repo of this PC: a card each (others stay links in the text).
        var repos = ChatCode.Repos();
        var prs = post.Deleted || special ? [] : ChatText.PrLinks(post.Text)
            .Where(l => repos.ContainsKey(l.Repo)).Take(MaxCards).ToList();
        var stamp = string.Join("|", keys) + "#" + string.Join("|", files.Select(f => f.Name + f.Url)) + "#" + string.Join("|", prs.Select(p => p.Url));
        if (stamp == _extrasFor) return;
        _extrasFor = stamp;
        _extras.Children.Clear();
        _fileCards.Clear();
        foreach (var file in files)
        {
            var card = new ChatFileCard(file.Name, ChatView.FileKind(file.Name), file.Url.Length == 0 ? null : () =>
            {
                if (Uri.TryCreate(file.Url, UriKind.Absolute, out var uri)) _ = OpenLinkAsync(uri);
            });
            card.Root.MaxWidth = Math.Min(_maxWidth, 320);
            card.Root.HorizontalAlignment = Post.Mine ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            _fileCards.Add(card);
            _extras.Children.Add(card.Root);
        }
        foreach (var link in prs)
        {
            var card = ChatPrCard.Make(repos[link.Repo], link.Repo, link.Number, Theme.Current.Page);
            card.Width = Math.Min(_maxWidth, 300);
            card.HorizontalAlignment = Post.Mine ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            _extras.Children.Add(card);
        }
        foreach (var key in keys)
        {
            var card = new ChatIssueCard(key, Theme.Current.Page).Root;
            card.Width = Math.Min(_maxWidth, 300);
            card.HorizontalAlignment = Post.Mine ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            _extras.Children.Add(card);
        }
        _extras.Visibility = _extras.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
