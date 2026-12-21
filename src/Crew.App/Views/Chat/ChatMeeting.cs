using Crew.App.Services;
using Crew.Core.Teams;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A meeting posted in a chat, drawn in place of its bubble: a camera tile, the meeting's name, who started it and
/// when, "In progress" while the call going on is this one, and Join.
/// </summary>
internal sealed class ChatMeetingCard
{
    private readonly TextBlock _title;
    private readonly TextBlock _by;
    private readonly StackPanel _live;
    private readonly Button _join;
    private ChatPost _post;
    private bool? _isLive;

    /// <param name="behind">The colour the conversation sits on (the card takes the other surface).</param>
    public ChatMeetingCard(ChatPost post, string behind)
    {
        var t = Theme.Current;
        _post = post;
        var tile = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(8),
            Background = Theme.Soft(t.Success),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new FontIcon { Glyph = ChatGlyphs.Video, FontSize = 16, Foreground = Theme.B(t.SuccessText) },
        };
        _title = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(t.Text1), TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
        _by = new TextBlock { FontSize = 12, Foreground = Theme.B(t.Text2), TextTrimming = TextTrimming.CharacterEllipsis };
        var names = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { _title, _by } };
        var top = new Grid { ColumnSpacing = 10 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(names, 1);
        top.Children.Add(tile);
        top.Children.Add(names);

        _live = ChatSession.LiveLabel();
        _join = ChatSession.JoinButton(small: true);
        _join.HorizontalAlignment = HorizontalAlignment.Right;
        _join.Click += async (_, _) => await ChatSession.OpenInTeamsAsync(_join, _post.Meeting?.JoinUrl, "Teams gave no join link.");
        Hint(_join, "Join in Teams");
        var foot = new Grid { ColumnSpacing = 8 };
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_join, 1);
        foot.Children.Add(_live);
        foot.Children.Add(_join);

        Root = new Border
        {
            MinWidth = 220,
            MaxWidth = 280,
            Background = Theme.B(behind == t.Page ? t.Card : t.Page),
            BorderBrush = Theme.B(t.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12),
            Child = new StackPanel { Spacing = 12, Children = { top, foot } },
        };
        Show(post);
        SetLive(false);
    }

    public Border Root { get; }

    /// <summary>The post again (an edit): its name and line.</summary>
    public void Show(ChatPost post)
    {
        _post = post;
        var title = ChatView.MeetingTitle(post);
        if (_title.Text != title) _title.Text = title;
        var by = ChatView.StartedBy(post);
        if (_by.Text != by) _by.Text = by;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Root, $"Meeting: {title}, {by}{(_isLive == true ? ", in progress" : "")}");
    }

    /// <summary>The call going on is this meeting: "In progress" and a green Join; else a plain Join.</summary>
    public void SetLive(bool on)
    {
        if (_isLive == on) return;
        _isLive = on;
        _live.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        ChatSession.PaintJoin(_join, on);
        Show(_post);
    }
}

/// <summary>
/// The bar under a conversation's header while a call goes on in the chat: "Meeting in progress", who started it and
/// when, and Join.
/// </summary>
internal sealed class ChatLiveBar
{
    private readonly TextBlock _by;
    private readonly Button _join;
    private string? _url;

    public ChatLiveBar()
    {
        var t = Theme.Current;
        var dot = new Ellipse { Width = 8, Height = 8, Fill = Theme.B(t.Success), VerticalAlignment = VerticalAlignment.Center };
        var words = new TextBlock { Text = ChatView.LiveWords, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(t.Text1) };
        _by = new TextBlock { FontSize = 12, Foreground = Theme.B(t.Text2), TextTrimming = TextTrimming.CharacterEllipsis };
        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { words, _by } };
        _join = ChatSession.JoinButton(small: true);
        _join.Click += async (_, _) => await ChatSession.OpenInTeamsAsync(_join, _url, "Teams gave no join link.");
        Hint(_join, "Join in Teams");
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(text, 1);
        Grid.SetColumn(_join, 2);
        grid.Children.Add(dot);
        grid.Children.Add(text);
        grid.Children.Add(_join);
        Root = new Border
        {
            Background = Theme.Soft(t.Success),
            BorderBrush = Theme.B(t.Success, 0x55),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 10, 8),
            Margin = new Thickness(0, 10, 0, 0),
            Child = grid,
        };
    }

    public Border Root { get; }

    /// <summary>The call and where its Join goes (the meeting's link, else the chat in Teams).</summary>
    /// <param name="myId">The user's Microsoft id, when known ("You started it").</param>
    public void Show(ChatCall live, string? joinUrl, string? myId)
    {
        _url = joinUrl;
        var by = ChatView.LiveLine(live, myId);
        if (_by.Text != by) _by.Text = by;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Root, $"{ChatView.LiveWords}, {by}");
    }
}
