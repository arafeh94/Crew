using Crew.App.Services;
using Crew.Core.Settings;
using Crew.Core.Teams;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Chats tab's right pane: who the chat is with (their face, clock state, Teams and their issues on the board),
/// what they have in progress, and the issues named in this chat. Its cards are kept by key: a new message or a
/// change to an issue changes only what it touches.
/// </summary>
internal sealed class ChatDetails
{
    private readonly string _background;
    private readonly Grid _faceHolder = new() { Width = 64, Height = 64, HorizontalAlignment = HorizontalAlignment.Center };
    private PresenceFace? _face;
    private GroupFaces? _groupFaces;
    private readonly TextBlock _name;
    private readonly TextBlock _line;
    private readonly Ellipse _dot = Presence.Dot(8);
    private readonly StackPanel _lineRow;
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Button _teams;
    private readonly Button _issues;
    private readonly StackPanel _progressBlock;
    private readonly StackPanel _progress = new() { Spacing = 8 };
    private readonly StackPanel _inChatBlock;
    private readonly StackPanel _inChat = new() { Spacing = 8 };
    private readonly Dictionary<string, ChatIssueCard> _progressCards = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ChatIssueCard> _inChatCards = new(StringComparer.OrdinalIgnoreCase);
    private readonly StackPanel _body;
    private ChatThread? _chat;
    private TeamMember? _member;

    /// <param name="showIssues">The board filtered to a Jira person (their account id).</param>
    public ChatDetails(string background, Action<string> showIssues)
    {
        _background = background;
        var t = Theme.Current;
        _name = new TextBlock
        {
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.B(t.Text1),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _line = new TextBlock { FontSize = 12, Foreground = Theme.B(t.Text2), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        _lineRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, Children = { _dot, _line } };
        _teams = CrewButton(ChatGlyphs.OpenInTab, "Teams");
        _teams.Click += async (_, _) => await ChatSession.OpenInTeamsAsync(_teams, _chat?.WebUrl);
        Hint(_teams, "Open this chat in Teams");
        _issues = CrewButton(ChatGlyphs.Issues, "Issues");
        _issues.Click += (_, _) => { if (_member is { } m) showIssues(m.AccountId); };
        Hint(_issues, "Their issues on the board");
        _buttons.Children.Add(_teams);
        _buttons.Children.Add(_issues);
        _progressBlock = new StackPanel { Spacing = 10, Children = { ChatSession.Caps("In progress"), _progress } };
        _inChatBlock = new StackPanel { Spacing = 10, Children = { ChatSession.Caps("In this chat"), _inChat } };
        var top = new StackPanel { Spacing = 8, Children = { _faceHolder, _name, _lineRow } };
        _body = new StackPanel { Spacing = 20, Padding = new Thickness(16, 20, 16, 20), Children = { top, _buttons, _progressBlock, _inChatBlock } };
        Root = new ScrollViewer
        {
            Content = _body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
    }

    public FrameworkElement Root { get; }

    /// <summary>The pane's body, for a part added after the buttons (a group's members).</summary>
    internal StackPanel Body => _body;

    /// <summary>The chat on show.</summary>
    public ChatThread? Chat => _chat;

    /// <summary>A chat (or the same one changed): the person or the group, and their issues.</summary>
    public void Show(ChatThread chat)
    {
        _chat = chat;
        FrameworkElement face;
        if (chat.Kind == ChatKind.Group)
        {
            _groupFaces ??= new GroupFaces(chat.Members, 64, _background);
            _groupFaces.Show(chat.Members);
            face = _groupFaces.Root;
            _member = null;
        }
        else
        {
            _face ??= new PresenceFace(chat.With?.Name, 64, _background);
            _face.Rename(chat.With?.Name);
            face = _face.Root;
            _member = chat.With is { } with ? ChatView.JiraOf(with, AppHost.Instance.Settings.Team, PeopleNames.EmailOf) : null;
        }
        if (_faceHolder.Children.Count != 1 || !ReferenceEquals(_faceHolder.Children[0], face))
        {
            _faceHolder.Children.Clear();
            _faceHolder.Children.Add(face);
        }
        if (_name.Text != chat.Title) _name.Text = chat.Title;
        _issues.Visibility = _member is null ? Visibility.Collapsed : Visibility.Visible;
        _teams.Visibility = chat.WebUrl is { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        ShowPresence();
        ShowInProgress();
        GroupShown?.Invoke(chat);
    }

    /// <summary>Raised when a chat shows (a group's members follow).</summary>
    public event Action<ChatThread>? GroupShown;

    /// <summary>The clock changed: the state line and the dot.</summary>
    public void ShowPresence()
    {
        if (_chat is not { } chat) return;
        string line;
        if (chat.Kind == ChatKind.Group)
        {
            line = ChatView.HeadCount(chat, TeamsClock.Instance.Team, ChatSession.MeOnline);
            Presence.PaintDot(_dot, null);
        }
        else
        {
            var clock = ChatSession.Clock(chat.With?.UserId);
            _face?.Show(clock);
            Presence.PaintDot(_dot, clock?.State);
            line = ChatView.PresenceLine(clock);
        }
        if (_line.Text != line) _line.Text = line;
        _lineRow.Visibility = line.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The person's issues in progress (the projects' open issues assigned to them): shown when there are any.</summary>
    public void ShowInProgress()
    {
        var keys = _member is { } m
            ? ChatIssues.Open.Where(i => i.Assignee?.AccountId == m.AccountId && i.StatusCategory == "indeterminate")
                .OrderByDescending(i => i.Updated).Take(6).Select(i => i.Key).ToList()
            : [];
        ShowCards(_progress, _progressCards, keys);
        _progressBlock.Visibility = keys.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The issues the chat's messages name, newest message first.</summary>
    public void ShowKeys(IReadOnlyList<ChatPost> posts)
    {
        var keys = ChatView.KeysIn(posts, AppHost.Instance.Settings.ProjectKeys).Take(8).ToList();
        ShowCards(_inChat, _inChatCards, keys);
        _inChatBlock.Visibility = keys.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowCards(StackPanel panel, Dictionary<string, ChatIssueCard> kept, IReadOnlyList<string> keys)
    {
        var seq = new List<UIElement>(keys.Count);
        foreach (var key in keys)
        {
            if (!kept.TryGetValue(key, out var card)) kept[key] = card = new ChatIssueCard(key, Theme.Current.Card);
            seq.Add(card.Root);
        }
        ChatThreadView.Arrange(panel, seq);
    }
}
