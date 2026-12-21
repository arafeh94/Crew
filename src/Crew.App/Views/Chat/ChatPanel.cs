using Crew.App.Services;
using Crew.Core.Teams;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>A view of the chats (the title bar's dropdown, the Chats tab): the engine's news, passed on by <see cref="ChatButton"/>.</summary>
internal interface IChatView
{
    /// <summary>The chat list or chat's state changed (a message, a read, a rename, Connect).</summary>
    void ChatsChanged();

    /// <summary>The Teams clock changed: people's states.</summary>
    void PresenceChanged();

    /// <summary>The open chat's messages changed.</summary>
    void ConversationChanged(string chatId, ConversationChange change);

    /// <summary>Whether it's on screen with this chat open (no toast for its messages then).</summary>
    bool Shows(string chatId);
}

/// <summary>
/// First use, or chat not possible: why, and the one thing to do. Connect asks Microsoft to allow Crew's chat
/// permissions (its window opens from this click, never on its own); without a Microsoft account, Settings.
/// </summary>
internal sealed class ChatConnect
{
    private readonly TextBlock _body;
    private readonly Button _go;
    private bool _busy;
    private Action? _action;

    public ChatConnect()
    {
        var t = Theme.Current;
        var badge = new Border
        {
            Width = 52,
            Height = 52,
            CornerRadius = new CornerRadius(26),
            Background = Theme.Soft(t.Accent),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new FontIcon { Glyph = ChatGlyphs.Message, FontSize = 22, Foreground = Theme.B(t.AccentText) },
        };
        var title = new TextBlock
        {
            Text = "Chat with your team",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.B(t.Text1),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _body = new TextBlock
        {
            FontSize = 13,
            Foreground = Theme.B(t.Text2),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            MaxWidth = 280,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _go = CrewButton(ChatGlyphs.Message, "Connect", primary: true);
        _go.HorizontalAlignment = HorizontalAlignment.Center;
        _go.Click += (_, _) => _action?.Invoke();
        Root = new StackPanel
        {
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(16),
            Children = { badge, title, _body, _go },
        };
    }

    public FrameworkElement Root { get; }

    /// <summary>The words and the button for the engine's state.</summary>
    public void Show(TeamsChat.ChatState state)
    {
        if (!TeamsClock.Connected || state == TeamsChat.ChatState.NoAccount)
            Set("Connect your Microsoft account in Settings first: chats go through Microsoft Teams.", "\uE713", "Settings", () => App.ShowSettings("microsoft"));
        else if (state == TeamsChat.ChatState.SignedOut)
            Set("Microsoft signed you out. Sign in again in Settings.", "\uE713", "Settings", () => App.ShowSettings("microsoft"));
        else if (state == TeamsChat.ChatState.Refused)
            Set("Your organisation doesn't let Crew use Teams chats yet. An admin can allow it for Crew's app.", "\uE72C", "Retry", () => _ = RetryAsync());
        else
            Set("Your Microsoft Teams chats, one to one and in groups: the same chats as the Teams app, sent as you.", ChatGlyphs.Message, "Connect", () => _ = ConnectAsync());
    }

    private void Set(string body, string glyph, string label, Action action)
    {
        _body.Text = body;
        Relabel(_go, glyph, label);
        _action = action;
    }

    private async Task ConnectAsync()
    {
        if (_busy) return;
        _busy = true;
        _go.IsEnabled = false;
        try
        {
            if (!await TeamsChat.Instance.ConnectAsync() && TeamsChat.Instance.Error is { } why)
                Toast(Root, why, error: true);
        }
        finally
        {
            _busy = false;
            _go.IsEnabled = true;
        }
    }

    private async Task RetryAsync()
    {
        if (_busy) return;
        _busy = true;
        _go.IsEnabled = false;
        try
        {
            var read = await TeamsChat.Instance.RefreshAsync();
            if (!read.Ok) Toast(Root, read.Error ?? "Teams still refuses.", error: true);
        }
        finally
        {
            _busy = false;
            _go.IsEnabled = true;
        }
    }

    /// <summary>Chat can't go on until the user does something (Connect, Settings).</summary>
    public static bool Blocked =>
        !TeamsClock.Connected || TeamsChat.Instance.State is TeamsChat.ChatState.NeedsConsent or TeamsChat.ChatState.NoAccount
            or TeamsChat.ChatState.Refused or TeamsChat.ChatState.SignedOut;
}

/// <summary>
/// The title bar's chats (a dropdown under the chat button): the list, or a conversation with Back; Connect the first
/// time. Reads Teams when it opens, and listens to the engine's events while it's open.
/// </summary>
internal sealed class ChatPanel : IChatView
{
    private const string View = "dropdown";
    private readonly Grid _root;
    private readonly Grid _listPage = new() { RowSpacing = 14 };
    private readonly Grid _header = new();
    private readonly StackPanel _headerActions = new() { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly ChatListView _list;
    private readonly ChatThreadView _thread;
    private readonly ChatConnect _connect = new();
    private readonly ChatNewView _new = new(back: true);
    private bool _inThread;
    private bool _inNew;

    public ChatPanel()
    {
        var t = Theme.Current;
        _list = new ChatListView(t.Card);
        _list.Opened += chat => _ = ShowThreadAsync(chat);
        _list.PersonPicked += (person, at) => _ = PersonAsync(person, at);
        _thread = new ChatThreadView(t.Card) { Back = ShowList };
        _new.Back = ShowList;
        _new.Created += chat => { _inNew = false; _ = ShowThreadAsync(chat); };
        var newChat = ChatSession.HeaderButton(ChatGlyphs.NewChat, "New chat");
        newChat.Click += (_, _) => ShowNew();
        _headerActions.Children.Add(newChat);
        _header.Children.Add(new TextBlock
        {
            Text = "Chats",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.B(t.Text1),
            VerticalAlignment = VerticalAlignment.Center,
        });
        _header.Children.Add(_headerActions);
        _header.MinHeight = 32;
        _listPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _listPage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_list.Root, 1);
        _listPage.Children.Add(_header);
        _listPage.Children.Add(_list.Root);
        _root = new Grid
        {
            Width = 360,
            Height = 560,
            Padding = new Thickness(8, 14, 8, 10),
            Background = Theme.B(t.Card),
            Children = { _listPage, _thread.Root, _new.Root, _connect.Root },
        };
        ShowState();
    }

    public FrameworkElement Root => _root;

    /// <summary>The dropdown is open.</summary>
    public bool IsOpen { get; private set; }

    /// <summary>The chat the conversation shows, while it does.</summary>
    public string? ShownChat => IsOpen && _inThread ? _thread.Chat?.Id : null;

    /// <summary>A header button of the list (New chat, Open in a tab).</summary>
    public void AddListAction(Button b) => _headerActions.Children.Add(b);

    /// <summary>A header button of the conversation (Open in a tab; Members, for groups only).</summary>
    public void AddThreadAction(Button b, Func<ChatThread, bool>? showFor = null) => _thread.AddAction(b, showFor);

    /// <summary>The conversation, for a host that adds to it.</summary>
    public ChatThreadView Thread => _thread;

    /// <summary>The dropdown opened: the list (or <paramref name="chatId"/>'s conversation), read from Teams now.</summary>
    public void Opened(string? chatId)
    {
        IsOpen = true;
        ChatSession.Show(View, true);
        if (chatId is not null && TeamsChat.Instance.Chats.FirstOrDefault(c => c.Id == chatId) is { } chat) _ = ShowThreadAsync(chat);
        else ShowList();
        if (ShowState() || TeamsChat.Instance.State == TeamsChat.ChatState.Idle) _ = RefreshAsync();
    }

    /// <summary>Shows a chat while the dropdown is open.</summary>
    public void ShowChat(string chatId)
    {
        if (TeamsChat.Instance.Chats.FirstOrDefault(c => c.Id == chatId) is { } chat) _ = ShowThreadAsync(chat);
    }

    public void Closed()
    {
        IsOpen = false;
        _thread.Leave();
        ChatSession.Show(View, false);
    }

    public void ChatsChanged()
    {
        ShowState();
        _list.Render();
        if (_thread.Chat is { } open && TeamsChat.Instance.Chats.FirstOrDefault(c => c.Id == open.Id) is { } now) _thread.Update(now);
    }

    public void PresenceChanged()
    {
        _list.ShowPresence();
        _thread.ShowPresence();
    }

    public void ConversationChanged(string chatId, ConversationChange change)
    {
        if (_thread.Chat?.Id == chatId) _thread.Apply(change);
    }

    public bool Shows(string chatId) => ShownChat == chatId;

    private async Task RefreshAsync()
    {
        _list.Loading(TeamsChat.Instance.Chats.Count == 0);
        var read = await TeamsChat.Instance.RefreshAsync();
        _list.Loading(false);
        ShowState();
        if (!read.Ok && read.Problem is not (ChatProblem.NeedsSignIn or ChatProblem.SignedOut or ChatProblem.Forbidden))
            Toast(_root, read.Error ?? "Couldn't read your chats.", error: true);
    }

    /// <summary>Connect when chat can't go on, else the list or the conversation. True when chat works.</summary>
    private bool ShowState()
    {
        var blocked = ChatConnect.Blocked;
        _connect.Show(TeamsChat.Instance.State);
        _connect.Root.Visibility = blocked ? Visibility.Visible : Visibility.Collapsed;
        _listPage.Visibility = !blocked && !_inThread && !_inNew ? Visibility.Visible : Visibility.Collapsed;
        _thread.Root.Visibility = !blocked && _inThread ? Visibility.Visible : Visibility.Collapsed;
        _new.Root.Visibility = !blocked && _inNew ? Visibility.Visible : Visibility.Collapsed;
        return !blocked;
    }

    private async Task ShowThreadAsync(ChatThread chat)
    {
        _inNew = false;
        _inThread = true;
        ShowState();
        _thread.Showing = IsOpen;
        var open = _thread.OpenAsync(chat);
        _thread.FocusBox();
        await open;
    }

    private void ShowList()
    {
        if (_inThread) _thread.Leave();
        _inThread = _inNew = false;
        ShowState();
        _list.Render();
    }

    /// <summary>New chat, in place of the list.</summary>
    private void ShowNew()
    {
        _new.Reset();
        _inNew = true;
        ShowState();
        _new.OpenPeople();
    }

    /// <summary>Someone online was clicked: their chat (Teams makes it the first time).</summary>
    private async Task PersonAsync(ChatPerson person, FrameworkElement at)
    {
        var made = await TeamsChat.Instance.ChatWithAsync(person);
        if (made.Ok) await ShowThreadAsync(made.Value!);
        else if (!ShowState()) return;
        else Toast(at, made.Error ?? "Couldn't open the chat.", error: true);
    }
}
