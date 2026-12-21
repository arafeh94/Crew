using Crew.App.Services;
using Crew.Core.Teams;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The title bar's chat button: a badge with the chats that have something unread, the chats in a dropdown on a
/// click (Ctrl+Shift+M too), the Chats tab on a double-click. It hears the engine's events for the window's life,
/// whatever is open, and passes them to the chat views: the badge and the toast for a new message (with a reply box)
/// work even when no chat view is open.
/// </summary>
internal sealed class ChatButton
{
    /// <summary>Two clicks closer than this are a double-click.</summary>
    private static readonly TimeSpan DoubleClick = TimeSpan.FromMilliseconds(500);

    private readonly Button _button;
    private readonly InfoBadge _badge = new()
    {
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, 4, 6, 0),
        IsHitTestVisible = false,
        Background = Theme.B(Theme.Current.Accent),
        Visibility = Visibility.Collapsed,
    };
    private readonly Flyout _flyout;
    private readonly ChatPanel _panel = new();
    private readonly List<IChatView> _views = [];
    private readonly Action _unhook;
    private string? _openAt;
    private DateTimeOffset _lastClick;
    private DateTimeOffset _closedAt;

    public ChatButton(Func<bool> windowShown)
    {
        WindowShown = windowShown;
        _button = CaptionButton(new FontIcon { Glyph = ChatGlyphs.Message, FontSize = 15 }, "Chats");
        Root = new Grid { Children = { _button, _badge } };
        _views.Add(_panel);
        _flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedRight,
            Content = _panel.Root,
            FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
            {
                BasedOn = FlyoutBase(),
                Setters =
                {
                    new Setter(Control.PaddingProperty, new Thickness(0)),
                    new Setter(FrameworkElement.MaxWidthProperty, 420.0),
                    new Setter(FrameworkElement.MaxHeightProperty, 720.0),
                    new Setter(Control.BackgroundProperty, Theme.B(Theme.Current.Card)),
                },
            },
            // A second click on the button reaches it through the dropdown's overlay: a double-click opens the tab.
            OverlayInputPassThroughElement = _button,
        };
        _flyout.Opened += (_, _) =>
        {
            _panel.Opened(_openAt);
            _openAt = null;
        };
        _flyout.Closed += (_, _) =>
        {
            _closedAt = DateTimeOffset.UtcNow;
            _panel.Closed();
            DropdownClosed?.Invoke();
        };
        _button.Click += (_, _) => Clicked();

        // The engine's and the clock's events come on any thread: passed on, on the UI thread.
        Action changed = () => App.RunOnUi(() => { foreach (var v in _views) v.ChatsChanged(); });
        Action<int> unread = n => App.RunOnUi(() => ShowUnread(n));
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
        ShowUnread(chat.Unread);
    }

    /// <summary>The button with its badge, for the title bar.</summary>
    public Grid Root { get; }

    /// <summary>The button (its height follows the caption buttons').</summary>
    public Button Button => _button;

    /// <summary>The dropdown, for a host that adds to it (the Chats tab's ways in).</summary>
    public ChatPanel Panel => _panel;

    /// <summary>Whether Crew's window is on screen: toasts only then.</summary>
    public Func<bool> WindowShown { get; }

    /// <summary>A double-click: the Chats tab (null: no tab yet).</summary>
    public Action? OpenTab { get; set; }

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
        if (_flyout.IsOpen) _flyout.Hide();
    }

    /// <summary>Opens the dropdown (at a chat when given; already open, it shows that chat).</summary>
    public void Open(string? chatId)
    {
        if (_flyout.IsOpen)
        {
            if (chatId is not null) _panel.ShowChat(chatId);
            return;
        }
        _openAt = chatId;
        _flyout.ShowAt(_button);
    }

    /// <summary>Closes the dropdown.</summary>
    public void Close()
    {
        if (_flyout.IsOpen) _flyout.Hide();
    }

    private void Clicked()
    {
        var now = DateTimeOffset.UtcNow;
        var twice = now - _lastClick < DoubleClick;
        _lastClick = now;
        if (twice && OpenTab is { } tab)
        {
            _lastClick = default;
            Close();
            tab();
            return;
        }
        if (_flyout.IsOpen)
        {
            Close();
            return;
        }
        if (now - _closedAt < TimeSpan.FromMilliseconds(300)) return; // this click's press closed it (light dismiss)
        Open(null);
    }

    private void ShowUnread(int n)
    {
        _badge.Value = n;
        _badge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_button, n > 0 ? $"Chats, {n} unread" : "Chats");
    }

    /// <summary>A message from someone: a toast with a reply box, unless its chat is on screen or Crew isn't.</summary>
    private void Arrived(ChatArrival a)
    {
        var post = a.Post;
        if (post.Mine || !WindowShown() || _views.Any(v => v.Shows(post.ChatId))) return;
        var chat = a.Chat ?? TeamsChat.Instance.Chats.FirstOrDefault(c => c.Id == post.ChatId);
        var from = post.FromName.Length > 0 ? post.FromName : "Someone";
        var title = chat is { Kind: ChatKind.Group } ? $"{ChatView.FirstName(from)} · {chat.Title}" : from;
        CrewToast.ShowMessage(_button, from, title, ChatView.Summary(post),
            async text =>
            {
                var sent = await TeamsChat.Instance.SendAsync(post.ChatId, text);
                if (!sent.Ok) Toast(_button, sent.Error ?? "Couldn't send.", error: true);
                return sent.Ok;
            },
            () => Open(post.ChatId));
    }
}
