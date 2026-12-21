using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>
/// The Chats tab: the chat list, a conversation and its details, beside the title bar's dropdown. It opens from the
/// dropdown's Open in a tab and from a double-click on the title bar's chat button. One page for the window's life,
/// in a kept holder (as the Git and Pull Requests tabs). Open when Crew closed, it comes back at the next start in its
/// place ("chats" in the open tabs), empty: its page is built, and Teams read, the first time it's shown (selected),
/// never at start. When it was the tab in front, Crew starts on Home (selecting it would read Teams at once).
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The Chats tab in the open tabs Crew keeps (<see cref="TabId"/>).</summary>
    private const string ChatsTabId = "chats";

    private ChatButton _chatButton = null!;
    private TabViewItem? _chatsTab;
    private ChatsPage? _chatsPage;
    private UIElement? _chatsHolder;
    /// <summary>The holder's slot for the page, empty until the tab is first shown.</summary>
    private readonly Grid _chatsSlot = new();

    /// <summary>
    /// The chats' title-bar button (for <see cref="AddTitlePanel"/>), the dropdown's ways into the tab, and the tab
    /// following what's in front.
    /// </summary>
    private TitleBarPanelButton SetupChats()
    {
        _chatButton = new ChatButton(() => AppWindow.IsVisible
            && AppWindow.Presenter is not Microsoft.UI.Windowing.OverlappedPresenter { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized });
        Closed += (_, _) => _chatButton.Unhook();
        var host = _chatButton.Host;
        host.OpenTab = () => OpenChatsTab(null);
        _chatButton.Panel.AddListAction(host.PopOut());
        _chatButton.Panel.AddThreadAction(host.PopOut(() => OpenChatsTab(_chatButton.Panel.Thread.Chat?.Id)));
        // A group's members: its details, in the tab.
        var members = ChatSession.HeaderButton(ChatGlyphs.People, "Members");
        members.Click += (_, _) => OpenChatsTab(_chatButton.Panel.Thread.Chat?.Id);
        _chatButton.Panel.AddThreadAction(members, chat => chat.Kind == Crew.Core.Teams.ChatKind.Group);
        _chatButton.DropdownClosed += () => _chatsPage?.TakeBack();
        _tabs.SelectionChanged += (_, _) =>
        {
            if (_chatsPage is null) BuildChatsSoon(); // a reopened tab, empty until now
            else _chatsPage.Shown(ChatsInFront());
        };
        AppWindow.Changed += (_, e) => { if (e.DidVisibilityChange) _chatsPage?.Shown(ChatsInFront()); };
        Action issues = () => App.RunOnUi(() => _chatsPage?.IssuesChanged());
        Hook(() => _host.OpenIssues.Changed += issues, () => _host.OpenIssues.Changed -= issues);
        return host;
    }

    /// <summary>The Chats tab is the one in front, in a window on screen.</summary>
    private bool ChatsInFront() =>
        _chatsTab is not null && _tabs.TabItems.Contains(_chatsTab) && ReferenceEquals(_tabs.SelectedItem, _chatsTab) && AppWindow.IsVisible;

    /// <summary>Opens the Chats tab (at a chat when given) or switches to it; the dropdown closes.</summary>
    public void OpenChatsTab(string? chatId)
    {
        _chatButton.Close();
        AddChatsTab();
        var page = BuildChatsPage();
        _tabs.SelectedItem = _chatsTab;
        page.Shown(ChatsInFront());
        if (chatId is not null) page.Open(chatId);
    }

    /// <summary>
    /// The Chats tab in the strip, not selected (a restart reopening it, <see cref="ReopenAsync"/>): its holder only,
    /// the page built when the tab is first shown.
    /// </summary>
    private void AddChatsTab()
    {
        if (_chatsTab is not null && _tabs.TabItems.Contains(_chatsTab)) return;
        if (_chatsHolder is null)
        {
            _chatsHolder = Page(_chatsSlot);
            // Shown in the bottom panel (up top, the selection says so too): the page is built then.
            _chatsHolder.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => BuildChatsSoon());
        }
        _chatsTab = new TabViewItem
        {
            Header = _chatsPage?.Header ?? TabTitle("Chats"),
            IconSource = new FontIconSource { Glyph = ChatGlyphs.Message },
            Content = Opening(_chatsHolder),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_chatsTab, "Chats");
        _tabs.TabItems.Add(_chatsTab);
    }

    /// <summary>
    /// A reopened Chats tab came on screen (selected, or shown in the bottom panel): its page is built. Checked a moment
    /// later, since a selection sliding onto the tab while the start reopens tabs is put back at once.
    /// </summary>
    private void BuildChatsSoon()
    {
        if (_chatsPage is not null || _chatsHolder is not { Visibility: Visibility.Visible } && !ReferenceEquals(_tabs.SelectedItem, _chatsTab)) return;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_chatsPage is not null || _chatsTab is null || !_tabs.TabItems.Contains(_chatsTab)) return;
            var docked = _docked.ContainsKey(_chatsTab) && _chatsHolder is { Visibility: Visibility.Visible };
            if (ReferenceEquals(_tabs.SelectedItem, _chatsTab) || docked) BuildChatsPage();
        });
    }

    /// <summary>The Chats tab's page, built the first time (it starts reading Teams only once it's in front).</summary>
    private ChatsPage BuildChatsPage()
    {
        if (_chatsPage is { } built) return built;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var page = _chatsPage = new ChatsPage(ShowIssuesOf);
        _chatButton.Add(page);
        _chatsSlot.Children.Add(page.Root);
        if (_chatsTab is not null) _chatsTab.Header = page.Header; // with the unread count
        Log.Write($"timing: chats tab built in {watch.ElapsedMilliseconds} ms");
        page.Shown(ChatsInFront());
        return page;
    }

    /// <summary>A chat to show: in the Chats tab when it's in front, else in the title bar's dropdown.</summary>
    public void OpenChat(string? chatId)
    {
        if (chatId is not null && ChatsInFront()) _chatsPage!.Open(chatId);
        else _chatButton.Open(chatId);
    }

    /// <summary>
    /// A chat from its Windows notification: in the Chats tab when the tab is open (brought to the front), else in the
    /// title bar's dropdown. When the click started Crew, once the window has loaded (the dropdown needs its button on
    /// screen); the chat opens when the chat list has it.
    /// </summary>
    public void OpenChatFromNotice(string chatId)
    {
        void Show()
        {
            if (_chatsTab is not null && _tabs.TabItems.Contains(_chatsTab)) OpenChatsTab(chatId);
            else _chatButton.Open(chatId);
        }
        if (Content is not FrameworkElement root || root.IsLoaded)
        {
            Show();
            return;
        }
        void Loaded(object sender, RoutedEventArgs e)
        {
            root.Loaded -= Loaded;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Show);
        }
        root.Loaded += Loaded;
    }

    /// <summary>Home's board filtered to one person (a chat's details: their issues).</summary>
    private void ShowIssuesOf(string accountId)
    {
        _tabs.SelectedItem = _home;
        SetView(accountId);
    }
}
