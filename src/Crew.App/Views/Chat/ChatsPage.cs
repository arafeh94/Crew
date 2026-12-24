using Crew.App.Services;
using Crew.Core.Teams;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Chats tab: the chat list, the conversation, and the details pane (who it's with, their issues in progress, the
/// issues named in the chat; Details shows or hides it). The same list and conversation as the title bar's dropdown.
/// One page for the window's life; Teams is read when the tab comes to the front, when a chat opens and through the
/// engine's events.
/// </summary>
internal sealed class ChatsPage : IChatView
{
    private const string View = "tab";
    private readonly Grid _root = new();
    private readonly Grid _columns = new();
    private readonly ChatListView _list;
    private readonly ChatThreadView _thread;
    private readonly ChatDetails _details;
    private readonly ChatConnect _connect = new();
    private readonly ChatNewView _new;
    private readonly FrameworkElement _pick;
    private readonly Border _detailsColumn;
    private readonly Border _detailsRule;
    private readonly Button _detailsToggle;
    private readonly StackPanel _listActions = new() { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly InfoBadge _badge = new()
    {
        Background = Theme.B(Theme.Current.Accent),
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed,
    };
    private bool _detailsOn = true;
    private bool _shown;
    private bool _read;
    private Task? _refresh;
    /// <summary>A chat asked for before the list had it (Crew started from its notification): opened once the list is read.</summary>
    private string? _wanted;

    public ChatsPage()
    {
        var t = Theme.Current;
        _list = new ChatListView(t.Page, chips: true);
        _list.Opened += chat => _ = OpenAsync(chat);
        _list.PersonPicked += (person, at) => _ = PersonAsync(person, at);
        _thread = new ChatThreadView(t.Page);
        _details = new ChatDetails(t.Page);
        _new = new ChatNewView(back: false, t.Page);
        _thread.MessagesChanged += () => _details.ShowKeys(_thread.Posts);

        _detailsToggle = ChatSession.HeaderButton(ChatGlyphs.Details, "Hide details");
        _detailsToggle.Click += (_, _) => { _detailsOn = !_detailsOn; ShowDetails(); };
        _thread.AddAction(_detailsToggle);

        // The list's column: "Chats" and its actions, then the list.
        var head = new Grid { MinHeight = 32 };
        head.Children.Add(new TextBlock { Text = "Chats", FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(t.Text1), VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(_listActions);
        var left = new Grid { RowSpacing = 14, Padding = new Thickness(12, 16, 12, 12) };
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_list.Root, 1);
        left.Children.Add(head);
        left.Children.Add(_list.Root);

        // The middle: the conversation, or a word on picking one.
        _pick = new StackPanel
        {
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new FontIcon { Glyph = ChatGlyphs.Message, FontSize = 28, Foreground = Theme.B(t.Text3) },
                new TextBlock { Text = "Pick a chat", FontSize = 13, Foreground = Theme.B(t.Text3), HorizontalAlignment = HorizontalAlignment.Center },
            },
        };
        _thread.Root.Visibility = Visibility.Collapsed;
        _new.Root.Visibility = Visibility.Collapsed;
        _new.Created += (chat, draft) =>
        {
            if (draft is not null) _thread.SetDraft(chat.Id, draft);
            _ = OpenAsync(chat);
        };
        var newChat = ChatSession.HeaderButton(ChatGlyphs.NewChat, "New chat");
        newChat.Click += (_, _) => ShowNew();
        _listActions.Children.Add(newChat);
        var middle = new Grid { Padding = new Thickness(24, 16, 24, 16), Children = { _pick, _thread.Root, _new.Root } };

        _detailsRule = new Border { Width = 1, Background = Theme.B(t.Border) };
        _detailsColumn = new Border { Child = _details.Root };

        _columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        _columns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _columns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _columns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var listRule = new Border { Width = 1, Background = Theme.B(t.Border) };
        Grid.SetColumn(listRule, 1);
        Grid.SetColumn(middle, 2);
        Grid.SetColumn(_detailsRule, 3);
        Grid.SetColumn(_detailsColumn, 4);
        _detailsColumn.Width = 300;
        _columns.Children.Add(left);
        _columns.Children.Add(listRule);
        _columns.Children.Add(middle);
        _columns.Children.Add(_detailsRule);
        _columns.Children.Add(_detailsColumn);
        _root.Children.Add(_columns);
        _root.Children.Add(_connect.Root);
        Header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new TextBlock { Text = "Chats" }, _badge } };
        ShowUnread(TeamsChat.Instance.Unread);
        ShowDetails();
        ShowState();
    }

    public FrameworkElement Root => _root;

    /// <summary>The tab's header: "Chats" and the unread count.</summary>
    public FrameworkElement Header { get; }

    /// <summary>A header button of the list (New chat).</summary>
    public void AddListAction(Button b) => _listActions.Children.Add(b);

    /// <summary>The conversation, for a host that adds to it.</summary>
    public ChatThreadView Thread => _thread;

    /// <summary>The chat on show, if any.</summary>
    public string? ChatId => _thread.Chat?.Id;

    /// <summary>
    /// The tab came to the front (or went): the checker may run, the list and the open chat are read again, and the
    /// chat's new messages mark it read while it's in front.
    /// </summary>
    public void Shown(bool on)
    {
        if (_shown == on) return;
        _shown = on;
        ChatSession.Show(View, on);
        if (!on)
        {
            _thread.Leave();
            _new.Leave();
            return;
        }
        _refresh = RefreshAsync();
        if (InNew)
        {
            _new.ChatsChanged(); // the one person's chat, followed again
            return;
        }
        _thread.Showing = true;
        if (_thread.Chat is { } chat && !ChatConnect.Blocked) _ = _thread.OpenAsync(chat);
    }

    /// <summary>The dropdown closed: when it had opened another chat, Teams follows this tab's chat again.</summary>
    public void TakeBack()
    {
        if (_shown && !InNew && _thread.Chat is { } chat && TeamsChat.Instance.OpenChatId != chat.Id) _ = _thread.OpenAsync(chat);
    }

    /// <summary>
    /// Opens a chat here (from the dropdown's Open in a tab, a person's Message, a notification): at once when the list
    /// has it, else after the list is read.
    /// </summary>
    public void Open(string chatId)
    {
        _wanted = null;
        if (TeamsChat.Instance.Find(chatId) is { } chat)
        {
            _ = OpenAsync(chat);
            return;
        }
        _wanted = chatId;
        if (_shown && _refresh is null or { IsCompleted: true }) _refresh = RefreshAsync();
    }

    public void ChatsChanged()
    {
        ShowState();
        _list.Render();
        ShowUnread(TeamsChat.Instance.Unread);
        _new.ChatsChanged();
        if (_thread.Chat is { } open && TeamsChat.Instance.Chats.FirstOrDefault(c => c.Id == open.Id) is { } now)
        {
            _thread.Update(now);
            if (_details.Chat?.Id == now.Id) _details.Show(now);
        }
    }

    public void PresenceChanged()
    {
        _list.ShowPresence();
        _thread.ShowPresence();
        _new.Existing.ShowPresence();
        _details.ShowPresence();
    }

    public void ConversationChanged(string chatId, ConversationChange change)
    {
        if (_thread.Chat?.Id == chatId) _thread.Apply(change);
        if (_new.Existing.Chat?.Id == chatId) _new.Existing.Apply(change);
    }

    public bool Shows(string chatId) => _shown && (InNew ? _new.Existing.Chat?.Id : _thread.Chat?.Id) == chatId;

    /// <summary>New chat is in the middle.</summary>
    private bool InNew => _new.Root.Visibility == Visibility.Visible;

    /// <summary>The projects' open issues changed: the person's in-progress cards follow.</summary>
    public void IssuesChanged() => _details.ShowInProgress();

    private void ShowUnread(int n)
    {
        _badge.Value = n;
        _badge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <param name="opening">The chat being opened: the conversation doesn't have it yet (it takes it as it opens), and
    /// asking the conversation hid the pane for the first chat after Crew started.</param>
    private void ShowDetails(ChatThread? opening = null)
    {
        var chat = opening ?? _thread.Chat;
        var on = _detailsOn && chat is not null;
        _detailsColumn.Visibility = _detailsRule.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (_detailsToggle.Content is FontIcon icon)
        {
            icon.Glyph = chat?.Kind == ChatKind.Group ? ChatGlyphs.People : ChatGlyphs.Details; // a group's: its members
            icon.Foreground = Theme.B(_detailsOn ? Theme.Current.AccentText : Theme.Current.Text2);
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_detailsToggle, _detailsOn ? "Hide details" : "Show details");
    }

    private void ShowState()
    {
        var blocked = ChatConnect.Blocked;
        _connect.Show(TeamsChat.Instance.State);
        _connect.Root.Visibility = blocked ? Visibility.Visible : Visibility.Collapsed;
        _columns.Visibility = blocked ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task RefreshAsync()
    {
        _list.Loading(!_read && TeamsChat.Instance.Chats.Count == 0);
        var read = await TeamsChat.Instance.RefreshAsync();
        _read = true;
        _list.Loading(false);
        ShowState();
        if (!read.Ok && read.Problem is not (ChatProblem.NeedsSignIn or ChatProblem.SignedOut or ChatProblem.Forbidden))
            Toast(_root, read.Error ?? "Couldn't read your chats.", error: true);
        if (_wanted is { } id && TeamsChat.Instance.Chats.FirstOrDefault(c => c.Id == id) is { } chat)
        {
            _wanted = null;
            await OpenAsync(chat);
        }
    }

    /// <summary>New chat, in the middle (the chat on show stays behind it).</summary>
    private void ShowNew()
    {
        _thread.Leave(); // the chat on show stays behind New chat, not followed meanwhile
        _list.Select(null);
        _new.Reset();
        _pick.Visibility = _thread.Root.Visibility = Visibility.Collapsed;
        _new.Root.Visibility = Visibility.Visible;
        _detailsColumn.Visibility = _detailsRule.Visibility = Visibility.Collapsed;
        _new.OpenPeople();
    }

    private async Task OpenAsync(ChatThread chat)
    {
        _wanted = null; // a chat picked meanwhile wins over the one asked for before the list was read
        _list.Select(chat.Id);
        if (InNew) _new.Leave();
        _pick.Visibility = _new.Root.Visibility = Visibility.Collapsed;
        _thread.Root.Visibility = Visibility.Visible;
        _thread.Showing = _shown;
        _details.Show(chat);
        ShowDetails(chat);
        var open = _thread.OpenAsync(chat);
        _thread.FocusBox();
        await open;
        ChatIssues.Ensure();
    }

    /// <summary>Someone online was clicked: their chat, at once (Teams makes it the first time, meanwhile).</summary>
    private async Task PersonAsync(ChatPerson person, FrameworkElement at)
    {
        if (TeamsChat.Instance.Expected(person) is { } soon)
        {
            _ = OpenAsync(soon);
            var real = await TeamsChat.Instance.ChatWithAsync(person);
            if (real.Ok && real.Value!.Id != soon.Id && !InNew && _thread.Chat?.Id == soon.Id) await OpenAsync(real.Value);
            return;
        }
        var made = await TeamsChat.Instance.ChatWithAsync(person);
        if (made.Ok) await OpenAsync(made.Value!);
        else if (!ChatConnect.Blocked) Toast(at, made.Error ?? "Couldn't open the chat.", error: true);
    }
}
