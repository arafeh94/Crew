using Crew.App.Services;
using Crew.Core.Teams;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Teams chats in the title bar (a <see cref="TitleBarPanelButton"/>): the badge counts the chats with something
/// unread, the chats drop down on a click (Ctrl+Shift+M too), the Chats tab opens on a double-click. It hears the
/// engine's events for the window's life, whatever is open, and passes them to the chat views: the badge and the
/// toast for a new message (with a reply box) work even when no chat view is open. A new message while Crew isn't the
/// window in front is a Windows notification instead (<see cref="ChatNotifications"/>, unless Settings turned them off).
/// </summary>
internal sealed class ChatButton
{
    private readonly TitleBarPanelButton _host;
    private readonly ChatPanel _panel = new();
    private readonly List<IChatView> _views = [];
    private readonly Action _unhook;
    private string? _openAt;

    /// <param name="windowOnScreen">Crew's window is on screen: shown and not minimised.</param>
    public ChatButton(Func<bool> windowOnScreen)
    {
        WindowOnScreen = windowOnScreen;
        _host = new TitleBarPanelButton(ChatGlyphs.Message, "Chats", _panel.Root);
        _host.Shortcut(Windows.System.VirtualKey.M, Windows.System.VirtualKeyModifiers.Control | Windows.System.VirtualKeyModifiers.Shift);
        _views.Add(_panel);
        _host.Opened += () =>
        {
            _panel.Opened(_openAt);
            _openAt = null;
        };
        _host.Closed += () =>
        {
            _panel.Closed();
            DropdownClosed?.Invoke();
        };

        // The engine's and the clock's events come on any thread: passed on, on the UI thread.
        Action changed = () => App.RunOnUi(() => { foreach (var v in _views) v.ChatsChanged(); });
        Action<int> unread = n => App.RunOnUi(() => _host.SetBadge(n));
        Action<ChatArrival> arrived = a => App.RunOnUi(() => Arrived(a));
        Action<string, ConversationChange> conversation = (id, change) => App.RunOnUi(() => { foreach (var v in _views) v.ConversationChanged(id, change); });
        Action presence = () => App.RunOnUi(() => { foreach (var v in _views) v.PresenceChanged(); });
        var chat = TeamsChat.Instance;
        chat.Changed += changed;
        chat.UnreadChanged += unread;
        chat.MessageArrived += arrived;
        chat.ConversationChanged += conversation;
        TeamsClock.Instance.Changed += presence;
        _unhook = () =>
        {
            chat.Changed -= changed;
            chat.UnreadChanged -= unread;
            chat.MessageArrived -= arrived;
            chat.ConversationChanged -= conversation;
            TeamsClock.Instance.Changed -= presence;
        };
        _host.SetBadge(chat.Unread);
    }

    /// <summary>The title-bar button with its dropdown, for the title bar's row.</summary>
    public TitleBarPanelButton Host => _host;

    /// <summary>The dropdown's content, for a host that adds to it (the Chats tab's ways in).</summary>
    public ChatPanel Panel => _panel;

    /// <summary>Whether Crew's window is on screen (shown, not minimised): its own toasts only then.</summary>
    public Func<bool> WindowOnScreen { get; }

    /// <summary>The dropdown closed (the tab may take back the chat it shows).</summary>
    public event Action? DropdownClosed;

    /// <summary>Another view of the chats (the Chats tab): it gets the engine's news too.</summary>
    public void Add(IChatView view)
    {
        if (!_views.Contains(view)) _views.Add(view);
    }

    /// <summary>Stops listening: the window closed (a theme change makes a new one).</summary>
    public void Unhook()
    {
        _unhook();
        _host.Close();
    }

    /// <summary>Opens the dropdown (at a chat when given; already open, it shows that chat).</summary>
    public void Open(string? chatId)
    {
        if (_host.IsOpen)
        {
            if (chatId is not null) _panel.ShowChat(chatId);
            return;
        }
        _openAt = chatId;
        _host.Open();
    }

    /// <summary>Closes the dropdown.</summary>
    public void Close() => _host.Close();

    /// <summary>
    /// A message from someone, unless its chat is on screen: with Crew in front, a toast with a reply box; else a
    /// Windows notification (<see cref="ChatNoticeWay"/>).
    /// </summary>
    private void Arrived(ChatArrival a)
    {
        var post = a.Post;
        var onScreen = WindowOnScreen();
        var chat = a.Chat ?? TeamsChat.Instance.Chats.FirstOrDefault(c => c.Id == post.ChatId);
        var way = ChatNotices.Way(post,
            chatOnScreen: onScreen && _views.Any(v => v.Shows(post.ChatId)),
            crewInFront: onScreen && CrewInFront, // the check every Windows notification uses (Toasts.ShowPassing)
            windowOnScreen: onScreen,
            windowsNotifications: AppHost.Instance.Settings.TeamsChatNotify);
        if (way != ChatNoticeWay.None && PhoneService.PhoneOpen) return; // seen on the phone; the badge still counts it
        if (way == ChatNoticeWay.Windows) ChatNotifications.Show(post, chat);
        if (way != ChatNoticeWay.InWindow) return;
        var from = post.FromName.Length > 0 ? post.FromName : "Someone";
        CrewToast.ShowMessage(_host.Button, from, ChatNotices.Title(post, chat), ChatView.Summary(post),
            async text =>
            {
                var sent = await TeamsChat.Instance.SendAsync(post.ChatId, text);
                if (!sent.Ok) Toast(_host.Button, sent.Error ?? "Couldn't send.", error: true);
                return sent.Ok;
            },
            () => Open(post.ChatId));
    }
}
