using Crew.App.Services;
using Crew.Core.Teams;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// One message in a conversation, built once and changed in place: the bubble (the user's in the accent on the right,
/// others' on the raised colour on the left), @mentions bold, issue keys and links clickable, the files sent with it,
/// a card for each issue it names, and the time under the last message of a run. In a group, the sender's face and
/// first name open each of their runs.
/// </summary>
internal sealed class ChatMessageView
{
    /// <summary>Issue cards under a message: at most this many (the rest stay keys in the text).</summary>
    private const int MaxCards = 3;

    private readonly bool _group;
    private readonly Grid _root = new() { ColumnSpacing = 8 };
    private readonly StackPanel _column;
    private readonly PresenceFace? _face;
    private readonly TextBlock? _sender;
    private readonly Border _bubble;
    private readonly TextBlock _text;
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
    public ChatMessageView(ChatPost post, bool group, double maxWidth, string behind, Func<ChatPost, FrameworkElement?>? special = null)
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
            Foreground = Theme.B(mine ? t.OnAccent : t.Text1),
        };
        _bubble = new Border
        {
            Background = Theme.B(mine ? t.Accent : t.Card2),
            // Rounded, not a pill: a one-word message was a blob at 14. The tail corner points at the sender's side.
            CornerRadius = mine ? new CornerRadius(12, 12, 4, 12) : new CornerRadius(12, 12, 12, 4),
            Padding = new Thickness(12, 7, 12, 8),
            MinWidth = 36,
            MaxWidth = maxWidth,
            HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Child = _text,
        };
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
            _bubble.Visibility = _text.Inlines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        _meta.Text = ChatView.Meta(post, group: !_group); // a group names the sender over the run, a one-to-one chat here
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
        foreach (var child in _extras.Children.OfType<FrameworkElement>()) child.MaxWidth = Math.Min(width, 320);
    }

    /// <summary>The sender's clock changed: their face's dot.</summary>
    public void ShowPresence() => _face?.Show(ChatSession.Clock(Post.FromId));

    private void Fill(ChatPost post)
    {
        var t = Theme.Current;
        var mine = post.Mine;
        _text.Inlines.Clear();
        if (post.Deleted)
        {
            _text.Inlines.Add(new Run { Text = "Message deleted", FontStyle = Windows.UI.Text.FontStyle.Italic });
            _text.Foreground = Theme.B(mine ? t.OnAccent : t.Text3);
            return;
        }
        var link = Theme.B(mine ? t.OnAccent : t.AccentText);
        foreach (var span in ChatView.Spans(post.Text, post.Mentions, AppHost.Instance.Settings.ProjectKeys, ChatCode.RepoNames(), ChatCode.Branches))
        {
            switch (span.Kind)
            {
                case ChatSpanKind.Mention:
                    var at = new Run { Text = span.Text, FontWeight = FontWeights.SemiBold };
                    if (!mine && post.MentionsMe) at.Foreground = Theme.B(t.AccentText);
                    _text.Inlines.Add(at);
                    break;
                case ChatSpanKind.Issue when span.Value is { } key:
                    var issue = new Hyperlink { Foreground = link, UnderlineStyle = UnderlineStyle.None };
                    issue.Inlines.Add(new Run { Text = span.Text, FontWeight = FontWeights.SemiBold });
                    issue.Click += (_, _) => IssueDialog.Show(_text, key); // its popup, as the card's
                    _text.Inlines.Add(issue);
                    break;
                case ChatSpanKind.Code when span.Code is { } code:
                    // A place in code: its words in the code font, opening Files at the line.
                    var place = new Hyperlink { Foreground = link, UnderlineStyle = UnderlineStyle.None };
                    place.Inlines.Add(new Run { Text = span.Text, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"), FontWeight = FontWeights.SemiBold });
                    place.Click += (_, _) => ChatCode.Open(_text, code);
                    _text.Inlines.Add(place);
                    break;
                case ChatSpanKind.Link when span.Value is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri):
                    var web = new Hyperlink { Foreground = link };
                    web.Inlines.Add(new Run { Text = span.Text });
                    web.Click += async (_, _) => await OpenLinkAsync(uri);
                    _text.Inlines.Add(web);
                    break;
                default:
                    _text.Inlines.Add(new Run { Text = span.Text });
                    break;
            }
        }
    }

    /// <summary>Files and issue cards under the bubble: built again only when they changed.</summary>
    private void ShowExtras(ChatPost post, bool special)
    {
        var keys = post.Deleted || special ? [] : ChatView.KeysOf(post, AppHost.Instance.Settings.ProjectKeys).Take(MaxCards).ToList();
        var files = post.Deleted ? [] : post.Files;
        var stamp = string.Join("|", keys) + "#" + string.Join("|", files.Select(f => f.Url));
        if (stamp == _extrasFor) return;
        _extrasFor = stamp;
        _extras.Children.Clear();
        foreach (var file in files) _extras.Children.Add(FileChip(file));
        foreach (var key in keys)
        {
            var card = new ChatIssueCard(key, Theme.Current.Page).Root;
            card.Width = Math.Min(_maxWidth, 300);
            card.HorizontalAlignment = Post.Mine ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            _extras.Children.Add(card);
        }
        _extras.Visibility = _extras.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A file sent with the message: its name, opened where Teams keeps it (OneDrive or SharePoint).</summary>
    private FrameworkElement FileChip(ChatFile file)
    {
        var t = Theme.Current;
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                new FontIcon { Glyph = ChatGlyphs.File, FontSize = 14, Foreground = Theme.B(t.AccentText), VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = file.Name, FontSize = 12.5, Foreground = Theme.B(t.Text1), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 220, VerticalAlignment = VerticalAlignment.Center },
            },
        };
        var chip = new Border
        {
            Background = Theme.B(t.Page),
            BorderBrush = Theme.B(t.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 7, 12, 7),
            HorizontalAlignment = Post.Mine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Child = row,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip, "Open " + file.Name);
        return Pressable(chip, () =>
        {
            if (Uri.TryCreate(file.Url, UriKind.Absolute, out var uri)) _ = OpenInBrowserAsync(uri);
        });
    }
}
