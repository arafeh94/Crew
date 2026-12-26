using System.Diagnostics;
using Crew.App.Services;
using Crew.Core.Teams;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The chat list, the same in the title bar's dropdown and the Chats tab: a search, who's online now (the Teams
/// clock, one row of faces with first names that scrolls sideways; a click opens their chat), then the chats newest
/// first. One row per chat, built the first time it shows
/// and kept by id: a new message, a read or a rename changes that row; the search and a new order only re-arrange
/// the kept rows.
/// </summary>
internal sealed class ChatListView
{
    private readonly string _background;
    private readonly Grid _root = new() { RowSpacing = 12 };
    /// <summary>An online face's width: a first name of up to about nine letters fits under it without "…".</summary>
    private const double OnlineWidth = 66;

    private readonly TextBox _search = new() { PlaceholderText = "Search chats" };
    private readonly Grid _onlineHead = new();
    private readonly TextBlock _onlineCount;
    private readonly StackPanel _online = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    private readonly ScrollViewer _onlineRow;
    private readonly Border _onlineRule;
    /// <summary>"Recent", with Mark all read at its right while a chat in the list is unread.</summary>
    private readonly Grid _recent = new() { Children = { ChatSession.Caps("Recent") } };
    private readonly Button _markAll = Small(CrewButton("\uE8FB", "Mark all read", text: true));
    private bool _marking;
    /// <summary>The unread chats the list shows now (searched and filtered): what Mark all read marks.</summary>
    private List<string> _unreadShown = [];
    private readonly TextBlock _pinnedHead = ChatSession.Caps("Pinned");
    /// <summary>The chats pinned to the top, Crew's own (Teams tells no app its pins): shared by every list.</summary>
    internal static readonly ChatPins Pins = new(System.IO.Path.Combine(Paths.LocalState, "chat-pins.json"));
    /// <summary>All · Unread · People · Groups as round chips, the picked one lit (the Chats tab's; none in the title bar's dropdown).</summary>
    private readonly StackPanel? _chips;
    private readonly List<Button> _chipButtons = [];
    private ChatFilter _filter = ChatFilter.All;
    /// <summary>A chat was pinned or unpinned: every list puts it in its place.</summary>
    private static event Action? PinsChanged;

    private static void TogglePin(string chatId)
    {
        Pins.Toggle(chatId);
        PinsChanged?.Invoke();
    }
    private readonly StackPanel _rows = new() { Spacing = 4 };
    private readonly StackPanel _skeleton = new() { Spacing = 14, Padding = new Thickness(12, 6, 12, 0) };
    private readonly TextBlock _empty;
    private readonly Dictionary<string, Row> _kept = [];
    private readonly Dictionary<string, (Border Root, PresenceFace Face)> _faces = [];
    private string? _selected;
    private bool _loading;

    /// <summary>A chat was clicked.</summary>
    public event Action<ChatThread>? Opened;
    /// <summary>Someone online was clicked: their one-to-one chat.</summary>
    public event Action<ChatPerson, FrameworkElement>? PersonPicked;

    /// <param name="background">The colour it sits on (the dropdown's card, the tab's column).</param>
    /// <param name="chips">The filter chips over the list (the tab has the room for them).</param>
    public ChatListView(string background, bool chips = false)
    {
        _background = background;
        var t = Theme.Current;
        _onlineCount = new TextBlock { FontSize = 11, Foreground = Theme.B(t.Text3), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        _onlineHead.Children.Add(ChatSession.Caps("Online now"));
        _onlineHead.Children.Add(_onlineCount);
        _onlineRule = new Border { Height = 1, Background = Theme.B(t.Border), Margin = new Thickness(0, 4, 0, 4) };
        _onlineRow = SidewaysScroll(_online);
        _onlineHead.Padding = _recentPad;
        _empty = new TextBlock
        {
            Text = "No chats yet",
            FontSize = 12.5,
            Foreground = Theme.B(t.Text3),
            Margin = new Thickness(12, 8, 12, 0),
            Visibility = Visibility.Collapsed,
        };
        for (var i = 0; i < 5; i++) _skeleton.Children.Add(SkeletonRow());
        _skeleton.Visibility = Visibility.Collapsed;

        _search.TextChanged += (_, _) => Render();
        _pinnedHead.Margin = _recent.Margin = new Thickness(4, 6, 4, 4);
        _markAll.HorizontalAlignment = HorizontalAlignment.Right;
        _markAll.Margin = new Thickness(0, -4, -4, -4); // no taller than the heading
        _markAll.Click += async (_, _) => await MarkReadAsync(_unreadShown, _markAll);
        _recent.Children.Add(_markAll);
        PinsChanged += Render;
        if (chips)
        {
            _chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            foreach (var (name, i) in new[] { "All", "Unread", "People", "Groups" }.Select((n, i) => (n, i)))
            {
                var chip = ComposerKit.Chip(name, small: true);
                chip.Click += (_, _) =>
                {
                    if (_filter == (ChatFilter)i) return;
                    _filter = (ChatFilter)i;
                    PaintChips();
                    Render();
                };
                _chipButtons.Add(chip);
                _chips.Children.Add(chip);
            }
            PaintChips();
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_search, "Search chats");
        var search = SearchField(_search);
        var body = new StackPanel
        {
            Spacing = 10,
            Children = { _onlineHead, _onlineRow, _onlineRule, _skeleton, _empty, _rows },
        };
        // No line down the list: the bar (WinUI's thin indicator) shows only while the pointer is over the list; the
        // wheel and touch scroll it either way.
        var scroll = new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Hover(scroll, () => scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            () => scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden);
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(scroll, 2);
        _root.Children.Add(search);
        if (_chips is not null)
        {
            Grid.SetRow(_chips, 1);
            _root.Children.Add(_chips);
        }
        _root.Children.Add(scroll);
        ShowOnline();
    }

    public FrameworkElement Root => _root;

    /// <summary>A button that fits a chat row's second line or a heading.</summary>
    private static Button Small(Button b)
    {
        b.MinHeight = 0;
        b.Height = 24;
        b.Padding = new Thickness(8, 0, 8, 0);
        b.FontSize = 11.5;
        b.VerticalAlignment = VerticalAlignment.Center;
        return b;
    }

    /// <summary>Marks chats read, here and in Teams, one after the other; stops at the first Teams refuses.</summary>
    private async Task MarkReadAsync(IReadOnlyList<string> chats, Button clicked)
    {
        if (_marking) return;
        _marking = true;
        clicked.IsEnabled = false;
        try
        {
            foreach (var id in chats.ToList())
                if (await TeamsChat.Instance.MarkReadAsync(id) is { Ok: false } failed)
                {
                    Toast(_root, failed.Error ?? "Couldn't mark it read.", error: true);
                    break;
                }
        }
        catch (Exception ex) { Toast(_root, "Couldn't mark it read: " + ex.Message, error: true); }
        finally
        {
            _marking = false;
            clicked.IsEnabled = true;
        }
    }

    /// <summary>The picked filter's chip lit, the others outlined.</summary>
    private void PaintChips()
    {
        for (var i = 0; i < _chipButtons.Count; i++) ComposerKit.PaintChip(_chipButtons[i], (int)_filter == i);
    }

    /// <summary>The sections' headings sit in line with the rows' faces.</summary>
    private static readonly Thickness _recentPad = new(4, 0, 4, 0);

    /// <summary>The chats are being read for the first time: skeleton rows while there are none to show.</summary>
    public void Loading(bool on)
    {
        _loading = on;
        Render();
    }

    /// <summary>The picked chat (the Chats tab's): its row stays lit.</summary>
    public void Select(string? chatId)
    {
        if (_selected == chatId) return;
        if (_selected is { } was && _kept.TryGetValue(was, out var old)) old.Selected(false);
        _selected = chatId;
        if (chatId is { } now && _kept.TryGetValue(now, out var row)) row.Selected(true);
    }

    /// <summary>
    /// The chats as the engine has them, searched and newest first: kept rows change in place, new chats get a row,
    /// and the list's order changes only when it differs.
    /// </summary>
    public void Render()
    {
        var watch = Stopwatch.StartNew();
        var all = ChatView.Ordered(TeamsChat.Instance.Chats);
        var chats = ChatView.Search(ChatPins.Filter(all, _filter), _search.Text);
        if (_chipButtons.Count > 1) ComposerKit.SetChip(_chipButtons[1], null, all.Count(c => c.Unread) is var n and > 0 ? $"Unread {n}" : "Unread");
        var (pinned, others) = ChatPins.Split(chats, Pins.Ids);
        _unreadShown = chats.Where(c => c.Unread).Select(c => c.Id).ToList();
        _markAll.Visibility = _unreadShown.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var now = DateTimeOffset.Now;
        var built = 0;
        var seq = new List<UIElement>(chats.Count + 2);
        if (pinned.Count > 0) seq.Add(_pinnedHead);
        var index = 0;
        foreach (var chat in pinned.Concat(others))
        {
            // "Recent" only where it separates (under the pinned chats or the faces of who's online), or for its button.
            if (index++ == pinned.Count && (pinned.Count > 0 || _onlineRow.Visibility == Visibility.Visible || _unreadShown.Count > 0)) seq.Add(_recent);
            if (!_kept.TryGetValue(chat.Id, out var row))
            {
                row = new Row(chat, _background, this);
                _kept[chat.Id] = row;
                row.ShowPresence();
                if (chat.Id == _selected) row.Selected(true);
                built++;
            }
            row.Set(chat, now);
            seq.Add(row.Root);
        }
        ChatThreadView.Arrange(_rows, seq);
        var none = TeamsChat.Instance.Chats.Count == 0;
        _skeleton.Visibility = none && _loading ? Visibility.Visible : Visibility.Collapsed;
        _empty.Text = none ? "No chats yet" : "No chats match";
        _empty.Visibility = chats.Count == 0 && !(none && _loading) ? Visibility.Visible : Visibility.Collapsed;
        if (built > 3) Log.Write($"timing: chat list drew {built} rows in {watch.ElapsedMilliseconds} ms");
    }

    /// <summary>The clock changed: who's online, and each row's face.</summary>
    public void ShowPresence()
    {
        ShowOnline();
        foreach (var row in _kept.Values) row.ShowPresence();
    }

    /// <summary>"Online now": the clock's people who are in, each face kept by user id.</summary>
    private void ShowOnline()
    {
        var team = TeamsClock.Instance.Team;
        var online = team.Where(c => c.State == ClockState.In).Take(20).ToList();
        var show = online.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var was = _onlineRow.Visibility;
        _onlineHead.Visibility = _onlineRow.Visibility = _onlineRule.Visibility = show;
        if (was != show) Render(); // "Recent" follows whether the faces show
        _onlineCount.Text = $"{team.Count(c => c.State == ClockState.In)} of {team.Count}";
        var seq = new List<UIElement>(online.Count);
        foreach (var clock in online)
        {
            if (!_faces.TryGetValue(clock.UserId, out var face))
            {
                var person = new ChatPerson(clock.UserId, clock.Name);
                var f = new PresenceFace(clock.Name, 38, _background);
                f.Root.HorizontalAlignment = HorizontalAlignment.Center;
                var name = new TextBlock
                {
                    Text = ChatView.FirstName(clock.Name),
                    FontSize = 11.5,
                    Foreground = Theme.B(Theme.Current.Text2),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextAlignment = TextAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    MaxWidth = OnlineWidth - 4,
                };
                var cell = new Border
                {
                    Width = OnlineWidth,
                    Background = Theme.B(_background, 0),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(2, 4, 2, 4),
                    Child = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, Children = { f.Root, name } },
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cell, "Message " + clock.Name);
                Hint(cell, "Message " + ChatView.FirstName(clock.Name));
                face = (Pressable(cell, () => PersonPicked?.Invoke(person, cell)), f);
                _faces[clock.UserId] = face;
            }
            face.Face.Show(clock);
            seq.Add(face.Root);
        }
        ChatThreadView.Arrange(_online, seq);
    }

    private static Grid SkeletonRow()
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var lines = SkeletonLines(2, 10, 0.7);
        lines.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(lines, 1);
        row.Children.Add(Bone(40, 40, 20));
        row.Children.Add(lines);
        return row;
    }

    /// <summary>
    /// One chat: its face(s), name and time, the last message (bold while unread) and Read while it's unread; while a call goes
    /// on in it, "Meeting in progress" and Join in the last message's place.
    /// </summary>
    private sealed class Row
    {
        private readonly string _background;
        private readonly Border _fill;
        private readonly PresenceFace? _face;
        private readonly GroupFaces? _group;
        private readonly TextBlock _name;
        private readonly TextBlock _time;
        private readonly TextBlock _preview;
        private readonly Button _read = Small(CrewButton("\uE8FB", "Read"));
        private readonly StackPanel _live = ChatSession.LiveLabel(ChatView.LiveWords);
        private readonly Button _join = ChatSession.JoinButton(small: true);
        private bool _selected;
        private bool _hovered;

        public ChatThread Chat { get; private set; }
        public Border Root { get; }

        public Row(ChatThread chat, string background, ChatListView list)
        {
            var t = Theme.Current;
            Chat = chat;
            _background = background;
            FrameworkElement face;
            if (chat.Kind == ChatKind.Group)
            {
                _group = new GroupFaces(chat.Members, 40, background);
                face = _group.Root;
            }
            else
            {
                _face = new PresenceFace(chat.With?.Name, 40, background);
                face = _face.Root;
            }
            face.VerticalAlignment = VerticalAlignment.Center;
            _name = new TextBlock { FontSize = 13, Foreground = Theme.B(t.Text1), TextTrimming = TextTrimming.CharacterEllipsis };
            _time = new TextBlock { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            _preview = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            _read.Margin = new Thickness(0, -3, 0, -3); // the row stays as tall as a read one
            _read.Click += async (_, _) => await list.MarkReadAsync([Chat.Id], _read);
            var top = new Grid { ColumnSpacing = 8 };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_time, 1);
            top.Children.Add(_name);
            top.Children.Add(_time);
            var bottom = new Grid { ColumnSpacing = 8 };
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_read, 1);
            Grid.SetColumn(_join, 2);
            _join.Click += async (_, _) => await ChatSession.OpenInTeamsAsync(_join,
                ChatView.JoinTarget(Chat.Last is { } last ? [last] : [], Chat, Chat.LiveMeeting), "Teams gave no join link.");
            Hint(_join, "Join in Teams");
            _live.Visibility = _join.Visibility = Visibility.Collapsed;
            bottom.Children.Add(_preview);
            bottom.Children.Add(_live);
            bottom.Children.Add(_read);
            bottom.Children.Add(_join);
            Bottom = bottom;
            var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { top, bottom } };
            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(text, 1);
            grid.Children.Add(face);
            grid.Children.Add(text);
            var press = new Border
            {
                Background = Theme.B(background, 0),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 10, 10, 10),
                Child = grid,
            };
            Pressable(press, () => list.Opened?.Invoke(Chat), _join, _read);
            // Right-click: Pin or Unpin (Crew's own pins, at the top of the list).
            var pin = MenuItem("Pin", ChatGlyphs.Pin, () => TogglePin(Chat.Id));
            var menu = new MenuFlyout { Items = { pin } };
            menu.Opening += (_, _) =>
            {
                var on = Pins.Has(Chat.Id);
                pin.Text = on ? "Unpin" : "Pin";
                pin.Icon = new FontIcon { Glyph = on ? ChatGlyphs.Unpin : ChatGlyphs.Pin };
            };
            press.ContextFlyout = menu;
            Hover(press, () => { _hovered = true; Ring(); }, () => { _hovered = false; Ring(); });
            _fill = new Border { CornerRadius = new CornerRadius(8), Child = press };
            Root = _fill;
        }

        /// <summary>The line under the name (a meeting going on takes its place).</summary>
        public Grid Bottom { get; }

        public void Set(ChatThread chat, DateTimeOffset now)
        {
            var t = Theme.Current;
            Chat = chat;
            var title = chat.Title;
            if (_name.Text != title) _name.Text = title;
            var time = ChatView.ListTime(chat.Last?.At ?? chat.Updated, now);
            if (_time.Text != time) _time.Text = time;
            var preview = ChatView.Preview(chat);
            if (_preview.Text != preview) _preview.Text = preview;
            _name.FontWeight = chat.Unread ? FontWeights.SemiBold : FontWeights.Medium;
            _preview.FontWeight = chat.Unread ? FontWeights.SemiBold : FontWeights.Normal;
            _preview.Foreground = Theme.B(chat.Unread ? t.Text1 : t.Text2);
            _time.Foreground = Theme.B(chat.Unread ? t.AccentText : t.Text3);
            _read.Visibility = chat.Unread ? Visibility.Visible : Visibility.Collapsed;
            var live = chat.LiveMeeting is not null;
            _live.Visibility = _join.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
            _preview.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
            _face?.Rename(chat.With?.Name);
            _group?.Show(chat.Members);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Root, $"{title}{(chat.Unread ? ", unread" : "")}: {(live ? ChatView.LiveWords : preview)}, {time}");
        }

        public void ShowPresence() => _face?.Show(ChatSession.Clock(Chat.With?.UserId));

        public void Selected(bool on)
        {
            _selected = on;
            _fill.Background = on ? Theme.B(Theme.Current.Card2) : null;
            Ring();
        }

        /// <summary>The faces' rings follow the row's colour (lit on hover or picked).</summary>
        private void Ring()
        {
            var color = _selected || _hovered ? Theme.Current.Card2 : _background;
            _face?.Behind(color);
            _group?.Behind(color);
        }
    }
}
